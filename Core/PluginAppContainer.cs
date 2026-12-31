using System;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace XCraft.Core
{
    internal sealed class PluginAppContainer : IDisposable
    {
        private readonly string _name = "XCraft.Plugin." + Guid.NewGuid().ToString("N");
        private readonly IntPtr _sid;
        private SafeFileHandle _job;
        private SafeFileHandle _process;
        internal SecurityIdentifier Identity { get; }

        internal PluginAppContainer()
        {
            int result = CreateAppContainerProfile(_name, "X Craft Launcher Plugin", "Temporary plugin sandbox", IntPtr.Zero, 0, out _sid);
            if (result != 0) Marshal.ThrowExceptionForHR(result);
            Identity = new SecurityIdentifier(_sid);
        }

        internal NamedPipeServerStream CreatePipe(string name)
        {
            string currentUser;
            using (var identity = WindowsIdentity.GetCurrent()) currentUser = identity.User.Value;
            string sddl = "D:P(A;;GA;;;SY)(A;;GA;;;" + currentUser + ")(A;;0x12019f;;;" + Identity.Value + ")S:(ML;;NW;;;LW)";
            var descriptor = Descriptor(sddl);
            try
            {
                var attributes = new SecurityAttributes { Size = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
                var pipe = CreateNamedPipe(@"\\.\pipe\" + name, 3u | 0x40000000u | 0x00080000u, 8, 1, 65536, 65536, 0, ref attributes);
                if (pipe.IsInvalid)
                {
                    var error = Error();
                    pipe.Dispose();
                    throw error;
                }
                try { return new NamedPipeServerStream(PipeDirection.InOut, true, false, pipe); }
                catch { pipe.Dispose(); throw; }
            }
            finally { LocalFree(descriptor); }
        }

        internal static void SetDataIntegrity(string path)
        {
            var descriptor = Descriptor("S:(ML;OICI;NW;;;LW)");
            try
            {
                if (!GetSecurityDescriptorSacl(descriptor, out bool present, out IntPtr acl, out _) || !present)
                    throw Error();
                uint result = SetNamedSecurityInfo(path, 1, 0x10, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, acl);
                if (result != 0) throw new Win32Exception((int)result);
            }
            finally { LocalFree(descriptor); }
        }

        internal uint Start(string executable, string workingDirectory, string environment, string arguments = null,
            Action<IntPtr> initialize = null)
        {
            IntPtr listSize = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref listSize);
            if (listSize == IntPtr.Zero) throw Error();
            IntPtr list = Marshal.AllocHGlobal(listSize);
            IntPtr capabilities = IntPtr.Zero;
            IntPtr environmentBlock = IntPtr.Zero;
            bool initialized = false;
            try
            {
                if (!InitializeProcThreadAttributeList(list, 1, 0, ref listSize)) throw Error();
                initialized = true;
                int size = Marshal.SizeOf<SecurityCapabilities>();
                capabilities = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(new SecurityCapabilities { Sid = _sid }, capabilities, false);
                if (!UpdateProcThreadAttribute(list, 0, new IntPtr(0x00020009), capabilities, new IntPtr(size),
                    IntPtr.Zero, IntPtr.Zero)) throw Error();
                environmentBlock = Marshal.StringToHGlobalUni(environment);
                var startup = new StartupInfoEx { Startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfoEx>() }, AttributeList = list };
                const uint flags = 0x80000 | 0x400 | 0x4 | 0x08000000;
                _job = NativeMethods.CreateKillOnCloseJob(singleProcess: true);
                string commandLine = "\"" + executable + "\"" + (arguments == null ? "" : " " + arguments);
                if (!CreateProcess(executable, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero,
                    false, flags, environmentBlock, workingDirectory, ref startup, out var process)) throw Error();
                try
                {
                    VerifyToken(process.Process);
                    if (!NativeMethods.AssignProcessToJobObject(_job, process.Process)) throw Error();
                    initialize?.Invoke(process.Process);
                    if (ResumeThread(process.Thread) == uint.MaxValue) throw Error();
                    _process = new SafeFileHandle(process.Process, ownsHandle: true);
                    process.Process = IntPtr.Zero;
                    return process.Id;
                }
                catch
                {
                    TerminateProcess(process.Process, 1);
                    throw;
                }
                finally { if (process.Process != IntPtr.Zero) CloseHandle(process.Process); CloseHandle(process.Thread); }
            }
            finally
            {
                if (initialized) DeleteProcThreadAttributeList(list);
                Marshal.FreeHGlobal(list);
                if (capabilities != IntPtr.Zero) Marshal.FreeHGlobal(capabilities);
                if (environmentBlock != IntPtr.Zero) Marshal.FreeHGlobal(environmentBlock);
            }
        }

        internal NamedPipeServerStream CreateLocalPipe(string name, IntPtr process)
        {
            if (!OpenProcessToken(process, 10, out SafeFileHandle primary)) throw Error();
            using (primary)
            {
                if (!DuplicateToken(primary, 2, out SafeFileHandle token)) throw Error();
                using (token)
                using (WindowsIdentity.Impersonate(token.DangerousGetHandle()))
                    return CreatePipe(name);
            }
        }

        private void VerifyToken(IntPtr process)
        {
            if (!OpenProcessToken(process, 8, out SafeFileHandle token)) throw Error();
            using (token)
            {
                GetTokenInformation(token, 31, IntPtr.Zero, 0, out int size);
                if (size < IntPtr.Size) throw Error();
                IntPtr value = Marshal.AllocHGlobal(size);
                try
                {
                    if (!GetTokenInformation(token, 31, value, size, out _)) throw Error();
                    IntPtr sid = Marshal.ReadIntPtr(value);
                    if (sid == IntPtr.Zero || !Identity.Equals(new SecurityIdentifier(sid)))
                        throw new InvalidOperationException("插件进程没有使用预期的沙盒身份。");
                }
                finally { Marshal.FreeHGlobal(value); }
            }
        }

        internal static void VerifyClient(NamedPipeServerStream pipe, uint expectedPid)
        {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid)) throw Error();
            if (pid != expectedPid) throw new UnauthorizedAccessException("连接请求不来自已启动的插件进程。");
        }

        internal Task<uint> WaitForExitAsync(CancellationToken token)
        {
            var process = _process;
            return Task.Run(() =>
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    uint result = WaitForSingleObject(process, 100);
                    if (result == 258) continue;
                    if (result != 0 || !GetExitCodeProcess(process, out uint exitCode)) throw Error();
                    return exitCode;
                }
            }, token);
        }

        public void Dispose()
        {
            _job?.Dispose();
            if (_process != null)
            {
                WaitForSingleObject(_process, 1000);
                _process.Dispose();
            }
            FreeSid(_sid);
            DeleteAppContainerProfile(_name);
        }

        private static IntPtr Descriptor(string sddl)
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out IntPtr result, out _))
                throw Error();
            return result;
        }

        private static Win32Exception Error() => new Win32Exception(Marshal.GetLastWin32Error());

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes { internal int Size; internal IntPtr Descriptor; internal int Inherit; }
        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityCapabilities { internal IntPtr Sid, Capabilities; internal uint Count, Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            internal int Size;
            internal IntPtr Reserved, Desktop, Title;
            internal int X, Y, Width, Height, XChars, YChars, Fill, Flags;
            internal short Show, ReservedCount;
            internal IntPtr Reserved2, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfoEx { internal StartupInfo Startup; internal IntPtr AttributeList; }
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo { internal IntPtr Process, Thread; internal uint Id, ThreadId; }

        [DllImport("userenv.dll", CharSet = CharSet.Unicode)] private static extern int CreateAppContainerProfile(
            string name, string displayName, string description, IntPtr capabilities, uint count, out IntPtr sid);
        [DllImport("userenv.dll", CharSet = CharSet.Unicode)] private static extern int DeleteAppContainerProfile(string name);
        [DllImport("advapi32.dll")] private static extern IntPtr FreeSid(IntPtr sid);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeFileHandle token);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateToken(
            SafeFileHandle original, int impersonationLevel, out SafeFileHandle token);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(
            SafeFileHandle token, int infoClass, IntPtr data, int size, out int resultSize);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, uint revision, out IntPtr descriptor, out uint size);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern uint SetNamedSecurityInfo(string path, uint type, uint info, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetSecurityDescriptorSacl(
            IntPtr descriptor, out bool present, out IntPtr sacl, out bool defaulted);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafePipeHandle CreateNamedPipe(string name, uint openMode, uint pipeMode, uint instanceCount,
            uint outSize, uint inSize, uint timeout, ref SecurityAttributes security);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(
            IntPtr list, int count, uint flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(
            IntPtr list, uint flags, IntPtr attribute, IntPtr data, IntPtr size, IntPtr previous, IntPtr result);
        [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string executable, StringBuilder commandLine, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
            ref StartupInfoEx startup, out ProcessInfo process);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(SafeFileHandle handle, uint timeout);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(SafeFileHandle handle, out uint exitCode);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    }
}
