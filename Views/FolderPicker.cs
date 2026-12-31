using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace XCraft.Views
{
    internal static class FolderPicker
    {
        private const int Cancelled = unchecked((int)0x800704C7);
        private const uint PickFolders = 0x20;
        private const uint ForceFileSystem = 0x40;
        private const uint PathMustExist = 0x800;
        private const uint NoChangeDirectory = 0x8;
        private const uint FileSystemPath = 0x80058000;

        private static readonly Guid ComputerFolder = new Guid("0AC0837C-BBF8-452A-850D-79D08E667CA7");
        private static readonly Guid GameFoldersClient = new Guid("A564664A-A6E1-4352-84F5-3EAA69701B21");

        public static string Show(Window owner, string title)
        {
            var dialog = (IFileDialog)new FileOpenDialog();
            try
            {
                var client = GameFoldersClient;
                dialog.SetClientGuid(ref client);
                dialog.GetOptions(out uint options);
                dialog.SetOptions(options | PickFolders | ForceFileSystem | PathMustExist | NoChangeDirectory);
                dialog.SetTitle(title);
                dialog.SetOkButtonLabel("选择文件夹");

                var computer = ComputerFolder;
                var shellItemId = typeof(IShellItem).GUID;
                if (SHGetKnownFolderItem(ref computer, 0, IntPtr.Zero, ref shellItemId, out var startFolder) == 0)
                {
                    try { dialog.SetFolder(startFolder); }
                    finally { Marshal.ReleaseComObject(startFolder); }
                }

                int result = dialog.Show(new WindowInteropHelper(owner).Handle);
                if (result == Cancelled) return null;
                Marshal.ThrowExceptionForHR(result);
                dialog.GetResult(out var item);
                try
                {
                    item.GetDisplayName(FileSystemPath, out var path);
                    try { return Marshal.PtrToStringUni(path); }
                    finally { Marshal.FreeCoTaskMem(path); }
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderItem(ref Guid folder, uint flags, IntPtr token,
            ref Guid itemInterface, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        private class FileOpenDialog { }

        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            // The native vtable order is required, including slots not used by the picker.
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr specifications);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName(out IntPtr name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, uint placement);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int hr);
            void SetClientGuid(ref Guid client);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid resultInterface, out IntPtr result);
            void GetParent(out IShellItem item);
            void GetDisplayName(uint kind, out IntPtr name);
        }
    }
}
