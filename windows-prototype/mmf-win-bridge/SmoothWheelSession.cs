using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MmfWinBridge
{
    /// <summary>
    /// Smooth 120 Hz high-resolution SendInput wheel fallback for apps that
    /// IGNORE Windows Precision Touchpad 2-finger pan contacts (WinRust and
    /// other custom Win32 / Rust / egui / winit / legacy apps that never opted
    /// into DirectManipulation touch panning). Those apps only honour the
    /// legacy WM_MOUSEWHEEL / WM_MOUSEHWHEEL path, so PtpScrollSession's
    /// virtual-touchpad contacts do nothing for them.
    ///
    /// This session integrates pending wheel deltas with a critically-damped
    /// spring on a persistent 120 Hz pump thread and emits the accumulated
    /// motion as integer high-resolution wheel deltas via SendInput
    /// (MOUSEEVENTF_WHEEL / MOUSEEVENTF_HWHEEL, wheel units where 120 = one
    /// notch). A fractional sub-unit accumulator carries the remainder between
    /// frames so there is ZERO rounding drift over a long scroll.
    ///
    /// Every injected event stamps MOUSEINPUT.dwExtraInfo with MagicTag
    /// ("MMFW"), so the WH_MOUSE_LL hook can instantly recognise its OWN
    /// injected wheel events and pass them straight through with no feedback
    /// loop.
    /// </summary>
    public sealed class SmoothWheelSession : IDisposable
    {
        // "MMFW" tag written into every injected MOUSEINPUT.dwExtraInfo so the
        // low-level mouse hook can identify and pass through its own events
        // without re-processing them (zero feedback loop).
        public const ulong MagicTag = 0x4D4D4657UL; // 'M' 'M' 'F' 'W'
        private static readonly UIntPtr MagicExtraInfo = new UIntPtr(0x4D4D4657);

        // 120 Hz pump cadence: one frame every 8.333 ms. Matches a real
        // Precision Touchpad report rate and keeps emitted wheel motion smooth.
        private const double FrameRateHz = 120.0;
        private const double FramePeriodUsec = 1000000.0 / FrameRateHz; // ~8333 us

        // Critically-damped spring: pos chases the queued target, vel is the
        // carried state that keeps velocity C^1 (continuous) across discrete
        // wheel deltas so there is no per-frame sawtooth. omega is the natural
        // frequency (rad/s); a critically-damped spring has damping = 2*omega
        // and never overshoots. Config-driven via ApplyConfig (P1-1).
        private double _springOmega = 16.0;
        private MomentumArrestMode _momentumArrest = MomentumArrestMode.Deceleration;

        // Settle thresholds (wheel units, units/sec): once the remaining target
        // and velocity are both below these the gesture is done and the pump
        // parks again.
        private const double SettleDist = 0.5;
        private const double SettleVel = 2.0;

        // Cap the queued (pending) wheel backlog so a burst of huge
        // high-resolution deltas cannot accumulate into a massive runaway
        // scroll. ~20 notches of backlog is plenty for a fast flick.
        private const double MaxPending = 2400.0;

        // QPC dt clamp (seconds): ignore absurd frame gaps (debugger break, VM
        // stall) so one late frame cannot inject a huge velocity spike.
        private const double DtMin = 0.002;
        private const double DtMax = 0.025;

        // Max wheel velocity (wheel units/sec). Clamping VELOCITY (not the
        // per-frame step) keeps motion continuous: a huge queued target rides
        // this ceiling smoothly instead of hitting a step cap. 30000 units/sec
        // is 250 notches/sec, far faster than any real scroll.
        private const double MaxVel = 30000.0;

        private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
        private const uint TIMER_ALL_ACCESS = 0x1F0003;

        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const uint MOUSEEVENTF_HWHEEL = 0x1000;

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

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        // Exact Win32 x64 layout. INPUT = DWORD type + union; on x64 the union
        // is 8-byte aligned, so the whole struct is 40 bytes with NO explicit
        // 32-bit pad field needed (the natural alignment after 'type' supplies
        // it). MOUSEINPUT itself is a clean sequential struct.
        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        private readonly Action<string> _log;

        private readonly object _gate = new object();
        private Thread _pump;
        private volatile bool _stop;
        private volatile bool _disposed;
        // Persistent pump: created once on first input, parks on _wake between
        // gestures instead of spawning a Thread per gesture inside the
        // WH_MOUSE_LL callback.
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private volatile bool _started;

        private void SignalWakeSafe()
        {
            if (_disposed) return;
            try { _wake.Set(); }
            catch (ObjectDisposedException) { }
        }

        // Pending (queued) wheel target in wheel units, fed by AddWheel and
        // drained by the pump. The spring chases these toward zero.
        private double _pendingX;
        private double _pendingY;
        // Direction-reversal flags set by AddWheel and consumed at the top of a
        // pump frame: on a flip the stale opposing backlog + velocity on that
        // axis is zeroed so the reversal is crisp and instant.
        private bool _reverseX;
        private bool _reverseY;
        private bool _cancelRequested;
        private bool _active;

        // Reused single-element buffer so AddWheel's path and the pump never
        // allocate per event. Protected by _emitGate (pump-thread only in
        // practice, but kept isolated for clarity).
        private readonly INPUT[] _inBuf = new INPUT[1];

        // Health: trips false only on a fatal unhandled pump exception, so the
        // hook stops swallowing wheel events and native scrolling resumes.
        private volatile bool _healthy = true;

        public SmoothWheelSession(Action<string> logger)
        {
            _log = logger;
        }

        public bool Healthy { get { return _healthy; } }

        /// <summary>
        /// Live-apply a config snapshot so SmoothWheel honours Smoothness,
        /// InertiaStrength, and MomentumArrest (P1-1).
        /// </summary>
        public void ApplyConfig(MmfConfig cfg)
        {
            if (cfg == null) return;
            lock (_gate)
            {
                double baseOmega;
                if (cfg.Smoothness == SmoothnessPreset.Off) baseOmega = 38.0;
                else if (cfg.Smoothness == SmoothnessPreset.Regular) baseOmega = 22.0;
                else baseOmega = 14.0;

                double inertia = cfg.InertiaStrength;
                if (inertia < 0.25) inertia = 0.25;
                else if (inertia > 2.5) inertia = 2.5;

                // Higher InertiaStrength lowers omega (gentler, longer coast);
                // lower InertiaStrength raises omega (crisper stop). Keep omega <= 44
                // so omega * dt <= 0.37 at 120 Hz (strictly stable semi-implicit Euler).
                double omega = baseOmega / Math.Sqrt(inertia);
                if (omega < 8.0) omega = 8.0;
                else if (omega > 44.0) omega = 44.0;
                _springOmega = omega;
                _momentumArrest = cfg.MomentumArrest;
            }
        }

        /// <summary>
        /// Feed a wheel movement in standard Win32 wheel units (120 = one
        /// notch; high-resolution devices send larger/fractional values).
        /// dyWheelUnits drives MOUSEEVENTF_WHEEL (vertical), dxWheelUnits drives
        /// MOUSEEVENTF_HWHEEL (horizontal). When directionChanged is true the
        /// stale opposing backlog + velocity on the moving axis is zeroed on
        /// the next pump frame so the reversal feels instant. This path does
        /// ZERO disk I/O and never blocks (safe from the hook callback).
        /// </summary>
        public void AddWheel(double dxWheelUnits, double dyWheelUnits, bool directionChanged)
        {
            if (_disposed) return;
            lock (_gate)
            {
                if (directionChanged)
                {
                    if (dxWheelUnits != 0.0)
                    {
                        _reverseX = true;
                        if (_momentumArrest != MomentumArrestMode.Off
                            && _pendingX != 0.0 && Math.Sign(_pendingX) != Math.Sign(dxWheelUnits))
                        {
                            _pendingX = 0.0;
                        }
                    }
                    if (dyWheelUnits != 0.0)
                    {
                        _reverseY = true;
                        if (_momentumArrest != MomentumArrestMode.Off
                            && _pendingY != 0.0 && Math.Sign(_pendingY) != Math.Sign(dyWheelUnits))
                        {
                            _pendingY = 0.0;
                        }
                    }
                }
                _pendingX += dxWheelUnits;
                _pendingY += dyWheelUnits;
                if (_pendingX > MaxPending) _pendingX = MaxPending;
                else if (_pendingX < -MaxPending) _pendingX = -MaxPending;
                if (_pendingY > MaxPending) _pendingY = MaxPending;
                else if (_pendingY < -MaxPending) _pendingY = -MaxPending;
                if (!_active && _healthy) _active = true;
            }
            EnsurePump();
            SignalWakeSafe();
        }

        /// <summary>
        /// Drop any queued wheel motion so the active session settles and the
        /// pump parks on the next frame. Used e.g. when Ctrl is pressed (zoom)
        /// so trailing scroll frames do not fight a zoom gesture. Does NOT kill
        /// the pump.
        /// </summary>
        public void CancelPending()
        {
            if (_disposed) return;
            lock (_gate)
            {
                _pendingX = 0.0;
                _pendingY = 0.0;
                _cancelRequested = true;
            }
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
            if (usec <= 0) return;
            if (timer != IntPtr.Zero)
            {
                long due = -usec * 10L; // relative 100ns units
                if (SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
                {
                    WaitForSingleObject(timer, 50);
                    return;
                }
            }
            Thread.Sleep((int)Math.Max(1, usec / 1000));
        }

        // Emit one integer high-resolution wheel delta, tagged with MagicTag so
        // the low-level hook passes it straight through.
        private void EmitWheel(int delta, bool horizontal)
        {
            if (delta == 0) return;
            MOUSEINPUT mi = new MOUSEINPUT();
            mi.dx = 0;
            mi.dy = 0;
            mi.mouseData = unchecked((uint)delta);
            mi.dwFlags = horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL;
            mi.time = 0;
            mi.dwExtraInfo = MagicExtraInfo;

            _inBuf[0].type = INPUT_MOUSE;
            _inBuf[0].u.mi = mi;
            SendInput(1, _inBuf, Marshal.SizeOf(typeof(INPUT)));
        }

        // Persistent pump: parks on _wake between gestures, so there is exactly
        // one long-lived thread for the process lifetime. A single try/catch
        // wraps the whole loop; only a fatal unhandled exception trips Healthy.
        private void PumpLoop()
        {
            timeBeginPeriod(1); // 1 ms system timer resolution for steady cadence
            IntPtr timer = CreateTimer();
            try
            {
                while (!_stop)
                {
                    bool pending;
                    lock (_gate)
                    {
                        pending = _active && (Math.Abs(_pendingX) > SettleDist || Math.Abs(_pendingY) > SettleDist);
                    }
                    if (!pending)
                    {
                        _wake.WaitOne(250);
                        if (_stop) break;
                        continue;
                    }
                    RunOneSession(timer);
                    lock (_gate)
                    {
                        _active = Math.Abs(_pendingX) > SettleDist || Math.Abs(_pendingY) > SettleDist;
                    }
                }
            }
            catch (Exception ex)
            {
                // A pump exception must NEVER silently kill scrolling. Mark
                // unhealthy so the hook stops swallowing wheel events and
                // native scroll resumes.
                _healthy = false;
                lock (_gate) { _active = false; }
                if (_log != null) _log("SmoothWheel pump EXCEPTION: " + ex.Message);
            }
            finally
            {
                if (timer != IntPtr.Zero) CloseHandle(timer);
                timeEndPeriod(1);
            }
        }

        // One smooth scroll from first queued delta to settle, paced on an
        // absolute QPC deadline and driven by a critically-damped spring per
        // axis. The spring position is expressed in wheel units; each frame the
        // integer part of the moved step is emitted via SendInput and the
        // fractional remainder is carried in a sub-unit accumulator so there is
        // ZERO rounding drift over the whole gesture.
        private void RunOneSession(IntPtr timer)
        {
            long qpf; QueryPerformanceFrequency(out qpf);
            double ticksPerSec = qpf;
            long frameTicks = (long)(ticksPerSec / FrameRateHz);

            double velX = 0.0, velY = 0.0;
            // Sub-unit accumulators: carry the fractional wheel delta not yet
            // emitted so repeated small fractions eventually emit a whole unit.
            double accX = 0.0, accY = 0.0;

            long prevTick; QueryPerformanceCounter(out prevTick);
            long nextDeadline = prevTick + frameTicks;

            while (!_stop)
            {
                // Absolute-deadline pacing: wait until nextDeadline, then set
                // the NEXT deadline from the previous one (not from "now"), so
                // cadence does not drift with per-frame work time.
                long nowTick; QueryPerformanceCounter(out nowTick);
                long waitTicks = nextDeadline - nowTick;
                if (waitTicks > 0)
                    WaitUsec(timer, waitTicks * 1000000L / (long)ticksPerSec);
                QueryPerformanceCounter(out nowTick);
                double dt = (nowTick - prevTick) / ticksPerSec;
                if (dt < DtMin) dt = DtMin; else if (dt > DtMax) dt = DtMax;
                prevTick = nowTick;
                nextDeadline += frameTicks;
                if (nextDeadline < nowTick) nextDeadline = nowTick + frameTicks;

                double targetX, targetY;
                bool reverseX, reverseY;
                bool cancelRequested;
                double w;
                MomentumArrestMode arrest;
                lock (_gate)
                {
                    targetX = _pendingX;
                    targetY = _pendingY;
                    reverseX = _reverseX;
                    reverseY = _reverseY;
                    _reverseX = false;
                    _reverseY = false;
                    cancelRequested = _cancelRequested;
                    _cancelRequested = false;
                    w = _springOmega;
                    arrest = _momentumArrest;
                }

                if (cancelRequested)
                {
                    velX = 0.0;
                    velY = 0.0;
                    accX = 0.0;
                    accY = 0.0;
                }

                // Crisp reversal: on a direction flip, drop the stale opposing
                // velocity and sub-unit remainder on that axis so the scroll
                // changes direction instantly (honoring MomentumArrestMode).
                if (arrest != MomentumArrestMode.Off)
                {
                    if (reverseX && velX != 0.0 && (targetX == 0.0 || Math.Sign(velX) != Math.Sign(targetX)))
                    {
                        velX = 0.0;
                        accX = 0.0;
                    }
                    if (reverseY && velY != 0.0 && (targetY == 0.0 || Math.Sign(velY) != Math.Sign(targetY)))
                    {
                        velY = 0.0;
                        accY = 0.0;
                    }
                }

                // Closed-form critically-damped spring integration (New P1-2 fix):
                // unconditionally stable for ALL omega (up to 44+) and ALL frame
                // stalls (up to DtMax = 25 ms), with zero velocity sign-flip, zero
                // oscillation, and zero overshoot.
                double decay = Math.Exp(-w * dt);
                double stepX = StepCriticallyDamped(targetX, ref velX, w, dt, decay, arrest != MomentumArrestMode.Off);
                double stepY = StepCriticallyDamped(targetY, ref velY, w, dt, decay, arrest != MomentumArrestMode.Off);

                // Consume the moved step from the shared backlog (never below
                // the amount actually present).
                lock (_gate)
                {
                    _pendingX -= stepX;
                    _pendingY -= stepY;
                    if (_pendingX > MaxPending) _pendingX = MaxPending;
                    else if (_pendingX < -MaxPending) _pendingX = -MaxPending;
                    if (_pendingY > MaxPending) _pendingY = MaxPending;
                    else if (_pendingY < -MaxPending) _pendingY = -MaxPending;
                }

                // Sub-unit accumulator: add this frame's fractional step, emit
                // only the whole-unit part, carry the remainder. This keeps the
                // emitted integer wheel deltas free of rounding drift.
                accX += stepX;
                accY += stepY;
                int emitX = (int)accX; // truncates toward zero
                int emitY = (int)accY;
                accX -= emitX;
                accY -= emitY;

                if (emitY != 0) EmitWheel(emitY, false);
                if (emitX != 0) EmitWheel(emitX, true);

                // Done once both axes have caught up (backlog and velocity both
                // below the settle thresholds). Flush any residual sub-unit so
                // the final fractional delta is not lost.
                double remX, remY;
                lock (_gate) { remX = _pendingX; remY = _pendingY; }
                bool settledX = Math.Abs(remX) <= SettleDist && Math.Abs(velX) <= SettleVel;
                bool settledY = Math.Abs(remY) <= SettleDist && Math.Abs(velY) <= SettleVel;
                if (settledX && settledY)
                {
                    int finalX = (int)Math.Round(accX + remX);
                    int finalY = (int)Math.Round(accY + remY);
                    if (finalY != 0) EmitWheel(finalY, false);
                    if (finalX != 0) EmitWheel(finalX, true);
                    lock (_gate) { _pendingX = 0.0; _pendingY = 0.0; }
                    break;
                }
            }
        }

        // Exact closed-form critically-damped spring step toward remaining `target`.
        // Unconditionally stable for arbitrary omega and dt (never flips velocity
        // sign or diverges under VM frame stalls).
        private static double StepCriticallyDamped(double target, ref double vel, double w, double dt, double decay, bool preventOpposing)
        {
            if (Math.Abs(target) < 1e-9 && (preventOpposing || Math.Abs(vel) < 1e-9))
            {
                vel = 0.0;
                return 0.0;
            }
            double r0 = -target;
            double c2 = vel + w * r0;
            double r1 = (r0 + c2 * dt) * decay;
            double v1 = (vel - w * c2 * dt) * decay;
            if (v1 > MaxVel) v1 = MaxVel;
            else if (v1 < -MaxVel) v1 = -MaxVel;
            vel = v1;

            double step = target + r1; // r1 - r0
            if (target != 0.0)
            {
                if (preventOpposing && Math.Sign(step) != Math.Sign(target))
                {
                    step = 0.0;
                    if (Math.Sign(vel) != Math.Sign(target)) vel = 0.0;
                }
                else if (Math.Sign(step) == Math.Sign(target) && Math.Abs(step) > Math.Abs(target))
                {
                    step = target;
                }
            }
            return step;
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
            }
        }
    }
}
