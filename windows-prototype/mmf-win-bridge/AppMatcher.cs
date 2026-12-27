using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MmfWinBridge
{
    public static class AppMatcher
    {
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT pt);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint GA_ROOT = 2;

        public static string GetForegroundProcessName()
        {
            return GetProcessNameForWindow(GetForegroundWindow());
        }

        public static string GetProcessNameAtPoint(int x, int y)
        {
            POINT pt = new POINT { X = x, Y = y };
            IntPtr hwnd = WindowFromPoint(pt);
            if (hwnd == IntPtr.Zero) return string.Empty;
            IntPtr root = GetAncestor(hwnd, GA_ROOT);
            return GetProcessNameForWindow(root != IntPtr.Zero ? root : hwnd);
        }

        public static string GetProcessNameForWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return string.Empty;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return string.Empty;

            IntPtr proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (proc == IntPtr.Zero) return string.Empty;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int len = sb.Capacity;
                if (QueryFullProcessImageName(proc, 0, sb, ref len))
                    return Path.GetFileName(sb.ToString());
                return string.Empty;
            }
            finally
            {
                CloseHandle(proc);
            }
        }
    }
}
