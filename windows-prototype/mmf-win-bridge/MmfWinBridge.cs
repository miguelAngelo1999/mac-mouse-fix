using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MmfWinBridge
{
    internal static class Win32Input
    {
        public const uint INPUT_MOUSE = 0;
        public const uint MOUSEEVENTF_WHEEL = 0x0800;
        public const uint MOUSEEVENTF_HWHEEL = 0x1000;
        public const uint LLMHF_INJECTED = 0x00000001;
        public const uint LLMHF_LOWER_IL_INJECTED = 0x00000002;

        public const int WH_MOUSE_LL = 14;
        public const int WM_MOUSEMOVE = 0x0200;
        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_LBUTTONUP = 0x0202;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_RBUTTONUP = 0x0205;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const int WM_MBUTTONUP = 0x0208;
        public const int WM_MOUSEWHEEL = 0x020A;
        public const int WM_MOUSEHWHEEL = 0x020E;
        public const int WM_XBUTTONDOWN = 0x020B;
        public const int WM_XBUTTONUP = 0x020C;
        public const int WM_INPUT = 0x00FF;
        public const int WM_DEVICECHANGE = 0x0219;
        public const int DBT_DEVNODES_CHANGED = 0x0007;
        public const int DBT_DEVICEARRIVAL = 0x8000;
        public const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
        public const uint DBT_DEVTYP_DEVICEINTERFACE = 5;
        public const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;
        public static readonly Guid GUID_DEVINTERFACE_HID = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");

        public const int VK_MBUTTON = 0x04;
        public const int VK_XBUTTON1 = 0x05;
        public const int VK_XBUTTON2 = 0x06;
        public const int VK_CONTROL = 0x11;
        public const int VK_SHIFT = 0x10;
        public const int VK_MENU = 0x12; // Alt
        public const int VK_ESCAPE = 0x1B;
        public const ushort VK_LWIN = 0x5B;
        public const ushort VK_RWIN = 0x5C;
        public const ushort VK_TAB = 0x09;
        public const ushort VK_LEFT = 0x25;
        public const ushort VK_UP = 0x26;
        public const ushort VK_RIGHT = 0x27;
        public const ushort VK_DOWN = 0x28;

        public const int GWL_STYLE = -16;
        public const int WS_THICKFRAME = 0x00040000;

        public const uint INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;

        public const uint SPI_GETMOUSE = 0x0003;
        public const uint SPI_SETMOUSE = 0x0004;
        public const uint SPIF_SENDCHANGE = 0x0002;

        public const uint MONITOR_DEFAULTTONEAREST = 2;
        public const int MDT_EFFECTIVE_DPI = 0;
        public const uint GA_ROOT = 2;
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_ASYNCWINDOWPOS = 0x4000;

        // ---- Raw Input (WM_INPUT) ----
        public const uint RID_INPUT = 0x10000003;
        public const uint RIDI_DEVICENAME = 0x20000007;
        public const uint RIM_TYPEMOUSE = 0;
        public const uint RIM_TYPEKEYBOARD = 1;
        public const uint RIM_TYPEHID = 2;
        public const uint RIDEV_INPUTSINK = 0x00000100;
        public const ushort RI_KEY_BREAK = 0x0001;

        // Raw mouse button transition flags (usButtonFlags).
        public const ushort RI_MOUSE_BUTTON_4_DOWN = 0x0040;
        public const ushort RI_MOUSE_BUTTON_4_UP = 0x0080;
        public const ushort RI_MOUSE_BUTTON_5_DOWN = 0x0100;
        public const ushort RI_MOUSE_BUTTON_5_UP = 0x0200;
        public const ushort RI_MOUSE_WHEEL = 0x0400;
        public const ushort RI_MOUSE_HWHEEL = 0x0800;

        public const int HWND_MESSAGE = -3;

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        // Exact LLP64/x64 RAWMOUSE layout (24 bytes): 2-byte pad after usFlags,
        // ulButtons union with usButtonFlags/usButtonData at offset 4.
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        public struct RAWMOUSE
        {
            [FieldOffset(0)]  public ushort usFlags;
            [FieldOffset(4)]  public uint   ulButtons;
            [FieldOffset(4)]  public ushort usButtonFlags;
            [FieldOffset(6)]  public ushort usButtonData;
            [FieldOffset(8)]  public uint   ulRawButtons;
            [FieldOffset(12)] public int    lLastX;
            [FieldOffset(16)] public int    lLastY;
            [FieldOffset(20)] public uint   ulExtraInformation;
        }

        // RAWHID header fields (dwSizeHid, dwCount) followed by the raw report bytes.
        [StructLayout(LayoutKind.Sequential)]
        public struct RAWHIDHEADER
        {
            public uint dwSizeHid;
            public uint dwCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWKEYBOARD
        {
            public ushort MakeCode;
            public ushort Flags;
            public ushort Reserved;
            public ushort VKey;
            public uint Message;
            public uint ExtraInformation;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

        // High word of mouseData for X buttons.
        public const int XBUTTON1 = 0x0001; // Back
        public const int XBUTTON2 = 0x0002; // Forward

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public uint dbcc_size;
            public uint dbcc_devicetype;
            public uint dbcc_reserved;
            public Guid dbcc_classguid;
            public short dbcc_name;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient, IntPtr NotificationFilter, uint Flags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterDeviceNotification(IntPtr Handle);

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public UIntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        public const uint PM_REMOVE = 0x0001;
        public const uint PM_NOYIELD = 0x0002;

        [DllImport("user32.dll")]
        public static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll")]
        public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        public const uint WM_QUIT = 0x0012;
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        public static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        public static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        public static extern bool SetCursorPos(int x, int y);

        // ---- Per-monitor DPI awareness ----
        // On a scaled display (e.g. 200%) a DPI-UNAWARE process is bitmap-stretched
        // by Windows and its window/GetWindowRect coordinates are DPI-virtualized to
        // the logical (downscaled) space, while a hosted WebView2 renders DPI-aware in
        // PHYSICAL pixels and reports physical UI Automation bounding rectangles. The
        // visible cursor and the WebView2's internal hit-test then map to different
        // pixels, so real left-clicks on the WebView2 content miss every control (the
        // window renders fine but "nothing is clickable"). Declaring the process
        // per-monitor-v2 aware puts the host window, the WebView2 render surface and
        // the UIA tree in one physical coordinate space so clicks land correctly.
        //
        // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 == (HANDLE)-4. SetProcessDpiAware-
        // nessContext exists on Windows 10 1703+ (so on Windows 11 always); the older
        // SetProcessDpiAwareness (Shcore, Win 8.1+) and SetProcessDPIAware (user32,
        // Vista+) are tried as fallbacks. All are best-effort: a failure leaves the
        // process DPI-unaware, which is the pre-fix behavior, never a crash.
        public const int PROCESS_PER_MONITOR_DPI_AWARE = 2;

        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("Shcore.dll")]
        public static extern int SetProcessDpiAwareness(int value);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        // Read the CURRENT thread/process DPI awareness so we can both skip a redundant
        // (access-denied) set when a manifest or system default already made us aware,
        // and log the TRUE resulting awareness instead of guessing from which setter
        // returned true. GetThreadDpiAwarenessContext reflects the process default
        // until a per-thread override is set, which we never do.
        [DllImport("user32.dll")]
        public static extern IntPtr GetThreadDpiAwarenessContext();

        [DllImport("user32.dll")]
        public static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);

        // DPI_AWARENESS values returned by GetAwarenessFromDpiAwarenessContext:
        //   0 = UNAWARE, 1 = SYSTEM_AWARE, 2 = PER_MONITOR_AWARE. (-1 = INVALID.)
        private static string AwarenessName(int v)
        {
            if (v == 0) { return "Unaware"; }
            if (v == 1) { return "SystemAware"; }
            if (v == 2) { return "PerMonitorAware"; }
            return "Unknown(" + v.ToString() + ")";
        }

        // Read the current process DPI awareness (via the thread default). Returns -1
        // if the query API is unavailable (pre-Win10 1607).
        private static int CurrentAwareness()
        {
            try
            {
                return GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext());
            }
            catch (Exception)
            {
                return -1;
            }
        }

        // Make the process per-monitor DPI aware as early as possible, then report the
        // ACTUAL resulting awareness. On this ARM64 Windows 11 the process is already
        // PER_MONITOR aware by default (csc's default manifest + the OS), so the
        // explicit setters return ERROR_ACCESS_DENIED (5) because awareness is locked
        // once set; that is expected and fine. We only call the setters when the
        // process is still UNAWARE, and the returned tag is the real awareness so the
        // log never misleads (the old code returned "SystemAware" whenever
        // SetProcessDPIAware() returned true, even when the process was really
        // PerMonitor aware already).
        public static string EnablePerMonitorDpiAwareness()
        {
            int before = CurrentAwareness();
            if (before == 2)
            {
                // Already per-monitor aware (manifest / system default): nothing to do.
                return AwarenessName(before) + "(preset)";
            }
            try
            {
                SetProcessDpiAwarenessContext(new IntPtr(-4));
            }
            catch (Exception)
            {
            }
            if (CurrentAwareness() != 2)
            {
                try
                {
                    SetProcessDpiAwareness(PROCESS_PER_MONITOR_DPI_AWARE);
                }
                catch (Exception)
                {
                }
            }
            if (CurrentAwareness() == 0)
            {
                // Still unaware: last-resort system-DPI-aware so the window is at
                // least not bitmap-stretched on the primary monitor's scale.
                try
                {
                    SetProcessDPIAware();
                }
                catch (Exception)
                {
                }
            }
            return AwarenessName(CurrentAwareness());
        }

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("Shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint TOKEN_QUERY = 0x0008;
        public const int TokenElevation = 20;
        public const int ERROR_ACCESS_DENIED = 5;

        [StructLayout(LayoutKind.Sequential)]
        public struct TOKEN_ELEVATION
        {
            public int TokenIsElevated;
        }

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool GetTokenInformation(
            IntPtr TokenHandle,
            int TokenInformationClass,
            out TOKEN_ELEVATION TokenInformation,
            int TokenInformationLength,
            out int ReturnLength);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT pt);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        public static double GetDpiScaleForPoint(int x, int y)
        {
            try
            {
                POINT pt;
                pt.x = x;
                pt.y = y;
                IntPtr mon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
                if (mon != IntPtr.Zero)
                {
                    uint dpiX, dpiY;
                    if (GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, out dpiX, out dpiY) == 0 && dpiX >= 72)
                    {
                        double s = (double)dpiX / 96.0;
                        if (s < 1.0) s = 1.0;
                        else if (s > 4.0) s = 4.0;
                        return s;
                    }
                }
            }
            catch (Exception)
            {
            }
            return 1.0;
        }

        public static void SendKeyInputUnlocked(ushort vk, bool keyUp, bool extended)
        {
            INPUT[] inp = new INPUT[1];
            inp[0].type = INPUT_KEYBOARD;
            inp[0].u.ki.wVk = vk;
            inp[0].u.ki.wScan = 0;
            inp[0].u.ki.dwFlags = (keyUp ? KEYEVENTF_KEYUP : 0u) | (extended ? KEYEVENTF_EXTENDEDKEY : 0u);
            inp[0].u.ki.time = 0;
            inp[0].u.ki.dwExtraInfo = UIntPtr.Zero;
            SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void SendKeyInput(ushort vk, bool keyUp, bool extended)
        {
            lock (RemapEngine.SharedSendLock)
            {
                SendKeyInputUnlocked(vk, keyUp, extended);
            }
        }

        public static void SendKeyChord(ushort[] keys)
        {
            if (keys == null || keys.Length == 0) return;
            int n = keys.Length;
            INPUT[] inp = new INPUT[n * 2];
            int sz = Marshal.SizeOf(typeof(INPUT));
            for (int i = 0; i < n; i++)
            {
                ushort vk = keys[i];
                bool ext = (vk == VK_LWIN || vk == VK_RWIN || vk == VK_LEFT || vk == VK_UP || vk == VK_RIGHT || vk == VK_DOWN);
                inp[i].type = INPUT_KEYBOARD;
                inp[i].u.ki.wVk = vk;
                inp[i].u.ki.dwFlags = ext ? KEYEVENTF_EXTENDEDKEY : 0u;
                inp[i].u.ki.dwExtraInfo = UIntPtr.Zero;
            }
            for (int i = 0; i < n; i++)
            {
                ushort vk = keys[n - 1 - i];
                bool ext = (vk == VK_LWIN || vk == VK_RWIN || vk == VK_LEFT || vk == VK_UP || vk == VK_RIGHT || vk == VK_DOWN);
                inp[n + i].type = INPUT_KEYBOARD;
                inp[n + i].u.ki.wVk = vk;
                inp[n + i].u.ki.dwFlags = KEYEVENTF_KEYUP | (ext ? KEYEVENTF_EXTENDEDKEY : 0u);
                inp[n + i].u.ki.dwExtraInfo = UIntPtr.Zero;
            }
            lock (RemapEngine.SharedSendLock)
            {
                SendInput((uint)inp.Length, inp, sz);
            }
        }

        public static bool TryGetManipulableWindow(int x, int y, bool requireResizable, out IntPtr hWnd, out RECT rect)
        {
            hWnd = IntPtr.Zero;
            rect = new RECT();
            try
            {
                POINT pt;
                pt.x = x;
                pt.y = y;
                IntPtr hit = WindowFromPoint(pt);
                if (hit == IntPtr.Zero) return false;
                IntPtr root = GetAncestor(hit, GA_ROOT);
                if (root == IntPtr.Zero) root = hit;
                if (IsZoomed(root) || IsIconic(root)) return false;

                System.Text.StringBuilder sb = new System.Text.StringBuilder(128);
                GetClassName(root, sb, sb.Capacity);
                string cls = sb.ToString();
                if (string.Equals(cls, "Progman", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cls, "WorkerW", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cls, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cls, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cls, "DV2ControlHost", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cls, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cls, "XamlExplorerHostIslandWindow", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cls, "Shell_InputSwitchTopLevelWindow", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cls, "TopLevelWindowForOverflowXamlIsland", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cls, "NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                // P1-10.5 fix: never forcibly resize fixed-size dialogs/popups lacking WS_THICKFRAME.
                if (requireResizable)
                {
                    long style = GetWindowLongPtr(root, GWL_STYLE).ToInt64();
                    if ((style & WS_THICKFRAME) == 0) return false;
                }

                if (!GetWindowRect(root, out rect)) return false;
                if (rect.right - rect.left < 40 || rect.bottom - rect.top < 40) return false;
                hWnd = root;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void SendWheel(int deltaY, int deltaX)
        {
            SendWheel(deltaY, deltaX, 0UL);
        }

        public static void SendWheel(int deltaY, int deltaX, ulong extraInfo)
        {
            int size = Marshal.SizeOf(typeof(INPUT));
            UIntPtr tag = new UIntPtr(extraInfo);
            if (deltaY != 0)
            {
                INPUT[] inp = new INPUT[1];
                inp[0].type = INPUT_MOUSE;
                inp[0].u.mi.dwFlags = MOUSEEVENTF_WHEEL;
                inp[0].u.mi.mouseData = unchecked((uint)deltaY);
                inp[0].u.mi.dwExtraInfo = tag;
                SendInput(1, inp, size);
            }
            if (deltaX != 0)
            {
                INPUT[] inp = new INPUT[1];
                inp[0].type = INPUT_MOUSE;
                inp[0].u.mi.dwFlags = MOUSEEVENTF_HWHEEL;
                inp[0].u.mi.mouseData = unchecked((uint)deltaX);
                inp[0].u.mi.dwExtraInfo = tag;
                SendInput(1, inp, size);
            }
        }
    }

    // Throttled foreground / cursor-target process-name cache. The WH_MOUSE_LL
    // callback must NEVER touch disk or do an expensive window walk on every
    // event, so the resolved process name is refreshed at most once per
    // RefreshMs and reused in between. All lookups happen on the hook thread but
    // are cheap (a cached string) except on the throttled refresh tick.
    internal sealed class AppCache
    {
        private const long RefreshMs = 150;
        private string _name = string.Empty;
        private long _lastTicks;
        private readonly double _msPerTick;

        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceCounter(out long c);
        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceFrequency(out long f);

        public AppCache()
        {
            long f;
            QueryPerformanceFrequency(out f);
            _msPerTick = f > 0 ? 1000.0 / f : 0.0;
            _lastTicks = 0;
        }

        public string LastResolvedName
        {
            get { return _name == null ? string.Empty : _name; }
        }

        // Resolve the process name under the cursor point, throttled. Between
        // refreshes the previously resolved value is returned verbatim.
        public string ResolveAtPoint(int x, int y)
        {
            long now;
            QueryPerformanceCounter(out now);
            if (_lastTicks != 0 && (now - _lastTicks) * _msPerTick < RefreshMs)
            {
                return _name;
            }
            _lastTicks = now;
            string n = AppMatcher.GetProcessNameAtPoint(x, y);
            if (string.IsNullOrEmpty(n))
            {
                n = AppMatcher.GetForegroundProcessName();
            }
            _name = n == null ? string.Empty : n;
            return _name;
        }
    }

    // Lightweight message-only window that receives WM_INPUT (Raw Input) for the
    // mouse plus consumer-control / vendor HID collections. Raw Input catches
    // extra mouse buttons (4/5) and vendor HID usages that the WH_MOUSE_LL hook
    // can miss, so the Settings UI can detect and bind them live. Every WM_INPUT
    // is handled inside try/catch with a Marshal.AllocHGlobal buffer released in
    // finally, so a malformed report can never crash the pump. Disposed cleanly
    // on exit (destroys the window handle).
    internal sealed class RawInputListener : NativeWindow, IDisposable
    {
        // onMouseExtraButton(buttonId, isDown): raw mouse button 4 (Back=4) / 5 (Forward=5).
        private readonly Action<int, bool> _onMouseExtraButton;
        // onHidUsage(usagePage, usage, rawHex): a consumer/vendor HID usage arrived.
        private readonly Action<ushort, ushort, string> _onHidUsage;
        // onDeviceArrival(isHidInterfaceEvent): true for HID arrival/removal, false for generic DBT_DEVNODES_CHANGED.
        private readonly Action<bool> _onDeviceArrival;
        private readonly Action _onLogitechMouseActivity;
        private readonly Func<bool> _shouldWatchUndivertedShortcut;
        private readonly Action<string> _onUndivertedShortcut;
        private readonly Action<string> _log;
        private Action<ushort, int, int> _onRawMouseMove;
        private Func<bool> _isPointerFrozen;
        private Action _onEscapeKeyDown;
        // onRawWheel(hDevice, extraInfo, rawDelta, fromHWheel): correlates WH_MOUSE_LL
        // wheel packets with WM_INPUT so synthesized PTP echoes (hDevice == 0) never loop.
        private Action<IntPtr, uint, short, bool> _onRawWheel;
        private IntPtr _devNotifyHandle = IntPtr.Zero;
        private volatile bool _isRunning;
        private bool _disposed;

        public bool IsRunning { get { return _isRunning && !_disposed && this.Handle != IntPtr.Zero; } }

        // Cached VID_046D detection per hDevice so WM_INPUT never repeats device-name queries.
        private readonly Dictionary<long, bool> _isLogitechByDevice = new Dictionary<long, bool>();

        // Previous non-zero HID usage per source device (hDevice). A genuine
        // button press is a transition from idle (prevUsage == 0) to a non-zero
        // usage; telemetry / keep-alive packets that repeat an unchanged usage or
        // stay at zero never fire. Keyed by hDevice so two devices do not mask
        // each other's transitions.
        private readonly Dictionary<long, ushort> _prevHidUsage = new Dictionary<long, ushort>();

        public RawInputListener(Action<int, bool> onMouseExtraButton, Action<ushort, ushort, string> onHidUsage, Action<string> log)
            : this(onMouseExtraButton, onHidUsage, null, null, null, null, log)
        {
        }

        public RawInputListener(
            Action<int, bool> onMouseExtraButton,
            Action<ushort, ushort, string> onHidUsage,
            Action<bool> onDeviceArrival,
            Action onLogitechMouseActivity,
            Func<bool> shouldWatchUndivertedShortcut,
            Action<string> onUndivertedShortcut,
            Action<string> log)
        {
            _onMouseExtraButton = onMouseExtraButton;
            _onHidUsage = onHidUsage;
            _onDeviceArrival = onDeviceArrival;
            _onLogitechMouseActivity = onLogitechMouseActivity;
            _shouldWatchUndivertedShortcut = shouldWatchUndivertedShortcut;
            _onUndivertedShortcut = onUndivertedShortcut;
            _log = log;
        }

        public void SetPointerFreezeCallbacks(Action<ushort, int, int> onRawMouseMove, Func<bool> isPointerFrozen, Action onEscapeKeyDown)
        {
            _onRawMouseMove = onRawMouseMove;
            _isPointerFrozen = isPointerFrozen;
            _onEscapeKeyDown = onEscapeKeyDown;
        }

        public void SetRawWheelCallback(Action<IntPtr, uint, short, bool> onRawWheel)
        {
            _onRawWheel = onRawWheel;
        }

        public void DrainPendingRawInputs()
        {
            if (_disposed || !_isRunning) return;
            IntPtr hwnd = this.Handle;
            if (hwnd == IntPtr.Zero) return;
            Win32Input.MSG msg;
            for (int i = 0; i < 16; i++)
            {
                if (!Win32Input.PeekMessage(out msg, hwnd, (uint)Win32Input.WM_INPUT, (uint)Win32Input.WM_INPUT, Win32Input.PM_REMOVE | Win32Input.PM_NOYIELD))
                    break;
                try { HandleRawInput(msg.lParam); }
                catch (Exception e) { Log("WM_INPUT drain handler error: " + e.Message); }
            }
        }

        private bool IsLogitechDevice(IntPtr hDevice)
        {
            if (hDevice == IntPtr.Zero) return false;
            long key = hDevice.ToInt64();
            bool cached;
            if (_isLogitechByDevice.TryGetValue(key, out cached)) return cached;
            bool isLogi = false;
            try
            {
                uint charCount = 0;
                uint r1 = Win32Input.GetRawInputDeviceInfo(hDevice, Win32Input.RIDI_DEVICENAME, IntPtr.Zero, ref charCount);
                if (r1 == 0 && charCount > 0 && charCount < 2048)
                {
                    IntPtr pBuf = Marshal.AllocHGlobal((int)(charCount * 2));
                    try
                    {
                        uint r2 = Win32Input.GetRawInputDeviceInfo(hDevice, Win32Input.RIDI_DEVICENAME, pBuf, ref charCount);
                        if (r2 != unchecked((uint)-1))
                        {
                            string devName = Marshal.PtrToStringUni(pBuf);
                            if (!string.IsNullOrEmpty(devName))
                            {
                                string up = devName.ToUpperInvariant();
                                isLogi = up.IndexOf("VID_046D", StringComparison.Ordinal) >= 0
                                    || up.IndexOf("VID&0002046D", StringComparison.Ordinal) >= 0;
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pBuf);
                    }
                }
            }
            catch (Exception)
            {
            }
            if (_isLogitechByDevice.Count > 256) _isLogitechByDevice.Clear();
            _isLogitechByDevice[key] = isLogi;
            return isLogi;
        }

        private void Log(string msg)
        {
            if (_log != null)
            {
                try { _log(msg); }
                catch { }
            }
        }

        // Create a hidden top-level tool window (NOT HWND_MESSAGE) so BOTH
        // Raw Input (WM_INPUT) AND broadcast WM_DEVICECHANGE (DBT_DEVNODES_CHANGED,
        // DBT_DEVICEARRIVAL, DBT_DEVICEREMOVECOMPLETE) are reliably delivered (P2-3).
        public bool Start()
        {
            try
            {
                CreateParams cp = new CreateParams();
                cp.Caption = "MmfRawInputListener";
                cp.X = 0; cp.Y = 0; cp.Width = 0; cp.Height = 0;
                // WS_POPUP (hidden, no WS_VISIBLE) + WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                cp.Style = unchecked((int)0x80000000);
                cp.ExStyle = 0x00000080 | 0x08000000;
                cp.Parent = IntPtr.Zero;
                CreateHandle(cp);
            }
            catch (Exception e)
            {
                Log("RawInputListener CreateHandle failed: " + e.Message);
                return false;
            }

            try
            {
                Win32Input.RAWINPUTDEVICE[] rid = new Win32Input.RAWINPUTDEVICE[4];
                // Generic mouse (buttons 4/5, raw button flags, and Logitech wake-on-activity).
                rid[0].usUsagePage = 0x01;
                rid[0].usUsage = 0x02;
                rid[0].dwFlags = Win32Input.RIDEV_INPUTSINK;
                rid[0].hwndTarget = this.Handle;
                // Consumer control (media / extra HID usages).
                rid[1].usUsagePage = 0x0C;
                rid[1].usUsage = 0x01;
                rid[1].dwFlags = Win32Input.RIDEV_INPUTSINK;
                rid[1].hwndTarget = this.Handle;
                // Vendor-defined HID page (0xFF00) if present.
                rid[2].usUsagePage = 0xFF00;
                rid[2].usUsage = 0x01;
                rid[2].dwFlags = Win32Input.RIDEV_INPUTSINK;
                rid[2].hwndTarget = this.Handle;
                // Passive read-only keyboard observer (never intercepts/blocks keys) to notice
                // undiverted Logitech thumb Ctrl+Alt+Tab / Win+Tab if pressed before moving mouse.
                rid[3].usUsagePage = 0x01;
                rid[3].usUsage = 0x06;
                rid[3].dwFlags = Win32Input.RIDEV_INPUTSINK;
                rid[3].hwndTarget = this.Handle;

                uint sz = (uint)Marshal.SizeOf(typeof(Win32Input.RAWINPUTDEVICE));
                if (!Win32Input.RegisterRawInputDevices(rid, (uint)rid.Length, sz))
                {
                    int err = Marshal.GetLastWin32Error();
                    Log("RegisterRawInputDevices failed: Win32=" + err.ToString());
                    return false;
                }

                // Register for HID device-interface hot-plug notifications so plugging
                // in or waking a Logitech receiver/mouse auto-rescans & diverts buttons.
                try
                {
                    Win32Input.DEV_BROADCAST_DEVICEINTERFACE dbi = new Win32Input.DEV_BROADCAST_DEVICEINTERFACE();
                    dbi.dbcc_size = (uint)Marshal.SizeOf(typeof(Win32Input.DEV_BROADCAST_DEVICEINTERFACE));
                    dbi.dbcc_devicetype = Win32Input.DBT_DEVTYP_DEVICEINTERFACE;
                    dbi.dbcc_reserved = 0;
                    dbi.dbcc_classguid = Win32Input.GUID_DEVINTERFACE_HID;
                    dbi.dbcc_name = 0;
                    IntPtr dbiPtr = Marshal.AllocHGlobal((int)dbi.dbcc_size);
                    try
                    {
                        Marshal.StructureToPtr(dbi, dbiPtr, false);
                        _devNotifyHandle = Win32Input.RegisterDeviceNotification(
                            this.Handle, dbiPtr, Win32Input.DEVICE_NOTIFY_WINDOW_HANDLE);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(dbiPtr);
                    }
                    if (_devNotifyHandle == IntPtr.Zero)
                    {
                        Log("RegisterDeviceNotification(HID) failed: Win32=" + Marshal.GetLastWin32Error().ToString());
                    }
                    else
                    {
                        Log("WM_DEVICECHANGE HID hot-plug listener registered.");
                    }
                }
                catch (Exception dnEx)
                {
                    Log("RegisterDeviceNotification error: " + dnEx.Message);
                }

                _isRunning = true;
                Log("RawInputListener registered (mouse + consumer + vendor HID).");
                return true;
            }
            catch (Exception e)
            {
                Log("RawInputListener register failed: " + e.Message);
                return false;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Win32Input.WM_INPUT)
            {
                try { HandleRawInput(m.LParam); }
                catch (Exception e) { Log("WM_INPUT handler error: " + e.Message); }
            }
            else if (m.Msg == Win32Input.WM_DEVICECHANGE)
            {
                long wp = m.WParam.ToInt64();
                if (_onDeviceArrival != null)
                {
                    if (wp == Win32Input.DBT_DEVICEARRIVAL || wp == Win32Input.DBT_DEVICEREMOVECOMPLETE)
                    {
                        try { _onDeviceArrival(true); }
                        catch (Exception e) { Log("WM_DEVICECHANGE handler error: " + e.Message); }
                    }
                    else if (wp == Win32Input.DBT_DEVNODES_CHANGED)
                    {
                        try { _onDeviceArrival(false); }
                        catch (Exception e) { Log("WM_DEVICECHANGE handler error: " + e.Message); }
                    }
                }
            }
            base.WndProc(ref m);
        }

        private void HandleRawInput(IntPtr hRawInput)
        {
            uint headerSize = (uint)Marshal.SizeOf(typeof(Win32Input.RAWINPUTHEADER));
            uint dwSize = 0;
            // First call: query the required buffer size.
            uint q = Win32Input.GetRawInputData(hRawInput, Win32Input.RID_INPUT, IntPtr.Zero, ref dwSize, headerSize);
            if (q != 0 || dwSize == 0 || dwSize > 64 * 1024) return;

            IntPtr buf = Marshal.AllocHGlobal((int)dwSize);
            try
            {
                uint got = Win32Input.GetRawInputData(hRawInput, Win32Input.RID_INPUT, buf, ref dwSize, headerSize);
                if (got != dwSize) return;

                Win32Input.RAWINPUTHEADER header = (Win32Input.RAWINPUTHEADER)Marshal.PtrToStructure(buf, typeof(Win32Input.RAWINPUTHEADER));
                IntPtr dataPtr = new IntPtr(buf.ToInt64() + headerSize);

                if (header.dwType == Win32Input.RIM_TYPEMOUSE)
                {
                    if (_onLogitechMouseActivity != null && IsLogitechDevice(header.hDevice))
                    {
                        _onLogitechMouseActivity();
                    }
                    Win32Input.RAWMOUSE rm = (Win32Input.RAWMOUSE)Marshal.PtrToStructure(dataPtr, typeof(Win32Input.RAWMOUSE));
                    if (_onRawMouseMove != null && (rm.lLastX != 0 || rm.lLastY != 0))
                    {
                        _onRawMouseMove(rm.usFlags, rm.lLastX, rm.lLastY);
                    }
                    ushort bf = rm.usButtonFlags;
                    if ((bf & Win32Input.RI_MOUSE_BUTTON_4_DOWN) != 0 && _onMouseExtraButton != null)
                        _onMouseExtraButton(MmfConfig.ButtonBack, true);
                    if ((bf & Win32Input.RI_MOUSE_BUTTON_4_UP) != 0 && _onMouseExtraButton != null)
                        _onMouseExtraButton(MmfConfig.ButtonBack, false);
                    if ((bf & Win32Input.RI_MOUSE_BUTTON_5_DOWN) != 0 && _onMouseExtraButton != null)
                        _onMouseExtraButton(MmfConfig.ButtonForward, true);
                    if ((bf & Win32Input.RI_MOUSE_BUTTON_5_UP) != 0 && _onMouseExtraButton != null)
                        _onMouseExtraButton(MmfConfig.ButtonForward, false);
                    if (_onRawWheel != null)
                    {
                        if ((bf & Win32Input.RI_MOUSE_WHEEL) != 0)
                            _onRawWheel(header.hDevice, rm.ulExtraInformation, unchecked((short)rm.usButtonData), false);
                        if ((bf & Win32Input.RI_MOUSE_HWHEEL) != 0)
                            _onRawWheel(header.hDevice, rm.ulExtraInformation, unchecked((short)rm.usButtonData), true);
                    }
                }
                else if (header.dwType == Win32Input.RIM_TYPEKEYBOARD)
                {
                    bool frozenNow = (_isPointerFrozen != null && _isPointerFrozen());
                    bool watch = (_shouldWatchUndivertedShortcut != null && _shouldWatchUndivertedShortcut())
                        || InputDebugStream.Enabled;
                    if (!watch && !frozenNow) return;
                    Win32Input.RAWKEYBOARD rk = (Win32Input.RAWKEYBOARD)Marshal.PtrToStructure(dataPtr, typeof(Win32Input.RAWKEYBOARD));
                    if (frozenNow && (rk.Flags & Win32Input.RI_KEY_BREAK) == 0 && rk.VKey == Win32Input.VK_ESCAPE)
                    {
                        if (_onEscapeKeyDown != null) _onEscapeKeyDown();
                        if (!watch) return;
                    }
                    if (watch && (rk.Flags & Win32Input.RI_KEY_BREAK) == 0 && rk.VKey == Win32Input.VK_TAB && IsLogitechDevice(header.hDevice))
                    {
                        bool ctrl = (Win32Input.GetAsyncKeyState(Win32Input.VK_CONTROL) & 0x8000) != 0;
                        bool alt = (Win32Input.GetAsyncKeyState(Win32Input.VK_MENU) & 0x8000) != 0;
                        bool win = (Win32Input.GetAsyncKeyState(Win32Input.VK_LWIN) & 0x8000) != 0;
                        if ((ctrl && alt) || win)
                        {
                            if (_onUndivertedShortcut != null)
                            {
                                _onUndivertedShortcut((ctrl && alt) ? "Ctrl+Alt+Tab" : "Win+Tab");
                            }
                        }
                    }
                }
                else if (header.dwType == Win32Input.RIM_TYPEHID)
                {
                    Win32Input.RAWHIDHEADER hid = (Win32Input.RAWHIDHEADER)Marshal.PtrToStructure(dataPtr, typeof(Win32Input.RAWHIDHEADER));
                    if (hid.dwSizeHid == 0 || hid.dwCount == 0) return;
                    if (hid.dwSizeHid > 1024 || hid.dwCount > 64) return;
                    int hidHeaderSize = Marshal.SizeOf(typeof(Win32Input.RAWHIDHEADER));
                    IntPtr reportPtr = new IntPtr(dataPtr.ToInt64() + hidHeaderSize);
                    int reportLen = (int)hid.dwSizeHid;
                    byte[] report = new byte[reportLen];
                    Marshal.Copy(reportPtr, report, 0, reportLen);

                    // Build a hex string of the first report for live detection logs.
                    System.Text.StringBuilder sb = new System.Text.StringBuilder(reportLen * 3);
                    for (int i = 0; i < reportLen; i++)
                    {
                        if (i > 0) sb.Append(' ');
                        sb.Append(report[i].ToString("X2"));
                    }
                    string rawHex = sb.ToString();

                    // Ignore Logitech HID++ reports entirely. The HID++ transport
                    // uses report ids 0x10 (short), 0x11 (long) and 0x12 (very
                    // long); its keep-alive / error packets (e.g.
                    // [10 01 8F 0B 3E 09 00]) carry a non-zero second byte every
                    // ~25s with zero user input, which the old first-non-zero-byte
                    // heuristic mistook for a button press.
                    if (reportLen > 0 && (report[0] == 0x10 || report[0] == 0x11 || report[0] == 0x12))
                        return;

                    // Report byte 0 is the report id; the first non-zero usage byte
                    // after it is the currently pressed usage (0 == idle).
                    ushort currUsage = 0;
                    for (int i = 1; i < reportLen; i++)
                    {
                        if (report[i] != 0) { currUsage = report[i]; break; }
                    }

                    // Require a genuine idle -> pressed transition per source
                    // device so a repeated/unchanged telemetry packet never fires.
                    long devKey = header.hDevice.ToInt64();
                    ushort prevUsage = 0;
                    if (_prevHidUsage.ContainsKey(devKey))
                        prevUsage = _prevHidUsage[devKey];
                    _prevHidUsage[devKey] = currUsage;

                    if (prevUsage == 0 && currUsage != 0 && _onHidUsage != null)
                        _onHidUsage(0x0C, currUsage, rawHex);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _isRunning = false;
            if (_devNotifyHandle != IntPtr.Zero)
            {
                try { Win32Input.UnregisterDeviceNotification(_devNotifyHandle); }
                catch { }
                _devNotifyHandle = IntPtr.Zero;
            }
            try { DestroyHandle(); }
            catch { }
        }
    }

    internal static class Program
    {
        private static volatile IPtpTransport _ptp;
        private static readonly object _ptpSwitchLock = new object();
        private static readonly object _ptpDesiredLock = new object();
        private static string _desiredPtpBackend = "auto";
        private static bool _ptpSwitchWorkerRunning;
        private static bool _ptpSwitchForceReopen;
        private static volatile bool _shuttingDown;
        private static volatile string _activePtpBackend = "SmoothWheel";
        private static string _lastRequestedPtpBackend = "auto";
        private static volatile string _ptpBackendDiagNote = "";
        private static string _cliPtpBackendOverride;
        public static string ActivePtpBackend { get { return _activePtpBackend; } }
        private static PtpScrollSession _scroll;
        private static PtpGestureSession _gestures;
        private static ExposeOverlay _expose;
        private static AudioController _audio;
        private static AudioDeviceSwitcher _audioSwitcher;
        private static BrightnessController _brightness;
        private static SmartZoomController _smartZoom;
        private static HudOverlay _hud;
        private static PointerFreeze _pointerFreeze;
        private static readonly ProfileManager _profileManager = new ProfileManager();
        private static ScrollAnalyzer _analyzer = new ScrollAnalyzer();
        private static DragInertiaEngine _inertia = new DragInertiaEngine();
        private static DragInertiaEngine _mediaFlywheel = new DragInertiaEngine();
        private static DragInertiaEngine _rzInertia = new DragInertiaEngine();
        private static DragInertiaEngine _ncInertia = new DragInertiaEngine();

        static Program()
        {
            // Keep Volume/Brightness flywheel, RotateZoom fling, and Notification Center
            // strictly locked to exact macOS DragInertiaEngine.m constants (a=30, b=0.7,
            // vs=1.5, flywheelDrag=0.96) decoupled from scroll InertiaStrength.
            _mediaFlywheel.SetFixedMacOsDragLaw(true);
            _rzInertia.SetFixedMacOsDragLaw(true);
            _ncInertia.SetFixedMacOsDragLaw(true);
        }
        private static SmoothWheelSession _smoothWheel;
        private static RemapEngine _remap;
        private static MmfTrayApp _tray;
        private static readonly AppCache _appCache = new AppCache();

        // Shipping services (only initialized during live tray runs; never started
        // in CLI diagnostic/test or --headless invocations).
        private static TelemetryClient _telemetry;
        private static AutoUpdater _updater;
        private static readonly object _shippingSyncLock = new object();
        private static string _lastAppliedUpdateChannel = "stable";
        private static bool _lastAppliedAutoCheck = true;
        private static string _lastAppliedCustomAppcastUrl = "";
        private static bool _lastAppliedTelemetryEnabled = true;
        private static string _lastAppliedTelemetryEndpointUrl = "";
        private static UpdateStateKind _lastLoggedUpdateState = UpdateStateKind.Idle;

        // Live config, swapped atomically by the ConfigChanged handler. volatile
        // so the hook thread always sees the newest reference.
        private static volatile MmfConfig _config;
        private static volatile bool _gamingModePaused;
        private static volatile bool _freezeSawRawRelative;

        private static Win32Input.LowLevelMouseProc _hookProc;
        private static IntPtr _hookHandle;
        private static bool _acceptInjected;
        private static volatile bool _firstWheelLogged;
        private static double _wheelAccumY;
        private static double _wheelAccumX;

        // --- Button chord state machine ---
        // A single button (Middle / Back / Forward) may be held at a time for a
        // chord. We track which one, whether it has already acted as a
        // scroll-chord or drag (so the release becomes a no-op instead of a
        // click), and the drag anchor / accumulated movement.
        private static volatile bool _btnDown;
        // volatile: read lock-free on HookCallback (WH_MOUSE_LL) while OnRawWheelPacket
        // and button handlers mutate it under _btnLock; volatile avoids a torn/stale
        // read without adding blocking lock contention in the hook.
        private static volatile int _btnWhichId;
        private static ushort _btnWhichCid;
        private static readonly object _btnLock = new object();
        private static int _btnDownX, _btnDownY;
        private static int _btnLastX, _btnLastY;
        private static int _btnTotalDx, _btnTotalDy;
        private static bool _btnUsedAsChord;        // scrolled, dragged, held, or ModTap while held
        private static bool _btnUsedAsScrollChord;  // Fix B: strict mutual exclusion vs SmoothPanScroll/drag
        private static bool _btnDragTriggered;      // discrete drag trigger already fired
        private static ButtonRemap _btnActiveRemap; // resolved (global or per-app override) for active hold
        private static bool _btnHoldFired;
        private static long _btnHoldGen;
        private static System.Threading.Timer _btnHoldTimer;

        // Multi-click (DoubleClick / TripleClick) pending dispatch state (zero delay when unbound).
        private static readonly object _multiClickLock = new object();
        private static int _mcButtonId;
        private static int _mcCount;
        private static long _mcLastUpMs;
        private static long _mcGen;
        private static System.Threading.Timer _mcTimer;

        // ModTap primary-button modifier layer swallow latches.
        private static volatile bool _modTapLeftSwallowed;
        private static volatile bool _modTapRightSwallowed;

        // Media Flywheel (Volume / Brightness / Combo) & RotateZoom drag state.
        private static readonly object _mediaDragLock = new object();
        private static RemapAction _mediaDragMode = RemapAction.None;
        private static bool _mediaAxisLocked;
        private static bool _mediaIsVertical;
        private static double _mediaAccumX;
        private static double _mediaAccumY;
        private static long _mediaLastActiveTicks;
        private static int _mediaAnchorX, _mediaAnchorY;
        private static bool _mediaFlywheelStarted;
        private const double MediaAxisDecisionPx = 6.0;
        private const double MediaAxisSwitchPauseSec = 0.20;
        private const double MediaAxisSwitchRatio = 3.0;
        // Exact macOS ScrollOutputUtility.m:368, 410, 491 4x responsiveness multiplier
        // for Brightness drag (Volume stays 1.0x).
        private const float BrightnessDragMultiplier = 4.0f;

        private static bool _rzDragActive;
        private static volatile bool _rzFlingActive;
        private static bool _rzRotateStarted;
        private static bool _rzZoomStarted;
        private static double _rzSnapAccumDeg;
        private static double _rzTotalAngleDeg;
        private static double _rzFallbackZoomAccum;
        private static long _rzLastFlingHudTicks;

        // NotificationCenter edge-drag & MiddleButtonDrag state (macOS
        // ModifiedDragOutputNotificationCenter.m:131-249 flick + offset parity).
        private static bool _ncDragFired;
        private static bool _ncIsOpen;
        private static double _ncOffset;
        private static double _ncLastDelta;
        private static long _ncLastMoveTicks;
        private static double _ncScreenWidthDip = 1920.0;
        private static bool _middleDragDownSent;
        private const double NotificationEdgeThresholdPx = 50.0;
        private const double NotificationFlingDeltaThreshold = 0.008;
        private const double FlickIdleMaxSec = 0.080;

        // ArrowKeysVertical scroll-chord state.
        private static int _arrowVAccumUnits;
        private static int _arrowVLastSign;
        private static long _arrowVLastTicks;
        private static long _btnDragGen;
        private static int _btnDragAxis;       // 0=unlocked, 1=Horizontal, 2=VerticalUp, 3=VerticalDown
        private static RemapAction _btnDragActionActive = RemapAction.None;
        private static double _btnDragLastProgress;
        private static long _btnDragLastProgressTicks;
        private static double _btnDragVel;
        private static bool _btnDragClosingExpose;
        private static bool _btnDragIgnoreExpose;
        private static volatile bool _exposeOpenedAsAppOnly;
        private static double _btnDpiScale = 1.0;
        private static bool _vdDragActive;
        private static bool _vdFallbackFired;
        private static long _vdFallbackLastPostTicks;
        private static int _vdTotalDxEff;
        private const double VdFallbackCooldownSec = 0.35;
        private static bool _pinchDragActive;
        private static double _pinchFallbackAccumPx;
        private static long _btnLastReleasedGen;
        private static double _btnLastReleasedProgress;
        private static double _btnLastReleasedVel;
        private static bool _btnLastReleasedClosingExpose;

        // SmoothWheel direction-reversal tracking (covers both precise and non-precise modes).
        private static int _lastSwSignX;
        private static int _lastSwSignY;

        // SmoothPanScroll release-inertia routing snapshot.
        private static ScrollMode _panMode = ScrollMode.Ptp;
        private static double _panSpeed = 1.0;
        private static bool _panDisableAll;

        // WindowMove drag state.
        private static IntPtr _moveWinHwnd = IntPtr.Zero;
        private static Win32Input.RECT _moveWinStartRect;
        private static bool _moveWinActive;

        // WindowResize scroll-chord state (tracks target rect to avoid stale GetWindowRect vs SWP_ASYNCWINDOWPOS).
        private static IntPtr _resizeWinHwnd = IntPtr.Zero;
        private static Win32Input.RECT _resizeTargetRect;
        private static bool _resizeHasTargetRect;
        private static int _resizeAccumUnits;
        private static int _resizeLastSign;

        // AppSwitcher (Alt+Tab scrub) scroll-chord state -- Alt MUST always release on button up / cancel / shutdown.
        private static readonly object _altSwitcherLock = new object();
        private static volatile bool _altSwitcherHeld;
        private static int _altSwitcherGen;
        private static int _altSwitcherTriggerBtnId;
        private static int _altSwitcherAccumUnits;
        private static int _altSwitcherLastSign;
        private static long _altSwitcherLastTicks;
        private static System.Threading.Timer _altWatchdogTimer;

        // Alt+Wheel menu-bar mask throttle (QA S9 fix): injecting an unassigned VK
        // (0xE8) while Alt is held cancels Windows' bare-Alt SC_KEYMENU trap when
        // Alt is later released after Alt+Scroll (AltWheelPrecise).
        private const ushort VkMenuMask = 0xE8;
        private const int AltMaskMinGapMs = 120;
        private static long _lastAltMaskTicks;

        // Async logger state for --run mode: keeps WH_MOUSE_LL completely free of
        // synchronous Console.WriteLine / file I/O (P0-6) and caps unbounded live log growth (P2-5).
        private static readonly object _logLock = new object();
        private static readonly System.Collections.Generic.Queue<string> _logQueue = new System.Collections.Generic.Queue<string>(256);
        private static AutoResetEvent _logWake;
        private static Thread _logThread;
        private static volatile bool _asyncLogActive;
        private static volatile bool _asyncLogStop;
        private static long _asyncLogBytesWritten;
        private const long MaxAsyncLogBytes = 2L * 1024L * 1024L;
        private static bool _asyncLogCappedNoted;

        // ArrowKeys scroll-chord state.
        private static int _arrowAccumUnits;
        private static int _arrowLastSign;
        private static long _arrowLastTicks;

        // Pointer acceleration (SPI_GETMOUSE / SPI_SETMOUSE) tracking.
        private static readonly object _ptrAccelLock = new object();
        private static bool _hasSavedMouseThresh;
        private static int _origMouseThresh1;
        private static int _origMouseThresh2;
        private static int _origMouseSpeed;
        private static bool _pointerAccelDisabledApplied;

        // Horizontal drag sample ring (~60 ms window) for smooth Virtual Desktop flick velocity.
        private const int VdSampleCap = 16;
        private static readonly long[] _vdSampleTicks = new long[VdSampleCap];
        private static readonly int[] _vdSampleDx = new int[VdSampleCap];
        private static int _vdSampleHead;
        private static int _vdSampleCount;
        private const int DragThresholdPx = 8;
        private const int FourWayDeadzonePx = 16;
        private const double ExposeFullDragPx = 220.0;
        private const double VdFallbackDragThresholdPx = 60.0;
        private const double VdFallbackReleaseThresholdPx = 24.0;

        // --- Logitech HID++ runtime + button-capture state ---
        // The Settings UI can request a one-shot capture of the next physical
        // button press (Win32 extra button or diverted Logitech CID) so a user
        // can bind a button by clicking it. _captureCallback is set while a
        // capture is armed; TryConsumeCapture consumes the next press exactly
        // once. _capturedWin32BtnId tracks a swallowed Win32 button-down so the
        // matching up is also swallowed and never reaches the app.
        private static LogitechHidppRuntime _logitech;
        private static Action<int, ushort, string> _captureCallback;
        private static int _capturedWin32BtnId = -1;

        // --- Horizontal wheel tilt (WM_MOUSEHWHEEL) remap debounce ---
        // A tilt wheel fires repeated WM_MOUSEHWHEEL events while held; debounce so
        // a remapped tilt action (e.g. BrowserBack) runs once per ~180ms instead
        // of spamming. _tiltLastId / _tiltLastTicks track the last executed tilt.
        private const int TiltDebounceMs = 180;
        private static int _tiltLastId = -1;
        private static long _tiltLastTicks;

        // Tilt wheel pseudo-button ids (horizontal wheel left/right).
        private const int ButtonTiltLeft = 6;
        private const int ButtonTiltRight = 7;

        // --- Raw Input listener (WM_INPUT extra-button detector + wheel echo correlation) ---
        private static RawInputListener _rawInput;

        // Snapshot of a non-injected wheel message swallowed by WH_MOUSE_LL while
        // waiting (~0.1-1 ms) for WM_INPUT to verify hDevice != 0 (real mouse) vs
        // hDevice == 0 (Windows 11 25H2 PTP -> WM_MOUSEWHEEL synthesized echo).
        private sealed class SwallowedWheelEntry
        {
            public bool FromHWheel;
            public short RawDelta;
            public long QpcTicks;
            public int CursorX;
            public int CursorY;
            public bool IsInjected;
            public bool GloballyEnabled;
            public bool ScrollActive;
            public bool IsHorizontal;
            public bool IsPreciseMod;
            public bool IsSwiftMod;
            public bool ShouldSuppressAltMenu;
            public ScrollMode Mode;
            public bool Invert;
            public double Speed;
            public bool DisableAll;
            public bool IsTiltRemap;
            public int TiltId;
            public string TiltName;
            public ButtonRemap TiltRemap;
            public bool IsButtonChord;
            public bool IsSwallowOnly;
            public bool IsPassThroughSentinel;
            public int HeldBtnId;
            public ushort HeldBtnCid;
            public RemapAction ScrollAction;
            public string AppName;
        }

        private const int SwallowedWheelMaxCap = 128;
        private const double SwallowedWheelMatchAgeSec = 0.250;
        // Tighter match window for hDevice==0/extraInfo==0 synthesized echoes so a
        // delayed echo cannot steal a stale queued real mouse tick.
        private const double SwallowedWheelEchoMatchAgeSec = 0.120;
        // On real-mouse pass-through (e.g. switching onto a Native window), drop
        // orphaned unmatched non-sentinel entries older than 80 ms so they can
        // never be stolen and dispatched by the Native window's WM_INPUT. Kept at
        // 80 ms (not 60) so a brief GC/UI stall in RawInputListener never evicts a
        // still-valid queued hardware wheel/chord entry before WM_INPUT arrives.
        private const double SwallowedWheelStaleOnPassThroughSec = 0.080;
        private const double SwallowedWheelPruneAgeSec = 0.500;
        private static readonly object _swallowedWheelLock = new object();
        private static readonly List<SwallowedWheelEntry> _swallowedWheelQueue = new List<SwallowedWheelEntry>(SwallowedWheelMaxCap);
        private static readonly double _swallowedWheelSecPerTick = 1.0 / (double)System.Diagnostics.Stopwatch.Frequency;
        private static int _pendingChordWheelCount;
        private static long _ptpEchoPassCount;
        private static long _ptpEchoBurstCount;
        private static long _ptpEchoLastBurstMs;
        private static long _ptpEchoLastLogMs;

        // UIPI elevation detection for SyntheticTouchpad pass-through on elevated Admin windows.
        private struct PidElevationEntry
        {
            public bool IsElevated;
            public long StampMs;
        }

        private const int ElevationCacheMaxEntries = 256;
        private const long ElevationCacheTtlMs = 10000;
        private static readonly bool _isCurrentProcessElevated = DetectCurrentProcessElevated();
        private static readonly uint _currentPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        private static readonly object _pidElevationLock = new object();
        private static readonly Dictionary<uint, PidElevationEntry> _pidElevationCache = new Dictionary<uint, PidElevationEntry>(64);
        private static long _uipiLastLogMs;

        private static bool IsTokenElevated(IntPtr hProcess, out int err)
        {
            err = 0;
            IntPtr hToken = IntPtr.Zero;
            if (!Win32Input.OpenProcessToken(hProcess, Win32Input.TOKEN_QUERY, out hToken))
            {
                err = Marshal.GetLastWin32Error();
                return false;
            }
            try
            {
                Win32Input.TOKEN_ELEVATION te;
                int retLen = 0;
                if (Win32Input.GetTokenInformation(
                    hToken,
                    Win32Input.TokenElevation,
                    out te,
                    Marshal.SizeOf(typeof(Win32Input.TOKEN_ELEVATION)),
                    out retLen))
                {
                    return te.TokenIsElevated != 0;
                }
                err = Marshal.GetLastWin32Error();
                return false;
            }
            finally
            {
                Win32Input.CloseHandle(hToken);
            }
        }

        private static bool DetectCurrentProcessElevated()
        {
            try
            {
                int err;
                return IsTokenElevated(Win32Input.GetCurrentProcess(), out err);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsWindowProcessElevatedAtPoint(int x, int y)
        {
            try
            {
                Win32Input.POINT pt;
                pt.x = x;
                pt.y = y;
                IntPtr hwnd = Win32Input.WindowFromPoint(pt);
                if (hwnd == IntPtr.Zero) return false;
                uint pid;
                Win32Input.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0 || pid == _currentPid) return false;

                long nowMs = NowMs();
                lock (_pidElevationLock)
                {
                    PidElevationEntry cached;
                    if (_pidElevationCache.TryGetValue(pid, out cached))
                    {
                        long age = nowMs - cached.StampMs;
                        if (age >= 0 && age < ElevationCacheTtlMs)
                        {
                            return cached.IsElevated;
                        }
                    }
                }

                bool elevated = false;
                IntPtr hProc = Win32Input.OpenProcess(Win32Input.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero)
                {
                    elevated = (Marshal.GetLastWin32Error() == Win32Input.ERROR_ACCESS_DENIED);
                }
                else
                {
                    try
                    {
                        int tokErr;
                        elevated = IsTokenElevated(hProc, out tokErr);
                        if (!elevated && tokErr == Win32Input.ERROR_ACCESS_DENIED)
                        {
                            elevated = true;
                        }
                    }
                    finally
                    {
                        Win32Input.CloseHandle(hProc);
                    }
                }

                lock (_pidElevationLock)
                {
                    if (_pidElevationCache.Count >= ElevationCacheMaxEntries)
                    {
                        _pidElevationCache.Clear();
                    }
                    PidElevationEntry next;
                    next.IsElevated = elevated;
                    next.StampMs = nowMs;
                    _pidElevationCache[pid] = next;
                }
                return elevated;
            }
            catch
            {
                return false;
            }
        }

        private static bool HasPendingButtonChordWheel()
        {
            return Thread.VolatileRead(ref _pendingChordWheelCount) > 0;
        }

        private static void EnqueueSwallowedWheel(SwallowedWheelEntry entry)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            entry.QpcTicks = now;
            lock (_swallowedWheelLock)
            {
                PruneSwallowedWheelLocked(now);
                while (_swallowedWheelQueue.Count >= SwallowedWheelMaxCap)
                {
                    SwallowedWheelEntry evicted = _swallowedWheelQueue[0];
                    _swallowedWheelQueue.RemoveAt(0);
                    if (evicted.IsButtonChord && _pendingChordWheelCount > 0)
                        _pendingChordWheelCount--;
                }
                _swallowedWheelQueue.Add(entry);
                if (entry.IsButtonChord)
                    _pendingChordWheelCount++;
            }
        }

        // On Windows, WH_MOUSE_LL runs synchronously inside input dispatch before
        // WM_INPUT is delivered to user-mode message loops (including synthesized
        // Win11 25H2 PTP -> WM_MOUSEWHEEL echoes). Calling EnqueueSwallowedWheel /
        // EnqueuePassThroughSentinel synchronously inside HookCallback BEFORE
        // returning (IntPtr)1 or calling CallNextHookEx guarantees FIFO ordering.
        private static void EnqueuePassThroughSentinel(bool fromHWheel, short rawDelta, bool isInjected)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            SwallowedWheelEntry sentinel = new SwallowedWheelEntry();
            sentinel.FromHWheel = fromHWheel;
            sentinel.RawDelta = rawDelta;
            sentinel.IsPassThroughSentinel = true;
            sentinel.IsInjected = isInjected;
            sentinel.QpcTicks = now;
            lock (_swallowedWheelLock)
            {
                PruneSwallowedWheelLocked(now);
                if (!isInjected)
                {
                    for (int i = _swallowedWheelQueue.Count - 1; i >= 0; i--)
                    {
                        SwallowedWheelEntry e = _swallowedWheelQueue[i];
                        if (!e.IsPassThroughSentinel)
                        {
                            double ageSec = (now - e.QpcTicks) * _swallowedWheelSecPerTick;
                            if (ageSec > SwallowedWheelStaleOnPassThroughSec)
                            {
                                _swallowedWheelQueue.RemoveAt(i);
                                if (e.IsButtonChord && _pendingChordWheelCount > 0)
                                    _pendingChordWheelCount--;
                            }
                        }
                    }
                }
                while (_swallowedWheelQueue.Count >= SwallowedWheelMaxCap)
                {
                    SwallowedWheelEntry evicted = _swallowedWheelQueue[0];
                    _swallowedWheelQueue.RemoveAt(0);
                    if (evicted.IsButtonChord && _pendingChordWheelCount > 0)
                        _pendingChordWheelCount--;
                }
                _swallowedWheelQueue.Add(sentinel);
            }
        }

        private static SwallowedWheelEntry TryPopSwallowedWheel(bool fromHWheel, short rawDelta, bool isZeroDevice)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            lock (_swallowedWheelLock)
            {
                PruneSwallowedWheelLocked(now);
                int matchIdx = -1;
                if (isZeroDevice)
                {
                    // Prefer matching a third-party untagged SendInput sentinel first so
                    // an unrelated injected event never steals a queued real mouse tick.
                    for (int i = 0; i < _swallowedWheelQueue.Count; i++)
                    {
                        SwallowedWheelEntry e = _swallowedWheelQueue[i];
                        if (e.IsPassThroughSentinel && e.IsInjected && e.FromHWheel == fromHWheel && e.RawDelta == rawDelta)
                        {
                            double ageSec = (now - e.QpcTicks) * _swallowedWheelSecPerTick;
                            if (ageSec <= SwallowedWheelMatchAgeSec)
                            {
                                matchIdx = i;
                                break;
                            }
                        }
                    }
                    // Next, match a swallowed non-sentinel entry using a tighter age
                    // window (Win11 25H2 PTP synthesized echo re-emission). Never match
                    // a real-hardware pass-through sentinel as an echo.
                    if (matchIdx < 0)
                    {
                        for (int i = 0; i < _swallowedWheelQueue.Count; i++)
                        {
                            SwallowedWheelEntry e = _swallowedWheelQueue[i];
                            if (e.IsPassThroughSentinel) continue;
                            // A zero-device PTP echo must never steal a queued hardware
                            // button-chord or tilt-remap entry (that would wrongly
                            // decrement _pendingChordWheelCount and drop a real gesture).
                            if (e.IsButtonChord || e.IsTiltRemap) continue;
                            if (e.FromHWheel == fromHWheel && e.RawDelta == rawDelta)
                            {
                                double ageSec = (now - e.QpcTicks) * _swallowedWheelSecPerTick;
                                if (ageSec <= SwallowedWheelEchoMatchAgeSec)
                                {
                                    matchIdx = i;
                                    break;
                                }
                            }
                        }
                    }
                }
                else
                {
                    // Real hardware mouse (hDevice != 0): match oldest real entry or
                    // hardware pass-through sentinel in FIFO order, skipping injected
                    // third-party SendInput sentinels.
                    for (int i = 0; i < _swallowedWheelQueue.Count; i++)
                    {
                        SwallowedWheelEntry e = _swallowedWheelQueue[i];
                        if (e.IsPassThroughSentinel && e.IsInjected) continue;
                        if (e.FromHWheel == fromHWheel && e.RawDelta == rawDelta)
                        {
                            double ageSec = (now - e.QpcTicks) * _swallowedWheelSecPerTick;
                            if (ageSec <= SwallowedWheelMatchAgeSec)
                            {
                                matchIdx = i;
                                break;
                            }
                        }
                    }
                }
                if (matchIdx >= 0)
                {
                    SwallowedWheelEntry popped = _swallowedWheelQueue[matchIdx];
                    _swallowedWheelQueue.RemoveAt(matchIdx);
                    if (popped.IsButtonChord && _pendingChordWheelCount > 0)
                        _pendingChordWheelCount--;
                    return popped;
                }
            }
            return null;
        }

        private static void PruneSwallowedWheelLocked(long nowTicks)
        {
            int removeCount = 0;
            while (removeCount < _swallowedWheelQueue.Count)
            {
                double ageSec = (nowTicks - _swallowedWheelQueue[removeCount].QpcTicks) * _swallowedWheelSecPerTick;
                if (ageSec > SwallowedWheelPruneAgeSec)
                {
                    if (_swallowedWheelQueue[removeCount].IsButtonChord && _pendingChordWheelCount > 0)
                        _pendingChordWheelCount--;
                    removeCount++;
                }
                else break;
            }
            if (removeCount > 0) _swallowedWheelQueue.RemoveRange(0, removeCount);
        }

        private static void ClearSwallowedWheelQueue()
        {
            lock (_swallowedWheelLock)
            {
                _swallowedWheelQueue.Clear();
                _pendingChordWheelCount = 0;
            }
        }

        private static void OnRawWheelPacket(IntPtr hDevice, uint extraInfo, short rawDelta, bool fromHWheel)
        {
            if (rawDelta == 0) return;

            // Ignore our own SendInput(MagicTag) and any tagged third-party SendInput
            // completely BEFORE touching _swallowedWheelQueue so they can never steal
            // a queued real mouse tick.
            if (hDevice == IntPtr.Zero && extraInfo != 0)
                return;

            bool isZeroDevice = (hDevice == IntPtr.Zero);
            SwallowedWheelEntry entry = TryPopSwallowedWheel(fromHWheel, rawDelta, isZeroDevice);

            // Unrelated third-party untagged SendInput matched its FIFO sentinel: drop cleanly.
            if (entry != null && entry.IsPassThroughSentinel)
                return;

            if (isZeroDevice)
            {
                // Windows 11 PTP -> WM_MOUSEWHEEL synthesized echo (extraInfo == 0):
                // NEVER route into RouteWheel / PtpScrollSession / chords. If WH_MOUSE_LL
                // swallowed it (legacy Win32 target like EDIT, including during an active
                // SmoothPanScroll drag with IsSwallowOnly == true), re-emit verbatim with MagicTag.
                if (extraInfo == 0 && entry != null)
                {
                    Win32Input.SendWheel(fromHWheel ? 0 : rawDelta, fromHWheel ? rawDelta : 0, SmoothWheelSession.MagicTag);
                    if (InputDebugStream.Enabled)
                    {
                        byte fl = (byte)(InputDebugStream.FlagPassThrough | InputDebugStream.FlagInjected);
                        if (fromHWheel) fl |= InputDebugStream.FlagHorizontal;
                        InputDebugStream.RecordIndexed(
                            InputDebugStream.SourceRawInput,
                            InputDebugStream.KindPassThrough,
                            0, 0,
                            rawDelta, 0,
                            0.0, 0.0,
                            0, 0,
                            fl,
                            InputDebugStream.TagPtpEcho);
                    }
                    long total = Interlocked.Increment(ref _ptpEchoPassCount);
                    long nowMs = NowMs();
                    if (nowMs - Interlocked.Read(ref _ptpEchoLastBurstMs) > 500)
                        Interlocked.Exchange(ref _ptpEchoBurstCount, 0);
                    Interlocked.Exchange(ref _ptpEchoLastBurstMs, nowMs);
                    long burst = Interlocked.Increment(ref _ptpEchoBurstCount);
                    long lastLog = Interlocked.Read(ref _ptpEchoLastLogMs);
                    if (burst <= 5 || (burst % 20) == 0 || (nowMs - lastLog) >= 1000)
                    {
                        Interlocked.Exchange(ref _ptpEchoLastLogMs, nowMs);
                        ScrollDebugLog.Enqueue(string.Format(
                            System.Globalization.CultureInfo.InvariantCulture,
                            "[{0}] [PTP_ECHO_PASS] msg={1} raw={2} burst={3} total={4}",
                            DateTime.Now.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture),
                            fromHWheel ? "H" : "V", rawDelta, burst, total));
                    }
                }
                return;
            }

            // Real mouse / Parallels mouse / MmfVhfMouse (hDevice != 0):
            // Dispatch only if WH_MOUSE_LL actually swallowed & enqueued this wheel event.
            if (entry != null)
            {
                ProcessSwallowedWheel(entry);
            }
        }

        private static void ProcessSwallowedWheel(SwallowedWheelEntry entry)
        {
            if (entry == null || entry.IsSwallowOnly || entry.IsPassThroughSentinel) return;

            // Catch-to-stop any active SmoothPanScroll, RotateZoom, or Media coast
            // when verified real wheel input arrives (non-blocking).
            CancelPanFling();
            _mediaFlywheel.StopFlywheel();
            CancelRotateZoomFling(true);
            if (!_btnDown && _gestures != null && _gestures.IsAutoPinchActive)
            {
                _gestures.EndPinch();
            }

            if (entry.IsTiltRemap)
            {
                ButtonRemap tiltRemap = entry.TiltRemap;
                if (tiltRemap != null && tiltRemap.ClickAction != RemapAction.None
                    && tiltRemap.ClickAction != RemapAction.DefaultPassThrough)
                {
                    long now = NowMs();
                    bool debounced = (_tiltLastId == entry.TiltId) && (now - _tiltLastTicks) < TiltDebounceMs;
                    if (!debounced)
                    {
                        _tiltLastId = entry.TiltId;
                        _tiltLastTicks = now;
                        NotifyLive(entry.TiltName);
                        if (InputDebugStream.Enabled)
                        {
                            InputDebugStream.Record(InputDebugStream.SourceWin32Hook, InputDebugStream.KindClick,
                                (short)entry.TiltId, 0, entry.RawDelta, 0, 0.0, 0.0, (byte)tiltRemap.ClickAction, 0,
                                InputDebugStream.FlagSwallowed | InputDebugStream.FlagHorizontal, "TiltRemap");
                        }
                        if (tiltRemap.ClickAction == RemapAction.StopScroll)
                        {
                            ExecuteStopScroll();
                        }
                        else if (_remap != null)
                        {
                            _remap.ExecuteClick(tiltRemap.ClickAction, tiltRemap.ClickShortcutVk, tiltRemap.ClickShortcutMods);
                        }
                    }
                }
                return;
            }

            if (entry.IsButtonChord)
            {
                bool sameHeld = false;
                ushort heldCid = entry.HeldBtnCid;
                bool disarmAccidentalPan = false;
                lock (_btnLock)
                {
                    if (_btnDown && _btnWhichId == entry.HeldBtnId)
                    {
                        sameHeld = true;
                        _btnUsedAsChord = true;
                        _btnUsedAsScrollChord = true;
                        CancelHoldTimerLocked();
                        heldCid = _btnWhichCid;
                        if (_btnDragActionActive == RemapAction.SmoothPanScroll)
                        {
                            _btnDragTriggered = false;
                            _btnDragActionActive = RemapAction.None;
                            _btnDragAxis = 0;
                            disarmAccidentalPan = true;
                        }
                    }
                }
                if (disarmAccidentalPan)
                {
                    _inertia.Cancel();
                    if (_scroll != null)
                    {
                        _scroll.EndPanHold();
                        _scroll.CancelPending();
                    }
                    UnfreezePointer();
                }

                if (InputDebugStream.Enabled)
                {
                    byte fl = InputDebugStream.FlagSwallowed;
                    if (entry.FromHWheel) fl |= InputDebugStream.FlagHorizontal;
                    if (heldCid != 0) fl |= InputDebugStream.FlagDiverted;
                    InputDebugStream.Record(InputDebugStream.SourceOutputAction, InputDebugStream.KindScrollChord,
                        (short)entry.HeldBtnId, heldCid, entry.RawDelta, 0, 0.0, 0.0, (byte)entry.ScrollAction, 0, fl, entry.AppName);
                }

                if (entry.ScrollAction == RemapAction.WindowResize)
                {
                    HandleWindowResizeChord(entry.RawDelta, entry.CursorX, entry.CursorY);
                    ScrollDebugLog.LogInput(entry.FromHWheel, entry.RawDelta, entry.IsInjected, entry.ScrollActive, "Chord", 0.0, false, false, 0.0, 0.0, 1.0, 0.0, 0.0, "WindowResize");
                    return;
                }
                if (entry.ScrollAction == RemapAction.AppSwitcher)
                {
                    if (sameHeld)
                    {
                        HandleAppSwitcherChord(entry.RawDelta, entry.HeldBtnId);
                    }
                    ScrollDebugLog.LogInput(entry.FromHWheel, entry.RawDelta, entry.IsInjected, entry.ScrollActive, "Chord", 0.0, false, false, 0.0, 0.0, 1.0, 0.0, 0.0, "AppSwitcher");
                    return;
                }
                if (entry.ScrollAction == RemapAction.ArrowKeys)
                {
                    HandleArrowKeysChord(entry.RawDelta);
                    ScrollDebugLog.LogInput(entry.FromHWheel, entry.RawDelta, entry.IsInjected, entry.ScrollActive, "Chord", 0.0, false, false, 0.0, 0.0, 1.0, 0.0, 0.0, "ArrowKeys");
                    return;
                }
                if (entry.ScrollAction == RemapAction.ArrowKeysVertical)
                {
                    HandleArrowKeysVerticalChord(entry.RawDelta);
                    ScrollDebugLog.LogInput(entry.FromHWheel, entry.RawDelta, entry.IsInjected, entry.ScrollActive, "Chord", 0.0, false, false, 0.0, 0.0, 1.0, 0.0, 0.0, "ArrowKeysVertical");
                    return;
                }
                if (entry.ScrollAction == RemapAction.HorizontalScroll || entry.ScrollAction == RemapAction.SmoothPanScroll)
                {
                    if (!entry.DisableAll)
                        RouteWheel(entry.RawDelta, true, entry.Mode, entry.Invert, entry.Speed, entry.IsPreciseMod, entry.IsSwiftMod, entry.IsInjected, entry.ScrollActive, entry.FromHWheel);
                    else
                        ScrollDebugLog.LogInput(true, entry.RawDelta, entry.IsInjected, entry.ScrollActive, "Chord", 0.0, false, false, 0.0, 0.0, 1.0, 0.0, 0.0, "Chord");
                    return;
                }
                if (entry.ScrollAction == RemapAction.SwiftScroll || entry.ScrollAction == RemapAction.PreciseScrollChord)
                {
                    if (!entry.DisableAll)
                    {
                        bool chordSwift = (entry.ScrollAction == RemapAction.SwiftScroll) || entry.IsSwiftMod;
                        bool chordPrecise = (entry.ScrollAction == RemapAction.PreciseScrollChord) || entry.IsPreciseMod;
                        RouteWheel(entry.RawDelta, entry.FromHWheel, entry.Mode, entry.Invert, entry.Speed, chordPrecise, chordSwift, entry.IsInjected, entry.ScrollActive, entry.FromHWheel);
                    }
                    return;
                }

                _remap.ExecuteScrollChord(entry.ScrollAction, entry.RawDelta);
                ScrollDebugLog.LogInput(entry.FromHWheel, entry.RawDelta, entry.IsInjected, entry.ScrollActive, "Chord", 0.0, false, false, 0.0, 0.0, 1.0, 0.0, 0.0, "Chord");
                return;
            }

            if (entry.ShouldSuppressAltMenu)
            {
                SuppressAltMenuActivationAsync();
            }
            RouteWheel(entry.RawDelta, entry.IsHorizontal, entry.Mode, entry.Invert, entry.Speed, entry.IsPreciseMod, entry.IsSwiftMod, entry.IsInjected, entry.ScrollActive, entry.FromHWheel);
        }

        // --- Single-instance guard + reopen-Settings IPC ---
        // A machine-local mutex marks the one primary running instance. A second
        // normal launch finds the mutex already held, signals the named event, and
        // exits; the primary's background listener thread wakes on that event and
        // reopens / foregrounds the Settings window on the UI thread.
        private const string SingleInstanceMutexName = "Local\\MacMouseFix_SingleInstance";
        private const string OpenSettingsEventName = "Local\\MacMouseFix_OpenSettings";
        private const string ShutdownEventName = "Local\\MacMouseFix_Shutdown";
        private const string ReloadConfigEventName = "Local\\MacMouseFix_ReloadConfig";
        private static EventWaitHandle _openSettingsEvent;
        private static EventWaitHandle _shutdownEvent;
        private static EventWaitHandle _reloadConfigEvent;
        private static Thread _openSettingsListener;
        private static volatile bool _openSettingsListenerStop;

        // --- Throttled live-activity notifications to the tray UI ---
        private const int LiveActivityMinGapMs = 120;
        private static long _liveActivityLastTicks;
        private static readonly object _liveActivityLock = new object();

        // Monotonic millisecond clock for debounce / throttling. Environment.TickCount
        // wraps after ~49 days but the deltas we compute are tiny, so wraparound is
        // harmless here.
        private static long NowMs()
        {
            return (long)(uint)Environment.TickCount;
        }

        // Emit a throttled live-activity line to the tray so the UI feels alive on
        // button presses / captures without flooding it. Safe if the tray is null.
        private static void NotifyLive(string summary)
        {
            if (_tray == null || summary == null) return;
            long now = NowMs();
            lock (_liveActivityLock)
            {
                if (_liveActivityLastTicks != 0 && (now - _liveActivityLastTicks) < LiveActivityMinGapMs)
                    return;
                _liveActivityLastTicks = now;
            }
            try { _tray.NotifyLiveActivity(summary); }
            catch (Exception e) { Log("NotifyLiveActivity failed: " + e.Message); }
        }

        private static void StartAsyncLog()
        {
            if (_asyncLogActive) return;
            _asyncLogStop = false;
            _asyncLogBytesWritten = 0;
            _asyncLogCappedNoted = false;
            _logWake = new AutoResetEvent(false);
            _logThread = new Thread(AsyncLogLoop);
            _logThread.IsBackground = true;
            _logThread.Priority = ThreadPriority.BelowNormal;
            _logThread.Name = "MmfAsyncLog";
            _asyncLogActive = true;
            _logThread.Start();
        }

        private static void StopAsyncLog()
        {
            if (!_asyncLogActive) return;
            _asyncLogStop = true;
            AutoResetEvent w = _logWake;
            if (w != null) { try { w.Set(); } catch { } }
            Thread t = _logThread;
            bool joined = true;
            if (t != null && t.IsAlive && Thread.CurrentThread != t)
            {
                joined = t.Join(500);
            }
            _asyncLogActive = false;
            if (joined && w != null)
            {
                try { w.Dispose(); } catch { }
                _logWake = null;
            }
        }

        private static void AsyncLogLoop()
        {
            while (true)
            {
                string line = null;
                lock (_logLock)
                {
                    if (_logQueue.Count > 0) line = _logQueue.Dequeue();
                }
                if (line != null)
                {
                    try
                    {
                        if (_asyncLogBytesWritten < MaxAsyncLogBytes)
                        {
                            Console.WriteLine(line);
                            _asyncLogBytesWritten += line.Length + 2;
                        }
                        else if (!_asyncLogCappedNoted)
                        {
                            _asyncLogCappedNoted = true;
                            Console.WriteLine(string.Format("[{0:HH:mm:ss.fff}] Log cap (2 MB) reached; suppressing further live console output.", DateTime.Now));
                        }
                    }
                    catch { }
                    continue;
                }
                if (_asyncLogStop) break;
                AutoResetEvent w = _logWake;
                if (w != null)
                {
                    try { w.WaitOne(200); } catch { break; }
                }
                else break;
            }
        }

        private static void Log(string msg)
        {
            string line = string.Format("[{0:HH:mm:ss.fff}] {1}", DateTime.Now, msg);
            if (_asyncLogActive)
            {
                lock (_logLock)
                {
                    if (_logQueue.Count >= 2048) _logQueue.Dequeue();
                    _logQueue.Enqueue(line);
                }
                AutoResetEvent w = _logWake;
                if (w != null) { try { w.Set(); } catch { } }
                return;
            }
            Console.WriteLine(line);
        }

        // Live-swap the config reference when the GUI applies changes.
        private static void OnConfigChanged(MmfConfig newConfig)
        {
            if (newConfig != null)
            {
                _config = newConfig;
                // Applying config from the Settings GUI (e.g. toggling scroll
                // mode) is the action users reach for when PTP scrolling wedges.
                // Re-arm the PTP session so a health latch or a torn-down pump
                // from an earlier transient fault actually recovers, instead of
                // staying dead until the process restarts. Also clears any stuck
                // gesture state so the next wheel event starts clean.
                if (_scroll != null) _scroll.Rearm();
                _analyzer.Reset();
                _lastSwSignX = 0;
                _lastSwSignY = 0;
                if (!newConfig.Enabled || !newConfig.EnableButtons)
                {
                    ReleaseAppSwitcherAlt();
                    UnfreezePointer(false);
                    CancelPanFling();
                    _mediaFlywheel.StopFlywheel();
                    CancelRotateZoomFling(true);
                    _ncInertia.Cancel();
                }
                if (_hud != null)
                {
                    _hud.DarkMode = newConfig.DarkMode;
                }
                ApplyPointerAccelSetting(newConfig.DisablePointerAccel);
                // Push the new scroll-physics config (smoothness/speed presets,
                // precise/trackpad modes, momentum arrest, fast-scroll) into the
                // shared physics engines so a live Settings change takes effect
                // immediately without a restart. These ApplyConfig methods are
                // provided by the analyzer / scroll session / drag inertia engine.
                ApplyPhysicsConfig(_config);
                SyncShippingServicesFromConfig(newConfig);

                string reqBackend = MmfConfig.NormalizePtpBackend(newConfig.PtpBackend);
                RequestPtpBackendSwitchAsync(reqBackend);
                Log("Config: live-reloaded from Settings GUI (PTP session re-armed, physics re-applied).");

                // If the user enabled/edited a Logitech CID button while the receiver is open
                // with 0 diverted CIDs (e.g. mouse just woke), immediately probe in-place.
                LogitechHidppRuntime logi = _logitech;
                if (newConfig.Enabled && logi != null && logi.HasOpenHandles && logi.ActiveDivertedCount == 0 && HasConfiguredCidButton(newConfig))
                {
                    logi.TriggerImmediateInPlaceProbe("config-save");
                }
            }
        }

        private static bool HasConfiguredCidButton(MmfConfig cfg)
        {
            if (cfg == null || cfg.Buttons == null) return false;
            for (int i = 0; i < cfg.Buttons.Count; i++)
            {
                ButtonRemap b = cfg.Buttons[i];
                if (b != null && b.Cid != 0) return true;
            }
            return false;
        }

        private static void ApplyPointerAccelSetting(bool disableAccel)
        {
            lock (_ptrAccelLock)
            {
                try
                {
                    MmfConfig cfg = Cfg();
                    // Sync in-memory cache from persisted config (survives restarts, P0-12).
                    if (!_hasSavedMouseThresh && cfg != null && cfg.HasOrigMouseParams)
                    {
                        _origMouseThresh1 = cfg.OrigMouseThresh1;
                        _origMouseThresh2 = cfg.OrigMouseThresh2;
                        _origMouseSpeed = cfg.OrigMouseSpeed;
                        _hasSavedMouseThresh = true;
                    }

                    if (disableAccel)
                    {
                        if (_pointerAccelDisabledApplied) return;
                        int[] mouseParams = new int[3];
                        if (Win32Input.SystemParametersInfo(Win32Input.SPI_GETMOUSE, 0, mouseParams, 0))
                        {
                            if (!_hasSavedMouseThresh)
                            {
                                _origMouseThresh1 = mouseParams[0];
                                _origMouseThresh2 = mouseParams[1];
                                _origMouseSpeed = mouseParams[2];
                                _hasSavedMouseThresh = true;
                                if (cfg != null)
                                {
                                    cfg.HasOrigMouseParams = true;
                                    cfg.OrigMouseThresh1 = _origMouseThresh1;
                                    cfg.OrigMouseThresh2 = _origMouseThresh2;
                                    cfg.OrigMouseSpeed = _origMouseSpeed;
                                    // P2-2 fix: save synchronously (never on WH_MOUSE_LL;
                                    // only runs on UI/Main thread) so a stale async clone
                                    // can never overwrite a newer Settings UI edit.
                                    try { cfg.Save(); } catch { }
                                }
                            }
                            if (mouseParams[2] != 0)
                            {
                                int[] off = new int[3];
                                off[0] = 0;
                                off[1] = 0;
                                off[2] = 0;
                                bool ok = Win32Input.SystemParametersInfo(Win32Input.SPI_SETMOUSE, 0, off, Win32Input.SPIF_SENDCHANGE);
                                Log(string.Format("PointerAccel: disabled (raw linear) ok={0} saved=({1},{2},{3})",
                                    ok, _origMouseThresh1, _origMouseThresh2, _origMouseSpeed));
                            }
                            _pointerAccelDisabledApplied = true;
                        }
                    }
                    else
                    {
                        // Only restore when WE disabled it (or config persisted saved original params
                        // from a previous disabled session) so startup never mutates custom Windows settings.
                        if (!_pointerAccelDisabledApplied && !_hasSavedMouseThresh) return;
                        int t1 = _hasSavedMouseThresh ? _origMouseThresh1 : 6;
                        int t2 = _hasSavedMouseThresh ? _origMouseThresh2 : 10;
                        int spd = _hasSavedMouseThresh ? _origMouseSpeed : 1;
                        // Guard against corrupted (0, 0, 1) when restoring accel ON: use Windows default (6, 10).
                        if (spd != 0 && t1 == 0 && t2 == 0)
                        {
                            t1 = 6;
                            t2 = 10;
                        }
                        int[] restore = new int[3];
                        restore[0] = t1;
                        restore[1] = t2;
                        restore[2] = spd;
                        bool ok = Win32Input.SystemParametersInfo(Win32Input.SPI_SETMOUSE, 0, restore, Win32Input.SPIF_SENDCHANGE);
                        // New P1-1 fix: clear saved-params latches and persisted flag once restored
                        // so subsequent unrelated Settings edits do not keep calling SPI_SETMOUSE
                        // and overwriting Windows Control Panel mouse settings.
                        _pointerAccelDisabledApplied = false;
                        _hasSavedMouseThresh = false;
                        if (cfg != null && cfg.HasOrigMouseParams)
                        {
                            cfg.HasOrigMouseParams = false;
                            cfg.OrigMouseThresh1 = 0;
                            cfg.OrigMouseThresh2 = 0;
                            cfg.OrigMouseSpeed = 0;
                            try { cfg.Save(); } catch { }
                        }
                        Log(string.Format("PointerAccel: restored ok={0} params=({1},{2},{3})",
                            ok, restore[0], restore[1], restore[2]));
                    }
                }
                catch (Exception e)
                {
                    Log("ApplyPointerAccelSetting failed: " + e.Message);
                }
            }
        }

        private static void ReleaseAppSwitcherAlt()
        {
            ReleaseAppSwitcherAlt(false);
        }

        private static void ReleaseAppSwitcherAlt(bool synchronous)
        {
            // New P1-3 fix: bump _altSwitcherGen INSIDE _altSwitcherLock so it is
            // strictly atomic with HandleAppSwitcherChord's check-and-set of
            // _altSwitcherHeld under SharedSendLock -> _altSwitcherLock (zero race).
            if (synchronous)
            {
                try
                {
                    lock (RemapEngine.SharedSendLock)
                    {
                        bool needRelease;
                        lock (_altSwitcherLock)
                        {
                            _altSwitcherGen++;
                            needRelease = _altSwitcherHeld;
                            _altSwitcherHeld = false;
                            _altSwitcherAccumUnits = 0;
                            _altSwitcherLastSign = 0;
                            _altSwitcherTriggerBtnId = 0;
                            if (_altWatchdogTimer != null)
                            {
                                try { _altWatchdogTimer.Dispose(); } catch { }
                                _altWatchdogTimer = null;
                            }
                        }
                        if (needRelease)
                        {
                            Win32Input.SendKeyInputUnlocked(Win32Input.VK_MENU, true, false);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log("ReleaseAppSwitcherAlt(sync) failed: " + ex.Message);
                }
                return;
            }

            bool queueRelease;
            lock (_altSwitcherLock)
            {
                _altSwitcherGen++;
                queueRelease = _altSwitcherHeld;
                _altSwitcherAccumUnits = 0;
                _altSwitcherLastSign = 0;
                _altSwitcherTriggerBtnId = 0;
                if (_altWatchdogTimer != null)
                {
                    try { _altWatchdogTimer.Dispose(); } catch { }
                    _altWatchdogTimer = null;
                }
            }
            if (queueRelease)
            {
                ThreadPool.QueueUserWorkItem(delegate(object state)
                {
                    try
                    {
                        lock (RemapEngine.SharedSendLock)
                        {
                            bool doUp;
                            lock (_altSwitcherLock)
                            {
                                doUp = _altSwitcherHeld;
                                _altSwitcherHeld = false;
                            }
                            if (doUp)
                            {
                                Win32Input.SendKeyInputUnlocked(Win32Input.VK_MENU, true, false);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log("ReleaseAppSwitcherAlt failed: " + ex.Message);
                    }
                });
            }
        }

        // Inject an unassigned VK (0xE8) DOWN+UP while Alt is physically held so
        // Windows does not treat releasing Alt after Alt+Scroll as a bare Alt tap
        // that traps the foreground window in Menu Mode (SC_KEYMENU, QA S9 fix).
        private static void SuppressAltMenuActivationAsync()
        {
            long now = NowMs();
            long prev = Interlocked.Read(ref _lastAltMaskTicks);
            if (prev != 0 && (now - prev) >= 0 && (now - prev) < AltMaskMinGapMs)
            {
                return;
            }
            Interlocked.Exchange(ref _lastAltMaskTicks, now);
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    // Re-check Alt is still physically down so we never inject a stray key.
                    if ((Win32Input.GetAsyncKeyState(Win32Input.VK_MENU) & 0x8000) == 0) return;
                    lock (RemapEngine.SharedSendLock)
                    {
                        if ((Win32Input.GetAsyncKeyState(Win32Input.VK_MENU) & 0x8000) == 0) return;
                        Win32Input.SendKeyInputUnlocked(VkMenuMask, false, false);
                        Win32Input.SendKeyInputUnlocked(VkMenuMask, true, false);
                    }
                }
                catch { }
            });
        }

        private static void ArmAltSwitcherWatchdogLocked()
        {
            if (_altWatchdogTimer != null) return;
            _altWatchdogTimer = new System.Threading.Timer(delegate
            {
                try
                {
                    if (!_altSwitcherHeld) return;
                    int trigBtn;
                    long lastTick;
                    lock (_altSwitcherLock)
                    {
                        trigBtn = _altSwitcherTriggerBtnId;
                        lastTick = _altSwitcherLastTicks;
                    }
                    bool stillDown;
                    lock (_btnLock)
                    {
                        stillDown = _btnDown && (trigBtn == 0 || _btnWhichId == trigBtn);
                    }
                    // Note: do NOT poll GetAsyncKeyState(VK_MBUTTON / VK_XBUTTON1 / VK_XBUTTON2)
                    // here! Because WH_MOUSE_LL swallows the trigger button-down (return 1),
                    // Windows never sets GetAsyncKeyState to down for swallowed buttons;
                    // polling it always returns false and prematurely kills Alt+Tab after
                    // 500 ms while the user is still holding the button! Rely on our
                    // authoritative _btnDown/_btnWhichId state plus a 10s idle safety timeout.
                    long ageMs = (lastTick != 0) ? (NowMs() - lastTick) : 0;
                    if (!stillDown || ageMs > 10000)
                    {
                        Log("AppSwitcher watchdog: releasing Alt (stillDown=" + stillDown + " ageMs=" + ageMs + ")");
                        ReleaseAppSwitcherAlt();
                    }
                }
                catch { }
            }, null, 500, 500);
        }

        private static void SendWinCtrlArrowAsync(bool right)
        {
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    ushort arrow = right ? Win32Input.VK_RIGHT : Win32Input.VK_LEFT;
                    Win32Input.SendKeyChord(new ushort[] { Win32Input.VK_LWIN, Win32Input.VK_CONTROL, arrow });
                }
                catch (Exception ex)
                {
                    Log("SendWinCtrlArrowAsync failed: " + ex.Message);
                }
            });
        }

        // Push the scroll-physics config into every physics engine. Called both at
        // startup (after the sessions are constructed) and on every live Settings
        // change via OnConfigChanged, so the two paths never drift. Null-guarded so
        // it is safe before a session exists (e.g. PTP driver absent).
        private static void ApplyPhysicsConfig(MmfConfig cfg)
        {
            if (cfg == null) return;
            try
            {
                if (_analyzer != null) _analyzer.ApplyConfig(cfg);
                if (_scroll != null) _scroll.ApplyConfig(cfg);
                if (_smoothWheel != null) _smoothWheel.ApplyConfig(cfg);
                if (_inertia != null) _inertia.ApplyConfig(cfg);
                // _mediaFlywheel, _rzInertia, and _ncInertia stay locked to exact
                // macOS DragInertiaEngine.m constants (SetFixedMacOsDragLaw(true)).
                if (_mediaFlywheel != null) _mediaFlywheel.ApplyConfig(cfg);
                if (_rzInertia != null) _rzInertia.ApplyConfig(cfg);
                if (_ncInertia != null) _ncInertia.ApplyConfig(cfg);
            }
            catch (Exception e)
            {
                Log("ApplyPhysicsConfig failed: " + e.Message);
            }
        }

        private static int GetCurrentKeyModMask()
        {
            int mask = 0;
            if ((Win32Input.GetAsyncKeyState(Win32Input.VK_SHIFT) & 0x8000) != 0) mask |= MmfConfig.KeyModShift;
            if ((Win32Input.GetAsyncKeyState(Win32Input.VK_CONTROL) & 0x8000) != 0) mask |= MmfConfig.KeyModCtrl;
            if ((Win32Input.GetAsyncKeyState(Win32Input.VK_MENU) & 0x8000) != 0) mask |= MmfConfig.KeyModAlt;
            if (((Win32Input.GetAsyncKeyState(Win32Input.VK_LWIN) & 0x8000) != 0)
                || ((Win32Input.GetAsyncKeyState(Win32Input.VK_RWIN) & 0x8000) != 0))
            {
                mask |= MmfConfig.KeyModWin;
            }
            return mask;
        }

        private static bool HasToggleMmfBinding(ButtonRemap r)
        {
            if (r == null) return false;
            return r.ClickAction == RemapAction.ToggleMmf
                || r.DoubleClickAction == RemapAction.ToggleMmf
                || r.TripleClickAction == RemapAction.ToggleMmf
                || r.HoldAction == RemapAction.ToggleMmf;
        }

        private static ButtonRemap ResolveButtonRemap(MmfConfig cfg, int x, int y, int buttonId)
        {
            if (cfg == null) return null;
            string app = _appCache.ResolveAtPoint(x, y);
            ButtonRemap r = cfg.GetEffectiveButtonRemap(app, buttonId);
            if (r != null && r.RequiredKeyMods != 0)
            {
                int cur = GetCurrentKeyModMask();
                int req = r.RequiredKeyMods & MmfConfig.KeyModAllMask;
                if ((cur & req) != req)
                {
                    return null;
                }
            }
            return r;
        }

        private static bool IsMediaDragAction(RemapAction action)
        {
            return action == RemapAction.Volume
                || action == RemapAction.Brightness
                || action == RemapAction.VolumeBrightness
                || action == RemapAction.BrightnessVolume
                || action == RemapAction.VolumeHorizontal
                || action == RemapAction.BrightnessHorizontal;
        }

        private static bool ShouldFreezeForDrag(MmfConfig cfg, RemapAction action)
        {
            if (IsMediaDragAction(action) || action == RemapAction.RotateZoom)
            {
                return true;
            }
            if (action == RemapAction.WindowMove || action == RemapAction.MiddleButtonDrag)
            {
                return false;
            }
            bool lockPref = (cfg == null || cfg.LockPointerDuringDrag);
            if (!lockPref) return false;
            return action == RemapAction.SmoothPanScroll
                || action == RemapAction.FourWayGestures
                || action == RemapAction.MissionControl
                || action == RemapAction.AppExpose
                || action == RemapAction.VirtualDesktopSwipe
                || action == RemapAction.PinchZoom
                || action == RemapAction.NotificationCenter;
        }

        private static void FreezePointerForDrag(int anchorX, int anchorY)
        {
            PointerFreeze pf = _pointerFreeze;
            if (pf == null || pf.IsFrozen) return;
            _freezeSawRawRelative = false;
            pf.Freeze(anchorX, anchorY, OnFrozenRawDelta);
        }

        private static void UnfreezePointer()
        {
            UnfreezePointer(false);
        }

        private static void UnfreezePointer(bool allowPostFlickSuppression)
        {
            _freezeSawRawRelative = false;
            PointerFreeze pf = _pointerFreeze;
            if (pf != null)
            {
                pf.Unfreeze(allowPostFlickSuppression);
            }
        }

        private static void CancelPanFling()
        {
            _inertia.Cancel();
            if (_scroll != null)
            {
                _scroll.EndPanHold();
                _scroll.EndDirectFling();
            }
        }

        private static void ExecuteStopScroll()
        {
            PtpScrollSession scroll = _scroll;
            if (scroll != null) scroll.StopNow();
            SmoothWheelSession smoothWheel = _smoothWheel;
            if (smoothWheel != null) smoothWheel.CancelPending();
            CancelPanFling();
            DragInertiaEngine mediaFlywheel = _mediaFlywheel;
            if (mediaFlywheel != null) mediaFlywheel.StopFlywheel();
            CancelRotateZoomFling(true);
            DragInertiaEngine ncInertia = _ncInertia;
            if (ncInertia != null) ncInertia.Cancel();
            ScrollAnalyzer analyzer = _analyzer;
            if (analyzer != null) analyzer.Reset();
            _lastSwSignX = 0;
            _lastSwSignY = 0;
        }

        private static void CancelRotateZoomFling(bool endGesture)
        {
            _rzInertia.Cancel();
            bool wasFling = _rzFlingActive;
            _rzFlingActive = false;
            if (wasFling)
            {
                lock (_mediaDragLock)
                {
                    _rzRotateStarted = false;
                    _rzZoomStarted = false;
                    _rzSnapAccumDeg = 0.0;
                }
                if (endGesture && _gestures != null)
                {
                    _gestures.EndRotateZoom();
                }
            }
        }

        private static double GetMonitorWidthDipAtPoint(int x, int y, double dpiScale)
        {
            double widthPx = 1920.0;
            try
            {
                Win32Input.POINT pt;
                pt.x = x;
                pt.y = y;
                IntPtr mon = Win32Input.MonitorFromPoint(pt, Win32Input.MONITOR_DEFAULTTONEAREST);
                if (mon != IntPtr.Zero)
                {
                    Win32Input.MONITORINFO mi = new Win32Input.MONITORINFO();
                    mi.cbSize = Marshal.SizeOf(typeof(Win32Input.MONITORINFO));
                    if (Win32Input.GetMonitorInfo(mon, ref mi))
                    {
                        int w = mi.rcMonitor.right - mi.rcMonitor.left;
                        if (w >= 320) widthPx = (double)w;
                    }
                }
            }
            catch
            {
            }
            double scale = dpiScale > 0.5 ? dpiScale : 1.0;
            double dip = widthPx / scale;
            return dip >= 640.0 ? dip : 1920.0;
        }

        private static void OnRawMouseMoveForFreeze(ushort usFlags, int lLastX, int lLastY)
        {
            PointerFreeze pf = _pointerFreeze;
            if (pf == null || !pf.IsFrozen) return;
            if ((usFlags & 0x0001) == 0 && (lLastX != 0 || lLastY != 0))
            {
                _freezeSawRawRelative = true;
                pf.FeedRawMouse(usFlags, lLastX, lLastY);
            }
        }

        private static void OnEscapeCancelDrag()
        {
            bool cancelPtp = false;
            bool wasVdDrag = false;
            bool releaseMid = false;
            lock (_btnLock)
            {
                if (_btnDown)
                {
                    wasVdDrag = _vdDragActive;
                    releaseMid = _middleDragDownSent;
                    cancelPtp = FinishButtonLocked();
                }
            }
            UnfreezePointer(false);
            _mediaFlywheel.StopFlywheel();
            CancelPanFling();
            _ncInertia.Cancel();
            _ncIsOpen = false;
            _ncOffset = 0.0;
            CancelRotateZoomFling(true);
            if (wasVdDrag && _gestures != null)
            {
                // Smooth animated return to origin before lifting 4 fingers (P2 parity).
                _gestures.EndVirtualDesktopDrag(true);
            }
            else if (cancelPtp && _gestures != null)
            {
                _gestures.Cancel();
            }
            if (releaseMid && _remap != null) _remap.ExecuteMiddleButtonDragTransition(false);
            if (_expose != null && _expose.IsOpen) _expose.Dismiss();
            Log("PointerFreeze: Escape pressed -> cancelled active drag and unfroze cursor.");
        }

        private static void OnToggleMmf()
        {
            bool nextPaused = !_gamingModePaused;
            _gamingModePaused = nextPaused;
            if (nextPaused)
            {
                if (_scroll != null) _scroll.CancelPending();
                if (_smoothWheel != null) _smoothWheel.CancelPending();
                CancelPanFling();
                _mediaFlywheel.StopFlywheel();
                _ncInertia.Cancel();
                CancelRotateZoomFling(false);
                _analyzer.Reset();
                ReleaseAppSwitcherAlt();
                UnfreezePointer(false);
                CancelPendingMultiClick();
                if (_gestures != null) _gestures.Cancel();
            }
            MmfConfig c = Cfg();
            bool dark = c == null || c.DarkMode;
            if (_hud != null)
            {
                _hud.ShowGamingMode(nextPaused, dark);
            }
            if (_tray != null)
            {
                _tray.NotifyGamingModeChanged(nextPaused);
            }
            Log("GamingMode (ToggleMmf): paused=" + nextPaused.ToString());
        }

        private static void OnProfileSwitchedHud(string profileName)
        {
            MmfConfig c = Cfg();
            bool dark = c == null || c.DarkMode;
            if (_hud != null)
            {
                _hud.ShowProfile(profileName, dark);
            }
            Log("Profile: switched to '" + (profileName == null ? "Default" : profileName) + "'");
        }

        private static void CancelHoldTimerLocked()
        {
            _btnHoldGen++;
            if (_btnHoldTimer != null)
            {
                try { _btnHoldTimer.Dispose(); } catch { }
                _btnHoldTimer = null;
            }
        }

        private static void ArmHoldTimerLocked(int buttonId, ushort cid, ButtonRemap remap, int holdMs)
        {
            CancelHoldTimerLocked();
            if (remap == null || remap.HoldAction == RemapAction.None || remap.HoldAction == RemapAction.DefaultPassThrough)
            {
                return;
            }
            long myGen = _btnHoldGen;
            int capId = buttonId;
            ushort capCid = cid;
            RemapAction capAction = remap.HoldAction;
            int capVk = remap.HoldShortcutVk;
            int capMods = remap.HoldShortcutMods;
            int delay = holdMs;
            if (delay < MmfConfig.ClickHoldMsMin) delay = MmfConfig.ClickHoldMsMin;
            else if (delay > MmfConfig.ClickHoldMsMax) delay = MmfConfig.ClickHoldMsMax;

            _btnHoldTimer = new System.Threading.Timer(delegate(object state)
            {
                bool shouldFire = false;
                lock (_btnLock)
                {
                    if (_btnDown && _btnWhichId == capId && !_btnUsedAsChord && !_btnDragTriggered && _btnHoldGen == myGen)
                    {
                        _btnUsedAsChord = true;
                        _btnHoldFired = true;
                        shouldFire = true;
                        if (_btnHoldTimer != null)
                        {
                            try { _btnHoldTimer.Dispose(); } catch { }
                            _btnHoldTimer = null;
                        }
                    }
                }
                if (shouldFire)
                {
                    CancelPendingMultiClick();
                    DispatchResolvedClick(capId, capCid, capAction, capVk, capMods);
                }
            }, null, delay, Timeout.Infinite);
        }

        private static void CancelPendingMultiClick()
        {
            lock (_multiClickLock)
            {
                _mcGen++;
                _mcCount = 0;
                if (_mcTimer != null)
                {
                    try { _mcTimer.Dispose(); } catch { }
                    _mcTimer = null;
                }
            }
        }

        private static void DispatchResolvedClick(int buttonId, ushort cid, RemapAction clickAction, int shortcutVk, int shortcutMods)
        {
            if (clickAction == RemapAction.StopScroll)
            {
                if (InputDebugStream.Enabled)
                {
                    byte fl = (byte)(InputDebugStream.FlagSwallowed | (cid != 0 ? InputDebugStream.FlagDiverted : (byte)0));
                    InputDebugStream.Record(InputDebugStream.SourceOutputAction, InputDebugStream.KindClick,
                        (short)buttonId, cid, 0, 0, 0.0, 0.0, (byte)clickAction, 0, fl, _appCache.LastResolvedName);
                }
                ExecuteStopScroll();
                return;
            }

            if (clickAction == RemapAction.DefaultPassThrough || clickAction == RemapAction.None)
            {
                if (InputDebugStream.Enabled)
                {
                    byte fl = (byte)(InputDebugStream.FlagPassThrough | (cid != 0 ? InputDebugStream.FlagDiverted : (byte)0));
                    InputDebugStream.Record(InputDebugStream.SourceOutputAction, InputDebugStream.KindClick,
                        (short)buttonId, cid, 0, 0, 0.0, 0.0, (byte)clickAction, 0, fl,
                        buttonId >= 6 ? "CID no-op" : "ReEmitNative");
                }
                ReEmitNativeButton(buttonId);
                return;
            }

            if (InputDebugStream.Enabled)
            {
                byte fl = (byte)(InputDebugStream.FlagSwallowed | (cid != 0 ? InputDebugStream.FlagDiverted : (byte)0));
                InputDebugStream.Record(InputDebugStream.SourceOutputAction, InputDebugStream.KindClick,
                    (short)buttonId, cid, 0, 0, 0.0, 0.0, (byte)clickAction, 0, fl, _appCache.LastResolvedName);
            }
            if (_remap != null)
            {
                _remap.ExecuteClick(clickAction, shortcutVk, shortcutMods);
            }
        }

        private static void HandleMultiClickRelease(int buttonId, ushort cid, ButtonRemap remap, MmfConfig cfg)
        {
            RemapAction singleAct = remap != null ? remap.ClickAction : RemapAction.DefaultPassThrough;
            int singleVk = remap != null ? remap.ClickShortcutVk : 0;
            int singleMods = remap != null ? remap.ClickShortcutMods : 0;

            bool hasDouble = remap != null && remap.DoubleClickAction != RemapAction.None && remap.DoubleClickAction != RemapAction.DefaultPassThrough;
            bool hasTriple = remap != null && remap.TripleClickAction != RemapAction.None && remap.TripleClickAction != RemapAction.DefaultPassThrough;

            // Zero-latency fast path when no multi-click action is bound on this button!
            if (!hasDouble && !hasTriple)
            {
                DispatchResolvedClick(buttonId, cid, singleAct, singleVk, singleMods);
                return;
            }

            int windowMs = cfg != null ? cfg.DoubleClickWindowMs : 280;
            if (windowMs < MmfConfig.DoubleClickWindowMsMin) windowMs = MmfConfig.DoubleClickWindowMsMin;
            else if (windowMs > MmfConfig.DoubleClickWindowMsMax) windowMs = MmfConfig.DoubleClickWindowMsMax;

            long now = NowMs();
            int fireNowLevel = 0;
            RemapAction fireAction = RemapAction.None;
            int fireVk = 0;
            int fireMods = 0;

            lock (_multiClickLock)
            {
                if (_mcTimer != null)
                {
                    try { _mcTimer.Dispose(); } catch { }
                    _mcTimer = null;
                }
                _mcGen++;

                bool sameSeries = (_mcCount > 0 && _mcButtonId == buttonId && (now - _mcLastUpMs) <= windowMs);
                _mcButtonId = buttonId;
                _mcLastUpMs = now;
                _mcCount = sameSeries ? (_mcCount + 1) : 1;

                if (_mcCount >= 3)
                {
                    fireNowLevel = 3;
                    fireAction = hasTriple ? remap.TripleClickAction : remap.DoubleClickAction;
                    fireVk = hasTriple ? 0 : remap.DoubleClickShortcutVk;
                    fireMods = hasTriple ? 0 : remap.DoubleClickShortcutMods;
                    _mcCount = 0;
                }
                else if (_mcCount == 2 && !hasTriple)
                {
                    fireNowLevel = 2;
                    fireAction = remap.DoubleClickAction;
                    fireVk = remap.DoubleClickShortcutVk;
                    fireMods = remap.DoubleClickShortcutMods;
                    _mcCount = 0;
                }
                else
                {
                    long myGen = _mcGen;
                    int pendingLevel = _mcCount;
                    int capId = buttonId;
                    ushort capCid = cid;
                    RemapAction pAct = (pendingLevel == 2 && hasDouble) ? remap.DoubleClickAction : singleAct;
                    int pVk = (pendingLevel == 2 && hasDouble) ? remap.DoubleClickShortcutVk : singleVk;
                    int pMods = (pendingLevel == 2 && hasDouble) ? remap.DoubleClickShortcutMods : singleMods;
                    _mcTimer = new System.Threading.Timer(delegate(object state)
                    {
                        bool doFire = false;
                        lock (_multiClickLock)
                        {
                            if (_mcGen == myGen && _mcCount == pendingLevel)
                            {
                                _mcCount = 0;
                                doFire = true;
                                if (_mcTimer != null)
                                {
                                    try { _mcTimer.Dispose(); } catch { }
                                    _mcTimer = null;
                                }
                            }
                        }
                        if (doFire)
                        {
                            DispatchResolvedClick(capId, capCid, pAct, pVk, pMods);
                        }
                    }, null, windowMs, Timeout.Infinite);
                }
            }

            if (fireNowLevel > 0)
            {
                DispatchResolvedClick(buttonId, cid, fireAction, fireVk, fireMods);
            }
        }

        private static void OnMediaFlywheelStep(double stepX, double stepY)
        {
            RemapAction mode;
            int anchorX, anchorY;
            bool isCombined;
            bool isVert = false;
            bool ready = true;

            lock (_mediaDragLock)
            {
                mode = _mediaDragMode;
                anchorX = _mediaAnchorX;
                anchorY = _mediaAnchorY;
                isCombined = (mode == RemapAction.VolumeBrightness || mode == RemapAction.BrightnessVolume);
                if (isCombined)
                {
                    long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                    double freq = (double)System.Diagnostics.Stopwatch.Frequency;
                    if (!_mediaAxisLocked)
                    {
                        _mediaAccumX += Math.Abs(stepX);
                        _mediaAccumY += Math.Abs(stepY);
                        if ((_mediaAccumX + _mediaAccumY) >= MediaAxisDecisionPx)
                        {
                            _mediaIsVertical = (_mediaAccumY > _mediaAccumX);
                            _mediaAxisLocked = true;
                            _mediaLastActiveTicks = nowTicks;
                        }
                        else
                        {
                            ready = false;
                        }
                    }
                    else
                    {
                        double elapsed = _mediaLastActiveTicks > 0 ? ((double)(nowTicks - _mediaLastActiveTicks) / freq) : 0.0;
                        bool curActive = _mediaIsVertical ? (Math.Abs(stepY) > 0.5) : (Math.Abs(stepX) > 0.5);
                        if (curActive)
                        {
                            _mediaLastActiveTicks = nowTicks;
                        }
                        if (elapsed >= MediaAxisSwitchPauseSec)
                        {
                            bool otherDom = _mediaIsVertical
                                ? (Math.Abs(stepX) > Math.Abs(stepY) * MediaAxisSwitchRatio && Math.Abs(stepX) > 1.0)
                                : (Math.Abs(stepY) > Math.Abs(stepX) * MediaAxisSwitchRatio && Math.Abs(stepY) > 1.0);
                            if (otherDom)
                            {
                                _mediaIsVertical = !_mediaIsVertical;
                                _mediaLastActiveTicks = nowTicks;
                            }
                        }
                    }
                    isVert = _mediaIsVertical;
                }
            }

            if (!ready || _remap == null) return;

            if (isCombined)
            {
                bool volOnHoriz = (mode == RemapAction.BrightnessVolume);
                if (isVert)
                {
                    float d = (float)(-stepY / 500.0);
                    if (Math.Abs(d) < 0.0001f) return;
                    if (volOnHoriz)
                        _remap.AdjustVolumeBrightnessCombo(0.0f, d * BrightnessDragMultiplier, "Brightness", anchorX, anchorY);
                    else
                        _remap.AdjustVolumeBrightnessCombo(d, 0.0f, "Volume", anchorX, anchorY);
                }
                else
                {
                    float d = (float)(stepX / 500.0);
                    if (Math.Abs(d) < 0.0001f) return;
                    if (volOnHoriz)
                        _remap.AdjustVolumeBrightnessCombo(d, 0.0f, "Volume", anchorX, anchorY);
                    else
                        _remap.AdjustVolumeBrightnessCombo(0.0f, d * BrightnessDragMultiplier, "Brightness", anchorX, anchorY);
                }
                return;
            }

            bool isHorizMode = (mode == RemapAction.VolumeHorizontal || mode == RemapAction.BrightnessHorizontal);
            float delta = (float)(isHorizMode ? (stepX / 500.0) : (-stepY / 500.0));
            if (Math.Abs(delta) < 0.0001f) return;

            if (mode == RemapAction.Volume || mode == RemapAction.VolumeHorizontal)
            {
                _remap.AdjustVolumeContinuous(delta);
            }
            else if (mode == RemapAction.Brightness || mode == RemapAction.BrightnessHorizontal)
            {
                _remap.AdjustBrightnessFloatContinuous(delta * BrightnessDragMultiplier, anchorX, anchorY);
            }
        }

        private static void ApplyRotateZoomDelta(double sdx, double sdy, bool shiftHeld, bool invertDrag, bool darkMode, bool isFling)
        {
            bool horizontalDominant;
            int snapDir = 0;
            double snapDisplayAngle = 0.0;
            double contRotateDeg = 0.0;
            double contDisplayAngle = 0.0;
            double zoomUnits = 0.0;
            int fallbackZoomSteps = 0;
            // Remove the <= 0.5 px deadzone drop during fling so slow deceleration tail
            // frames stream smooth sub-pixel magnification/rotation right down to 1.5 px/s.
            double axisDeadzone = isFling ? 1e-4 : 0.5;

            lock (_mediaDragLock)
            {
                if (_rzRotateStarted && !_rzZoomStarted)
                {
                    horizontalDominant = Math.Abs(sdx) > Math.Abs(sdy) * 0.5;
                }
                else if (_rzZoomStarted && !_rzRotateStarted)
                {
                    horizontalDominant = Math.Abs(sdx) * 0.5 > Math.Abs(sdy);
                }
                else
                {
                    horizontalDominant = Math.Abs(sdx) > Math.Abs(sdy);
                }

                if (horizontalDominant && Math.Abs(sdx) > axisDeadzone)
                {
                    double rotation = (invertDrag ? -sdx : sdx) / 8.0;
                    if (shiftHeld && !isFling)
                    {
                        _rzSnapAccumDeg += rotation;
                        if (Math.Abs(_rzSnapAccumDeg) >= 90.0)
                        {
                            snapDir = _rzSnapAccumDeg > 0.0 ? 1 : -1;
                            _rzSnapAccumDeg = _rzSnapAccumDeg % 90.0;
                            _rzTotalAngleDeg += snapDir * 90.0;
                            snapDisplayAngle = _rzTotalAngleDeg;
                        }
                    }
                    else
                    {
                        _rzSnapAccumDeg = 0.0;
                        _rzRotateStarted = true;
                        _rzZoomStarted = false;
                        _rzTotalAngleDeg += rotation;
                        contRotateDeg = rotation;
                        contDisplayAngle = _rzTotalAngleDeg;
                    }
                }
                else if (!horizontalDominant && Math.Abs(sdy) > axisDeadzone)
                {
                    _rzZoomStarted = true;
                    _rzRotateStarted = false;
                    double signedY = invertDrag ? sdy : -sdy;
                    zoomUnits = signedY * 28.0;
                    IPtpTransport ptpCheck = _ptp;
                    if (_gestures == null || ptpCheck == null || !ptpCheck.IsConnected)
                    {
                        _rzFallbackZoomAccum += signedY;
                        fallbackZoomSteps = (int)(_rzFallbackZoomAccum / 18.0);
                        if (fallbackZoomSteps != 0)
                        {
                            _rzFallbackZoomAccum -= fallbackZoomSteps * 18.0;
                        }
                    }
                }
            }

            if (snapDir != 0)
            {
                IPtpTransport ptpSnap = _ptp;
                if (ptpSnap != null && ptpSnap.IsConnected && _gestures != null)
                {
                    _gestures.SnapRotate90(snapDir);
                }
                else if (_remap != null)
                {
                    _remap.ExecuteRotate90Fallback(snapDir > 0);
                }
                if (_hud != null)
                {
                    _hud.ShowRotate(snapDisplayAngle, true, darkMode);
                }
            }
            else if (Math.Abs(contRotateDeg) > 1e-6)
            {
                // Keep PinchManual alive across the entire fling via UpdateRotateZoom
                // (never lift/re-touch via StepRotate).
                IPtpTransport ptpRot = _ptp;
                if (ptpRot != null && ptpRot.IsConnected && _gestures != null)
                {
                    _gestures.UpdateRotateZoom(0.0, contRotateDeg);
                }
                if (_hud != null)
                {
                    bool showHudNow = !isFling;
                    if (isFling)
                    {
                        long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                        long prevTicks = Interlocked.Read(ref _rzLastFlingHudTicks);
                        double ms = prevTicks > 0 ? ((double)(nowTicks - prevTicks) * 1000.0 / (double)System.Diagnostics.Stopwatch.Frequency) : 999.0;
                        if (ms >= 16.0)
                        {
                            Interlocked.Exchange(ref _rzLastFlingHudTicks, nowTicks);
                            showHudNow = true;
                        }
                    }
                    if (showHudNow)
                    {
                        _hud.ShowRotate(contDisplayAngle, false, darkMode);
                    }
                }
            }
            else if (Math.Abs(zoomUnits) > 1e-5)
            {
                IPtpTransport ptpZoom = _ptp;
                if (ptpZoom != null && ptpZoom.IsConnected && _gestures != null)
                {
                    _gestures.UpdateRotateZoom(zoomUnits, 0.0);
                }
                else if (fallbackZoomSteps != 0 && _remap != null)
                {
                    _remap.ExecuteScrollChord(RemapAction.PinchZoom, fallbackZoomSteps * 120);
                }
            }
        }

        private static string ConfigSummary(MmfConfig c)
        {
            if (c == null) return "<null>";
            int rules = c.AppRules == null ? 0 : c.AppRules.Count;
            int buttons = c.Buttons == null ? 0 : c.Buttons.Count;
            return string.Format("Enabled={0} DefaultMode={1} Invert={2} Speed={3:F2} rules={4} buttons={5} PtpBackend={6}",
                c.Enabled, c.DefaultScrollMode, c.InvertScroll, c.SpeedScale, rules, buttons,
                MmfConfig.NormalizePtpBackend(c.PtpBackend));
        }

        // Bring the probe window to the foreground and move the cursor to its
        // center so WM_MOUSEWHEEL/WM_MOUSEHWHEEL (hit-tested to the cursor) land
        // on it. Falls back to a fixed center if the window isn't found.
        private static void FocusProbeWindow()
        {
            int cx = 330, cy = 261;
            IntPtr h = Win32Input.FindWindow(null, "MMF Win Proto Probe");
            if (h != IntPtr.Zero)
            {
                Win32Input.ShowWindow(h, 5); // SW_SHOW
                Win32Input.SetForegroundWindow(h);
                Win32Input.RECT r;
                if (Win32Input.GetWindowRect(h, out r))
                {
                    cx = (r.left + r.right) / 2;
                    cy = (r.top + r.bottom) / 2;
                    Log(string.Format("FocusProbeWindow: hwnd=0x{0:X} rect=({1},{2})-({3},{4})",
                        h.ToInt64(), r.left, r.top, r.right, r.bottom));
                }
            }
            Win32Input.SetCursorPos(cx, cy);
            Win32Input.POINT cur;
            Win32Input.GetCursorPos(out cur);
            Log(string.Format("FocusProbeWindow: target=({0},{1}) actualCursor=({2},{3})", cx, cy, cur.x, cur.y));
            Thread.Sleep(300);
        }

        private static void ApplySmoothWheelDelta(double dx, double dy)
        {
            _wheelAccumX += dx;
            _wheelAccumY += dy;
            int ix = (int)_wheelAccumX;
            int iy = (int)_wheelAccumY;
            _wheelAccumX -= ix;
            _wheelAccumY -= iy;
            if (ix != 0 || iy != 0)
                Win32Input.SendWheel(iy, ix);
        }

        // Map the X-button high word to a button id (4=Back, 5=Forward).
        // Returns false for an unknown value.
        private static bool TryMapXButton(uint mouseData, out int buttonId)
        {
            int hi = (int)((mouseData >> 16) & 0xFFFF);
            if (hi == Win32Input.XBUTTON1) { buttonId = MmfConfig.ButtonBack; return true; }
            if (hi == Win32Input.XBUTTON2) { buttonId = MmfConfig.ButtonForward; return true; }
            buttonId = MmfConfig.ButtonMiddle;
            return false;
        }

        // Begin a button chord: record the held button and reset the chord/drag
        // state. Swallow the event (return 1) so the raw button press does not
        // reach the app while we decide whether it becomes click/scroll/drag.
        private static IntPtr BeginButton(int buttonId, int x, int y)
        {
            return BeginButton(buttonId, 0, x, y, null);
        }

        private static IntPtr BeginButton(int buttonId, ushort cid, int x, int y)
        {
            return BeginButton(buttonId, cid, x, y, null);
        }

        private static IntPtr BeginButton(int buttonId, ushort cid, int x, int y, ButtonRemap resolvedRemap)
        {
            MmfConfig c = Cfg();
            if (resolvedRemap == null && c != null)
            {
                resolvedRemap = ResolveButtonRemap(c, x, y, buttonId);
            }
            int holdMs = c != null ? c.ClickHoldMs : 250;

            bool cancelActiveGesture = false;
            bool releaseMiddleDrag = false;
            lock (_btnLock)
            {
                // If a different button was already held, release its state cleanly
                // so we never leave a stuck button or held PTP gesture (P2-1).
                if (_btnDown && _btnWhichId != buttonId)
                {
                    releaseMiddleDrag = _middleDragDownSent;
                    cancelActiveGesture = FinishButtonLocked();
                }
                _btnDown = true;
                _btnWhichId = buttonId;
                _btnWhichCid = cid;
                _btnActiveRemap = resolvedRemap;
                _btnDownX = x; _btnDownY = y;
                _btnLastX = x; _btnLastY = y;
                _btnTotalDx = 0; _btnTotalDy = 0;
                _btnUsedAsChord = false;
                _btnUsedAsScrollChord = false;
                _btnDragTriggered = false;
                _btnHoldFired = false;
                _btnDpiScale = Win32Input.GetDpiScaleForPoint(x, y);
                _vdDragActive = false;
                _vdFallbackFired = false;
                _vdTotalDxEff = 0;
                _pinchDragActive = false;
                _pinchFallbackAccumPx = 0.0;
                _moveWinActive = false;
                _moveWinHwnd = IntPtr.Zero;
                _resizeWinHwnd = IntPtr.Zero;
                _resizeHasTargetRect = false;
                _resizeAccumUnits = 0;
                _resizeLastSign = 0;
                _arrowAccumUnits = 0;
                _arrowLastSign = 0;
                _arrowVAccumUnits = 0;
                _arrowVLastSign = 0;
                _panDisableAll = false;
                _ncDragFired = false;
                _ncLastDelta = 0.0;
                _ncLastMoveTicks = 0;
                _middleDragDownSent = false;
                _mediaFlywheelStarted = false;
                _rzDragActive = false;
                _btnDragIgnoreExpose = false;
                // Arm Click & Hold timer ONLY when HoldAction is actually bound.
                ArmHoldTimerLocked(buttonId, cid, resolvedRemap, holdMs);
                // Start the scroll-chord accumulator clean for this hold.
                if (_remap != null) _remap.ResetScrollChord();
            }
            UnfreezePointer(false);
            _mediaFlywheel.StopFlywheel();
            CancelRotateZoomFling(!cancelActiveGesture);
            _ncInertia.Cancel();
            if (releaseMiddleDrag && _remap != null)
            {
                _remap.ExecuteMiddleButtonDragTransition(false);
            }
            if (cancelActiveGesture && _gestures != null)
            {
                _gestures.Cancel();
            }
            CancelPanFling();
            return new IntPtr(1);
        }

        // Release the held button WITHOUT emitting a click (used when switching
        // buttons or on forced cleanup). Clears all chord state and returns true
        // if an active PTP gesture (VirtualDesktop / Pinch / RotateZoom) needs
        // Cancel() outside _btnLock (P2-1). Caller must hold _btnLock.
        private static bool FinishButtonLocked()
        {
            bool hadPtpGesture = _vdDragActive || _pinchDragActive || _rzDragActive;
            CancelHoldTimerLocked();
            _btnDown = false;
            _btnWhichCid = 0;
            _btnActiveRemap = null;
            _btnDragTriggered = false;
            _btnUsedAsChord = false;
            _btnUsedAsScrollChord = false;
            _btnHoldFired = false;
            _btnTotalDx = 0; _btnTotalDy = 0;
            _btnDragAxis = 0;
            _btnDragActionActive = RemapAction.None;
            _btnDragLastProgress = 0.0;
            _btnDragLastProgressTicks = 0;
            _btnDragVel = 0.0;
            _btnDragClosingExpose = false;
            _btnDragIgnoreExpose = false;
            _vdDragActive = false;
            _vdFallbackFired = false;
            _vdTotalDxEff = 0;
            _pinchDragActive = false;
            _pinchFallbackAccumPx = 0.0;
            _moveWinActive = false;
            _moveWinHwnd = IntPtr.Zero;
            _resizeWinHwnd = IntPtr.Zero;
            _resizeHasTargetRect = false;
            _resizeAccumUnits = 0;
            _resizeLastSign = 0;
            _arrowAccumUnits = 0;
            _arrowLastSign = 0;
            _arrowVAccumUnits = 0;
            _arrowVLastSign = 0;
            _ncDragFired = false;
            _middleDragDownSent = false;
            _mediaFlywheelStarted = false;
            _rzDragActive = false;
            _vdSampleHead = 0;
            _vdSampleCount = 0;
            ReleaseAppSwitcherAlt();
            // Clear the scroll-chord sub-notch accumulator so the next hold
            // starts from zero and a half-filled notch can't carry over.
            if (_remap != null) _remap.ResetScrollChord();
            return hadPtpGesture;
        }

        private static void RecordVdSampleLocked(int totalDx)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            _vdSampleTicks[_vdSampleHead] = now;
            _vdSampleDx[_vdSampleHead] = totalDx;
            _vdSampleHead = (_vdSampleHead + 1) % VdSampleCap;
            if (_vdSampleCount < VdSampleCap) _vdSampleCount++;
        }

        private static double GetVdVelocityPxPerSecLocked()
        {
            if (_vdSampleCount < 2) return 0.0;
            double freq = (double)System.Diagnostics.Stopwatch.Frequency;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();

            int newestIdx = (_vdSampleHead - 1 + VdSampleCap) % VdSampleCap;
            long newestTicks = _vdSampleTicks[newestIdx];
            int newestDx = _vdSampleDx[newestIdx];

            // Exact macOS ModifiedDragOutputThreeFingerSwipe.m:55 idle cutoff (80 ms):
            // if user paused > 80 ms before releasing, treat release velocity as 0.
            if ((double)(now - newestTicks) / freq > FlickIdleMaxSec)
            {
                return 0.0;
            }

            // Look back ~60 ms (up to 80 ms max) for a clean smoothed velocity sample.
            int chosenIdx = newestIdx;
            double bestDt = 0.0;
            for (int k = 1; k < _vdSampleCount; k++)
            {
                int idx = (_vdSampleHead - 1 - k + VdSampleCap) % VdSampleCap;
                double dt = (double)(newestTicks - _vdSampleTicks[idx]) / freq;
                if (dt > FlickIdleMaxSec) break;
                chosenIdx = idx;
                bestDt = dt;
                if (dt >= 0.060) break;
            }

            if (bestDt < 0.004) return 0.0;
            double vel = (double)(newestDx - _vdSampleDx[chosenIdx]) / bestDt;
            if (vel > 4000.0) vel = 4000.0;
            else if (vel < -4000.0) vel = -4000.0;
            return vel;
        }

        private static double ClampProgress(double v, double min, double max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        private static void StartExposeDragAsync(bool appOnly, bool darkMode, long gen)
        {
            ExposeOverlay expose = _expose;
            if (expose == null) return;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                bool opened = false;
                try
                {
                    opened = expose.BeginDrag(appOnly, darkMode);
                }
                catch (Exception ex)
                {
                    Log("Expose BeginDrag failed: " + ex.Message);
                    return;
                }
                if (!opened) return;
                _exposeOpenedAsAppOnly = appOnly;

                bool stillDragging;
                bool sameGen;
                double latestP;
                double latestV;
                bool closingExp;
                lock (_btnLock)
                {
                    sameGen = (_btnDragGen == gen);
                    stillDragging = sameGen && _btnDown;
                    if (stillDragging)
                    {
                        latestP = _btnDragLastProgress;
                        latestV = _btnDragVel;
                        closingExp = _btnDragClosingExpose;
                    }
                    else if (_btnLastReleasedGen == gen)
                    {
                        latestP = _btnLastReleasedProgress;
                        latestV = _btnLastReleasedVel;
                        closingExp = _btnLastReleasedClosingExpose;
                    }
                    else
                    {
                        latestP = 0.0;
                        latestV = 0.0;
                        closingExp = false;
                    }
                }

                if (stillDragging)
                {
                    expose.Drive(latestP);
                }
                else if (sameGen)
                {
                    expose.Drive(latestP);
                    expose.EndDrag(latestV, closingExp);
                }
                else
                {
                    expose.Dismiss();
                }
            });
        }

        private static void UpdateExposeDragSample(double progress)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double freq = (double)System.Diagnostics.Stopwatch.Frequency;
            lock (_btnLock)
            {
                if (_btnDragLastProgressTicks != 0)
                {
                    double dt = (double)(now - _btnDragLastProgressTicks) / freq;
                    if (dt > FlickIdleMaxSec)
                    {
                        _btnDragVel = 0.0;
                    }
                    else if (dt >= 0.004)
                    {
                        double dp = progress - _btnDragLastProgress;
                        if (Math.Abs(dp) >= 0.004)
                        {
                            double instV = dp / dt;
                            if (instV > 4.0) instV = 4.0;
                            else if (instV < -4.0) instV = -4.0;
                            _btnDragVel = _btnDragVel * 0.70 + instV * 0.30;
                            if (_btnDragVel > 4.0) _btnDragVel = 4.0;
                            else if (_btnDragVel < -4.0) _btnDragVel = -4.0;
                        }
                    }
                }
                _btnDragLastProgress = progress;
                _btnDragLastProgressTicks = now;
            }
            if (_expose != null)
            {
                _expose.Drive(progress);
            }
        }

        // Arm a one-shot capture of the next physical button press. The Settings
        // UI passes a callback that receives (buttonId, cid, displayName); it is
        // invoked exactly once on the next captured press, then disarmed.
        private static void BeginCaptureButton(Action<int, ushort, string> onCaptured)
        {
            Interlocked.Exchange(ref _captureCallback, onCaptured);
            _capturedWin32BtnId = -1;
            Log("Capture: armed (waiting for next button press).");
        }

        // Cancel an armed capture without consuming a press.
        private static void CancelCaptureButton()
        {
            Interlocked.Exchange(ref _captureCallback, null);
            _capturedWin32BtnId = -1;
            Log("Capture: cancelled.");
        }

        // Consume an armed capture for the given button, if one is armed. Returns
        // true when the press was consumed (and should be swallowed by the hook).
        // P0-6 fix: dispatches config persistence/broadcast + UI push asynchronously
        // off the WH_MOUSE_LL hook thread so HookCallback never touches disk.
        private static bool TryConsumeCapture(int buttonId, ushort cid, string name)
        {
            Action<int, ushort, string> cb = Interlocked.Exchange(ref _captureCallback, null);
            if (cb == null) return false;
            int capId = buttonId;
            ushort capCid = cid;
            string capName = name;
            ThreadPool.QueueUserWorkItem(delegate
            {
                MmfTrayApp tray = _tray;
                if (tray != null)
                {
                    try { tray.NotifyButtonCaptured(capId, capName, capCid); }
                    catch (Exception e) { Log("NotifyButtonCaptured failed: " + e.Message); }
                }
                try { cb(capId, capCid, capName); }
                catch (Exception e) { Log("Capture callback threw: " + e.Message); }
                Log(string.Format("Capture: consumed buttonId={0} cid=0x{1:X4} name={2}", capId, capCid, capName));
            });
            return true;
        }

        // Raw Input WM_INPUT: an extra mouse button (4=Back / 5=Forward) transitioned.
        // This is a fallback/augment for the WH_MOUSE_LL hook; it is used to feed a
        // live capture (so the '+' dropzone works even when the LL hook misses a
        // raw button) and to surface activity in the UI. It does NOT re-run the
        // chord state machine (the LL hook owns that) to avoid double handling.
        private static void OnRawMouseExtraButton(int buttonId, bool isDown)
        {
            if (!isDown) return;
            string name = MmfConfig.DefaultDisplayNameForButton(buttonId, 0);
            // Only consume a capture here if one is armed AND the LL hook did not
            // already consume it (TryConsumeCapture disarms atomically, so whichever
            // path runs first wins and the other is a no-op).
            if (TryConsumeCapture(buttonId, 0, name))
            {
                _capturedWin32BtnId = buttonId;
                return;
            }
            NotifyLive("Raw: " + name);
        }

        // Raw Input WM_INPUT: a consumer-control / vendor HID usage arrived. When a
        // capture is armed, bind it as a remappable extra button (ButtonId =
        // 2000 + usage) so uncommon HID buttons can be captured. The raw hex is
        // logged so users see live detection.
        private static void OnRawHidUsage(ushort usagePage, ushort usage, string rawHex)
        {
            Log(string.Format("RawInput HID: page=0x{0:X4} usage=0x{1:X4} raw=[{2}]", usagePage, usage, rawHex));
            int buttonId = 2000 + usage;
            string name = "HID Button 0x" + usage.ToString("X2") + " (page 0x" + usagePage.ToString("X4") + ")";
            if (TryConsumeCapture(buttonId, 0, name))
                return;
            NotifyLive("Raw HID 0x" + usage.ToString("X2"));
        }

        // Request a fresh Logitech HID++ rescan (Settings UI 'Rescan' button).
        // Runs synchronously and returns the freshly discovered CID buttons; the
        // Settings UI calls this on its own background thread and marshals the
        // result back to the UI thread. Rescan() also fires DevicesChanged, which
        // OnLogitechDevicesChanged uses to register/persist buttons and notify the tray.
        private static DiscoveredCidButton[] RescanLogitech()
        {
            if (_logitech == null) return new DiscoveredCidButton[0];
            try { return _logitech.Rescan(); }
            catch (Exception e)
            {
                Log("RescanLogitech failed: " + e.Message);
                throw;
            }
        }

        // DevicesChanged handler: auto-register every discovered CID button in the
        // config (so it shows up and persists) and push the list to the tray UI.
        private static void OnLogitechDevicesChanged(DiscoveredCidButton[] buttons)
        {
            if (buttons == null) return;
            MmfTrayApp tray = _tray;
            if (tray != null)
            {
                // Let the tray marshal config merge + save onto the UI thread so
                // _currentConfig.Buttons is never mutated concurrently with the UI.
                string summary = _logitech != null ? _logitech.LastScanSummary : "";
                try { tray.NotifyDiscoveredButtons(buttons, summary); }
                catch (Exception e) { Log("NotifyDiscoveredButtons failed: " + e.Message); }
                return;
            }
            MmfConfig c = Cfg();
            if (c != null)
            {
                bool changed = false;
                for (int i = 0; i < buttons.Length; i++)
                {
                    DiscoveredCidButton b = buttons[i];
                    if (b == null) continue;
                    if (c.TryMergeDiscoveredButton(b.ButtonId, b.Cid, b.DisplayName))
                    {
                        changed = true;
                    }
                }
                if (changed)
                {
                    try
                    {
                        c.Save();
                        Log("Config: persisted newly discovered Logitech extra button(s).");
                    }
                    catch (Exception e)
                    {
                        Log("Config Save failed after Logitech discovery: " + e.Message);
                    }
                }
            }
        }

        // CidButtonStateChanged handler: a diverted Logitech CID went down/up.
        // On down, honor an armed capture first; then enforce global Enabled and
        // per-app DisableAll (P0-7) before starting a button chord. On up, end the chord.
        private static void OnCidButtonStateChanged(int buttonId, ushort cid, string name, bool isDown)
        {
            if (isDown)
            {
                if (TryConsumeCapture(buttonId, cid, name))
                {
                    if (InputDebugStream.Enabled)
                    {
                        InputDebugStream.Record(InputDebugStream.SourceHidppCid, InputDebugStream.KindSwallowed,
                            (short)buttonId, cid, 0, 0, 0.0, 0.0, 0, 0,
                            InputDebugStream.FlagDiverted | InputDebugStream.FlagSwallowed, "Captured");
                    }
                    return;
                }
                MmfConfig c = Cfg();
                Win32Input.POINT pt;
                if (!Win32Input.GetCursorPos(out pt)) { pt.x = 0; pt.y = 0; }
                ButtonRemap r = ResolveButtonRemap(c, pt.x, pt.y, buttonId);
                bool buttonsOn = c != null && c.Enabled && c.EnableButtons && !_gamingModePaused;
                bool allowToggle = HasToggleMmfBinding(r);
                if (!buttonsOn && !allowToggle)
                {
                    if (InputDebugStream.Enabled)
                    {
                        InputDebugStream.Record(InputDebugStream.SourceHidppCid, InputDebugStream.KindPassThrough,
                            (short)buttonId, cid, 0, 0, 0.0, 0.0, 0, 0,
                            InputDebugStream.FlagDiverted | InputDebugStream.FlagPassThrough, "Disabled");
                    }
                    return;
                }
                ScrollMode cidMode; bool cidInv; double cidSpd; bool cidDisable;
                ResolveRouting(pt.x, pt.y, out cidMode, out cidInv, out cidSpd, out cidDisable);
                if (cidDisable && !allowToggle)
                {
                    if (InputDebugStream.Enabled)
                    {
                        InputDebugStream.Record(InputDebugStream.SourceHidppCid, InputDebugStream.KindPassThrough,
                            (short)buttonId, cid, pt.x, pt.y, 0.0, 0.0, 0, (byte)cidMode,
                            InputDebugStream.FlagDiverted | InputDebugStream.FlagPassThrough, "PerAppDisabled");
                    }
                    return;
                }

                NotifyLive(name);
                if (InputDebugStream.Enabled)
                {
                    byte primaryAct = (byte)(r != null ? (r.DragAction != RemapAction.None ? r.DragAction : r.ClickAction) : RemapAction.None);
                    InputDebugStream.Record(InputDebugStream.SourceHidppCid, InputDebugStream.KindBtnDown,
                        (short)buttonId, cid, pt.x, pt.y, 0.0, 0.0, primaryAct, (byte)cidMode,
                        InputDebugStream.FlagDiverted | InputDebugStream.FlagSwallowed, _appCache.LastResolvedName);
                }
                Log(string.Format("HID++ btn DOWN: id={0} cid=0x{1:X4} pt=({2},{3}) click={4} scroll={5} drag={6}",
                    buttonId, cid, pt.x, pt.y,
                    r != null ? r.ClickAction.ToString() : "none",
                    r != null ? r.ScrollAction.ToString() : "none",
                    r != null ? r.DragAction.ToString() : "none"));
                BeginButton(buttonId, cid, pt.x, pt.y, r);
            }
            else
            {
                bool shouldEnd;
                lock (_btnLock) { shouldEnd = _btnDown && _btnWhichId == buttonId; }
                if (!shouldEnd) return;
                if (InputDebugStream.Enabled)
                {
                    InputDebugStream.Record(InputDebugStream.SourceHidppCid, InputDebugStream.KindBtnUp,
                        (short)buttonId, cid, 0, 0, 0.0, 0.0, 0, 0,
                        InputDebugStream.FlagDiverted | InputDebugStream.FlagSwallowed, "");
                }
                Log(string.Format("HID++ btn UP: id={0} cid=0x{1:X4}", buttonId, cid));
                EndButton(buttonId);
            }
        }

        private static MmfConfig Cfg()
        {
            return _config;
        }

        // Resolve per-app rule and effective routing for the current cursor.
        private static void ResolveRouting(int x, int y, out ScrollMode mode, out bool invert, out double speed, out bool disableAll)
        {
            MmfConfig cfg = Cfg();
            string app = _appCache.ResolveAtPoint(x, y);
            PerAppRule rule = cfg != null ? cfg.FindRuleForProcess(app) : null;

            disableAll = rule != null && rule.DisableAll;
            if (cfg == null)
            {
                mode = ScrollMode.Ptp; invert = false; speed = 1.0;
                return;
            }
            mode = rule != null ? rule.Mode : cfg.DefaultScrollMode;
            invert = rule != null ? rule.ResolveInvertScroll(cfg.InvertScroll) : cfg.InvertScroll;
            speed = (rule != null && rule.OverrideSpeed) ? rule.SpeedScale : cfg.SpeedScale;
        }

        // Route one vertical/horizontal wheel tick through the effective mode.
        // isPreciseMod / isSwiftMod carry the live modifier state (Alt+precise,
        // Ctrl+Shift swift) into the analyzer on the VERTICAL path only; the
        // horizontal / chord paths still use ProcessWheel(rawDelta, true), which
        // has no modifier concept. The two-argument overload keeps every existing
        // caller (physics tests, sim) unchanged.
        private static void RouteWheel(int rawDelta, bool isHorizontal, ScrollMode mode, bool invert, double speed)
        {
            RouteWheel(rawDelta, isHorizontal, mode, invert, speed, false, false);
        }

        private static void RouteWheel(int rawDelta, bool isHorizontal, ScrollMode mode, bool invert, double speed, bool isPreciseMod, bool isSwiftMod)
        {
            RouteWheel(rawDelta, isHorizontal, mode, invert, speed, isPreciseMod, isSwiftMod, false, true);
        }

        private static void RouteWheel(int rawDelta, bool isHorizontal, ScrollMode mode, bool invert, double speed, bool isPreciseMod, bool isSwiftMod, bool isInjected, bool globallyEnabled)
        {
            RouteWheel(rawDelta, isHorizontal, mode, invert, speed, isPreciseMod, isSwiftMod, isInjected, globallyEnabled, false);
        }

        private static void RouteWheel(int rawDelta, bool isHorizontal, ScrollMode mode, bool invert, double speed, bool isPreciseMod, bool isSwiftMod, bool isInjected, bool globallyEnabled, bool fromHWheel)
        {
            // Never let scroll output contend with an active 4-finger desktop or
            // 2-finger pinch gesture on the shared virtual touchpad.
            if (_gestures != null && _gestures.IsActive)
            {
                return;
            }

            double signedSpeed = speed * (invert ? -1.0 : 1.0);

            IPtpTransport ptp = _ptp;
            if (mode == ScrollMode.Ptp && ptp != null && ptp.IsConnected && _scroll != null && _scroll.Healthy)
            {
                ScrollAnalysis a = isHorizontal
                    ? _analyzer.ProcessWheel(rawDelta, true, isPreciseMod, isSwiftMod)
                    : _analyzer.Analyze(rawDelta, isPreciseMod, isSwiftMod);
                MmfConfig cfgLive = Cfg();
                bool preciseActive = isPreciseMod || (cfgLive != null && cfgLive.PreciseScroll);
                double effSpeed = ScrollAnalyzer.BlendPreciseSpeedScale(speed, a.SpeedNormalized, preciseActive);
                double td = ScrollAnalyzer.ClampPostScaleDelta(a.TouchpadDelta * effSpeed, isSwiftMod, a.EmittedNotches);
                // Windows PTP +posX (fingers right) scrolls viewport LEFT, whereas Win32
                // WM_MOUSEHWHEEL +rawDelta (tilt right) means scroll RIGHT. Flip td for
                // native HWheel so Native, SmoothWheel, and PTP share identical direction.
                if (isHorizontal && fromHWheel) td = -td;
                if (invert) td = -td;

                // Forward direction reversal immediately even when sub-notch
                // hi-res input (e.g. raw=-8) did not emit a tick yet!
                if (a.DirectionChanged)
                {
                    if (!a.EmittedTick || Math.Abs(td) <= 0.001)
                        _scroll.NotifyDirectionChange(isHorizontal);
                }

                bool willEmit = a.EmittedTick && Math.Abs(td) > 0.001;
                ScrollDebugLog.LogInput(
                    isHorizontal, rawDelta, isInjected, globallyEnabled, "PTP",
                    a.Accumulator, willEmit, a.DirectionChanged,
                    a.SpeedTicksPerSec, a.AccelPxPerTick, a.SpeedupFactor,
                    effSpeed, willEmit ? td : 0.0,
                    willEmit ? "PTP" : "Dropped");

                if (InputDebugStream.Enabled)
                {
                    byte fl = InputDebugStream.FlagSwallowed;
                    if (isInjected) fl |= InputDebugStream.FlagInjected;
                    if (invert) fl |= InputDebugStream.FlagInverted;
                    if (isHorizontal) fl |= InputDebugStream.FlagHorizontal;
                    if (preciseActive) fl |= InputDebugStream.FlagPrecise;
                    if (isSwiftMod) fl |= InputDebugStream.FlagSwift;
                    InputDebugStream.Record(
                        InputDebugStream.SourceOutputPtp,
                        isHorizontal ? InputDebugStream.KindWheelH : InputDebugStream.KindWheelV,
                        0, 0,
                        rawDelta, willEmit ? 1 : 0,
                        willEmit ? td : 0.0, a.SpeedTicksPerSec,
                        0, (byte)ScrollMode.Ptp, fl, _appCache.LastResolvedName);
                }

                if (!willEmit)
                    return;

                _scroll.SetForegroundAppName(_appCache.LastResolvedName);
                if (isHorizontal)
                    _scroll.AddPhysicsWheel(td, 0, a.DirectionChanged, rawDelta);
                else
                    _scroll.AddPhysicsWheel(0, td, a.DirectionChanged, rawDelta);

                if (!_firstWheelLogged)
                {
                    _firstWheelLogged = true;
                    short d = (short)rawDelta;
                    double tdl = a.TouchpadDelta, sp = a.SpeedTicksPerSec, su = a.SpeedupFactor;
                    ThreadPool.QueueUserWorkItem(delegate {
                        Log(string.Format("FIRST real wheel intercepted (PTP {0}): raw={1} touchpadDelta={2:F2} speedTicksPerSec={3:F2} speedupFactor={4:F3}",
                            isHorizontal ? "H" : "V", d, tdl, sp, su));
                    });
                }
                return;
            }

            double fallbackSpeed = signedSpeed;
            MmfConfig cfgFb = Cfg();
            bool preciseFb = isPreciseMod || (cfgFb != null && cfgFb.PreciseScroll);
            double fbTps = 0.0, fbPx = 0.0, fbSu = 1.0, fbAcc = 0.0;
            bool fbFlip = false;
            if (preciseFb)
            {
                ScrollAnalysis sa = isHorizontal
                    ? _analyzer.ProcessWheel(rawDelta, true, isPreciseMod, isSwiftMod)
                    : _analyzer.Analyze(rawDelta, isPreciseMod, isSwiftMod);
                double effFb = ScrollAnalyzer.BlendPreciseSpeedScale(speed, sa.SpeedNormalized, true);
                fallbackSpeed = effFb * (invert ? -1.0 : 1.0);
                fbTps = sa.SpeedTicksPerSec;
                fbPx = sa.AccelPxPerTick;
                fbSu = sa.SpeedupFactor;
                fbAcc = sa.Accumulator;
                fbFlip = sa.DirectionChanged;
            }
            double units = rawDelta * fallbackSpeed;
            // For Shift+Wheel / HorizontalScroll chord (fromHWheel==false), wheel DOWN
            // (rawDelta < 0) conventionally scrolls RIGHT (+MOUSEEVENTF_HWHEEL).
            if (isHorizontal && !fromHWheel) units = -units;
            int unitSign = units > 0.001 ? 1 : (units < -0.001 ? -1 : 0);
            if (unitSign != 0)
            {
                if (isHorizontal)
                {
                    if (_lastSwSignX != 0 && _lastSwSignX != unitSign) fbFlip = true;
                    _lastSwSignX = unitSign;
                }
                else
                {
                    if (_lastSwSignY != 0 && _lastSwSignY != unitSign) fbFlip = true;
                    _lastSwSignY = unitSign;
                }
            }
            ScrollDebugLog.LogInput(
                isHorizontal, rawDelta, isInjected, globallyEnabled,
                mode == ScrollMode.SmoothWheel ? "SW" : "PTP->SW",
                fbAcc, Math.Abs(units) > 0.001, fbFlip,
                fbTps, fbPx, fbSu, Math.Abs(fallbackSpeed), units, "SmoothWheel");
            if (InputDebugStream.Enabled)
            {
                byte fl = InputDebugStream.FlagSwallowed;
                if (isInjected) fl |= InputDebugStream.FlagInjected;
                if (invert) fl |= InputDebugStream.FlagInverted;
                if (isHorizontal) fl |= InputDebugStream.FlagHorizontal;
                if (preciseFb) fl |= InputDebugStream.FlagPrecise;
                if (isSwiftMod) fl |= InputDebugStream.FlagSwift;
                InputDebugStream.Record(
                    InputDebugStream.SourceOutputWheel,
                    isHorizontal ? InputDebugStream.KindWheelH : InputDebugStream.KindWheelV,
                    0, 0,
                    rawDelta, 1,
                    units, Math.Abs(fallbackSpeed),
                    0, (byte)ScrollMode.SmoothWheel, fl, _appCache.LastResolvedName);
            }
            if (isHorizontal)
                _smoothWheel.AddWheel(units, 0.0, fbFlip);
            else
                _smoothWheel.AddWheel(0.0, units, fbFlip);

            if (!_firstWheelLogged)
            {
                _firstWheelLogged = true;
                short d = (short)rawDelta;
                double u = units;
                ThreadPool.QueueUserWorkItem(delegate {
                    Log(string.Format("FIRST real wheel intercepted (SmoothWheel {0}): raw={1} units={2:F1}",
                        isHorizontal ? "H" : "V", d, u));
                });
            }
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0)
                return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);

            Win32Input.MSLLHOOKSTRUCT info = (Win32Input.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Win32Input.MSLLHOOKSTRUCT));

            // Pass OUR OWN injected smooth-wheel events straight through, with no
            // re-processing, so there is zero feedback loop. Match on the magic
            // tag stamped into dwExtraInfo by SmoothWheelSession / RemapEngine.
            if (info.dwExtraInfo.ToUInt64() == SmoothWheelSession.MagicTag)
                return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);

            int msg = wParam.ToInt32();
            bool isInjected = (info.flags & (Win32Input.LLMHF_INJECTED | Win32Input.LLMHF_LOWER_IL_INJECTED)) != 0;
            // Parallels/VMware/RDP pointer integration injects WM_MOUSEMOVE with
            // LLMHF_INJECTED; MmfWinBridge itself never injects WM_MOUSEMOVE. Allow
            // WM_MOUSEMOVE through while a chord button is held (or Smart Zoom /
            // post-flick cursor suppression is active) so button+drag gestures work
            // identically on VMs and bare metal.
            bool allowInjectedMove = (msg == Win32Input.WM_MOUSEMOVE)
                && (_btnDown || (_smartZoom != null && _smartZoom.IsZoomed)
                    || (_pointerFreeze != null && _pointerFreeze.IsPostFlickSuppressed));
            if (isInjected && !_acceptInjected && !allowInjectedMove)
            {
                // Enqueue a pass-through sentinel for unrelated third-party untagged
                // SendInput wheel events so their WM_INPUT(hDevice == 0, extraInfo == 0)
                // matches its own sentinel instead of stealing a queued real mouse tick.
                if ((msg == Win32Input.WM_MOUSEWHEEL || msg == Win32Input.WM_MOUSEHWHEEL)
                    && info.dwExtraInfo.ToUInt64() == 0
                    && _rawInput != null && _rawInput.IsRunning)
                {
                    short injDelta = unchecked((short)((info.mouseData >> 16) & 0xFFFF));
                    if (injDelta != 0)
                    {
                        EnqueuePassThroughSentinel(msg == Win32Input.WM_MOUSEHWHEEL, injDelta, true);
                    }
                }
                return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }

            MmfConfig cfg = Cfg();
            bool globallyEnabled = cfg != null && cfg.Enabled && !_gamingModePaused;
            bool scrollActive = globallyEnabled && cfg.EnableScroll;
            bool buttonsActive = globallyEnabled && cfg.EnableButtons;

            // Lock-free (~2 ns) wake-on-activity fallback: when RawInputListener is
            // active, it identifies exact Logitech VID_046D mouse packets and wakes
            // the receiver without probing on non-Logitech mice/trackpads; if RawInput
            // is unavailable, fall back to waking from WH_MOUSE_LL on real mouse input.
            if (!isInjected && _rawInput == null)
            {
                LogitechHidppRuntime logiWake = _logitech;
                if (logiWake != null) logiWake.NotifyUserMouseActivity();
            }

            // Catch-to-stop any active drag fling/flywheel & clear post-flick cursor
            // suppression immediately when the user left-clicks, and handle ModTap.
            if (msg == Win32Input.WM_LBUTTONDOWN)
            {
                if (_pointerFreeze != null) _pointerFreeze.ClearPostFlickSuppression();
                CancelPanFling();
                _mediaFlywheel.StopFlywheel();
                CancelRotateZoomFling(true);
                _ncIsOpen = false;
                _ncOffset = 0.0;
                if (buttonsActive && cfg != null && cfg.ModTapEnabled && _btnDown
                    && cfg.ModTapLeftClickAction != RemapAction.None
                    && cfg.ModTapLeftClickAction != RemapAction.DefaultPassThrough)
                {
                    bool matchedModTap = false;
                    lock (_btnLock)
                    {
                        if (_btnDown && _btnWhichId == cfg.ModTapButtonId)
                        {
                            _btnUsedAsChord = true;
                            CancelHoldTimerLocked();
                            _modTapLeftSwallowed = true;
                            matchedModTap = true;
                        }
                    }
                    if (matchedModTap)
                    {
                        CancelPendingMultiClick();
                        if (_remap != null) _remap.ExecuteClick(cfg.ModTapLeftClickAction);
                        return new IntPtr(1);
                    }
                }
                return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }
            if (msg == Win32Input.WM_LBUTTONUP)
            {
                if (_modTapLeftSwallowed)
                {
                    _modTapLeftSwallowed = false;
                    return new IntPtr(1);
                }
                return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }

            // ---- Right Button (ModTap layer + opt-in RightClickDragEnabled Button 2) ----
            if (msg == Win32Input.WM_RBUTTONDOWN)
            {
                if (_pointerFreeze != null) _pointerFreeze.ClearPostFlickSuppression();
                CancelPanFling();
                _mediaFlywheel.StopFlywheel();
                CancelRotateZoomFling(true);
                if (buttonsActive && cfg != null && cfg.ModTapEnabled && _btnDown
                    && cfg.ModTapRightClickAction != RemapAction.None
                    && cfg.ModTapRightClickAction != RemapAction.DefaultPassThrough)
                {
                    bool matchedModTap = false;
                    lock (_btnLock)
                    {
                        if (_btnDown && _btnWhichId == cfg.ModTapButtonId)
                        {
                            _btnUsedAsChord = true;
                            CancelHoldTimerLocked();
                            _modTapRightSwallowed = true;
                            matchedModTap = true;
                        }
                    }
                    if (matchedModTap)
                    {
                        CancelPendingMultiClick();
                        if (_remap != null) _remap.ExecuteClick(cfg.ModTapRightClickAction);
                        return new IntPtr(1);
                    }
                }
                if (cfg != null && cfg.RightClickDragEnabled)
                {
                    ButtonRemap r2 = ResolveButtonRemap(cfg, info.pt.x, info.pt.y, MmfConfig.ButtonRight);
                    bool hasR2Binding = r2 != null && (
                        r2.DragAction != RemapAction.None
                        || (r2.ScrollAction != RemapAction.None && r2.ScrollAction != RemapAction.DefaultPassThrough)
                        || (r2.HoldAction != RemapAction.None && r2.HoldAction != RemapAction.DefaultPassThrough)
                        || (r2.DoubleClickAction != RemapAction.None && r2.DoubleClickAction != RemapAction.DefaultPassThrough)
                        || (r2.TripleClickAction != RemapAction.None && r2.TripleClickAction != RemapAction.DefaultPassThrough)
                        || (r2.ClickAction != RemapAction.None && r2.ClickAction != RemapAction.DefaultPassThrough));
                    bool allowR2Toggle = HasToggleMmfBinding(r2);
                    if (hasR2Binding && (buttonsActive || allowR2Toggle))
                    {
                        ScrollMode r2Mode; bool r2Inv; double r2Spd; bool r2Disable;
                        ResolveRouting(info.pt.x, info.pt.y, out r2Mode, out r2Inv, out r2Spd, out r2Disable);
                        if (!r2Disable || allowR2Toggle)
                        {
                            NotifyLive("Right Click");
                            return BeginButton(MmfConfig.ButtonRight, 0, info.pt.x, info.pt.y, r2);
                        }
                    }
                }
                return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }
            if (msg == Win32Input.WM_RBUTTONUP)
            {
                if (_modTapRightSwallowed)
                {
                    _modTapRightSwallowed = false;
                    return new IntPtr(1);
                }
                if (_btnDown && _btnWhichId == MmfConfig.ButtonRight)
                {
                    return EndButton(MmfConfig.ButtonRight);
                }
                return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }

            // ---- Button DOWN (Middle=3 / X1=Back=4 / X2=Forward=5) ----
            if (msg == Win32Input.WM_MBUTTONDOWN)
            {
                if (_pointerFreeze != null) _pointerFreeze.ClearPostFlickSuppression();
                // Capture is checked BEFORE globallyEnabled: clicking the '+'
                // capture dropzone must always capture the next press even when
                // MMF is paused/disabled.
                if (TryConsumeCapture(MmfConfig.ButtonMiddle, 0, MmfConfig.DefaultDisplayNameForButton(MmfConfig.ButtonMiddle, 0)))
                {
                    _capturedWin32BtnId = MmfConfig.ButtonMiddle;
                    if (InputDebugStream.Enabled)
                    {
                        InputDebugStream.Record(InputDebugStream.SourceWin32Hook, InputDebugStream.KindSwallowed,
                            MmfConfig.ButtonMiddle, 0, info.pt.x, info.pt.y, 0.0, 0.0, 0, 0, InputDebugStream.FlagSwallowed, "Captured");
                    }
                    return new IntPtr(1);
                }
                ButtonRemap mr = ResolveButtonRemap(cfg, info.pt.x, info.pt.y, MmfConfig.ButtonMiddle);
                bool allowMidToggle = HasToggleMmfBinding(mr);
                if (!buttonsActive && !allowMidToggle)
                {
                    if (InputDebugStream.Enabled)
                    {
                        InputDebugStream.Record(InputDebugStream.SourceWin32Hook, InputDebugStream.KindPassThrough,
                            MmfConfig.ButtonMiddle, 0, info.pt.x, info.pt.y, 0.0, 0.0, 0, 0, InputDebugStream.FlagPassThrough, "Disabled");
                    }
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }
                // P0-7 fix: honor PerAppRule.DisableAll on button chords/clicks.
                ScrollMode bmMode; bool bmInv; double bmSpd; bool bmDisable;
                ResolveRouting(info.pt.x, info.pt.y, out bmMode, out bmInv, out bmSpd, out bmDisable);
                if (bmDisable && !allowMidToggle)
                {
                    if (InputDebugStream.Enabled)
                    {
                        InputDebugStream.Record(InputDebugStream.SourceWin32Hook, InputDebugStream.KindPassThrough,
                            MmfConfig.ButtonMiddle, 0, info.pt.x, info.pt.y, 0.0, 0.0, 0, (byte)bmMode, InputDebugStream.FlagPassThrough, "PerAppDisabled");
                    }
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }
                if (InputDebugStream.Enabled)
                {
                    InputDebugStream.Record(InputDebugStream.SourceWin32Hook, InputDebugStream.KindBtnDown,
                        MmfConfig.ButtonMiddle, 0, info.pt.x, info.pt.y, 0.0, 0.0,
                        (byte)(mr != null ? mr.ClickAction : RemapAction.DefaultPassThrough), (byte)bmMode,
                        InputDebugStream.FlagSwallowed, _appCache.LastResolvedName);
                }
                NotifyLive("Middle Click");
                return BeginButton(MmfConfig.ButtonMiddle, 0, info.pt.x, info.pt.y, mr);
            }
            if (msg == Win32Input.WM_XBUTTONDOWN)
            {
                if (_pointerFreeze != null) _pointerFreeze.ClearPostFlickSuppression();
                int whichId;
                // An unknown X-button high word: nothing we handle, pass through.
                if (!TryMapXButton(info.mouseData, out whichId))
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                // Capture BEFORE globallyEnabled (see WM_MBUTTONDOWN above).
                if (TryConsumeCapture(whichId, 0, MmfConfig.DefaultDisplayNameForButton(whichId, 0)))
                {
                    _capturedWin32BtnId = whichId;
                    if (InputDebugStream.Enabled)
                    {
                        InputDebugStream.Record(InputDebugStream.SourceWin32Hook, InputDebugStream.KindSwallowed,
                            (short)whichId, 0, info.pt.x, info.pt.y, 0.0, 0.0, 0, 0, InputDebugStream.FlagSwallowed, "Captured");
                    }
                    return new IntPtr(1);
                }
                ButtonRemap xr = ResolveButtonRemap(cfg, info.pt.x, info.pt.y, whichId);
                bool allowXToggle = HasToggleMmfBinding(xr);
                if (!buttonsActive && !allowXToggle)
                {
                    if (InputDebugStream.Enabled)
                    {
                        InputDebugStream.Record(InputDebugStream.SourceWin32Hook, InputDebugStream.KindPassThrough,
                            (short)whichId, 0, info.pt.x, info.pt.y, 0.0, 0.0, 0, 0, InputDebugStream.FlagPassThrough, "Disabled");
                    }
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }
                // P0-7 fix: honor PerAppRule.DisableAll on X1/X2 button chords/clicks.
                ScrollMode bxMode; bool bxInv; double bxSpd; bool bxDisable;
                ResolveRouting(info.pt.x, info.pt.y, out bxMode, out bxInv, out bxSpd, out bxDisable);
                if (bxDisable && !allowXToggle)
                {
                    if (InputDebugStream.Enabled)
                    {
                        InputDebugStream.Record(InputDebugStream.SourceWin32Hook, InputDebugStream.KindPassThrough,
                            (short)whichId, 0, info.pt.x, info.pt.y, 0.0, 0.0, 0, (byte)bxMode, InputDebugStream.FlagPassThrough, "PerAppDisabled");
                    }
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }
                if (InputDebugStream.Enabled)
                {
                    InputDebugStream.Record(InputDebugStream.SourceWin32Hook, InputDebugStream.KindBtnDown,
                        (short)whichId, 0, info.pt.x, info.pt.y, 0.0, 0.0,
                        (byte)(xr != null ? xr.ClickAction : RemapAction.DefaultPassThrough), (byte)bxMode,
                        InputDebugStream.FlagSwallowed, _appCache.LastResolvedName);
                }
                NotifyLive(whichId == MmfConfig.ButtonBack ? "Back Button" : "Forward Button");
                return BeginButton(whichId, 0, info.pt.x, info.pt.y, xr);
            }

            // ---- Swallow the UP that matches a captured Win32 button-down ----
            if (_capturedWin32BtnId != -1)
            {
                if (msg == Win32Input.WM_MBUTTONUP && _capturedWin32BtnId == MmfConfig.ButtonMiddle)
                {
                    _capturedWin32BtnId = -1;
                    return new IntPtr(1);
                }
                if (msg == Win32Input.WM_XBUTTONUP)
                {
                    int upId;
                    if (TryMapXButton(info.mouseData, out upId) && upId == _capturedWin32BtnId)
                    {
                        _capturedWin32BtnId = -1;
                        return new IntPtr(1);
                    }
                }
            }

            // ---- PointerFreeze cursor suppression during frozen drag ----
            if (msg == Win32Input.WM_MOUSEMOVE && _pointerFreeze != null && _pointerFreeze.IsFrozen)
            {
                if (!_btnDown)
                {
                    UnfreezePointer();
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }
                // On Parallels/RDP absolute mouse integration (or if RawInput failed),
                // WM_INPUT does not emit relative RAWMOUSE deltas; fall back cleanly to
                // MSLLHOOKSTRUCT.pt deltas while still suppressing OS cursor motion.
                if (!_freezeSawRawRelative && (isInjected || _rawInput == null))
                {
                    int fbDx, fbDy;
                    lock (_btnLock)
                    {
                        if (!_btnDown)
                        {
                            UnfreezePointer();
                            return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                        }
                        fbDx = info.pt.x - _btnLastX;
                        fbDy = info.pt.y - _btnLastY;
                        _btnLastX = info.pt.x;
                        _btnLastY = info.pt.y;
                    }
                    if (fbDx != 0 || fbDy != 0)
                    {
                        ProcessActiveDragDelta(fbDx, fbDy, info.pt.x, info.pt.y, false, isInjected);
                    }
                }
                return new IntPtr(1);
            }

            // ---- PointerFreeze 150 ms post-flick cursor suppression (PointerFreeze.m:281-315) ----
            if (msg == Win32Input.WM_MOUSEMOVE && !_btnDown && _pointerFreeze != null && _pointerFreeze.IsPostFlickSuppressed)
            {
                return new IntPtr(1);
            }

            // ---- Smart Zoom cursor follow ----
            if (msg == Win32Input.WM_MOUSEMOVE && !_btnDown)
            {
                if (_smartZoom != null && _smartZoom.IsZoomed)
                {
                    _smartZoom.UpdateCursor(info.pt.x, info.pt.y);
                }
            }

            // ---- Button DRAG (held button + move) ----
            if (msg == Win32Input.WM_MOUSEMOVE && _btnDown)
            {
                if (_smartZoom != null && _smartZoom.IsZoomed)
                {
                    _smartZoom.UpdateCursor(info.pt.x, info.pt.y);
                }

                int rawDx, rawDy;
                lock (_btnLock)
                {
                    if (!_btnDown) return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                    // Fix B: strict mutual exclusion -- once this button hold acted as a
                    // scroll chord (e.g. Back + Scroll HorizontalScroll), mouse drift can
                    // NEVER activate SmoothPanScroll or any DragAction!
                    if (_btnUsedAsScrollChord || _btnHoldFired)
                        return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                    rawDx = info.pt.x - _btnLastX;
                    rawDy = info.pt.y - _btnLastY;
                    _btnLastX = info.pt.x;
                    _btnLastY = info.pt.y;
                }

                if (rawDx != 0 || rawDy != 0)
                {
                    if (_rawInput != null && _btnDown && !_btnDragTriggered && !_btnUsedAsChord && HasPendingButtonChordWheel())
                    {
                        _rawInput.DrainPendingRawInputs();
                    }
                    ProcessActiveDragDelta(rawDx, rawDy, info.pt.x, info.pt.y, false, isInjected);
                }
                if (_pointerFreeze != null && _pointerFreeze.IsFrozen)
                {
                    return new IntPtr(1);
                }
                return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }

            // ---- Button UP ----
            if (msg == Win32Input.WM_MBUTTONUP && _btnDown && _btnWhichId == MmfConfig.ButtonMiddle)
            {
                return EndButton(MmfConfig.ButtonMiddle);
            }
            if (msg == Win32Input.WM_XBUTTONUP && _btnDown)
            {
                int upId;
                if (TryMapXButton(info.mouseData, out upId) && upId == _btnWhichId)
                    return EndButton(upId);
                // An X-up for a button we are not tracking: pass through.
                return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }

            // ---- Wheel ----
            if (msg == Win32Input.WM_MOUSEWHEEL || msg == Win32Input.WM_MOUSEHWHEEL)
            {
                bool hwheel = msg == Win32Input.WM_MOUSEHWHEEL;
                short rawDelta = unchecked((short)((info.mouseData >> 16) & 0xFFFF));
                if (rawDelta == 0)
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                bool useRawWheelCorrelation = !isInjected && _rawInput != null && _rawInput.IsRunning;

                // Live modifier bitmask (checked once per event, honoring customizable masks).
                int curMods = GetCurrentKeyModMask();
                int modHoriz = cfg != null ? cfg.GetEffectiveModHorizontalMask() : MmfConfig.KeyModShift;
                int modZoom = cfg != null ? cfg.GetEffectiveModZoomMask() : MmfConfig.KeyModCtrl;
                int modPrecise = cfg != null ? cfg.GetEffectiveModPreciseMask() : MmfConfig.KeyModAlt;
                int modSwift = cfg != null ? cfg.GetEffectiveModSwiftMask() : (MmfConfig.KeyModCtrl | MmfConfig.KeyModShift);

                // ---- Horizontal wheel tilt (WM_MOUSEHWHEEL) ----
                // delta<0 == tilt left (ButtonId 6), delta>0 == tilt right (ButtonId 7).
                if (hwheel)
                {
                    int tiltId = rawDelta < 0 ? ButtonTiltLeft : ButtonTiltRight;
                    string tiltName = rawDelta < 0 ? "Tilt Wheel Left" : "Tilt Wheel Right";

                    // Capture BEFORE globallyEnabled: tilt can be bound even when paused.
                    if (TryConsumeCapture(tiltId, 0, tiltName))
                        return new IntPtr(1);

                    // P0-7 fix: gate tilt remap on BOTH buttonsActive (or ToggleMmf) AND !disableAll.
                    ButtonRemap tiltRemap = ResolveButtonRemap(cfg, info.pt.x, info.pt.y, tiltId);
                    bool allowTiltToggle = HasToggleMmfBinding(tiltRemap);
                    if (buttonsActive || allowTiltToggle)
                    {
                        ScrollMode tMode; bool tInv; double tSpd; bool tDisable;
                        ResolveRouting(info.pt.x, info.pt.y, out tMode, out tInv, out tSpd, out tDisable);
                        if (!tDisable || allowTiltToggle)
                        {
                            if (tiltRemap != null && tiltRemap.ClickAction != RemapAction.None
                                && tiltRemap.ClickAction != RemapAction.DefaultPassThrough)
                            {
                                SwallowedWheelEntry tiltEntry = new SwallowedWheelEntry();
                                tiltEntry.FromHWheel = true;
                                tiltEntry.RawDelta = rawDelta;
                                tiltEntry.CursorX = info.pt.x;
                                tiltEntry.CursorY = info.pt.y;
                                tiltEntry.IsInjected = isInjected;
                                tiltEntry.GloballyEnabled = globallyEnabled;
                                tiltEntry.ScrollActive = scrollActive;
                                tiltEntry.IsTiltRemap = true;
                                tiltEntry.TiltId = tiltId;
                                tiltEntry.TiltName = tiltName;
                                tiltEntry.TiltRemap = tiltRemap;
                                tiltEntry.AppName = _appCache.LastResolvedName;
                                if (useRawWheelCorrelation)
                                    EnqueueSwallowedWheel(tiltEntry);
                                else
                                    ProcessSwallowedWheel(tiltEntry);
                                return new IntPtr(1);
                            }
                        }
                    }
                    // No tilt remap (or disabled): fall through to normal horizontal scroll below.
                }

                // Customizable Zoom modifier (default Ctrl+Wheel) or active PTP pinch fallback:
                // pass through cleanly so EVERY Windows app zooms natively with zero feedback loop.
                if (!hwheel && modZoom != MmfConfig.KeyModNone && curMods == modZoom)
                {
                    CancelPanFling();
                    _mediaFlywheel.StopFlywheel();
                    CancelRotateZoomFling(true);
                    bool gestureActive = (_gestures != null && _gestures.IsActive);
                    if (!gestureActive)
                    {
                        if (_scroll != null) _scroll.CancelPending();
                        if (_smoothWheel != null) _smoothWheel.CancelPending();
                        _analyzer.Reset();
                        _lastSwSignX = 0;
                        _lastSwSignY = 0;
                    }
                    ScrollDebugLog.LogInput(hwheel, rawDelta, isInjected, scrollActive, "CtrlZoom", 0.0, true, false, 0.0, 0.0, 1.0, 1.0, 0.0, "PassThrough");
                    if (InputDebugStream.Enabled)
                    {
                        InputDebugStream.Record(InputDebugStream.SourceWin32Hook, InputDebugStream.KindPassThrough,
                            0, 0, rawDelta, 0, 0.0, 0.0, 0, (byte)ScrollMode.Native, InputDebugStream.FlagPassThrough, "CtrlZoom");
                    }
                    if (useRawWheelCorrelation)
                        EnqueuePassThroughSentinel(hwheel, rawDelta, false);
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }
                if (!hwheel && (curMods & MmfConfig.KeyModCtrl) != 0 && _gestures != null && _gestures.IsActive)
                {
                    if (useRawWheelCorrelation)
                        EnqueuePassThroughSentinel(hwheel, rawDelta, false);
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }

                // Customizable modifier-driven analyzer flags:
                bool isPreciseMod = !hwheel && modPrecise != MmfConfig.KeyModNone && curMods == modPrecise;
                bool isSwiftMod = !hwheel && modSwift != MmfConfig.KeyModNone && curMods == modSwift;

                // Held-button + wheel chord takes priority over plain scrolling ONLY when
                // the held button actually has a ScrollAction bound (P0-8 fix).
                if (_btnDown && buttonsActive)
                {
                    int heldId;
                    bool stillHeld;
                    ButtonRemap heldRemap;
                    bool dragActiveNow;
                    ushort heldCid = 0;
                    lock (_btnLock)
                    {
                        stillHeld = _btnDown;
                        heldId = _btnWhichId;
                        heldCid = _btnWhichCid;
                        heldRemap = _btnActiveRemap;
                        dragActiveNow = _btnDragTriggered;
                    }
                    if (stillHeld)
                    {
                        ButtonRemap remap = heldRemap != null ? heldRemap : ResolveButtonRemap(cfg, info.pt.x, info.pt.y, heldId);
                        RemapAction scrollAction = remap != null ? remap.ScrollAction : RemapAction.None;

                        // Fix B + P0-8: if ScrollAction is bound, lock out drag/SmoothPanScroll;
                        // if ScrollAction is None while a drag is actively triggered, swallow
                        // accidental wheel bumps cleanly!
                        if (scrollAction != RemapAction.None && scrollAction != RemapAction.DefaultPassThrough)
                        {
                            ScrollMode cMode = ScrollMode.Ptp;
                            bool cInvert = false;
                            double cSpeed = 1.0;
                            bool cDisable = false;
                            if (scrollAction == RemapAction.HorizontalScroll
                                || scrollAction == RemapAction.SmoothPanScroll
                                || scrollAction == RemapAction.SwiftScroll
                                || scrollAction == RemapAction.PreciseScrollChord)
                            {
                                ResolveRouting(info.pt.x, info.pt.y, out cMode, out cInvert, out cSpeed, out cDisable);
                            }

                            SwallowedWheelEntry chordEntry = new SwallowedWheelEntry();
                            chordEntry.FromHWheel = hwheel;
                            chordEntry.RawDelta = rawDelta;
                            chordEntry.CursorX = info.pt.x;
                            chordEntry.CursorY = info.pt.y;
                            chordEntry.IsInjected = isInjected;
                            chordEntry.GloballyEnabled = globallyEnabled;
                            chordEntry.ScrollActive = scrollActive;
                            chordEntry.IsPreciseMod = isPreciseMod;
                            chordEntry.IsSwiftMod = isSwiftMod;
                            chordEntry.Mode = cMode;
                            chordEntry.Invert = cInvert;
                            chordEntry.Speed = cSpeed;
                            chordEntry.DisableAll = cDisable;
                            chordEntry.IsButtonChord = true;
                            chordEntry.HeldBtnId = heldId;
                            chordEntry.HeldBtnCid = heldCid;
                            chordEntry.ScrollAction = scrollAction;
                            chordEntry.AppName = _appCache.LastResolvedName;
                            if (useRawWheelCorrelation)
                                EnqueueSwallowedWheel(chordEntry);
                            else
                                ProcessSwallowedWheel(chordEntry);
                            return new IntPtr(1);
                        }
                        else if (dragActiveNow)
                        {
                            // Accidental wheel bump while actively holding a drag-only button -> swallow cleanly.
                            // Enqueue a swallow-only entry when correlating WM_INPUT so a synthesized Win11 PTP
                            // echo (hDevice == 0, extraInfo == 0) over a legacy Win32 control is still re-emitted
                            // during an active SmoothPanScroll drag while real wheel bumps stay swallowed.
                            if (useRawWheelCorrelation)
                            {
                                SwallowedWheelEntry swallowEntry = new SwallowedWheelEntry();
                                swallowEntry.FromHWheel = hwheel;
                                swallowEntry.RawDelta = rawDelta;
                                swallowEntry.IsSwallowOnly = true;
                                EnqueueSwallowedWheel(swallowEntry);
                            }
                            return new IntPtr(1);
                        }
                    }
                }

                // Plain scroll: resolve per-app routing.
                ScrollMode emode; bool einvert; double espeed; bool edisable;
                ResolveRouting(info.pt.x, info.pt.y, out emode, out einvert, out espeed, out edisable);

                if (!scrollActive || edisable || emode == ScrollMode.Native)
                {
                    CancelPanFling();
                    _mediaFlywheel.StopFlywheel();
                    CancelRotateZoomFling(true);
                    if (!_btnDown && _gestures != null && _gestures.IsAutoPinchActive)
                        _gestures.EndPinch();
                    ScrollDebugLog.LogInput(hwheel, rawDelta, isInjected, scrollActive,
                        emode.ToString(), 0.0, false, false, 0.0, 0.0, 1.0, 0.0, 0.0, "Native");
                    if (InputDebugStream.Enabled)
                    {
                        byte fl = InputDebugStream.FlagPassThrough;
                        if (hwheel) fl |= InputDebugStream.FlagHorizontal;
                        if (isInjected) fl |= InputDebugStream.FlagInjected;
                        string why = !scrollActive ? "Disabled" : (edisable ? "PerAppDisabled" : "Native");
                        InputDebugStream.Record(InputDebugStream.SourceWin32Hook, InputDebugStream.KindPassThrough,
                            0, 0, rawDelta, 0, 0.0, 0.0, 0, (byte)emode, fl, why);
                    }
                    if (useRawWheelCorrelation)
                        EnqueuePassThroughSentinel(hwheel, rawDelta, false);
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }

                // Customizable horizontal modifier (default Shift+Wheel).
                bool isHorizontal = hwheel || (!hwheel && modHoriz != MmfConfig.KeyModNone && curMods == modHoriz);

                // Guard: SmoothWheel needs _smoothWheel; PTP falls back to
                // SmoothWheel when unhealthy. If neither path can run, pass
                // through so scrolling never dies.
                IPtpTransport ptp = _ptp;
                bool ptpUsable = ptp != null && ptp.IsConnected && _scroll != null && _scroll.Healthy;
                if (emode == ScrollMode.Ptp && !ptpUsable)
                {
                    if (_scroll != null && !_scroll.Healthy)
                        ScrollDebugLog.WarnUnhealthy("hook_fallback_to_smoothwheel");
                    if (_smoothWheel == null)
                    {
                        ScrollDebugLog.LogInput(isHorizontal, rawDelta, isInjected, scrollActive, emode.ToString(), 0.0, false, false, 0.0, 0.0, 1.0, 0.0, 0.0, "Native");
                        if (useRawWheelCorrelation)
                            EnqueuePassThroughSentinel(hwheel, rawDelta, false);
                        return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                    }
                }
                if (emode == ScrollMode.SmoothWheel && _smoothWheel == null)
                {
                    ScrollDebugLog.LogInput(isHorizontal, rawDelta, isInjected, scrollActive, emode.ToString(), 0.0, false, false, 0.0, 0.0, 1.0, 0.0, 0.0, "Native");
                    if (useRawWheelCorrelation)
                        EnqueuePassThroughSentinel(hwheel, rawDelta, false);
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }

                // UIPI guard: when running unelevated on SyntheticTouchpad, InjectSyntheticPointerInput
                // fails with ERROR_ACCESS_DENIED (5) against elevated Admin windows. Pass wheel events
                // through natively so elevated windows still scroll instead of becoming a black hole.
                if (emode == ScrollMode.Ptp && ptpUsable
                    && !_isCurrentProcessElevated
                    && string.Equals(_activePtpBackend, "SyntheticTouchpad", StringComparison.OrdinalIgnoreCase)
                    && IsWindowProcessElevatedAtPoint(info.pt.x, info.pt.y))
                {
                    long nowUipi = NowMs();
                    long prevUipi = Interlocked.Read(ref _uipiLastLogMs);
                    if (prevUipi == 0 || (nowUipi - prevUipi) >= 5000)
                    {
                        Interlocked.Exchange(ref _uipiLastLogMs, nowUipi);
                        ScrollDebugLog.Enqueue(string.Format(
                            System.Globalization.CultureInfo.InvariantCulture,
                            "[{0}] [UIPI_PASS] target window is elevated; passing {1} wheel raw={2} through natively",
                            DateTime.Now.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture),
                            hwheel ? "H" : "V", rawDelta));
                    }
                    if (InputDebugStream.Enabled)
                    {
                        byte fl = InputDebugStream.FlagPassThrough;
                        if (hwheel) fl |= InputDebugStream.FlagHorizontal;
                        InputDebugStream.RecordIndexed(InputDebugStream.SourceWin32Hook, InputDebugStream.KindPassThrough,
                            0, 0, rawDelta, 0, 0.0, 0.0, 0, (byte)emode, fl, InputDebugStream.TagUipiElevated);
                    }
                    if (useRawWheelCorrelation)
                        EnqueuePassThroughSentinel(hwheel, rawDelta, false);
                    return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }

                SwallowedWheelEntry wheelEntry = new SwallowedWheelEntry();
                wheelEntry.FromHWheel = hwheel;
                wheelEntry.RawDelta = rawDelta;
                wheelEntry.CursorX = info.pt.x;
                wheelEntry.CursorY = info.pt.y;
                wheelEntry.IsInjected = isInjected;
                wheelEntry.GloballyEnabled = globallyEnabled;
                wheelEntry.ScrollActive = scrollActive;
                wheelEntry.IsHorizontal = isHorizontal;
                wheelEntry.IsPreciseMod = isPreciseMod;
                wheelEntry.IsSwiftMod = isSwiftMod;
                wheelEntry.ShouldSuppressAltMenu = isPreciseMod && (curMods & MmfConfig.KeyModAlt) != 0;
                wheelEntry.Mode = emode;
                wheelEntry.Invert = einvert;
                wheelEntry.Speed = espeed;
                wheelEntry.DisableAll = edisable;
                wheelEntry.AppName = _appCache.LastResolvedName;

                if (useRawWheelCorrelation)
                {
                    // Defer RouteWheel until WM_INPUT classifies hDevice != 0 (real mouse)
                    // vs hDevice == 0 (Windows 11 25H2 PTP -> WM_MOUSEWHEEL echo).
                    EnqueueSwallowedWheel(wheelEntry);
                }
                else
                {
                    ProcessSwallowedWheel(wheelEntry);
                }
                return new IntPtr(1);
            }

            return Win32Input.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        private static void OnFrozenRawDelta(int rawDx, int rawDy)
        {
            if (!_btnDown)
            {
                UnfreezePointer();
                return;
            }
            int ax = _pointerFreeze != null ? _pointerFreeze.AnchorX : 0;
            int ay = _pointerFreeze != null ? _pointerFreeze.AnchorY : 0;
            ProcessActiveDragDelta(rawDx, rawDy, ax, ay, true, false);
        }

        private static void ProcessActiveDragDelta(int rawDx, int rawDy, int cursorX, int cursorY, bool fromRawInput, bool isInjected)
        {
            int heldId;
            int totalDx, totalDy;
            int absDx, absDy;
            int downX, downY;
            double dpiScale;
            ButtonRemap activeRemap;
            lock (_btnLock)
            {
                if (!_btnDown || _btnUsedAsScrollChord || _btnHoldFired) return;
                dpiScale = _btnDpiScale > 0.0 ? _btnDpiScale : 1.0;
                // WM_INPUT RAWMOUSE.lLastX/lLastY are raw physical mouse counts
                // (1:1 with physical pixels at default pointer speed, NEVER pre-divided
                // by monitor DPI). Keep both raw-input and WH_MOUSE_LL deltas in the
                // exact same physical-pixel basis so PointerFreeze drags behave
                // identically at 100%, 150%, and 200% DPI.
                _btnTotalDx += rawDx;
                _btnTotalDy += rawDy;
                totalDx = _btnTotalDx;
                totalDy = _btnTotalDy;
                absDx = totalDx < 0 ? -totalDx : totalDx;
                absDy = totalDy < 0 ? -totalDy : totalDy;
                heldId = _btnWhichId;
                downX = _btnDownX;
                downY = _btnDownY;
                activeRemap = _btnActiveRemap;
            }

            MmfConfig c = Cfg();
            bool darkMode = c == null || c.DarkMode;
            bool invertDrag = c != null && c.InvertDrag;
            ButtonRemap remap = activeRemap != null ? activeRemap : (c != null ? c.GetButtonRemap(heldId) : null);
            RemapAction dragAction = remap != null ? remap.DragAction : RemapAction.None;
            if (dragAction == RemapAction.None || dragAction == RemapAction.DefaultPassThrough)
            {
                return;
            }

            double dxDip = (double)rawDx / dpiScale;
            double dyDip = (double)rawDy / dpiScale;
            double effDxDip = invertDrag ? -dxDip : dxDip;
            double fourWayDeadzone = FourWayDeadzonePx * dpiScale;
            double exposeFullDrag = ExposeFullDragPx * dpiScale;
            int effTotalDx = invertDrag ? -totalDx : totalDx;
            int effTotalDy = invertDrag ? -totalDy : totalDy;

            // Signature 4-Way 1:1 Drag: wait for a clean DPI-scaled deadzone to lock axis.
            if (dragAction == RemapAction.FourWayGestures)
            {
                int axis;
                bool justLocked = false;
                bool closingExpose = false;
                bool vdActive = false;
                bool fireVdFallback = false;
                bool vdFallbackRight = false;
                long gen = 0;
                bool exposeIsOpenNow = (_expose != null && _expose.IsOpen);
                lock (_btnLock)
                {
                    if (!_btnDown) return;
                    axis = _btnDragAxis;
                    if (axis == 0)
                    {
                        if (absDx < fourWayDeadzone && absDy < fourWayDeadzone)
                            return;
                        _btnUsedAsChord = true;
                        _btnDragTriggered = true;
                        _btnDragActionActive = RemapAction.FourWayGestures;
                        CancelHoldTimerLocked();
                        _btnDragGen++;
                        gen = _btnDragGen;
                        if (absDy > absDx)
                        {
                            axis = effTotalDy < 0 ? 2 : 3; // 2=Up (Mission Control), 3=Down (App Expose)
                            if (exposeIsOpenNow)
                            {
                                // Directional-only close (ModifiedDragOutputThreeFingerSwipe.m:86-90):
                                // dragging DOWN closes Mission Control; dragging UP closes App Expose.
                                bool naturalClose = _exposeOpenedAsAppOnly ? (axis == 2) : (axis == 3);
                                if (naturalClose)
                                {
                                    _btnDragClosingExpose = true;
                                    _btnDragIgnoreExpose = false;
                                    _btnDragLastProgress = 1.0;
                                    _btnDragLastProgressTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                                    _btnDragVel = 0.0;
                                }
                                else
                                {
                                    _btnDragClosingExpose = false;
                                    _btnDragIgnoreExpose = true;
                                }
                            }
                        }
                        else
                        {
                            axis = 1; // 1=Horizontal (Virtual Desktops)
                        }
                        _btnDragAxis = axis;
                        justLocked = true;
                    }
                    closingExpose = _btnDragClosingExpose;
                    if (axis == 1)
                    {
                        _vdTotalDxEff = effTotalDx;
                        RecordVdSampleLocked(effTotalDx);
                        vdActive = _vdDragActive;
                        long nowVd = System.Diagnostics.Stopwatch.GetTimestamp();
                        bool vdCdOk = (_vdFallbackLastPostTicks == 0)
                            || (((double)(nowVd - _vdFallbackLastPostTicks) / (double)System.Diagnostics.Stopwatch.Frequency) >= VdFallbackCooldownSec);
                        if (!justLocked && !vdActive && !_vdFallbackFired && vdCdOk
                            && Math.Abs(effTotalDx) >= VdFallbackDragThresholdPx * dpiScale)
                        {
                            _vdFallbackFired = true;
                            _vdFallbackLastPostTicks = nowVd;
                            fireVdFallback = true;
                            vdFallbackRight = effTotalDx > 0;
                        }
                    }
                }

                if (justLocked)
                {
                    CancelPendingMultiClick();
                    if (ShouldFreezeForDrag(c, dragAction)) FreezePointerForDrag(downX, downY);
                }

                if (axis == 1)
                {
                    if (justLocked)
                    {
                        if (InputDebugStream.Enabled)
                        {
                            InputDebugStream.Record(InputDebugStream.SourceOutputAction, InputDebugStream.KindDragLock,
                                (short)heldId, _btnWhichCid, totalDx, totalDy, dpiScale, 0.0,
                                (byte)RemapAction.FourWayGestures, 1, InputDebugStream.FlagSwallowed, "HORIZONTAL/VD");
                        }
                        Log(string.Format("Drag[4-Way]: locked HORIZONTAL (dx={0} dy={1} dpi={2:F2} inv={3} inj={4})",
                            totalDx, totalDy, dpiScale, invertDrag ? 1 : 0, isInjected ? 1 : 0));
                        if (exposeIsOpenNow && _expose != null)
                        {
                            _expose.Dismiss();
                        }
                        bool began = (_gestures != null && _gestures.BeginVirtualDesktopDrag());
                        lock (_btnLock) { _vdDragActive = began; }
                        if (began)
                        {
                            _gestures.UpdateVirtualDesktopDrag(effTotalDx / dpiScale);
                        }
                        else
                        {
                            long nowVd0 = System.Diagnostics.Stopwatch.GetTimestamp();
                            bool fireInitFb = false;
                            lock (_btnLock)
                            {
                                bool cd0 = (_vdFallbackLastPostTicks == 0)
                                    || (((double)(nowVd0 - _vdFallbackLastPostTicks) / (double)System.Diagnostics.Stopwatch.Frequency) >= VdFallbackCooldownSec);
                                if (cd0 && Math.Abs(effTotalDx) >= VdFallbackDragThresholdPx * dpiScale)
                                {
                                    _vdFallbackFired = true;
                                    _vdFallbackLastPostTicks = nowVd0;
                                    fireInitFb = true;
                                }
                            }
                            if (fireInitFb)
                            {
                                SendWinCtrlArrowAsync(effTotalDx > 0);
                            }
                        }
                    }
                    else if (vdActive && _gestures != null)
                    {
                        _gestures.UpdateVirtualDesktopDrag(effDxDip);
                    }
                    else if (fireVdFallback)
                    {
                        Log(string.Format("Drag[4-Way]: VD fallback Win+Ctrl+{0} (dx={1})", vdFallbackRight ? "Right" : "Left", effTotalDx));
                        SendWinCtrlArrowAsync(vdFallbackRight);
                    }
                }
                else
                {
                    bool ignoreExp;
                    lock (_btnLock) { ignoreExp = _btnDragIgnoreExpose; }
                    if (ignoreExp) return;
                    bool appOnly = (axis == 3);
                    double dist = appOnly ? (double)effTotalDy : (double)(-effTotalDy);
                    double progress;
                    if (closingExpose)
                    {
                        double closingDist = _exposeOpenedAsAppOnly
                            ? Math.Max(0.0, (double)(-effTotalDy))
                            : Math.Max(0.0, (double)effTotalDy);
                        progress = ClampProgress(1.0 - (closingDist / exposeFullDrag), 0.0, 1.0);
                        if (justLocked)
                        {
                            Log(string.Format("Drag[4-Way]: driving OPEN Expose closed ({0} dx={1} dy={2} dpi={3:F2})", appOnly ? "DOWN" : "UP", totalDx, totalDy, dpiScale));
                        }
                    }
                    else
                    {
                        progress = ClampProgress(dist / exposeFullDrag, 0.0, 1.25);
                        if (justLocked)
                        {
                            if (InputDebugStream.Enabled)
                            {
                                InputDebugStream.Record(InputDebugStream.SourceOutputAction, InputDebugStream.KindDragLock,
                                    (short)heldId, _btnWhichCid, totalDx, totalDy, dpiScale, 0.0,
                                    (byte)RemapAction.FourWayGestures, (byte)axis, InputDebugStream.FlagSwallowed,
                                    appOnly ? "DOWN/AppExpose" : "UP/MissionControl");
                            }
                            Log(string.Format("Drag[4-Way]: locked {0} (dx={1} dy={2} dpi={3:F2} inv={4} inj={5})",
                                appOnly ? "DOWN/AppExpose" : "UP/MissionControl", totalDx, totalDy, dpiScale, invertDrag ? 1 : 0, isInjected ? 1 : 0));
                            StartExposeDragAsync(appOnly, darkMode, gen);
                        }
                    }
                    UpdateExposeDragSample(progress);
                }
                return;
            }

            // All other drag actions use the standard DPI-scaled threshold.
            double dragThreshold = DragThresholdPx * dpiScale;
            bool alreadyTriggered;
            bool closingDirectExpose;
            ushort dragCid = 0;
            bool vdDirectActive = false;
            bool fireDirectVdFallback = false;
            bool directVdFallbackRight = false;
            bool directExposeOpenNow = (_expose != null && _expose.IsOpen);
            lock (_btnLock)
            {
                if (!_btnDown) return;
                bool pastThreshold = _btnDragTriggered || (absDx > dragThreshold) || (absDy > dragThreshold);
                if (!pastThreshold) return;
                dragCid = _btnWhichCid;
                _btnUsedAsChord = true;
                alreadyTriggered = _btnDragTriggered;
                if (!alreadyTriggered)
                {
                    _btnDragTriggered = true;
                    _btnDragActionActive = dragAction;
                    CancelHoldTimerLocked();
                    if ((dragAction == RemapAction.MissionControl || dragAction == RemapAction.AppExpose) && directExposeOpenNow)
                    {
                        bool naturalCloseDir = _exposeOpenedAsAppOnly ? (effTotalDy < 0) : (effTotalDy > 0);
                        if (naturalCloseDir)
                        {
                            _btnDragClosingExpose = true;
                            _btnDragIgnoreExpose = false;
                            _btnDragLastProgress = 1.0;
                            _btnDragLastProgressTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                            _btnDragVel = 0.0;
                        }
                        else
                        {
                            _btnDragClosingExpose = false;
                            _btnDragIgnoreExpose = true;
                        }
                    }
                }
                closingDirectExpose = _btnDragClosingExpose;
                if (dragAction == RemapAction.VirtualDesktopSwipe)
                {
                    _vdTotalDxEff = effTotalDx;
                    RecordVdSampleLocked(effTotalDx);
                    vdDirectActive = _vdDragActive;
                    long nowVdDir = System.Diagnostics.Stopwatch.GetTimestamp();
                    bool dirCdOk = (_vdFallbackLastPostTicks == 0)
                        || (((double)(nowVdDir - _vdFallbackLastPostTicks) / (double)System.Diagnostics.Stopwatch.Frequency) >= VdFallbackCooldownSec);
                    if (alreadyTriggered && !vdDirectActive && !_vdFallbackFired && dirCdOk
                        && Math.Abs(effTotalDx) >= VdFallbackDragThresholdPx * dpiScale)
                    {
                        _vdFallbackFired = true;
                        _vdFallbackLastPostTicks = nowVdDir;
                        fireDirectVdFallback = true;
                        directVdFallbackRight = effTotalDx > 0;
                    }
                }
            }

            if (!alreadyTriggered)
            {
                CancelPendingMultiClick();
                if (ShouldFreezeForDrag(c, dragAction)) FreezePointerForDrag(downX, downY);
                if (InputDebugStream.Enabled && dragAction != RemapAction.None)
                {
                    byte fl = (byte)(InputDebugStream.FlagSwallowed | (dragCid != 0 ? InputDebugStream.FlagDiverted : (byte)0));
                    InputDebugStream.Record(InputDebugStream.SourceOutputAction, InputDebugStream.KindDragLock,
                        (short)heldId, dragCid, totalDx, totalDy, dpiScale, 0.0, (byte)dragAction, 0, fl, _appCache.LastResolvedName);
                }
            }

            if (dragAction == RemapAction.MissionControl || dragAction == RemapAction.AppExpose)
            {
                bool ignoreDirectExp;
                lock (_btnLock) { ignoreDirectExp = _btnDragIgnoreExpose; }
                if (ignoreDirectExp) return;
                bool appOnly = (dragAction == RemapAction.AppExpose);
                double progress;
                if (closingDirectExpose)
                {
                    double closingDist = _exposeOpenedAsAppOnly
                        ? Math.Max(0.0, (double)(-effTotalDy))
                        : Math.Max(0.0, (double)effTotalDy);
                    progress = ClampProgress(1.0 - (closingDist / exposeFullDrag), 0.0, 1.0);
                    if (!alreadyTriggered)
                    {
                        Log(string.Format("Drag[{0}]: driving OPEN Expose closed (dx={1} dy={2} dpi={3:F2})", dragAction, totalDx, totalDy, dpiScale));
                    }
                }
                else
                {
                    progress = ClampProgress((double)absDy / exposeFullDrag, 0.0, 1.25);
                    if (!alreadyTriggered)
                    {
                        long gen;
                        lock (_btnLock) { _btnDragGen++; gen = _btnDragGen; }
                        Log(string.Format("Drag[{0}]: start btn={1} dx={2} dy={3} dpi={4:F2} inj={5}", dragAction, heldId, totalDx, totalDy, dpiScale, isInjected ? 1 : 0));
                        StartExposeDragAsync(appOnly, darkMode, gen);
                    }
                }
                UpdateExposeDragSample(progress);
                return;
            }

            if (dragAction == RemapAction.VirtualDesktopSwipe)
            {
                if (!alreadyTriggered)
                {
                    Log(string.Format("Drag[VirtualDesktopSwipe]: start btn={0} dx={1} dy={2} dpi={3:F2} inv={4} inj={5}",
                        heldId, totalDx, totalDy, dpiScale, invertDrag ? 1 : 0, isInjected ? 1 : 0));
                    bool began = (_gestures != null && _gestures.BeginVirtualDesktopDrag());
                    lock (_btnLock) { _vdDragActive = began; }
                    if (began)
                    {
                        _gestures.UpdateVirtualDesktopDrag(effTotalDx / dpiScale);
                    }
                    else
                    {
                        long nowVdInit = System.Diagnostics.Stopwatch.GetTimestamp();
                        bool fireInitDirFb = false;
                        lock (_btnLock)
                        {
                            bool cdInit = (_vdFallbackLastPostTicks == 0)
                                || (((double)(nowVdInit - _vdFallbackLastPostTicks) / (double)System.Diagnostics.Stopwatch.Frequency) >= VdFallbackCooldownSec);
                            if (cdInit && Math.Abs(effTotalDx) >= VdFallbackDragThresholdPx * dpiScale)
                            {
                                _vdFallbackFired = true;
                                _vdFallbackLastPostTicks = nowVdInit;
                                fireInitDirFb = true;
                            }
                        }
                        if (fireInitDirFb)
                        {
                            SendWinCtrlArrowAsync(effTotalDx > 0);
                        }
                    }
                }
                else if (vdDirectActive && _gestures != null)
                {
                    _gestures.UpdateVirtualDesktopDrag(effDxDip);
                }
                else if (fireDirectVdFallback)
                {
                    Log(string.Format("Drag[VirtualDesktopSwipe]: VD fallback Win+Ctrl+{0} (dx={1})", directVdFallbackRight ? "Right" : "Left", effTotalDx));
                    SendWinCtrlArrowAsync(directVdFallbackRight);
                }
                return;
            }

            if (dragAction == RemapAction.PinchZoom)
            {
                double dragDeltaDip = invertDrag ? dyDip : -dyDip;
                if (!alreadyTriggered)
                {
                    bool began = (_gestures != null && _gestures.BeginPinch());
                    lock (_btnLock)
                    {
                        _pinchDragActive = began;
                        _pinchFallbackAccumPx = 0.0;
                    }
                    if (began)
                    {
                        double initDip = (double)(invertDrag ? totalDy : -totalDy) / dpiScale;
                        _gestures.UpdatePinch(initDip * 28.0);
                    }
                    else
                    {
                        int initSteps = 0;
                        lock (_btnLock)
                        {
                            _pinchFallbackAccumPx += (double)(invertDrag ? totalDy : -totalDy) / dpiScale;
                            initSteps = (int)(_pinchFallbackAccumPx / 18.0);
                            if (initSteps != 0) _pinchFallbackAccumPx -= initSteps * 18.0;
                        }
                        if (initSteps != 0 && _remap != null)
                        {
                            _remap.ExecuteScrollChord(RemapAction.PinchZoom, initSteps > 0 ? 120 : -120);
                        }
                    }
                }
                else
                {
                    bool pinchActive;
                    int fbSteps = 0;
                    lock (_btnLock)
                    {
                        pinchActive = _pinchDragActive;
                        if (!pinchActive)
                        {
                            _pinchFallbackAccumPx += dragDeltaDip;
                            fbSteps = (int)(_pinchFallbackAccumPx / 18.0);
                            if (fbSteps != 0) _pinchFallbackAccumPx -= fbSteps * 18.0;
                        }
                    }
                    if (pinchActive && _gestures != null)
                    {
                        _gestures.UpdatePinch(dragDeltaDip * 28.0);
                    }
                    else if (fbSteps != 0 && _remap != null)
                    {
                        _remap.ExecuteScrollChord(RemapAction.PinchZoom, fbSteps > 0 ? 120 : -120);
                    }
                }
                return;
            }

            if (dragAction == RemapAction.WindowMove)
            {
                IntPtr moveHwnd;
                Win32Input.RECT startRect;
                bool moveActive;
                lock (_btnLock)
                {
                    if (!alreadyTriggered)
                    {
                        IntPtr found;
                        Win32Input.RECT rect;
                        if (Win32Input.TryGetManipulableWindow(downX, downY, false, out found, out rect))
                        {
                            _moveWinHwnd = found;
                            _moveWinStartRect = rect;
                            _moveWinActive = true;
                        }
                        else
                        {
                            _moveWinHwnd = IntPtr.Zero;
                            _moveWinActive = false;
                        }
                    }
                    moveHwnd = _moveWinHwnd;
                    startRect = _moveWinStartRect;
                    moveActive = _moveWinActive;
                }
                if (moveActive && moveHwnd != IntPtr.Zero)
                {
                    Win32Input.SetWindowPos(
                        moveHwnd, IntPtr.Zero,
                        startRect.left + totalDx, startRect.top + totalDy,
                        0, 0,
                        Win32Input.SWP_NOSIZE | Win32Input.SWP_NOZORDER | Win32Input.SWP_NOACTIVATE | Win32Input.SWP_ASYNCWINDOWPOS);
                }
                return;
            }

            // Volume / Brightness / Combo / Horizontal Drag -> 120 Hz Flywheel + PointerFreeze!
            if (IsMediaDragAction(dragAction))
            {
                if (!alreadyTriggered)
                {
                    lock (_mediaDragLock)
                    {
                        _mediaDragMode = dragAction;
                        _mediaAxisLocked = false;
                        _mediaIsVertical = false;
                        _mediaAccumX = 0.0;
                        _mediaAccumY = 0.0;
                        _mediaLastActiveTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                        _mediaAnchorX = downX;
                        _mediaAnchorY = downY;
                    }
                    lock (_btnLock) { _mediaFlywheelStarted = true; }
                    _mediaFlywheel.StartFlywheel(OnMediaFlywheelStep);
                    _mediaFlywheel.PedalDelta(totalDx / dpiScale, totalDy / dpiScale);
                }
                else
                {
                    _mediaFlywheel.PedalDelta(dxDip, dyDip);
                }
                return;
            }

            // Rotate & Zoom 2-axis Combo Drag (2x hysteresis, Shift = 90-deg snap, PointerFreeze,
            // dedicated _rzInertia raw-EMA release fling keeping PinchManual alive to completion)
            if (dragAction == RemapAction.RotateZoom)
            {
                bool shiftHeld = (Win32Input.GetAsyncKeyState(Win32Input.VK_SHIFT) & 0x8000) != 0;
                if (!alreadyTriggered)
                {
                    CancelRotateZoomFling(false);
                    lock (_mediaDragLock)
                    {
                        _rzRotateStarted = false;
                        _rzZoomStarted = false;
                        _rzSnapAccumDeg = 0.0;
                        _rzTotalAngleDeg = 0.0;
                        _rzFallbackZoomAccum = 0.0;
                    }
                    Interlocked.Exchange(ref _rzLastFlingHudTicks, 0);
                    IPtpTransport ptpRz = _ptp;
                    if (_gestures != null && ptpRz != null && ptpRz.IsConnected)
                    {
                        _gestures.BeginRotateZoom();
                    }
                    lock (_btnLock) { _rzDragActive = true; }
                    double sdx0, sdy0;
                    _rzInertia.TrackDelta(totalDx / dpiScale, totalDy / dpiScale, out sdx0, out sdy0);
                    ApplyRotateZoomDelta(sdx0, sdy0, shiftHeld, invertDrag, darkMode, false);
                }
                else
                {
                    double sdx, sdy;
                    _rzInertia.TrackDelta(dxDip, dyDip, out sdx, out sdy);
                    ApplyRotateZoomDelta(sdx, sdy, shiftHeld, invertDrag, darkMode, false);
                }
                return;
            }

            // Notification Center horizontal edge-drag (macOS ModifiedDragOutputNotificationCenter.m
            // non-linear curve + flick threshold +/-0.008 + open-state tracking; Left -> Win+N /
            // Shift+Win+A; Right -> Esc)
            if (dragAction == RemapAction.NotificationCenter)
            {
                bool fireNow = false;
                bool isDismiss = false;
                double stepDxDip = !alreadyTriggered ? ((double)totalDx / dpiScale) : dxDip;
                if (Math.Abs(stepDxDip) <= 80.0)
                {
                    double screenW;
                    if (!alreadyTriggered)
                    {
                        screenW = GetMonitorWidthDipAtPoint(downX, downY, dpiScale);
                        lock (_btnLock)
                        {
                            _ncScreenWidthDip = screenW;
                            _ncLastDelta = 0.0;
                            _ncLastMoveTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                        }
                        _ncInertia.Cancel();
                    }
                    else
                    {
                        lock (_btnLock) { screenW = _ncScreenWidthDip > 320.0 ? _ncScreenWidthDip : 1920.0; }
                    }

                    double baseScale = 1.8 / screenW;
                    double absX = Math.Abs(stepDxDip);
                    double accelMult = 1.0 + Math.Min(absX / 20.0, 1.5);
                    double precScale = (absX < 3.0) ? (0.2 + (absX / 3.0) * 0.8) : 1.0;
                    // Windows NC opens from the right edge on LEFT drag (negative dxDip),
                    // so negate stepDxDip so positive offset = open [0..2], matching macOS.
                    double ncDelta = !alreadyTriggered
                        ? (-stepDxDip * baseScale)
                        : (-stepDxDip * baseScale * precScale * accelMult);

                    _ncInertia.TrackRawDeltaOnly(stepDxDip, 0.0);

                    lock (_btnLock)
                    {
                        double nextOff = _ncOffset + ncDelta;
                        if (nextOff < -0.3) nextOff = -0.3;
                        else if (nextOff > 2.3) nextOff = 2.3;
                        _ncOffset = nextOff;
                        _ncLastDelta = ncDelta;
                        _ncLastMoveTicks = System.Diagnostics.Stopwatch.GetTimestamp();

                        if (!_ncDragFired && absDx >= NotificationEdgeThresholdPx * dpiScale)
                        {
                            _ncDragFired = true;
                            fireNow = true;
                            isDismiss = (totalDx > 0);
                            _ncIsOpen = !isDismiss;
                            _ncOffset = _ncIsOpen ? 1.4 : 0.0;
                        }
                    }
                }
                if (fireNow && _remap != null)
                {
                    bool shiftHeld = (Win32Input.GetAsyncKeyState(Win32Input.VK_SHIFT) & 0x8000) != 0;
                    _remap.ExecuteNotificationCenter(shiftHeld, isDismiss);
                }
                return;
            }

            // Middle-Button Drag (fakeDrag for CAD / 3D / browsers -- real MIDDLEDOWN on start, MIDDLEUP on release)
            if (dragAction == RemapAction.MiddleButtonDrag)
            {
                if (!alreadyTriggered)
                {
                    lock (_btnLock) { _middleDragDownSent = true; }
                    if (_remap != null) _remap.ExecuteMiddleButtonDragTransition(true);
                }
                return;
            }

            if (dragAction == RemapAction.SmoothPanScroll)
            {
                ScrollMode mode; bool invert; double speed; bool disableAll;
                ResolveRouting(downX, downY, out mode, out invert, out speed, out disableAll);
                lock (_btnLock)
                {
                    _panMode = mode;
                    _panSpeed = speed;
                    _panDisableAll = disableAll;
                }
                if (disableAll) return;

                // Preserve the initial drag-threshold displacement on the first
                // active frame (matching VirtualDesktopSwipe, PinchZoom, Media,
                // and RotateZoom) so SmoothPanScroll responds immediately.
                double scaledPanDx = !alreadyTriggered ? (double)totalDx : (dxDip * dpiScale);
                double scaledPanDy = !alreadyTriggered ? (double)totalDy : (dyDip * dpiScale);
                double panDx = invertDrag ? -scaledPanDx : scaledPanDx;
                double panDy = invertDrag ? -scaledPanDy : scaledPanDy;
                double sdx, sdy;
                _inertia.TrackDelta(panDx, panDy, out sdx, out sdy);
                IPtpTransport ptpPan = _ptp;
                if (mode == ScrollMode.Ptp && ptpPan != null && ptpPan.IsConnected && _scroll != null && _scroll.Healthy)
                {
                    if (!alreadyTriggered)
                    {
                        _scroll.BeginPanHold();
                    }
                    _scroll.AddDelta(sdx * 12.0 * speed, sdy * 12.0 * speed);
                }
                else if (_smoothWheel != null)
                {
                    _smoothWheel.AddWheel(-sdx * 4.0 * speed, sdy * 4.0 * speed, false);
                }
                return;
            }

            // Discrete drag trigger: fire the action ONCE per drag.
            if (!alreadyTriggered && _remap != null)
            {
                _remap.ExecuteDragTrigger(dragAction, totalDx, totalDy);
            }
        }

        // Release the held button, deciding click vs. no-op. If the button never
        // acted as a scroll/drag chord, emit its click action (or a clean native
        // passthrough / re-emit for DefaultPassThrough / None). Always clears the
        // held state so a button can never get stuck down.
        private static void HandleWindowResizeChord(int rawDelta, int cursorX, int cursorY)
        {
            if (rawDelta == 0) return;
            int sign = rawDelta > 0 ? 1 : -1;
            int steps = 0;
            IntPtr hWnd;
            Win32Input.RECT rect;
            bool haveRect;
            lock (_btnLock)
            {
                if (_resizeLastSign != sign)
                {
                    _resizeLastSign = sign;
                    _resizeAccumUnits = 0;
                }
                _resizeAccumUnits += Math.Abs(rawDelta);
                if (_resizeAccumUnits >= 40)
                {
                    steps = _resizeAccumUnits / 40;
                    _resizeAccumUnits -= steps * 40;
                }
                if (_resizeWinHwnd == IntPtr.Zero)
                {
                    Win32Input.RECT tmp;
                    IntPtr found;
                    // P1-10.5 fix: require WS_THICKFRAME so non-resizable dialogs are never resized.
                    if (Win32Input.TryGetManipulableWindow(cursorX, cursorY, true, out found, out tmp))
                    {
                        _resizeWinHwnd = found;
                        _resizeTargetRect = tmp;
                        _resizeHasTargetRect = true;
                    }
                }
                hWnd = _resizeWinHwnd;
                rect = _resizeTargetRect;
                haveRect = _resizeHasTargetRect;
            }
            if (steps == 0 || hWnd == IntPtr.Zero) return;

            if (Win32Input.IsZoomed(hWnd) || Win32Input.IsIconic(hWnd)) return;
            if (!haveRect && !Win32Input.GetWindowRect(hWnd, out rect)) return;

            int curW = rect.right - rect.left;
            int curH = rect.bottom - rect.top;
            if (curW < 40 || curH < 40) return;

            double factor = 1.0 + (sign * steps * 0.035);
            if (factor < 0.70) factor = 0.70;
            else if (factor > 1.40) factor = 1.40;

            int newW = (int)Math.Round(curW * factor);
            int newH = (int)Math.Round(curH * factor);
            if (newW < 320) newW = 320;
            if (newH < 200) newH = 200;

            IntPtr mon = Win32Input.MonitorFromWindow(hWnd, Win32Input.MONITOR_DEFAULTTONEAREST);
            int cx = (rect.left + rect.right) / 2;
            int cy = (rect.top + rect.bottom) / 2;
            int newLeft = cx - (newW / 2);
            int newTop = cy - (newH / 2);

            if (mon != IntPtr.Zero)
            {
                Win32Input.MONITORINFO mi = new Win32Input.MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(Win32Input.MONITORINFO));
                if (Win32Input.GetMonitorInfo(mon, ref mi))
                {
                    int maxW = mi.rcWork.right - mi.rcWork.left;
                    int maxH = mi.rcWork.bottom - mi.rcWork.top;
                    if (newW > maxW) newW = maxW;
                    if (newH > maxH) newH = maxH;
                    newLeft = cx - (newW / 2);
                    newTop = cy - (newH / 2);
                    if (newLeft < mi.rcWork.left) newLeft = mi.rcWork.left;
                    if (newTop < mi.rcWork.top) newTop = mi.rcWork.top;
                    if (newLeft + newW > mi.rcWork.right) newLeft = mi.rcWork.right - newW;
                    if (newTop + newH > mi.rcWork.bottom) newTop = mi.rcWork.bottom - newH;
                }
            }

            // P1-10.5 fix: store tracked target rect so rapid wheel ticks don't
            // read stale GetWindowRect against async SWP_ASYNCWINDOWPOS.
            lock (_btnLock)
            {
                if (_resizeWinHwnd == hWnd)
                {
                    _resizeTargetRect.left = newLeft;
                    _resizeTargetRect.top = newTop;
                    _resizeTargetRect.right = newLeft + newW;
                    _resizeTargetRect.bottom = newTop + newH;
                    _resizeHasTargetRect = true;
                }
            }

            Win32Input.SetWindowPos(
                hWnd, IntPtr.Zero, newLeft, newTop, newW, newH,
                Win32Input.SWP_NOZORDER | Win32Input.SWP_NOACTIVATE | Win32Input.SWP_ASYNCWINDOWPOS);
        }

        private static void HandleAppSwitcherChord(int rawDelta, int triggerBtnId)
        {
            if (rawDelta == 0) return;
            int sign = rawDelta > 0 ? 1 : -1;
            bool fire = false;
            int capturedGen;
            lock (_altSwitcherLock)
            {
                if (_altSwitcherLastSign != sign)
                {
                    _altSwitcherLastSign = sign;
                    _altSwitcherAccumUnits = 0;
                }
                _altSwitcherAccumUnits += Math.Abs(rawDelta);
                if (_altSwitcherAccumUnits >= 120)
                {
                    long now = NowMs();
                    if (_altSwitcherLastTicks == 0 || (now - _altSwitcherLastTicks) >= 90)
                    {
                        fire = true;
                        _altSwitcherLastTicks = now;
                        _altSwitcherTriggerBtnId = triggerBtnId;
                        _altSwitcherAccumUnits -= 120;
                    }
                    else
                    {
                        _altSwitcherAccumUnits = 120;
                    }
                }
                capturedGen = _altSwitcherGen;
            }
            if (!fire) return;

            bool forward = (sign > 0);
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    // New P1-3 fix: serialize Alt DOWN + Tab + Alt UP under ONE shared
                    // RemapEngine.SharedSendLock -> _altSwitcherLock hierarchy so the
                    // check of _btnDown/_altSwitcherGen and setting _altSwitcherHeld=true
                    // are strictly atomic with ReleaseAppSwitcherAlt().
                    lock (RemapEngine.SharedSendLock)
                    {
                        bool needAltDown = false;
                        lock (_altSwitcherLock)
                        {
                            if (!_btnDown || _altSwitcherGen != capturedGen)
                                return;

                            if (!_altSwitcherHeld)
                            {
                                _altSwitcherHeld = true;
                                ArmAltSwitcherWatchdogLocked();
                                needAltDown = true;
                            }
                        }

                        if (needAltDown)
                        {
                            Win32Input.SendKeyInputUnlocked(Win32Input.VK_MENU, false, false);
                        }

                        if (forward)
                        {
                            Win32Input.SendKeyInputUnlocked(Win32Input.VK_TAB, false, false);
                            Win32Input.SendKeyInputUnlocked(Win32Input.VK_TAB, true, false);
                        }
                        else
                        {
                            Win32Input.SendKeyInputUnlocked(Win32Input.VK_SHIFT, false, false);
                            Win32Input.SendKeyInputUnlocked(Win32Input.VK_TAB, false, false);
                            Win32Input.SendKeyInputUnlocked(Win32Input.VK_TAB, true, false);
                            Win32Input.SendKeyInputUnlocked(Win32Input.VK_SHIFT, true, false);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log("HandleAppSwitcherChord failed: " + ex.Message);
                    ReleaseAppSwitcherAlt();
                }
            });
        }

        private static void HandleArrowKeysChord(int rawDelta)
        {
            if (rawDelta == 0) return;
            int sign = rawDelta > 0 ? 1 : -1;
            bool fire = false;
            lock (_btnLock)
            {
                if (_arrowLastSign != sign)
                {
                    _arrowLastSign = sign;
                    _arrowAccumUnits = 0;
                }
                _arrowAccumUnits += Math.Abs(rawDelta);
                if (_arrowAccumUnits >= 120)
                {
                    long now = NowMs();
                    if (_arrowLastTicks == 0 || (now - _arrowLastTicks) >= 45)
                    {
                        fire = true;
                        _arrowLastTicks = now;
                        _arrowAccumUnits -= 120;
                    }
                    else
                    {
                        _arrowAccumUnits = 120;
                    }
                }
            }
            if (!fire) return;

            ushort vk = sign > 0 ? Win32Input.VK_RIGHT : Win32Input.VK_LEFT;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    Win32Input.SendKeyInput(vk, false, true);
                    Win32Input.SendKeyInput(vk, true, true);
                }
                catch (Exception ex)
                {
                    Log("HandleArrowKeysChord failed: " + ex.Message);
                }
            });
        }

        private static void HandleArrowKeysVerticalChord(int rawDelta)
        {
            if (rawDelta == 0) return;
            int sign = rawDelta > 0 ? 1 : -1;
            bool fire = false;
            lock (_btnLock)
            {
                if (_arrowVLastSign != sign)
                {
                    _arrowVLastSign = sign;
                    _arrowVAccumUnits = 0;
                }
                _arrowVAccumUnits += Math.Abs(rawDelta);
                if (_arrowVAccumUnits >= 120)
                {
                    long now = NowMs();
                    if (_arrowVLastTicks == 0 || (now - _arrowVLastTicks) >= 45)
                    {
                        fire = true;
                        _arrowVLastTicks = now;
                        _arrowVAccumUnits -= 120;
                    }
                    else
                    {
                        _arrowVAccumUnits = 120;
                    }
                }
            }
            if (!fire) return;

            ushort vk = sign > 0 ? Win32Input.VK_UP : Win32Input.VK_DOWN;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    Win32Input.SendKeyInput(vk, false, true);
                    Win32Input.SendKeyInput(vk, true, true);
                }
                catch (Exception ex)
                {
                    Log("HandleArrowKeysVerticalChord failed: " + ex.Message);
                }
            });
        }

        private static IntPtr EndButton(int buttonId)
        {
            if (_rawInput != null && _btnDown && !_btnUsedAsChord && HasPendingButtonChordWheel())
            {
                _rawInput.DrainPendingRawInputs();
            }

            bool usedAsChord;
            RemapAction activeDrag;
            int activeAxis;
            double endVel;
            double lastProgress;
            bool closingExpose;
            bool ignoreExpose;
            double vdVelPx;
            bool vdDragActive;
            bool vdFallbackFired;
            int vdTotalDxEff;
            bool pinchDragActive;
            bool mediaFlywheelStarted;
            bool rzDragActive;
            bool ncDragFired;
            double ncLastDelta;
            double ncOffsetSnap;
            bool ncOpenSnap;
            long ncLastMoveTicks;
            bool middleDragDownSent;
            ButtonRemap activeRemap;
            double dpiScale;
            ScrollMode panMode;
            double panSpeed;
            bool panDisableAll;
            ushort releasedCid;
            long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            double freq = (double)System.Diagnostics.Stopwatch.Frequency;
            lock (_btnLock)
            {
                releasedCid = _btnWhichCid;
                activeRemap = _btnActiveRemap;
                usedAsChord = _btnUsedAsChord;
                activeDrag = _btnDragActionActive;
                activeAxis = _btnDragAxis;
                lastProgress = _btnDragLastProgress;
                closingExpose = _btnDragClosingExpose;
                ignoreExpose = _btnDragIgnoreExpose;
                endVel = _btnDragVel;
                if (_btnDragLastProgressTicks != 0 && ((double)(nowTicks - _btnDragLastProgressTicks) / freq) > FlickIdleMaxSec)
                {
                    endVel = 0.0;
                }
                if (endVel > 4.0) endVel = 4.0;
                else if (endVel < -4.0) endVel = -4.0;
                if (!closingExpose && lastProgress >= 0.45 && endVel < 0.0 && endVel > -0.35)
                {
                    endVel = 0.0;
                }
                else if (closingExpose && lastProgress <= 0.55 && endVel > 0.0 && endVel < 0.45)
                {
                    endVel = 0.0;
                }
                vdVelPx = GetVdVelocityPxPerSecLocked();
                vdDragActive = _vdDragActive;
                vdFallbackFired = _vdFallbackFired;
                vdTotalDxEff = _vdTotalDxEff;
                pinchDragActive = _pinchDragActive;
                mediaFlywheelStarted = _mediaFlywheelStarted;
                rzDragActive = _rzDragActive;
                ncDragFired = _ncDragFired;
                ncLastDelta = _ncLastDelta;
                ncOffsetSnap = _ncOffset;
                ncOpenSnap = _ncIsOpen;
                ncLastMoveTicks = _ncLastMoveTicks;
                middleDragDownSent = _middleDragDownSent;
                dpiScale = _btnDpiScale > 0.0 ? _btnDpiScale : 1.0;
                panMode = _panMode;
                panSpeed = _panSpeed;
                panDisableAll = _panDisableAll;
                _btnLastReleasedGen = _btnDragGen;
                _btnLastReleasedProgress = lastProgress;
                _btnLastReleasedVel = endVel;
                _btnLastReleasedClosingExpose = closingExpose;
                FinishButtonLocked();
            }

            // Unfreeze cursor (arming 150 ms post-flick suppression only if mouse moved
            // within 40 ms of release, matching macOS PointerFreeze.m:281-315) & release Alt.
            UnfreezePointer(true);
            ReleaseAppSwitcherAlt();

            if (activeDrag == RemapAction.MissionControl
                || activeDrag == RemapAction.AppExpose
                || (activeDrag == RemapAction.FourWayGestures && (activeAxis == 2 || activeAxis == 3)))
            {
                Log(string.Format("Drag[{0}]: end btn={1} axis={2} prog={3:F2} vel={4:F2} closing={5} exposeOpen={6}",
                    activeDrag, buttonId, activeAxis, lastProgress, endVel, closingExpose, _expose != null && _expose.IsOpen));
                if (!ignoreExpose && _expose != null && _expose.IsOpen)
                {
                    _expose.EndDrag(endVel, closingExpose);
                }
            }
            else if (activeDrag == RemapAction.VirtualDesktopSwipe
                || (activeDrag == RemapAction.FourWayGestures && activeAxis == 1))
            {
                double vdVelDip = vdVelPx / dpiScale;
                if (vdDragActive)
                {
                    // P1-8 fix: normalize flick velocity by DPI scale so 200% displays
                    // match 100% displays on the 350 DIP/s flick threshold.
                    Log(string.Format("Drag[{0}]: end btn={1} axis={2} velDip={3:F1}dip/s (dpi={4:F2})",
                        activeDrag, buttonId, activeAxis, vdVelDip, dpiScale));
                    if (_gestures != null)
                    {
                        _gestures.EndVirtualDesktopDrag(false, vdVelDip);
                    }
                }
                else if (!vdFallbackFired)
                {
                    bool isVdFlick = Math.Abs(vdVelDip) >= 350.0 && Math.Abs(vdTotalDxEff) >= 16.0 * dpiScale;
                    bool pastReleaseThresh = Math.Abs(vdTotalDxEff) >= VdFallbackReleaseThresholdPx * dpiScale;
                    bool fireRelFb = false;
                    if (isVdFlick || pastReleaseThresh)
                    {
                        lock (_btnLock)
                        {
                            bool cdRel = (_vdFallbackLastPostTicks == 0)
                                || (((double)(nowTicks - _vdFallbackLastPostTicks) / freq) >= VdFallbackCooldownSec);
                            if (cdRel)
                            {
                                _vdFallbackLastPostTicks = nowTicks;
                                fireRelFb = true;
                            }
                        }
                    }
                    if (fireRelFb)
                    {
                        bool goRight = isVdFlick ? (vdVelDip > 0.0) : (vdTotalDxEff > 0);
                        Log(string.Format("Drag[{0}]: release VD fallback Win+Ctrl+{1} (dx={2} velDip={3:F1})",
                            activeDrag, goRight ? "Right" : "Left", vdTotalDxEff, vdVelDip));
                        SendWinCtrlArrowAsync(goRight);
                    }
                }
            }
            else if (activeDrag == RemapAction.PinchZoom && pinchDragActive)
            {
                if (_gestures != null)
                {
                    _gestures.EndPinch();
                }
            }
            else if (IsMediaDragAction(activeDrag) && mediaFlywheelStarted)
            {
                // Normal release: let the 120 Hz flywheel coast smoothly to stop.
                _mediaFlywheel.ReleaseFlywheel();
            }
            else if (activeDrag == RemapAction.RotateZoom && rzDragActive)
            {
                // Keep PinchManual alive across the entire fling; end the 2-finger
                // gesture ONLY when the fling completes naturally (or immediately if
                // Shift is still held after a 90-deg snap or release speed is below floor).
                bool shiftHeldAtRelease = (Win32Input.GetAsyncKeyState(Win32Input.VK_SHIFT) & 0x8000) != 0;
                lock (_mediaDragLock) { _rzSnapAccumDeg = 0.0; }
                MmfConfig rzCfg = Cfg();
                bool rzInv = rzCfg != null && rzCfg.InvertDrag;
                bool rzDark = rzCfg == null || rzCfg.DarkMode;

                bool startedRzFling = false;
                if (!shiftHeldAtRelease)
                {
                    _rzFlingActive = true;
                    startedRzFling = _rzInertia.StartFling(1.0,
                        delegate(double fx, double fy)
                        {
                            if (!_rzFlingActive) { _rzInertia.Cancel(); return; }
                            ApplyRotateZoomDelta(fx, fy, false, rzInv, rzDark, true);
                        },
                        delegate()
                        {
                            _rzFlingActive = false;
                            lock (_mediaDragLock)
                            {
                                _rzRotateStarted = false;
                                _rzZoomStarted = false;
                                _rzSnapAccumDeg = 0.0;
                            }
                            if (_gestures != null)
                            {
                                _gestures.EndRotateZoom();
                            }
                        });
                }
                if (!startedRzFling)
                {
                    _rzFlingActive = false;
                    _rzInertia.Cancel();
                    lock (_mediaDragLock)
                    {
                        _rzRotateStarted = false;
                        _rzZoomStarted = false;
                        _rzSnapAccumDeg = 0.0;
                    }
                    if (_gestures != null)
                    {
                        _gestures.EndRotateZoom();
                    }
                }
            }
            else if (activeDrag == RemapAction.NotificationCenter && !ncDragFired && _remap != null)
            {
                // macOS ModifiedDragOutputNotificationCenter.m:208-223 flick detection on release.
                // Evaluate both single-event delta and 8.33 ms frame-normalized delta so
                // 125-1000 Hz Windows mice trigger NC flicks identically to macOS 120 Hz.
                double ncFrameDx, ncFrameDy, ncFrameAge;
                double effectiveNcDelta = ncLastDelta;
                if (_ncInertia.GetRecentFrameRawDelta(0.0085, out ncFrameDx, out ncFrameDy, out ncFrameAge)
                    && ncFrameAge <= FlickIdleMaxSec && Math.Abs(ncFrameDx) > 0.01)
                {
                    double sw;
                    lock (_btnLock) { sw = _ncScreenWidthDip > 320.0 ? _ncScreenWidthDip : 1920.0; }
                    double absFrame = Math.Abs(ncFrameDx);
                    double frameDelta = (-ncFrameDx) * (1.8 / sw) * (1.0 + Math.Min(absFrame / 20.0, 1.5));
                    if (Math.Abs(frameDelta) > Math.Abs(effectiveNcDelta))
                    {
                        effectiveNcDelta = frameDelta;
                    }
                }
                double ncAgeSec = ncLastMoveTicks > 0 ? ((double)(nowTicks - ncLastMoveTicks) / freq) : double.MaxValue;
                bool ncRecent = ncAgeSec <= FlickIdleMaxSec;
                bool isOpenFlick = ncRecent && effectiveNcDelta > NotificationFlingDeltaThreshold && ncOffsetSnap < 0.55;
                bool isCloseFlick = ncRecent && effectiveNcDelta < -NotificationFlingDeltaThreshold && (ncOpenSnap || ncOffsetSnap > 0.05);
                if (isOpenFlick)
                {
                    bool shiftHeldNc = (Win32Input.GetAsyncKeyState(Win32Input.VK_SHIFT) & 0x8000) != 0;
                    lock (_btnLock) { _ncIsOpen = true; _ncOffset = 1.4; }
                    _remap.ExecuteNotificationCenter(shiftHeldNc, false);
                }
                else if (isCloseFlick)
                {
                    lock (_btnLock) { _ncIsOpen = false; _ncOffset = 0.0; }
                    _remap.ExecuteNotificationCenter(false, true);
                }
                else
                {
                    lock (_btnLock) { _ncOffset = _ncIsOpen ? 1.4 : 0.0; }
                }
                _ncInertia.Cancel();
            }
            else if (activeDrag == RemapAction.MiddleButtonDrag && middleDragDownSent)
            {
                if (_remap != null)
                {
                    _remap.ExecuteMiddleButtonDragTransition(false);
                }
            }
            else if (activeDrag == RemapAction.SmoothPanScroll && usedAsChord && !panDisableAll)
            {
                if (_scroll != null)
                {
                    _scroll.EndPanHold();
                }

                // Exact macOS ModifiedDragOutputTwoFingerSwipe.m:191-215 direct-velocity fling:
                //   rawSpeed >= 3.0 (over an 8.33 ms 120 Hz frame window so 125-1000 Hz mice
                //   match macOS WindowServer cadence), 1x..3x non-linear boost, exitSpeed =
                //   rawSpeed * velocityScale * 12.0, streamed directly into PtpScrollSession
                //   with zero spring double-filtering and zero 2nd glide.
                double lastDx, lastDy, ageSec;
                bool hasPanSample = _inertia.GetRecentFrameRawDelta(0.0085, out lastDx, out lastDy, out ageSec);
                double rawSpeed = hasPanSample ? Math.Sqrt(lastDx * lastDx + lastDy * lastDy) : 0.0;

                if (hasPanSample && ageSec <= FlickIdleMaxSec && rawSpeed >= 3.0)
                {
                    double velScale = 1.0 + Math.Min(rawSpeed / 20.0, 2.0);
                    double angle = Math.Atan2(lastDy, lastDx);
                    double exitSpeed = rawSpeed * velScale * 12.0;
                    double evx = Math.Cos(angle) * exitSpeed;
                    double evy = Math.Sin(angle) * exitSpeed;

                    ScrollMode capturedMode = panMode;
                    double capturedSpeed = panSpeed > 0.0 ? panSpeed : 1.0;
                    IPtpTransport ptpStart = _ptp;
                    bool usePtpDirect = (capturedMode == ScrollMode.Ptp && ptpStart != null && ptpStart.IsConnected && _scroll != null && _scroll.Healthy);
                    if (usePtpDirect)
                    {
                        _scroll.BeginDirectFling();
                    }
                    bool startedPan = _inertia.StartFlingDirect(evx, evy,
                        delegate(double fx, double fy)
                        {
                            IPtpTransport ptpFrame = _ptp;
                            if (capturedMode == ScrollMode.Ptp && ptpFrame != null && ptpFrame.IsConnected && _scroll != null && _scroll.Healthy)
                            {
                                _scroll.AddDirectFlingDelta(fx * 12.0 * capturedSpeed, fy * 12.0 * capturedSpeed);
                            }
                            else if (_smoothWheel != null)
                            {
                                _smoothWheel.AddWheel(-fx * 4.0 * capturedSpeed, fy * 4.0 * capturedSpeed, false);
                            }
                        },
                        delegate()
                        {
                            if (usePtpDirect && _scroll != null)
                            {
                                _scroll.EndDirectFling();
                            }
                        });
                    if (!startedPan && usePtpDirect && _scroll != null)
                    {
                        _scroll.SettleWithoutMomentum();
                    }
                }
                else
                {
                    // Deliberate pause (> 80 ms) or gentle settle (rawSpeed < 3.0, e.g. Fitts
                    // overshoot corrective sub-movement): cancel inertia and settle cleanly
                    // without launching an accidental reverse fling or OS ballistic snap.
                    _inertia.Cancel();
                    if (panMode == ScrollMode.Ptp && _scroll != null)
                    {
                        _scroll.SettleWithoutMomentum();
                    }
                }
            }

            if (usedAsChord)
            {
                if (InputDebugStream.Enabled && activeDrag != RemapAction.None)
                {
                    byte fl = InputDebugStream.FlagSwallowed;
                    if (releasedCid != 0) fl |= InputDebugStream.FlagDiverted;
                    InputDebugStream.Record(InputDebugStream.SourceOutputAction, InputDebugStream.KindDragEnd,
                        (short)buttonId, releasedCid, activeAxis, 0, lastProgress, vdDragActive ? (vdVelPx / dpiScale) : endVel,
                        (byte)activeDrag, 0, fl, _appCache.LastResolvedName);
                }
                // The hold already did its work (scroll/drag/hold/ModTap); swallow the up.
                return new IntPtr(1);
            }

            MmfConfig c = Cfg();
            ButtonRemap remap = activeRemap != null ? activeRemap : (c != null ? c.GetButtonRemap(buttonId) : null);
            HandleMultiClickRelease(buttonId, releasedCid, remap, c);
            return new IntPtr(1);
        }

        // Synthesize a native down+up for the given button so DefaultPassThrough
        // behaves like an untouched click. Tagged with the magic extra-info so
        // our own hook passes it straight through. Standard Win32 buttons
        // (2=Right, 3=Middle, 4=Back, 5=Forward) have a native click to re-emit;
        // Logitech CID buttons (id >= 6) are no-ops.
        private static void ReEmitNativeButton(int buttonId)
        {
            if (buttonId != MmfConfig.ButtonRight
                && buttonId != MmfConfig.ButtonMiddle
                && buttonId != MmfConfig.ButtonBack
                && buttonId != MmfConfig.ButtonForward)
                return;

            const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
            const uint MOUSEEVENTF_RIGHTUP = 0x0010;
            const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
            const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
            const uint MOUSEEVENTF_XDOWN = 0x0080;
            const uint MOUSEEVENTF_XUP = 0x0100;
            UIntPtr tag = new UIntPtr((uint)SmoothWheelSession.MagicTag);

            // P0-6 fix: dispatch SendInput off the WH_MOUSE_LL hook thread.
            int capId = buttonId;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Win32Input.INPUT[] inp = new Win32Input.INPUT[2];
                    inp[0].type = Win32Input.INPUT_MOUSE;
                    inp[1].type = Win32Input.INPUT_MOUSE;
                    inp[0].u.mi.dwExtraInfo = tag;
                    inp[1].u.mi.dwExtraInfo = tag;

                    if (capId == MmfConfig.ButtonRight)
                    {
                        inp[0].u.mi.dwFlags = MOUSEEVENTF_RIGHTDOWN;
                        inp[1].u.mi.dwFlags = MOUSEEVENTF_RIGHTUP;
                    }
                    else if (capId == MmfConfig.ButtonMiddle)
                    {
                        inp[0].u.mi.dwFlags = MOUSEEVENTF_MIDDLEDOWN;
                        inp[1].u.mi.dwFlags = MOUSEEVENTF_MIDDLEUP;
                    }
                    else
                    {
                        uint xdata = capId == MmfConfig.ButtonBack ? (uint)Win32Input.XBUTTON1 : (uint)Win32Input.XBUTTON2;
                        inp[0].u.mi.mouseData = xdata;
                        inp[1].u.mi.mouseData = xdata;
                        inp[0].u.mi.dwFlags = MOUSEEVENTF_XDOWN;
                        inp[1].u.mi.dwFlags = MOUSEEVENTF_XUP;
                    }
                    lock (RemapEngine.SharedSendLock)
                    {
                        Win32Input.SendInput(2, inp, Marshal.SizeOf(typeof(Win32Input.INPUT)));
                    }
                }
                catch { }
            });
        }

        // Print one analyzer result line verbatim for a scenario tick.
        private static void LogAnalysis(string tag, ScrollAnalysis a)
        {
            Log(string.Format("  {0}: touchpadDelta={1:F2} speedTicksPerSec={2:F2} accelPxPerTick={3:F2} speedupFactor={4:F3} consecTicks={5} consecSwipes={6} dirChanged={7} emittedTick={8}",
                tag, a.TouchpadDelta, a.SpeedTicksPerSec, a.AccelPxPerTick, a.SpeedupFactor,
                a.ConsecutiveTicks, a.ConsecutiveSwipes, a.DirectionChanged, a.EmittedTick));
        }

        // --physics-test: drive the shared ScrollAnalyzer (and, when the driver
        // is loaded, PtpScrollSession.AddPhysicsWheel) through a set of
        // representative scroll patterns, printing the analyzer's physics
        // metrics for each so the acceleration + speedup curves are visible.
        private static void RunPhysicsTest(bool ptpOk)
        {
            Log("PhysicsTest: start");

            _analyzer.Reset();
            Log("PhysicsTest[1] slow 1-notch tick (raw=-120)");
            LogAnalysis("slow-tick", _analyzer.ProcessWheel(-120, false));

            _analyzer.Reset();
            Log("PhysicsTest[2] Logitech hi-res gentle scroll (raw=-60 x40, then raw=-9 x60)");
            ScrollAnalysis last2 = new ScrollAnalysis();
            for (int i = 0; i < 40; i++) last2 = _analyzer.ProcessWheel(-60, false);
            LogAnalysis("hires-60-last", last2);
            for (int i = 0; i < 60; i++) last2 = _analyzer.ProcessWheel(-9, false);
            LogAnalysis("hires-9-last", last2);

            _analyzer.Reset();
            Log("PhysicsTest[3] fast accelerating flick (raw=-120 x12, 25ms apart)");
            ScrollAnalysis first3 = _analyzer.ProcessWheel(-120, false);
            LogAnalysis("flick-first", first3);
            Thread.Sleep(25);
            ScrollAnalysis last3 = first3;
            for (int i = 1; i < 12; i++) { last3 = _analyzer.ProcessWheel(-120, false); Thread.Sleep(25); }
            LogAnalysis("flick-last", last3);
            Log(string.Format("  flick boost: touchpadDelta {0:F2} -> {1:F2} ({2:F2}x), speedup {3:F3} -> {4:F3}",
                first3.TouchpadDelta, last3.TouchpadDelta,
                first3.TouchpadDelta != 0 ? (last3.TouchpadDelta / first3.TouchpadDelta) : 0.0,
                first3.SpeedupFactor, last3.SpeedupFactor));

            _analyzer.Reset();
            Log("PhysicsTest[4] direction reversal (raw=-120 x3, then raw=+120)");
            ScrollAnalysis r = new ScrollAnalysis();
            for (int i = 0; i < 3; i++) { r = _analyzer.ProcessWheel(-120, false); Thread.Sleep(25); }
            LogAnalysis("pre-reverse", r);
            ScrollAnalysis rev = _analyzer.ProcessWheel(120, false);
            LogAnalysis("reverse", rev);

            _analyzer.Reset();
            if (ptpOk && _scroll != null)
            {
                Log("PhysicsTest[5] very fat boundary scroll -> PtpScrollSession (45 fast notches + taper + reverse)");
                ScrollAnalysis fat = new ScrollAnalysis();
                for (int i = 0; i < 45; i++)
                {
                    fat = _analyzer.ProcessWheel(-120, false);
                    _scroll.AddPhysicsWheel(0, fat.TouchpadDelta, fat.DirectionChanged, -120);
                    Thread.Sleep(12);
                }
                LogAnalysis("fat-edge-last", fat);
                int[] taper = { -120, -110, -95, -80, -70, -60, -55, -50, -45, -40 };
                for (int i = 0; i < taper.Length; i++)
                {
                    fat = _analyzer.ProcessWheel(taper[i], false);
                    if (fat.DirectionChanged && !fat.EmittedTick) _scroll.NotifyDirectionChange(false);
                    _scroll.AddPhysicsWheel(0, fat.TouchpadDelta, fat.DirectionChanged, taper[i]);
                    Thread.Sleep(40);
                }
                LogAnalysis("fat-taper-last", fat);
                for (int i = 0; i < 4; i++)
                {
                    fat = _analyzer.ProcessWheel(200, false);
                    _scroll.AddPhysicsWheel(0, fat.TouchpadDelta, fat.DirectionChanged, 200);
                    Thread.Sleep(30);
                }
                LogAnalysis("fat-reverse-last", fat);
                Thread.Sleep(900);

                Log("PhysicsTest[6] hi-res raw=-8 burst + mid-burst direction flip");
                _analyzer.Reset();
                int emitted8 = 0;
                ScrollAnalysis a8 = new ScrollAnalysis();
                for (int i = 0; i < 20; i++)
                {
                    a8 = _analyzer.ProcessWheel(-8, false);
                    if (a8.EmittedTick) emitted8++;
                    if (a8.DirectionChanged && !a8.EmittedTick) _scroll.NotifyDirectionChange(false);
                    ScrollDebugLog.LogInput(false, -8, false, true, "PTP", a8.Accumulator, a8.EmittedTick, a8.DirectionChanged, a8.SpeedTicksPerSec, a8.AccelPxPerTick, a8.SpeedupFactor, 1.0, a8.TouchpadDelta, a8.EmittedTick ? "PTP" : "Dropped");
                    _scroll.AddPhysicsWheel(0, a8.TouchpadDelta, a8.DirectionChanged, -8);
                    Thread.Sleep(16);
                }
                ScrollAnalysis flip8 = _analyzer.ProcessWheel(8, false);
                if (flip8.DirectionChanged && !flip8.EmittedTick) _scroll.NotifyDirectionChange(false);
                Log(string.Format("  hires-8: emitted={0}/20 flip8.dirChanged={1} flip8.emitted={2}",
                    emitted8, flip8.DirectionChanged, flip8.EmittedTick));
                Thread.Sleep(600);
            }
            else
            {
                Log("PhysicsTest[5] skipped: driver not loaded (no PtpScrollSession)");
            }

            Log(string.Format("PhysicsTest: analyzer final {0}", _analyzer.Summary()));
            Log("PhysicsTest: done");
        }

        // Feed a raw vertical wheel delta through the shared analyzer and into
        // the PTP session, mirroring the live hook's vertical path. Used by the
        // --scroll-sim replay so it exercises the exact production code path.
        private static void SimWheel(int rawDelta)
        {
            MmfConfig c = Cfg();
            double speed = c != null ? c.SpeedScale : 1.0;
            bool precise = c != null && c.PreciseScroll;
            ScrollAnalysis a = _analyzer.ProcessWheel(rawDelta, false);
            double effSpeed = ScrollAnalyzer.BlendPreciseSpeedScale(speed, a.SpeedNormalized, precise);
            double td = ScrollAnalyzer.ClampPostScaleDelta(a.TouchpadDelta * effSpeed, a.EmittedNotches);
            bool willEmit = a.EmittedTick && Math.Abs(td) > 0.001;
            if (a.DirectionChanged && !willEmit)
                _scroll.NotifyDirectionChange(false);
            ScrollDebugLog.LogInput(false, rawDelta, false, true, "PTP", a.Accumulator, willEmit, a.DirectionChanged,
                a.SpeedTicksPerSec, a.AccelPxPerTick, a.SpeedupFactor, effSpeed, willEmit ? td : 0.0,
                willEmit ? "PTP" : "Dropped");
            if (willEmit)
                _scroll.AddPhysicsWheel(0, td, a.DirectionChanged, rawDelta);
        }

        [STAThread]
        private static int Main(string[] args)
        {
            // Per-Monitor DPI Awareness v2 MUST be the very first thing we do, before
            // EnableVisualStyles, before any HWND (RawInputListener / Settings window).
            // Without it this process is DPI-unaware: on a >100% display Windows
            // virtualizes its window to a fraction of its physical size (e.g. a 200%
            // monitor reports the 926x751 physical window as a 463x376 logical rect
            // from GetWindowRect), while the hosted msedgewebview2.exe is Per-Monitor-v2
            // aware and composites + hit-tests in PHYSICAL pixels. That coordinate
            // mismatch is what made real SetCursorPos / SendInput clicks (and the
            // user's own physical clicks) miss every WebView2 element: the visible
            // cursor and the Chromium hit-test map to different pixels, so the Settings
            // page rendered fine but "nothing was clickable". EnablePerMonitorDpiAware-
            // ness tries PerMonitorV2 (Win10 1703+), then PerMonitor (Shcore, 8.1+),
            // then system-DPI-aware, so GetWindowRect and the WebView2 DOM share one
            // physical space (1:1) on 100% AND scaled displays. Best-effort: a total
            // failure just leaves the pre-fix DPI-unaware behavior, never a crash.
            string dpiTag = Win32Input.EnablePerMonitorDpiAwareness();

            // Configure WinForms rendering defaults FIRST, before any code path can
            // create an IWin32Window (e.g. the RawInputListener's message-only
            // NativeWindow). SetCompatibleTextRenderingDefault throws
            // InvalidOperationException if any window handle already exists, which
            // crashed --open-settings/--gui once Raw Input registered its HWND.
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool status = false, scrollTest = false, hscrollTest = false, pinchTest = false, taskviewTest = false;
            bool run = false, panSweep = false, scrollSim = false, physicsTest = false;
            bool gui = false, headless = false, cidProbe = false, openSettings = false, scrollLog = false;
            bool testGestures = false, testExpose = false, testHud = false, quitExisting = false, reloadConfig = false;
            int durationSec = 0;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--status") status = true;
                else if (args[i] == "--quit") quitExisting = true;
                else if (args[i] == "--reload-config") reloadConfig = true;
                else if (args[i] == "--scroll-log") scrollLog = true;
                else if (args[i] == "--cid-probe") cidProbe = true;
                else if (args[i] == "--scroll-test") scrollTest = true;
                else if (args[i] == "--hscroll-test") hscrollTest = true;
                else if (args[i] == "--pinch-test") pinchTest = true;
                else if (args[i] == "--taskview-test") taskviewTest = true;
                else if (args[i] == "--pan-sweep") panSweep = true;
                else if (args[i] == "--scroll-sim") scrollSim = true;
                else if (args[i] == "--physics-test") physicsTest = true;
                else if (args[i] == "--test-gestures") testGestures = true;
                else if (args[i] == "--test-expose") testExpose = true;
                else if (args[i] == "--test-hud") testHud = true;
                else if (args[i] == "--gui") gui = true;
                else if (args[i] == "--open-settings") openSettings = true;
                else if (args[i] == "--headless") headless = true;
                else if (args[i] == "--run" || args[i] == "--bridge") run = true;
                else if (args[i] == "--accept-injected") _acceptInjected = true;
                else if (args[i].StartsWith("--ptp-backend=", StringComparison.OrdinalIgnoreCase))
                {
                    string rawBackend = args[i].Substring("--ptp-backend=".Length).Trim();
                    _cliPtpBackendOverride = MmfConfig.NormalizePtpBackend(rawBackend);
                }
                else if (args[i] == "--duration" && i + 1 < args.Length) durationSec = int.Parse(args[++i]);
            }
            // No-args launch (double-clicking MmfWinBridge.exe or a shortcut with no
            // flags): behave like a normal app launch -> run the live bridge AND open
            // the Settings window, instead of printing nothing and exiting silently.
            if (args.Length == 0)
            {
                run = true;
                openSettings = true;
            }
            // --gui implies the live bridge run. --open-settings also runs the
            // live bridge and opens the Settings window immediately on launch.
            if (gui || openSettings) run = true;

            // Single-instance guard. A normal run/open-settings launch must never
            // start a second set of hooks + tray icons. When a primary instance is
            // already running we signal it to (re)open Settings and exit cleanly.
            // Diagnostic-only invocations (--status / --physics-test / --cid-probe /
            // --scroll-sim and the other one-shot tests) are allowed to run alongside
            // the primary instance and skip the guard entirely.
            if (scrollLog)
            {
                ScrollDebugLog.PrintTail(80);
                return 0;
            }
            if (quitExisting)
            {
                SignalShutdownToPrimary();
                return 0;
            }
            if (reloadConfig)
            {
                SignalReloadConfigToPrimary();
                return 0;
            }
            bool diagnosticOnly = !run && (status || physicsTest || cidProbe || scrollSim
                || scrollTest || hscrollTest || pinchTest || taskviewTest || panSweep
                || testGestures || testExpose || testHud);
            Mutex singleInstance = null;
            if (!diagnosticOnly)
            {
                bool createdNew;
                singleInstance = new Mutex(true, SingleInstanceMutexName, out createdNew);
                if (!createdNew)
                {
                    // Another primary instance owns the mutex. Signal it to reopen
                    // Settings (restore + foreground), then exit this launch cleanly
                    // with no duplicate hooks or tray icons.
                    SignalOpenSettingsToPrimary();
                    try { singleInstance.Close(); } catch (Exception) { }
                    return 0;
                }
            }

            // Load config first so the GUI and hook share one instance; subscribe
            // for live swaps from the Settings UI.
            _config = MmfConfig.LoadOrCreateDefault();
            MmfConfig.ConfigChanged += OnConfigChanged;
            Log(string.Format("Config: {0}", ConfigSummary(_config)));
            Log(string.Format("Config path: {0}", MmfConfig.ConfigPath));
            Log(string.Format("DPI awareness: {0} (manifest Per-Monitor-v2 + runtime fallback)", dpiTag));

            // --cid-probe: enumerate + divert Logitech HID++ controls once, log
            // every discovered CID button and the runtime status, then exit.
            if (cidProbe)
            {
                Log("CidProbe: starting Logitech HID++ scan...");
                LogitechHidppRuntime probe = new LogitechHidppRuntime(Log);
                probe.VerboseProbe = true;
                try
                {
                    DiscoveredCidButton[] found = probe.Rescan();
                    Log(string.Format("CidProbe: {0} diverted CID button(s) discovered.", found == null ? 0 : found.Length));
                    if (found != null)
                    {
                        for (int fi = 0; fi < found.Length; fi++)
                        {
                            DiscoveredCidButton b = found[fi];
                            if (b == null) continue;
                            Log(string.Format("  CID 0x{0:X4} tid=0x{1:X4} flags=0x{2:X2} buttonId={3} pid=0x{4:X4} devIdx={5} name={6}",
                                b.Cid, b.Tid, b.Flags, b.ButtonId, b.ProductId, b.DeviceIndex, b.DisplayName));
                        }
                    }
                    Log(probe.StatusSummary());
                }
                finally
                {
                    probe.Dispose();
                }
                return 0;
            }

            // Standalone overlay smoke tests do not need exclusive access to \\.\MmfVhfPtp,
            // so they can run cleanly even while the live bridge is running in Session 1.
            if (testExpose)
            {
                Log("TestExpose: starting Mission Control Expose overlay (darkMode=true)...");
                using (ExposeOverlay exp = new ExposeOverlay(Log))
                {
                    exp.Toggle(false, true);
                    Thread.Sleep(3000);
                    Log(string.Format("TestExpose: IsOpen={0} (holding complete, dismissing)", exp.IsOpen));
                    exp.Dismiss();
                    Thread.Sleep(600);
                    Log("TestExpose: done (exit=0)");
                }
                return 0;
            }
            if (testHud)
            {
                Log("TestHud: showing Volume 68%, Brightness 82%, Zoom 2.0x...");
                using (HudOverlay hud = new HudOverlay())
                {
                    hud.ShowLevel(HudKind.Volume, 0.68f, "68%", true);
                    Thread.Sleep(900);
                    hud.ShowLevel(HudKind.Brightness, 0.82f, "82%", true);
                    Thread.Sleep(900);
                    hud.ShowLevel(HudKind.Zoom, 0.50f, "2.0\u00D7", true);
                    Thread.Sleep(900);
                    hud.Hide();
                    Log("TestHud: done (exit=0)");
                }
                return 0;
            }

            string requestedBackend = !string.IsNullOrEmpty(_cliPtpBackendOverride)
                ? _cliPtpBackendOverride
                : (_config != null ? MmfConfig.NormalizePtpBackend(_config.PtpBackend) : "auto");
            string activeBackendName;
            string backendDiag;
            IPtpTransport startupPtp = OpenPtpTransport(requestedBackend, out activeBackendName, out backendDiag);
            _ptp = startupPtp;
            _activePtpBackend = activeBackendName;
            _ptpBackendDiagNote = backendDiag;
            string initialReqBackend = (_config != null) ? MmfConfig.NormalizePtpBackend(_config.PtpBackend) : requestedBackend;
            lock (_ptpDesiredLock)
            {
                _lastRequestedPtpBackend = initialReqBackend;
                _desiredPtpBackend = initialReqBackend;
            }
            bool ptpOk = (startupPtp != null && startupPtp.IsConnected);
            Log(string.Format("[PTP] Active backend: {0} (requested={1}{2})",
                _activePtpBackend,
                requestedBackend,
                !string.IsNullOrEmpty(_cliPtpBackendOverride) ? ", cli-override" : ""));
            if (!string.IsNullOrEmpty(backendDiag))
            {
                Log("[PTP] " + backendDiag);
            }
            if (ptpOk)
            {
                _scroll = new PtpScrollSession(_ptp, Log);
                _gestures = new PtpGestureSession(_ptp, Log);
                // New P0-2 fix: wire RequestPreempt + PreemptAndWaitIdle + ClearPreempt
                // directly to PtpGestureSession so it owns the full preemption lifecycle.
                _gestures.SetScrollPreemptCallbacks(
                    delegate { if (_scroll != null) _scroll.RequestPreempt(); },
                    delegate(int timeoutMs) { if (_scroll != null) _scroll.PreemptAndWaitIdle(timeoutMs); },
                    delegate { if (_scroll != null) _scroll.ClearPreempt(); });
            }
            if (run || scrollSim || physicsTest)
            {
                ScrollDebugLog.Init(_activePtpBackend);
            }

            if (ptpOk)
            {
                MmfPtpDriverState st;
                int stErr;
                if (startupPtp.TryGetState(out st, out stErr))
                    Log(string.Format("DriverState: InputMode=0x{0:X2} Selective=0x{1:X2} Submitted={2} Failed={3}",
                        st.InputMode, st.SelectiveReporting, st.SubmittedReports, st.FailedReports));
            }
            else
            {
                Log("Driver not loaded -> falling back to high-res SendInput wheel + DragCurve inertia.");
            }

            // Instantiate Stage 2 overlays and hardware/media controllers.
            _expose = new ExposeOverlay(Log);
            _audio = new AudioController();
            _audioSwitcher = new AudioDeviceSwitcher();
            _brightness = new BrightnessController();
            _smartZoom = new SmartZoomController();
            _hud = new HudOverlay();
            _hud.DarkMode = _config == null || _config.DarkMode;
            _pointerFreeze = new PointerFreeze(Log);

            // The smooth-wheel fallback session and remap engine are always
            // available (they need no driver), so SmoothWheel apps and button
            // remaps work even when the PTP driver is absent.
            _smoothWheel = new SmoothWheelSession(Log);
            _remap = new RemapEngine(Log);
            _remap.AttachControllers(
                _ptp,
                _gestures,
                _expose,
                _audio,
                _brightness,
                _smartZoom,
                _hud,
                null,
                delegate { MmfConfig c = Cfg(); return c == null || c.DarkMode; });
            _remap.SetAudioDeviceSwitcher(_audioSwitcher);
            _remap.SetToggleMmfCallback(OnToggleMmf);
            _remap.SetExposeOpenedCallback(delegate(bool appOnly) { _exposeOpenedAsAppOnly = appOnly; });
            _remap.SetStopScrollCallback(ExecuteStopScroll);

            if (testGestures)
            {
                int exitCode = RunGesturesTest(ptpOk);
                DisposeStage2Controllers();
                if (_smoothWheel != null) { _smoothWheel.Dispose(); _smoothWheel = null; }
                _mediaFlywheel.Dispose();
                _rzInertia.Dispose();
                _ncInertia.Dispose();
                _inertia.Dispose();
                if (_scroll != null) { _scroll.Dispose(); _scroll = null; }
                if (_ptp != null) { _ptp.Dispose(); _ptp = null; }
                return exitCode;
            }

            // Apply the scroll-physics config BEFORE logging analyzer Summary()
            // so the printed parameters match the active config.
            ApplyPhysicsConfig(_config);
            if (ptpOk)
            {
                Log(string.Format("ScrollAnalyzer: {0}", _analyzer.Summary()));
            }

            // Quick math self-check
            DragCurve dc = new DragCurve(30.0, 0.7, 400.0, 1.5);
            Log(string.Format("DragCurve sanity: duration={0:F3}s distance={1:F1} eval(0.5)={2:F3}",
                dc.TimeInterval.Length, dc.DistanceInterval.Length, dc.Evaluate(0.5)));
            Log(string.Format("Foreground app: {0}", AppMatcher.GetForegroundProcessName()));

            if (scrollSim && ptpOk && _scroll != null)
            {
                _analyzer.Reset();
                Log("ScrollSim: [1] slow single notch (raw=-120)");
                SimWheel(-120); Thread.Sleep(450);

                Log("ScrollSim: [2] 3 notches (raw=-360)");
                SimWheel(-360); Thread.Sleep(450);

                Log("ScrollSim: [3] hi-res raw=-8 burst (32 events, 16ms apart)");
                for (int i = 0; i < 32; i++) { SimWheel(-8); Thread.Sleep(16); }
                Thread.Sleep(450);

                Log("ScrollSim: [4] hi-res raw=-8 medium burst + immediate reversal (raw=+8 x16)");
                for (int i = 0; i < 16; i++) { SimWheel(-8); Thread.Sleep(16); }
                for (int i = 0; i < 16; i++) { SimWheel(8); Thread.Sleep(16); }
                Thread.Sleep(500);

                Log("ScrollSim: [5] medium burst (raw=-120 x8, 95ms apart - tests single held session)");
                for (int i = 0; i < 8; i++) { SimWheel(-120); Thread.Sleep(95); }
                Thread.Sleep(500);

                Log("ScrollSim: [6] fast high-res burst (raw=-7500 x10, 16ms apart)");
                for (int i = 0; i < 10; i++) { SimWheel(-7500); Thread.Sleep(16); }
                Thread.Sleep(600);

                Log("ScrollSim: [7] reverse 5 fast high-res (raw=+7500 x5, 16ms apart)");
                for (int i = 0; i < 5; i++) { SimWheel(7500); Thread.Sleep(16); }
                Thread.Sleep(800);

                Log("ScrollSim: [8] VERY FAT scroll - 45 fast notches (raw=-480 ea, 12ms apart) into edge");
                for (int i = 0; i < 45; i++) { SimWheel(-480); Thread.Sleep(12); }
                Log("ScrollSim: slow-down taper (raw=-120 -> -40 over 10 events, 40ms apart)");
                int[] taper = { -120, -110, -95, -80, -70, -60, -55, -50, -45, -40 };
                for (int i = 0; i < taper.Length; i++) { SimWheel(taper[i]); Thread.Sleep(40); }
                Log("ScrollSim: brief reverse (raw=+200 x4)");
                for (int i = 0; i < 4; i++) { SimWheel(200); Thread.Sleep(30); }
                Thread.Sleep(900);

                Log("ScrollSim: [9] REAL gentle scroll - 60 small deltas (raw=-60 ea, 14ms apart)");
                for (int i = 0; i < 60; i++) { SimWheel(-60); Thread.Sleep(14); }
                Thread.Sleep(900);

                Log("ScrollSim: [10] Smoothness=Regular inertia glide test (raw=-120 x8, 30ms apart)");
                MmfConfig regCfg = MmfConfig.CreateDefault();
                regCfg.Smoothness = SmoothnessPreset.Regular;
                regCfg.TrackpadSimulation = true;
                regCfg.MomentumArrest = MomentumArrestMode.Deceleration;
                regCfg.InertiaStrength = 1.75;
                regCfg.SpeedScale = 1.7;
                regCfg.PreciseScroll = true;
                ApplyPhysicsConfig(regCfg);
                _analyzer.Reset();
                for (int i = 0; i < 8; i++) { SimWheel(-120); Thread.Sleep(30); }
                Thread.Sleep(1200);
                // Restore active config.
                ApplyPhysicsConfig(_config);

                Log("ScrollSim: [11] Smoothness=High ballistic release test (raw=-120 x8, 25ms apart)");
                MmfConfig hiCfg = MmfConfig.CreateDefault();
                hiCfg.Smoothness = SmoothnessPreset.High;
                hiCfg.TrackpadSimulation = true;
                hiCfg.MomentumArrest = MomentumArrestMode.Deceleration;
                hiCfg.InertiaStrength = 1.75;
                hiCfg.SpeedScale = 1.7;
                hiCfg.PreciseScroll = true;
                ApplyPhysicsConfig(hiCfg);
                _analyzer.Reset();
                for (int i = 0; i < 8; i++) { SimWheel(-120); Thread.Sleep(25); }
                Thread.Sleep(1200);

                Log("ScrollSim: [12] 3-second continuous non-stop spin (Regular, raw=-8 x300, 10ms apart)");
                ApplyPhysicsConfig(regCfg);
                _analyzer.Reset();
                for (int i = 0; i < 300; i++) { SimWheel(-8); Thread.Sleep(10); }
                Thread.Sleep(700);

                Log("ScrollSim: [13] 3-second continuous non-stop spin (Regular, raw=-120 x60, 50ms apart)");
                _analyzer.Reset();
                for (int i = 0; i < 60; i++) { SimWheel(-120); Thread.Sleep(50); }
                Thread.Sleep(700);

                // --- 12/24 Regression Suite (all 5 forensic root causes) ---
                MmfConfig reg4Cfg = MmfConfig.CreateDefault();
                reg4Cfg.Smoothness = SmoothnessPreset.High;
                reg4Cfg.Speed = SpeedPreset.High;
                reg4Cfg.TrackpadSimulation = true;
                reg4Cfg.MomentumArrest = MomentumArrestMode.Deceleration;
                reg4Cfg.InertiaStrength = 1.45;
                reg4Cfg.SpeedScale = 4.0;
                reg4Cfg.FastScrollEnabled = true;
                reg4Cfg.FastScrollBoost = 1.8;
                reg4Cfg.PreciseScroll = true;
                ApplyPhysicsConfig(reg4Cfg);

                Log("ScrollSim: [14] Gentle raw=+2 nudges (x10, 40ms apart) - expect immediate emit, 0 STUCK_WARN");
                _analyzer.Reset();
                int emit14 = 0;
                for (int i = 0; i < 10; i++)
                {
                    ScrollAnalysis a14 = _analyzer.ProcessWheel(2, false);
                    double eff14 = ScrollAnalyzer.BlendPreciseSpeedScale(reg4Cfg.SpeedScale, a14.SpeedNormalized, reg4Cfg.PreciseScroll);
                    double td14 = ScrollAnalyzer.ClampPostScaleDelta(a14.TouchpadDelta * eff14, a14.EmittedNotches);
                    bool will14 = a14.EmittedTick && Math.Abs(td14) > 0.001;
                    ScrollDebugLog.LogInput(false, 2, false, true, "PTP", a14.Accumulator, will14, a14.DirectionChanged,
                        a14.SpeedTicksPerSec, a14.AccelPxPerTick, a14.SpeedupFactor, eff14, will14 ? td14 : 0.0,
                        will14 ? "PTP" : "Dropped");
                    if (will14)
                    {
                        emit14++;
                        _scroll.AddPhysicsWheel(0, td14, a14.DirectionChanged, 2);
                        Log(string.Format("  [14] ev#{0}: td={1:F2} su={2:F3} swipes={3}", i + 1, td14, a14.SpeedupFactor, a14.ConsecutiveSwipes));
                    }
                    Thread.Sleep(40);
                }
                Log(string.Format("  [14] summary: emitted={0}/10", emit14));
                Thread.Sleep(500);

                Log("ScrollSim: [15] Decelerating hi-res stream (-12 -> -10 -> -8 -> -6 -> -4 -> -2, 40ms apart)");
                _analyzer.Reset();
                int[] decel = { -12, -10, -8, -6, -4, -2 };
                double maxSu15 = 1.0;
                double prevAbsTd15 = double.MaxValue;
                bool strictlyDec15 = true;
                for (int i = 0; i < decel.Length; i++)
                {
                    ScrollAnalysis a15 = _analyzer.ProcessWheel(decel[i], false);
                    double eff15 = ScrollAnalyzer.BlendPreciseSpeedScale(reg4Cfg.SpeedScale, a15.SpeedNormalized, reg4Cfg.PreciseScroll);
                    double td15 = ScrollAnalyzer.ClampPostScaleDelta(a15.TouchpadDelta * eff15, a15.EmittedNotches);
                    if (a15.SpeedupFactor > maxSu15) maxSu15 = a15.SpeedupFactor;
                    if (a15.EmittedTick)
                    {
                        double absTd = Math.Abs(td15);
                        if (absTd >= prevAbsTd15) strictlyDec15 = false;
                        prevAbsTd15 = absTd;
                        Log(string.Format("  [15] raw={0}: tps={1:F2} su={2:F3} eff={3:F3} td={4:F2}", decel[i], a15.SpeedTicksPerSec, a15.SpeedupFactor, eff15, td15));
                    }
                    else
                    {
                        Log(string.Format("  [15] raw={0}: acc={1:F3} emit=0", decel[i], a15.Accumulator));
                    }
                    Thread.Sleep(40);
                }
                Log(string.Format("  [15] summary: maxSu={0:F3} strictlyDecreasing={1}", maxSu15, strictlyDec15));

                Log("ScrollSim: [16] Distinct multi-swipe bursts (4 bursts x 4 ticks @ 20ms, 200ms pauses, High)");
                _analyzer.Reset();
                int maxSwipes16 = 0;
                double maxSu16 = 1.0;
                for (int b = 0; b < 4; b++)
                {
                    for (int t = 0; t < 4; t++)
                    {
                        ScrollAnalysis a16 = _analyzer.ProcessWheel(-120, false);
                        if (a16.ConsecutiveSwipes > maxSwipes16) maxSwipes16 = a16.ConsecutiveSwipes;
                        if (a16.SpeedupFactor > maxSu16) maxSu16 = a16.SpeedupFactor;
                        if (t == 0)
                            Log(string.Format("  [16] burst#{0} start: swipes={1} su={2:F3} tps={3:F2} td={4:F1}", b + 1, a16.ConsecutiveSwipes, a16.SpeedupFactor, a16.SpeedTicksPerSec, a16.TouchpadDelta));
                        Thread.Sleep(20);
                    }
                    if (b < 3) Thread.Sleep(200);
                }
                Log(string.Format("  [16] summary: maxSwipes={0} maxSu={1:F3} (expect su>1.0 and <=10.0)", maxSwipes16, maxSu16));

                Log("ScrollSim: [17] High SpeedScale=4 fast burst (raw=-120 x20, 16ms apart)");
                _analyzer.Reset();
                double maxAbsTd17 = 0.0;
                for (int i = 0; i < 20; i++)
                {
                    ScrollAnalysis a17 = _analyzer.ProcessWheel(-120, false);
                    double eff17 = ScrollAnalyzer.BlendPreciseSpeedScale(reg4Cfg.SpeedScale, a17.SpeedNormalized, reg4Cfg.PreciseScroll);
                    double td17 = ScrollAnalyzer.ClampPostScaleDelta(a17.TouchpadDelta * eff17, a17.EmittedNotches);
                    if (Math.Abs(td17) > maxAbsTd17) maxAbsTd17 = Math.Abs(td17);
                    ScrollDebugLog.LogInput(false, -120, false, true, "PTP", a17.Accumulator, a17.EmittedTick, a17.DirectionChanged,
                        a17.SpeedTicksPerSec, a17.AccelPxPerTick, a17.SpeedupFactor, eff17, td17, "PTP");
                    _scroll.AddPhysicsWheel(0, td17, a17.DirectionChanged, -120);
                    Thread.Sleep(16);
                }
                Log(string.Format("  [17] summary: maxAbsTd={0:F1} (expect <=5000.0)", maxAbsTd17));
                Thread.Sleep(700);

                ApplyPhysicsConfig(_config);

                ScrollDebugLog.Flush(500);
                Log("ScrollSim done");
            }

            if (physicsTest)
            {
                RunPhysicsTest(ptpOk);
            }

            if (status && !scrollTest && !hscrollTest && !pinchTest && !taskviewTest && !run && !panSweep && !scrollSim && !physicsTest)
            {
                DisposeStage2Controllers();
                if (_smoothWheel != null) { _smoothWheel.Dispose(); _smoothWheel = null; }
                _mediaFlywheel.Dispose();
                _rzInertia.Dispose();
                _ncInertia.Dispose();
                _inertia.Dispose();
                if (_scroll != null) { _scroll.Dispose(); _scroll = null; }
                if (_ptp != null) { _ptp.Dispose(); _ptp = null; }
                return 0;
            }

            if (scrollTest || hscrollTest || pinchTest || taskviewTest || panSweep)
                FocusProbeWindow();

            if (panSweep && ptpOk)
            {
                int[][] variants = new int[][] {
                    new int[]{0,-120,30,12, 5000,4000,2000,4,1},
                    new int[]{0,-120,30,12, 5000,4000,1000,4,1},
                    new int[]{0,-250,16,16, 5000,5500,2000,4,1},
                    new int[]{0,-120,30,12, 5000,4000,2000,0,1},
                    new int[]{0,-120,30,12, 5000,4000,2000,4,0},
                    new int[]{0,-80,40,16, 5000,5000,1600,6,1},
                    new int[]{0,-120,30,12, 5000,4000,500,4,1},
                };
                for (int vi = 0; vi < variants.Length; vi++)
                {
                    int[] p = variants[vi];
                    bool ok = PtpTransportHelper.DoTwoFingerPanEx(_ptp, p[0], p[1], p[2], p[3], p[4], p[5], p[6], p[7], p[8] != 0);
                    Log(string.Format("PanSweep v{0}: dx={1} dy={2} steps={3} delay={4} sep={5} base={6} endFrame={7} ok={8}",
                        vi, p[0], p[1], p[2], p[3], p[6], p[7], p[8], ok));
                    Thread.Sleep(700);
                }
            }

            if (scrollTest)
            {
                if (ptpOk) Log("ScrollTest(PTP vertical): ok=" + PtpTransportHelper.DoTwoFingerScroll(_ptp, 30, -120, 12));
                else
                {
                    Log("ScrollTest(WheelFallback): firing DragCurve fling...");
                    _inertia.StartFlingDirect(0.0, -900.0, delegate(double fx, double fy) { ApplySmoothWheelDelta(0, fy * 0.12); });
                    Thread.Sleep(900);
                }
            }
            if (hscrollTest && ptpOk)
                Log("HScrollTest(PTP horizontal): ok=" + PtpTransportHelper.DoTwoFingerHScroll(_ptp, 30, 120, 12));
            if (pinchTest && ptpOk)
                Log("PinchTest(PTP): ok=" + PtpTransportHelper.DoPinchZoom(_ptp, 20, 100, 12));
            if (taskviewTest && ptpOk)
                Log("TaskViewTest(PTP 3-finger swipe up): ok=" + PtpTransportHelper.DoThreeFingerSwipe(_ptp, 20, 0, -180, 12));

            if (run)
            {
                // P0-6 & P2-5 fix: async bounded console logger during live --run mode
                // so WH_MOUSE_LL never blocks on Console.WriteLine / bridge_live.log I/O.
                StartAsyncLog();

                // Start RawInputListener (WM_INPUT + WM_DEVICECHANGE) BEFORE installing
                // WH_MOUSE_LL so wheel echo correlation is live from the very first event.
                // A failure here is non-fatal: WH_MOUSE_LL falls back to direct routing.
                ClearSwallowedWheelQueue();
                _rawInput = new RawInputListener(
                    OnRawMouseExtraButton,
                    OnRawHidUsage,
                    delegate(bool isHidInterfaceEvent)
                    {
                        if (isHidInterfaceEvent)
                        {
                            Log("WM_DEVICECHANGE: HID arrival/removal detected -> notifying Logitech runtime.");
                        }
                        if (_logitech != null) _logitech.NotifyDeviceArrival(isHidInterfaceEvent);
                    },
                    delegate
                    {
                        LogitechHidppRuntime logi = _logitech;
                        if (logi != null) logi.NotifyLogitechMouseActivity();
                    },
                    delegate
                    {
                        LogitechHidppRuntime logi = _logitech;
                        return logi != null && logi.NeedsActivityWake;
                    },
                    delegate(string shortcut)
                    {
                        if (InputDebugStream.Enabled)
                        {
                            InputDebugStream.Record(InputDebugStream.SourceRawInput, InputDebugStream.KindUndivertedWarn,
                                8, 0x00D0, 0, 0, 0.0, 0.0, 0, 0, InputDebugStream.FlagPassThrough, shortcut);
                        }
                        LogitechHidppRuntime logi = _logitech;
                        if (logi != null && logi.NeedsActivityWake)
                        {
                            Log("RawInput: observed undiverted Logitech shortcut (" + shortcut + ") -> triggering instant in-place re-divert.");
                            logi.TriggerImmediateInPlaceProbe("undiverted-shortcut");
                        }
                    },
                    Log);
                _rawInput.SetPointerFreezeCallbacks(
                    OnRawMouseMoveForFreeze,
                    delegate { return _pointerFreeze != null && _pointerFreeze.IsFrozen; },
                    OnEscapeCancelDrag);
                _rawInput.SetRawWheelCallback(OnRawWheelPacket);
                if (!_rawInput.Start())
                {
                    Log("RawInputListener failed to start (continuing with WH_MOUSE_LL only).");
                    _rawInput.Dispose();
                    _rawInput = null;
                }

                _hookProc = HookCallback;
                _hookHandle = Win32Input.SetWindowsHookEx(Win32Input.WH_MOUSE_LL, _hookProc, Win32Input.GetModuleHandle(null), 0);
                Log(string.Format("WH_MOUSE_LL installed handle=0x{0:X}", _hookHandle.ToInt64()));
                if (_hookHandle == IntPtr.Zero)
                {
                    if (_rawInput != null) { _rawInput.Dispose(); _rawInput = null; }
                    DisposeStage2Controllers();
                    if (_smoothWheel != null) _smoothWheel.Dispose();
                    _mediaFlywheel.Dispose();
                    _rzInertia.Dispose();
                    _ncInertia.Dispose();
                    _inertia.Dispose();
                    if (_scroll != null) _scroll.Dispose();
                    if (_ptp != null) { _ptp.Dispose(); _ptp = null; }
                    return 1;
                }

                // Start the Logitech HID++ runtime so diverted CID buttons feed
                // the same chord state machine as native Win32 extra buttons.
                _logitech = new LogitechHidppRuntime(Log);
                _logitech.CidButtonStateChanged += OnCidButtonStateChanged;
                _logitech.DevicesChanged += OnLogitechDevicesChanged;
                _logitech.Start();

                // Apply pointer acceleration preference if enabled (never mutates OS
                // settings at startup when DisablePointerAccel is false, unless a prior
                // disabled session left persisted HasOrigMouseParams to restore once).
                if (_config != null && _config.DisablePointerAccel)
                {
                    ApplyPointerAccelSetting(true);
                }
                else if (_config != null && _config.HasOrigMouseParams)
                {
                    ApplyPointerAccelSetting(false);
                }

                if (headless)
                {
                    // Old Win32 GetMessage loop, no tray icon. Clean shutdown on
                    // --duration via WM_QUIT so held contacts lift.
                    uint loopThreadId = Win32Input.GetCurrentThreadId();
                    System.Threading.Timer stopTimer = null;
                    if (durationSec > 0)
                        stopTimer = new System.Threading.Timer(delegate {
                            Win32Input.PostThreadMessage(loopThreadId, Win32Input.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                        }, null, durationSec * 1000, Timeout.Infinite);

                    Win32Input.MSG msg;
                    while (Win32Input.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                    {
                        Win32Input.TranslateMessage(ref msg);
                        Win32Input.DispatchMessage(ref msg);
                    }
                    if (stopTimer != null) stopTimer.Dispose();
                }
                else
                {
                    // Tray + WinForms message pump. The tray Quit item calls
                    // onExitRequested, which calls Application.Exit(). WinForms
                    // rendering defaults were already set at the top of Main,
                    // before any IWin32Window (Raw Input HWND) was created.
                    InitShippingServices();
                    _tray = new MmfTrayApp(_config, BuildStatusText, delegate { Application.Exit(); },
                        BeginCaptureButton, CancelCaptureButton, RescanLogitech,
                        delegate { return _logitech != null ? _logitech.LastScanSummary : ""; });
                    _tray.ConfigureDebugCallbacks(BuildDebugSnapshot, ReprobeLogitechInPlace);
                    _tray.ConfigureProfileAndGaming(_profileManager, OnProfileSwitchedHud, delegate { return _gamingModePaused; }, OnToggleMmf);
                    _tray.ConfigureShippingServices(BuildShippingHostServices());
                    bool openSettingsNow = gui || openSettings; // --gui or --open-settings
                    _tray.Initialize(openSettingsNow);
                    Log(string.Format("Tray app initialized (openSettingsNow={0}).", openSettingsNow));
                    // Primary instance: listen for reopen-Settings signals from any
                    // later no-args / --open-settings launch so a second launch just
                    // restores this window instead of starting a duplicate instance.
                    StartOpenSettingsListener();
                    // Push any already-discovered Logitech buttons into the UI.
                    if (_logitech != null) OnLogitechDevicesChanged(_logitech.GetDiscoveredButtons());

                    System.Windows.Forms.Timer stopTimer = null;
                    if (durationSec > 0)
                    {
                        stopTimer = new System.Windows.Forms.Timer();
                        stopTimer.Interval = durationSec * 1000;
                        stopTimer.Tick += delegate { Application.Exit(); };
                        stopTimer.Start();
                    }

                    Application.Run();
                    if (stopTimer != null) { stopTimer.Stop(); stopTimer.Dispose(); }
                }

                // Clean shutdown (New P0-1 + New P1-3 fix):
                // 0) Signal _shuttingDown and wait for any in-flight hot-switch to
                //    finish/abort before tearing down tray or session objects.
                // 1) Unhook WH_MOUSE_LL FIRST so no new callbacks can touch sessions.
                // 2) Synchronously release any held Alt+Tab modifier before exit.
                // 3) Tear down IPC listener, tray, RawInput, Logitech HID++.
                // 4) DisposeStage2Controllers() stops _gestures BEFORE _scroll so
                //    _releaseScrollPreempt() runs while _scroll is still alive.
                // 5) Dispose _smoothWheel, _inertia, and _scroll ONCE each (nulling).
                _shuttingDown = true;
                if (_hookHandle != IntPtr.Zero)
                {
                    Win32Input.UnhookWindowsHookEx(_hookHandle);
                    _hookHandle = IntPtr.Zero;
                }
                UnfreezePointer();
                CancelPendingMultiClick();
                lock (_btnLock) { CancelHoldTimerLocked(); }
                ReleaseAppSwitcherAlt(true);
                StopOpenSettingsListener();
                lock (_ptpSwitchLock) { }
                ShutdownShippingServices();
                if (_tray != null) { _tray.Dispose(); _tray = null; }
                if (_rawInput != null) { _rawInput.Dispose(); _rawInput = null; }
                if (_logitech != null) { _logitech.Dispose(); _logitech = null; }
            }

            _shuttingDown = true;
            DisposeStage2Controllers();
            if (_smoothWheel != null) { _smoothWheel.Dispose(); _smoothWheel = null; }
            _mediaFlywheel.Dispose();
            _rzInertia.Dispose();
            _ncInertia.Dispose();
            _inertia.Dispose();
            if (_scroll != null) { _scroll.Dispose(); _scroll = null; }
            ScrollDebugLog.Flush(500);
            ScrollDebugLog.Shutdown();
            StopAsyncLog();
            lock (_ptpSwitchLock)
            {
                IPtpTransport finalPtp = _ptp;
                _ptp = null;
                if (finalPtp != null)
                {
                    MmfPtpDriverState finalSt;
                    int finalErr;
                    if (finalPtp.TryGetState(out finalSt, out finalErr))
                    {
                        Log(string.Format("[PTP] FinalState: Backend={0} InputMode=0x{1:X2} Submitted={2} Failed={3}",
                            _activePtpBackend, finalSt.InputMode, finalSt.SubmittedReports, finalSt.FailedReports));
                    }
                    finalPtp.Dispose();
                }
            }
            if (singleInstance != null)
            {
                try { singleInstance.ReleaseMutex(); } catch (Exception) { }
                try { singleInstance.Close(); } catch (Exception) { }
            }
            return 0;
        }

        private static void DisposeStage2Controllers()
        {
            if (_pointerFreeze != null) { try { _pointerFreeze.Dispose(); } catch (Exception) { } _pointerFreeze = null; }
            if (_gestures != null) { try { _gestures.Dispose(); } catch (Exception) { } _gestures = null; }
            if (_expose != null) { try { _expose.Dispose(); } catch (Exception) { } _expose = null; }
            if (_hud != null) { try { _hud.Dispose(); } catch (Exception) { } _hud = null; }
            if (_smartZoom != null) { try { _smartZoom.Dispose(); } catch (Exception) { } _smartZoom = null; }
            if (_brightness != null) { try { _brightness.Dispose(); } catch (Exception) { } _brightness = null; }
            if (_audioSwitcher != null) { try { _audioSwitcher.Dispose(); } catch (Exception) { } _audioSwitcher = null; }
            if (_audio != null) { try { _audio.Dispose(); } catch (Exception) { } _audio = null; }
        }

        private static int RunGesturesTest(bool ptpOk)
        {
            Log("TestGestures: start");
            Win32Input.POINT cur;
            if (!Win32Input.GetCursorPos(out cur)) { cur.x = 640; cur.y = 360; }

            // 1. AudioController readout
            bool hasAudio = _audio != null && _audio.HasAudioDevice;
            float vol = hasAudio ? _audio.GetVolume() : -1.0f;
            bool muted = hasAudio && _audio.IsMuted();
            Log(string.Format("TestGestures[Audio]: HasAudioDevice={0} Volume={1:F3} ({2}%) Muted={3}",
                hasAudio, vol, vol >= 0 ? (int)Math.Round(vol * 100.0f) : -1, muted));

            // 2. BrightnessController readout (wait briefly for initial WMI/DDC scan)
            Thread.Sleep(450);
            int bri = _brightness != null ? _brightness.GetBrightness(cur.x, cur.y) : -1;
            int adjBri = _brightness != null ? _brightness.AdjustBrightness(0, cur.x, cur.y) : -1;
            Log(string.Format("TestGestures[Brightness]: GetBrightness={0} AdjustBrightness(0)={1} (expected -1 on VM virtual display or 0..100 on real hardware)",
                bri, adjBri));

            // 3. SmartZoomController init/reset sanity
            float zoomBefore = _smartZoom != null ? _smartZoom.CurrentZoom : 1.0f;
            bool zoomedBefore = _smartZoom != null && _smartZoom.IsZoomed;
            if (_smartZoom != null) _smartZoom.Reset();
            Log(string.Format("TestGestures[SmartZoom]: CurrentZoom={0:F2} IsZoomed={1} Reset=OK",
                zoomBefore, zoomedBefore));

            // 4. PtpGestureSession 4-finger Virtual Desktop swipe + drag + 2-finger Pinch Zoom
            if (!ptpOk || _gestures == null)
            {
                Log("TestGestures[PTP]: SKIPPED (driver not connected)");
                return 1;
            }

            MmfPtpDriverState before, after;
            int stErr;
            if (!_ptp.TryGetState(out before, out stErr))
            {
                Log("TestGestures[PTP]: TryGetState(before) failed err=" + stErr);
                return 1;
            }

            Log("TestGestures[PTP]: 4-finger Virtual Desktop Nudge(+1)...");
            if (_scroll != null) _scroll.CancelPending();
            _gestures.NudgeVirtualDesktop(1);
            Thread.Sleep(350);

            Log("TestGestures[PTP]: 4-finger Virtual Desktop Nudge(-1)...");
            if (_scroll != null) _scroll.CancelPending();
            _gestures.NudgeVirtualDesktop(-1);
            Thread.Sleep(350);

            Log("TestGestures[PTP]: 4-finger Virtual Desktop Drag + cancel...");
            if (_scroll != null) _scroll.CancelPending();
            bool dragStarted = _gestures.BeginVirtualDesktopDrag();
            for (int i = 0; i < 6; i++)
            {
                _gestures.UpdateVirtualDesktopDrag(40.0);
                Thread.Sleep(20);
            }
            _gestures.EndVirtualDesktopDrag(true);
            Thread.Sleep(250);
            Log("TestGestures[PTP]: DragStarted=" + dragStarted);

            Log("TestGestures[PTP]: 4-finger Virtual Desktop flick-commit (vel=+520px/s)...");
            if (_scroll != null) _scroll.CancelPending();
            bool flickStarted = _gestures.BeginVirtualDesktopDrag();
            for (int i = 0; i < 3; i++)
            {
                _gestures.UpdateVirtualDesktopDrag(24.0);
                Thread.Sleep(16);
            }
            _gestures.EndVirtualDesktopDrag(false, 520.0);
            Thread.Sleep(300);
            Log("TestGestures[PTP]: FlickCommitStarted=" + flickStarted);

            Log("TestGestures[PTP]: 4-finger Virtual Desktop peek-cancel (short slow drag, vel=+35px/s)...");
            if (_scroll != null) _scroll.CancelPending();
            bool peekStarted = _gestures.BeginVirtualDesktopDrag();
            for (int i = 0; i < 3; i++)
            {
                _gestures.UpdateVirtualDesktopDrag(18.0);
                Thread.Sleep(25);
            }
            _gestures.EndVirtualDesktopDrag(false, 35.0);
            Thread.Sleep(300);
            Log("TestGestures[PTP]: PeekCancelStarted=" + peekStarted);

            Log("TestGestures[PTP]: 2-finger StepPinch(+1200 / -1200)...");
            if (_scroll != null) _scroll.CancelPending();
            _gestures.StepPinch(1200.0);
            Thread.Sleep(100);
            _gestures.StepPinch(-1200.0);
            Thread.Sleep(450);

            if (!_ptp.TryGetState(out after, out stErr))
            {
                Log("TestGestures[PTP]: TryGetState(after) failed err=" + stErr);
                return 1;
            }

            long subDelta = (long)after.SubmittedReports - (long)before.SubmittedReports;
            long failDelta = (long)after.FailedReports - (long)before.FailedReports;
            Log(string.Format("TestGestures[PTP]: Submitted {0}->{1} (+{2}) Failed {3}->{4} (+{5}) InputMode=0x{6:X2}",
                before.SubmittedReports, after.SubmittedReports, subDelta,
                before.FailedReports, after.FailedReports, failDelta,
                after.InputMode));
            bool pass = (subDelta > 0) && (failDelta == 0) && (after.FailedReports == 0);
            Log(string.Format("TestGestures: DONE pass={0}", pass));
            return pass ? 0 : 1;
        }

        private static void ReprobeLogitechInPlace()
        {
            LogitechHidppRuntime logi = _logitech;
            if (logi != null)
            {
                logi.TriggerImmediateInPlaceProbe("manual-reprobe");
            }
        }

        private static Dictionary<string, object> BuildDebugSnapshot()
        {
            Dictionary<string, object> snap = new Dictionary<string, object>();
            LogitechHidppRuntime logi = _logitech;
            MmfConfig c = Cfg();
            IPtpTransport ptp = _ptp;
            bool ptpUsable = ptp != null && ptp.IsConnected && _scroll != null && _scroll.Healthy;

            string app = _appCache.LastResolvedName;
            if (string.IsNullOrEmpty(app))
            {
                app = AppMatcher.GetForegroundProcessName();
            }
            if (app == null) app = "";

            ScrollMode effMode = c != null ? c.DefaultScrollMode : ScrollMode.Ptp;
            bool effDisabled = false;
            if (c != null && !string.IsNullOrEmpty(app))
            {
                PerAppRule rule = c.FindRuleForProcess(app);
                if (rule != null)
                {
                    effMode = rule.Mode;
                    effDisabled = rule.DisableAll;
                }
            }

            List<object> cidHex = new List<object>();
            if (logi != null)
            {
                ushort[] cids = logi.GetActiveDivertedCids();
                for (int i = 0; i < cids.Length; i++)
                {
                    cidHex.Add("0x" + cids[i].ToString("X4"));
                }
            }

            snap["hidppState"] = logi != null ? logi.DebugHidppState : "none";
            snap["hidppNote"] = logi != null ? (logi.LastScanSummary == null ? "" : logi.LastScanSummary) : "";
            snap["divertedCids"] = cidHex;
            snap["activeApp"] = app;
            snap["scrollMode"] = effDisabled ? "Disabled (Per-App)" : effMode.ToString();
            snap["enabled"] = c != null && c.Enabled && !_gamingModePaused;
            snap["gamingModePaused"] = _gamingModePaused;
            snap["activeProfile"] = c != null && !string.IsNullOrEmpty(c.ActiveProfileName) ? c.ActiveProfileName : "Default";
            snap["ptpConnected"] = ptpUsable;
            snap["ptpBackend"] = _activePtpBackend;
            snap["ptpBackendNote"] = _ptpBackendDiagNote;
            return snap;
        }

        // Status text provider for the tray / settings window.
        private static string BuildStatusText()
        {
            IPtpTransport ptp = _ptp;
            bool ptpUsable = ptp != null && ptp.IsConnected && _scroll != null && _scroll.Healthy;
            MmfConfig c = Cfg();
            string driver = ptpUsable
                ? ("PTP driver connected (" + _activePtpBackend + ")")
                : ("PTP driver unavailable (" + _activePtpBackend + " fallback)");
            string logitech = _logitech != null ? _logitech.StatusSummary() : "Logitech HID++: not started";
            return string.Format("{0}\r\n{1}\r\n{2}", driver, ConfigSummary(c), logitech);
        }

        // Called from a second (non-primary) launch: open the named auto-reset event
        // so the already-running primary instance wakes its listener and reopens the
        // Settings window. Best-effort; a missing event just means no primary exists.
        private static void SignalOpenSettingsToPrimary()
        {
            try
            {
                EventWaitHandle ev;
                if (EventWaitHandle.TryOpenExisting(OpenSettingsEventName, out ev))
                {
                    try { ev.Set(); }
                    finally { ev.Close(); }
                }
            }
            catch (Exception)
            {
            }
        }

        private static void SignalShutdownToPrimary()
        {
            try
            {
                EventWaitHandle ev;
                if (EventWaitHandle.TryOpenExisting(ShutdownEventName, out ev))
                {
                    try { ev.Set(); }
                    finally { ev.Close(); }
                }
            }
            catch (Exception)
            {
            }
        }

        private static void SignalReloadConfigToPrimary()
        {
            try
            {
                EventWaitHandle ev;
                if (EventWaitHandle.TryOpenExisting(ReloadConfigEventName, out ev))
                {
                    try { ev.Set(); }
                    finally { ev.Close(); }
                }
            }
            catch (Exception)
            {
            }
        }

        // Start the primary instance's tiny background listener. It owns the named
        // auto-reset events and, on signal from a second launch, marshals to the
        // tray/UI thread to restore Settings, reload config, or shut down cleanly.
        private static void StartOpenSettingsListener()
        {
            try
            {
                bool createdNew;
                _openSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, OpenSettingsEventName, out createdNew);
                bool createdStop;
                _shutdownEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShutdownEventName, out createdStop);
                bool createdReload;
                _reloadConfigEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ReloadConfigEventName, out createdReload);
            }
            catch (Exception e)
            {
                Log("OpenSettings/Shutdown/Reload event create failed: " + e.Message);
                return;
            }
            _openSettingsListenerStop = false;
            _openSettingsListener = new Thread(OpenSettingsListenerLoop);
            _openSettingsListener.IsBackground = true;
            _openSettingsListener.Name = "MmfOpenSettingsListener";
            _openSettingsListener.Start();
        }

        private static void OpenSettingsListenerLoop()
        {
            WaitHandle[] handles = new WaitHandle[] { _openSettingsEvent, _shutdownEvent, _reloadConfigEvent };
            while (!_openSettingsListenerStop)
            {
                int idx;
                try
                {
                    idx = WaitHandle.WaitAny(handles, 500);
                }
                catch (Exception)
                {
                    return;
                }
                if (_openSettingsListenerStop)
                {
                    return;
                }
                if (idx == 0)
                {
                    MmfTrayApp tray = _tray;
                    if (tray != null)
                    {
                        try { tray.ReopenSettingsFromAnotherInstance(); }
                        catch (Exception e) { Log("ReopenSettings failed: " + e.Message); }
                    }
                }
                else if (idx == 1)
                {
                    Log("Graceful shutdown signal received.");
                    RequestAppExitFromAnyThread();
                    return;
                }
                else if (idx == 2)
                {
                    try
                    {
                        MmfConfig reloaded = MmfConfig.LoadOrCreateDefault();
                        Log("Config: external reload signal received (PtpBackend=" + MmfConfig.NormalizePtpBackend(reloaded.PtpBackend) + ").");
                        OnConfigChanged(reloaded);
                        MmfTrayApp tray = _tray;
                        if (tray != null)
                        {
                            tray.SyncExternalConfig(reloaded);
                        }
                    }
                    catch (Exception e)
                    {
                        Log("Config reload signal failed: " + e.Message);
                    }
                }
            }
        }

        private static void StopOpenSettingsListener()
        {
            _openSettingsListenerStop = true;
            try
            {
                if (_openSettingsEvent != null) _openSettingsEvent.Set();
            }
            catch (Exception)
            {
            }
            try
            {
                if (_shutdownEvent != null) _shutdownEvent.Set();
            }
            catch (Exception)
            {
            }
            try
            {
                if (_reloadConfigEvent != null) _reloadConfigEvent.Set();
            }
            catch (Exception)
            {
            }
            try
            {
                if (_openSettingsListener != null) _openSettingsListener.Join(1000);
            }
            catch (Exception)
            {
            }
            try
            {
                if (_openSettingsEvent != null) { _openSettingsEvent.Close(); _openSettingsEvent = null; }
            }
            catch (Exception)
            {
            }
            try
            {
                if (_shutdownEvent != null) { _shutdownEvent.Close(); _shutdownEvent = null; }
            }
            catch (Exception)
            {
            }
            try
            {
                if (_reloadConfigEvent != null) { _reloadConfigEvent.Close(); _reloadConfigEvent = null; }
            }
            catch (Exception)
            {
            }
        }

        // ---- Shipping Services: AutoUpdater, TelemetryClient, DriverSetupHelper, DiagnosticsExporter ----

        private static string GetAppInstallDir()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            if (string.IsNullOrEmpty(dir))
            {
                return "";
            }
            return dir.TrimEnd('\\', '/');
        }

        private static bool IsPtpUsable()
        {
            IPtpTransport ptp = _ptp;
            return ptp != null && ptp.IsConnected && _scroll != null && _scroll.Healthy;
        }

        private static string ResolveDiagnosticsLogsDir()
        {
            try
            {
                if (Directory.Exists(ScrollDebugLog.LogDir)
                    && (File.Exists(Path.Combine(ScrollDebugLog.LogDir, "scroll_debug.log"))
                        || File.Exists(Path.Combine(ScrollDebugLog.LogDir, "bridge_live.log"))))
                {
                    return ScrollDebugLog.LogDir;
                }
                string appDataDir = Path.GetDirectoryName(MmfConfig.ConfigPath);
                if (!string.IsNullOrEmpty(appDataDir))
                {
                    string logsSub = Path.Combine(appDataDir, "logs");
                    if (Directory.Exists(logsSub))
                    {
                        return logsSub;
                    }
                }
            }
            catch (Exception)
            {
            }
            return ScrollDebugLog.LogDir;
        }

        private static UpdaterOptions BuildUpdaterOptions(MmfConfig cfg)
        {
            UpdaterOptions opts = new UpdaterOptions();
            string ch = cfg != null ? MmfConfig.NormalizeUpdateChannel(cfg.UpdateChannel) : "stable";
            opts.Channel = string.Equals(ch, "beta", StringComparison.OrdinalIgnoreCase)
                ? UpdateChannel.Beta
                : UpdateChannel.Stable;
            opts.AutoCheck = cfg == null || cfg.AutoCheckUpdates;
            opts.StableFeedUrl = AutoUpdater.DefaultStableFeedUrl;
            opts.BetaFeedUrl = AutoUpdater.DefaultBetaFeedUrl;
            opts.CustomFeedUrl = (cfg != null && cfg.CustomAppcastUrl != null) ? cfg.CustomAppcastUrl.Trim() : "";
            opts.InstallDir = GetAppInstallDir();
            opts.IsAllUsers = string.Equals(
                DriverSetupHelper.DetectInstallScope(opts.InstallDir),
                "all-users",
                StringComparison.OrdinalIgnoreCase);
            opts.MinInstallerBytes = 0;
            return opts;
        }

        private static TelemetryOptions BuildTelemetryOptions(MmfConfig cfg)
        {
            TelemetryOptions opts = new TelemetryOptions();
            opts.Enabled = cfg == null || cfg.TelemetryEnabled;
            opts.EndpointUrl = (cfg != null && cfg.TelemetryEndpointUrl != null) ? cfg.TelemetryEndpointUrl.Trim() : "";
            opts.Uuid = opts.Enabled ? MmfConfig.LoadOrCreateTelemetryUuid() : "";
            opts.AppVersion = MmfConfig.AppVersion;
            opts.Channel = cfg != null ? MmfConfig.NormalizeUpdateChannel(cfg.UpdateChannel) : "stable";
            opts.InstallScope = DriverSetupHelper.DetectInstallScope(GetAppInstallDir());
            opts.IsElevated = DriverSetupHelper.DetectIsAdministrator();
            return opts;
        }

        private static TelemetryHeartbeatInfo BuildTelemetryHeartbeatInfo()
        {
            MmfConfig c = Cfg();
            LogitechHidppRuntime logi = _logitech;
            TelemetryHeartbeatInfo info = new TelemetryHeartbeatInfo();
            info.PtpConnected = IsPtpUsable();
            info.PtpBackend = _activePtpBackend ?? "";
            info.HidppCount = logi != null ? logi.ActiveDivertedCount : 0;
            info.ScrollMode = c != null ? c.DefaultScrollMode.ToString() : "Ptp";
            info.ActiveProfile = (c != null && !string.IsNullOrEmpty(c.ActiveProfileName))
                ? c.ActiveProfileName
                : ProfileManager.DefaultProfileName;
            return info;
        }

        private static void InitShippingServices()
        {
            MmfConfig cfg = Cfg();
            lock (_shippingSyncLock)
            {
                _lastAppliedUpdateChannel = cfg != null ? MmfConfig.NormalizeUpdateChannel(cfg.UpdateChannel) : "stable";
                _lastAppliedAutoCheck = cfg == null || cfg.AutoCheckUpdates;
                _lastAppliedCustomAppcastUrl = (cfg != null && cfg.CustomAppcastUrl != null) ? cfg.CustomAppcastUrl.Trim() : "";
                _lastAppliedTelemetryEnabled = cfg == null || cfg.TelemetryEnabled;
                _lastAppliedTelemetryEndpointUrl = (cfg != null && cfg.TelemetryEndpointUrl != null) ? cfg.TelemetryEndpointUrl.Trim() : "";
                _lastLoggedUpdateState = UpdateStateKind.Idle;
            }

            AppDomain.CurrentDomain.UnhandledException += OnUnhandledDomainException;
            Application.ThreadException += OnUiThreadException;

            try
            {
                _telemetry = new TelemetryClient(BuildTelemetryOptions(cfg), Log, BuildTelemetryHeartbeatInfo);
                _telemetry.Start();
                _telemetry.RecordAppStart(
                    IsPtpUsable(),
                    _logitech != null ? _logitech.ActiveDivertedCount : 0,
                    cfg != null ? cfg.DefaultScrollMode.ToString() : "Ptp",
                    (cfg != null && !string.IsNullOrEmpty(cfg.ActiveProfileName)) ? cfg.ActiveProfileName : ProfileManager.DefaultProfileName,
                    _activePtpBackend ?? "");

                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        DriverSetupStatus drv = ProbeDriverStatus();
                        TelemetryClient tel = _telemetry;
                        if (tel != null && drv != null)
                        {
                            tel.RecordDriverStatus(
                                drv.PtpConnected,
                                drv.TestSigningEnabled,
                                drv.SecureBootEnabled,
                                drv.Recommendation.ToString(),
                                drv.IsArm64 ? "ARM64" : "x64",
                                _activePtpBackend ?? "");
                        }
                    }
                    catch (Exception)
                    {
                    }
                });
            }
            catch (Exception ex)
            {
                Log("TelemetryClient init failed: " + ex.Message);
            }

            try
            {
                _updater = new AutoUpdater(MmfConfig.AppVersion, BuildUpdaterOptions(cfg), Log, OnUpdaterStatusChanged);
                _updater.Start();
            }
            catch (Exception ex)
            {
                Log("AutoUpdater init failed: " + ex.Message);
            }
        }

        private static void ShutdownShippingServices()
        {
            try { AppDomain.CurrentDomain.UnhandledException -= OnUnhandledDomainException; } catch (Exception) { }
            try { Application.ThreadException -= OnUiThreadException; } catch (Exception) { }

            AutoUpdater upd = _updater;
            _updater = null;
            if (upd != null)
            {
                try { upd.Dispose(); } catch (Exception) { }
            }

            TelemetryClient tel = _telemetry;
            _telemetry = null;
            if (tel != null)
            {
                try
                {
                    string ignored;
                    tel.FlushSync(1500, out ignored);
                }
                catch (Exception)
                {
                }
                try { tel.Dispose(); } catch (Exception) { }
            }
        }

        private static void OnUnhandledDomainException(object sender, UnhandledExceptionEventArgs e)
        {
            try
            {
                Exception ex = e.ExceptionObject as Exception;
                if (ex == null)
                {
                    ex = new Exception(e.ExceptionObject != null ? e.ExceptionObject.ToString() : "Unknown unhandled exception");
                }
                Log("FATAL UnhandledException (terminating=" + e.IsTerminating + "): " + ex);
                TelemetryClient tel = _telemetry;
                if (tel != null)
                {
                    tel.RecordCrash("AppDomain.UnhandledException", ex);
                    string ignored;
                    tel.FlushSync(1500, out ignored);
                }
            }
            catch (Exception)
            {
            }
        }

        private static void OnUiThreadException(object sender, ThreadExceptionEventArgs e)
        {
            try
            {
                Exception ex = e.Exception ?? new Exception("Unknown UI thread exception");
                Log("UI ThreadException: " + ex);
                TelemetryClient tel = _telemetry;
                if (tel != null)
                {
                    tel.RecordCrash("Application.ThreadException", ex);
                    tel.FlushNowAsync();
                }
            }
            catch (Exception)
            {
            }
        }

        private static void OnUpdaterStatusChanged(UpdateStatusSnapshot snap)
        {
            if (snap == null) return;

            MmfTrayApp tray = _tray;
            if (tray != null)
            {
                try { tray.NotifyUpdateStatus(snap); }
                catch (Exception) { }
            }

            bool recordMilestone = false;
            lock (_shippingSyncLock)
            {
                if (snap.State != _lastLoggedUpdateState)
                {
                    _lastLoggedUpdateState = snap.State;
                    if (snap.State == UpdateStateKind.Available
                        || snap.State == UpdateStateKind.ReadyToInstall
                        || snap.State == UpdateStateKind.Installing
                        || snap.State == UpdateStateKind.Error)
                    {
                        recordMilestone = true;
                    }
                }
            }

            if (recordMilestone)
            {
                TelemetryClient tel = _telemetry;
                if (tel != null)
                {
                    string toVer = snap.Available != null ? snap.Available.Version : "";
                    string ch = snap.Channel == UpdateChannel.Beta ? "beta" : "stable";
                    tel.RecordUpdateEvent(
                        "update-" + snap.State.ToString().ToLowerInvariant(),
                        MmfConfig.AppVersion,
                        toVer,
                        ch,
                        snap.Message ?? "",
                        snap.State == UpdateStateKind.Error);
                }
            }
        }

        private static void SyncShippingServicesFromConfig(MmfConfig cfg)
        {
            if (cfg == null) return;
            string ch = MmfConfig.NormalizeUpdateChannel(cfg.UpdateChannel);
            bool autoCheck = cfg.AutoCheckUpdates;
            string feedUrl = cfg.CustomAppcastUrl != null ? cfg.CustomAppcastUrl.Trim() : "";
            bool telEnabled = cfg.TelemetryEnabled;
            string telUrl = cfg.TelemetryEndpointUrl != null ? cfg.TelemetryEndpointUrl.Trim() : "";

            bool channelChanged;
            bool updaterChanged;
            bool telemetryChanged;
            lock (_shippingSyncLock)
            {
                channelChanged = !string.Equals(ch, _lastAppliedUpdateChannel, StringComparison.OrdinalIgnoreCase);
                updaterChanged = channelChanged
                    || autoCheck != _lastAppliedAutoCheck
                    || !string.Equals(feedUrl, _lastAppliedCustomAppcastUrl, StringComparison.Ordinal);
                telemetryChanged = channelChanged
                    || telEnabled != _lastAppliedTelemetryEnabled
                    || !string.Equals(telUrl, _lastAppliedTelemetryEndpointUrl, StringComparison.Ordinal);

                _lastAppliedUpdateChannel = ch;
                _lastAppliedAutoCheck = autoCheck;
                _lastAppliedCustomAppcastUrl = feedUrl;
                _lastAppliedTelemetryEnabled = telEnabled;
                _lastAppliedTelemetryEndpointUrl = telUrl;
            }

            AutoUpdater upd = _updater;
            if (updaterChanged && upd != null)
            {
                upd.UpdateOptions(BuildUpdaterOptions(cfg));
                if (channelChanged)
                {
                    upd.CheckForUpdatesAsync(true);
                }
            }

            TelemetryClient tel = _telemetry;
            if (telemetryChanged && tel != null)
            {
                tel.UpdateOptions(BuildTelemetryOptions(cfg));
            }
        }

        private static void ApplyUpdateConfig(MmfConfig cfg, bool triggerCheckNow)
        {
            if (cfg == null) return;
            string ch = MmfConfig.NormalizeUpdateChannel(cfg.UpdateChannel);
            bool autoCheck = cfg.AutoCheckUpdates;
            string feedUrl = cfg.CustomAppcastUrl != null ? cfg.CustomAppcastUrl.Trim() : "";
            bool channelChanged;
            lock (_shippingSyncLock)
            {
                channelChanged = !string.Equals(ch, _lastAppliedUpdateChannel, StringComparison.OrdinalIgnoreCase);
                _lastAppliedUpdateChannel = ch;
                _lastAppliedAutoCheck = autoCheck;
                _lastAppliedCustomAppcastUrl = feedUrl;
            }

            AutoUpdater upd = _updater;
            if (upd != null)
            {
                upd.UpdateOptions(BuildUpdaterOptions(cfg));
                if (triggerCheckNow)
                {
                    upd.CheckForUpdatesAsync(true);
                }
            }

            if (channelChanged)
            {
                TelemetryClient tel = _telemetry;
                if (tel != null)
                {
                    tel.UpdateOptions(BuildTelemetryOptions(cfg));
                }
            }
        }

        private static void ApplyTelemetryConfig(MmfConfig cfg)
        {
            if (cfg == null) return;
            bool telEnabled = cfg.TelemetryEnabled;
            string telUrl = cfg.TelemetryEndpointUrl != null ? cfg.TelemetryEndpointUrl.Trim() : "";
            lock (_shippingSyncLock)
            {
                _lastAppliedTelemetryEnabled = telEnabled;
                _lastAppliedTelemetryEndpointUrl = telUrl;
            }

            TelemetryClient tel = _telemetry;
            if (tel != null)
            {
                tel.UpdateOptions(BuildTelemetryOptions(cfg));
            }
        }

        private static void DownloadAndInstallUpdate()
        {
            AutoUpdater upd = _updater;
            if (upd == null) return;

            UpdateStatusSnapshot snap = upd.GetSnapshot();
            UpdaterOptions opts = BuildUpdaterOptions(Cfg());
            if (snap.State == UpdateStateKind.ReadyToInstall
                && !string.IsNullOrEmpty(snap.DownloadedInstallerPath)
                && File.Exists(snap.DownloadedInstallerPath))
            {
                string err;
                if (!upd.LaunchSilentInstallAndExit(snap.DownloadedInstallerPath, opts.IsAllUsers, opts.InstallDir, RequestAppExitFromAnyThread, out err))
                {
                    Log("AutoUpdater install launch failed: " + err);
                }
                return;
            }

            if (snap.Available == null)
            {
                upd.CheckForUpdatesAsync(true);
                return;
            }

            upd.DownloadAndVerifyAsync(snap.Available, delegate(bool ok, string installerPath, string dlErr)
            {
                if (!ok || string.IsNullOrEmpty(installerPath))
                {
                    if (!string.IsNullOrEmpty(dlErr))
                    {
                        Log("AutoUpdater download did not complete: " + dlErr);
                    }
                    return;
                }
                string installErr;
                UpdaterOptions installOpts = BuildUpdaterOptions(Cfg());
                if (!upd.LaunchSilentInstallAndExit(installerPath, installOpts.IsAllUsers, installOpts.InstallDir, RequestAppExitFromAnyThread, out installErr))
                {
                    Log("AutoUpdater install launch failed: " + installErr);
                }
            });
        }

        private static void RequestAppExitFromAnyThread()
        {
            MmfTrayApp tray = _tray;
            if (tray != null)
            {
                tray.RequestExitFromAnyThread();
            }
            else
            {
                try { Application.Exit(); } catch (Exception) { }
            }
        }

        private static void RequestPtpBackendSwitchAsync(string requestedBackend)
        {
            RequestPtpBackendSwitchAsync(requestedBackend, false);
        }

        private static void RequestPtpBackendSwitchAsync(string requestedBackend, bool forceReopen)
        {
            string normalized = MmfConfig.NormalizePtpBackend(requestedBackend);
            if (!string.IsNullOrEmpty(_cliPtpBackendOverride))
            {
                Log(string.Format("[PTP] Hot-switch skipped (requested={0}, active cli-override={1}).",
                    normalized, _cliPtpBackendOverride));
                return;
            }
            if (_shuttingDown) return;

            lock (_ptpDesiredLock)
            {
                if (_shuttingDown) return;
                _desiredPtpBackend = normalized;
                if (forceReopen)
                {
                    _ptpSwitchForceReopen = true;
                }
                if (_ptpSwitchWorkerRunning)
                {
                    return;
                }
                _ptpSwitchWorkerRunning = true;
            }

            try
            {
                ThreadPool.QueueUserWorkItem(delegate { DrainPtpBackendSwitches(); });
            }
            catch (Exception ex)
            {
                lock (_ptpDesiredLock)
                {
                    _ptpSwitchWorkerRunning = false;
                }
                Log("[PTP] Failed to queue hot-switch worker: " + ex.Message);
            }
        }

        private static void DrainPtpBackendSwitches()
        {
            bool normalExit = false;
            try
            {
                while (true)
                {
                    string target;
                    lock (_ptpDesiredLock)
                    {
                        bool sameBackend = string.Equals(_desiredPtpBackend, _lastRequestedPtpBackend, StringComparison.OrdinalIgnoreCase);
                        if (_shuttingDown || (sameBackend && !_ptpSwitchForceReopen))
                        {
                            _ptpSwitchForceReopen = false;
                            _ptpSwitchWorkerRunning = false;
                            normalExit = true;
                            return;
                        }
                        _ptpSwitchForceReopen = false;
                        target = _desiredPtpBackend;
                        // Record the requested target up front so an early return in
                        // SwitchPtpBackendLive (e.g. active cli-override) can never leave
                        // _lastRequestedPtpBackend != _desiredPtpBackend and spin this loop
                        // at 100% CPU. SwitchPtpBackendLive re-affirms this on success.
                        _lastRequestedPtpBackend = target;
                    }

                    SwitchPtpBackendLive(target);
                }
            }
            catch (Exception ex)
            {
                Log("[PTP] Hot-switch worker error: " + ex.Message);
            }
            finally
            {
                if (!normalExit)
                {
                    lock (_ptpDesiredLock)
                    {
                        _ptpSwitchWorkerRunning = false;
                    }
                }
            }
        }

        private static void SwitchPtpBackendLive(string requestedBackend)
        {
            string req = MmfConfig.NormalizePtpBackend(requestedBackend);
            if (!string.IsNullOrEmpty(_cliPtpBackendOverride))
            {
                Log(string.Format("[PTP] Hot-switch skipped (requested={0}, active cli-override={1}).",
                    req, _cliPtpBackendOverride));
                return;
            }
            if (_shuttingDown) return;

            MmfTrayApp trayToNotify = null;
            lock (_ptpSwitchLock)
            {
                if (_shuttingDown) return;

                string oldActive = string.IsNullOrEmpty(_activePtpBackend) ? "SmoothWheel" : _activePtpBackend;
                CancelPanFling();
                _mediaFlywheel.StopFlywheel();
                CancelRotateZoomFling(true);
                _ncInertia.Cancel();
                _analyzer.Reset();
                _lastSwSignX = 0;
                _lastSwSignY = 0;

                if (_gestures != null) _gestures.SetTransport(null);
                if (_scroll != null) _scroll.SetTransport(null);
                if (_remap != null) _remap.SetTransport(null);

                IPtpTransport oldPtp = _ptp;
                _ptp = null;
                if (oldPtp != null)
                {
                    // Guarantee both pump threads have exited oldPtp before disposal.
                    lock (oldPtp.SessionLock) { }
                    try { oldPtp.Dispose(); }
                    catch (Exception ex) { Log("[PTP] Dispose old backend (" + oldActive + ") error: " + ex.Message); }
                }

                if (_shuttingDown) return;

                string newActive;
                string newNote;
                IPtpTransport newPtp = OpenPtpTransport(req, out newActive, out newNote);
                if (_shuttingDown)
                {
                    if (newPtp != null)
                    {
                        try { newPtp.Dispose(); }
                        catch (Exception ex) { Log("[PTP] Dispose aborted backend (" + newActive + ") error: " + ex.Message); }
                    }
                    return;
                }

                _ptp = newPtp;
                _activePtpBackend = newActive;
                _ptpBackendDiagNote = newNote;
                lock (_ptpDesiredLock)
                {
                    _lastRequestedPtpBackend = req;
                }

                bool ptpOk = (newPtp != null && newPtp.IsConnected);
                if (ptpOk)
                {
                    if (_scroll == null)
                    {
                        _scroll = new PtpScrollSession(newPtp, Log);
                        ApplyPhysicsConfig(_config);
                    }
                    else
                    {
                        _scroll.SetTransport(newPtp);
                    }

                    if (_gestures == null)
                    {
                        _gestures = new PtpGestureSession(newPtp, Log);
                        _gestures.SetScrollPreemptCallbacks(
                            delegate { if (_scroll != null) _scroll.RequestPreempt(); },
                            delegate(int timeoutMs) { if (_scroll != null) _scroll.PreemptAndWaitIdle(timeoutMs); },
                            delegate { if (_scroll != null) _scroll.ClearPreempt(); });
                    }
                    else
                    {
                        _gestures.SetTransport(newPtp);
                    }

                    if (_remap != null)
                    {
                        _remap.SetTransport(newPtp);
                        _remap.SetGestureSession(_gestures);
                    }
                }

                Log(string.Format("[PTP] Hot-switched backend: {0} -> {1} (requested={2})",
                    oldActive, newActive, req));
                ScrollDebugLog.LogBackendSwitch(req, newActive);
                if (!string.IsNullOrEmpty(newNote))
                {
                    Log("[PTP] " + newNote);
                }

                if (!_shuttingDown)
                {
                    trayToNotify = _tray;
                }
            }

            if (!_shuttingDown && trayToNotify != null)
            {
                trayToNotify.NotifyBackendChanged();
            }
        }

        private static IPtpTransport OpenPtpTransport(string requestedBackend, out string activeBackendName, out string diagNote)
        {
            string req = MmfConfig.NormalizePtpBackend(requestedBackend);
            activeBackendName = "SmoothWheel";
            diagNote = "";

            if (req == "wheel")
            {
                diagNote = "Pure SmoothWheel mode requested.";
                return null;
            }

            List<string> notes = new List<string>();
            if (req == "synthetic" || req == "auto")
            {
                string reason;
                IPtpTransport t = TryOpenSynthetic(out reason);
                if (t != null)
                {
                    activeBackendName = t.BackendName;
                    diagNote = notes.Count > 0 ? string.Join("; ", notes.ToArray()) : "Using Windows 11 Zero-Driver Synthetic Touchpad API.";
                    return t;
                }
                notes.Add("SyntheticTouchpad skipped: " + reason);
                if (req == "synthetic")
                {
                    diagNote = string.Join("; ", notes.ToArray());
                    return null;
                }
            }

            if (req == "usbip" || req == "auto")
            {
                string reason;
                IPtpTransport t = TryOpenUsbip(out reason);
                if (t != null)
                {
                    activeBackendName = t.BackendName;
                    diagNote = notes.Count > 0 ? string.Join("; ", notes.ToArray()) : "Using signed usbip-win2 virtual USB Precision Touchpad.";
                    return t;
                }
                notes.Add("usbip-win2 skipped: " + reason);
                if (req == "usbip")
                {
                    diagNote = string.Join("; ", notes.ToArray());
                    return null;
                }
            }

            if (req == "vhf" || req == "auto")
            {
                string reason;
                IPtpTransport t = TryOpenVhf(out reason);
                if (t != null)
                {
                    activeBackendName = t.BackendName;
                    diagNote = notes.Count > 0 ? string.Join("; ", notes.ToArray()) : "Using KMDF/VHF MmfVhfPtp driver.";
                    return t;
                }
                notes.Add("MmfVhfPtp skipped: " + reason);
            }

            diagNote = string.Join("; ", notes.ToArray());
            return null;
        }

        private static IPtpTransport TryOpenSynthetic(out string reason)
        {
            reason = "";
            SyntheticPtpClient client = null;
            try
            {
                client = new SyntheticPtpClient(true);
                int openErr;
                if (client.TryOpen(out openErr))
                {
                    return client;
                }
                reason = "TryOpen failed (err=" + openErr + ")";
                client.Dispose();
                client = null;
                return null;
            }
            catch (Exception ex)
            {
                reason = "exception: " + ex.Message;
                if (client != null)
                {
                    try { client.Dispose(); } catch (Exception) { }
                }
                return null;
            }
        }

        private static IPtpTransport TryOpenUsbip(out string reason)
        {
            reason = "";
            UsbipPtpClient client = null;
            try
            {
                string devPath;
                int probeErr;
                if (!UsbipVhciClient.IsDriverAvailable(out devPath, out probeErr))
                {
                    reason = "usbip2_ude driver not installed (err=" + probeErr + ")";
                    return null;
                }
                client = new UsbipPtpClient();
                int openErr;
                if (client.TryOpen(out openErr))
                {
                    return client;
                }
                reason = "TryOpen failed (err=" + openErr + ")";
                client.Dispose();
                client = null;
                return null;
            }
            catch (Exception ex)
            {
                reason = "exception: " + ex.Message;
                if (client != null)
                {
                    try { client.Dispose(); } catch (Exception) { }
                }
                return null;
            }
        }

        private static IPtpTransport TryOpenVhf(out string reason)
        {
            reason = "";
            VhfPtpClient client = null;
            try
            {
                client = new VhfPtpClient();
                int openErr;
                if (client.TryOpen(out openErr))
                {
                    return client;
                }
                reason = "device " + VhfPtpClient.DevicePath + " unavailable (err=" + openErr + ")";
                client.Dispose();
                client = null;
                return null;
            }
            catch (Exception ex)
            {
                reason = "exception: " + ex.Message;
                if (client != null)
                {
                    try { client.Dispose(); } catch (Exception) { }
                }
                return null;
            }
        }

        private static DriverSetupStatus ProbeDriverStatus()
        {
            return DriverSetupHelper.Probe(IsPtpUsable(), GetAppInstallDir(), _activePtpBackend);
        }

        private static bool LaunchInstallDriverElevated(out string error)
        {
            Log("DriverSetup: launching elevated install_driver.ps1...");
            bool ok = DriverSetupHelper.LaunchInstallDriverElevated(GetAppInstallDir(), out error);
            if (!ok) Log("DriverSetup: install launch failed: " + error);
            return ok;
        }

        private static bool LaunchInstallUsbipDriverElevated(out string error)
        {
            Log("DriverSetup: launching elevated install_usbip_driver.ps1...");
            bool ok = DriverSetupHelper.LaunchInstallUsbipDriverElevated(GetAppInstallDir(), out error);
            if (!ok) Log("DriverSetup: usbip2_ude install launch failed: " + error);
            return ok;
        }

        private static bool LaunchEnableTestModeElevated(bool rebootAfter, out string error)
        {
            Log("DriverSetup: launching elevated Test Mode setup (reboot=" + rebootAfter + ")...");
            bool ok = DriverSetupHelper.LaunchEnableTestModeAndScheduleInstallElevated(GetAppInstallDir(), rebootAfter, out error);
            if (!ok) Log("DriverSetup: Test Mode launch failed: " + error);
            return ok;
        }

        private static bool ExportDiagnosticsZip(string zipPath, out string error)
        {
            MmfConfig c = Cfg();
            DriverSetupStatus drv = ProbeDriverStatus();
            TelemetryStats tel = _telemetry != null ? _telemetry.GetStats() : null;
            string activeProf = (c != null && !string.IsNullOrEmpty(c.ActiveProfileName))
                ? c.ActiveProfileName
                : ProfileManager.DefaultProfileName;
            string logsDir = ResolveDiagnosticsLogsDir();
            bool ok = DiagnosticsExporter.ExportToZip(
                zipPath,
                MmfConfig.AppVersion,
                MmfConfig.ConfigPath,
                _profileManager.ProfilesDirectory,
                logsDir,
                drv,
                tel,
                activeProf,
                out error);
            Log(ok
                ? ("Diagnostics exported to " + zipPath)
                : ("Diagnostics export failed: " + error));
            return ok;
        }

        private static bool LaunchInstallDriverElevatedProc(out System.Diagnostics.Process launchedProcess, out string error)
        {
            Log("DriverSetup: launching elevated install_driver.ps1...");
            bool ok = DriverSetupHelper.LaunchInstallDriverElevated(GetAppInstallDir(), out launchedProcess, out error);
            if (!ok) Log("DriverSetup: install launch failed: " + error);
            return ok;
        }

        private static bool LaunchInstallUsbipDriverElevatedProc(out System.Diagnostics.Process launchedProcess, out string error)
        {
            Log("DriverSetup: launching elevated install_usbip_driver.ps1...");
            bool ok = DriverSetupHelper.LaunchInstallUsbipDriverElevated(GetAppInstallDir(), out launchedProcess, out error);
            if (!ok) Log("DriverSetup: usbip2_ude install launch failed: " + error);
            return ok;
        }

        private static bool LaunchEnableTestModeElevatedProc(bool rebootAfter, out System.Diagnostics.Process launchedProcess, out string error)
        {
            Log("DriverSetup: launching elevated Test Mode setup (reboot=" + rebootAfter + ")...");
            bool ok = DriverSetupHelper.LaunchEnableTestModeAndScheduleInstallElevated(GetAppInstallDir(), rebootAfter, out launchedProcess, out error);
            if (!ok) Log("DriverSetup: Test Mode launch failed: " + error);
            return ok;
        }

        private static ShippingHostServices BuildShippingHostServices()
        {
            ShippingHostServices svc = new ShippingHostServices();
            svc.GetUpdateStatus = delegate
            {
                AutoUpdater upd = _updater;
                return upd != null ? upd.GetSnapshot() : null;
            };
            svc.CheckForUpdates = delegate(bool userInitiated)
            {
                AutoUpdater upd = _updater;
                if (upd != null) upd.CheckForUpdatesAsync(userInitiated);
            };
            svc.DownloadAndInstallUpdate = DownloadAndInstallUpdate;
            svc.CancelUpdateDownload = delegate
            {
                AutoUpdater upd = _updater;
                if (upd != null) upd.CancelDownload();
            };
            svc.ApplyUpdateConfig = ApplyUpdateConfig;
            svc.GetTelemetryStats = delegate
            {
                TelemetryClient tel = _telemetry;
                return tel != null ? tel.GetStats() : null;
            };
            svc.ApplyTelemetryConfig = ApplyTelemetryConfig;
            svc.SendTestTelemetry = delegate(Action<bool, string> onComplete)
            {
                TelemetryClient tel = _telemetry;
                if (tel != null)
                {
                    tel.SendTestEventAsync(onComplete);
                }
                else if (onComplete != null)
                {
                    onComplete(false, "Telemetry client is not running.");
                }
            };
            svc.ProbeDriverStatus = ProbeDriverStatus;
            svc.LaunchInstallDriverElevated = LaunchInstallDriverElevated;
            svc.LaunchInstallUsbipDriverElevated = LaunchInstallUsbipDriverElevated;
            svc.LaunchEnableTestModeElevated = LaunchEnableTestModeElevated;
            svc.LaunchInstallDriverElevatedProc = LaunchInstallDriverElevatedProc;
            svc.LaunchInstallUsbipDriverElevatedProc = LaunchInstallUsbipDriverElevatedProc;
            svc.LaunchEnableTestModeElevatedProc = LaunchEnableTestModeElevatedProc;
            svc.ForceReopenPtpBackend = delegate(string req)
            {
                MmfConfig c = Cfg();
                string fallback = c != null ? c.PtpBackend : "auto";
                RequestPtpBackendSwitchAsync(string.IsNullOrEmpty(req) ? fallback : req, true);
            };
            svc.GetActivePtpBackend = delegate { return ActivePtpBackend; };
            svc.ExportDiagnosticsZip = ExportDiagnosticsZip;
            return svc;
        }
    }
}
