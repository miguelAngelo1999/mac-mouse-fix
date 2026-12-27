using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MmfWinBridge
{
    /// <summary>
    /// Thread-safe, 120 Hz QPC-paced live gesture streaming session using the
    /// existing 5-contact VhfPtpClient (\\.\MmfVhfPtp).
    ///
    /// Supports:
    /// - Native Windows 11 1:1 4-finger Virtual Desktop horizontal drag + one-shot nudge
    /// - Native 1:1 2-finger continuous Pinch Zoom (with seamless re-center clutch)
    ///   and auto-session StepPinch for Button + Scroll zooming.
    ///
    /// All public methods are lock-fast and non-blocking (safe to invoke from WH_MOUSE_LL).
    /// A single persistent background pump thread owns all IOCTL submissions and timing.
    /// Pure C# 5.0 (.NET Framework 4.8).
    /// </summary>
    public sealed class PtpGestureSession : IDisposable
    {
        // Symmetric signed-16-bit-safe physical touchpad space (matches HidDescriptor.h & VhfPtpClient):
        //   X: 0..200000 himetric (2000 mm) -> 0..32000 logical (16 counts/mm = 406.4 DPI)
        //   Y: 0..200000 himetric (2000 mm) -> 0..32000 logical (16 counts/mm = 406.4 DPI)
        // All gesture offsets, finger spacing, commit thresholds, and pinch radii stay
        // in exact 0.01 mm himetric units and scale via VhfPtpClient.LogicalXPerHimetric /
        // LogicalYPerHimetric (0.16) around (CenterX, CenterY) = (16000, 16000) so physical
        // millimeter sensitivity and thresholds stay 100% identical.
        private const int CenterX = VhfPtpClient.CenterX;
        private const int CenterY = VhfPtpClient.CenterY;
        private const int PhysCenterX = VhfPtpClient.PhysMaxX / 2;

        // 4-finger Virtual Desktop contact layout (ContactIds 0..3), all in 0.01 mm himetric.
        // Horizontally spaced by 12 mm (1200 himetric -> 192 HID counts @ 16 counts/mm),
        // centered at PhysCenterX = 100000 (1000 mm), staying >= 25 mm clear of both edges
        // [2500..197500] with +/-95,700 himetric (+/-957 mm) of unbroken horizontal travel headroom.
        private const int DesktopFingerCount = 4;
        private const int DesktopFingerSep = 1200;
        private const int DesktopBaseRelX0 = -(DesktopFingerSep * 3) / 2; // -1800 (-18 mm)
        private const int DesktopBaseRelX1 = DesktopBaseRelX0 + DesktopFingerSep; // -600 (-6 mm)
        private const int DesktopBaseRelX2 = DesktopBaseRelX1 + DesktopFingerSep; // +600 (+6 mm)
        private const int DesktopBaseRelX3 = DesktopBaseRelX2 + DesktopFingerSep; // +1800 (+18 mm)
        private const int DesktopPadMinX = 2500;
        private const int DesktopPadMaxX = 197500;
        private const int DesktopMaxOffset = DesktopPadMaxX - (PhysCenterX + DesktopBaseRelX3); // +95700 (+957 mm)
        private const int DesktopMinOffset = DesktopPadMinX - (PhysCenterX + DesktopBaseRelX0); // -95700 (-957 mm)

        // Smart commit-vs-cancel thresholds for 1:1 Virtual Desktop release (himetric = 0.01 mm).
        private const double DesktopFlickVelThresholdPx = 350.0;
        private const double DesktopHalfwayOffsetUnits = 4800.0; // 48.0 mm
        private const double DesktopCommitGoalUnits = 11500.0;   // 115.0 mm
        private const double DesktopCommitExitStepUnits = 400.0; // 4.0 mm/frame = ~480 mm/s @ 120 Hz
        private const double DesktopMaxCommitStepUnits = 1100.0; // cap lead step to avoid teleports (P1-8)
        private const int DesktopCommitRampFrames = 5;
        private const double DesktopReverseCancelVelPx = 250.0;
        private const double DesktopReverseCancelMinOff = 800.0;

        // 2-finger Pinch Zoom & polar RotateZoom contact layout (himetric = 0.01 mm).
        // Symmetric 2,000 x 2,000 mm pad provides +/-950 mm radial headroom in every
        // direction (50 mm margin on all four edges) while preserving exact initial 80 mm
        // finger spacing and identical zoom/rotation sensitivity.
        private const int PinchInitialHalfSep = 4000;   // 80 mm total initial separation
        private const int PinchMinHalfSep = 1200;       // 24 mm minimum total separation
        private const int PinchMaxHalfSep = 95000;      // 1900 mm maximum total separation (+/-950 mm)
        private const int PinchClutchInHalfSep = 2500;  // re-center biased small when zooming in
        private const int PinchClutchOutHalfSep = 11500;// re-center biased wide when zooming out
        private const int PinchAutoLiftMs = 220;
        private const double RotateZoomDefaultZoomUnitsPerPx = 28.0;
        private const double RotateZoomDefaultDegPerPx = 0.125; // matches macOS deltaX / 8.0 deg
        private const int RotateSnapFrames = 12;
        // Initial pinch separation boost for Chromium browsers (matching macOS
        // Scroll.m:1279-1300 asymmetric 380:250 ratio) so the very first wheel
        // tick immediately breaks past Chromium's pinch deadzone.
        private const double ChromiumPinchBoostInUnits = 760.0;
        private const double ChromiumPinchBoostOutUnits = 500.0;

        // Timing constants (120 Hz QPC-paced).
        private const double FrameRateHz = 120.0;
        private const int BaselineFrames = 2;
        private const long NominalScanStepUnits = 83;   // 8.333 ms in 100 us units
        private const long ClutchGapUsec = 8300;        // 1 frame separation between re-center strokes
        private const double DtMin = 0.002;
        private const double DtMax = 0.025;

        // One-shot nudge geometry (~90 mm smooth eased swipe over 14 frames @ 120 Hz).
        private const double NudgeTravelUnits = 9000.0;
        private const int NudgeMotionFrames = 14;

        // Cancel smooth return duration (~96 ms @ 120 Hz).
        private const int CancelReturnFrames = 11;

        // Smoothing for 1:1 mouse drag and manual pinch tracking (critically fast EMA/follow
        // so motion feels genuinely 1:1 while avoiding discrete jump artifacts).
        private const double DragFollowPerSec = 52.0;
        private const double PinchFollowPerSec = 48.0;

        // Exact macOS ScrollConfig.swift:752-756 TouchDriver 250 ms ease-out curve for
        // scroll-triggered Zoom (StepPinch) and Rotate (StepRotate):
        //   controlPoints = [(0,0), (0,0), (0.5, 1.0), (1.0, 1.0)], epsilon = 0.001, duration = 250 ms.
        private static readonly Bezier TouchDriverCurve = new Bezier(Bezier.CubicUnitPoints(0.0, 0.0, 0.5, 1.0), 0.001);
        private const double TouchDriverDurationSec = 0.250;

        private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
        private const uint TIMER_ALL_ACCESS = 0x1F0003;

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint ms);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint ms);

        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceCounter(out long c);

        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceFrequency(out long f);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWaitableTimerExW(IntPtr a, string n, uint f, uint acc);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetWaitableTimer(IntPtr h, ref long due, int period, IntPtr r, IntPtr arg, bool resume);

        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr h, uint ms);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        private enum GestureMode
        {
            None = 0,
            VirtualDesktopDrag = 1,
            VirtualDesktopNudge = 2,
            PinchManual = 3,
            PinchAuto = 4,
            RotateSnap90 = 5
        }

        private volatile IPtpTransport _ptp;
        private volatile IPtpTransport _sessionPtp;
        private readonly Action<string> _log;
        private Action _requestScrollPreempt;
        private Action<int> _preemptScroll;
        private Action _releaseScrollPreempt;
        private readonly object _gate = new object();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly ManualResetEvent _idleEvent = new ManualResetEvent(true);
        private readonly MmfPtpContact[] _contacts4 = new MmfPtpContact[4];
        private readonly MmfPtpContact[] _contacts2 = new MmfPtpContact[2];

        private void SignalWakeSafe()
        {
            if (_disposed) return;
            try { _wake.Set(); }
            catch (ObjectDisposedException) { }
        }

        private void RequestScrollPreemptSafe()
        {
            Action req = _requestScrollPreempt;
            if (req != null)
            {
                try { req(); } catch { }
            }
        }

        private void ReleaseScrollPreemptSafe()
        {
            Action rel = _releaseScrollPreempt;
            if (rel != null)
            {
                try { rel(); } catch { }
            }
        }

        private Thread _pump;
        private bool _started;
        private volatile bool _disposed;
        private volatile int _modeInt; // GestureMode mirror for lock-free IsActive read

        // Guarded by _gate.
        private GestureMode _mode;
        private long _generation;
        private double _desktopSensitivity = 44.0; // logical units per mouse pixel
        private double _desktopTargetOffset;
        private double _vdOffsetUnits;
        private double _desktopReleaseVelPxPerSec;
        private bool _desktopEndRequested;
        private bool _desktopCancelRequested;
        private int _nudgeDirection;

        private double _pinchPendingDelta;
        private double _pinchPendingAngleDeg;
        private double _pinchSnapQueuedDeg;
        private long _pinchAutoInputSeq;
        private bool _pinchEndRequested;
        private long _pinchLastInputTicks;
        private byte _pinchBaseId;
        private int _rotateSnapDirection;

        private bool _forceCancel;
        private bool _gestureInFlight;
        private double _qpcFreq;

        public PtpGestureSession(IPtpTransport ptp, Action<string> log)
        {
            _ptp = ptp;
            _log = log;
            long f;
            if (QueryPerformanceFrequency(out f) && f > 0)
            {
                _qpcFreq = (double)f;
            }
            else
            {
                _qpcFreq = (double)Stopwatch.Frequency;
            }
        }

        /// <summary>
        /// Wires scroll-session preemption callbacks so PtpGestureSession owns the
        /// full RequestPreempt -> PreemptAndWaitIdle -> ClearPreempt lifecycle
        /// internally (New P0-2 fix: guarantees _preemptRequested can never leak).
        /// </summary>
        public void SetScrollPreemptCallbacks(Action<int> preemptScrollAndWait, Action releaseScrollPreempt)
        {
            SetScrollPreemptCallbacks(null, preemptScrollAndWait, releaseScrollPreempt);
        }

        public void SetScrollPreemptCallbacks(Action requestScrollPreempt, Action<int> preemptScrollAndWait, Action releaseScrollPreempt)
        {
            _requestScrollPreempt = requestScrollPreempt;
            _preemptScroll = preemptScrollAndWait;
            _releaseScrollPreempt = releaseScrollPreempt;
        }

        /// <summary>
        /// True while any 4-finger desktop or 2-finger pinch gesture is active.
        /// </summary>
        public bool IsActive
        {
            get { return _modeInt != (int)GestureMode.None; }
        }

        /// <summary>
        /// Safely cancels any active multi-finger gesture, waits for idle, and
        /// swaps the underlying PTP transport. Pass null to detach cleanly.
        /// </summary>
        public void SetTransport(IPtpTransport transport)
        {
            if (_disposed) return;
            lock (_gate)
            {
                if (_mode != GestureMode.None)
                {
                    _forceCancel = true;
                    _desktopEndRequested = true;
                    _desktopCancelRequested = true;
                    _pinchEndRequested = true;
                }
            }
            SignalWakeSafe();
            try { _idleEvent.WaitOne(300); } catch (ObjectDisposedException) { }
            ReleaseScrollPreemptSafe();
            lock (_gate)
            {
                _generation++;
                _mode = GestureMode.None;
                _modeInt = 0;
                _forceCancel = false;
                _desktopTargetOffset = 0.0;
                _vdOffsetUnits = 0.0;
                _desktopReleaseVelPxPerSec = 0.0;
                _desktopEndRequested = false;
                _desktopCancelRequested = false;
                _pinchPendingDelta = 0.0;
                _pinchPendingAngleDeg = 0.0;
                _pinchSnapQueuedDeg = 0.0;
                _pinchEndRequested = false;
                _ptp = transport;
                if (!_gestureInFlight)
                {
                    _idleEvent.Set();
                }
            }
        }

        /// <summary>
        /// True while an auto-lifted scroll-chord Zoom/Rotate (PinchAuto) session is running.
        /// </summary>
        public bool IsAutoPinchActive
        {
            get { return _modeInt == (int)GestureMode.PinchAuto; }
        }

        /// <summary>
        /// Logical touchpad units per pixel of horizontal mouse drag for Virtual Desktops.
        /// Default 44.0 (~220 px drag smoothly traverses ~97 mm across the virtual pad).
        /// </summary>
        public double VirtualDesktopSensitivity
        {
            get
            {
                lock (_gate) { return _desktopSensitivity; }
            }
            set
            {
                double v = value;
                if (v < 1.0) v = 1.0;
                if (v > 200.0) v = 200.0;
                lock (_gate) { _desktopSensitivity = v; }
            }
        }

        /// <summary>
        /// Begins a 1:1 4-finger Virtual Desktop horizontal drag session.
        /// Seats 4 confident contacts across the center of the 320 mm pad and
        /// emits 2 baseline frames at 120 Hz.
        /// </summary>
        public bool BeginVirtualDesktopDrag()
        {
            IPtpTransport ptp = _ptp;
            if (_disposed || ptp == null || !ptp.IsConnected)
            {
                return false;
            }

            lock (_gate)
            {
                if (_disposed) return false;
                _generation++;
                _mode = GestureMode.VirtualDesktopDrag;
                _modeInt = (int)_mode;
                _desktopTargetOffset = 0.0;
                _vdOffsetUnits = 0.0;
                _desktopReleaseVelPxPerSec = 0.0;
                _desktopEndRequested = false;
                _desktopCancelRequested = false;
                _forceCancel = false;
                _pinchPendingDelta = 0.0;
                _pinchPendingAngleDeg = 0.0;
                _pinchSnapQueuedDeg = 0.0;
                _pinchEndRequested = false;
                _idleEvent.Reset();
            }

            RequestScrollPreemptSafe();
            EnsurePump();
            SignalWakeSafe();
            return true;
        }

        /// <summary>
        /// Streams mouse horizontal delta (pixels) into the active 4-finger
        /// Virtual Desktop drag offset. Non-blocking.
        /// </summary>
        public void UpdateVirtualDesktopDrag(double mouseDeltaPx)
        {
            if (_disposed || Math.Abs(mouseDeltaPx) < 0.0001) return;

            lock (_gate)
            {
                if (_mode != GestureMode.VirtualDesktopDrag || _desktopEndRequested) return;
                double next = _desktopTargetOffset + mouseDeltaPx * _desktopSensitivity;
                if (next < DesktopMinOffset) next = DesktopMinOffset;
                else if (next > DesktopMaxOffset) next = DesktopMaxOffset;
                _desktopTargetOffset = next;
                _vdOffsetUnits = next;
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Ends the active 4-finger Virtual Desktop drag (no external release velocity).
        /// </summary>
        public void EndVirtualDesktopDrag(bool cancel)
        {
            EndVirtualDesktopDrag(cancel, 0.0);
        }

        /// <summary>
        /// Ends the active 4-finger Virtual Desktop drag.
        /// If cancel is true, smoothly returns contacts to start X before lifting.
        /// Otherwise uses cumulative drag offset and smoothed release velocity (px/s):
        /// flicks (|vel| &gt;= 350 px/s) or halfway drags (|offset| &gt;= 4800 units without
        /// reversing) emit a smooth commit ramp toward sign*11500 with ~480 mm/s exit
        /// velocity; short slow peeks glide gently back to 0 to cancel cleanly.
        /// </summary>
        public void EndVirtualDesktopDrag(bool cancel, double releaseVelPxPerSec)
        {
            if (_disposed) return;

            if (double.IsNaN(releaseVelPxPerSec) || double.IsInfinity(releaseVelPxPerSec))
            {
                releaseVelPxPerSec = 0.0;
            }

            lock (_gate)
            {
                if (_mode != GestureMode.VirtualDesktopDrag) return;
                _desktopCancelRequested = cancel;
                _desktopReleaseVelPxPerSec = releaseVelPxPerSec;
                _desktopEndRequested = true;
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Performs a clean one-shot 4-finger horizontal swipe left (direction &lt; 0)
        /// or right (direction &gt; 0) for button-click or button+scroll desktop switching.
        /// </summary>
        public void NudgeVirtualDesktop(int direction)
        {
            IPtpTransport ptp = _ptp;
            if (_disposed || direction == 0 || ptp == null || !ptp.IsConnected)
            {
                return;
            }

            lock (_gate)
            {
                if (_disposed) return;
                _generation++;
                _mode = GestureMode.VirtualDesktopNudge;
                _modeInt = (int)_mode;
                _nudgeDirection = direction < 0 ? -1 : 1;
                _desktopEndRequested = false;
                _desktopCancelRequested = false;
                _forceCancel = false;
                _pinchPendingDelta = 0.0;
                _pinchPendingAngleDeg = 0.0;
                _pinchSnapQueuedDeg = 0.0;
                _pinchEndRequested = false;
                _idleEvent.Reset();
            }

            RequestScrollPreemptSafe();
            EnsurePump();
            SignalWakeSafe();
        }

        /// <summary>
        /// Begins a manual 1:1 2-finger continuous Pinch Zoom session.
        /// Lock-fast and non-blocking (safe from WH_MOUSE_LL; Chromium detection
        /// runs on the gesture pump thread, P0-6).
        /// </summary>
        public bool BeginPinch()
        {
            IPtpTransport ptp = _ptp;
            if (_disposed || ptp == null || !ptp.IsConnected)
            {
                return false;
            }

            long now;
            QueryPerformanceCounter(out now);

            lock (_gate)
            {
                if (_disposed) return false;
                _generation++;
                _mode = GestureMode.PinchManual;
                _modeInt = (int)_mode;
                _pinchPendingDelta = 0.0;
                _pinchPendingAngleDeg = 0.0;
                _pinchSnapQueuedDeg = 0.0;
                _pinchEndRequested = false;
                _pinchLastInputTicks = now;
                _pinchBaseId = 0;
                _forceCancel = false;
                _desktopEndRequested = false;
                _desktopCancelRequested = false;
                _idleEvent.Reset();
            }

            RequestScrollPreemptSafe();
            EnsurePump();
            SignalWakeSafe();
            return true;
        }

        /// <summary>
        /// Expands (deltaUnits &gt; 0) or contracts (deltaUnits &lt; 0) the 2-finger pinch
        /// separation in logical units. Supports seamless re-center clutching past bounds.
        /// </summary>
        public void UpdatePinch(double deltaUnits)
        {
            if (_disposed || Math.Abs(deltaUnits) < 0.0001) return;

            long now;
            QueryPerformanceCounter(out now);

            lock (_gate)
            {
                if ((_mode != GestureMode.PinchManual && _mode != GestureMode.PinchAuto) || _pinchEndRequested)
                {
                    return;
                }
                _pinchPendingDelta += deltaUnits;
                if (_pinchPendingDelta > 40000.0) _pinchPendingDelta = 40000.0;
                else if (_pinchPendingDelta < -40000.0) _pinchPendingDelta = -40000.0;
                _pinchLastInputTicks = now;
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Cleanly lifts the active 2-finger Pinch Zoom session.
        /// </summary>
        public void EndPinch()
        {
            if (_disposed) return;

            lock (_gate)
            {
                if (_mode != GestureMode.PinchManual && _mode != GestureMode.PinchAuto) return;
                _pinchEndRequested = true;
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Convenient auto-session pinch for Button + Scroll zooming.
        /// Keeps 2 fingers down across consecutive wheel ticks with a ~220 ms idle
        /// lift timer so scrolling feels silky-smooth 1:1 without re-touching per tick.
        /// Lock-fast and non-blocking (safe from WH_MOUSE_LL; Chromium detection
        /// runs on the gesture pump thread, P0-6).
        /// </summary>
        public void StepPinch(double deltaUnits)
        {
            IPtpTransport ptp = _ptp;
            if (_disposed || Math.Abs(deltaUnits) < 0.0001 || ptp == null || !ptp.IsConnected)
            {
                return;
            }

            long now;
            QueryPerformanceCounter(out now);

            lock (_gate)
            {
                if (_disposed) return;
                if (_mode != GestureMode.PinchAuto || _pinchEndRequested)
                {
                    _generation++;
                    _mode = GestureMode.PinchAuto;
                    _modeInt = (int)_mode;
                    _pinchPendingDelta = deltaUnits;
                    _pinchPendingAngleDeg = 0.0;
                    _pinchSnapQueuedDeg = 0.0;
                    _pinchAutoInputSeq++;
                    _pinchEndRequested = false;
                    _pinchBaseId = 0;
                    _forceCancel = false;
                    _desktopEndRequested = false;
                    _desktopCancelRequested = false;
                    _idleEvent.Reset();
                }
                else
                {
                    if (_pinchPendingDelta != 0.0 && Math.Sign(deltaUnits) != Math.Sign(_pinchPendingDelta))
                    {
                        _pinchPendingDelta = deltaUnits;
                    }
                    else
                    {
                        _pinchPendingDelta += deltaUnits;
                    }
                    if (_pinchPendingDelta > 40000.0) _pinchPendingDelta = 40000.0;
                    else if (_pinchPendingDelta < -40000.0) _pinchPendingDelta = -40000.0;
                    _pinchAutoInputSeq++;
                }
                _pinchLastInputTicks = now;
            }

            RequestScrollPreemptSafe();
            EnsurePump();
            SignalWakeSafe();
        }

        /// <summary>
        /// Begins a continuous 2-axis RotateZoom session (polar 2-finger pinch + rotation)
        /// reusing the shared BeginPinch manual session on the symmetric 2,000 x 2,000 mm pad.
        /// </summary>
        public bool BeginRotateZoom()
        {
            return BeginPinch();
        }

        /// <summary>
        /// Streams continuous zoom (deltaZoomUnits in 0.01 mm himetric: + = zoom in / expand,
        /// - = zoom out / contract) and/or rotation (deltaAngleDeg: + = clockwise, - = CCW)
        /// into an active RotateZoom / Pinch session. Safe from WH_MOUSE_LL.
        /// </summary>
        public void UpdateRotateZoom(double deltaZoomUnits, double deltaAngleDeg)
        {
            if (_disposed) return;
            if (double.IsNaN(deltaZoomUnits) || double.IsInfinity(deltaZoomUnits)) deltaZoomUnits = 0.0;
            if (double.IsNaN(deltaAngleDeg) || double.IsInfinity(deltaAngleDeg)) deltaAngleDeg = 0.0;
            if (Math.Abs(deltaZoomUnits) < 0.0001 && Math.Abs(deltaAngleDeg) < 0.0001) return;

            long now;
            QueryPerformanceCounter(out now);

            lock (_gate)
            {
                if ((_mode != GestureMode.PinchManual && _mode != GestureMode.PinchAuto) || _pinchEndRequested)
                {
                    return;
                }
                if (Math.Abs(deltaZoomUnits) >= 0.0001)
                {
                    _pinchPendingDelta += deltaZoomUnits;
                    if (_pinchPendingDelta > 40000.0) _pinchPendingDelta = 40000.0;
                    else if (_pinchPendingDelta < -40000.0) _pinchPendingDelta = -40000.0;
                }
                if (Math.Abs(deltaAngleDeg) >= 0.0001)
                {
                    _pinchPendingAngleDeg += deltaAngleDeg;
                    if (_pinchPendingAngleDeg > 720.0) _pinchPendingAngleDeg = 720.0;
                    else if (_pinchPendingAngleDeg < -720.0) _pinchPendingAngleDeg = -720.0;
                }
                _pinchLastInputTicks = now;
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Convenience 2-axis mouse-delta helper for RotateZoom drag using default scale
        /// (zoom = -mouseDeltaY * 28.0 himetric/px so UP zooms IN; rotate = +mouseDeltaX / 8.0 deg
        /// so RIGHT rotates clockwise, matching macOS ModifiedDragOutputRotateZoom.m).
        /// </summary>
        public void UpdateRotateZoomFromMouse(double mouseDeltaX, double mouseDeltaY)
        {
            UpdateRotateZoomFromMouse(mouseDeltaX, mouseDeltaY, RotateZoomDefaultZoomUnitsPerPx, RotateZoomDefaultDegPerPx);
        }

        /// <summary>
        /// Convenience 2-axis mouse-delta helper for RotateZoom drag with custom zoom/angle scales.
        /// Mouse UP (negative mouseDeltaY) zooms IN (+deltaZoomUnits); mouse RIGHT (+mouseDeltaX)
        /// rotates clockwise (+deltaAngleDeg).
        /// </summary>
        public void UpdateRotateZoomFromMouse(double mouseDeltaX, double mouseDeltaY, double zoomUnitsPerPx, double degPerPx)
        {
            if (_disposed) return;
            if (double.IsNaN(mouseDeltaX) || double.IsInfinity(mouseDeltaX)) mouseDeltaX = 0.0;
            if (double.IsNaN(mouseDeltaY) || double.IsInfinity(mouseDeltaY)) mouseDeltaY = 0.0;
            if (double.IsNaN(zoomUnitsPerPx) || double.IsInfinity(zoomUnitsPerPx)) zoomUnitsPerPx = RotateZoomDefaultZoomUnitsPerPx;
            if (double.IsNaN(degPerPx) || double.IsInfinity(degPerPx)) degPerPx = RotateZoomDefaultDegPerPx;

            double deltaZoom = -mouseDeltaY * zoomUnitsPerPx;
            double deltaDeg = mouseDeltaX * degPerPx;
            UpdateRotateZoom(deltaZoom, deltaDeg);
        }

        /// <summary>
        /// Cleanly lifts the active 2-axis RotateZoom session (delegates to EndPinch).
        /// </summary>
        public void EndRotateZoom()
        {
            EndPinch();
        }

        /// <summary>
        /// Auto-session 2-finger rotation for Button + Scroll Rotate chord.
        /// Keeps 2 fingers down across consecutive wheel ticks with ~220 ms idle lift
        /// (mirroring StepPinch). Positive deltaAngleDeg rotates clockwise.
        /// </summary>
        public void StepRotate(double deltaAngleDeg)
        {
            IPtpTransport ptp = _ptp;
            if (_disposed || double.IsNaN(deltaAngleDeg) || double.IsInfinity(deltaAngleDeg)
                || Math.Abs(deltaAngleDeg) < 0.0001 || ptp == null || !ptp.IsConnected)
            {
                return;
            }

            long now;
            QueryPerformanceCounter(out now);

            lock (_gate)
            {
                if (_disposed) return;
                if (_mode != GestureMode.PinchAuto || _pinchEndRequested)
                {
                    _generation++;
                    _mode = GestureMode.PinchAuto;
                    _modeInt = (int)_mode;
                    _pinchPendingDelta = 0.0;
                    _pinchPendingAngleDeg = deltaAngleDeg;
                    _pinchSnapQueuedDeg = 0.0;
                    _pinchAutoInputSeq++;
                    _pinchEndRequested = false;
                    _pinchBaseId = 0;
                    _forceCancel = false;
                    _desktopEndRequested = false;
                    _desktopCancelRequested = false;
                    _idleEvent.Reset();
                }
                else
                {
                    if (_pinchPendingAngleDeg != 0.0 && Math.Sign(deltaAngleDeg) != Math.Sign(_pinchPendingAngleDeg))
                    {
                        _pinchPendingAngleDeg = deltaAngleDeg;
                    }
                    else
                    {
                        _pinchPendingAngleDeg += deltaAngleDeg;
                    }
                    if (_pinchPendingAngleDeg > 720.0) _pinchPendingAngleDeg = 720.0;
                    else if (_pinchPendingAngleDeg < -720.0) _pinchPendingAngleDeg = -720.0;
                    _pinchAutoInputSeq++;
                }
                _pinchLastInputTicks = now;
            }

            RequestScrollPreemptSafe();
            EnsurePump();
            SignalWakeSafe();
        }

        /// <summary>
        /// Emits a crisp +/-90-degree 2-finger rotation burst (direction &gt; 0 = +90 CW,
        /// direction &lt; 0 = -90 CCW) for Shift-snapped RotateZoom. When called during an
        /// active PinchManual (RotateZoom) drag, queues an in-place 12-frame eased +/-90-deg
        /// step WITHOUT tearing down PinchManual so releasing Shift mid-drag seamlessly
        /// resumes continuous rotation and zoom. Non-blocking.
        /// </summary>
        public void SnapRotate90(int direction)
        {
            IPtpTransport ptp = _ptp;
            if (_disposed || direction == 0 || ptp == null || !ptp.IsConnected)
            {
                return;
            }

            long now;
            QueryPerformanceCounter(out now);
            bool queuedInPlace = false;

            lock (_gate)
            {
                if (_disposed) return;
                if (_mode == GestureMode.PinchManual && !_pinchEndRequested && !_forceCancel)
                {
                    _pinchSnapQueuedDeg += (direction > 0 ? 90.0 : -90.0);
                    if (_pinchSnapQueuedDeg > 720.0) _pinchSnapQueuedDeg = 720.0;
                    else if (_pinchSnapQueuedDeg < -720.0) _pinchSnapQueuedDeg = -720.0;
                    _pinchLastInputTicks = now;
                    queuedInPlace = true;
                }
                else
                {
                    _generation++;
                    _mode = GestureMode.RotateSnap90;
                    _modeInt = (int)_mode;
                    _rotateSnapDirection = direction > 0 ? 1 : -1;
                    _desktopEndRequested = false;
                    _desktopCancelRequested = false;
                    _forceCancel = false;
                    _pinchPendingDelta = 0.0;
                    _pinchPendingAngleDeg = 0.0;
                    _pinchSnapQueuedDeg = 0.0;
                    _pinchEndRequested = false;
                    _idleEvent.Reset();
                }
            }

            if (!queuedInPlace)
            {
                RequestScrollPreemptSafe();
                EnsurePump();
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Immediately cancels any active gesture and guarantees virtual fingers lift cleanly.
        /// </summary>
        public void Cancel()
        {
            if (_disposed) return;
            lock (_gate)
            {
                if (_mode == GestureMode.None) return;
                _forceCancel = true;
                _desktopEndRequested = true;
                _desktopCancelRequested = true;
                _pinchEndRequested = true;
            }
            SignalWakeSafe();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_gate)
            {
                if (_mode != GestureMode.None)
                {
                    _forceCancel = true;
                    _desktopEndRequested = true;
                    _desktopCancelRequested = true;
                    _pinchEndRequested = true;
                }
            }
            try { _wake.Set(); } catch (ObjectDisposedException) { }

            bool idle = false;
            try { idle = _idleEvent.WaitOne(260); } catch (ObjectDisposedException) { idle = true; }
            if (!idle)
            {
                // Last-resort direct empty report so contacts are never left stuck.
                SubmitEmptySafe();
            }

            try { _wake.Set(); } catch (ObjectDisposedException) { }
            Thread t = _pump;
            bool joined = true;
            if (t != null && t.IsAlive && Thread.CurrentThread != t)
            {
                joined = t.Join(200);
            }
            ReleaseScrollPreemptSafe();
            if (joined)
            {
                try { _wake.Dispose(); } catch { }
                try { _idleEvent.Dispose(); } catch { }
            }
        }

        private void EnsurePump()
        {
            if (_started) return;
            lock (_gate)
            {
                if (_started || _disposed) return;
                _started = true;
                _pump = new Thread(PumpLoop);
                _pump.IsBackground = true;
                _pump.Priority = ThreadPriority.Highest;
                _pump.Name = "mmf-ptp-gesture";
                _pump.Start();
            }
        }

        private void PumpLoop()
        {
            IntPtr timer = CreateTimer();
            try
            {
                while (!_disposed)
                {
                    GestureMode mode;
                    long gen;
                    lock (_gate)
                    {
                        mode = _mode;
                        gen = _generation;
                        if (mode == GestureMode.None)
                        {
                            _idleEvent.Set();
                        }
                    }

                    if (mode == GestureMode.None)
                    {
                        _wake.WaitOne(250);
                        continue;
                    }

                    timeBeginPeriod(1);
                    lock (_gate)
                    {
                        _gestureInFlight = true;
                        _idleEvent.Reset();
                    }
                    try
                    {
                        // P0-2 fix: preempt any active PtpScrollSession off the hook
                        // thread and hold VhfPtpClient.SessionLock across the entire
                        // gesture so scroll and gesture frames never interleave.
                        Action<int> preempt = _preemptScroll;
                        if (preempt != null)
                        {
                            try { preempt(200); } catch { }
                        }

                        IPtpTransport ptp = _ptp;
                        if (ptp != null && ptp.IsConnected)
                        {
                            lock (ptp.SessionLock)
                            {
                                _sessionPtp = ptp;
                                try
                                {
                                    // Clean 1-frame empty separation before starting a new
                                    // multi-finger gesture after any prior touchpad session.
                                    WaitUsec(timer, ClutchGapUsec);

                                    if (mode == GestureMode.VirtualDesktopDrag)
                                    {
                                        RunVirtualDesktopDrag(timer, gen);
                                    }
                                    else if (mode == GestureMode.VirtualDesktopNudge)
                                    {
                                        RunVirtualDesktopNudge(timer, gen);
                                    }
                                    else if (mode == GestureMode.PinchManual || mode == GestureMode.PinchAuto)
                                    {
                                        RunPinchSession(timer, gen, mode == GestureMode.PinchAuto);
                                    }
                                    else if (mode == GestureMode.RotateSnap90)
                                    {
                                        RunRotateSnap90(timer, gen);
                                    }
                                }
                                finally
                                {
                                    _sessionPtp = null;
                                }
                            }
                        }
                    }
                    finally
                    {
                        timeEndPeriod(1);
                        bool becameIdle = false;
                        lock (_gate)
                        {
                            _gestureInFlight = false;
                            if (_generation == gen)
                            {
                                _mode = GestureMode.None;
                                _modeInt = (int)GestureMode.None;
                                _forceCancel = false;
                                _desktopEndRequested = false;
                                _desktopCancelRequested = false;
                                _pinchEndRequested = false;
                                _pinchSnapQueuedDeg = 0.0;
                                becameIdle = true;
                            }
                            if (_mode == GestureMode.None)
                            {
                                _idleEvent.Set();
                            }
                        }
                        if (becameIdle)
                        {
                            ReleaseScrollPreemptSafe();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log("PtpGestureSession pump exception: " + ex.Message);
                SubmitEmptySafe();
                lock (_gate)
                {
                    _gestureInFlight = false;
                    _mode = GestureMode.None;
                    _modeInt = (int)GestureMode.None;
                    _started = false;
                    _idleEvent.Set();
                }
                ReleaseScrollPreemptSafe();
            }
            finally
            {
                // New P0-2 fix: guarantee scroll preemption is ALWAYS released on
                // any pump exit (dispose, cancel, or exception).
                ReleaseScrollPreemptSafe();
                if (timer != IntPtr.Zero) CloseHandle(timer);
            }
        }

        private void RunVirtualDesktopDrag(IntPtr timer, long gen)
        {
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp == null || !ptp.IsConnected) return;

            long frameTicks = (long)(_qpcFreq / FrameRateHz);
            double offset = 0.0;

            BeginGestureFixedSafe();

            // Two stationary baseline frames at center so Windows 11 locks onto 4 fingers.
            for (int i = 0; i < BaselineFrames; i++)
            {
                if (IsSupersededOrForced(gen))
                {
                    LiftDesktopClean(offset);
                    return;
                }
                AdvanceScanTimeSafe(NominalScanStepUnits);
                SubmitFourFingers(offset, true);
                WaitUsec(timer, (long)(1000000.0 / FrameRateHz));
            }

            long prevTick;
            QueryPerformanceCounter(out prevTick);
            long nextDeadline = prevTick + frameTicks;

            while (!_disposed)
            {
                long nowTick;
                QueryPerformanceCounter(out nowTick);
                long waitTicks = nextDeadline - nowTick;
                if (waitTicks > 0)
                {
                    WaitUsec(timer, waitTicks * 1000000L / (long)_qpcFreq);
                }
                QueryPerformanceCounter(out nowTick);
                double dt = (nowTick - prevTick) / _qpcFreq;
                if (dt < DtMin) dt = DtMin;
                else if (dt > DtMax) dt = DtMax;
                prevTick = nowTick;
                nextDeadline += frameTicks;
                if (nextDeadline < nowTick) nextDeadline = nowTick + frameTicks;

                long scanUnits = (long)Math.Round(dt * 10000.0);
                if (scanUnits < 1) scanUnits = 1;

                double targetOffset;
                double vdOffsetUnits;
                double releaseVelPx;
                bool endReq;
                bool cancelReq;
                bool superseded;
                lock (_gate)
                {
                    superseded = (_generation != gen) || _forceCancel;
                    targetOffset = _desktopTargetOffset;
                    vdOffsetUnits = _vdOffsetUnits;
                    releaseVelPx = _desktopReleaseVelPxPerSec;
                    endReq = _desktopEndRequested;
                    cancelReq = _desktopCancelRequested;
                }

                if (superseded)
                {
                    LiftDesktopClean(offset);
                    return;
                }

                if (endReq)
                {
                    if (cancelReq)
                    {
                        SmoothReturnAndLift(timer, gen, offset);
                        return;
                    }

                    double effOff = vdOffsetUnits;
                    bool reversingStrongly = (effOff > DesktopReverseCancelMinOff && releaseVelPx < -DesktopReverseCancelVelPx)
                        || (effOff < -DesktopReverseCancelMinOff && releaseVelPx > DesktopReverseCancelVelPx);
                    // P1-8 fix: flicking back opposite to an existing drag (>800 units)
                    // cancels cleanly to 0 instead of teleporting across 0 to the
                    // opposite desktop.
                    bool isFlick = !reversingStrongly && Math.Abs(releaseVelPx) >= DesktopFlickVelThresholdPx;
                    bool pastHalfway = Math.Abs(effOff) >= DesktopHalfwayOffsetUnits && !reversingStrongly;

                    if (isFlick || pastHalfway)
                    {
                        int commitDir = isFlick
                            ? (releaseVelPx > 0.0 ? 1 : -1)
                            : (effOff >= 0.0 ? 1 : -1);

                        double goalOff = ClampDesktopOffset(commitDir * DesktopCommitGoalUnits);
                        // Ensure the final 2 frames always carry a crisp ~480 mm/s exit velocity
                        // in commitDir without reversing backward if already near goalOff.
                        double startOff = offset;
                        double remainingSigned = (goalOff - startOff) * commitDir;
                        int tailFrames = 2;
                        double tailTotal = DesktopCommitExitStepUnits * tailFrames;

                        if (remainingSigned < tailTotal)
                        {
                            goalOff = ClampDesktopOffset(startOff + commitDir * tailTotal);
                            remainingSigned = (goalOff - startOff) * commitDir;
                        }

                        int rampFrames = DesktopCommitRampFrames;
                        double leadDist = Math.Max(0.0, remainingSigned - tailTotal);
                        int leadFrames = 0;
                        if (leadDist > 1.0)
                        {
                            int minByCap = (int)Math.Ceiling(leadDist / DesktopMaxCommitStepUnits);
                            leadFrames = Math.Max(rampFrames - tailFrames, minByCap);
                            if (leadFrames > 12) leadFrames = 12;
                        }

                        int emittedFrames = 0;
                        double cur = startOff;

                        for (int i = 1; i <= leadFrames; i++)
                        {
                            if (IsSupersededOrForced(gen)) break;
                            double step = leadDist / (double)leadFrames;
                            cur = ClampDesktopOffset(cur + commitDir * step);
                            AdvanceScanTimeSafe(NominalScanStepUnits);
                            SubmitFourFingers(cur, true);
                            emittedFrames++;
                            WaitUsec(timer, (long)(1000000.0 / FrameRateHz));
                        }

                        for (int i = 1; i <= tailFrames; i++)
                        {
                            if (IsSupersededOrForced(gen)) break;
                            cur = ClampDesktopOffset(cur + commitDir * DesktopCommitExitStepUnits);
                            AdvanceScanTimeSafe(NominalScanStepUnits);
                            SubmitFourFingers(cur, true);
                            emittedFrames++;
                            if (i < tailFrames)
                            {
                                WaitUsec(timer, (long)(1000000.0 / FrameRateHz));
                            }
                        }

                        Log(string.Format(
                            "PtpGestureSession VD release: COMMIT dir={0} reason={1} off={2:F0} vel={3:F1}px/s finalOff={4:F0} frames={5}",
                            commitDir > 0 ? "+1" : "-1",
                            isFlick ? "flick" : "halfway",
                            effOff,
                            releaseVelPx,
                            cur,
                            emittedFrames));

                        LiftDesktopClean(cur);
                        return;
                    }

                    // Short slow peek: glide smoothly back toward 0 and lift gently (vel ~ 0).
                    Log(string.Format(
                        "PtpGestureSession VD release: CANCEL off={0:F0} vel={1:F1}px/s",
                        effOff,
                        releaseVelPx));
                    SmoothReturnAndLift(timer, gen, offset);
                    return;
                }

                // Smooth 1:1 follow toward latest mouse drag target.
                double alpha = 1.0 - Math.Exp(-DragFollowPerSec * dt);
                offset = ClampDesktopOffset(offset + (targetOffset - offset) * alpha);

                AdvanceScanTimeSafe(scanUnits);
                SubmitFourFingers(offset, true);
            }

            LiftDesktopClean(offset);
        }

        private void RunVirtualDesktopNudge(IntPtr timer, long gen)
        {
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp == null || !ptp.IsConnected) return;

            int dir;
            lock (_gate)
            {
                dir = _nudgeDirection;
            }
            if (dir == 0) return;

            long frameTicks = (long)(_qpcFreq / FrameRateHz);
            double offset = 0.0;

            BeginGestureFixedSafe();

            for (int i = 0; i < BaselineFrames; i++)
            {
                if (IsSupersededOrForced(gen))
                {
                    LiftDesktopClean(offset);
                    return;
                }
                AdvanceScanTimeSafe(NominalScanStepUnits);
                SubmitFourFingers(offset, true);
                WaitUsec(timer, (long)(1000000.0 / FrameRateHz));
            }

            long prevTick;
            QueryPerformanceCounter(out prevTick);
            long nextDeadline = prevTick + frameTicks;

            for (int f = 1; f <= NudgeMotionFrames; f++)
            {
                if (IsSupersededOrForced(gen))
                {
                    LiftDesktopClean(offset);
                    return;
                }

                long nowTick;
                QueryPerformanceCounter(out nowTick);
                long waitTicks = nextDeadline - nowTick;
                if (waitTicks > 0)
                {
                    WaitUsec(timer, waitTicks * 1000000L / (long)_qpcFreq);
                }
                QueryPerformanceCounter(out nowTick);
                double dt = (nowTick - prevTick) / _qpcFreq;
                if (dt < DtMin) dt = DtMin;
                else if (dt > DtMax) dt = DtMax;
                prevTick = nowTick;
                nextDeadline += frameTicks;
                if (nextDeadline < nowTick) nextDeadline = nowTick + frameTicks;

                long scanUnits = (long)Math.Round(dt * 10000.0);
                if (scanUnits < 1) scanUnits = 1;

                // P1-8 fix: smooth ramp-up curve carrying brisk exit velocity
                // (~790 units/frame = ~950 mm/s) into lift so Windows reliably
                // commits the 4-finger desktop switch instead of stalling at 0.
                double t = (double)f / (double)NudgeMotionFrames;
                double eased = 0.25 * t * t + 0.75 * t;
                offset = ClampDesktopOffset(dir * NudgeTravelUnits * eased);

                AdvanceScanTimeSafe(scanUnits);
                SubmitFourFingers(offset, true);
            }

            LiftDesktopClean(offset);
        }

        private void RunPinchSession(IntPtr timer, long gen, bool autoLift)
        {
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp == null || !ptp.IsConnected) return;

            long frameTicks = (long)(_qpcFreq / FrameRateHz);
            double halfSep = PinchInitialHalfSep;
            double angleRad = 0.0;

            // P0-6 fix: detect foreground Chromium browser on the pump thread
            // (never on WH_MOUSE_LL) via fast AppMatcher.GetForegroundProcessName().
            bool isChromium = IsForegroundChromium();
            bool chromiumBoostApplied = false;

            // Bias initial separation slightly when starting from a StepPinch delta
            // so the very first continuous scroll gets maximum headroom.
            lock (_gate)
            {
                if (autoLift && _pinchPendingDelta > 1.0) halfSep = PinchInitialHalfSep;
                else if (autoLift && _pinchPendingDelta < -1.0) halfSep = 9000.0;
            }

            // In-place 12-frame eased +/-90-deg snap state for PinchManual RotateZoom
            // so releasing Shift mid-drag seamlessly resumes continuous rotate/zoom.
            double snapTotalDeg = 0.0;
            double snapRemainingDeg = 0.0;
            int snapFrame = RotateSnapFrames;

            // Exact macOS TouchDriver 250 ms cubic ease-out animation state for PinchAuto
            // (scroll-wheel Zoom & Rotate chords, ScrollConfig.swift:752-756).
            long seenAutoSeq = 0;
            double autoAnimTotalDelta = 0.0;
            double autoAnimEmittedDelta = 0.0;
            double autoAnimTotalAngle = 0.0;
            double autoAnimEmittedAngle = 0.0;
            double autoAnimElapsed = 0.0;
            bool autoAnimRunning = false;

            bool needTouchdown = true;
            long prevTick;
            QueryPerformanceCounter(out prevTick);
            long nextDeadline = prevTick + frameTicks;

            while (!_disposed)
            {
                if (needTouchdown)
                {
                    BeginGestureFixedSafe();
                    for (int i = 0; i < BaselineFrames; i++)
                    {
                        if (IsSupersededOrForced(gen))
                        {
                            LiftPinchClean(halfSep, angleRad);
                            return;
                        }
                        AdvanceScanTimeSafe(NominalScanStepUnits);
                        SubmitTwoFingers(halfSep, angleRad, true);
                        WaitUsec(timer, (long)(1000000.0 / FrameRateHz));
                    }
                    needTouchdown = false;
                    QueryPerformanceCounter(out prevTick);
                    nextDeadline = prevTick + frameTicks;
                }

                long nowTick;
                QueryPerformanceCounter(out nowTick);
                long waitTicks = nextDeadline - nowTick;
                if (waitTicks > 0)
                {
                    WaitUsec(timer, waitTicks * 1000000L / (long)_qpcFreq);
                }
                QueryPerformanceCounter(out nowTick);
                double dt = (nowTick - prevTick) / _qpcFreq;
                if (dt < DtMin) dt = DtMin;
                else if (dt > DtMax) dt = DtMax;
                prevTick = nowTick;
                nextDeadline += frameTicks;
                if (nextDeadline < nowTick) nextDeadline = nowTick + frameTicks;

                long scanUnits = (long)Math.Round(dt * 10000.0);
                if (scanUnits < 1) scanUnits = 1;

                double pending = 0.0;
                double pendingAngleDeg = 0.0;
                double queuedSnapDeg = 0.0;
                bool autoNewInput = false;
                bool endReq;
                bool superseded;
                long lastInputTicks;
                lock (_gate)
                {
                    superseded = (_generation != gen) || _forceCancel;
                    endReq = _pinchEndRequested;
                    lastInputTicks = _pinchLastInputTicks;
                    if (autoLift)
                    {
                        if (_pinchAutoInputSeq != seenAutoSeq)
                        {
                            seenAutoSeq = _pinchAutoInputSeq;
                            pending = _pinchPendingDelta;
                            pendingAngleDeg = _pinchPendingAngleDeg;
                            _pinchPendingDelta = 0.0;
                            _pinchPendingAngleDeg = 0.0;
                            autoNewInput = true;
                        }
                    }
                    else
                    {
                        pending = _pinchPendingDelta;
                        pendingAngleDeg = _pinchPendingAngleDeg;
                        if (Math.Abs(_pinchSnapQueuedDeg) >= 0.01)
                        {
                            queuedSnapDeg = _pinchSnapQueuedDeg;
                            _pinchSnapQueuedDeg = 0.0;
                        }
                    }
                }

                if (superseded)
                {
                    LiftPinchClean(halfSep, angleRad);
                    return;
                }

                if (autoLift)
                {
                    if (autoNewInput)
                    {
                        if (isChromium && !chromiumBoostApplied && Math.Abs(pending) >= 0.5)
                        {
                            double boost = (pending > 0.0) ? ChromiumPinchBoostInUnits : -ChromiumPinchBoostOutUnits;
                            double beforeBoost = pending;
                            pending += boost;
                            chromiumBoostApplied = true;
                            Log(string.Format("PtpGestureSession pinch: Chromium initial boost applied delta={0:F0} -> {1:F0}", beforeBoost, pending));
                        }

                        double remDelta = autoAnimRunning ? (autoAnimTotalDelta - autoAnimEmittedDelta) : 0.0;
                        if (pending != 0.0 && remDelta != 0.0 && Math.Sign(pending) != Math.Sign(remDelta))
                        {
                            remDelta = 0.0;
                        }
                        autoAnimTotalDelta = remDelta + pending;
                        if (autoAnimTotalDelta > 40000.0) autoAnimTotalDelta = 40000.0;
                        else if (autoAnimTotalDelta < -40000.0) autoAnimTotalDelta = -40000.0;
                        autoAnimEmittedDelta = 0.0;

                        double remAngle = autoAnimRunning ? (autoAnimTotalAngle - autoAnimEmittedAngle) : 0.0;
                        if (pendingAngleDeg != 0.0 && remAngle != 0.0 && Math.Sign(pendingAngleDeg) != Math.Sign(remAngle))
                        {
                            remAngle = 0.0;
                        }
                        autoAnimTotalAngle = remAngle + pendingAngleDeg;
                        if (autoAnimTotalAngle > 720.0) autoAnimTotalAngle = 720.0;
                        else if (autoAnimTotalAngle < -720.0) autoAnimTotalAngle = -720.0;
                        autoAnimEmittedAngle = 0.0;

                        autoAnimElapsed = 0.0;
                        autoAnimRunning = Math.Abs(autoAnimTotalDelta) >= 0.001 || Math.Abs(autoAnimTotalAngle) >= 0.001;
                    }

                    double idleMsAuto = (nowTick - lastInputTicks) * 1000.0 / _qpcFreq;
                    bool autoTimedOut = !autoAnimRunning && idleMsAuto >= PinchAutoLiftMs;
                    if (endReq || autoTimedOut)
                    {
                        LiftPinchClean(halfSep, angleRad);
                        return;
                    }

                    if (autoAnimRunning)
                    {
                        autoAnimElapsed += dt;
                        double tUnit = autoAnimElapsed / TouchDriverDurationSec;
                        if (tUnit >= 1.0) tUnit = 1.0;
                        double eased = TouchDriverCurve.Evaluate(tUnit);

                        double targetEmitAngle = autoAnimTotalAngle * eased;
                        double stepDeg = targetEmitAngle - autoAnimEmittedAngle;
                        if (Math.Abs(stepDeg) >= 1e-4)
                        {
                            angleRad += stepDeg * (Math.PI / 180.0);
                            autoAnimEmittedAngle += stepDeg;
                        }

                        double targetEmitDelta = autoAnimTotalDelta * eased;
                        double step = targetEmitDelta - autoAnimEmittedDelta;
                        if (Math.Abs(step) >= 1e-4)
                        {
                            double candidate = halfSep + step;
                            if (candidate > PinchMaxHalfSep || candidate < PinchMinHalfSep)
                            {
                                bool zoomingIn = step > 0.0;
                                double edgeVal = zoomingIn ? PinchMaxHalfSep : PinchMinHalfSep;
                                double consumed = edgeVal - halfSep;

                                if (Math.Abs(consumed) > 0.5)
                                {
                                    halfSep = edgeVal;
                                    autoAnimEmittedDelta += consumed;
                                    AdvanceScanTimeSafe(scanUnits);
                                    SubmitTwoFingers(halfSep, angleRad, true);
                                }

                                LiftPinchClean(halfSep, angleRad);
                                WaitUsec(timer, ClutchGapUsec);

                                lock (_gate)
                                {
                                    _pinchBaseId = (_pinchBaseId == 0) ? (byte)2 : (byte)0;
                                }
                                halfSep = zoomingIn ? PinchClutchInHalfSep : PinchClutchOutHalfSep;
                                angleRad = angleRad % (2.0 * Math.PI);
                                needTouchdown = true;
                                if (tUnit >= 1.0)
                                {
                                    autoAnimRunning = false;
                                    autoAnimTotalDelta = 0.0;
                                    autoAnimEmittedDelta = 0.0;
                                    autoAnimTotalAngle = 0.0;
                                    autoAnimEmittedAngle = 0.0;
                                }
                                continue;
                            }

                            halfSep = candidate;
                            autoAnimEmittedDelta += step;
                        }

                        if (tUnit >= 1.0)
                        {
                            autoAnimRunning = false;
                            autoAnimTotalDelta = 0.0;
                            autoAnimEmittedDelta = 0.0;
                            autoAnimTotalAngle = 0.0;
                            autoAnimEmittedAngle = 0.0;
                        }
                    }

                    AdvanceScanTimeSafe(scanUnits);
                    SubmitTwoFingers(halfSep, angleRad, true);
                    continue;
                }

                // PinchManual path (1:1 live drag, continuous RotateZoom fling, + in-place Shift 90-deg snap).
                if (Math.Abs(queuedSnapDeg) >= 0.01)
                {
                    snapTotalDeg = snapRemainingDeg + queuedSnapDeg;
                    snapRemainingDeg = snapTotalDeg;
                    snapFrame = 0;
                }

                bool snapInProgress = (snapFrame < RotateSnapFrames && Math.Abs(snapRemainingDeg) > 1e-4);
                if (endReq && !snapInProgress)
                {
                    LiftPinchClean(halfSep, angleRad);
                    return;
                }

                if (snapInProgress)
                {
                    double t0 = (double)snapFrame / (double)RotateSnapFrames;
                    snapFrame++;
                    double t1 = (double)snapFrame / (double)RotateSnapFrames;
                    double e0 = t0 * t0 * (3.0 - 2.0 * t0);
                    double e1 = t1 * t1 * (3.0 - 2.0 * t1);
                    double snapStepDeg = snapTotalDeg * (e1 - e0);
                    angleRad += snapStepDeg * (Math.PI / 180.0);
                    snapRemainingDeg -= snapStepDeg;
                    if (snapFrame >= RotateSnapFrames)
                    {
                        snapRemainingDeg = 0.0;
                        snapTotalDeg = 0.0;
                    }
                }

                if (Math.Abs(pendingAngleDeg) >= 0.005)
                {
                    double alphaRot = 1.0 - Math.Exp(-PinchFollowPerSec * dt);
                    double stepDeg = pendingAngleDeg * alphaRot;
                    if (Math.Abs(pendingAngleDeg) < 0.05) stepDeg = pendingAngleDeg;
                    angleRad += stepDeg * (Math.PI / 180.0);
                    lock (_gate) { _pinchPendingAngleDeg -= stepDeg; }
                }

                if (Math.Abs(pending) >= 0.1)
                {
                    if (isChromium && !chromiumBoostApplied)
                    {
                        double boost = (pending > 0.0) ? ChromiumPinchBoostInUnits : -ChromiumPinchBoostOutUnits;
                        double beforeBoost = pending;
                        pending += boost;
                        lock (_gate)
                        {
                            _pinchPendingDelta += boost;
                            if (_pinchPendingDelta > 40000.0) _pinchPendingDelta = 40000.0;
                            else if (_pinchPendingDelta < -40000.0) _pinchPendingDelta = -40000.0;
                        }
                        chromiumBoostApplied = true;
                        Log(string.Format("PtpGestureSession pinch: Chromium initial boost applied delta={0:F0} -> {1:F0}", beforeBoost, pending));
                    }

                    double alpha = 1.0 - Math.Exp(-PinchFollowPerSec * dt);
                    double step = pending * alpha;
                    if (Math.Abs(pending) < 1.0) step = pending;

                    double candidate = halfSep + step;

                    // Seamless re-center clutch if user keeps zooming continuously past bounds.
                    if (candidate > PinchMaxHalfSep || candidate < PinchMinHalfSep)
                    {
                        bool zoomingIn = step > 0.0;
                        double edgeVal = zoomingIn ? PinchMaxHalfSep : PinchMinHalfSep;
                        double consumed = edgeVal - halfSep;

                        if (Math.Abs(consumed) > 0.5)
                        {
                            halfSep = edgeVal;
                            lock (_gate) { _pinchPendingDelta -= consumed; }
                            AdvanceScanTimeSafe(scanUnits);
                            SubmitTwoFingers(halfSep, angleRad, true);
                        }

                        // Clean lift + 1-frame empty separation gap + alternate IDs.
                        LiftPinchClean(halfSep, angleRad);
                        WaitUsec(timer, ClutchGapUsec);

                        lock (_gate)
                        {
                            _pinchBaseId = (_pinchBaseId == 0) ? (byte)2 : (byte)0;
                        }
                        halfSep = zoomingIn ? PinchClutchInHalfSep : PinchClutchOutHalfSep;
                        angleRad = angleRad % (2.0 * Math.PI);
                        needTouchdown = true;
                        continue;
                    }

                    halfSep = candidate;
                    lock (_gate) { _pinchPendingDelta -= step; }
                }

                AdvanceScanTimeSafe(scanUnits);
                SubmitTwoFingers(halfSep, angleRad, true);
            }

            LiftPinchClean(halfSep, angleRad);
        }

        private void RunRotateSnap90(IntPtr timer, long gen)
        {
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp == null || !ptp.IsConnected) return;

            int dir;
            lock (_gate) { dir = _rotateSnapDirection; }
            if (dir == 0) return;

            long frameTicks = (long)(_qpcFreq / FrameRateHz);
            double halfSep = PinchInitialHalfSep;
            double angleRad = 0.0;
            double totalRad = dir * (Math.PI * 0.5);

            BeginGestureFixedSafe();

            for (int i = 0; i < BaselineFrames; i++)
            {
                if (IsSupersededOrForced(gen))
                {
                    LiftPinchClean(halfSep, angleRad);
                    return;
                }
                AdvanceScanTimeSafe(NominalScanStepUnits);
                SubmitTwoFingers(halfSep, angleRad, true);
                WaitUsec(timer, (long)(1000000.0 / FrameRateHz));
            }

            long prevTick;
            QueryPerformanceCounter(out prevTick);
            long nextDeadline = prevTick + frameTicks;

            for (int f = 1; f <= RotateSnapFrames; f++)
            {
                if (IsSupersededOrForced(gen))
                {
                    LiftPinchClean(halfSep, angleRad);
                    return;
                }

                long nowTick;
                QueryPerformanceCounter(out nowTick);
                long waitTicks = nextDeadline - nowTick;
                if (waitTicks > 0)
                {
                    WaitUsec(timer, waitTicks * 1000000L / (long)_qpcFreq);
                }
                QueryPerformanceCounter(out nowTick);
                double dt = (nowTick - prevTick) / _qpcFreq;
                if (dt < DtMin) dt = DtMin;
                else if (dt > DtMax) dt = DtMax;
                prevTick = nowTick;
                nextDeadline += frameTicks;
                if (nextDeadline < nowTick) nextDeadline = nowTick + frameTicks;

                long scanUnits = (long)Math.Round(dt * 10000.0);
                if (scanUnits < 1) scanUnits = 1;

                double t = (double)f / (double)RotateSnapFrames;
                double eased = t * t * (3.0 - 2.0 * t);
                angleRad = totalRad * eased;

                AdvanceScanTimeSafe(scanUnits);
                SubmitTwoFingers(halfSep, angleRad, true);
            }

            LiftPinchClean(halfSep, angleRad);
        }

        private bool IsSupersededOrForced(long gen)
        {
            if (_disposed) return true;
            lock (_gate)
            {
                return (_generation != gen) || _forceCancel;
            }
        }

        private static double ClampDesktopOffset(double offset)
        {
            if (offset < DesktopMinOffset) return DesktopMinOffset;
            if (offset > DesktopMaxOffset) return DesktopMaxOffset;
            return offset;
        }

        private void BeginGestureFixedSafe()
        {
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp != null && ptp.IsConnected)
            {
                ptp.BeginGestureFixed();
            }
        }

        private void AdvanceScanTimeSafe(long units)
        {
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp != null && ptp.IsConnected)
            {
                ptp.AdvanceScanTimeExact(units);
            }
        }

        private void SubmitFourFingers(double offset, bool tipDown)
        {
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp == null || !ptp.IsConnected) return;
            int x0 = CenterX + (int)Math.Round((DesktopBaseRelX0 + offset) * VhfPtpClient.LogicalXPerHimetric);
            int x1 = CenterX + (int)Math.Round((DesktopBaseRelX1 + offset) * VhfPtpClient.LogicalXPerHimetric);
            int x2 = CenterX + (int)Math.Round((DesktopBaseRelX2 + offset) * VhfPtpClient.LogicalXPerHimetric);
            int x3 = CenterX + (int)Math.Round((DesktopBaseRelX3 + offset) * VhfPtpClient.LogicalXPerHimetric);

            _contacts4[0] = VhfPtpClient.MakeContact(0, tipDown, x0, CenterY);
            _contacts4[1] = VhfPtpClient.MakeContact(1, tipDown, x1, CenterY);
            _contacts4[2] = VhfPtpClient.MakeContact(2, tipDown, x2, CenterY);
            _contacts4[3] = VhfPtpClient.MakeContact(3, tipDown, x3, CenterY);

            int err;
            if (!ptp.SubmitFrame(_contacts4, DesktopFingerCount, 0, out err))
            {
                Log("PtpGestureSession 4-finger SubmitFrame failed err=" + err);
            }
        }

        private void SmoothReturnAndLift(IntPtr timer, long gen, double offset)
        {
            if (Math.Abs(offset) > 10.0)
            {
                double startOff = offset;
                int frames = (int)Math.Ceiling(Math.Abs(startOff) / 450.0);
                if (frames < 4) frames = 4;
                if (frames > CancelReturnFrames) frames = CancelReturnFrames;

                for (int i = 1; i <= frames; i++)
                {
                    if (IsSupersededOrForced(gen)) break;
                    double t = (double)i / (double)frames;
                    double eased = 1.0 - (1.0 - t) * (1.0 - t);
                    offset = startOff * (1.0 - eased);
                    AdvanceScanTimeSafe(NominalScanStepUnits);
                    SubmitFourFingers(offset, true);
                    WaitUsec(timer, (long)(1000000.0 / FrameRateHz));
                }
            }
            LiftDesktopClean(offset);
        }

        private void LiftDesktopClean(double offset)
        {
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp == null || !ptp.IsConnected) return;
            ptp.AdvanceScanTimeExact(NominalScanStepUnits);
            SubmitFourFingers(offset, false);
            Thread.Sleep(2);
            AdvanceScanTimeSafe(20);
            SubmitEmptySafe();
        }

        private void SubmitTwoFingers(double halfSep, double angleRad, bool tipDown)
        {
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp == null || !ptp.IsConnected) return;
            double dx = halfSep * Math.Cos(angleRad);
            double dy = halfSep * Math.Sin(angleRad);
            byte id0;
            lock (_gate) { id0 = _pinchBaseId; }
            byte id1 = (byte)(id0 + 1);

            int hidDx = (int)Math.Round(dx * VhfPtpClient.LogicalXPerHimetric);
            int hidDy = (int)Math.Round(dy * VhfPtpClient.LogicalYPerHimetric);
            int x0 = CenterX - hidDx;
            int y0 = CenterY - hidDy;
            int x1 = CenterX + hidDx;
            int y1 = CenterY + hidDy;

            _contacts2[0] = VhfPtpClient.MakeContact(id0, tipDown, x0, y0);
            _contacts2[1] = VhfPtpClient.MakeContact(id1, tipDown, x1, y1);

            int err;
            if (!ptp.SubmitFrame(_contacts2, 2, 0, out err))
            {
                Log("PtpGestureSession 2-finger SubmitFrame failed err=" + err);
            }
        }

        private void LiftPinchClean(double halfSep, double angleRad)
        {
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp == null || !ptp.IsConnected) return;
            ptp.AdvanceScanTimeExact(NominalScanStepUnits);
            SubmitTwoFingers(halfSep, angleRad, false);
            Thread.Sleep(2);
            AdvanceScanTimeSafe(20);
            SubmitEmptySafe();
        }

        private void SubmitEmptySafe()
        {
            try
            {
                IPtpTransport ptp = _sessionPtp ?? _ptp;
                if (ptp != null && ptp.IsConnected)
                {
                    int err;
                    ptp.SubmitFrame(_contacts2, 0, 0, out err);
                }
            }
            catch
            {
            }
        }

        private static bool IsForegroundChromium()
        {
            try
            {
                string name = AppMatcher.GetForegroundProcessName();
                if (string.IsNullOrEmpty(name)) return false;
                string lower = name.ToLowerInvariant();
                if (lower.EndsWith(".exe")) lower = lower.Substring(0, lower.Length - 4);
                return lower == "chrome"
                    || lower == "msedge"
                    || lower == "brave"
                    || lower == "vivaldi"
                    || lower == "opera"
                    || lower == "arc";
            }
            catch
            {
                return false;
            }
        }

        private void Log(string msg)
        {
            if (_log != null)
            {
                try { _log(msg); } catch { }
            }
        }

        private static IntPtr CreateTimer()
        {
            IntPtr h = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
            if (h == IntPtr.Zero)
            {
                h = CreateWaitableTimerExW(IntPtr.Zero, null, 0, TIMER_ALL_ACCESS);
            }
            return h;
        }

        private static void WaitUsec(IntPtr timer, long usec)
        {
            if (usec <= 0) return;
            if (timer != IntPtr.Zero)
            {
                long due = -usec * 10L;
                if (SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
                {
                    WaitForSingleObject(timer, 50);
                    return;
                }
            }
            Thread.Sleep((int)Math.Max(1L, usec / 1000L));
        }
    }
}
