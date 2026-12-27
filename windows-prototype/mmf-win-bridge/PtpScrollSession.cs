using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace MmfWinBridge
{
    /// <summary>
    /// Drives a CONTINUOUS two-finger Precision Touchpad pan session through
    /// \\.\\MmfVhfPtp so Windows 11 DirectManipulation produces genuine elastic
    /// rubber-band overscroll (Start Menu, WinUI/XAML, Edge) and inertial
    /// snap-back.
    ///
    /// Why this exists: SendInput(MOUSEEVENTF_WHEEL) only injects a LEGACY wheel
    /// message. Per Microsoft's DirectManipulation docs, overscroll/inertia is
    /// produced from a real touch manipulation and the bounce-back animation runs
    /// "after all contacts have been lifted". So a physical wheel tick must be
    /// replayed as two PTP contacts that go DOWN (TipSwitch=1, Confidence=1),
    /// stay HELD while they translate (streamed at ~120 Hz / 8 ms frames), and
    /// then lift cleanly (TipSwitch=0, then ContactCount=0) once the user stops
    /// scrolling. While the contacts are held past a content boundary the surface
    /// stretches; the clean lift triggers the snap-back + inertia.
    /// </summary>
    public sealed class PtpScrollSession : IDisposable
    {
        public delegate void LogFn(string msg);

        // Symmetric signed-16-bit-safe physical touchpad space in exact 0.01 mm (himetric)
        // units (matches HidDescriptor.h & VhfPtpClient):
        //   X: 0..200000 (2000 mm @ 16 counts/mm = 406.4 DPI = 0.16 HID counts/himetric)
        //   Y: 0..200000 (2000 mm @ 16 counts/mm = 406.4 DPI = 0.16 HID counts/himetric)
        // Logical coordinates stay strictly <= 32000 (signed-16-bit safe for every app).
        // All scroll physics (ScrollAnalyzer, MaxVel, DragCurve, pos, vel, _targetX, _targetY)
        // remain strictly in 0.01 mm physical units so scroll feel is 100% symmetric while a
        // single unbroken vertical or horizontal stroke spans >= 1,500 mm (~3.75+ s at 400 mm/s)
        // with ZERO mid-spin clutch lifts or edge curtain hits.
        private const int CenterX = 100000;
        private const int CenterY = 100000;
        // Two fingers sit 16 mm apart on X (1600 himetric -> 256 HID counts @ 16 counts/mm,
        // a clean margin above Windows' 10 mm minimum-separation aliasing threshold).
        private const int FingerSepHimetric = 1600;
        // Fingers pan inside [25 mm .. 1975 mm] on both Y and X (staying well clear of
        // Windows' 10-15 mm palm-rejection edge curtains on all four sides: with
        // FingerSepHimetric/2 = 800 = 8 mm, x1 >= 17 mm and x2 <= 1983 mm -> 17 mm palm margin).
        private const int PadMinY = 2500;
        private const int PadMaxY = 197500;
        private const int PadMinX = 2500;
        private const int PadMaxX = 197500;
        // Edge headroom reserved for a clean, velocity-preserving ballistic exit
        // step on lift. Active scrolling clamps inside [ActiveMin..ActiveMax],
        // keeping 250 units (2.5 mm) of physical pad space so lifting while
        // pinned NEVER emits a dead dy=0 && dx=0 exit frame.
        private const int EdgeHeadroom = 250;
        private const int ActiveMinY = PadMinY + EdgeHeadroom;
        private const int ActiveMaxY = PadMaxY - EdgeHeadroom;
        private const int ActiveMinX = PadMinX + EdgeHeadroom;
        private const int ActiveMaxX = PadMaxX - EdgeHeadroom;
        // Seamless velocity-preserving mid-spin clutch thresholds in physical 0.01 mm units.
        // Initial Y and X touchdowns are biased away from the travel direction so Stroke 1
        // gets >= 1,500 mm (171,350 himetric = ~4.28 s unbroken at MaxVel=40,000) while
        // keeping ~21,350 himetric (213.5 mm) of immediate reverse headroom on BOTH axes.
        // If a spin ever exceeds ~4.2 s, ClutchStart re-touches near the opposite safe side
        // (~181,350 himetric = ~4.53 s+).
        // Initial Y touchdowns now match X: 171,350 himetric (~1.71 m) forward headroom
        // plus 21,350 himetric (213.5 mm) immediate reverse headroom, eliminating the
        // S14 mid-spin [CLUTCH] while keeping quick back-and-forth scrolls clutch-free.
        private const double StartBiasHiY = 175000.0;
        private const double StartBiasLoY = 25000.0;
        private const double StartBiasHiX = 175000.0;
        private const double StartBiasLoX = 25000.0;
        private const double ClutchStartHiY = 140000.0;
        private const double ClutchStartLoY = 60000.0;
        private const double ClutchStartHiX = 185000.0;
        private const double ClutchStartLoX = 15000.0;
        // Trigger mid-spin clutch BEFORE touching ActiveMin/ActiveMax so the
        // spring cruises straight through at full velocity and emits a clean
        // ~625-unit ballistic exit step completely inside [PadMin..PadMax].
        private const double ClutchTriggerMargin = 900.0;
        // Within this band of the active boundary during continuous input, let
        // the spring chase the unclamped target so it maintains cruise velocity
        // instead of exponentially braking to 0 before clutching.
        private const double ClutchTargetUnclampBand = 6000.0;
        // Clean empty-report separation gap (~22 ms) between clutch gestures so
        // Windows DirectManipulation cleanly finishes stroke N before stroke N+1
        // opens with fresh contact IDs and a moving re-touch frame.
        private const long ClutchLiftGapUsec = 22000;
        // Require genuinely fresh active input (< 120 ms, tighter than IdleLiftMs)
        // and meaningful remaining backlog (>= 100 units) before clutching so
        // stale leftover overflow never triggers a phantom re-touch stroke.
        private const double ClutchFreshInputMs = 120.0;
        // Only carry a small bounded remainder across a clutch lift when input
        // arrived within <= 60 ms of the clutch decision; older overflow is discarded
        // so a brand-new wheel tick is required to continue into sid+1.
        private const double ClutchFreshCarryMs = 60.0;
        // Only start sid+1 if a brand-new input arrived after the clutch decision
        // or the most recent input is still fresh within <= 75 ms.
        private const double ClutchContinueFreshMs = 75.0;
        private const double ClutchMinBacklog = 100.0;
        // Tapered matched-velocity carry caps across consecutive same-direction
        // clutches so sustained max-speed spinning produces a smooth push instead
        // of violent bounce-grab-slam oscillation.
        private const double MaxClutchCarryVel = 26000.0;
        private const double MaxClutchCarryVel2 = 18000.0;
        private const double MaxClutchCarryVel3 = 12000.0;
        private const double MaxClutchCarryRemainder = 2500.0;
        private const double MaxClutchCarryRemainder2 = 1500.0;
        private const double MaxClutchCarryRemainder3 = 900.0;
        // Smooth velocity ramp over the first 4 frames after a clutch re-touch.
        private const int ClutchRampFrames = 4;
        private const double MaxClutchRampAccelPerFrame = 6000.0;
        // Hard per-frame displacement ceiling so VM scheduling jitter never
        // teleports contacts across the pad in a single frame.
        // 1050 u/frame = 10.5 mm/frame = 168 HID counts/frame @ 120 Hz.
        private const double MaxStepPerFrame = 1050.0;
        // Minimum stroke dwell (frames @ 120 Hz) before clutching again after
        // >= 2 consecutive same-direction clutches.
        private const int ConsecutiveClutchDwellFrames2 = 24;
        private const int ConsecutiveClutchDwellFrames3 = 36;
        // Safety fallback: max consecutive frames held pinned at ActiveMin/ActiveMax
        // while input keeps pushing outward (~400 ms at 120 Hz).
        private const int MaxEdgeHoldFrames = 48;
        // Windows 11 Precision Touchpad pan deadzone is ~3.15 mm (~315 himetric).
        // Priming a fresh (non-clutch) tiny sub-notch session up to 420 units
        // (4.2 mm) reliably clears the pan deadzone (~1.05 mm / ~15 px gentle
        // nudge) without tripling normal notches or 141x-boosting raw=2 nudges.
        // Single-tick primed sessions also suppress ballistic release so they
        // settle cleanly.
        private const double PtpPanBreakawayUnits = 420.0;

        // Idle failsafe for SmoothPanScroll held-pan mode (BeginPanHold/EndPanHold):
        // contacts stay planted past IdleLiftMs while the mouse button is held,
        // up to 5 s of complete inactivity.
        private const double PanHoldFailsafeMs = 5000.0;
        // Stationary zero-HID-delta dwell target (~50 ms at 120 Hz) before lifting
        // after an explicit stop (CancelPending / SettleWithoutMomentum / EndDirectFling)
        // so Windows DirectManipulation & Chromium VelocityTracker impart zero coast.
        private const int StopDwellFrames = 6;
        private const int MaxStopDwellFrames = 12;
        // Win32 ERROR_ACCESS_DENIED (UIPI / elevated foreground): non-fatal for PTP IOCTLs.
        private const int ErrorAccessDenied = 5;
        private const double RecentVelDecayTauMs = 80.0;

        // 120 Hz matches a real Precision Touchpad report rate and keeps ScanTime
        // deltas near 8 ms, which the PTP pan recognizer expects.
        private const double FrameRateHz = 120.0;
        // Two stationary frames (~16.7 ms) give Windows DirectManipulation rock-
        // solid 2-finger pan lock-on even on fine slow ticks.
        private const int BaselineFrames = 2;
        // End the gesture once the user has stopped feeding input for longer
        // than ScrollAnalyzer.TickIntervalMax (160 ms), so slow/medium continuous
        // wheel notches stay inside ONE held-contact session instead of lifting
        // and spawning ghost double-bang micro-sessions between notches.
        private const int IdleLiftMs = 190;
        // 2nd-order critically-damped spring: pos chases target, vel is the state
        // that makes velocity C^1 (continuous) across discrete notches so there
        // is NO per-frame sawtooth. Omega is the natural frequency (rad/s); a
        // critically-damped spring has damping = 2*omega and never overshoots.
        // Omega is raised to make the spring catch the target quickly so the
        // first motion lands fast (the old 14 rad/s reached ~63% of target in
        // ~71 ms and ~95% in ~210 ms, which read as laggy). 26 rad/s reaches
        // ~63% in ~38 ms and ~95% in ~115 ms, still critically damped (damping
        // = 2*omega) so there is zero overshoot. Stability: the integrator
        // below is semi-implicit Euler, which stays stable for a critically
        // damped spring well past omega*dt ~ 1; at 120 Hz the fastest preset
        // (Off = 42) gives omega*dt = 42/120 = 0.35, comfortably stable.
        // Smoothness-driven (set in ApplyConfig): Off = crisp/fast, Regular,
        // High = smoothest. Defaults to the High value to match _smoothness.
        private double _springOmega = 26.0;
        // Max pan speed (logical units/sec). Clamping VELOCITY (not per-frame
        // step) keeps the motion continuous: when a huge target is queued the
        // spring rides this ceiling smoothly instead of hitting the step cap and
        // recomputing velocity, which was the sawtooth source.
        // Pad is 320 mm wide (HID PhysicalMax 3200 counts, unit exp -2) across
        // 32000 logical units = 100 units/mm. A real human trackpad fast flick
        // tops out near ~0.7 m/s = ~70000 units/s. The old 120000 (1.2 m/s)
        // ceiling let every fast fling pin at MaxVel and cross the whole pad in
        // ~32 frames, so all fast flings looked identical (accelMax pinned at
        // 120000 in the live log). 75000 keeps velocity proportional to the true
        // fling speed: slow ticks (90 units) stay crisp, fast flicks scale up to
        // a realistic human ceiling without saturating. ~625 units/frame @120 Hz.
        // Rebalanced to 68,000 u/s (680 mm/s = 566.7 u/frame = 90.7 HID counts/frame
        // out of 32,000 @ 120 Hz). Paired with the lower ScrollAnalyzer post-scale
        // ceiling (1050 u/event), this keeps dropped units ~0% at both 50 tps and
        // 66.7 tps while matching a realistic human fast-flick ceiling (~0.68 m/s).
        private const double MaxVel = 68000.0;
        // Smooth acceleration cap per 120 Hz frame (units/s): responsive ramp into
        // fast flicks while leaving braking unclamped.
        private const double MaxAccelPerFrame = 26000.0;
        // Lift once the spring has essentially caught up: remaining distance and
        // velocity both below these thresholds (logical units, units/sec).
        private const double SettleDist = 1.0;
        private const double SettleVel = 40.0;
        // Cap the pending (queued) target to 22,000 himetric (220 mm on a 1,945 mm
        // virtual pad) so bursty fast-wheel ticks buffer cleanly without silent drops
        // while reversal snap-stop stays instant (AddPhysicsWheel clears opposing target).
        private const double MaxPendingY = 22000.0;
        private const double MaxPendingX = 22000.0;
        // Edge-start: begin the contacts at the trailing edge OPPOSITE the
        // initial scroll direction, so a scroll gets the WHOLE pad height as
        // continuous travel and can press hard against the far edge (rubber-band)
        // before it would ever run out of pad.
        private const double EdgeStartHiY = 197500.0; // scroll-up starts near top edge
        private const double EdgeStartLoY = 2500.0;   // scroll-down starts near bottom
        // Horizontal edge-start, symmetric with Y on the 2,000 x 2,000 mm pad.
        private const double EdgeStartHiX = 197500.0; // scroll-right
        private const double EdgeStartLoX = 2500.0;   // scroll-left
        // QPC dt clamp (seconds): cap spring integration dt at 16 ms (~2 frames)
        // for numerical stability, while ScanTime receives honest wall-clock elapsed
        // time clamped to [DtMin..ScanDtMax] (2..100 ms) so VM/IOCTL stalls never
        // inject fake 3x-5x DirectManipulation velocity spikes.
        private const double DtMin = 0.002;
        private const double DtMax = 0.016;
        private const double ScanDtMax = 0.100;
        // Clamped nominal ScanTime step (100us units) for lift/exit frames so
        // Dpos/DScanTime is never skewed by a VM stall or jitter.
        private const long MinExitScanDt = 70;
        private const long MaxExitScanDt = 95;

        // DragCurve glide tail. When the user stops feeding ticks while NOT
        // pinned at the pad edge, the spring's exit velocity is handed off to
        // Mac Mouse Fix's analytical DragCurve (ported in Curves.cs) so the
        // release coasts to a stop on the authentic deceleration curve instead
        // of the spring's own settle. v'(t) = -a*v(t)^b.
        //   DragCoefficient / DragExponent: the drag law. b=1 gives an
        //   exponential decay that is smooth and keeps velocity strictly
        //   monotonic (no reversals) through the whole tail.
        //   GlideStopSpeed: speed (logical units/sec) at which the glide ends
        //   and the fingers lift.
        //   GlideMinEntryVel: only glide when the spring's exit speed exceeds
        //   this; below it the fingers are essentially parked, so lift directly.
        // These four are CONFIG-DRIVEN (see ApplyConfig). They default to the
        // exact Mac Mouse Fix "High" inertia feel and are live-updated when the
        // Settings GUI applies a new Smoothness / InertiaStrength / MomentumArrest.
        //   DragCoefficient (a): base drag law coefficient. Higher a = crisper
        //     stop. Regular=23, High=40. InertiaStrength divides it so a longer
        //     glide (2.5x) lowers a and a crisp stop (0.25x) raises it.
        //   DragExponent (b): 1.0 (Regular, exponential) or 0.7 (High).
        //   GlideStopSpeed (vs): speed at which the glide ends and fingers lift.
        //   GlideMinEntryVel: only glide when the spring's exit speed exceeds it.
        private double DragCoefficient = 40.0;
        private double DragExponent = 0.7;
        private double GlideStopSpeed = 30.0;
        private double GlideMinEntryVel = 120.0;

        // Base drag coefficient for the active Smoothness preset, BEFORE the
        // InertiaStrength divide. Kept separate so a later InertiaStrength-only
        // change recomputes DragCoefficient from the right base.
        private double _baseDragCoefficient = 40.0;
        // InertiaStrength knob (0.25 .. 2.5). 1.0 = exact macOS feel.
        private double _inertiaStrength = 1.0;
        // Active smoothness / trackpad-sim / momentum-arrest state.
        private SmoothnessPreset _smoothness = SmoothnessPreset.High;
        private bool _trackpadSimulation = true;
        private MomentumArrestMode _momentumArrest = MomentumArrestMode.DirectionChange;

        // Deceleration-arrest detection: distinguish a REAL free-spin flywheel
        // catch (fast spin followed by >= 2 noticeably slower ticks before stop)
        // from a clean fast wheel flick that simply stops sending events.
        private const double FastSpinInterval = 0.060; // 60 ms EMA cadence threshold (~16.7 tps) so real notched human flicks (15-35 tps) arm _wasFastSpin
        private const double FastSpinSingleTickMax = 0.062; // > 62 ms single gap = intentional coast-down
        private const int FastSpinPeakTicks = 3; // >= 3 fast ticks before arming decel-arrest detection
        private const double FastSpinResetInterval = 0.030; // fast tick < 30 ms clears partial decel count
        private const double DecelArrestMinInterval = 0.045; // minimum slowing tick interval (45 ms)
        private const double DecelArrestRatio = 2.2; // slowing tick >= 2.2x EMA spin cadence
        private const double DecelArrestMaxInterval = 0.160; // >= 160 ms resets the streak
        private const int DecelArrestTicksRequired = 2; // >= 2 slowing ticks = real deceleration arrest
        // Soft deceleration pre-braking begins at 24 ms of silence after a real
        // deceleration arrest, while full hard-stop hold+lift fires at 95 ms.
        private const double PreBrakeIdleMs = 24.0;
        private const double PreBrakeDecayPerSec = 48.0;
        private const double HardStopIdleMs = 95.0;    // 95 ms silence after decel arrest -> hard stop
        // Ballistic lift window for TrackpadSimulation=On: 90 ms sits well above
        // 120/60/40 Hz spin cadences (8-25 ms) so continuous spins never split,
        // yet keeps a 25 ms (3-frame) safety margin above the 65 ms S16(b) pause
        // and below HardStopIdleMs (95 ms) so Deceleration arrest still wins.
        private const double FastFlickLiftMs = 90.0;
        // Multi-tick high-res swipe early ballistic lift (when no slowing ticks
        // have arrived) so tapered swipes do not drain to vel=0 over 190 ms.
        private const double HiResFlickLiftMs = 90.0;
        private const int HiResFlickMinEvents = 3;
        private const double HiResFlickMinPeakVel = 1200.0;
        private const double HiResFlickMinCurrentVel = 400.0;
        private static readonly double[] BrakeHardDecayFactors = new double[] { 0.55, 0.25, 0.08 };
        private const int BrakeHardHoldFrames = 7;

        // Sliding window of recent real wheel arrivals (under _gate) so ballistic
        // release velocity never exceeds actual recent wheel speed (prevents stale
        // backlog from launching a runaway 40,000 u/s fling after wheel coast-down).
        private const int RecentInputRingCap = 32;
        private const double RecentInputWindowSec = 0.100;
        private const double BallisticRecentVelMult = 1.35;
        private const double BallisticRecentVelMinFloor = 1200.0;
        // C1 soft-knee on the ballistic exit velocity at lift ONLY: medium flicks
        // (<= 14,000 u/s) pass 1:1, while a max 68,000 u/s flick compresses smoothly
        // to ~20,968 u/s (< MaxBallisticExitVel 22,000 < DirectManipulation's ~25,000).
        private const double BallisticExitSoftKnee = 14000.0;
        private const double MaxBallisticExitVel = 22000.0;
        private readonly long[] _recentInTicks = new long[RecentInputRingCap];
        private readonly double[] _recentInDx = new double[RecentInputRingCap];
        private readonly double[] _recentInDy = new double[RecentInputRingCap];
        private int _recentInHead;
        private int _recentInCount;
        private double _recentInputVelX;
        private double _recentInputVelY;

        // Monotonic QPC ticks of the previous AddPhysicsWheel input, the
        // EMA-smoothed inter-tick interval, and deceleration-arrest counters
        // used to separate real flywheel catches from clean fast flick releases.
        private long _prevInputTicks;
        private double _spinIntervalEma = 0.100;
        // False until tick #2 of a fresh spin streak seeds _spinIntervalEma from a
        // real inter-tick interval, so a multi-second idle gap is never stored as
        // the EMA (which previously kept _wasFastSpin false for 14+ ticks).
        private bool _spinEmaSeeded;
        private bool _wasFastSpin;
        private int _fastSpinTicks;
        private bool _fastSpinPeaked;
        private int _decelArrestTicks;
        private double _peakRecentVel;
        private volatile string _lastForegroundApp = "";

        // When TrackpadSimulation is off (or Smoothness != High) the release ends
        // cleanly with no long DragCurve tail. This factor shortens the glide
        // entry velocity so there is effectively no OS momentum handoff.
        private const double NoSimGlideStopSpeed = 400.0;

        private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
        private const uint TIMER_ALL_ACCESS = 0x1F0003;
        // Fixed ScanTime increment per streamed frame, in 100us units.
        // 120 Hz -> 8.333 ms -> ~83 units. A steady increment makes the host see
        // a perfectly uniform digitizer cadence (the real fix for jitter).
        private const long ScanStepUnits = 83;

        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);
        [DllImport("kernel32.dll")] private static extern bool QueryPerformanceCounter(out long c);
        [DllImport("kernel32.dll")] private static extern bool QueryPerformanceFrequency(out long f);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWaitableTimerExW(IntPtr a, string n, uint f, uint acc);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetWaitableTimer(IntPtr h, ref long due, int period, IntPtr r, IntPtr arg, bool resume);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        private volatile IPtpTransport _ptp;
        private volatile IPtpTransport _sessionPtp;
        private readonly LogFn _log;

        private readonly object _gate = new object();
        private Thread _pump;
        private volatile bool _stop;
        private volatile bool _disposed;
        // Persistent pump: created once, parked on _wake between gestures instead
        // of spawning a new Thread per gesture inside the WH_MOUSE_LL callback.
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly ManualResetEvent _idleEvent = new ManualResetEvent(true);
        private volatile bool _started;
        private volatile bool _preemptRequested;
        private volatile bool _transportDetached;
        private int _stopInertiaQueued;

        private void SignalWakeSafe()
        {
            if (_disposed) return;
            try { _wake.Set(); }
            catch (ObjectDisposedException) { }
        }

        private bool _active;
        private double _targetY;
        private double _targetX;
        // Direct-fling pass-through mode for SmoothPanScroll release inertia:
        // streams DragInertiaEngine's already-smooth DragCurve frames directly onto
        // the held 2-finger contacts with zero spring double-filtering and zero 2nd
        // glide or OS ballistic snap at lift.
        private bool _directFlingActive;
        private bool _directFlingEnded;
        private bool _suppressReleaseMomentum;
        private volatile bool _panHoldActive;
        private long _panHoldLastActivityTicks;
        private double _directFlingDx;
        private double _directFlingDy;
        // Stationary HID tracking for the current session (updated on successful tip=true Submit).
        private int _zeroHidFrames;
        private bool _hasLastHid;
        private int _lastHidX1;
        private int _lastHidY1;
        private int _lastHidX2;
        private int _lastHidY2;
        private long _lastAccessDeniedLogTicks;
        // Direction-reversal flags set by AddPhysicsWheel and consumed by the
        // pump at the top of a frame: when the user flips scroll direction the
        // stale opposing velocity/backlog on that axis is zeroed so the reversal
        // feels crisp and instant (like macOS) WITHOUT lifting the fingers.
        private bool _reverseX;
        private bool _reverseY;
        // Monotonic timestamp (QPC ticks) of the last input, for the idle check.
        private long _lastInputTicks;
        // Cached QPC frequency (ticks/sec) so AddPhysicsWheel can convert input
        // intervals to seconds without a kernel call on every event.
        private double _qpcFreqCached;
        private int _submitted;
        private int _failed;
        // Mid-spin clutch state (protected by _gate): carries fresh opposite-side
        // start position and velocity into the next stroke without losing
        // remaining _targetX/_targetY backlog.
        private bool _clutchPending;
        private double _clutchStartY = double.NaN;
        private double _clutchStartX = double.NaN;
        private double _clutchCarryVelY;
        private double _clutchCarryVelX;
        private int _clutchCycleCount;
        private long _clutchDecisionTicks;
        private int _consecutiveClutches;
        private int _lastClutchDirY;
        private int _lastClutchDirX;
        // Alternated per clutch stroke (0/1 <-> 2/3, legal under HidDescriptor
        // ContactId max=15) so rapid re-touches never alias in the host stack.
        private byte _contactBaseId;
        // Health: trips false if the pump throws or IOCTLs fail repeatedly, so
        // the hook stops swallowing wheel events and scrolling falls back to
        // native pass-through instead of dying.
        private volatile bool _healthy = true;
        private int _consecutiveIoFail;
        // Raw-delta and input-vs-output accounting for the current session
        // (reset at session start).
        private int _rawEventCount;
        private double _rawMin;
        private double _rawMax;
        private double _inRawSum;
        private double _inUnitsTotal;
        private double _droppedUnits;
        private int _outFrames;
        private double _outUnitsTotal;
        private int _ioctlFailSession;
        private double _maxIoctlMs;
        private double _qpcFreqIo;

        public PtpScrollSession(IPtpTransport ptp, LogFn log)
        {
            _ptp = ptp;
            _transportDetached = (ptp == null);
            _log = log;
            // Pre-warm the persistent pump so the FIRST scroll of the session
            // does not pay the thread-spawn cost on its critical path (that
            // spawn ran lazily inside the WH_MOUSE_LL callback on first input).
            // The pump thread is IsBackground = true (see EnsurePump), so a
            // parked pump never blocks process exit during --physics-test or
            // --cid-probe. Guard on a live connection so a session constructed
            // without a connected driver never spawns a pump at all.
            if (ptp != null && ptp.IsConnected) EnsurePump();
        }

        public bool Healthy { get { return _healthy; } }

        /// <summary>
        /// Safely stops any active scroll session and swaps the underlying PTP
        /// transport without tearing down the persistent pump thread.
        /// Pass null to detach when switching to SmoothWheel fallback.
        /// </summary>
        public void SetTransport(IPtpTransport transport)
        {
            if (_disposed) return;
            if (transport == null)
            {
                _transportDetached = true;
            }
            PreemptAndWaitIdle(300);
            lock (_gate)
            {
                _ptp = transport;
                _transportDetached = (transport == null);
                _healthy = true;
                _consecutiveIoFail = 0;
                ResetGestureStateLocked();
            }
            if (transport != null && transport.IsConnected)
            {
                EnsurePump();
            }
            if (transport != null)
            {
                ClearPreempt();
            }
        }

        public bool IsPumpAlive
        {
            get
            {
                Thread p = _pump;
                return !_started || (p != null && p.IsAlive);
            }
        }

        /// <summary>
        /// Re-arm a session that went unhealthy (sustained IOCTL failures or a
        /// pump exception) so PTP scrolling can resume WITHOUT restarting the
        /// process. Clears the health latch and the stuck active/pending state,
        /// and respawns the pump thread if it exited. Called when the Settings
        /// GUI applies a config change (e.g. the user toggles scroll mode), which
        /// is the recovery action users reach for when scrolling wedges. Safe to
        /// call when already healthy: it is then a cheap no-op on live state.
        /// </summary>
        public void Rearm()
        {
            if (_stop || _disposed) return; // disposed; never revive

            // Live healthy session: never clobber an in-flight pump's _active /
            // _targetX/Y / _panHoldActive state. A running pump that is healthy
            // and not being preempted needs no recovery, so this is a true no-op.
            Thread p = _pump;
            if (_healthy && _started && p != null && p.IsAlive && !_preemptRequested)
            {
                return;
            }

            if (!_transportDetached)
            {
                _preemptRequested = false;
            }
            // Unhealthy / torn-down recovery: stop and drain any in-flight pump
            // before resetting state so we never race a live PumpLoop frame.
            PreemptAndWaitIdle(300);
            lock (_gate)
            {
                _healthy = true;
                _consecutiveIoFail = 0;
                // Drop any stuck gesture state so the next real wheel event
                // starts a clean session instead of resuming a wedged one.
                ResetGestureStateLocked();
            }
            // Respawn the pump if a prior exception tore it down (_started is
            // cleared by the PumpLoop catch, so EnsurePump will build a new one).
            if (!_transportDetached)
            {
                _preemptRequested = false;
                EnsurePump();
                SignalWakeSafe();
            }
        }

        /// <summary>
        /// Live-apply a config snapshot. Thread-safe. Wires Smoothness (drag law
        /// + base step duration), TrackpadSimulation (whether the release hands
        /// off to a long DragCurve glide), InertiaStrength (scales the effective
        /// drag coefficient and glide entry so 0.25x stops almost instantly and
        /// 2.5x glides long), and MomentumArrest (Off / DirectionChange /
        /// Deceleration) into the live spring + glide engine. Safe to call at any
        /// time; it never touches an in-flight contact, only the parameters the
        /// next frame reads.
        /// </summary>
        public void ApplyConfig(MmfConfig cfg)
        {
            if (cfg == null) return;
            lock (_gate)
            {
                _smoothness = cfg.Smoothness;
                _trackpadSimulation = cfg.TrackpadSimulation;
                _momentumArrest = cfg.MomentumArrest;
                _inertiaStrength = ClampInertia(cfg.InertiaStrength);
                // Deceleration arrest state is meaningless outside Hard Stop mode:
                // clear it on any switch away so a stale count never blocks the
                // next flick's ballistic handoff in DirectionChange / Off.
                if (_momentumArrest != MomentumArrestMode.Deceleration)
                {
                    _decelArrestTicks = 0;
                }

                // Drag law per Smoothness preset (exact macOS DragCurve params).
                if (_smoothness == SmoothnessPreset.Regular)
                {
                    // LowInertia: a=23, b=1.0, vs=30.
                    _baseDragCoefficient = 23.0;
                    DragExponent = 1.0;
                    GlideStopSpeed = 30.0;
                    // Snappier than High; still critically damped.
                    _springOmega = 32.0;
                }
                else if (_smoothness == SmoothnessPreset.Off)
                {
                    // No long tail: a very crisp exponential decay with a high
                    // stop speed so the fingers lift almost immediately.
                    _baseDragCoefficient = 60.0;
                    DragExponent = 1.0;
                    GlideStopSpeed = NoSimGlideStopSpeed;
                    // Crispest spring: omega*dt = 42/120 = 0.35, stable.
                    _springOmega = 42.0;
                }
                else
                {
                    // High / High+trackpadSim: a=40, b=0.7, vs=30.
                    _baseDragCoefficient = 40.0;
                    DragExponent = 0.7;
                    GlideStopSpeed = 30.0;
                    // Smoothest of the three, still ~2x faster than the old 14.
                    _springOmega = 26.0;
                }

                // InertiaStrength scales the effective drag: effectiveA = baseA /
                // strength. 0.25x -> 4x coefficient (crisp near-instant stop);
                // 2.5x -> 0.4x coefficient (long smooth glide). Clamp to keep the
                // DragCurve solver well-conditioned (coefficient must stay > 0).
                double a = _baseDragCoefficient / _inertiaStrength;
                if (a < 1.0) a = 1.0;
                DragCoefficient = a;

                // Disable the DragCurve glide tail only when Smoothness is Off
                // or TrackpadSimulation is disabled. Both High (a=40, b=0.7)
                // and Regular (a=23, b=1.0, LowInertia) get genuine macOS
                // smooth glide inertia.
                if (_smoothness == SmoothnessPreset.Off || !_trackpadSimulation)
                {
                    GlideStopSpeed = NoSimGlideStopSpeed;
                    GlideMinEntryVel = 100000.0; // effectively disables the glide tail
                }
                else
                {
                    GlideMinEntryVel = 120.0 / _inertiaStrength;
                    if (GlideMinEntryVel < 40.0) GlideMinEntryVel = 40.0;
                }
            }
        }

        private static double ClampInertia(double v)
        {
            if (v < 0.25) return 0.25;
            if (v > 2.5) return 2.5;
            return v;
        }

        /// <summary>
        /// Zero ALL gesture/spin/decel/clutch state so the next wheel event starts
        /// a clean session. Caller MUST hold _gate. Shared by SetTransport, Reset,
        /// and Rearm's unhealthy-recovery path so these never drift apart.
        /// </summary>
        private void ResetGestureStateLocked()
        {
            _active = false;
            _targetX = 0.0;
            _targetY = 0.0;
            _directFlingActive = false;
            _directFlingEnded = false;
            _suppressReleaseMomentum = false;
            _panHoldActive = false;
            _panHoldLastActivityTicks = 0;
            _directFlingDx = 0.0;
            _directFlingDy = 0.0;
            _reverseX = false;
            _reverseY = false;
            _clutchPending = false;
            _clutchStartY = double.NaN;
            _clutchStartX = double.NaN;
            _clutchCarryVelY = 0.0;
            _clutchCarryVelX = 0.0;
            _clutchDecisionTicks = 0;
            _consecutiveClutches = 0;
            _lastClutchDirY = 0;
            _lastClutchDirX = 0;
            _prevInputTicks = 0;
            _spinIntervalEma = 0.100;
            _spinEmaSeeded = false;
            _wasFastSpin = false;
            _fastSpinTicks = 0;
            _fastSpinPeaked = false;
            _decelArrestTicks = 0;
            _peakRecentVel = 0.0;
            ClearRecentInputAllLocked();
        }

        /// <summary>
        /// Reset live gesture state without tearing down the pump: drops any
        /// pending pan target, stale reversal flags, and fast-spin tracking so
        /// the next wheel event starts a clean session. Thread-safe.
        /// </summary>
        public void Reset()
        {
            lock (_gate)
            {
                ResetGestureStateLocked();
            }
        }

        public void SetForegroundAppName(string appName)
        {
            _lastForegroundApp = appName ?? "";
        }

        /// <summary>
        /// Sample the LIVE deceleration (HybridCurve / DragCurve) for the given
        /// config so the UI can plot the release glide. Returns `samples`
        /// normalized position values in [0,1] over the full glide duration,
        /// using the same DragCurve the engine builds at release (drag law per
        /// Smoothness, effective coefficient scaled by InertiaStrength). The last
        /// sample is 1.0 (fully decayed). For Off / trackpad-sim-off the curve is
        /// a near-instant step.
        /// </summary>
        public static double[] SampleDecayCurve(MmfConfig cfg, int samples)
        {
            if (samples < 2) samples = 2;
            double[] outv = new double[samples];

            // Resolve the same drag law ApplyConfig would.
            SmoothnessPreset smooth = cfg != null ? cfg.Smoothness : SmoothnessPreset.High;
            bool sim = cfg == null || cfg.TrackpadSimulation;
            double strength = cfg != null ? ClampInertia(cfg.InertiaStrength) : 1.0;

            double baseA;
            double b;
            double vs;
            if (smooth == SmoothnessPreset.Regular)
            {
                baseA = 23.0; b = 1.0; vs = 30.0;
            }
            else if (smooth == SmoothnessPreset.Off)
            {
                baseA = 60.0; b = 1.0; vs = NoSimGlideStopSpeed;
            }
            else
            {
                baseA = 40.0; b = 0.7; vs = 30.0;
            }
            if (smooth == SmoothnessPreset.Off || !sim)
            {
                // No momentum handoff: model a near-instant step decay.
                vs = NoSimGlideStopSpeed;
            }

            double a = baseA / strength;
            if (a < 1.0) a = 1.0;

            // Representative release speed (logical units/sec) scaled by inertia
            // so a stronger setting visibly glides longer. Must exceed vs for the
            // DragCurve contract.
            double v0 = (vs + 1200.0) * strength;
            if (v0 <= vs) v0 = vs + 1.0;

            DragCurve curve;
            try
            {
                curve = new DragCurve(a, b, v0, vs);
            }
            catch (Exception)
            {
                // Degenerate inputs -> flat step.
                for (int i = 0; i < samples; i++) outv[i] = 1.0;
                outv[0] = 0.0;
                return outv;
            }

            for (int i = 0; i < samples; i++)
            {
                double tUnit = (double)i / (double)(samples - 1);
                double d = curve.Evaluate(tUnit); // signed normalized distance
                if (d < 0.0) d = -d;
                if (d > 1.0) d = 1.0;
                outv[i] = d;
            }
            return outv;
        }

        /// <summary>
        /// Feed a vertical wheel movement. rawDelta is in raw WM_MOUSEWHEEL units
        /// (120 = one notch; high-resolution devices send larger values).
        /// Positive WM_MOUSEWHEEL = scroll up = fingers move down the pad
        /// (increasing Y). perUnitGain maps one raw unit to logical travel.
        /// </summary>
        public void AddWheel(double rawDelta, double perUnitGain)
        {
            lock (_gate)
            {
                double a = Math.Abs(rawDelta);
                if (_rawEventCount == 0) { _rawMin = a; _rawMax = a; }
                else { if (a < _rawMin) _rawMin = a; if (a > _rawMax) _rawMax = a; }
                _inRawSum += rawDelta;
            }
            AddDelta(0.0, rawDelta * perUnitGain);
        }

        public void AddWheelHorizontal(double rawDelta, double perUnitGain)
        {
            AddDelta(rawDelta * perUnitGain, 0.0);
        }

        /// <summary>
        /// Immediately signal a direction reversal on an axis even when a
        /// sub-notch hi-res wheel event (e.g. raw=-8) did not yet emit travel.
        /// Clears stale opposing backlog and arms the spring velocity reset on
        /// the next frame so reversals feel instant without lifting contacts.
        /// </summary>
        public void NotifyDirectionChange(bool isHorizontal)
        {
            if (_disposed) return;
            lock (_gate)
            {
                if (!_active) return;
                if (isHorizontal)
                {
                    _reverseX = true;
                    ClearRecentInputAxisLocked(true);
                    if (_targetX != 0.0)
                    {
                        _droppedUnits += Math.Abs(_targetX);
                        _targetX = 0.0;
                    }
                }
                else
                {
                    _reverseY = true;
                    ClearRecentInputAxisLocked(false);
                    if (_targetY != 0.0)
                    {
                        _droppedUnits += Math.Abs(_targetY);
                        _targetY = 0.0;
                    }
                }
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Feed a physics-smoothed scroll delta already expressed in logical pad
        /// units. Legacy 3-argument overload kept for compatibility.
        /// </summary>
        public void AddPhysicsWheel(double dxUnits, double dyUnits, bool directionChanged)
        {
            AddPhysicsWheel(dxUnits, dyUnits, directionChanged, 0);
        }

        /// <summary>
        /// Feed a physics-smoothed scroll delta already expressed in logical pad
        /// units (the Mac-Mouse-Fix momentum/acceleration stage produces these),
        /// along with the originating raw WM_MOUSEWHEEL delta for accurate
        /// input-vs-output logging.
        /// </summary>
        public void AddPhysicsWheel(double dxUnits, double dyUnits, bool directionChanged, int rawDelta)
        {
            long now;
            QueryPerformanceCounter(out now);
            double qpf2 = _qpcFreqCached;
            if (qpf2 <= 0.0) { long f; QueryPerformanceFrequency(out f); qpf2 = f > 0 ? f : 10000000.0; _qpcFreqCached = qpf2; }
            if (Math.Abs(dxUnits) < 0.001 && Math.Abs(dyUnits) < 0.001)
            {
                if (directionChanged)
                {
                    lock (_gate)
                    {
                        if (_active)
                        {
                            _reverseY = true;
                            _reverseX = true;
                        }
                    }
                }
                return;
            }
            double addedAbs = Math.Abs(dxUnits) + Math.Abs(dyUnits);
            lock (_gate)
            {
                // Fresh wheel input immediately exits SmoothPanScroll direct-fling & pan-hold modes.
                _directFlingActive = false;
                _directFlingEnded = false;
                _suppressReleaseMomentum = false;
                _panHoldActive = false;
                _panHoldLastActivityTicks = 0;
                _directFlingDx = 0.0;
                _directFlingDy = 0.0;
                if (directionChanged)
                {
                    if (dxUnits != 0.0)
                    {
                        if (_active) _reverseX = true;
                        ClearRecentInputAxisLocked(true);
                        if (_targetX != 0.0 && Math.Sign(_targetX) != Math.Sign(dxUnits))
                        {
                            _droppedUnits += Math.Abs(_targetX);
                            _targetX = 0.0;
                        }
                    }
                    if (dyUnits != 0.0)
                    {
                        if (_active) _reverseY = true;
                        ClearRecentInputAxisLocked(false);
                        if (_targetY != 0.0 && Math.Sign(_targetY) != Math.Sign(dyUnits))
                        {
                            _droppedUnits += Math.Abs(_targetY);
                            _targetY = 0.0;
                        }
                    }
                    _fastSpinTicks = 0;
                    _fastSpinPeaked = false;
                    _decelArrestTicks = 0;
                    _spinEmaSeeded = false;
                    _peakRecentVel = 0.0;
                }
                RecordRecentInputLocked(now, dxUnits, dyUnits, qpf2);
                double recentMagNow = Math.Max(Math.Abs(_recentInputVelX), Math.Abs(_recentInputVelY));
                if (recentMagNow > _peakRecentVel) _peakRecentVel = recentMagNow;
                _targetX += dxUnits;
                _targetY += dyUnits;
                if (_targetX > MaxPendingX) { _droppedUnits += (_targetX - MaxPendingX); _targetX = MaxPendingX; }
                else if (_targetX < -MaxPendingX) { _droppedUnits += (-MaxPendingX - _targetX); _targetX = -MaxPendingX; }
                if (_targetY > MaxPendingY) { _droppedUnits += (_targetY - MaxPendingY); _targetY = MaxPendingY; }
                else if (_targetY < -MaxPendingY) { _droppedUnits += (-MaxPendingY - _targetY); _targetY = -MaxPendingY; }
                // Track raw input stats accurately (fixes rawEvents=0 bug).
                double rawAbs = Math.Abs((double)rawDelta);
                if (rawDelta != 0)
                {
                    if (_rawEventCount == 0) { _rawMin = rawAbs; _rawMax = rawAbs; }
                    else { if (rawAbs < _rawMin) _rawMin = rawAbs; if (rawAbs > _rawMax) _rawMax = rawAbs; }
                    _inRawSum += rawDelta;
                }
                _rawEventCount++;
                _inUnitsTotal += addedAbs;

                if (_prevInputTicks != 0)
                {
                    double interval = (now - _prevInputTicks) / qpf2;
                    if (interval < 0.0) interval = 0.0;
                    if (directionChanged || interval >= DecelArrestMaxInterval)
                    {
                        // Fresh streak start (direction flip or multi-second idle
                        // gap): do NOT poison the EMA with the raw idle interval.
                        // Defer seeding to tick #2 of the new streak instead.
                        _spinEmaSeeded = false;
                        _fastSpinTicks = 0;
                        _fastSpinPeaked = false;
                        _decelArrestTicks = 0;
                    }
                    else if (!_spinEmaSeeded)
                    {
                        // Tick #2 of a fresh streak: seed from the first real
                        // inter-tick interval and immediately evaluate fast-spin.
                        double seed = interval;
                        if (seed < 0.005) seed = 0.005;
                        else if (seed > DecelArrestMaxInterval) seed = DecelArrestMaxInterval;
                        _spinIntervalEma = seed;
                        _spinEmaSeeded = true;
                        if (_spinIntervalEma < FastSpinInterval && interval < FastSpinResetInterval)
                        {
                            _fastSpinTicks++;
                            if (_fastSpinTicks >= FastSpinPeakTicks) _fastSpinPeaked = true;
                        }
                    }
                    else
                    {
                        if (_fastSpinPeaked && interval >= Math.Max(DecelArrestMinInterval, _spinIntervalEma * DecelArrestRatio))
                        {
                            _decelArrestTicks++;
                        }
                        else if (interval < FastSpinResetInterval)
                        {
                            _decelArrestTicks = 0;
                        }
                        double clamped = interval;
                        if (clamped < 0.005) clamped = 0.005;
                        else if (clamped > DecelArrestMaxInterval) clamped = DecelArrestMaxInterval;
                        _spinIntervalEma = _spinIntervalEma * 0.65 + clamped * 0.35;
                        if (_spinIntervalEma < FastSpinInterval && interval < FastSpinResetInterval)
                        {
                            _fastSpinTicks++;
                            if (_fastSpinTicks >= FastSpinPeakTicks) _fastSpinPeaked = true;
                        }
                    }
                    _wasFastSpin = _spinEmaSeeded && (_spinIntervalEma < FastSpinInterval) && (interval < FastSpinSingleTickMax);
                }
                _prevInputTicks = now;
                _lastInputTicks = now;
                if (!_active && _healthy) _active = true;
            }
            if (_disposed) return;
            if (!_healthy) ScrollDebugLog.WarnUnhealthy("add_physics_wheel");
            else if (_started && _pump != null && !_pump.IsAlive) ScrollDebugLog.WarnPumpDead("add_physics_wheel");
            EnsurePump();
            SignalWakeSafe();
        }

        /// <summary>Feed a raw held-contact delta in logical units (middle-drag).</summary>
        public void AddDelta(double dx, double dy)
        {
            if (_disposed) return;
            // Keep this path allocation-free and non-blocking: it runs inside the
            // WH_MOUSE_LL callback. The lock is a tiny critical section (two adds
            // + clamp); the pump thread does every IOCTL.
            // Zero-motion guard (see AddPhysicsWheel): never wake the pump or
            // mark the session active for a frame with no pan delta, or the
            // pump emits a zero-motion 2-finger down/up that Windows reads as a
            // right-click. This also covers AddWheel/AddWheelHorizontal, which
            // both funnel through here.
            if (Math.Abs(dx) < 0.001 && Math.Abs(dy) < 0.001) return;
            long now;
            QueryPerformanceCounter(out now);
            double qpfDelta = _qpcFreqCached;
            if (qpfDelta <= 0.0) { long f; QueryPerformanceFrequency(out f); qpfDelta = f > 0 ? f : 10000000.0; _qpcFreqCached = qpfDelta; }
            double addedAbs = Math.Abs(dx) + Math.Abs(dy);
            lock (_gate)
            {
                _directFlingActive = false;
                _directFlingEnded = false;
                _suppressReleaseMomentum = false;
                _directFlingDx = 0.0;
                _directFlingDy = 0.0;
                RecordRecentInputLocked(now, dx, dy, qpfDelta);
                _targetX += dx;
                _targetY += dy;
                // Clamp the backlog so a flood of large high-resolution deltas
                // can't queue a huge pan that then jerks across the pad.
                if (_targetX > MaxPendingX) _targetX = MaxPendingX;
                else if (_targetX < -MaxPendingX) _targetX = -MaxPendingX;
                if (_targetY > MaxPendingY) _targetY = MaxPendingY;
                else if (_targetY < -MaxPendingY) _targetY = -MaxPendingY;
                // P1-6 fix: track event/unit counts for AddDelta (SmoothPanScroll,
                // AddWheelHorizontal) so ballistic release is not suppressed by snapRawN==0.
                _rawEventCount++;
                _inUnitsTotal += addedAbs;
                _lastInputTicks = now;
                if (_panHoldActive) _panHoldLastActivityTicks = now;
                if (!_active && _healthy) _active = true;
            }
            // Wake the persistent pump (lazily created on first use). Signaling is
            // cheap and non-blocking, safe from the WH_MOUSE_LL callback.
            EnsurePump();
            SignalWakeSafe();
        }

        /// <summary>
        /// Marks the start of a SmoothPanScroll held-pan drag. While held (with a
        /// 5 s idle failsafe), contacts stay planted instead of auto-lifting after
        /// IdleLiftMs (190 ms), trackpadBallistic is suppressed, and wheel-scroll
        /// breakaway priming (420 units) is skipped so gentle drags stay 1:1.
        /// </summary>
        public void BeginPanHold()
        {
            if (_disposed) return;
            long now;
            QueryPerformanceCounter(out now);
            lock (_gate)
            {
                _panHoldActive = true;
                _panHoldLastActivityTicks = now;
            }
        }

        /// <summary>
        /// Marks the end of a SmoothPanScroll held-pan drag so normal settle/lift
        /// resumes (call BeginDirectFling() for DragCurve inertia or
        /// SettleWithoutMomentum() for a zero-coast stop).
        /// </summary>
        public void EndPanHold()
        {
            if (_disposed) return;
            lock (_gate)
            {
                _panHoldActive = false;
                _panHoldLastActivityTicks = 0;
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Switches the currently held 2-finger pan contacts into direct-fling mode
        /// for SmoothPanScroll release inertia (exact macOS DragCurve without double
        /// spring filtering or a second RunGlide / ballistic release).
        /// </summary>
        public void BeginDirectFling()
        {
            if (_disposed) return;
            long now;
            QueryPerformanceCounter(out now);
            lock (_gate)
            {
                _panHoldActive = false;
                _panHoldLastActivityTicks = 0;
                _directFlingActive = true;
                _directFlingEnded = false;
                _suppressReleaseMomentum = true;
                _directFlingDx = 0.0;
                _directFlingDy = 0.0;
                _lastInputTicks = now;
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Streams one 120 Hz DragInertiaEngine fling delta directly onto the active
        /// 2-finger pan contacts (bypassing the 2nd-order spring).
        /// </summary>
        public void AddDirectFlingDelta(double dx, double dy)
        {
            if (_disposed) return;
            if (double.IsNaN(dx) || double.IsInfinity(dx)) dx = 0.0;
            if (double.IsNaN(dy) || double.IsInfinity(dy)) dy = 0.0;
            if (Math.Abs(dx) < 1e-4 && Math.Abs(dy) < 1e-4) return;
            long now;
            QueryPerformanceCounter(out now);
            double addedAbs = Math.Abs(dx) + Math.Abs(dy);
            lock (_gate)
            {
                if (!_directFlingActive) return;
                _directFlingDx += dx;
                _directFlingDy += dy;
                _rawEventCount++;
                _inUnitsTotal += addedAbs;
                _lastInputTicks = now;
                if (!_active && _healthy) _active = true;
            }
            EnsurePump();
            SignalWakeSafe();
        }

        /// <summary>
        /// Signals that the external SmoothPanScroll DragCurve fling finished cleanly
        /// so the held 2-finger contacts lift immediately with zero extra coast.
        /// </summary>
        public void EndDirectFling()
        {
            if (_disposed) return;
            lock (_gate)
            {
                if (_directFlingActive)
                {
                    _directFlingEnded = true;
                }
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Tells an active SmoothPanScroll session to finish any tiny remaining live
        /// drag displacement and lift cleanly with ZERO OS ballistic snap or RunGlide
        /// (prevents accidental reverse flings after deliberate stops / Fitts settles).
        /// </summary>
        public void SettleWithoutMomentum()
        {
            if (_disposed) return;
            lock (_gate)
            {
                _panHoldActive = false;
                _panHoldLastActivityTicks = 0;
                _directFlingActive = false;
                _directFlingEnded = false;
                _directFlingDx = 0.0;
                _directFlingDy = 0.0;
                _suppressReleaseMomentum = true;
            }
            SignalWakeSafe();
        }

        // Clear any pending pan target so the active session settles and lifts
        // cleanly on the next frames. Used when Ctrl is pressed (zoom) so trailing
        // pan frames do not fight the zoom gesture. Does NOT kill the pump.
        public void CancelPending()
        {
            if (_disposed) return;
            lock (_gate)
            {
                _panHoldActive = false;
                _panHoldLastActivityTicks = 0;
                _targetX = 0.0;
                _targetY = 0.0;
                _directFlingActive = false;
                _directFlingEnded = false;
                _directFlingDx = 0.0;
                _directFlingDy = 0.0;
                _suppressReleaseMomentum = true;
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Stops any active or pending scroll/direct-fling immediately with zero
        /// coast. Non-blocking and safe to call from WH_MOUSE_LL / any thread.
        /// If contacts are already lifted while OS inertia is coasting, offloads
        /// ptp.StopInertia() onto the ThreadPool so the hook thread never blocks
        /// on SessionLock or HID catch-tap sleeps.
        /// </summary>
        public void StopNow()
        {
            if (_disposed) return;
            bool wasActive;
            IPtpTransport ptp;
            lock (_gate)
            {
                wasActive = _active;
                // Capture the transport under _gate so we never race SetTransport
                // swapping _ptp out from under us between the lock and the queue.
                ptp = _ptp;
                _panHoldActive = false;
                _panHoldLastActivityTicks = 0;
                _targetX = 0.0;
                _targetY = 0.0;
                _directFlingActive = false;
                _directFlingEnded = false;
                _directFlingDx = 0.0;
                _directFlingDy = 0.0;
                // Only suppress release momentum when we actually interrupted a
                // live gesture. Suppressing on an idle StopNow would poison the
                // very next flick (it would lift with no ballistic handoff).
                _suppressReleaseMomentum = wasActive;
            }
            SignalWakeSafe();
            if (!wasActive)
            {
                if (ptp != null && ptp.IsConnected
                    && Interlocked.CompareExchange(ref _stopInertiaQueued, 1, 0) == 0)
                {
                    bool queued = false;
                    try
                    {
                        queued = ThreadPool.QueueUserWorkItem(delegate
                        {
                            try
                            {
                                IPtpTransport p = _ptp;
                                if (_disposed || p == null || !ReferenceEquals(p, ptp) || !p.IsConnected)
                                {
                                    return;
                                }
                                object sessionLock = p.SessionLock;
                                if (sessionLock == null) return;
                                bool taken = false;
                                try
                                {
                                    Monitor.TryEnter(sessionLock, 50, ref taken);
                                    if (!taken) return;
                                    bool canStop;
                                    lock (_gate)
                                    {
                                        canStop = !_disposed && !_active && !_preemptRequested
                                            && ReferenceEquals(_ptp, p);
                                    }
                                    if (canStop && p.IsConnected)
                                    {
                                        p.StopInertia();
                                    }
                                }
                                finally
                                {
                                    if (taken)
                                    {
                                        Monitor.Exit(sessionLock);
                                    }
                                }
                            }
                            catch
                            {
                            }
                            finally
                            {
                                Interlocked.Exchange(ref _stopInertiaQueued, 0);
                            }
                        });
                    }
                    catch
                    {
                        queued = false;
                    }
                    if (!queued)
                    {
                        Interlocked.Exchange(ref _stopInertiaQueued, 0);
                    }
                }
            }
        }

        /// <summary>
        /// Non-blocking preemption request (safe on WH_MOUSE_LL): tells an active
        /// scroll or glide to lift cleanly immediately and prevents new scroll
        /// sessions from starting while a 4-finger or pinch gesture owns the pad (P0-2).
        /// </summary>
        public void RequestPreempt()
        {
            if (_disposed) return;
            _preemptRequested = true;
            lock (_gate)
            {
                _panHoldActive = false;
                _panHoldLastActivityTicks = 0;
                _targetX = 0.0;
                _targetY = 0.0;
                _directFlingActive = false;
                _directFlingEnded = false;
                _suppressReleaseMomentum = false;
                _directFlingDx = 0.0;
                _directFlingDy = 0.0;
                _clutchPending = false;
                _clutchStartY = double.NaN;
                _clutchStartX = double.NaN;
                _clutchCarryVelY = 0.0;
                _clutchCarryVelX = 0.0;
            }
            SignalWakeSafe();
        }

        /// <summary>
        /// Preempts any active scroll/glide and waits (off the hook thread) until
        /// the scroll pump has finished lifting and submitted ContactCount=0 (P0-2).
        /// </summary>
        public void PreemptAndWaitIdle(int timeoutMs)
        {
            if (_disposed) return;
            RequestPreempt();
            if (!_started || _disposed) return;
            try
            {
                _idleEvent.WaitOne(timeoutMs);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// Clears gesture preemption so normal PTP scrolling may resume (P0-2).
        /// </summary>
        public void ClearPreempt()
        {
            if (_transportDetached) return;
            _preemptRequested = false;
            SignalWakeSafe();
        }

        // Create the single persistent pump thread once, on first input.
        private void EnsurePump()
        {
            if (_started || _disposed) return;
            lock (_gate)
            {
                if (_started || _disposed) return;
                _started = true;
                _stop = false;
                _pump = new Thread(PumpLoop);
                _pump.IsBackground = true;
                _pump.Priority = ThreadPriority.Highest;
                _pump.Start();
            }
        }

        private static IntPtr CreateTimer()
        {
            IntPtr h = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
            if (h == IntPtr.Zero) h = CreateWaitableTimerExW(IntPtr.Zero, null, 0, TIMER_ALL_ACCESS);
            return h;
        }

        private static void WaitUsec(IntPtr timer, long usec)
        {
            if (timer != IntPtr.Zero)
            {
                long due = -usec * 10L;
                if (SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
                {
                    WaitForSingleObject(timer, 50);
                    return;
                }
            }
            Thread.Sleep((int)Math.Max(1, usec / 1000));
        }

        private readonly MmfPtpContact[] _buf = new MmfPtpContact[2];

        private double IoctlElapsedMs(long t0)
        {
            long t1;
            QueryPerformanceCounter(out t1);
            double qpf = _qpcFreqIo;
            if (qpf <= 0.0) { long f; QueryPerformanceFrequency(out f); qpf = f > 0 ? f : 10000000.0; _qpcFreqIo = qpf; }
            return (t1 - t0) * 1000.0 / qpf;
        }

        private const double IoctlSlowWarnMs = 60.0;

        private bool Submit(int x1Phys, int y1Phys, int x2Phys, int y2Phys, bool tip)
        {
            int err;
            byte c0 = _contactBaseId;
            byte c1 = (byte)(_contactBaseId + 1);
            int hidX1 = VhfPtpClient.ToHidX(x1Phys);
            int hidX2 = VhfPtpClient.ToHidX(x2Phys);
            int hidY1 = VhfPtpClient.ToHidY(y1Phys);
            int hidY2 = VhfPtpClient.ToHidY(y2Phys);
            _buf[0] = VhfPtpClient.MakeContact(c0, tip, hidX1, hidY1);
            _buf[1] = VhfPtpClient.MakeContact(c1, tip, hidX2, hidY2);
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp == null) return false;
            long t0;
            QueryPerformanceCounter(out t0);
            bool ok = ptp.SubmitFrame(_buf, 2, 0, out err);
            double ioMs = IoctlElapsedMs(t0);
            if (ioMs > _maxIoctlMs) _maxIoctlMs = ioMs;
            if (ioMs > IoctlSlowWarnMs) ScrollDebugLog.WarnIoctlSlow(ioMs);
            TrackIo(ok, err);
            if (ok)
            {
                _submitted++;
                _outFrames++;
                if (tip)
                {
                    if (_hasLastHid && hidX1 == _lastHidX1 && hidY1 == _lastHidY1
                        && hidX2 == _lastHidX2 && hidY2 == _lastHidY2)
                    {
                        _zeroHidFrames++;
                    }
                    else
                    {
                        _zeroHidFrames = 0;
                        _hasLastHid = true;
                        _lastHidX1 = hidX1;
                        _lastHidY1 = hidY1;
                        _lastHidX2 = hidX2;
                        _lastHidY2 = hidY2;
                    }
                }
            }
            else
            {
                _failed++;
                _ioctlFailSession++;
            }
            return ok;
        }

        private bool SubmitEmpty()
        {
            int err;
            IPtpTransport ptp = _sessionPtp ?? _ptp;
            if (ptp == null) return false;
            long t0;
            QueryPerformanceCounter(out t0);
            bool ok = ptp.SubmitFrame(_buf, 0, 0, out err);
            double ioMs = IoctlElapsedMs(t0);
            if (ioMs > _maxIoctlMs) _maxIoctlMs = ioMs;
            if (ioMs > IoctlSlowWarnMs) ScrollDebugLog.WarnIoctlSlow(ioMs);
            TrackIo(ok, err);
            if (ok) { _submitted++; _outFrames++; } else { _failed++; _ioctlFailSession++; }
            return ok;
        }

        private void TrackIo(bool ok, int err)
        {
            if (ok) { _consecutiveIoFail = 0; return; }
            if (err == ErrorAccessDenied)
            {
                // UIPI / elevated foreground ERROR_ACCESS_DENIED (5) is non-fatal:
                // do NOT increment _consecutiveIoFail or trip _healthy = false.
                long now;
                QueryPerformanceCounter(out now);
                double qpf = _qpcFreqIo;
                if (qpf <= 0.0) { long f; QueryPerformanceFrequency(out f); qpf = f > 0 ? f : 10000000.0; _qpcFreqIo = qpf; }
                long prev = Interlocked.Read(ref _lastAccessDeniedLogTicks);
                if (prev == 0 || (now - prev) / qpf >= 5.0)
                {
                    Interlocked.Exchange(ref _lastAccessDeniedLogTicks, now);
                    ScrollDebugLog.WarnIoctlFail(err, _consecutiveIoFail);
                    if (_log != null) _log("PtpScroll IOCTL ERROR_ACCESS_DENIED (5) ignored (non-fatal UIPI)");
                }
                return;
            }
            _consecutiveIoFail++;
            ScrollDebugLog.WarnIoctlFail(err, _consecutiveIoFail);
            // A few transient failures are tolerable; a sustained run means the
            // driver is gone or wedged -> go unhealthy so the hook stops
            // swallowing wheel events and native scrolling resumes.
            if (_consecutiveIoFail >= 8)
            {
                _healthy = false;
                ScrollDebugLog.WarnUnhealthy("sustained_ioctl_failures");
                if (_log != null) _log("PtpScroll UNHEALTHY: sustained IOCTL failures -> wheel pass-through");
            }
        }

        private void SnapshotAndResetInputCountersLocked(out int rawN, out double rawMin, out double rawMax, out double inRawSum, out double inUnits)
        {
            rawN = _rawEventCount;
            rawMin = _rawMin;
            rawMax = _rawMax;
            inRawSum = _inRawSum;
            inUnits = _inUnitsTotal;
            _rawEventCount = 0;
            _rawMin = 0.0;
            _rawMax = 0.0;
            _inRawSum = 0.0;
            _inUnitsTotal = 0.0;
        }

        // Pre-JIT the hot scrolling pump methods asynchronously at startup so the
        // very first wheel gesture after process launch has zero cold-JIT latency
        // (eliminating the ~65-90 ms first-session stall on x64-on-ARM64 emulation).
        private static void PreJitHotPath()
        {
            try
            {
                Type t = typeof(PtpScrollSession);
                BindingFlags bf = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
                string[] names = new string[] { "RunOneSession", "Submit", "SubmitEmpty", "WaitUsec", "ClampVel" };
                for (int i = 0; i < names.Length; i++)
                {
                    MethodInfo mi = t.GetMethod(names[i], bf);
                    if (mi != null)
                    {
                        RuntimeHelpers.PrepareMethod(mi.MethodHandle);
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        // Persistent pump: parks on _wake between gestures, so there is exactly
        // one long-lived thread for the process lifetime (not a new Thread per
        // gesture spawned inside the WH_MOUSE_LL callback).
        private void PumpLoop()
        {
            timeBeginPeriod(1); // 1 ms system timer resolution for steady cadence
            IntPtr timer = CreateTimer();
            PreJitHotPath();
            try
            {
                while (!_stop)
                {
                    if (_preemptRequested)
                    {
                        _idleEvent.Set();
                        _wake.WaitOne(50);
                        continue;
                    }
                    // Park until input arrives (or shutdown). Cheap and idle-safe.
                    bool pending;
                    lock (_gate)
                    {
                        if (_clutchPending && Math.Abs(_targetX) <= SettleDist && Math.Abs(_targetY) <= SettleDist)
                        {
                            long nowWait;
                            QueryPerformanceCounter(out nowWait);
                            double qpfWait = _qpcFreqCached;
                            if (qpfWait <= 0.0) { long fWait; QueryPerformanceFrequency(out fWait); qpfWait = fWait > 0 ? fWait : 10000000.0; _qpcFreqCached = qpfWait; }
                            double sinceDecisionMs = (_clutchDecisionTicks > 0)
                                ? (nowWait - _clutchDecisionTicks) * 1000.0 / qpfWait
                                : double.MaxValue;
                            if (sinceDecisionMs > ClutchContinueFreshMs)
                            {
                                _clutchPending = false;
                                _clutchStartY = double.NaN;
                                _clutchStartX = double.NaN;
                                _clutchCarryVelY = 0.0;
                                _clutchCarryVelX = 0.0;
                                _clutchDecisionTicks = 0;
                                _consecutiveClutches = 0;
                                _lastClutchDirY = 0;
                                _lastClutchDirX = 0;
                                _active = false;
                            }
                        }
                        pending = _active && (Math.Abs(_targetX) > SettleDist || Math.Abs(_targetY) > SettleDist
                            || (_directFlingActive && (Math.Abs(_directFlingDx) >= 0.5 || Math.Abs(_directFlingDy) >= 0.5)));
                    }
                    if (!pending)
                    {
                        _idleEvent.Set();
                        _wake.WaitOne(250);
                        if (_stop) break;
                        continue;
                    }
                    // Final zero-motion guard before placing any contacts down.
                    // If there is no real pending motion on either axis, do NOT
                    // begin a 2-finger gesture: a down/up with motionFrames=0 is
                    // a right-click on a Windows Precision Touchpad. Clear
                    // _active and park instead of starting an empty session.
                    bool hasMotion;
                    lock (_gate)
                    {
                        hasMotion = !_preemptRequested && (Math.Abs(_targetX) >= 1.0 || Math.Abs(_targetY) >= 1.0
                            || (_directFlingActive && (Math.Abs(_directFlingDx) >= 0.5 || Math.Abs(_directFlingDy) >= 0.5)));
                        if (!hasMotion) _active = false;
                    }
                    if (!hasMotion) continue;
                    IPtpTransport ptp = _ptp;
                    if (ptp == null || !ptp.IsConnected)
                    {
                        _idleEvent.Set();
                        _wake.WaitOne(250);
                        if (_stop) break;
                        continue;
                    }
                    lock (_gate) { _submitted = 0; _failed = 0; }
                    _idleEvent.Reset();
                    try
                    {
                        lock (ptp.SessionLock)
                        {
                            _sessionPtp = ptp;
                            try
                            {
                                if (!_preemptRequested && !_stop)
                                {
                                    RunOneSession(timer);
                                }
                            }
                            finally
                            {
                                _sessionPtp = null;
                            }
                        }
                    }
                    finally
                    {
                        _idleEvent.Set();
                    }
                    lock (_gate)
                    {
                        _active = !_preemptRequested && (_clutchPending || Math.Abs(_targetX) >= 1.0 || Math.Abs(_targetY) >= 1.0
                            || (_directFlingActive && (Math.Abs(_directFlingDx) >= 0.5 || Math.Abs(_directFlingDy) >= 0.5)));
                    }
                }
            }
            catch (Exception ex)
            {
                // An exception must NEVER silently kill scrolling. Mark unhealthy
                // so the hook stops swallowing and native scroll resumes. Clear
                // _started so a later Rearm() (or EnsurePump) can respawn a fresh
                // pump thread instead of leaving PTP scrolling dead for the whole
                // process lifetime (the thread is about to exit below).
                _healthy = false;
                lock (_gate) { _active = false; _started = false; }
                ScrollDebugLog.WarnPumpDead(ex.Message);
                if (_log != null) _log("PtpScroll pump EXCEPTION: " + ex.Message);
            }
            finally
            {
                if (timer != IntPtr.Zero) CloseHandle(timer);
                timeEndPeriod(1);
            }
        }

        // One continuous held-contact pan from touchdown to clean lift, paced on
        // an absolute QPC deadline and driven by a 2nd-order critically-damped
        // spring. The ENTIRE scroll is one unbroken session: when the fingers
        // reach the pad edge they are HELD there with a soft asymptotic clamp
        // (never lifted/re-seated mid-scroll), which is what makes a fast scroll
        // stay stretched at the boundary like macOS instead of stuttering
        // back-and-forth. A clean single lift happens only once the user stops.
        private void RunOneSession(IntPtr timer)
        {
            long qpf; QueryPerformanceFrequency(out qpf);
            double ticksPerSec = qpf;
            long frameTicks = (long)(ticksPerSec / FrameRateHz);

            // Abort BEFORE any contact goes down if there is no real motion to
            // apply. Placing two fingers down and lifting them with zero travel
            // is a 2-finger tap = right-click on a Windows Precision Touchpad,
            // so a zero-delta session must never reach BeginGestureFixed().
            double startTargetX, startTargetY;
            lock (_gate)
            {
                startTargetX = _targetX;
                startTargetY = _targetY;
                if (Math.Abs(startTargetX) < 1.0 && Math.Abs(startTargetY) < 1.0 && _directFlingActive)
                {
                    startTargetX = _directFlingDx;
                    startTargetY = _directFlingDy;
                }
            }
            if (Math.Abs(startTargetX) < 0.5 && Math.Abs(startTargetY) < 0.5)
            {
                lock (_gate) { _active = false; }
                return;
            }
            // Edge guard: never start a brand-new 2-finger tap already pinned at
            // a pad edge with no room to travel in the requested direction. The
            // edge-start convention seats the fingers at the trailing edge
            // OPPOSITE the scroll direction, so the whole pad extent is available
            // as travel and a fresh session can never begin pressed against the
            // edge it is about to push toward. The only way the fingers reach an
            // edge is by actually moving there during this same session
            // (motionFrames > 0), the legitimate held-at-edge rubber-band case.
            // Determine which axis actually carries this session's motion. A
            // horizontal-only scroll (Back+Scroll = HorizontalScroll) or an
            // X-dominant SmoothPanScroll drag seats and drives the fingers on X;
            // a vertical scroll drives on Y. Whichever axis has no pending motion
            // is anchored at the pad center and never contributes a step, so it
            // cannot create a stale zero-motion touchdown.
            bool moveY = Math.Abs(startTargetY) >= 1.0;
            bool moveX = Math.Abs(startTargetX) >= 1.0;
            double edgeStartY = startTargetY >= 0 ? EdgeStartLoY : EdgeStartHiY;
            double edgeStartX = startTargetX >= 0 ? EdgeStartLoX : EdgeStartHiX;
            // Edge guard per moving axis: never start pinned at the edge the
            // target pushes toward (should be impossible given the edge-start
            // convention, but assert it so a zero-motion touchdown can't slip
            // through as a right-click).
            if (moveY && ((edgeStartY <= PadMinY && startTargetY < 0.0) ||
                          (edgeStartY >= PadMaxY && startTargetY > 0.0)))
            {
                lock (_gate) { _active = false; _targetY = 0.0; }
                return;
            }
            if (moveX && ((edgeStartX <= PadMinX && startTargetX < 0.0) ||
                          (edgeStartX >= PadMaxX && startTargetX > 0.0)))
            {
                lock (_gate) { _active = false; _targetX = 0.0; }
                return;
            }

            // Abort stale clutch continuation BEFORE touching down unless a
            // brand-new wheel tick arrived after the clutch decision OR the
            // most recent input is still genuinely fresh (<= 75 ms). Prevents
            // phantom post-clutch inEvents=0 sessions driven by leftover overflow.
            long preStartTick;
            QueryPerformanceCounter(out preStartTick);
            lock (_gate)
            {
                if (_clutchPending)
                {
                    bool newInputAfterClutch = _lastInputTicks > _clutchDecisionTicks;
                    double inputAgeMs = (preStartTick - _lastInputTicks) * 1000.0 / ticksPerSec;
                    if (!newInputAfterClutch && inputAgeMs > ClutchContinueFreshMs)
                    {
                        _clutchPending = false;
                        _clutchStartY = double.NaN;
                        _clutchStartX = double.NaN;
                        _clutchCarryVelY = 0.0;
                        _clutchCarryVelX = 0.0;
                        _clutchDecisionTicks = 0;
                        _consecutiveClutches = 0;
                        _lastClutchDirY = 0;
                        _lastClutchDirX = 0;
                        _targetY = 0.0;
                        _targetX = 0.0;
                        _active = false;
                        return;
                    }
                }
            }

            // ScanTime from the ACTUAL measured dt keeps Dpos/DScanTime equal to
            // true velocity even when a frame lands late under VM scheduling.
            IPtpTransport ptp = _sessionPtp;
            if (ptp == null) return;
            ptp.BeginGestureFixed();
            int sid = ScrollDebugLog.NextSessionId();
            double startInUnits;
            string smoothName, arrestName;
            bool simFlag;
            double inertiaVal;
            bool wasClutch;
            bool breakawayPrimed = false;
            double breakawayBoostUnits = 0.0;
            double startY, startX;
            double initCarryVelY = 0.0, initCarryVelX = 0.0;
            int clutchDwellFrames = 0;
            double strokeVelCap = MaxVel;
            lock (_gate)
            {
                // Preserve any input that already queued this session (do NOT
                // zero _rawEventCount/_inUnitsTotal accumulated before touchdown!).
                startInUnits = _inUnitsTotal;
                _droppedUnits = 0.0;
                _outFrames = 0;
                _outUnitsTotal = 0.0;
                _ioctlFailSession = 0;
                _maxIoctlMs = 0.0;
                smoothName = _smoothness.ToString();
                arrestName = _momentumArrest.ToString();
                simFlag = _trackpadSimulation;
                inertiaVal = _inertiaStrength;

                wasClutch = _clutchPending;
                _clutchPending = false;
                if (wasClutch)
                {
                    startY = !double.IsNaN(_clutchStartY) ? _clutchStartY : CenterY;
                    startX = !double.IsNaN(_clutchStartX) ? _clutchStartX : CenterX;
                    double carryCap = GetTaperedClutchCarryVel(_consecutiveClutches);
                    // Belt-and-suspenders Solution B: honor the tapered carry speed
                    // across the ENTIRE post-clutch stroke (not just the first 4 ramp
                    // frames) so even extreme >7 s continuous spins stay smooth.
                    strokeVelCap = carryCap;
                    if (_consecutiveClutches >= 3) clutchDwellFrames = ConsecutiveClutchDwellFrames3;
                    else if (_consecutiveClutches >= 2) clutchDwellFrames = ConsecutiveClutchDwellFrames2;
                    if (!_reverseY && _clutchCarryVelY != 0.0 && Math.Sign(_targetY) == Math.Sign(_clutchCarryVelY))
                    {
                        double maxCarryY = Math.Min(_springOmega * Math.Abs(_targetY), carryCap);
                        double cy = _clutchCarryVelY;
                        if (cy > maxCarryY) cy = maxCarryY;
                        else if (cy < -maxCarryY) cy = -maxCarryY;
                        initCarryVelY = ClampVel(cy);
                    }
                    if (!_reverseX && _clutchCarryVelX != 0.0 && Math.Sign(_targetX) == Math.Sign(_clutchCarryVelX))
                    {
                        double maxCarryX = Math.Min(_springOmega * Math.Abs(_targetX), carryCap);
                        double cx = _clutchCarryVelX;
                        if (cx > maxCarryX) cx = maxCarryX;
                        else if (cx < -maxCarryX) cx = -maxCarryX;
                        initCarryVelX = ClampVel(cx);
                    }
                    _contactBaseId = ((_clutchCycleCount & 1) == 1) ? (byte)2 : (byte)0;
                }
                else
                {
                    // Bias initial touchdown away from scroll direction so the
                    // first stroke gets >= 1,500 mm of unbroken travel while
                    // preserving ~213 mm of immediate reverse room on both axes.
                    startY = moveY ? (startTargetY < 0.0 ? StartBiasHiY : StartBiasLoY) : CenterY;
                    startX = moveX ? (startTargetX < 0.0 ? StartBiasHiX : StartBiasLoX) : CenterX;
                    // Cap initial breakaway priming to 320 units (3.2 mm) so tiny
                    // hi-res nudges reliably clear Windows PTP's ~2 mm pan deadzone
                    // without over-boosting slow notches or single raw=2 ticks.
                    // Gate breakaway priming strictly on wheel-scroll sessions so gentle
                    // SmoothPanScroll drags are never inflated by PtpPanBreakawayUnits.
                    if (!_panHoldActive && !_directFlingActive)
                    {
                        if (moveY && Math.Abs(_targetY) >= Math.Abs(_targetX) && Math.Abs(_targetY) < PtpPanBreakawayUnits)
                        {
                            double dirY = _targetY >= 0.0 ? 1.0 : -1.0;
                            double boostY = PtpPanBreakawayUnits - Math.Abs(_targetY);
                            _targetY += dirY * boostY;
                            _inUnitsTotal += boostY;
                            startTargetY = _targetY;
                            breakawayPrimed = true;
                            breakawayBoostUnits = boostY;
                        }
                        else if (moveX && Math.Abs(_targetX) > Math.Abs(_targetY) && Math.Abs(_targetX) < PtpPanBreakawayUnits)
                        {
                            double dirX = _targetX >= 0.0 ? 1.0 : -1.0;
                            double boostX = PtpPanBreakawayUnits - Math.Abs(_targetX);
                            _targetX += dirX * boostX;
                            _inUnitsTotal += boostX;
                            startTargetX = _targetX;
                            breakawayPrimed = true;
                            breakawayBoostUnits = boostX;
                        }
                    }
                    _contactBaseId = 0;
                    _consecutiveClutches = 0;
                    _lastClutchDirY = 0;
                    _lastClutchDirX = 0;
                }
                _clutchStartY = double.NaN;
                _clutchStartX = double.NaN;
                _clutchCarryVelY = 0.0;
                _clutchCarryVelX = 0.0;
                _clutchDecisionTicks = 0;
            }
            if (startY < ActiveMinY) startY = ActiveMinY;
            else if (startY > ActiveMaxY) startY = ActiveMaxY;
            if (startX < ActiveMinX) startX = ActiveMinX;
            else if (startX > ActiveMaxX) startX = ActiveMaxX;

            if (startInUnits < 0.001) { startInUnits = Math.Abs(startTargetY) + Math.Abs(startTargetX); }
            ScrollDebugLog.LogSessionStart(sid, startY, startX, startTargetY, startTargetX, smoothName, simFlag, arrestName, inertiaVal, ptp.BackendName, _lastForegroundApp);

            double pos = startY;
            double posX = startX;
            double vel = 0.0;
            double velX = 0.0;

            _zeroHidFrames = 0;
            _hasLastHid = false;
            _lastHidX1 = 0;
            _lastHidY1 = 0;
            _lastHidX2 = 0;
            _lastHidY2 = 0;

            int x1 = (int)Math.Round(posX) - FingerSepHimetric / 2;
            int x2 = (int)Math.Round(posX) + FingerSepHimetric / 2;

            double maxStepSeen = 0.0;
            int motionFrames = 0;
            double posMin = pos, posMax = pos;
            double posXMin = posX, posXMax = posX;
            int edgeFrames = 0;
            int consecutiveEdgeFrames = 0;
            bool loggedEdgeClamp = false;
            double intSum = 0.0, intSumSq = 0.0, intMax = 0.0;
            int intN = 0;
            int velReversals = 0;
            double accelMax = 0.0;
            double lastDtSec = 1.0 / FrameRateHz;
            bool countersSnapshotted = false;
            int snapRawN = 0;
            double snapRawMin = 0.0, snapRawMax = 0.0, snapInRawSum = 0.0, snapInUnits = 0.0;

            if (wasClutch)
            {
                // Clean moving re-touch frame (zero stationary brake frames) so
                // DirectManipulation smoothly continues the pan without slamming
                // stationary contacts down onto just-ended momentum.
                vel = initCarryVelY;
                velX = initCarryVelX;
                double firstDt = 1.0 / FrameRateHz;
                double firstDy = vel * firstDt;
                double firstDx = velX * firstDt;
                if (firstDy > MaxStepPerFrame) firstDy = MaxStepPerFrame;
                else if (firstDy < -MaxStepPerFrame) firstDy = -MaxStepPerFrame;
                if (firstDx > MaxStepPerFrame) firstDx = MaxStepPerFrame;
                else if (firstDx < -MaxStepPerFrame) firstDx = -MaxStepPerFrame;
                pos += firstDy;
                posX += firstDx;
                if (pos < ActiveMinY) pos = ActiveMinY;
                else if (pos > ActiveMaxY) pos = ActiveMaxY;
                if (posX < ActiveMinX) posX = ActiveMinX;
                else if (posX > ActiveMaxX) posX = ActiveMaxX;
                double firstStepY = pos - startY;
                double firstStepX = posX - startX;
                lock (_gate)
                {
                    _targetY -= firstStepY;
                    _targetX -= firstStepX;
                }
                double firstMagMax = Math.Max(Math.Abs(firstStepY), Math.Abs(firstStepX));
                if (firstMagMax > maxStepSeen) maxStepSeen = firstMagMax;
                if (Math.Abs(firstStepY) > 0.01 || Math.Abs(firstStepX) > 0.01)
                {
                    motionFrames++;
                    _outUnitsTotal += Math.Abs(firstStepY) + Math.Abs(firstStepX);
                    ScrollDebugLog.NotifyOutputActivity(Math.Abs(firstStepY) + Math.Abs(firstStepX));
                }
                if (pos < posMin) posMin = pos;
                if (pos > posMax) posMax = pos;
                if (posX < posXMin) posXMin = posX;
                if (posX > posXMax) posXMax = posX;
                x1 = (int)Math.Round(posX) - FingerSepHimetric / 2;
                x2 = (int)Math.Round(posX) + FingerSepHimetric / 2;
                ptp.AdvanceScanTime(ScanStepUnits);
                Submit(x1, (int)Math.Round(pos), x2, (int)Math.Round(pos), true);
                WaitUsec(timer, (long)(1000000.0 / FrameRateHz));
            }
            else
            {
                // 1. Stationary baseline so Windows registers two confident contacts.
                for (int i = 0; i < BaselineFrames && !_stop && !_preemptRequested; i++)
                {
                    ptp.AdvanceScanTime(ScanStepUnits);
                    Submit(x1, (int)Math.Round(pos), x2, (int)Math.Round(pos), true);
                    WaitUsec(timer, (long)(1000000.0 / FrameRateHz));
                }
            }

            double prevVel = vel;
            double prevVelX = velX;
            double flingVelY = vel;
            double flingVelX = velX;
            double preEdgeVelY = vel;
            double preEdgeVelX = velX;
            bool ballisticRelease = false;
            bool forceLiftForEdgeWrap = false;
            bool forceLiftForClutch = false;
            string releaseMode = "settle";
            long liftDecisionInputTicks = 0;
            int clutchRampRemaining = wasClutch ? ClutchRampFrames : 0;
            int sessionFrames = 0;

            long prevTick; QueryPerformanceCounter(out prevTick);
            long nextDeadline = prevTick + frameTicks;

            while (!_stop)
            {
                if (_preemptRequested)
                {
                    ballisticRelease = false;
                    forceLiftForClutch = false;
                    forceLiftForEdgeWrap = false;
                    releaseMode = "preempt";
                    break;
                }
                sessionFrames++;
                long nowTick; QueryPerformanceCounter(out nowTick);
                long waitTicks = nextDeadline - nowTick;
                if (waitTicks > 0)
                    WaitUsec(timer, waitTicks * 1000000L / (long)ticksPerSec);
                if (_preemptRequested)
                {
                    ballisticRelease = false;
                    forceLiftForClutch = false;
                    forceLiftForEdgeWrap = false;
                    releaseMode = "preempt";
                    break;
                }
                QueryPerformanceCounter(out nowTick);
                double rawDt = (nowTick - prevTick) / ticksPerSec;
                double dt = rawDt;
                if (dt < DtMin) dt = DtMin; else if (dt > DtMax) dt = DtMax;
                double scanDt = rawDt;
                if (scanDt < DtMin) scanDt = DtMin; else if (scanDt > ScanDtMax) scanDt = ScanDtMax;
                prevTick = nowTick;
                nextDeadline += frameTicks;
                if (nextDeadline < nowTick) nextDeadline = nowTick + frameTicks;

                double target, targetX;
                long lastInTicks;
                bool reverseY;
                bool reverseX;
                double pendingY, pendingX;
                bool directFlingSnap;
                bool directFlingEndedSnap;
                bool suppressMomSnap;
                bool panHoldSnap;
                long panHoldLastTicks;
                double directDx = 0.0;
                double directDy = 0.0;
                MomentumArrestMode arrest;
                SmoothnessPreset smoothSnap;
                bool simSnap;
                double w;
                bool wasFastSpinSnap;
                bool decelArrestedSnap;
                int decelTicksSnap;
                int inEventsSnap;
                double peakRecentVelSnap;
                lock (_gate)
                {
                    target = pos + _targetY;
                    targetX = posX + _targetX;
                    lastInTicks = _lastInputTicks;
                    reverseY = _reverseY;
                    reverseX = _reverseX;
                    pendingY = _targetY;
                    pendingX = _targetX;
                    directFlingSnap = _directFlingActive;
                    directFlingEndedSnap = _directFlingEnded;
                    suppressMomSnap = _suppressReleaseMomentum;
                    panHoldSnap = _panHoldActive;
                    panHoldLastTicks = _panHoldLastActivityTicks;
                    if (directFlingSnap)
                    {
                        directDx = _directFlingDx;
                        directDy = _directFlingDy;
                        _directFlingDx = 0.0;
                        _directFlingDy = 0.0;
                    }
                    _reverseY = false;
                    _reverseX = false;
                    arrest = _momentumArrest;
                    smoothSnap = _smoothness;
                    simSnap = _trackpadSimulation;
                    w = _springOmega;
                    wasFastSpinSnap = _wasFastSpin;
                    decelTicksSnap = _decelArrestTicks;
                    decelArrestedSnap = (_decelArrestTicks >= DecelArrestTicksRequired);
                    inEventsSnap = _rawEventCount;
                    peakRecentVelSnap = _peakRecentVel;
                }
                bool panHoldActiveNow = panHoldSnap && panHoldLastTicks > 0
                    && ((nowTick - panHoldLastTicks) * 1000.0 / ticksPerSec) < PanHoldFailsafeMs;
                // Direct-fling bypass for SmoothPanScroll release inertia: stream the
                // macOS DragCurve deltas directly onto the held contacts without double
                // filtering through the 2nd-order spring or triggering a 2nd glide!
                if (directFlingSnap)
                {
                    double dfIdleMs = (nowTick - lastInTicks) * 1000.0 / ticksPerSec;
                    double drainAlpha = 1.0 - Math.Exp(-50.0 * dt);
                    double drainY = Math.Abs(pendingY) > 0.5 ? (pendingY * drainAlpha) : pendingY;
                    double drainX = Math.Abs(pendingX) > 0.5 ? (pendingX * drainAlpha) : pendingX;
                    if (Math.Abs(drainY) > 0.001 || Math.Abs(drainX) > 0.001)
                    {
                        lock (_gate)
                        {
                            _targetY -= drainY;
                            _targetX -= drainX;
                        }
                    }

                    double rawStepY = directDy + drainY;
                    double rawStepX = directDx + drainX;
                    if (rawStepY > MaxStepPerFrame) rawStepY = MaxStepPerFrame;
                    else if (rawStepY < -MaxStepPerFrame) rawStepY = -MaxStepPerFrame;
                    if (rawStepX > MaxStepPerFrame) rawStepX = MaxStepPerFrame;
                    else if (rawStepX < -MaxStepPerFrame) rawStepX = -MaxStepPerFrame;

                    double prevPosY = pos;
                    double prevPosX = posX;
                    pos += rawStepY;
                    posX += rawStepX;
                    if (pos < ActiveMinY) pos = ActiveMinY;
                    else if (pos > ActiveMaxY) pos = ActiveMaxY;
                    if (posX < ActiveMinX) posX = ActiveMinX;
                    else if (posX > ActiveMaxX) posX = ActiveMaxX;

                    double dfStepY = pos - prevPosY;
                    double dfStepX = posX - prevPosX;
                    vel = dfStepY / dt;
                    velX = dfStepX / dt;
                    prevVel = vel;
                    prevVelX = velX;
                    flingVelY = vel;
                    flingVelX = velX;

                    double dfMagY = Math.Abs(dfStepY);
                    double dfMagX = Math.Abs(dfStepX);
                    double dfMagMax = dfMagY > dfMagX ? dfMagY : dfMagX;
                    if (dfMagMax > maxStepSeen) maxStepSeen = dfMagMax;
                    if (dfMagY > 0.01 || dfMagX > 0.01)
                    {
                        motionFrames++;
                        _outUnitsTotal += dfMagY + dfMagX;
                        ScrollDebugLog.NotifyOutputActivity(dfMagY + dfMagX);
                    }
                    if (pos < posMin) posMin = pos;
                    if (pos > posMax) posMax = pos;
                    if (posX < posXMin) posXMin = posX;
                    if (posX > posXMax) posXMax = posX;

                    x1 = (int)Math.Round(posX) - FingerSepHimetric / 2;
                    x2 = (int)Math.Round(posX) + FingerSepHimetric / 2;
                    ptp.AdvanceScanTimeExact((long)Math.Round(scanDt * 10000.0));
                    Submit(x1, (int)Math.Round(pos), x2, (int)Math.Round(pos), true);
                    lastDtSec = dt;
                    {
                        double dfIv = scanDt * 1000.0;
                        intSum += dfIv; intSumSq += dfIv * dfIv; intN++;
                        if (dfIv > intMax) intMax = dfIv;
                    }

                    bool remDrained;
                    lock (_gate)
                    {
                        remDrained = Math.Abs(_targetY) <= SettleDist && Math.Abs(_targetX) <= SettleDist
                            && Math.Abs(_directFlingDy) < 0.05 && Math.Abs(_directFlingDx) < 0.05;
                    }
                    if ((directFlingEndedSnap && remDrained) || dfIdleMs >= IdleLiftMs)
                    {
                        lock (_gate)
                        {
                            SnapshotAndResetInputCountersLocked(out snapRawN, out snapRawMin, out snapRawMax, out snapInRawSum, out snapInUnits);
                            countersSnapshotted = true;
                        }
                        ballisticRelease = false;
                        releaseMode = "directFling";
                        liftDecisionInputTicks = lastInTicks;
                        break;
                    }
                    continue;
                }
                // P1-6 fix: track active cross-axis deltas dynamically mid-session.
                if (Math.Abs(pendingY) >= 1.0) moveY = true;
                if (Math.Abs(pendingX) >= 1.0) moveX = true;
                bool arrestOnReversal = arrest != MomentumArrestMode.Off;
                if (reverseY)
                {
                    bool didArrestY = arrestOnReversal && vel != 0.0 && (pendingY == 0.0 || Math.Sign(vel) != Math.Sign(pendingY));
                    ScrollDebugLog.LogDirFlip(sid, false, vel, pendingY, didArrestY);
                    if (didArrestY) { vel = 0.0; prevVel = 0.0; clutchRampRemaining = 0; clutchDwellFrames = 0; }
                }
                if (reverseX)
                {
                    bool didArrestX = arrestOnReversal && velX != 0.0 && (pendingX == 0.0 || Math.Sign(velX) != Math.Sign(pendingX));
                    ScrollDebugLog.LogDirFlip(sid, true, velX, pendingX, didArrestX);
                    if (didArrestX) { velX = 0.0; prevVelX = 0.0; clutchRampRemaining = 0; clutchDwellFrames = 0; }
                }
                if (reverseY || reverseX)
                {
                    strokeVelCap = MaxVel;
                    lock (_gate)
                    {
                        _consecutiveClutches = 0;
                        _lastClutchDirY = 0;
                        _lastClutchDirX = 0;
                    }
                }
                double idleSec = (nowTick - lastInTicks) / ticksPerSec;
                double idleMs = idleSec * 1000.0;
                bool hardStopReady = !panHoldActiveNow && (arrest == MomentumArrestMode.Deceleration && decelArrestedSnap && idleMs >= HardStopIdleMs);
                bool preBraking = !panHoldActiveNow && (arrest == MomentumArrestMode.Deceleration && decelArrestedSnap && !hardStopReady && idleMs >= PreBrakeIdleMs);
                bool hiResFlickReady = inEventsSnap >= HiResFlickMinEvents
                    && peakRecentVelSnap >= HiResFlickMinPeakVel
                    && (Math.Abs(vel) >= HiResFlickMinCurrentVel || Math.Abs(velX) >= HiResFlickMinCurrentVel)
                    && idleMs >= HiResFlickLiftMs;
                bool fastFlickLiftReady = !panHoldActiveNow && simSnap && smoothSnap != SmoothnessPreset.Off
                    && (arrest != MomentumArrestMode.Deceleration || (!decelArrestedSnap && decelTicksSnap == 0))
                    && ((wasFastSpinSnap && idleMs >= FastFlickLiftMs) || hiResFlickReady);
                bool recent = panHoldActiveNow || ((idleMs < IdleLiftMs) && !hardStopReady && !fastFlickLiftReady && !(suppressMomSnap && idleMs >= 35.0));

                // Clamp active target inside [ActiveMin..ActiveMax], reserving
                // EdgeHeadroom (250 units = 2.5 mm) for a clean non-zero exit
                // step inside [PadMin..PadMax] on lift. While input is actively
                // streaming continuously toward an edge, let the spring chase
                // the UNCLAMPED target inside ClutchTargetUnclampBand so it
                // cruises through ClutchTriggerMargin at full speed instead of
                // exponentially braking to 0 before clutching.
                double clampedTarget = target;
                if (clampedTarget < ActiveMinY) clampedTarget = ActiveMinY;
                else if (clampedTarget > ActiveMaxY) clampedTarget = ActiveMaxY;
                double clampedTargetX = targetX;
                if (clampedTargetX < ActiveMinX) clampedTargetX = ActiveMinX;
                else if (clampedTargetX > ActiveMaxX) clampedTargetX = ActiveMaxX;

                bool keepCruiseY = recent && ((target < ActiveMinY && pos < ActiveMinY + ClutchTargetUnclampBand)
                                           || (target > ActiveMaxY && pos > ActiveMaxY - ClutchTargetUnclampBand));
                bool keepCruiseX = recent && ((targetX < ActiveMinX && posX < ActiveMinX + ClutchTargetUnclampBand)
                                           || (targetX > ActiveMaxX && posX > ActiveMaxX - ClutchTargetUnclampBand));
                double springTargetY = keepCruiseY ? target : clampedTarget;
                double springTargetX = keepCruiseX ? targetX : clampedTargetX;

                // P1-2 fix: only treat the fingers as atEdge when actual finger
                // position has reached [ActiveMin..ActiveMax], never mid-pad just
                // because !recent flipped while clampedTarget sat near the edge.
                bool atEdgeY = pos <= ActiveMinY + 1 || pos >= ActiveMaxY - 1;
                bool atEdgeX = posX <= ActiveMinX + 1 || posX >= ActiveMaxX - 1;
                bool atEdge = (moveY && atEdgeY) || (moveX && atEdgeX);

                // Substep semi-implicit Euler whenever dt > 8.5 ms so
                // omega * subDt stays < 0.35 even for Off (omega=42). Clamp
                // position inside [ActiveMin..ActiveMax] and zero outward vel
                // on every substep to eliminate overshoot and velReversals.
                double frameStartPos = pos;
                double frameStartPosX = posX;
                int substeps = 1;
                if (dt > 0.0085)
                {
                    substeps = (int)Math.Ceiling(dt / 0.0065);
                    if (substeps > 4) substeps = 4;
                }
                double subDt = dt / substeps;
                double maxSubAccel = MaxAccelPerFrame / (double)substeps;
                double preBrakeDecay = preBraking ? Math.Exp(-PreBrakeDecayPerSec * subDt) : 1.0;
                for (int s = 0; s < substeps; s++)
                {
                    if (preBraking)
                    {
                        vel *= preBrakeDecay;
                        if (Math.Abs(vel) < SettleVel) vel = 0.0;
                        pos += vel * subDt;
                        if (pos < ActiveMinY) { pos = ActiveMinY; if (vel < 0.0) vel = 0.0; }
                        else if (pos > ActiveMaxY) { pos = ActiveMaxY; if (vel > 0.0) vel = 0.0; }

                        velX *= preBrakeDecay;
                        if (Math.Abs(velX) < SettleVel) velX = 0.0;
                        posX += velX * subDt;
                        if (posX < ActiveMinX) { posX = ActiveMinX; if (velX < 0.0) velX = 0.0; }
                        else if (posX > ActiveMaxX) { posX = ActiveMaxX; if (velX > 0.0) velX = 0.0; }
                        continue;
                    }

                    double a = w * w * (springTargetY - pos) - 2.0 * w * vel;
                    double dv = a * subDt;
                    if (vel >= 0.0 && dv > maxSubAccel) dv = maxSubAccel;
                    else if (vel <= 0.0 && dv < -maxSubAccel) dv = -maxSubAccel;
                    vel += dv;
                    if (vel > strokeVelCap) vel = strokeVelCap;
                    else if (vel < -strokeVelCap) vel = -strokeVelCap;
                    pos += vel * subDt;
                    if (pos < ActiveMinY) { pos = ActiveMinY; if (vel < 0.0) vel = 0.0; }
                    else if (pos > ActiveMaxY) { pos = ActiveMaxY; if (vel > 0.0) vel = 0.0; }

                    double aX = w * w * (springTargetX - posX) - 2.0 * w * velX;
                    double dvX = aX * subDt;
                    if (velX >= 0.0 && dvX > maxSubAccel) dvX = maxSubAccel;
                    else if (velX <= 0.0 && dvX < -maxSubAccel) dvX = -maxSubAccel;
                    velX += dvX;
                    if (velX > strokeVelCap) velX = strokeVelCap;
                    else if (velX < -strokeVelCap) velX = -strokeVelCap;
                    posX += velX * subDt;
                    if (posX < ActiveMinX) { posX = ActiveMinX; if (velX < 0.0) velX = 0.0; }
                    else if (posX > ActiveMaxX) { posX = ActiveMaxX; if (velX > 0.0) velX = 0.0; }
                }
                double step = pos - frameStartPos;
                double stepX = posX - frameStartPosX;

                // Smooth velocity ramp over the first 4 frames after a clutch
                // re-touch so velocity never snaps sharply toward MaxVel in 1 frame.
                if (clutchRampRemaining > 0)
                {
                    int rampIdx = ClutchRampFrames - clutchRampRemaining + 1;
                    double blend = (double)rampIdx / (double)(ClutchRampFrames + 1);
                    double blendedVelY = prevVel + (vel - prevVel) * blend;
                    double dvY = blendedVelY - prevVel;
                    if (dvY > MaxClutchRampAccelPerFrame) blendedVelY = prevVel + MaxClutchRampAccelPerFrame;
                    else if (dvY < -MaxClutchRampAccelPerFrame) blendedVelY = prevVel - MaxClutchRampAccelPerFrame;
                    blendedVelY = ClampVelTo(blendedVelY, strokeVelCap);

                    double blendedVelX = prevVelX + (velX - prevVelX) * blend;
                    double dvX = blendedVelX - prevVelX;
                    if (dvX > MaxClutchRampAccelPerFrame) blendedVelX = prevVelX + MaxClutchRampAccelPerFrame;
                    else if (dvX < -MaxClutchRampAccelPerFrame) blendedVelX = prevVelX - MaxClutchRampAccelPerFrame;
                    blendedVelX = ClampVelTo(blendedVelX, strokeVelCap);

                    pos = frameStartPos + blendedVelY * dt;
                    if (pos < ActiveMinY) { pos = ActiveMinY; if (blendedVelY < 0.0) blendedVelY = 0.0; }
                    else if (pos > ActiveMaxY) { pos = ActiveMaxY; if (blendedVelY > 0.0) blendedVelY = 0.0; }
                    vel = blendedVelY;

                    posX = frameStartPosX + blendedVelX * dt;
                    if (posX < ActiveMinX) { posX = ActiveMinX; if (blendedVelX < 0.0) blendedVelX = 0.0; }
                    else if (posX > ActiveMaxX) { posX = ActiveMaxX; if (blendedVelX > 0.0) blendedVelX = 0.0; }
                    velX = blendedVelX;

                    step = pos - frameStartPos;
                    stepX = posX - frameStartPosX;
                    clutchRampRemaining--;
                }

                // Cap single-frame step displacement tightly so late frames
                // never teleport contacts across the pad.
                if (step > MaxStepPerFrame)
                {
                    step = MaxStepPerFrame;
                    pos = frameStartPos + step;
                    double maxV = MaxStepPerFrame / dt;
                    if (vel > maxV) vel = maxV;
                }
                else if (step < -MaxStepPerFrame)
                {
                    step = -MaxStepPerFrame;
                    pos = frameStartPos + step;
                    double maxV = MaxStepPerFrame / dt;
                    if (vel < -maxV) vel = -maxV;
                }
                if (stepX > MaxStepPerFrame)
                {
                    stepX = MaxStepPerFrame;
                    posX = frameStartPosX + stepX;
                    double maxV = MaxStepPerFrame / dt;
                    if (velX > maxV) velX = maxV;
                }
                else if (stepX < -MaxStepPerFrame)
                {
                    stepX = -MaxStepPerFrame;
                    posX = frameStartPosX + stepX;
                    double maxV = MaxStepPerFrame / dt;
                    if (velX < -maxV) velX = -maxV;
                }

                // Consume the actual clamped displacement from each shared target.
                lock (_gate)
                {
                    _targetY -= step;
                    if (_targetY > MaxPendingY) { _droppedUnits += (_targetY - MaxPendingY); _targetY = MaxPendingY; }
                    else if (_targetY < -MaxPendingY) { _droppedUnits += (-MaxPendingY - _targetY); _targetY = -MaxPendingY; }
                    _targetX -= stepX;
                    if (_targetX > MaxPendingX) { _droppedUnits += (_targetX - MaxPendingX); _targetX = MaxPendingX; }
                    else if (_targetX < -MaxPendingX) { _droppedUnits += (-MaxPendingX - _targetX); _targetX = -MaxPendingX; }
                }

                double mag = Math.Abs(step);
                double magX = Math.Abs(stepX);
                double magMax = mag > magX ? mag : magX;
                if (magMax > maxStepSeen) maxStepSeen = magMax;
                if (mag > 0.01 || magX > 0.01)
                {
                    motionFrames++;
                    _outUnitsTotal += mag + magX;
                    ScrollDebugLog.NotifyOutputActivity(mag + magX);
                }
                if (pos < posMin) posMin = pos;
                if (pos > posMax) posMax = pos;
                if (posX < posXMin) posXMin = posX;
                if (posX > posXMax) posXMax = posX;

                bool pinnedY = moveY && ((pos <= ActiveMinY + 1 && pendingY < -1.0) || (pos >= ActiveMaxY - 1 && pendingY > 1.0));
                bool pinnedX = moveX && ((posX <= ActiveMinX + 1 && pendingX < -1.0) || (posX >= ActiveMaxX - 1 && pendingX > 1.0));
                if (atEdge)
                {
                    edgeFrames++;
                    if (pinnedY || pinnedX) consecutiveEdgeFrames++;
                    else consecutiveEdgeFrames = 0;
                    if (!loggedEdgeClamp)
                    {
                        loggedEdgeClamp = true;
                        ScrollDebugLog.LogEdgeClamp(sid, (moveY && atEdgeY) ? "Y" : "X", pos, posX, preEdgeVelY, preEdgeVelX);
                    }
                }
                else
                {
                    consecutiveEdgeFrames = 0;
                    loggedEdgeClamp = false;
                }

                if (recent && prevVel != 0.0 && Math.Sign(vel) != Math.Sign(prevVel) && Math.Abs(vel) > SettleVel)
                    velReversals++;
                if (recent && prevVelX != 0.0 && Math.Sign(velX) != Math.Sign(prevVelX) && Math.Abs(velX) > SettleVel)
                    velReversals++;
                double dvelY = Math.Abs(vel - prevVel);
                double dvelX = Math.Abs(velX - prevVelX);
                double dvel = dvelY > dvelX ? dvelY : dvelX;
                if (dvel > accelMax) accelMax = dvel;
                prevVel = vel;
                prevVelX = velX;

                double remaining, remainingX;
                lock (_gate) { remaining = _targetY; remainingX = _targetX; }
                bool caughtUp = Math.Abs(remaining) <= SettleDist && Math.Abs(vel) <= SettleVel
                             && Math.Abs(remainingX) <= SettleDist && Math.Abs(velX) <= SettleVel;

                // Softened matched-velocity mid-spin clutch: only clutch when
                // genuinely fresh input is actively driving (< 120 ms) AND
                // meaningful backlog (>= 100 units) remains. Never emit a
                // conflicting +/-75,000 u/s ballistic fling right before re-touching
                // ~22 ms later with a moving frame; carry actual target velocity
                // clamped cleanly to MaxClutchCarryVel.
                double remYNow, remXNow;
                lock (_gate) { remYNow = _targetY; remXNow = _targetX; }
                bool clutchFresh = !hardStopReady && (idleMs < ClutchFreshInputMs);
                bool clutchDwellOk = sessionFrames >= clutchDwellFrames;
                bool clutchYDown = clutchDwellOk && clutchFresh && pos <= ActiveMinY + ClutchTriggerMargin && remYNow <= -ClutchMinBacklog;
                bool clutchYUp = clutchDwellOk && clutchFresh && pos >= ActiveMaxY - ClutchTriggerMargin && remYNow >= ClutchMinBacklog;
                bool clutchXLeft = clutchDwellOk && clutchFresh && posX <= ActiveMinX + ClutchTriggerMargin && remXNow <= -ClutchMinBacklog;
                bool clutchXRight = clutchDwellOk && clutchFresh && posX >= ActiveMaxX - ClutchTriggerMargin && remXNow >= ClutchMinBacklog;
                if (clutchYDown || clutchYUp || clutchXLeft || clutchXRight)
                {
                    double eY = vel;
                    if ((clutchYDown && eY > -SettleVel) || (clutchYUp && eY < SettleVel))
                        eY = preEdgeVelY;
                    if (clutchYDown && eY > 0.0) eY = 0.0;
                    else if (clutchYUp && eY < 0.0) eY = 0.0;
                    double eX = velX;
                    if ((clutchXLeft && eX > -SettleVel) || (clutchXRight && eX < SettleVel))
                        eX = preEdgeVelX;
                    if (clutchXLeft && eX > 0.0) eX = 0.0;
                    else if (clutchXRight && eX < 0.0) eX = 0.0;

                    int clutchDirY = clutchYDown ? -1 : (clutchYUp ? 1 : 0);
                    int clutchDirX = clutchXLeft ? -1 : (clutchXRight ? 1 : 0);

                    int nextConsecutive;
                    double carryCapVel;
                    double carryCapRem;
                    double carriedMain;
                    double nextStartY = pos;
                    if (clutchYDown) nextStartY = ClutchStartHiY;
                    else if (clutchYUp) nextStartY = ClutchStartLoY;
                    else if (nextStartY < ActiveMinY + 2000.0) nextStartY = ActiveMinY + 2000.0;
                    else if (nextStartY > ActiveMaxY - 2000.0) nextStartY = ActiveMaxY - 2000.0;

                    double nextStartX = posX;
                    if (clutchXLeft) nextStartX = ClutchStartHiX;
                    else if (clutchXRight) nextStartX = ClutchStartLoX;
                    else if (nextStartX < ActiveMinX + 2000.0) nextStartX = ActiveMinX + 2000.0;
                    else if (nextStartX > ActiveMaxX - 2000.0) nextStartX = ActiveMaxX - 2000.0;

                    double inputAgeAtClutchMs = idleSec * 1000.0;
                    string clutchAxis = (clutchYDown || clutchYUp) ? "Y" : "X";

                    lock (_gate)
                    {
                        bool sameDir = (clutchDirY != 0 && clutchDirY == _lastClutchDirY)
                                    || (clutchDirX != 0 && clutchDirX == _lastClutchDirX);
                        nextConsecutive = sameDir ? (_consecutiveClutches + 1) : 1;
                        _consecutiveClutches = nextConsecutive;
                        _lastClutchDirY = clutchDirY;
                        _lastClutchDirX = clutchDirX;

                        carryCapVel = GetTaperedClutchCarryVel(nextConsecutive);
                        carryCapRem = GetTaperedClutchBacklog(nextConsecutive);

                        // Discard stale excess overflow on clutch so sid+1 never
                        // fires on old backlog without genuinely fresh wheel input.
                        if (inputAgeAtClutchMs <= ClutchFreshCarryMs)
                        {
                            if (_targetY > carryCapRem) { _droppedUnits += (_targetY - carryCapRem); _targetY = carryCapRem; }
                            else if (_targetY < -carryCapRem) { _droppedUnits += (-carryCapRem - _targetY); _targetY = -carryCapRem; }
                            if (_targetX > carryCapRem) { _droppedUnits += (_targetX - carryCapRem); _targetX = carryCapRem; }
                            else if (_targetX < -carryCapRem) { _droppedUnits += (-carryCapRem - _targetX); _targetX = -carryCapRem; }
                        }
                        else
                        {
                            _droppedUnits += Math.Abs(_targetY) + Math.Abs(_targetX);
                            _targetY = 0.0;
                            _targetX = 0.0;
                        }

                        double capY = Math.Min(w * Math.Abs(remYNow), carryCapVel);
                        double capX = Math.Min(w * Math.Abs(remXNow), carryCapVel);
                        if (eY > capY) eY = capY;
                        else if (eY < -capY) eY = -capY;
                        if (eX > capX) eX = capX;
                        else if (eX < -capX) eX = -capX;

                        double carryY = (clutchYDown || clutchYUp) ? eY : (Math.Abs(remYNow) >= ClutchMinBacklog ? eY : 0.0);
                        double carryX = (clutchXLeft || clutchXRight) ? eX : (Math.Abs(remXNow) >= ClutchMinBacklog ? eX : 0.0);
                        carriedMain = Math.Abs(carryY) >= Math.Abs(carryX) ? carryY : carryX;

                        _clutchPending = true;
                        _clutchDecisionTicks = nowTick;
                        _clutchStartY = nextStartY;
                        _clutchStartX = nextStartX;
                        _clutchCarryVelY = carryY;
                        _clutchCarryVelX = carryX;
                        _clutchCycleCount++;
                        SnapshotAndResetInputCountersLocked(out snapRawN, out snapRawMin, out snapRawMax, out snapInRawSum, out snapInUnits);
                        countersSnapshotted = true;
                    }
                    forceLiftForClutch = true;
                    liftDecisionInputTicks = lastInTicks;
                    ballisticRelease = false;
                    releaseMode = "clutch";
                    ScrollDebugLog.LogClutch(sid, clutchAxis, pos, posX, 0.0, nextStartY, nextStartX, remYNow, remXNow, carriedMain);
                    break;
                }

                // Safety fallback: prevent pinning at the pad edge for hundreds
                // of frames if velocity somehow collapses while input continues.
                if (recent && consecutiveEdgeFrames >= MaxEdgeHoldFrames)
                {
                    bool wrapBallistic;
                    double inertiaScaleWrap;
                    double wrapRecentVelY, wrapRecentVelX;
                    lock (_gate)
                    {
                        wrapBallistic = _trackpadSimulation && _smoothness != SmoothnessPreset.Off;
                        inertiaScaleWrap = _inertiaStrength;
                        wrapRecentVelY = _recentInputVelY;
                        wrapRecentVelX = _recentInputVelX;
                        SnapshotAndResetInputCountersLocked(out snapRawN, out snapRawMin, out snapRawMax, out snapInRawSum, out snapInUnits);
                        countersSnapshotted = true;
                    }
                    if (inertiaScaleWrap < 0.45) inertiaScaleWrap = 0.45;
                    else if (inertiaScaleWrap > 1.45) inertiaScaleWrap = 1.45;
                    forceLiftForEdgeWrap = true;
                    liftDecisionInputTicks = lastInTicks;
                    if (wrapBallistic)
                    {
                        double eY = CapBallisticVelByRecentInput(preEdgeVelY * inertiaScaleWrap, wrapRecentVelY);
                        double eX = CapBallisticVelByRecentInput(preEdgeVelX * inertiaScaleWrap, wrapRecentVelX);
                        if (Math.Abs(eY) > GlideMinEntryVel || Math.Abs(eX) > GlideMinEntryVel)
                        {
                            flingVelY = eY;
                            flingVelX = eX;
                            ballisticRelease = true;
                        }
                    }
                    releaseMode = "edgeWrap";
                    break;
                }

                if (!recent)
                {
                    bool trackpadBallistic;
                    bool brakeHard;
                    bool fastSpinNow;
                    double inertiaScale;
                    lock (_gate)
                    {
                        bool panHoldStillActive = _panHoldActive && _panHoldLastActivityTicks > 0
                            && ((nowTick - _panHoldLastActivityTicks) * 1000.0 / ticksPerSec) < PanHoldFailsafeMs;
                        if (panHoldStillActive)
                        {
                            trackpadBallistic = false;
                            fastSpinNow = false;
                            brakeHard = false;
                            inertiaScale = _inertiaStrength;
                            continue;
                        }
                        if (_panHoldActive)
                        {
                            _panHoldActive = false;
                            _panHoldLastActivityTicks = 0;
                            trackpadBallistic = false;
                        }
                        else
                        {
                            trackpadBallistic = _trackpadSimulation && _smoothness != SmoothnessPreset.Off;
                        }
                        // Hard Stop (MomentumArrestMode.Deceleration): only arrest
                        // when >= 2 slowing ticks followed a peaked fast spin
                        // (real flywheel catch), never on a clean flick release.
                        bool decelArrestedNow = (_decelArrestTicks >= DecelArrestTicksRequired);
                        bool decelPendingNow = (_decelArrestTicks > 0);
                        fastSpinNow = _wasFastSpin;
                        brakeHard = (_momentumArrest == MomentumArrestMode.Deceleration && decelArrestedNow);
                        bool hiResFlickNow = _rawEventCount >= HiResFlickMinEvents
                            && _peakRecentVel >= HiResFlickMinPeakVel
                            && (Math.Abs(vel) >= HiResFlickMinCurrentVel || Math.Abs(velX) >= HiResFlickMinCurrentVel)
                            && idleMs >= HiResFlickLiftMs;
                        bool fastFlickReadyNow = trackpadBallistic
                            && (_momentumArrest != MomentumArrestMode.Deceleration || (!brakeHard && !decelPendingNow))
                            && ((fastSpinNow && idleMs >= FastFlickLiftMs) || hiResFlickNow);
                        inertiaScale = _inertiaStrength;
                    }
                    if (inertiaScale < 0.45) inertiaScale = 0.45;
                    else if (inertiaScale > 1.45) inertiaScale = 1.45;

                    if (suppressMomSnap)
                    {
                        if (caughtUp || idleMs >= 60.0)
                        {
                            lock (_gate)
                            {
                                if (_lastInputTicks != lastInTicks)
                                    continue;
                                _droppedUnits += Math.Abs(_targetY) + Math.Abs(_targetX);
                                _targetY = 0.0;
                                _targetX = 0.0;
                                SnapshotAndResetInputCountersLocked(out snapRawN, out snapRawMin, out snapRawMax, out snapInRawSum, out snapInUnits);
                                countersSnapshotted = true;
                            }
                            ballisticRelease = false;
                            releaseMode = "settle";
                            liftDecisionInputTicks = lastInTicks;
                            break;
                        }
                    }
                    else if (idleMs < IdleLiftMs && !brakeHard && !fastFlickReadyNow)
                    {
                        // Config changed or a slower tick cleared _wasFastSpin after the
                        // top-of-frame snapshot; keep waiting until full IdleLiftMs.
                    }
                    else if (brakeHard)
                    {
                        lock (_gate)
                        {
                            if (_lastInputTicks != lastInTicks)
                                continue;
                            _droppedUnits += Math.Abs(_targetY) + Math.Abs(_targetX);
                            _targetY = 0.0;
                            _targetX = 0.0;
                            _wasFastSpin = false;
                            _fastSpinTicks = 0;
                            _fastSpinPeaked = false;
                            _decelArrestTicks = 0;
                            _peakRecentVel = 0.0;
                        }
                        // Softly decay velocity over 3 frames (~25 ms) instead of
                        // slamming 40,000 -> 0 in 1 frame, then hold stationary for
                        // 7 frames (~58 ms) so Windows DirectManipulation & Chromium
                        // VelocityTracker impart zero OS coast. If fresh wheel input
                        // arrives during either phase, zero vel and continue back
                        // into the active session WITHOUT lifting contacts!
                        bool brakeInterrupted = false;
                        double brakeStartVelY = vel;
                        double brakeStartVelX = velX;
                        bool needDecay = (Math.Abs(brakeStartVelY) > SettleVel || Math.Abs(brakeStartVelX) > SettleVel);
                        int decayCount = needDecay ? BrakeHardDecayFactors.Length : 0;
                        int totalBrakeFrames = decayCount + BrakeHardHoldFrames;

                        long brakePrevTick;
                        QueryPerformanceCounter(out brakePrevTick);
                        long brakeDeadline = brakePrevTick + frameTicks;

                        for (int bf = 0; bf < totalBrakeFrames && !_stop && !_preemptRequested; bf++)
                        {
                            long bNow;
                            QueryPerformanceCounter(out bNow);
                            long bWait = brakeDeadline - bNow;
                            if (bWait > 0)
                                WaitUsec(timer, bWait * 1000000L / (long)ticksPerSec);
                            if (_stop || _preemptRequested) break;

                            bool gotNewInput;
                            lock (_gate)
                            {
                                gotNewInput = (_lastInputTicks != lastInTicks)
                                    || _reverseY || _reverseX
                                    || Math.Abs(_targetY) >= 1.0 || Math.Abs(_targetX) >= 1.0;
                            }
                            if (gotNewInput)
                            {
                                brakeInterrupted = true;
                                break;
                            }

                            QueryPerformanceCounter(out bNow);
                            double bRawDt = (bNow - brakePrevTick) / ticksPerSec;
                            double bDt = bRawDt;
                            if (bDt < DtMin) bDt = DtMin; else if (bDt > DtMax) bDt = DtMax;
                            double bScanDt = bRawDt;
                            if (bScanDt < DtMin) bScanDt = DtMin; else if (bScanDt > ScanDtMax) bScanDt = ScanDtMax;
                            brakePrevTick = bNow;
                            brakeDeadline += frameTicks;
                            if (brakeDeadline < bNow) brakeDeadline = bNow + frameTicks;

                            if (bf < decayCount)
                            {
                                double factor = BrakeHardDecayFactors[bf];
                                vel = brakeStartVelY * factor;
                                velX = brakeStartVelX * factor;
                                double bPrevPosY = pos;
                                double bPrevPosX = posX;
                                pos += vel * bDt;
                                posX += velX * bDt;
                                if (pos < ActiveMinY) { pos = ActiveMinY; vel = 0.0; }
                                else if (pos > ActiveMaxY) { pos = ActiveMaxY; vel = 0.0; }
                                if (posX < ActiveMinX) { posX = ActiveMinX; velX = 0.0; }
                                else if (posX > ActiveMaxX) { posX = ActiveMaxX; velX = 0.0; }
                                double bStepY = pos - bPrevPosY;
                                double bStepX = posX - bPrevPosX;
                                if (bStepY > MaxStepPerFrame) { bStepY = MaxStepPerFrame; pos = bPrevPosY + bStepY; }
                                else if (bStepY < -MaxStepPerFrame) { bStepY = -MaxStepPerFrame; pos = bPrevPosY + bStepY; }
                                if (bStepX > MaxStepPerFrame) { bStepX = MaxStepPerFrame; posX = bPrevPosX + bStepX; }
                                else if (bStepX < -MaxStepPerFrame) { bStepX = -MaxStepPerFrame; posX = bPrevPosX + bStepX; }
                                double bMag = Math.Abs(bStepY);
                                double bMagX = Math.Abs(bStepX);
                                double bMagMax = bMag > bMagX ? bMag : bMagX;
                                if (bMagMax > maxStepSeen) maxStepSeen = bMagMax;
                                if (bMag > 0.01 || bMagX > 0.01)
                                {
                                    motionFrames++;
                                    _outUnitsTotal += bMag + bMagX;
                                    ScrollDebugLog.NotifyOutputActivity(bMag + bMagX);
                                }
                                if (pos < posMin) posMin = pos;
                                if (pos > posMax) posMax = pos;
                                if (posX < posXMin) posXMin = posX;
                                if (posX > posXMax) posXMax = posX;
                            }
                            else
                            {
                                vel = 0.0;
                                velX = 0.0;
                            }

                            double bDvelY = Math.Abs(vel - prevVel);
                            double bDvelX = Math.Abs(velX - prevVelX);
                            double bDvel = bDvelY > bDvelX ? bDvelY : bDvelX;
                            if (bDvel > accelMax) accelMax = bDvel;
                            prevVel = vel;
                            prevVelX = velX;
                            lastDtSec = bDt;

                            x1 = (int)Math.Round(posX) - FingerSepHimetric / 2;
                            x2 = (int)Math.Round(posX) + FingerSepHimetric / 2;
                            ptp.AdvanceScanTimeExact((long)Math.Round(bScanDt * 10000.0));
                            Submit(x1, (int)Math.Round(pos), x2, (int)Math.Round(pos), true);

                            {
                                double bIv = bScanDt * 1000.0;
                                intSum += bIv; intSumSq += bIv * bIv; intN++;
                                if (bIv > intMax) intMax = bIv;
                            }
                        }

                        if (brakeInterrupted && !_stop && !_preemptRequested)
                        {
                            vel = 0.0;
                            velX = 0.0;
                            prevVel = 0.0;
                            prevVelX = 0.0;
                            preEdgeVelY = 0.0;
                            preEdgeVelX = 0.0;
                            clutchRampRemaining = 0;
                            QueryPerformanceCounter(out prevTick);
                            nextDeadline = prevTick + frameTicks;
                            continue;
                        }

                        bool lateBrakeInput = false;
                        lock (_gate)
                        {
                            if (!_stop && !_preemptRequested && _lastInputTicks != lastInTicks)
                            {
                                lateBrakeInput = true;
                            }
                            else
                            {
                                SnapshotAndResetInputCountersLocked(out snapRawN, out snapRawMin, out snapRawMax, out snapInRawSum, out snapInUnits);
                                countersSnapshotted = true;
                            }
                        }
                        if (lateBrakeInput)
                        {
                            vel = 0.0;
                            velX = 0.0;
                            prevVel = 0.0;
                            prevVelX = 0.0;
                            preEdgeVelY = 0.0;
                            preEdgeVelX = 0.0;
                            clutchRampRemaining = 0;
                            QueryPerformanceCounter(out prevTick);
                            nextDeadline = prevTick + frameTicks;
                            continue;
                        }
                        vel = 0.0;
                        velX = 0.0;
                        ballisticRelease = false;
                        releaseMode = _preemptRequested ? "preempt" : "brakeHard";
                        liftDecisionInputTicks = lastInTicks;
                        break;
                    }
                    else if (atEdge)
                    {
                        double edgeRecentVelY, edgeRecentVelX;
                        lock (_gate)
                        {
                            if (_lastInputTicks != lastInTicks)
                                continue;
                            edgeRecentVelY = _recentInputVelY;
                            edgeRecentVelX = _recentInputVelX;
                            _droppedUnits += Math.Abs(_targetY) + Math.Abs(_targetX);
                            _targetY = 0.0;
                            _targetX = 0.0;
                            SnapshotAndResetInputCountersLocked(out snapRawN, out snapRawMin, out snapRawMax, out snapInRawSum, out snapInUnits);
                            countersSnapshotted = true;
                        }
                        liftDecisionInputTicks = lastInTicks;
                        if (trackpadBallistic)
                        {
                            double eY = SoftKneeBallisticExit(CapBallisticVelByRecentInput(preEdgeVelY * inertiaScale, edgeRecentVelY));
                            double eX = SoftKneeBallisticExit(CapBallisticVelByRecentInput(preEdgeVelX * inertiaScale, edgeRecentVelX));
                            if (Math.Abs(eY) > GlideMinEntryVel || Math.Abs(eX) > GlideMinEntryVel)
                            {
                                flingVelY = eY;
                                flingVelX = eX;
                                ballisticRelease = true;
                                releaseMode = "ballistic";
                            }
                            else
                            {
                                releaseMode = "edgeStop";
                            }
                        }
                        else
                        {
                            ballisticRelease = false;
                            releaseMode = "edgeStop";
                        }
                        break;
                    }
                    else if (trackpadBallistic)
                    {
                        bool tinyPrimedSession;
                        lock (_gate)
                        {
                            double realUnitsNow = _inUnitsTotal - breakawayBoostUnits;
                            tinyPrimedSession = breakawayPrimed && (_rawEventCount <= 1 || realUnitsNow < PtpPanBreakawayUnits * 0.5);
                        }
                        if (!tinyPrimedSession && (Math.Abs(vel) > GlideMinEntryVel || Math.Abs(velX) > GlideMinEntryVel))
                        {
                            double balRecentVelY, balRecentVelX;
                            lock (_gate)
                            {
                                if (_lastInputTicks != lastInTicks)
                                    continue;
                                balRecentVelY = _recentInputVelY;
                                balRecentVelX = _recentInputVelX;
                                _droppedUnits += Math.Abs(_targetY) + Math.Abs(_targetX);
                                _targetY = 0.0;
                                _targetX = 0.0;
                                SnapshotAndResetInputCountersLocked(out snapRawN, out snapRawMin, out snapRawMax, out snapInRawSum, out snapInUnits);
                                countersSnapshotted = true;
                            }
                            double baseExitY = CompensateBallisticWaitVel(vel, balRecentVelY, idleMs);
                            double baseExitX = CompensateBallisticWaitVel(velX, balRecentVelX, idleMs);
                            flingVelY = SoftKneeBallisticExit(CapBallisticVelByRecentInput(baseExitY * inertiaScale, balRecentVelY));
                            flingVelX = SoftKneeBallisticExit(CapBallisticVelByRecentInput(baseExitX * inertiaScale, balRecentVelX));
                            ballisticRelease = true;
                            releaseMode = "ballistic";
                            liftDecisionInputTicks = lastInTicks;
                            break;
                        }
                        if (caughtUp)
                        {
                            lock (_gate)
                            {
                                if (_lastInputTicks != lastInTicks)
                                    continue;
                                SnapshotAndResetInputCountersLocked(out snapRawN, out snapRawMin, out snapRawMax, out snapInRawSum, out snapInUnits);
                                countersSnapshotted = true;
                            }
                            releaseMode = "settle";
                            liftDecisionInputTicks = lastInTicks;
                            break;
                        }
                    }
                    else
                    {
                        if (Math.Abs(vel) > GlideMinEntryVel || Math.Abs(velX) > GlideMinEntryVel)
                        {
                            lock (_gate)
                            {
                                if (_lastInputTicks != lastInTicks)
                                    continue;
                                _droppedUnits += Math.Abs(_targetY) + Math.Abs(_targetX);
                                _targetY = 0.0;
                                _targetX = 0.0;
                            }
                            bool glideHorizontal = Math.Abs(velX) > Math.Abs(vel);
                            bool interruptedByInput;
                            double exitGlideVel;
                            if (glideHorizontal)
                            {
                                posX = RunGlide(timer, ticksPerSec, frameTicks, posX, velX, pos, true, lastInTicks,
                                    ref posXMin, ref posXMax, ref maxStepSeen, ref motionFrames,
                                    ref velReversals, ref accelMax, ref prevVelX,
                                    ref intSum, ref intSumSq, ref intMax, ref intN, ref lastDtSec,
                                    out interruptedByInput, out exitGlideVel);
                                velX = exitGlideVel;
                                prevVelX = exitGlideVel;
                            }
                            else
                            {
                                pos = RunGlide(timer, ticksPerSec, frameTicks, pos, vel, posX, false, lastInTicks,
                                    ref posMin, ref posMax, ref maxStepSeen, ref motionFrames,
                                    ref velReversals, ref accelMax, ref prevVel,
                                    ref intSum, ref intSumSq, ref intMax, ref intN, ref lastDtSec,
                                    out interruptedByInput, out exitGlideVel);
                                vel = exitGlideVel;
                                prevVel = exitGlideVel;
                            }
                            x1 = (int)Math.Round(posX) - FingerSepHimetric / 2;
                            x2 = (int)Math.Round(posX) + FingerSepHimetric / 2;
                            if (interruptedByInput && !_preemptRequested && !_stop)
                            {
                                // P1-2 fix: new scroll or reversal arrived during glide;
                                // resume live spring tracking immediately without lifting!
                                QueryPerformanceCounter(out prevTick);
                                nextDeadline = prevTick + frameTicks;
                                continue;
                            }
                            bool lateGlideInput = false;
                            lock (_gate)
                            {
                                if (!_stop && !_preemptRequested && _lastInputTicks != lastInTicks)
                                {
                                    lateGlideInput = true;
                                }
                                else
                                {
                                    SnapshotAndResetInputCountersLocked(out snapRawN, out snapRawMin, out snapRawMax, out snapInRawSum, out snapInUnits);
                                    countersSnapshotted = true;
                                }
                            }
                            if (lateGlideInput)
                            {
                                QueryPerformanceCounter(out prevTick);
                                nextDeadline = prevTick + frameTicks;
                                continue;
                            }
                            releaseMode = _preemptRequested ? "preempt" : "glide";
                            liftDecisionInputTicks = lastInTicks;
                            break;
                        }
                        if (caughtUp)
                        {
                            lock (_gate)
                            {
                                if (_lastInputTicks != lastInTicks)
                                    continue;
                                SnapshotAndResetInputCountersLocked(out snapRawN, out snapRawMin, out snapRawMax, out snapInRawSum, out snapInUnits);
                                countersSnapshotted = true;
                            }
                            releaseMode = "settle";
                            liftDecisionInputTicks = lastInTicks;
                            break;
                        }
                    }
                }

                x1 = (int)Math.Round(posX) - FingerSepHimetric / 2;
                x2 = (int)Math.Round(posX) + FingerSepHimetric / 2;
                ptp.AdvanceScanTimeExact((long)Math.Round(scanDt * 10000.0));
                Submit(x1, (int)Math.Round(pos), x2, (int)Math.Round(pos), true);
                lastDtSec = dt;
                flingVelY = vel;
                flingVelX = velX;
                if (!atEdge)
                {
                    preEdgeVelY = vel;
                    preEdgeVelX = velX;
                }

                {
                    double iv = scanDt * 1000.0;
                    intSum += iv; intSumSq += iv * iv; intN++;
                    if (iv > intMax) intMax = iv;
                }

                // If we exited during a non-edge settle only, never hits here.
            }

            // 3. Clean lift with nominal clamped ScanTime [70..95] ticks matched
            //    to actual WaitUsec sleep so Dpos/DScanTime is never corrupted by
            //    a 25 ms VM stall or 2.5 ms jitter.
            long lastScanDt = (long)Math.Round(lastDtSec * 10000.0);
            if (lastScanDt < MinExitScanDt) lastScanDt = MinExitScanDt;
            else if (lastScanDt > MaxExitScanDt) lastScanDt = MaxExitScanDt;
            double exitDtSec = lastScanDt / 10000.0;
            long exitSleepUsec = lastScanDt * 100L;

            double preLiftY = pos;
            double actualExitDy = 0.0;
            double actualExitDx = 0.0;
            double exitVel = 0.0;

            // Guard: NEVER fire a ballistic fling on a session with zero real
            // wheel events, or on a breakaway-primed tiny nudge session, so a
            // lone or gentle raw=2 nudge settles cleanly.
            if (ballisticRelease && countersSnapshotted && (snapRawN == 0 || (breakawayPrimed && (snapRawN <= 1 || (snapInUnits - breakawayBoostUnits) < PtpPanBreakawayUnits * 0.5))))
            {
                ballisticRelease = false;
                releaseMode = "settle";
            }

            if (ballisticRelease)
            {
                double clampedFlingY = ClampVel(flingVelY);
                double clampedFlingX = ClampVel(flingVelX);
                double exitPosY = pos + clampedFlingY * exitDtSec;
                double exitPosX = posX + clampedFlingX * exitDtSec;
                if (exitPosY < PadMinY) exitPosY = PadMinY;
                else if (exitPosY > PadMaxY) exitPosY = PadMaxY;
                if (exitPosX < PadMinX) exitPosX = PadMinX;
                else if (exitPosX > PadMaxX) exitPosX = PadMaxX;
                int prevY = (int)Math.Round(pos);
                int prevX = (int)Math.Round(posX);
                int exY = (int)Math.Round(exitPosY);
                int exX = (int)Math.Round(exitPosX);
                int prevHidY = VhfPtpClient.ToHidY(prevY);
                int exHidY = VhfPtpClient.ToHidY(exY);
                int prevHidX = VhfPtpClient.ToHidX(prevX);
                int exHidX = VhfPtpClient.ToHidX(exX);
                // NEVER emit a dead dy==0 && dx==0 HID ballistic exit frame.
                if (exHidY != prevHidY || exHidX != prevHidX)
                {
                    int ex1 = exX - FingerSepHimetric / 2;
                    int ex2 = exX + FingerSepHimetric / 2;
                    actualExitDy = exY - prevY;
                    actualExitDx = exX - prevX;
                    ptp.AdvanceScanTimeExact(lastScanDt);
                    Submit(ex1, exY, ex2, exY, true);
                    _outUnitsTotal += Math.Abs(actualExitDy) + Math.Abs(actualExitDx);
                    ScrollDebugLog.NotifyOutputActivity(Math.Abs(actualExitDy) + Math.Abs(actualExitDx));
                    WaitUsec(timer, exitSleepUsec);
                    pos = exitPosY;
                    posX = exitPosX;
                    x1 = ex1;
                    x2 = ex2;
                    if (pos < posMin) posMin = pos;
                    if (pos > posMax) posMax = pos;
                    if (posX < posXMin) posXMin = posX;
                    if (posX > posXMax) posXMax = posX;
                    exitVel = Math.Abs(clampedFlingY) >= Math.Abs(clampedFlingX) ? clampedFlingY : clampedFlingX;
                }
                else
                {
                    bool pinnedAtBoundary = pos <= ActiveMinY + 1 || pos >= ActiveMaxY - 1
                        || posX <= ActiveMinX + 1 || posX >= ActiveMaxX - 1;
                    releaseMode = forceLiftForEdgeWrap ? "edgeWrap" : ((edgeFrames > 0 || pinnedAtBoundary) ? "edgeStop" : "settle");
                }
            }

            int liftY = (int)Math.Round(pos);
            int liftX = (int)Math.Round(posX);
            x1 = liftX - FingerSepHimetric / 2;
            x2 = liftX + FingerSepHimetric / 2;

            // Zero-coast stationary dwell before TipUp when stopping explicitly
            // (CancelPending / SettleWithoutMomentum / EndDirectFling) and contacts
            // have already moved past the tap deadzone (motionFrames > 0).
            bool suppressMomNow;
            lock (_gate)
            {
                suppressMomNow = _suppressReleaseMomentum;
            }
            bool needStopDwell = (suppressMomNow || releaseMode == "directFling")
                && !ballisticRelease
                && !forceLiftForClutch
                && !forceLiftForEdgeWrap
                && !_preemptRequested
                && !_stop
                && motionFrames > 0;
            bool dwellInterrupted = false;
            if (needStopDwell && _zeroHidFrames < StopDwellFrames)
            {
                vel = 0.0;
                velX = 0.0;
                prevVel = 0.0;
                prevVelX = 0.0;
                int dwellTries = 0;
                while (!_stop && !_preemptRequested && _zeroHidFrames < StopDwellFrames && dwellTries < MaxStopDwellFrames)
                {
                    bool resumeForNewInput;
                    lock (_gate)
                    {
                        resumeForNewInput = !_suppressReleaseMomentum
                            && (_lastInputTicks != liftDecisionInputTicks
                                || Math.Abs(_targetY) >= 1.0
                                || Math.Abs(_targetX) >= 1.0);
                    }
                    if (resumeForNewInput)
                    {
                        dwellInterrupted = true;
                        break;
                    }
                    WaitUsec(timer, (long)(1000000.0 / FrameRateHz));
                    if (_stop || _preemptRequested) break;
                    lock (_gate)
                    {
                        resumeForNewInput = !_suppressReleaseMomentum
                            && (_lastInputTicks != liftDecisionInputTicks
                                || Math.Abs(_targetY) >= 1.0
                                || Math.Abs(_targetX) >= 1.0);
                    }
                    if (resumeForNewInput)
                    {
                        dwellInterrupted = true;
                        break;
                    }
                    ptp.AdvanceScanTimeExact(ScanStepUnits);
                    bool okDwell = Submit(x1, liftY, x2, liftY, true);
                    dwellTries++;
                    lastScanDt = ScanStepUnits;
                    exitDtSec = ScanStepUnits / 10000.0;
                    exitSleepUsec = ScanStepUnits * 100L;
                    if (!okDwell) break;
                }
            }

            // Atomic final check: if we were NOT forced to lift for edge wrap
            // or clutch and new wheel input arrived during the exit/hold wait,
            // mark active so PumpLoop continues immediately with zero lost delta.
            if (!forceLiftForEdgeWrap && !forceLiftForClutch)
            {
                lock (_gate)
                {
                    if (dwellInterrupted || (_lastInputTicks != liftDecisionInputTicks && (Math.Abs(_targetY) >= 1.0 || Math.Abs(_targetX) >= 1.0)))
                    {
                        _active = true;
                    }
                }
            }

            bool stopOsInertia;
            lock (_gate)
            {
                // During gesture preemption, only call StopInertia() on SyntheticPtpClient
                // (instant InjectTouchpadAction); skip the ~40 ms HID SendHidInertiaCatchTap
                // on VhfPtpClient/UsbipPtpClient so scroll-to-gesture transitions stay instant.
                // Never call StopInertia() from normal brakeHard lifts (brakeHard already
                // decays velocity to 0 and holds stationary frames before lifting).
                bool allowPreemptStop = (releaseMode == "preempt") && (ptp is SyntheticPtpClient);
                stopOsInertia = !dwellInterrupted
                    && (allowPreemptStop
                        || releaseMode == "directFling"
                        || (_suppressReleaseMomentum && releaseMode != "preempt"));
            }
            ScrollDebugLog.LogLift(sid, releaseMode, preLiftY, liftY, actualExitDy, actualExitDx, lastScanDt, exitDtSec * 1000.0, exitVel);
            ptp.AdvanceScanTimeExact(lastScanDt);
            Submit(x1, liftY, x2, liftY, false);
            WaitUsec(timer, exitSleepUsec);
            ptp.AdvanceScanTimeExact(lastScanDt);
            SubmitEmpty();
            if (stopOsInertia)
            {
                try { ptp.StopInertia(); } catch { }
            }
            if (!forceLiftForClutch && !forceLiftForEdgeWrap)
            {
                lock (_gate)
                {
                    _consecutiveClutches = 0;
                    _lastClutchDirY = 0;
                    _lastClutchDirX = 0;
                    if (_lastInputTicks == liftDecisionInputTicks)
                    {
                        _wasFastSpin = false;
                        _fastSpinTicks = 0;
                        _fastSpinPeaked = false;
                        _decelArrestTicks = 0;
                        _peakRecentVel = 0.0;
                        _directFlingActive = false;
                        _directFlingEnded = false;
                        _suppressReleaseMomentum = false;
                        _directFlingDx = 0.0;
                        _directFlingDy = 0.0;
                        ClearRecentInputAllLocked();
                    }
                }
            }

            if (forceLiftForClutch || forceLiftForEdgeWrap)
            {
                // Brief clean empty gap (~22 ms) so Windows DirectManipulation
                // finishes gesture N cleanly before gesture N+1 opens at the
                // opposite end with fresh contact IDs and a moving re-touch.
                WaitUsec(timer, ClutchLiftGapUsec);
            }

            double rawMin, rawMax, inRawSum, inUnits, droppedU, outUnits, maxIoMs;
            int rawN, outFrames, ioFail;
            lock (_gate)
            {
                if (!countersSnapshotted)
                {
                    SnapshotAndResetInputCountersLocked(out snapRawN, out snapRawMin, out snapRawMax, out snapInRawSum, out snapInUnits);
                }
                rawMin = snapRawMin; rawMax = snapRawMax; rawN = snapRawN;
                inRawSum = snapInRawSum; inUnits = snapInUnits; droppedU = _droppedUnits;
                outFrames = _outFrames; outUnits = _outUnitsTotal;
                ioFail = _ioctlFailSession; maxIoMs = _maxIoctlMs;
            }
            double ivMean = intN > 0 ? intSum / intN : 0.0;
            double ivVar = intN > 0 ? (intSumSq / intN) - (ivMean * ivMean) : 0.0;
            double ivStd = ivVar > 0 ? Math.Sqrt(ivVar) : 0.0;
            ScrollDebugLog.LogSessionEnd(sid, rawN, inRawSum, inUnits, outFrames, motionFrames,
                outUnits, droppedU, posMin, posMax, posXMin, posXMax, edgeFrames, maxStepSeen,
                velReversals, accelMax, releaseMode, exitVel, exitDtSec * 1000.0, lastScanDt,
                ioFail, maxIoMs);
            if (InputDebugStream.Enabled)
            {
                InputDebugStream.Record(
                    InputDebugStream.SourceOutputPtp,
                    InputDebugStream.KindPtpSessionEnd,
                    0, 0,
                    rawN, motionFrames,
                    outUnits, exitVel,
                    0, (byte)ScrollMode.Ptp,
                    InputDebugStream.FlagSwallowed,
                    releaseMode);
            }
            if (_log != null)
                _log(string.Format("PtpScroll session end: submitted={0} failed={1} motionFrames={2} maxStep={3:F1} posY=[{4:F0}..{5:F0}] posX=[{16:F0}..{17:F0}] edgeFrames={6} rawEvents={7} rawAbs=[{8:F0}..{9:F0}] inUnits={22:F1} outUnits={23:F1} droppedUnits={24:F1} frameMs mean={10:F2} std={11:F2} max={12:F2} n={13} velReversals={14} accelMax={15:F0} releaseMode={18} exitVel={19:F0} lastDtMs={20:F2} lastScanDt={21}",
                    _submitted, _failed, motionFrames, maxStepSeen, posMin, posMax, edgeFrames, rawN, rawMin, rawMax, ivMean, ivStd, intMax, intN, velReversals, accelMax, posXMin, posXMax, releaseMode, exitVel, exitDtSec * 1000.0, lastScanDt, inUnits, outUnits, droppedU));
        }

        private static double CompensateBallisticWaitVel(double springVel, double recentInputVel, double idleMs)
        {
            double decayedRecent = recentInputVel;
            if (idleMs > 0.0)
            {
                decayedRecent = recentInputVel * Math.Exp(-idleMs / RecentVelDecayTauMs);
            }
            double absSpring = Math.Abs(springVel);
            double absRecent = Math.Abs(decayedRecent);
            if (absSpring <= 1500.0 || absRecent <= absSpring || Math.Sign(springVel) != Math.Sign(decayedRecent))
                return springVel;
            double boosted = Math.Min(absSpring * 1.95, absRecent * 0.55);
            if (boosted < absSpring) boosted = absSpring;
            if (boosted > MaxVel) boosted = MaxVel;
            return springVel < 0.0 ? -boosted : boosted;
        }

        private static double ClampVel(double v)
        {
            if (v > MaxVel) return MaxVel;
            if (v < -MaxVel) return -MaxVel;
            return v;
        }

        private static double ClampVelTo(double v, double maxVel)
        {
            if (v > maxVel) return maxVel;
            if (v < -maxVel) return -maxVel;
            return v;
        }

        private static double CapBallisticVelByRecentInput(double rawFlingVel, double recentInputVel)
        {
            double clamped = ClampVel(rawFlingVel);
            double cap = Math.Max(Math.Abs(recentInputVel) * BallisticRecentVelMult, BallisticRecentVelMinFloor);
            if (cap > MaxVel) cap = MaxVel;
            if (clamped > cap) return cap;
            if (clamped < -cap) return -cap;
            return clamped;
        }

        // C1 soft-knee applied to the ballistic exit velocity at lift ONLY: speeds
        // up to BallisticExitSoftKnee (14,000 u/s) pass through 1:1; above that
        // they compress smoothly toward MaxBallisticExitVel (22,000 u/s) so a max
        // 68,000 u/s flick exits at ~20,968 u/s, below DirectManipulation's runaway
        // threshold, with no discontinuity in slope at the knee.
        private static double SoftKneeBallisticExit(double v)
        {
            double mag = Math.Abs(v);
            if (mag <= BallisticExitSoftKnee) return v;
            double span = MaxBallisticExitVel - BallisticExitSoftKnee;
            double excess = mag - BallisticExitSoftKnee;
            double compressed = BallisticExitSoftKnee + span * (excess / (excess + span));
            return v >= 0.0 ? compressed : -compressed;
        }

        private void ClearRecentInputAxisLocked(bool isHorizontal)
        {
            for (int i = 0; i < _recentInCount; i++)
            {
                int idx = (_recentInHead - 1 - i + RecentInputRingCap) % RecentInputRingCap;
                if (isHorizontal) _recentInDx[idx] = 0.0;
                else _recentInDy[idx] = 0.0;
            }
            if (isHorizontal) _recentInputVelX = 0.0;
            else _recentInputVelY = 0.0;
        }

        private void ClearRecentInputAllLocked()
        {
            _recentInHead = 0;
            _recentInCount = 0;
            _recentInputVelX = 0.0;
            _recentInputVelY = 0.0;
        }

        private void RecordRecentInputLocked(long nowTicks, double dx, double dy, double qpf)
        {
            if (_recentInCount > 0)
            {
                int prevIdx = (_recentInHead - 1 + RecentInputRingCap) % RecentInputRingCap;
                double gapSec = (nowTicks - _recentInTicks[prevIdx]) / qpf;
                if (gapSec > 0.300 || gapSec < 0.0)
                {
                    ClearRecentInputAllLocked();
                }
            }
            _recentInTicks[_recentInHead] = nowTicks;
            _recentInDx[_recentInHead] = dx;
            _recentInDy[_recentInHead] = dy;
            _recentInHead = (_recentInHead + 1) % RecentInputRingCap;
            if (_recentInCount < RecentInputRingCap) _recentInCount++;

            double sumDx = 0.0;
            double sumDy = 0.0;
            int inWinCount = 0;
            long oldestInWinTicks = nowTicks;
            bool hasAnchorBeforeWin = false;
            long anchorBeforeWinTicks = nowTicks;

            for (int i = 0; i < _recentInCount; i++)
            {
                int idx = (_recentInHead - 1 - i + RecentInputRingCap) % RecentInputRingCap;
                long sampleTicks = _recentInTicks[idx];
                double ageSec = (nowTicks - sampleTicks) / qpf;
                if (ageSec <= RecentInputWindowSec)
                {
                    sumDx += _recentInDx[idx];
                    sumDy += _recentInDy[idx];
                    oldestInWinTicks = sampleTicks;
                    inWinCount++;
                }
                else
                {
                    anchorBeforeWinTicks = sampleTicks;
                    hasAnchorBeforeWin = true;
                    break;
                }
            }

            double spanSec;
            if (hasAnchorBeforeWin)
            {
                spanSec = (nowTicks - anchorBeforeWinTicks) / qpf;
            }
            else if (inWinCount >= 2)
            {
                spanSec = ((nowTicks - oldestInWinTicks) / qpf) * ((double)inWinCount / (double)(inWinCount - 1));
            }
            else
            {
                spanSec = 0.160;
            }
            if (spanSec < 0.015) spanSec = 0.015;
            _recentInputVelX = sumDx / spanSec;
            _recentInputVelY = sumDy / spanSec;
        }

        private static double GetTaperedClutchCarryVel(int consecutive)
        {
            if (consecutive >= 3) return MaxClutchCarryVel3;
            if (consecutive >= 2) return MaxClutchCarryVel2;
            return MaxClutchCarryVel;
        }

        private static double GetTaperedClutchBacklog(int consecutive)
        {
            if (consecutive >= 3) return MaxClutchCarryRemainder3;
            if (consecutive >= 2) return MaxClutchCarryRemainder2;
            return MaxClutchCarryRemainder;
        }

        // DragCurve release glide. Entered from RunOneSession when the user has
        // stopped feeding ticks, the fingers are NOT pinned at the pad edge, and
        // the spring's exit velocity exceeds GlideMinEntryVel. The fingers are
        // held down (TipSwitch=1) the whole glide and coast to a stop on the
        // analytical DragCurve, then control returns for the single clean lift.
        //
        // Continuity: the DragCurve is built with initialSpeed == the spring's
        // exit velocity, so the glide's first-frame speed matches the spring's
        // last-frame speed (C^1 at the handoff). DragCurve decays speed
        // monotonically toward zero, so velocity never reverses during the tail
        // (velReversals stays 0). All verified invariants are preserved:
        // absolute-deadline pacing, clamped dt, ScanTime stamped from the exact
        // measured dt (AdvanceScanTimeExact), Math.Round positions, physical pad
        // bounds, and the held-at-edge (no mid-scroll lift) behaviour.
        private double RunGlide(IntPtr timer, double ticksPerSec, long frameTicks,
            double axisPos, double entryVel, double otherAxisAnchor, bool horizontal, long entryInputTicks,
            ref double axisMin, ref double axisMax, ref double maxStepSeen, ref int motionFrames,
            ref int velReversals, ref double accelMax, ref double prevAxisVel,
            ref double intSum, ref double intSumSq, ref double intMax, ref int intN, ref double lastDtSec,
            out bool interruptedByInput, out double exitVel)
        {
            interruptedByInput = false;
            exitVel = entryVel;
            double speed = Math.Abs(entryVel);
            // Guard the DragCurve contract: |initialSpeed| must exceed |stopSpeed|.
            if (speed <= GlideStopSpeed) return axisPos;
            double sign = entryVel >= 0.0 ? 1.0 : -1.0;

            DragCurve curve;
            try
            {
                curve = new DragCurve(DragCoefficient, DragExponent, entryVel, sign * GlideStopSpeed);
            }
            catch (Exception ex)
            {
                if (_log != null) _log("PtpScroll glide skipped: " + ex.Message);
                return axisPos;
            }

            double totalTime = curve.TimeInterval.Upper;
            double totalDist = Math.Abs(curve.DistanceInterval.Length);
            if (totalTime <= 0.0 || totalDist <= 0.0) return axisPos;
            // Enforce macOS TouchAnimatorBase.swift:66 maxAnimationDuration = 1.5s
            // safety ceiling (scaled only when user explicitly raises InertiaStrength > 1.0).
            double maxGlideSec = (_inertiaStrength <= 1.05) ? 1.5 : (1.5 * _inertiaStrength);
            if (totalTime > maxGlideSec) totalTime = maxGlideSec;

            double startPos = axisPos;
            double glideClock = 0.0;
            double padMin = horizontal ? PadMinX : PadMinY;
            double padMax = horizontal ? PadMaxX : PadMaxY;

            long prevTick; QueryPerformanceCounter(out prevTick);
            long nextDeadline = prevTick + frameTicks;

            while (!_stop && !_preemptRequested)
            {
                long nowTick; QueryPerformanceCounter(out nowTick);
                long waitTicks = nextDeadline - nowTick;
                if (waitTicks > 0)
                    WaitUsec(timer, waitTicks * 1000000L / (long)ticksPerSec);
                if (_stop || _preemptRequested) break;

                // P1-2 fix: poll for any new input or direction reversal so a 1-2s
                // glide yields immediately on the next 8ms frame.
                bool gotNewInput;
                lock (_gate)
                {
                    gotNewInput = (_lastInputTicks != entryInputTicks)
                        || _reverseY || _reverseX
                        || Math.Abs(_targetY) >= 1.0 || Math.Abs(_targetX) >= 1.0;
                }
                if (gotNewInput)
                {
                    interruptedByInput = true;
                    break;
                }

                QueryPerformanceCounter(out nowTick);
                double rawDt = (nowTick - prevTick) / ticksPerSec;
                double dt = rawDt;
                if (dt < DtMin) dt = DtMin; else if (dt > DtMax) dt = DtMax;
                double scanDt = rawDt;
                if (scanDt < DtMin) scanDt = DtMin; else if (scanDt > ScanDtMax) scanDt = ScanDtMax;
                prevTick = nowTick;
                nextDeadline += frameTicks;
                if (nextDeadline < nowTick) nextDeadline = nowTick + frameTicks;

                glideClock += dt;
                double tUnit = glideClock / totalTime;
                if (tUnit >= 1.0) tUnit = 1.0;

                double disp = curve.Evaluate(tUnit) * totalDist;
                double prevPos = axisPos;
                axisPos = startPos + disp;

                if (axisPos < padMin) axisPos = padMin;
                else if (axisPos > padMax) axisPos = padMax;

                double step = axisPos - prevPos;
                if (step > MaxStepPerFrame) { step = MaxStepPerFrame; axisPos = prevPos + step; }
                else if (step < -MaxStepPerFrame) { step = -MaxStepPerFrame; axisPos = prevPos + step; }
                double mag = Math.Abs(step);
                if (mag > maxStepSeen) maxStepSeen = mag;
                if (mag > 0.01)
                {
                    motionFrames++;
                    _outUnitsTotal += mag;
                    ScrollDebugLog.NotifyOutputActivity(mag);
                }
                if (axisPos < axisMin) axisMin = axisPos;
                if (axisPos > axisMax) axisMax = axisPos;
                double vApprox = step / dt;
                if (prevAxisVel != 0.0 && Math.Sign(vApprox) != Math.Sign(prevAxisVel) && Math.Abs(vApprox) > SettleVel)
                    velReversals++;
                double dvel = Math.Abs(vApprox - prevAxisVel);
                if (dvel > accelMax) accelMax = dvel;
                prevAxisVel = vApprox;
                exitVel = vApprox;
                lastDtSec = dt;

                int cx = (int)Math.Round(horizontal ? axisPos : otherAxisAnchor);
                int cy = (int)Math.Round(horizontal ? otherAxisAnchor : axisPos);
                int x1 = cx - FingerSepHimetric / 2;
                int x2 = cx + FingerSepHimetric / 2;
                IPtpTransport ptp = _sessionPtp;
                if (ptp == null) break;
                ptp.AdvanceScanTimeExact((long)Math.Round(scanDt * 10000.0));
                Submit(x1, cy, x2, cy, true);

                {
                    double iv = scanDt * 1000.0;
                    intSum += iv; intSumSq += iv * iv; intN++;
                    if (iv > intMax) intMax = iv;
                }

                if (tUnit >= 1.0) break;
                if (axisPos <= padMin || axisPos >= padMax) break;
            }

            return axisPos;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stop = true;
            try { _wake.Set(); } catch (ObjectDisposedException) { }
            Thread p = _pump;
            bool exited = true;
            if (p != null && p.IsAlive && Thread.CurrentThread != p)
            {
                exited = p.Join(200);
            }
            if (exited)
            {
                try { _wake.Dispose(); } catch { }
                try { _idleEvent.Dispose(); } catch { }
            }
        }
    }
}
