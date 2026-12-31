using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace XCraft.Core
{
    /// <summary>
    /// 无边框窗口（WindowStyle=None → WS_POPUP）需要的最小 Win32 互操作。
    /// 项目里原本没有通用的 P/Invoke 工具类，这里放一份最小的，别在别处重复声明。
    /// </summary>
    internal static class NativeMethods
    {
        public const int GWL_STYLE = -16;

        /// <summary>任务栏最小化/还原按钮需要的窗口风格位。</summary>
        public const int WS_MINIMIZEBOX = 0x00020000;
        public const int WS_MAXIMIZEBOX = 0x00010000;
        public const int WS_SYSMENU = 0x00080000;

        public const int WM_SYSCOMMAND = 0x0112;
        public const int SC_RESTORE = 0xF120;

        [DllImport("user32.dll")]
        public static extern bool ShowWindowAsync(IntPtr window, int command);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string lParam,
            uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        internal static SafeFileHandle CreateKillOnCloseJob(bool singleProcess = false)
        {
            const int extendedLimitInformation = 9;
            const uint killOnJobClose = 0x2000;
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid)
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error());
                job.Dispose();
                throw error;
            }
            var limits = new JobExtendedLimits();
            limits.BasicLimits.LimitFlags = killOnJobClose;
            if (singleProcess)
            {
                limits.BasicLimits.LimitFlags |= 0x8;
                limits.BasicLimits.ActiveProcessLimit = 1;
            }
            if (SetInformationJobObject(job, extendedLimitInformation, ref limits, Marshal.SizeOf<JobExtendedLimits>()))
                return job;

            var failure = new Win32Exception(Marshal.GetLastWin32Error());
            job.Dispose();
            throw failure;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass,
            ref JobExtendedLimits information, int informationLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

        [StructLayout(LayoutKind.Sequential)]
        private struct JobBasicLimits
        {
            internal long PerProcessUserTimeLimit;
            internal long PerJobUserTimeLimit;
            internal uint LimitFlags;
            internal UIntPtr MinimumWorkingSetSize;
            internal UIntPtr MaximumWorkingSetSize;
            internal uint ActiveProcessLimit;
            internal UIntPtr Affinity;
            internal uint PriorityClass;
            internal uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobExtendedLimits
        {
            internal JobBasicLimits BasicLimits;
            internal ulong ReadOperations;
            internal ulong WriteOperations;
            internal ulong OtherOperations;
            internal ulong ReadBytes;
            internal ulong WriteBytes;
            internal ulong OtherBytes;
            internal UIntPtr ProcessMemoryLimit;
            internal UIntPtr JobMemoryLimit;
            internal UIntPtr PeakProcessMemoryUsed;
            internal UIntPtr PeakJobMemoryUsed;
        }
    }
}
