using System;
using System.Runtime.InteropServices;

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

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    }
}
