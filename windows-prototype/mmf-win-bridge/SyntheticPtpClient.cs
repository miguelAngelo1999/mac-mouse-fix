using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MmfWinBridge
{
    /// <summary>
    /// Zero-driver Precision Touchpad transport using Windows 11 24H2+/25H2+
    /// CreateSyntheticPointerDevice2(PT_TOUCHPAD) + InjectSyntheticPointerInput
    /// + InjectTouchpadAction(TA_INERTIA_STOP).
    ///
    /// Pure C# 5.0 compatible, LLP64 x64/ARM64 exact struct sizes:
    ///   SYNTHETIC_DEVICE_CREATION_PARAMS = 40 bytes
    ///   POINTER_INFO                     = 96 bytes
    ///   POINTER_TOUCH_INFO               = 144 bytes
    ///   POINTER_TYPE_INFO                = 152 bytes
    /// </summary>
    public sealed class SyntheticPtpClient : IPtpTransport
    {
        public string BackendName { get { return "SyntheticTouchpad"; } }

        private const uint PT_TOUCHPAD = 5;
        private const uint POINTER_FEEDBACK_NONE = 3;
        private const uint SDCO_PHYSICAL_SIZE = 0x1;
        private const uint SDCO_TOUCHPAD_GESTURE_ONLY = 0x2;
        private const uint DEVICE_WIDTH_HIMETRIC = 200000;
        private const uint DEVICE_HEIGHT_HIMETRIC = 200000;
        private const int MaxContacts = 5;
        private const uint TA_INERTIA_STOP = 9;
        private const int OrdinalCreateSyntheticPointerDevice2 = 2690;

        private const int ERROR_ACCESS_DENIED = 5;
        private const int ERROR_NOT_READY = 21;
        private const int ERROR_PROC_NOT_FOUND = 127;

        private const uint POINTER_FLAG_INRANGE = 0x00000002;
        private const uint POINTER_FLAG_INCONTACT = 0x00000004;
        private const uint POINTER_FLAG_CONFIDENCE = 0x00004000;
        private const uint POINTER_FLAG_DOWN = 0x00010000;
        private const uint POINTER_FLAG_UPDATE = 0x00020000;
        private const uint POINTER_FLAG_UP = 0x00040000;

        private const double LogicalToHimetricX = (double)DEVICE_WIDTH_HIMETRIC / (double)VhfPtpClient.MaxX;
        private const double LogicalToHimetricY = (double)DEVICE_HEIGHT_HIMETRIC / (double)VhfPtpClient.MaxY;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYNTHETIC_DEVICE_CREATION_PARAMS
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
        private struct POINTER_INFO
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
        private struct POINTER_TOUCH_INFO
        {
            public POINTER_INFO pointerInfo;
            public uint touchFlags;
            public uint touchMask;
            public RECT rcContact;
            public RECT rcContactRaw;
            public uint orientation;
            public uint pressure;
        }

        [StructLayout(LayoutKind.Explicit, Size = 152)]
        private struct POINTER_TYPE_INFO
        {
            [FieldOffset(0)]
            public uint type;
            [FieldOffset(8)]
            public POINTER_TOUCH_INFO touchInfo;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr CreateSyntheticPointerDevice2Delegate(ref SYNTHETIC_DEVICE_CREATION_PARAMS creationParams);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate bool InjectTouchpadActionDelegate(IntPtr device, uint action);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetProcAddress", ExactSpelling = true)]
        private static extern IntPtr GetProcAddressByOrdinal(IntPtr hModule, IntPtr lpOrdinal);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool InjectSyntheticPointerInput(
            IntPtr device,
            [In] POINTER_TYPE_INFO[] pointerInfo,
            uint count);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern void DestroySyntheticPointerDevice(IntPtr device);

        private readonly bool _gestureOnly;
        private readonly object _ioLock = new object();
        private readonly object _sessionLock = new object();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private IntPtr _handle = IntPtr.Zero;
        private uint _usedOptions;
        private InjectTouchpadActionDelegate _injectAction;

        private readonly bool[] _active = new bool[MaxContacts];
        private readonly int[] _lastX = new int[MaxContacts];
        private readonly int[] _lastY = new int[MaxContacts];
        private readonly POINTER_TYPE_INFO[] _sendBuf = new POINTER_TYPE_INFO[MaxContacts];

        private long _gestureBaseTicks;
        private long _fixedScanTime = -1;
        private long _submittedReports;
        private long _failedReports;
        private long _notReadyCount;
        private long _accessDeniedCount;
        private int _lastError;

        public object SessionLock { get { return _sessionLock; } }

        public bool IsConnected
        {
            get
            {
                lock (_ioLock)
                {
                    return _handle != IntPtr.Zero;
                }
            }
        }

        public uint UsedOptions
        {
            get
            {
                lock (_ioLock)
                {
                    return _usedOptions;
                }
            }
        }

        public long NotReadyCount
        {
            get { return Interlocked.Read(ref _notReadyCount); }
        }

        public long AccessDeniedCount
        {
            get { return Interlocked.Read(ref _accessDeniedCount); }
        }

        public int LastError
        {
            get
            {
                lock (_ioLock)
                {
                    return _lastError;
                }
            }
        }

        public int ActiveContactCount
        {
            get
            {
                lock (_ioLock)
                {
                    int n = 0;
                    for (int i = 0; i < MaxContacts; i++)
                    {
                        if (_active[i]) n++;
                    }
                    return n;
                }
            }
        }

        public SyntheticPtpClient(bool gestureOnly)
        {
            _gestureOnly = gestureOnly;
        }

        public SyntheticPtpClient() : this(true)
        {
        }

        private static IntPtr GetUser32Handle()
        {
            IntPtr h = GetModuleHandle("user32.dll");
            if (h == IntPtr.Zero) h = LoadLibrary("user32.dll");
            return h;
        }

        private static CreateSyntheticPointerDevice2Delegate ResolveCreate2(out int err)
        {
            err = 0;
            IntPtr hUser32 = GetUser32Handle();
            if (hUser32 == IntPtr.Zero)
            {
                err = Marshal.GetLastWin32Error();
                if (err == 0) err = ERROR_PROC_NOT_FOUND;
                return null;
            }
            IntPtr proc = GetProcAddress(hUser32, "CreateSyntheticPointerDevice2");
            if (proc == IntPtr.Zero)
            {
                proc = GetProcAddressByOrdinal(hUser32, new IntPtr(OrdinalCreateSyntheticPointerDevice2));
            }
            if (proc == IntPtr.Zero)
            {
                err = Marshal.GetLastWin32Error();
                if (err == 0) err = ERROR_PROC_NOT_FOUND;
                return null;
            }
            return (CreateSyntheticPointerDevice2Delegate)Marshal.GetDelegateForFunctionPointer(
                proc, typeof(CreateSyntheticPointerDevice2Delegate));
        }

        private static InjectTouchpadActionDelegate ResolveInjectAction()
        {
            IntPtr hUser32 = GetUser32Handle();
            if (hUser32 == IntPtr.Zero) return null;
            IntPtr proc = GetProcAddress(hUser32, "InjectTouchpadAction");
            if (proc == IntPtr.Zero) return null;
            return (InjectTouchpadActionDelegate)Marshal.GetDelegateForFunctionPointer(
                proc, typeof(InjectTouchpadActionDelegate));
        }

        private static SYNTHETIC_DEVICE_CREATION_PARAMS MakeParams(uint options)
        {
            SYNTHETIC_DEVICE_CREATION_PARAMS p = new SYNTHETIC_DEVICE_CREATION_PARAMS();
            p.pointerType = PT_TOUCHPAD;
            p.maxCount = MaxContacts;
            p.feedbackMode = POINTER_FEEDBACK_NONE;
            p.hMonitor = IntPtr.Zero;
            p.deviceWidth = DEVICE_WIDTH_HIMETRIC;
            p.deviceHeight = DEVICE_HEIGHT_HIMETRIC;
            p.options = options;
            return p;
        }

        public static bool IsSupportedOnCurrentOs(out int probeError)
        {
            probeError = 0;
            try
            {
                CreateSyntheticPointerDevice2Delegate create2 = ResolveCreate2(out probeError);
                if (create2 == null) return false;

                uint opts = SDCO_PHYSICAL_SIZE | SDCO_TOUCHPAD_GESTURE_ONLY;
                SYNTHETIC_DEVICE_CREATION_PARAMS p = MakeParams(opts);
                IntPtr h = create2(ref p);
                if (h == IntPtr.Zero)
                {
                    p = MakeParams(SDCO_PHYSICAL_SIZE);
                    h = create2(ref p);
                }
                if (h == IntPtr.Zero)
                {
                    probeError = Marshal.GetLastWin32Error();
                    return false;
                }
                DestroySyntheticPointerDevice(h);
                probeError = 0;
                return true;
            }
            catch (EntryPointNotFoundException)
            {
                probeError = ERROR_PROC_NOT_FOUND;
                return false;
            }
            catch (Exception)
            {
                probeError = Marshal.GetLastWin32Error();
                if (probeError == 0) probeError = -1;
                return false;
            }
        }

        public bool TryOpen(out int lastError)
        {
            lock (_ioLock)
            {
                if (_handle != IntPtr.Zero)
                {
                    lastError = 0;
                    return true;
                }

                CreateSyntheticPointerDevice2Delegate create2 = ResolveCreate2(out lastError);
                if (create2 == null) return false;

                _injectAction = ResolveInjectAction();

                uint primaryOptions = _gestureOnly
                    ? (SDCO_PHYSICAL_SIZE | SDCO_TOUCHPAD_GESTURE_ONLY)
                    : SDCO_PHYSICAL_SIZE;
                SYNTHETIC_DEVICE_CREATION_PARAMS p = MakeParams(primaryOptions);
                IntPtr h = create2(ref p);
                uint used = primaryOptions;

                if (h == IntPtr.Zero && _gestureOnly)
                {
                    p = MakeParams(SDCO_PHYSICAL_SIZE);
                    h = create2(ref p);
                    used = SDCO_PHYSICAL_SIZE;
                }

                if (h == IntPtr.Zero)
                {
                    lastError = Marshal.GetLastWin32Error();
                    _lastError = lastError;
                    return false;
                }

                _handle = h;
                _usedOptions = used;
                for (int i = 0; i < MaxContacts; i++)
                {
                    _active[i] = false;
                    _lastX[i] = 0;
                    _lastY[i] = 0;
                }
                _lastError = 0;
                lastError = 0;
                return true;
            }
        }

        public bool TryGetState(out MmfPtpDriverState state, out int lastError)
        {
            lock (_ioLock)
            {
                state = new MmfPtpDriverState();
                if (_handle == IntPtr.Zero)
                {
                    lastError = 6; // ERROR_INVALID_HANDLE
                    return false;
                }
                state.InputMode = 0x03;
                state.SelectiveReporting = 0x03;
                state.SubmittedReports = (uint)Interlocked.Read(ref _submittedReports);
                state.FailedReports = (uint)Interlocked.Read(ref _failedReports);
                lastError = 0;
                return true;
            }
        }

        public void BeginGesture()
        {
            lock (_ioLock)
            {
                _gestureBaseTicks = _clock.ElapsedTicks;
                _fixedScanTime = -1;
            }
        }

        public void BeginGestureFixed()
        {
            lock (_ioLock)
            {
                _gestureBaseTicks = _clock.ElapsedTicks;
                _fixedScanTime = 0;
            }
        }

        public void AdvanceScanTime(long units100us)
        {
            lock (_ioLock)
            {
                if (_fixedScanTime >= 0) _fixedScanTime += units100us;
            }
        }

        public void AdvanceScanTimeExact(long units100us)
        {
            lock (_ioLock)
            {
                if (_fixedScanTime < 0) _fixedScanTime = 0;
                if (units100us < 1) units100us = 1;
                _fixedScanTime += units100us;
            }
        }

        private ushort GestureScanTimeLocked()
        {
            long units;
            if (_fixedScanTime >= 0)
            {
                units = _fixedScanTime;
            }
            else
            {
                long deltaTicks = _clock.ElapsedTicks - _gestureBaseTicks;
                units = deltaTicks * 10000L / Stopwatch.Frequency;
            }
            return unchecked((ushort)units);
        }

        public ushort CurrentScanTime
        {
            get
            {
                lock (_ioLock)
                {
                    return GestureScanTimeLocked();
                }
            }
        }

        private static int ToHimetricX(int logical)
        {
            if (logical <= 0) return 0;
            if (logical >= VhfPtpClient.MaxX) return (int)DEVICE_WIDTH_HIMETRIC;
            int v = (int)Math.Round(logical * LogicalToHimetricX);
            if (v < 0) return 0;
            if (v > (int)DEVICE_WIDTH_HIMETRIC) return (int)DEVICE_WIDTH_HIMETRIC;
            return v;
        }

        private static int ToHimetricY(ushort hidY)
        {
            if (hidY == 0) return 0;
            if (hidY >= VhfPtpClient.MaxY) return (int)DEVICE_HEIGHT_HIMETRIC;
            int v = (int)Math.Round(hidY * LogicalToHimetricY);
            if (v < 0) return 0;
            if (v > (int)DEVICE_HEIGHT_HIMETRIC) return (int)DEVICE_HEIGHT_HIMETRIC;
            return v;
        }

        private static POINTER_TYPE_INFO BuildContact(uint pointerId, uint flags, int himetricX, int himetricY)
        {
            // Keep POINTER_INFO deliberately minimal: setting NEW/PRIMARY/frameId/
            // dwTime/PerformanceCount/historyCount/rcContact together causes err=87
            // on multi-frame drags on Win11 24H2+/25H2+.
            POINTER_TYPE_INFO pti = new POINTER_TYPE_INFO();
            pti.type = PT_TOUCHPAD;
            pti.touchInfo.pointerInfo.pointerType = PT_TOUCHPAD;
            pti.touchInfo.pointerInfo.pointerId = pointerId;
            pti.touchInfo.pointerInfo.pointerFlags = flags;
            pti.touchInfo.pointerInfo.ptHimetricLocation.X = himetricX;
            pti.touchInfo.pointerInfo.ptHimetricLocation.Y = himetricY;
            pti.touchInfo.pointerInfo.ptHimetricLocationRaw.X = himetricX;
            pti.touchInfo.pointerInfo.ptHimetricLocationRaw.Y = himetricY;
            return pti;
        }

        public bool SubmitFrame(MmfPtpContact[] contacts, int count, byte buttons, out int lastError)
        {
            // buttons is unused on synthetic minimal POINTER_INFO frames.
            if (buttons != 0)
            {
                // Intentionally ignored for PT_TOUCHPAD minimal pointer injection.
            }

            lock (_ioLock)
            {
                if (_handle == IntPtr.Zero)
                {
                    lastError = 6; // ERROR_INVALID_HANDLE
                    return false;
                }

                int n = (contacts == null || count <= 0) ? 0 : Math.Min(count, contacts.Length);
                bool[] seen = new bool[MaxContacts];
                bool[] nextActive = new bool[MaxContacts];
                int[] nextX = new int[MaxContacts];
                int[] nextY = new int[MaxContacts];

                for (int i = 0; i < MaxContacts; i++)
                {
                    nextActive[i] = _active[i];
                    nextX[i] = _lastX[i];
                    nextY[i] = _lastY[i];
                }

                int outCount = 0;
                for (int i = 0; i < n; i++)
                {
                    MmfPtpContact c = contacts[i];
                    int id = c.ContactId;
                    if (id < 0 || id >= MaxContacts) continue;
                    if (seen[id]) continue;
                    seen[id] = true;

                    bool tip = (c.Flags & VhfPtpClient.FlagTipSwitch) != 0;
                    bool conf = (c.Flags & VhfPtpClient.FlagConfidence) != 0;
                    int hx = ToHimetricX(c.X);
                    int hy = ToHimetricY(c.Y);

                    if (tip)
                    {
                        uint flags = POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT;
                        if (conf) flags |= POINTER_FLAG_CONFIDENCE;
                        if (!_active[id])
                        {
                            flags |= POINTER_FLAG_DOWN;
                        }
                        else
                        {
                            flags |= POINTER_FLAG_UPDATE;
                        }
                        nextActive[id] = true;
                        nextX[id] = hx;
                        nextY[id] = hy;
                        _sendBuf[outCount++] = BuildContact((uint)id, flags, hx, hy);
                    }
                    else if (_active[id])
                    {
                        uint flags = POINTER_FLAG_UP | (conf ? POINTER_FLAG_CONFIDENCE : 0u);
                        nextActive[id] = false;
                        nextX[id] = hx;
                        nextY[id] = hy;
                        _sendBuf[outCount++] = BuildContact((uint)id, flags, hx, hy);
                    }
                }

                // Release any contact that was active but omitted from this frame.
                for (int id = 0; id < MaxContacts; id++)
                {
                    if (_active[id] && !seen[id])
                    {
                        uint flags = POINTER_FLAG_UP | POINTER_FLAG_CONFIDENCE;
                        nextActive[id] = false;
                        _sendBuf[outCount++] = BuildContact((uint)id, flags, _lastX[id], _lastY[id]);
                    }
                }

                // Idle frame with no active contacts: cleanly absorb.
                if (outCount == 0)
                {
                    _lastError = 0;
                    lastError = 0;
                    return true;
                }

                bool hasUp = false;
                bool hasDown = false;
                for (int i = 0; i < outCount; i++)
                {
                    uint f = _sendBuf[i].touchInfo.pointerInfo.pointerFlags;
                    if ((f & POINTER_FLAG_UP) != 0) hasUp = true;
                    if ((f & POINTER_FLAG_DOWN) != 0) hasDown = true;
                }
                int maxRetries = hasUp ? 4 : (hasDown ? 2 : 1);

                bool ok = false;
                int err = 0;
                for (int attempt = 0; attempt <= maxRetries; attempt++)
                {
                    ok = InjectSyntheticPointerInput(_handle, _sendBuf, (uint)outCount);
                    if (ok)
                    {
                        err = 0;
                        break;
                    }
                    err = Marshal.GetLastWin32Error();
                    if (err == ERROR_NOT_READY)
                    {
                        long nr = Interlocked.Increment(ref _notReadyCount);
                        if (nr == 1 || (nr % 50) == 0)
                        {
                            Trace.WriteLine(string.Format(
                                "SyntheticPtpClient: ERROR_NOT_READY count={0}", nr));
                        }
                        if (attempt < maxRetries)
                        {
                            Thread.Sleep(2);
                            continue;
                        }
                    }
                    break;
                }

                if (!ok)
                {
                    _lastError = err;
                    lastError = err;
                    if (err == ERROR_ACCESS_DENIED)
                    {
                        // Transient UIPI block (e.g., cursor over elevated Admin window):
                        // isolate from _failedReports and clear UP slots so contacts never
                        // stay permanently stuck active.
                        long ad = Interlocked.Increment(ref _accessDeniedCount);
                        if (ad == 1 || (ad % 50) == 0)
                        {
                            Trace.WriteLine(string.Format(
                                "SyntheticPtpClient: ERROR_ACCESS_DENIED count={0}", ad));
                        }
                        if (hasUp)
                        {
                            for (int i = 0; i < outCount; i++)
                            {
                                uint f = _sendBuf[i].touchInfo.pointerInfo.pointerFlags;
                                if ((f & POINTER_FLAG_UP) != 0)
                                {
                                    int uid = (int)_sendBuf[i].touchInfo.pointerInfo.pointerId;
                                    if (uid >= 0 && uid < MaxContacts)
                                    {
                                        _active[uid] = false;
                                    }
                                }
                            }
                        }
                    }
                    else
                    {
                        Interlocked.Increment(ref _failedReports);
                    }
                    return false;
                }

                for (int i = 0; i < MaxContacts; i++)
                {
                    _active[i] = nextActive[i];
                    _lastX[i] = nextX[i];
                    _lastY[i] = nextY[i];
                }
                Interlocked.Increment(ref _submittedReports);
                _lastError = 0;
                lastError = 0;
                return true;
            }
        }

        public bool StopInertia()
        {
            lock (_ioLock)
            {
                if (_handle == IntPtr.Zero || _injectAction == null) return false;
                try
                {
                    return _injectAction(_handle, TA_INERTIA_STOP);
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public bool DoTwoFingerScroll(int steps, int dyPerStep, int delayMs)
        {
            return PtpTransportHelper.DoTwoFingerScroll(this, steps, dyPerStep, delayMs);
        }

        public bool DoTwoFingerHScroll(int steps, int dxPerStep, int delayMs)
        {
            return PtpTransportHelper.DoTwoFingerHScroll(this, steps, dxPerStep, delayMs);
        }

        public bool DoTwoFingerPanEx(int dxPerStep, int dyPerStep, int steps, int delayMs,
                                     int startX, int startY, int sep, int baseline, bool endFrame)
        {
            return PtpTransportHelper.DoTwoFingerPanEx(
                this, dxPerStep, dyPerStep, steps, delayMs, startX, startY, sep, baseline, endFrame);
        }

        public bool DoPinchZoom(int steps, int halfStepPx, int delayMs)
        {
            return PtpTransportHelper.DoPinchZoom(this, steps, halfStepPx, delayMs);
        }

        public bool DoThreeFingerSwipe(int steps, int dxPerStep, int dyPerStep, int delayMs)
        {
            return PtpTransportHelper.DoThreeFingerSwipe(this, steps, dxPerStep, dyPerStep, delayMs);
        }

        public void Dispose()
        {
            lock (_ioLock)
            {
                if (_handle != IntPtr.Zero)
                {
                    int outCount = 0;
                    for (int id = 0; id < MaxContacts; id++)
                    {
                        if (_active[id])
                        {
                            _sendBuf[outCount++] = BuildContact(
                                (uint)id, POINTER_FLAG_UP | POINTER_FLAG_CONFIDENCE, _lastX[id], _lastY[id]);
                            _active[id] = false;
                        }
                    }
                    if (outCount > 0)
                    {
                        for (int attempt = 0; attempt <= 4; attempt++)
                        {
                            bool ok = false;
                            int err = 0;
                            try
                            {
                                ok = InjectSyntheticPointerInput(_handle, _sendBuf, (uint)outCount);
                                if (!ok) err = Marshal.GetLastWin32Error();
                            }
                            catch (Exception)
                            {
                                break;
                            }
                            if (ok || err != ERROR_NOT_READY || attempt >= 4) break;
                            Thread.Sleep(2);
                        }
                    }
                    DestroySyntheticPointerDevice(_handle);
                    _handle = IntPtr.Zero;
                }
            }
        }
    }
}
