using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MmfWinProto
{
    internal static class Native
    {
        public const uint PT_POINTER = 1;
        public const uint PT_TOUCH = 2;
        public const uint PT_PEN = 3;
        public const uint PT_MOUSE = 4;
        public const uint PT_TOUCHPAD = 5;

        public const uint POINTER_FEEDBACK_DEFAULT = 1;
        public const uint POINTER_FEEDBACK_INDIRECT = 2;
        public const uint POINTER_FEEDBACK_NONE = 3;

        public const uint SDCO_NONE = 0x0;
        public const uint SDCO_PHYSICAL_SIZE = 0x1;
        public const uint SDCO_TOUCHPAD_GESTURE_ONLY = 0x2;

        public const uint POINTER_FLAG_NONE = 0x00000000;
        public const uint POINTER_FLAG_NEW = 0x00000001;
        public const uint POINTER_FLAG_INRANGE = 0x00000002;
        public const uint POINTER_FLAG_INCONTACT = 0x00000004;
        public const uint POINTER_FLAG_FIRSTBUTTON = 0x00000010;
        public const uint POINTER_FLAG_PRIMARY = 0x00002000;
        public const uint POINTER_FLAG_CONFIDENCE = 0x00004000;
        public const uint POINTER_FLAG_CANCELED = 0x00008000;
        public const uint POINTER_FLAG_DOWN = 0x00010000;
        public const uint POINTER_FLAG_UPDATE = 0x00020000;
        public const uint POINTER_FLAG_UP = 0x00040000;

        public const uint TOUCH_FLAG_NONE = 0x00000000;
        public const uint TOUCH_MASK_NONE = 0x00000000;
        public const uint TOUCH_MASK_CONTACTAREA = 0x00000001;
        public const uint TOUCH_MASK_ORIENTATION = 0x00000002;
        public const uint TOUCH_MASK_PRESSURE = 0x00000004;

        public const uint INPUT_MOUSE = 0;
        public const uint MOUSEEVENTF_MOVE = 0x0001;
        public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        public const uint MOUSEEVENTF_WHEEL = 0x0800;
        public const uint MOUSEEVENTF_HWHEEL = 0x1000;
        public const uint LLMHF_INJECTED = 0x00000001;
        public const uint LLMHF_LOWER_IL_INJECTED = 0x00000002;

        public const int WH_MOUSE_LL = 14;
        public const int WM_MOUSEMOVE = 0x0200;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const int WM_MBUTTONUP = 0x0208;
        public const int WM_QUIT = 0x0012;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINTER_INFO
        {
            public uint pointerType;
            public uint pointerId;
            public uint frameId;
            public uint pointerFlags;
            public IntPtr sourceDevice;
            public IntPtr hwndTarget;
            public POINT ptPixelLocation;
            public POINT ptHimetricLocation;
            public POINT ptPixelLocationRaw;
            public POINT ptHimetricLocationRaw;
            public uint dwTime;
            public uint historyCount;
            public int InputData;
            public uint dwKeyStates;
            public ulong PerformanceCount;
            public int ButtonChangeType;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINTER_TOUCH_INFO
        {
            public POINTER_INFO pointerInfo;
            public uint touchFlags;
            public uint touchMask;
            public RECT rcContact;
            public RECT rcContactRaw;
            public uint orientation;
            public uint pressure;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct POINTER_TYPE_INFO
        {
            [FieldOffset(0)]
            public uint type;
            [FieldOffset(8)]
            public POINTER_TOUCH_INFO touchInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SYNTHETIC_DEVICE_CREATION_PARAMS
        {
            public uint pointerType;
            public uint maxCount;
            public uint feedbackMode;
            public IntPtr hMonitor;
            public uint deviceWidth;
            public uint deviceHeight;
            public uint options;
        }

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

        [StructLayout(LayoutKind.Explicit)]
        public struct INPUTUNION
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;
            // Ensure union matches win32 x64 INPUT size (40 bytes total with 4-byte type + 4-byte pad)
            [FieldOffset(28)]
            public int pad;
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

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        public static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("kernel32.dll")]
        public static extern uint GetTickCount();

        [DllImport("kernel32.dll")]
        public static extern bool QueryPerformanceCounter(out long lpPerformanceCount);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr CreateSyntheticPointerDevice2(ref SYNTHETIC_DEVICE_CREATION_PARAMS pParams);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr CreateSyntheticPointerDevice(uint pointerType, uint maxCount, uint mode);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool InjectSyntheticPointerInput(IntPtr device, POINTER_TYPE_INFO[] pointerInfo, uint count);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern void DestroySyntheticPointerDevice(IntPtr device);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        public static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        public static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT pt);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll")]
        public static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

        public static bool HasExport(string dll, string fn)
        {
            IntPtr mod = GetModuleHandle(dll);
            if (mod == IntPtr.Zero) return false;
            return GetProcAddress(mod, fn) != IntPtr.Zero;
        }
    }

    internal static class TouchpadProto
    {
        private const uint DEVICE_WIDTH = 10000;   // 100 mm in himetric
        private const uint DEVICE_HEIGHT = 8000;   // 80 mm in himetric

        private static uint _frameId = 1;
        private static IntPtr _dev = IntPtr.Zero;
        private static bool _useTouchpad = false;
        private static bool _useFallbackWheel = false;
        private static bool _acceptInjected = false;
        private static bool _gestureOnly = false;
        private static string _logPath = null;

        // Bridge state
        private static Native.LowLevelMouseProc _hookProc;
        private static IntPtr _hookHandle = IntPtr.Zero;
        private static bool _middleDown = false;
        private static int _lastX = 0;
        private static int _lastY = 0;
        private static bool _touchActive = false;
        private static int _f1x = 4200, _f1y = 4000;
        private static int _f2x = 5800, _f2y = 4000;
        private static int _bridgeFrames = 0;
        private static int _bridgeWheelEvents = 0;

        private static void Log(string msg)
        {
            string line = string.Format("[{0:HH:mm:ss.fff}] {1}", DateTime.Now, msg);
            Console.WriteLine(line);
            if (!string.IsNullOrEmpty(_logPath))
            {
                try { File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8); } catch { }
            }
        }

        private static void PrintEnvInfo()
        {
            uint sess;
            Native.ProcessIdToSessionId(Native.GetCurrentProcessId(), out sess);
            Log("OS=" + Environment.OSVersion.VersionString + " Is64Bit=" + Environment.Is64BitProcess + " Session=" + sess);
            Log("StructSizes: POINTER_INFO=" + Marshal.SizeOf(typeof(Native.POINTER_INFO))
                + " POINTER_TOUCH_INFO=" + Marshal.SizeOf(typeof(Native.POINTER_TOUCH_INFO))
                + " POINTER_TYPE_INFO=" + Marshal.SizeOf(typeof(Native.POINTER_TYPE_INFO))
                + " CREATION_PARAMS=" + Marshal.SizeOf(typeof(Native.SYNTHETIC_DEVICE_CREATION_PARAMS))
                + " INPUT=" + Marshal.SizeOf(typeof(Native.INPUT)));
            Log("Exports: CreateSyntheticPointerDevice2=" + Native.HasExport("user32.dll", "CreateSyntheticPointerDevice2")
                + " CreateSyntheticPointerDevice=" + Native.HasExport("user32.dll", "CreateSyntheticPointerDevice")
                + " InjectSyntheticPointerInput=" + Native.HasExport("user32.dll", "InjectSyntheticPointerInput")
                + " DestroySyntheticPointerDevice=" + Native.HasExport("user32.dll", "DestroySyntheticPointerDevice"));
        }

        private static bool InitDevice(bool forceFallbackTouch, bool forceFallbackWheel)
        {
            if (forceFallbackWheel)
            {
                _useFallbackWheel = true;
                Log("Forced fallback: SendInput high-res wheel");
                return true;
            }

            if (!forceFallbackTouch && Native.HasExport("user32.dll", "CreateSyntheticPointerDevice2"))
            {
                Native.SYNTHETIC_DEVICE_CREATION_PARAMS p = new Native.SYNTHETIC_DEVICE_CREATION_PARAMS();
                p.pointerType = Native.PT_TOUCHPAD;
                p.maxCount = 5;
                p.feedbackMode = Native.POINTER_FEEDBACK_NONE;
                p.hMonitor = IntPtr.Zero;
                p.deviceWidth = DEVICE_WIDTH;
                p.deviceHeight = DEVICE_HEIGHT;
                p.options = Native.SDCO_PHYSICAL_SIZE | (_gestureOnly ? Native.SDCO_TOUCHPAD_GESTURE_ONLY : 0u);

                _dev = Native.CreateSyntheticPointerDevice2(ref p);
                int err = Marshal.GetLastWin32Error();
                Log(string.Format("CreateSyntheticPointerDevice2(PT_TOUCHPAD, options=0x{0:X}, {1}x{2}) => handle=0x{3:X} err={4}",
                    p.options, p.deviceWidth, p.deviceHeight, _dev.ToInt64(), err));

                if (_dev != IntPtr.Zero)
                {
                    _useTouchpad = true;
                    return true;
                }

                // Try alternate option if gesture-only failed
                if (_gestureOnly)
                {
                    p.options = Native.SDCO_PHYSICAL_SIZE;
                    _dev = Native.CreateSyntheticPointerDevice2(ref p);
                    err = Marshal.GetLastWin32Error();
                    Log(string.Format("Retry CreateSyntheticPointerDevice2(SDCO_PHYSICAL_SIZE only) => handle=0x{0:X} err={1}", _dev.ToInt64(), err));
                    if (_dev != IntPtr.Zero)
                    {
                        _useTouchpad = true;
                        return true;
                    }
                }
            }
            else if (!forceFallbackTouch)
            {
                Log("CreateSyntheticPointerDevice2 export NOT FOUND in user32.dll");
            }

            if (Native.HasExport("user32.dll", "CreateSyntheticPointerDevice"))
            {
                _dev = Native.CreateSyntheticPointerDevice(Native.PT_TOUCH, 5, Native.POINTER_FEEDBACK_DEFAULT);
                int err = _dev == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
                Log(string.Format("Fallback CreateSyntheticPointerDevice(PT_TOUCH, 5, DEFAULT) => handle=0x{0:X} err={1}", _dev.ToInt64(), err));
                if (_dev != IntPtr.Zero)
                {
                    _useTouchpad = false;
                    return true;
                }
            }

            _useFallbackWheel = true;
            Log("Falling back to high-resolution SendInput MOUSEEVENTF_WHEEL/HWHEEL");
            return true;
        }

        private static Native.POINTER_TYPE_INFO MakeContact(uint id, uint flags, int x, int y, uint frameId, uint tick, ulong qpc)
        {
            uint ptype = _useTouchpad ? Native.PT_TOUCHPAD : Native.PT_TOUCH;
            Native.POINTER_TYPE_INFO pti = new Native.POINTER_TYPE_INFO();
            pti.type = ptype;
            pti.touchInfo.pointerInfo.pointerType = ptype;
            pti.touchInfo.pointerInfo.pointerId = id;
            pti.touchInfo.pointerInfo.frameId = 0;
            pti.touchInfo.pointerInfo.pointerFlags = _useTouchpad ? flags : (flags & ~Native.POINTER_FLAG_PRIMARY);
            pti.touchInfo.pointerInfo.dwTime = 0;
            pti.touchInfo.pointerInfo.PerformanceCount = 0;

            if (_useTouchpad)
            {
                // Clamp within physical bounds
                if (x < 0) x = 0; if (x > (int)DEVICE_WIDTH) x = (int)DEVICE_WIDTH;
                if (y < 0) y = 0; if (y > (int)DEVICE_HEIGHT) y = (int)DEVICE_HEIGHT;
                pti.touchInfo.pointerInfo.ptHimetricLocation.x = x;
                pti.touchInfo.pointerInfo.ptHimetricLocation.y = y;
                pti.touchInfo.pointerInfo.ptHimetricLocationRaw.x = x;
                pti.touchInfo.pointerInfo.ptHimetricLocationRaw.y = y;
                pti.touchInfo.touchFlags = Native.TOUCH_FLAG_NONE;
                pti.touchInfo.touchMask = Native.TOUCH_MASK_CONTACTAREA;
                pti.touchInfo.rcContact.left = x - 20;
                pti.touchInfo.rcContact.top = y - 20;
                pti.touchInfo.rcContact.right = x + 20;
                pti.touchInfo.rcContact.bottom = y + 20;
                pti.touchInfo.rcContactRaw = pti.touchInfo.rcContact;
                pti.touchInfo.orientation = 0;
                pti.touchInfo.pressure = 0;
            }
            else
            {
                pti.touchInfo.pointerInfo.ptPixelLocation.x = x;
                pti.touchInfo.pointerInfo.ptPixelLocation.y = y;
                pti.touchInfo.touchFlags = Native.TOUCH_FLAG_NONE;
                pti.touchInfo.touchMask = Native.TOUCH_MASK_CONTACTAREA | Native.TOUCH_MASK_ORIENTATION | Native.TOUCH_MASK_PRESSURE;
                pti.touchInfo.rcContact.left = x - 2;
                pti.touchInfo.rcContact.top = y - 2;
                pti.touchInfo.rcContact.right = x + 2;
                pti.touchInfo.rcContact.bottom = y + 2;
                pti.touchInfo.orientation = 90;
                pti.touchInfo.pressure = 32000;
            }
            return pti;
        }

        private static bool InjectFrame(Native.POINTER_TYPE_INFO[] contacts, string label, bool verbose)
        {
            bool ok = Native.InjectSyntheticPointerInput(_dev, contacts, (uint)contacts.Length);
            int err = ok ? 0 : Marshal.GetLastWin32Error();
            if (verbose || !ok)
            {
                Log(string.Format("InjectFrame[{0}] count={1} ok={2} err={3}", label, contacts.Length, ok, err));
            }
            return ok;
        }

        private static bool SendWheel(int deltaY, int deltaX)
        {
            int size = Marshal.SizeOf(typeof(Native.INPUT));
            bool ok = true;
            if (deltaY != 0)
            {
                Native.INPUT[] inp = new Native.INPUT[1];
                inp[0].type = Native.INPUT_MOUSE;
                inp[0].u.mi.dwFlags = Native.MOUSEEVENTF_WHEEL;
                inp[0].u.mi.mouseData = unchecked((uint)deltaY);
                uint sent = Native.SendInput(1, inp, size);
                if (sent != 1) ok = false;
            }
            if (deltaX != 0)
            {
                Native.INPUT[] inp = new Native.INPUT[1];
                inp[0].type = Native.INPUT_MOUSE;
                inp[0].u.mi.dwFlags = Native.MOUSEEVENTF_HWHEEL;
                inp[0].u.mi.mouseData = unchecked((uint)deltaX);
                uint sent = Native.SendInput(1, inp, size);
                if (sent != 1) ok = false;
            }
            return ok;
        }

        private static void DoScroll(int steps, int stepDy)
        {
            Log(string.Format("Gesture SCROLL: steps={0} stepDy={1} mode={2}", steps, stepDy,
                _useFallbackWheel ? "SendInputWheel" : (_useTouchpad ? "PT_TOUCHPAD" : "PT_TOUCH")));

            if (_useFallbackWheel)
            {
                int okCount = 0;
                for (int i = 0; i < steps; i++)
                {
                    if (SendWheel(-30, 0)) okCount++;
                    Thread.Sleep(16);
                }
                // Inertia tail
                int[] inertia = new int[] { -22, -16, -12, -8, -6, -4, -2, -1 };
                foreach (int d in inertia)
                {
                    if (SendWheel(d, 0)) okCount++;
                    Thread.Sleep(16);
                }
                Log("SCROLL fallback wheel sent=" + okCount);
                return;
            }

            int cx = _useTouchpad ? 5000 : 400;
            int cy = _useTouchpad ? 5500 : 500;
            int sep = _useTouchpad ? 1200 : 80;
            int dy = _useTouchpad ? stepDy : -10;
            int okFrames = 0, failFrames = 0;

            long qpc;
            Native.QueryPerformanceCounter(out qpc);
            uint tick = Native.GetTickCount();
            uint fid = _frameId++;

            uint downFlags = Native.POINTER_FLAG_DOWN | Native.POINTER_FLAG_INRANGE | Native.POINTER_FLAG_INCONTACT | Native.POINTER_FLAG_CONFIDENCE;
            uint updFlags = Native.POINTER_FLAG_UPDATE | Native.POINTER_FLAG_INRANGE | Native.POINTER_FLAG_INCONTACT | Native.POINTER_FLAG_CONFIDENCE;
            uint upFlags = Native.POINTER_FLAG_UP | Native.POINTER_FLAG_CONFIDENCE;

            var c = new Native.POINTER_TYPE_INFO[] {
                MakeContact(0, downFlags | Native.POINTER_FLAG_PRIMARY, cx - sep / 2, cy, fid, tick, (ulong)qpc),
                MakeContact(1, downFlags, cx + sep / 2, cy, fid, tick, (ulong)qpc)
            };
            if (InjectFrame(c, "scroll-down", true)) okFrames++; else failFrames++;
            Thread.Sleep(12);

            for (int i = 1; i <= steps; i++)
            {
                cy += dy;
                Native.QueryPerformanceCounter(out qpc);
                tick = Native.GetTickCount();
                fid = _frameId++;
                c[0] = MakeContact(0, updFlags | Native.POINTER_FLAG_PRIMARY, cx - sep / 2, cy, fid, tick, (ulong)qpc);
                c[1] = MakeContact(1, updFlags, cx + sep / 2, cy, fid, tick, (ulong)qpc);
                if (InjectFrame(c, "scroll-upd-" + i, i == 1 || i == steps)) okFrames++; else failFrames++;
                Thread.Sleep(12);
            }

            Native.QueryPerformanceCounter(out qpc);
            tick = Native.GetTickCount();
            fid = _frameId++;
            c[0] = MakeContact(0, upFlags | Native.POINTER_FLAG_PRIMARY, cx - sep / 2, cy, fid, tick, (ulong)qpc);
            c[1] = MakeContact(1, upFlags, cx + sep / 2, cy, fid, tick, (ulong)qpc);
            if (InjectFrame(c, "scroll-up", true)) okFrames++; else failFrames++;

            Log(string.Format("SCROLL done: okFrames={0} failFrames={1}", okFrames, failFrames));
        }

        private static void DoPinch(int steps)
        {
            Log(string.Format("Gesture PINCH: steps={0} mode={1}", steps,
                _useFallbackWheel ? "SendInputWheel(unsupported)" : (_useTouchpad ? "PT_TOUCHPAD" : "PT_TOUCH")));
            if (_useFallbackWheel)
            {
                Log("PINCH skipped in wheel-only fallback mode.");
                return;
            }

            int cx = _useTouchpad ? 5000 : 400;
            int cy = _useTouchpad ? 4000 : 400;
            int startHalf = _useTouchpad ? 700 : 40;
            int deltaHalf = _useTouchpad ? 120 : 8;
            int okFrames = 0, failFrames = 0;

            uint downFlags = Native.POINTER_FLAG_DOWN | Native.POINTER_FLAG_INRANGE | Native.POINTER_FLAG_INCONTACT | Native.POINTER_FLAG_CONFIDENCE;
            uint updFlags = Native.POINTER_FLAG_UPDATE | Native.POINTER_FLAG_INRANGE | Native.POINTER_FLAG_INCONTACT | Native.POINTER_FLAG_CONFIDENCE;
            uint upFlags = Native.POINTER_FLAG_UP | Native.POINTER_FLAG_CONFIDENCE;

            long qpc; Native.QueryPerformanceCounter(out qpc);
            uint tick = Native.GetTickCount(); uint fid = _frameId++;
            var c = new Native.POINTER_TYPE_INFO[] {
                MakeContact(0, downFlags | Native.POINTER_FLAG_PRIMARY, cx - startHalf, cy, fid, tick, (ulong)qpc),
                MakeContact(1, downFlags, cx + startHalf, cy, fid, tick, (ulong)qpc)
            };
            if (InjectFrame(c, "pinch-down", true)) okFrames++; else failFrames++;
            Thread.Sleep(12);

            for (int i = 1; i <= steps; i++)
            {
                int h = startHalf + i * deltaHalf;
                Native.QueryPerformanceCounter(out qpc); tick = Native.GetTickCount(); fid = _frameId++;
                c[0] = MakeContact(0, updFlags | Native.POINTER_FLAG_PRIMARY, cx - h, cy, fid, tick, (ulong)qpc);
                c[1] = MakeContact(1, updFlags, cx + h, cy, fid, tick, (ulong)qpc);
                if (InjectFrame(c, "pinch-upd-" + i, i == 1 || i == steps)) okFrames++; else failFrames++;
                Thread.Sleep(12);
            }

            int endHalf = startHalf + steps * deltaHalf;
            Native.QueryPerformanceCounter(out qpc); tick = Native.GetTickCount(); fid = _frameId++;
            c[0] = MakeContact(0, upFlags | Native.POINTER_FLAG_PRIMARY, cx - endHalf, cy, fid, tick, (ulong)qpc);
            c[1] = MakeContact(1, upFlags, cx + endHalf, cy, fid, tick, (ulong)qpc);
            if (InjectFrame(c, "pinch-up", true)) okFrames++; else failFrames++;

            Log(string.Format("PINCH done: okFrames={0} failFrames={1}", okFrames, failFrames));
        }

        private static void DoTaskView(int steps)
        {
            Log(string.Format("Gesture TASKVIEW (3-finger swipe up): steps={0} mode={1}", steps,
                _useFallbackWheel ? "SendInputWheel(unsupported)" : (_useTouchpad ? "PT_TOUCHPAD" : "PT_TOUCH")));
            if (_useFallbackWheel)
            {
                Log("TASKVIEW skipped in wheel-only fallback mode.");
                return;
            }

            int cx = _useTouchpad ? 5000 : 400;
            int cy = _useTouchpad ? 6000 : 600;
            int sep = _useTouchpad ? 1200 : 80;
            int dy = _useTouchpad ? -180 : -12;
            int okFrames = 0, failFrames = 0;

            uint downFlags = Native.POINTER_FLAG_DOWN | Native.POINTER_FLAG_INRANGE | Native.POINTER_FLAG_INCONTACT | Native.POINTER_FLAG_CONFIDENCE;
            uint updFlags = Native.POINTER_FLAG_UPDATE | Native.POINTER_FLAG_INRANGE | Native.POINTER_FLAG_INCONTACT | Native.POINTER_FLAG_CONFIDENCE;
            uint upFlags = Native.POINTER_FLAG_UP | Native.POINTER_FLAG_CONFIDENCE;

            long qpc; Native.QueryPerformanceCounter(out qpc);
            uint tick = Native.GetTickCount(); uint fid = _frameId++;
            var c = new Native.POINTER_TYPE_INFO[] {
                MakeContact(0, downFlags | Native.POINTER_FLAG_PRIMARY, cx - sep, cy, fid, tick, (ulong)qpc),
                MakeContact(1, downFlags, cx, cy, fid, tick, (ulong)qpc),
                MakeContact(2, downFlags, cx + sep, cy, fid, tick, (ulong)qpc)
            };
            if (InjectFrame(c, "taskview-down", true)) okFrames++; else failFrames++;
            Thread.Sleep(12);

            for (int i = 1; i <= steps; i++)
            {
                cy += dy;
                Native.QueryPerformanceCounter(out qpc); tick = Native.GetTickCount(); fid = _frameId++;
                c[0] = MakeContact(0, updFlags | Native.POINTER_FLAG_PRIMARY, cx - sep, cy, fid, tick, (ulong)qpc);
                c[1] = MakeContact(1, updFlags, cx, cy, fid, tick, (ulong)qpc);
                c[2] = MakeContact(2, updFlags, cx + sep, cy, fid, tick, (ulong)qpc);
                if (InjectFrame(c, "taskview-upd-" + i, i == 1 || i == steps)) okFrames++; else failFrames++;
                Thread.Sleep(12);
            }

            Native.QueryPerformanceCounter(out qpc); tick = Native.GetTickCount(); fid = _frameId++;
            c[0] = MakeContact(0, upFlags | Native.POINTER_FLAG_PRIMARY, cx - sep, cy, fid, tick, (ulong)qpc);
            c[1] = MakeContact(1, upFlags, cx, cy, fid, tick, (ulong)qpc);
            c[2] = MakeContact(2, upFlags, cx + sep, cy, fid, tick, (ulong)qpc);
            if (InjectFrame(c, "taskview-up", true)) okFrames++; else failFrames++;

            Log(string.Format("TASKVIEW done: okFrames={0} failFrames={1}", okFrames, failFrames));
        }

        private static void BridgeStartTouch()
        {
            if (_useFallbackWheel) { _touchActive = true; return; }
            _f1x = _useTouchpad ? 4200 : 360;
            _f1y = _useTouchpad ? 4000 : 400;
            _f2x = _useTouchpad ? 5800 : 440;
            _f2y = _useTouchpad ? 4000 : 400;
            long qpc; Native.QueryPerformanceCounter(out qpc);
            uint tick = Native.GetTickCount(); uint fid = _frameId++;
            uint downFlags = Native.POINTER_FLAG_DOWN | Native.POINTER_FLAG_INRANGE | Native.POINTER_FLAG_INCONTACT | Native.POINTER_FLAG_CONFIDENCE;
            var c = new Native.POINTER_TYPE_INFO[] {
                MakeContact(0, downFlags | Native.POINTER_FLAG_PRIMARY, _f1x, _f1y, fid, tick, (ulong)qpc),
                MakeContact(1, downFlags, _f2x, _f2y, fid, tick, (ulong)qpc)
            };
            InjectFrame(c, "bridge-down", true);
            _touchActive = true;
            _bridgeFrames++;
        }

        private static void BridgeMoveTouch(int dx, int dy)
        {
            if (!_touchActive) return;
            if (_useFallbackWheel)
            {
                SendWheel(dy * 4, -dx * 4);
                _bridgeWheelEvents++;
                return;
            }
            int scale = _useTouchpad ? 12 : 2;
            _f1x += dx * scale; _f1y += dy * scale;
            _f2x += dx * scale; _f2y += dy * scale;
            // Re-anchor smoothly if approaching touchpad edge
            if (_useTouchpad && (_f1y < 800 || _f1y > 7200 || _f1x < 800 || _f2x > 9200))
            {
                BridgeEndTouch();
                BridgeStartTouch();
                return;
            }
            long qpc; Native.QueryPerformanceCounter(out qpc);
            uint tick = Native.GetTickCount(); uint fid = _frameId++;
            uint updFlags = Native.POINTER_FLAG_UPDATE | Native.POINTER_FLAG_INRANGE | Native.POINTER_FLAG_INCONTACT | Native.POINTER_FLAG_CONFIDENCE;
            var c = new Native.POINTER_TYPE_INFO[] {
                MakeContact(0, updFlags | Native.POINTER_FLAG_PRIMARY, _f1x, _f1y, fid, tick, (ulong)qpc),
                MakeContact(1, updFlags, _f2x, _f2y, fid, tick, (ulong)qpc)
            };
            InjectFrame(c, "bridge-upd", _bridgeFrames < 3);
            _bridgeFrames++;
        }

        private static void BridgeEndTouch()
        {
            if (!_touchActive) return;
            _touchActive = false;
            if (_useFallbackWheel) return;
            long qpc; Native.QueryPerformanceCounter(out qpc);
            uint tick = Native.GetTickCount(); uint fid = _frameId++;
            uint upFlags = Native.POINTER_FLAG_UP | Native.POINTER_FLAG_CONFIDENCE;
            var c = new Native.POINTER_TYPE_INFO[] {
                MakeContact(0, upFlags | Native.POINTER_FLAG_PRIMARY, _f1x, _f1y, fid, tick, (ulong)qpc),
                MakeContact(1, upFlags, _f2x, _f2y, fid, tick, (ulong)qpc)
            };
            InjectFrame(c, "bridge-up", true);
            _bridgeFrames++;
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var info = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                bool isInjected = (info.flags & (Native.LLMHF_INJECTED | Native.LLMHF_LOWER_IL_INJECTED)) != 0;
                if (!isInjected || _acceptInjected)
                {
                    int msg = wParam.ToInt32();
                    if (msg == Native.WM_MBUTTONDOWN)
                    {
                        _middleDown = true;
                        _lastX = info.pt.x;
                        _lastY = info.pt.y;
                        Log(string.Format("Bridge: MBUTTONDOWN at ({0},{1}) injected={2}", info.pt.x, info.pt.y, isInjected));
                        BridgeStartTouch();
                        return new IntPtr(1);
                    }
                    if (msg == Native.WM_MOUSEMOVE && _middleDown)
                    {
                        int dx = info.pt.x - _lastX;
                        int dy = info.pt.y - _lastY;
                        _lastX = info.pt.x;
                        _lastY = info.pt.y;
                        if (dx != 0 || dy != 0)
                        {
                            BridgeMoveTouch(dx, dy);
                        }
                        return new IntPtr(1);
                    }
                    if (msg == Native.WM_MBUTTONUP && _middleDown)
                    {
                        _middleDown = false;
                        Log(string.Format("Bridge: MBUTTONUP totalFrames={0} totalWheel={1}", _bridgeFrames, _bridgeWheelEvents));
                        BridgeEndTouch();
                        return new IntPtr(1);
                    }
                }
            }
            return Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        private static void RunBridge(int durationSec)
        {
            _hookProc = HookCallback;
            IntPtr hMod = Native.GetModuleHandle(null);
            _hookHandle = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _hookProc, hMod, 0);
            int err = Marshal.GetLastWin32Error();
            Log(string.Format("Bridge WH_MOUSE_LL installed handle=0x{0:X} err={1} acceptInjected={2} durationSec={3}",
                _hookHandle.ToInt64(), err, _acceptInjected, durationSec));
            if (_hookHandle == IntPtr.Zero) return;

            Timer stopTimer = null;
            if (durationSec > 0)
            {
                stopTimer = new Timer(_ =>
                {
                    Log("Bridge timer expired; exiting message loop.");
                    Environment.Exit(0);
                }, null, durationSec * 1000, Timeout.Infinite);
            }

            Native.MSG msg;
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                Native.TranslateMessage(ref msg);
                Native.DispatchMessage(ref msg);
            }

            if (stopTimer != null) stopTimer.Dispose();
            Native.UnhookWindowsHookEx(_hookHandle);
        }

        private static void RunSelfTestDrag(int cx, int cy)
        {
            Log(string.Format("Self-test synthetic middle-drag starting at ({0},{1})", cx, cy));
            Native.SetCursorPos(cx, cy);
            Thread.Sleep(50);
            int size = Marshal.SizeOf(typeof(Native.INPUT));
            Native.INPUT[] down = new Native.INPUT[1];
            down[0].type = Native.INPUT_MOUSE;
            down[0].u.mi.dwFlags = Native.MOUSEEVENTF_MIDDLEDOWN;
            Native.SendInput(1, down, size);
            Thread.Sleep(60);

            for (int i = 0; i < 15; i++)
            {
                Native.INPUT[] mv = new Native.INPUT[1];
                mv[0].type = Native.INPUT_MOUSE;
                mv[0].u.mi.dx = 0;
                mv[0].u.mi.dy = -8;
                mv[0].u.mi.dwFlags = Native.MOUSEEVENTF_MOVE;
                Native.SendInput(1, mv, size);
                Thread.Sleep(25);
            }

            Native.INPUT[] up = new Native.INPUT[1];
            up[0].type = Native.INPUT_MOUSE;
            up[0].u.mi.dwFlags = Native.MOUSEEVENTF_MIDDLEUP;
            Native.SendInput(1, up, size);
            Log("Self-test synthetic middle-drag finished.");
        }

        public static int Main(string[] args)
        {
            bool doScroll = false, doPinch = false, doTaskView = false, doBridge = false, doDrag = false;
            bool forceTouch = false, forceWheel = false, infoOnly = false;
            int bridgeSec = 15;
            int targetX = -1, targetY = -1;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--info") infoOnly = true;
                else if (a == "--scroll") doScroll = true;
                else if (a == "--pinch") doPinch = true;
                else if (a == "--taskview") doTaskView = true;
                else if (a == "--bridge") doBridge = true;
                else if (a == "--drag-test") doDrag = true;
                else if (a == "--accept-injected") _acceptInjected = true;
                else if (a == "--gesture-only") _gestureOnly = true;
                else if (a == "--fallback-touch") forceTouch = true;
                else if (a == "--fallback-wheel") forceWheel = true;
                else if (a == "--duration" && i + 1 < args.Length) bridgeSec = int.Parse(args[++i]);
                else if (a == "--log" && i + 1 < args.Length) _logPath = args[++i];
                else if (a == "--xy" && i + 2 < args.Length) { targetX = int.Parse(args[++i]); targetY = int.Parse(args[++i]); }
            }

            PrintEnvInfo();

            if (doDrag)
            {
                if (targetX < 0 || targetY < 0)
                {
                    targetX = Native.GetSystemMetrics(0) / 2;
                    targetY = Native.GetSystemMetrics(1) / 2;
                }
                RunSelfTestDrag(targetX, targetY);
                return 0;
            }

            if (infoOnly) return 0;

            if (targetX >= 0 && targetY >= 0)
            {
                Native.SetCursorPos(targetX, targetY);
                IntPtr hw = Native.WindowFromPoint(new Native.POINT { x = targetX, y = targetY });
                Log(string.Format("Positioned cursor at ({0},{1}) hwndUnderCursor=0x{2:X}", targetX, targetY, hw.ToInt64()));
                Thread.Sleep(100);
            }

            InitDevice(forceTouch, forceWheel);

            try
            {
                if (doScroll) DoScroll(20, -140);
                if (doPinch) DoPinch(16);
                if (doTaskView) DoTaskView(16);
                if (doBridge) RunBridge(bridgeSec);
            }
            finally
            {
                if (_dev != IntPtr.Zero)
                {
                    Native.DestroySyntheticPointerDevice(_dev);
                    Log("Destroyed synthetic pointer device.");
                }
            }
            return 0;
        }
    }
}
