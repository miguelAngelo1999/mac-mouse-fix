using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace MmfWinBridge
{
    public delegate void DragInertiaCallback(double dx, double dy);

    /// <summary>
    /// Windows port of Helper/Core/Drag/DragInertiaEngine.m using
    /// QueryPerformanceCounter + CreateWaitableTimerExW (high-resolution timer).
    /// </summary>
    public sealed class DragInertiaEngine : IDisposable
    {
        // Exact macOS Helper/Core/Drag/DragInertiaEngine.m constants.
        private const double MouseMovingMaxInterval = 0.08;
        private const double PrecisionThreshold = 2.5;
        private const double PrecisionFactor = 0.08;

        private const double DefaultFlingDragCoefficient = 30.0;
        private const double DefaultFlingDragExponent = 0.7;
        private const double DefaultFlingStopSpeed = 1.5;
        private const double DefaultFlingMinExitSpeed = 4.0;
        // Safety ceiling matching macOS TouchAnimatorBase.swift:66 (maxAnimationDuration = 1.5s).
        private const double MaxAnimationDurationSec = 1.5;

        // Drag law parameters. Dedicated macOS-parity engines (_rzInertia, _mediaFlywheel,
        // _ncInertia) enable _fixedMacOsLaw so scroll settings never distort their physics.
        // SmoothPanScroll (_inertia) starts from macOS's exact 30.0 / 0.7 / 1.5 base law
        // and honors Smoothness / InertiaStrength without chopping tails at 8x stopSpeed.
        private double FlingDragCoefficient = DefaultFlingDragCoefficient;
        private double FlingDragExponent = DefaultFlingDragExponent;
        private double FlingStopSpeed = DefaultFlingStopSpeed;
        private bool _fixedMacOsLaw;
        private const int SampleCap = 32;

        // Base fling coefficient for the active Smoothness, before the
        // InertiaStrength divide.
        private double _baseFlingCoefficient = DefaultFlingDragCoefficient;
        private double _inertiaStrength = 1.0;
        private SmoothnessPreset _smoothness = SmoothnessPreset.High;

        // Flywheel drag stays locked to macOS DragInertiaEngine.m kFlywheelDrag = 0.96
        // so scroll InertiaStrength never distorts Volume/Brightness flywheel coast.
        private double _flywheelDrag = FlywheelDragBase;

        private const double FlywheelAcceleration = 0.025;
        private const double FlywheelDragBase = 0.96;
        private const double FlywheelMinSpeed = 0.0003;
        private const double FlywheelFrameRate = 120.0;

        private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
        private const uint TIMER_ALL_ACCESS = 0x1F0003;

        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceCounter(out long lpPerformanceCount);

        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceFrequency(out long lpFrequency);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWaitableTimerExW(IntPtr lpTimerAttributes, string lpTimerName, uint dwFlags, uint dwDesiredAccess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetWaitableTimer(IntPtr hTimer, ref long pDueTime, int lPeriod, IntPtr pfnCompletionRoutine, IntPtr lpArgToCompletionRoutine, bool fResume);

        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        private readonly double _qpcFreq;
        private readonly object _trackGate = new object();
        private readonly double[] _sampleT = new double[SampleCap];
        private readonly double[] _sampleDx = new double[SampleCap];
        private readonly double[] _sampleDy = new double[SampleCap];
        private int _sampleHead;
        private int _sampleCount;
        private double _vx;
        private double _vy;
        private double _lastEventTime;

        private readonly object _fwGate = new object();
        private readonly AutoResetEvent _fwWake = new AutoResetEvent(false);
        private double _fwVx;
        private double _fwVy;
        private volatile bool _fwReleaseWhenIdle;
        private volatile bool _fwActive;
        private volatile bool _flingActive;
        private volatile bool _stopFlag;
        private volatile bool _disposed;
        private long _generation;
        private Thread _worker;

        public bool IsFlywheelRunning
        {
            get { return _fwActive; }
        }

        public bool IsFlingRunning
        {
            get { return _flingActive; }
        }

        public DragInertiaEngine()
        {
            long freq;
            QueryPerformanceFrequency(out freq);
            _qpcFreq = freq > 0 ? (double)freq : 10000000.0;
        }

        private readonly object _cfgGate = new object();

        /// <summary>
        /// Locks this engine instance to exact macOS DragInertiaEngine.m constants
        /// (a=30.0, b=0.7, vs=1.5, flywheelDrag=0.96) so scroll-wheel config presets
        /// or InertiaStrength never distort RotateZoom, Volume/Brightness, or NC physics.
        /// </summary>
        public void SetFixedMacOsDragLaw(bool enabled)
        {
            lock (_cfgGate)
            {
                _fixedMacOsLaw = enabled;
                if (enabled)
                {
                    _baseFlingCoefficient = DefaultFlingDragCoefficient;
                    FlingDragCoefficient = DefaultFlingDragCoefficient;
                    FlingDragExponent = DefaultFlingDragExponent;
                    FlingStopSpeed = DefaultFlingStopSpeed;
                    _flywheelDrag = FlywheelDragBase;
                }
            }
        }

        /// <summary>
        /// Live-apply a config snapshot for SmoothPanScroll drag inertia while keeping
        /// macOS DragInertiaEngine.m's base law (a=30.0, b=0.7, vs=1.5) intact and
        /// keeping flywheel drag decoupled at constant 0.96. Thread-safe; affects the
        /// NEXT fling, never an in-flight one.
        /// </summary>
        public void ApplyConfig(MmfConfig cfg)
        {
            if (cfg == null) return;
            lock (_cfgGate)
            {
                _flywheelDrag = FlywheelDragBase;
                if (_fixedMacOsLaw)
                {
                    _baseFlingCoefficient = DefaultFlingDragCoefficient;
                    FlingDragCoefficient = DefaultFlingDragCoefficient;
                    FlingDragExponent = DefaultFlingDragExponent;
                    FlingStopSpeed = DefaultFlingStopSpeed;
                    return;
                }

                _smoothness = cfg.Smoothness;
                _inertiaStrength = ClampInertia(cfg.InertiaStrength);

                // Base drag law per Smoothness preset; High matches macOS DragInertiaEngine.m
                // exactly (a=30.0, b=0.7, vs=1.5) with no 8x stop-speed tail truncation.
                if (_smoothness == SmoothnessPreset.Regular)
                {
                    _baseFlingCoefficient = 23.0;
                    FlingDragExponent = 1.0;
                    FlingStopSpeed = DefaultFlingStopSpeed;
                }
                else if (_smoothness == SmoothnessPreset.Off)
                {
                    // Near-instant settle when smoothness is explicitly Off.
                    _baseFlingCoefficient = 60.0;
                    FlingDragExponent = 1.0;
                    FlingStopSpeed = 20.0;
                }
                else
                {
                    _baseFlingCoefficient = DefaultFlingDragCoefficient;
                    FlingDragExponent = DefaultFlingDragExponent;
                    FlingStopSpeed = DefaultFlingStopSpeed;
                }

                // InertiaStrength scales the effective coefficient: 1.0 = exact macOS 30.0.
                double a = _baseFlingCoefficient / _inertiaStrength;
                if (a < 1.0) a = 1.0;
                FlingDragCoefficient = a;
            }
        }

        private static double ClampInertia(double v)
        {
            if (v < 0.25) return 0.25;
            if (v > 2.5) return 2.5;
            return v;
        }

        private double NowSeconds()
        {
            long qpc;
            QueryPerformanceCounter(out qpc);
            return qpc / _qpcFreq;
        }

        private static IntPtr CreateHighResTimer()
        {
            IntPtr h = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
            if (h == IntPtr.Zero)
                h = CreateWaitableTimerExW(IntPtr.Zero, null, 0, TIMER_ALL_ACCESS);
            return h;
        }

        private static void WaitMicroseconds(IntPtr timer, long usec)
        {
            if (timer != IntPtr.Zero)
            {
                long dueTime = -usec * 10L; // relative 100-ns units
                if (SetWaitableTimer(timer, ref dueTime, 0, IntPtr.Zero, IntPtr.Zero, false))
                {
                    WaitForSingleObject(timer, 50);
                    return;
                }
            }
            int ms = (int)Math.Max(1, usec / 1000);
            Thread.Sleep(ms);
        }

        public void TrackDelta(double dx, double dy, out double outDx, out double outDy)
        {
            if (double.IsNaN(dx) || double.IsInfinity(dx)) dx = 0.0;
            if (double.IsNaN(dy) || double.IsInfinity(dy)) dy = 0.0;

            double now = NowSeconds();
            double speed = Math.Sqrt(dx * dx + dy * dy);
            double scale = 1.0;
            if (speed > 0.01 && speed < PrecisionThreshold)
            {
                double t = speed / PrecisionThreshold;
                scale = PrecisionFactor + t * (1.0 - PrecisionFactor);
            }
            outDx = dx * scale;
            outDy = dy * scale;

            lock (_trackGate)
            {
                RecordRawDeltaLocked(now, dx, dy);
            }
        }

        /// <summary>
        /// Tracks raw velocity and frame-window samples without computing precision-scaled
        /// output deltas (used by NotificationCenter drag flick detection).
        /// </summary>
        public void TrackRawDeltaOnly(double dx, double dy)
        {
            if (double.IsNaN(dx) || double.IsInfinity(dx)) dx = 0.0;
            if (double.IsNaN(dy) || double.IsInfinity(dy)) dy = 0.0;
            double now = NowSeconds();
            lock (_trackGate)
            {
                RecordRawDeltaLocked(now, dx, dy);
            }
        }

        private void RecordRawDeltaLocked(double now, double dx, double dy)
        {
            double dt = (_lastEventTime > 0.0) ? (now - _lastEventTime) : 0.008;
            if (dt < 0.001) dt = 0.001;
            _lastEventTime = now;

            // Exact macOS DragInertiaEngine.m:77-83: EMA velocity from RAW (dx, dy),
            // NOT precision-scaled (outDx, outDy). Reset stale velocity cleanly if
            // the user paused longer than MouseMovingMaxInterval (80 ms) mid-drag.
            double ivx = dx / dt;
            double ivy = dy / dt;
            const double alpha = 0.3;
            if (dt > MouseMovingMaxInterval)
            {
                _vx = ivx * alpha;
                _vy = ivy * alpha;
            }
            else
            {
                _vx = _vx * (1.0 - alpha) + ivx * alpha;
                _vy = _vy * (1.0 - alpha) + ivy * alpha;
            }

            // Store raw deltas in ring buffer for polling-rate-normalized (~8.33 ms)
            // TwoFingerSwipe / SmoothPanScroll / NotificationCenter flick estimation.
            _sampleT[_sampleHead] = now;
            _sampleDx[_sampleHead] = dx;
            _sampleDy[_sampleHead] = dy;
            _sampleHead = (_sampleHead + 1) % SampleCap;
            if (_sampleCount < SampleCap) _sampleCount++;
        }

        /// <summary>
        /// Returns the summed raw delta over the trailing frame window (e.g. 8.33 ms,
        /// normalizing 125-1000 Hz Windows mouse polling rates to macOS's 120 Hz
        /// WindowServer event cadence) and the elapsed age since the last move.
        /// </summary>
        public bool GetRecentFrameRawDelta(double frameWindowSec, out double sumRawDx, out double sumRawDy, out double ageSec)
        {
            sumRawDx = 0.0;
            sumRawDy = 0.0;
            ageSec = double.MaxValue;
            if (frameWindowSec < 0.001) frameWindowSec = 0.001;
            double now = NowSeconds();
            lock (_trackGate)
            {
                if (_sampleCount == 0 || _lastEventTime <= 0.0)
                {
                    return false;
                }
                ageSec = now - _lastEventTime;
                if (ageSec < 0.0) ageSec = 0.0;
                double newestT = _lastEventTime;
                for (int k = 0; k < _sampleCount; k++)
                {
                    int idx = (_sampleHead - 1 - k + SampleCap) % SampleCap;
                    double deltaFromNewest = newestT - _sampleT[idx];
                    if (deltaFromNewest > frameWindowSec) break;
                    sumRawDx += _sampleDx[idx];
                    sumRawDy += _sampleDy[idx];
                }
                return true;
            }
        }

        public void PedalDelta(double dx, double dy)
        {
            PedalFlywheel(dx, dy);
        }

        /// <summary>
        /// Injects a continuous mouse-drag pedaling impulse into the active 120 Hz
        /// flywheel using macOS DragInertiaEngine.m precision floor (0.08 below 2.5 px)
        /// plus 1x-4x non-linear power acceleration. Non-blocking, NaN-safe.
        /// </summary>
        public void PedalFlywheel(double impulseX, double impulseY)
        {
            if (_disposed) return;
            if (double.IsNaN(impulseX) || double.IsInfinity(impulseX)) impulseX = 0.0;
            if (double.IsNaN(impulseY) || double.IsInfinity(impulseY)) impulseY = 0.0;
            if (Math.Abs(impulseX) < 1e-9 && Math.Abs(impulseY) < 1e-9) return;

            double scaledDx;
            double scaledDy;
            TrackDelta(impulseX, impulseY, out scaledDx, out scaledDy);
            double speed = Math.Sqrt(scaledDx * scaledDx + scaledDy * scaledDy);
            double accelMultiplier = 1.0 + Math.Min(speed / 8.0, 3.0);
            double accel = FlywheelAcceleration * accelMultiplier;
            double addX = scaledDx * accel;
            double addY = scaledDy * accel;
            if (double.IsNaN(addX) || double.IsInfinity(addX)) addX = 0.0;
            if (double.IsNaN(addY) || double.IsInfinity(addY)) addY = 0.0;

            lock (_fwGate)
            {
                _fwVx = ClampFinite(_fwVx + addX, 100000.0);
                _fwVy = ClampFinite(_fwVy + addY, 100000.0);
            }
            SignalFlywheelWakeSafe();
        }

        public void StartFlywheel(DragInertiaCallback callback)
        {
            if (callback == null)
            {
                StopFlywheel();
                return;
            }
            double drag;
            lock (_cfgGate) { drag = _flywheelDrag; }
            if (drag <= 0.01 || drag >= 0.9999) drag = FlywheelDragBase;
            double frictionPerSec = -FlywheelFrameRate * Math.Log(drag);
            StartFlywheel(
                delegate(double sx, double sy) { callback(sx, sy); },
                0.0,
                0.0,
                frictionPerSec,
                FlywheelMinSpeed);
        }

        /// <summary>
        /// Starts a 120 Hz flywheel inertia loop modeled on macOS DragInertiaEngine.m.
        /// Runs on a dedicated high-resolution waitable-timer background thread with zero
        /// hook-thread blocking, parks cleanly at 0% CPU when coasting at zero velocity,
        /// and resumes immediately when PedalFlywheel injects new impulses.
        /// </summary>
        public void StartFlywheel(Action<double, double> onStep, double initialVelX, double initialVelY, double frictionPerSec, double stopThreshold)
        {
            StopFlywheel();
            if (_disposed || onStep == null) return;

            double initVx = SanitizeFinite(initialVelX, 0.0);
            double initVy = SanitizeFinite(initialVelY, 0.0);
            initVx = ClampFinite(initVx, 100000.0);
            initVy = ClampFinite(initVy, 100000.0);

            double effFriction = SanitizeFinite(frictionPerSec, 0.0);
            if (effFriction <= 0.0)
            {
                double drag;
                lock (_cfgGate) { drag = _flywheelDrag; }
                if (drag <= 0.01 || drag >= 0.9999) drag = FlywheelDragBase;
                effFriction = -FlywheelFrameRate * Math.Log(drag);
            }
            if (effFriction > 60.0) effFriction = 60.0;

            double effStop = SanitizeFinite(stopThreshold, FlywheelMinSpeed);
            if (effStop <= 0.0) effStop = FlywheelMinSpeed;

            lock (_fwGate)
            {
                _fwVx = initVx;
                _fwVy = initVy;
            }
            _fwReleaseWhenIdle = false;
            _fwActive = true;

            long myGen = Interlocked.Increment(ref _generation);
            _stopFlag = false;

            Thread w = new Thread(delegate()
            {
                IntPtr timer = CreateHighResTimer();
                long frameUsec = (long)(1000000.0 / FlywheelFrameRate);
                double lastSec = NowSeconds();
                try
                {
                    while (!_stopFlag && !_disposed && Interlocked.Read(ref _generation) == myGen)
                    {
                        double nowSec = NowSeconds();
                        double dt = nowSec - lastSec;
                        lastSec = nowSec;
                        if (dt < 0.002) dt = 0.002;
                        else if (dt > 0.025) dt = 0.025;

                        double stepX = 0.0;
                        double stepY = 0.0;
                        bool hasMotion = false;

                        lock (_fwGate)
                        {
                            double decay = Math.Exp(-effFriction * dt);
                            if (double.IsNaN(decay) || double.IsInfinity(decay) || decay < 0.0) decay = 0.0;
                            else if (decay > 1.0) decay = 1.0;

                            _fwVx *= decay;
                            _fwVy *= decay;

                            double speed = Math.Sqrt(_fwVx * _fwVx + _fwVy * _fwVy);
                            if (double.IsNaN(speed) || double.IsInfinity(speed) || speed < effStop)
                            {
                                _fwVx = 0.0;
                                _fwVy = 0.0;
                            }
                            else
                            {
                                double frameRatio = dt * FlywheelFrameRate;
                                if (frameRatio > 2.5) frameRatio = 2.5;
                                stepX = _fwVx * frameRatio;
                                stepY = _fwVy * frameRatio;
                                hasMotion = !double.IsNaN(stepX) && !double.IsInfinity(stepX)
                                    && !double.IsNaN(stepY) && !double.IsInfinity(stepY);
                            }
                        }

                        if (hasMotion)
                        {
                            if (!_stopFlag && !_disposed && Interlocked.Read(ref _generation) == myGen)
                            {
                                try
                                {
                                    onStep(stepX, stepY);
                                }
                                catch
                                {
                                }
                            }
                            WaitMicroseconds(timer, frameUsec);
                        }
                        else
                        {
                            if (_fwReleaseWhenIdle) break;
                            try
                            {
                                _fwWake.WaitOne(120);
                            }
                            catch (ObjectDisposedException)
                            {
                                break;
                            }
                            lastSec = NowSeconds();
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    if (Interlocked.Read(ref _generation) == myGen)
                    {
                        _fwActive = false;
                    }
                    if (timer != IntPtr.Zero) CloseHandle(timer);
                }
            });
            w.IsBackground = true;
            w.Priority = ThreadPriority.Highest;
            w.Name = "mmf-drag-flywheel";
            _worker = w;
            w.Start();
            if (Math.Abs(initVx) >= effStop || Math.Abs(initVy) >= effStop)
            {
                SignalFlywheelWakeSafe();
            }
        }

        /// <summary>
        /// Signals that the user released the drag normally: the flywheel keeps
        /// coasting smoothly until velocity decays below stopThreshold and then
        /// exits cleanly with zero idle CPU usage.
        /// </summary>
        public void ReleaseFlywheel()
        {
            _fwReleaseWhenIdle = true;
            SignalFlywheelWakeSafe();
        }

        /// <summary>
        /// Immediately stops any active flywheel and clears velocity (non-blocking,
        /// safe to call from WH_MOUSE_LL on button press / Cancel / Dispose).
        /// </summary>
        public void StopFlywheel()
        {
            Interlocked.Increment(ref _generation);
            _stopFlag = true;
            _fwReleaseWhenIdle = true;
            _fwActive = false;
            lock (_fwGate)
            {
                _fwVx = 0.0;
                _fwVy = 0.0;
            }
            SignalFlywheelWakeSafe();
        }

        private void SignalFlywheelWakeSafe()
        {
            if (_disposed) return;
            try { _fwWake.Set(); }
            catch (ObjectDisposedException) { }
        }

        private static double SanitizeFinite(double v, double fallback)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return fallback;
            return v;
        }

        private static double ClampFinite(double v, double maxAbs)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return 0.0;
            if (v > maxAbs) return maxAbs;
            if (v < -maxAbs) return -maxAbs;
            return v;
        }

        public void StartFling(double velocityScale, DragInertiaCallback callback)
        {
            StartFling(velocityScale, callback, null);
        }

        /// <summary>
        /// Starts a DragCurve fling using the tracked raw-delta EMA velocity (exact
        /// macOS DragInertiaEngine.m:167-225 parity: kMouseMovingMaxInterval = 0.08s,
        /// kFlingMinExitSpeed = 4.0 px/s). Returns true if a fling was launched;
        /// onFinished fires ONLY on natural completion (never after Cancel).
        /// </summary>
        public bool StartFling(double velocityScale, DragInertiaCallback callback, Action onFinished)
        {
            double now = NowSeconds();
            double timeSinceLast;
            double vx;
            double vy;

            lock (_trackGate)
            {
                timeSinceLast = (_lastEventTime > 0.0) ? (now - _lastEventTime) : double.MaxValue;
                vx = _vx;
                vy = _vy;
                _vx = 0.0;
                _vy = 0.0;
                _lastEventTime = 0.0;
                _sampleHead = 0;
                _sampleCount = 0;
            }

            double exitSpeed = Math.Sqrt(vx * vx + vy * vy);
            if (exitSpeed < DefaultFlingMinExitSpeed) return false;
            if (timeSinceLast > MouseMovingMaxInterval || timeSinceLast == double.MaxValue) return false;

            return StartFlingDirect(vx * velocityScale, vy * velocityScale, callback, onFinished);
        }

        public void StartFlingDirect(double vx, double vy, DragInertiaCallback callback)
        {
            StartFlingDirect(vx, vy, callback, null);
        }

        /// <summary>
        /// Launches a 120 Hz DragCurve fling directly from a precomputed exit velocity
        /// vector (vx, vy) in px/s, capped at MaxAnimationDurationSec = 1.5s (matching
        /// TouchAnimatorBase.swift:66). Returns true if launched; invokes onFinished
        /// once on natural completion (never when cancelled or superseded).
        /// </summary>
        public bool StartFlingDirect(double vx, double vy, DragInertiaCallback callback, Action onFinished)
        {
            Cancel();
            if (_disposed || callback == null) return false;
            if (double.IsNaN(vx) || double.IsInfinity(vx)) vx = 0.0;
            if (double.IsNaN(vy) || double.IsInfinity(vy)) vy = 0.0;

            double initialSpeed = Math.Sqrt(vx * vx + vy * vy);

            // Snapshot the drag law for this fling (no 8x stop-speed chop!).
            double coeff;
            double exp;
            double stop;
            lock (_cfgGate)
            {
                coeff = FlingDragCoefficient;
                exp = FlingDragExponent;
                stop = FlingStopSpeed;
            }
            if (initialSpeed <= stop) return false;

            DragCurve curve = new DragCurve(coeff, exp, initialSpeed, stop);
            double duration = curve.TimeInterval.Length;
            double totalDist = curve.DistanceInterval.Length;
            if (duration <= 0.001 || totalDist <= 0.05) return false;
            if (duration > MaxAnimationDurationSec) duration = MaxAnimationDurationSec;

            double ux = vx / initialSpeed;
            double uy = vy / initialSpeed;
            long myGen = Interlocked.Increment(ref _generation);
            _stopFlag = false;
            _flingActive = true;

            Thread w = new Thread(delegate()
            {
                IntPtr timer = CreateHighResTimer();
                double start = NowSeconds();
                double prevDist = 0.0;
                long frameUsec = (long)(1000000.0 / FlywheelFrameRate);
                bool completedNaturally = false;
                try
                {
                    while (!_stopFlag && !_disposed && Interlocked.Read(ref _generation) == myGen)
                    {
                        double elapsed = NowSeconds() - start;
                        double tUnit = MathUtil.Clamp(elapsed / duration, 0.0, 1.0);
                        double currDist = curve.Evaluate(tUnit) * totalDist;
                        double delta = currDist - prevDist;
                        prevDist = currDist;

                        if (Math.Abs(delta) > 1e-6 && !_stopFlag && !_disposed && Interlocked.Read(ref _generation) == myGen)
                        {
                            try { callback(ux * delta, uy * delta); }
                            catch { }
                        }

                        if (tUnit >= 1.0)
                        {
                            completedNaturally = !_stopFlag && !_disposed && Interlocked.Read(ref _generation) == myGen;
                            break;
                        }
                        WaitMicroseconds(timer, frameUsec);
                    }
                }
                finally
                {
                    if (Interlocked.Read(ref _generation) == myGen)
                    {
                        _flingActive = false;
                    }
                    if (timer != IntPtr.Zero) CloseHandle(timer);
                    if (completedNaturally && onFinished != null)
                    {
                        try { onFinished(); }
                        catch { }
                    }
                }
            });
            w.IsBackground = true;
            w.Priority = ThreadPriority.Highest;
            w.Name = "mmf-drag-fling";
            _worker = w;
            w.Start();
            return true;
        }

        // Non-blocking cancel safe to call from WH_MOUSE_LL: invalidates any in-flight
        // worker via generation token + _stopFlag without Thread.Join (P0-6).
        public void Cancel()
        {
            _flingActive = false;
            StopFlywheel();
            lock (_trackGate)
            {
                _vx = 0;
                _vy = 0;
                _lastEventTime = 0;
                _sampleHead = 0;
                _sampleCount = 0;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Cancel();
            Thread w = _worker;
            _worker = null;
            bool joined = true;
            if (w != null && w.IsAlive && Thread.CurrentThread != w)
            {
                joined = w.Join(150);
            }
            if (joined)
            {
                try { _fwWake.Dispose(); } catch { }
            }
        }
    }
}
