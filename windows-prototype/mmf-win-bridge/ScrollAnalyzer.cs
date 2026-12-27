using System;
using System.Diagnostics;
using System.Globalization;

namespace MmfWinBridge
{
    /// <summary>
    /// Result of analyzing a single wheel event. Value type so ProcessWheel
    /// allocates nothing on the heap.
    /// </summary>
    public struct ScrollAnalysis
    {
        public double TouchpadDelta;     // Signed virtual touchpad units (2000x2000mm, 0.01mm/unit)
        public double SpeedTicksPerSec;  // Smoothed speed in notches/sec
        public double SpeedNormalized;   // 0.0 at <= AccelXMin, 1.0 at >= AccelXMax (acceleration window position)
        public double AccelPxPerTick;    // Output from the acceleration curve (px/tick)
        public double SpeedupFactor;     // Output from ScrollSpeedupCurve * FastScrollBoost (capped)
        public int ConsecutiveTicks;
        public int ConsecutiveSwipes;
        public bool DirectionChanged;
        public bool EmittedTick;
        public double Accumulator;
        public double EmittedNotches;
    }

    /// <summary>
    /// Ports the tick-analysis + acceleration pipeline of Mac Mouse Fix
    /// (ScrollAnalyzer.m + the acceleration stage of Scroll.m / ScrollConfig.swift)
    /// into the Windows bridge.
    ///
    /// Raw WM_MOUSEWHEEL / WM_MOUSEHWHEEL deltas (multiples / fractions of 120)
    /// are coalesced into whole notches; inter-tick timing is smoothed with a
    /// 3-sample rolling average; the smoothed speed (ticks/s) is mapped through
    /// the exact macOS BezierCappedAccelerationCurve (per Speed/Smoothness/Precise
    /// preset) to px/tick; the capped ScrollSpeedupCurve (per Smoothness, scaled
    /// by FastScrollBoost) applies fast-scroll; the result is mapped into a
    /// virtual 2000x2000 mm touchpad coordinate space (0.01 mm per unit).
    ///
    /// C# 5 / .NET Framework 4.0 csc.exe compatible: no string interpolation,
    /// no expression-bodied members, no nameof, no null-conditional operators,
    /// no tuples, no inline out declarations.
    /// </summary>
    public sealed class ScrollAnalyzer
    {
        // --- Exact macOS tick-timing constants (ScrollConfig.swift) ---

        /// <summary>Ticks farther apart than this break the consecutive streak.</summary>
        private const double TickIntervalMax = 0.160;   // seconds
        /// <summary>Clip floor on a measured interval.</summary>
        private const double TickIntervalMin = 0.001;   // seconds
        /// <summary>Interval at which acceleration reaches its ceiling.</summary>
        private const double AccelerationEndInterval = 0.015; // seconds

        /// <summary>xMin = 1 / tickIntervalMax (ticks/s) where acceleration starts.</summary>
        private const double AccelXMin = 6.25;          // 1 / 0.160
        /// <summary>xMax = 1 / accelerationEnd (ticks/s) where acceleration tops out.</summary>
        private const double AccelXMax = 66.666666666666671; // 1 / 0.015

        /// <summary>Rolling-average window for tick intervals.</summary>
        private const int RollingAverageWindow = 3;
        /// <summary>
        /// Moderate initial interval seed (60 ms = 16.7 tps) applied when tick #2
        /// arrives faster than 60 ms so High/SpeedScale=4 ramps smoothly across
        /// ticks #2..#4 instead of jumping 14.6x straight to the ceiling on tick #2,
        /// without inflating slower ticks (>= 60 ms) or harming slow-wheel precision.
        /// </summary>
        private const double FirstTickSeedInterval = 0.060;

        /// <summary>Ticks in a sequence that counts as a swipe (fast-scroll gate).</summary>
        private const int SwipeThresholdInTicks = 2;
        /// <summary>Upper bound on swipe-length tracking.</summary>
        private const int SwipeMaxInTicks = 11;
        /// <summary>Minimum physical duration of a discrete swipe streak; shorter bursts are buffered HID/BLE flushes.</summary>
        private const double MinSwipeDurationSec = 0.020;
        /// <summary>Maximum duration of a single discrete swipe streak; longer continuous streams are free-spinning flywheels.</summary>
        private const double MaxSwipeDurationSec = 0.65;

        /// <summary>Hardware notch resolution: WHEEL_DELTA.</summary>
        private const double WheelDelta = 120.0;

        /// <summary>Hard cap on the base ScrollSpeedupCurve output (before FastScrollBoost).</summary>
        private const double BaseSpeedupCap = 8.0;
        /// <summary>Hard cap on the combined fast-scroll speedup multiplier (after FastScrollBoost).</summary>
        private const double SpeedupFactorCap = 10.0;

        /// <summary>
        /// Converts acceleration-curve px/tick output into virtual touchpad units.
        /// A slow single notch sits near minSens on the curve; scaling by this
        /// factor lands it comfortably above the Windows precision-touchpad pan
        /// deadzone (~2 mm).
        /// </summary>
        private const double PxToTouchpadUnits = 9.0;

        /// <summary>
        /// Minimum emitted travel for a full notch (logical units, 0.01 mm/unit).
        /// Comfortably above Windows' ~2 mm Precision Touchpad pan deadzone so
        /// slow single ticks are never silently ignored by DirectManipulation.
        /// </summary>
        private const double MinTouchpadUnitsPerTick = 240.0;

        /// <summary>
        /// Sub-notch emission threshold for high-resolution wheels (e.g. raw=-2,
        /// -8, or -9). Emitting at 0.015 notch (1.8 raw units) lets every |raw| >= 2
        /// tick emit smoothly without alternating Dropped stutters while +/-1
        /// jitter still coalesces cleanly.
        /// </summary>
        private const double HiResEmitThreshold = 0.015;

        /// <summary>
        /// Sub-notch fraction below which MinTouchpadUnitsPerTick (240 units) is
        /// NOT forced, so tiny hi-res micro-scrolls scale finely and proportionally
        /// while full notches (&gt;= 0.25..1.0) still clear Windows' ~2 mm pan deadzone.
        /// </summary>
        private const double MinSubNotchFloorFraction = 0.25;

        /// <summary>
        /// Per-tick pre-scale output cap in touchpad units (normal scroll).
        /// </summary>
        private const double MaxTouchpadUnitsPerTick = 5000.0;
        // Dedicated Swift-scroll (Ctrl+Shift+Wheel) scaling & headroom (P2-3) so the
        // 450..1350 px/tick Swift curve + quickSpeedupCurve (2x..10x) ramps smoothly
        // across its dynamic range instead of flat-lining on the first tick.
        private const double SwiftPxToTouchpadUnits = 4.5;
        private const double SwiftMaxTouchpadUnitsPerTick = 12000.0;

        /// <summary>
        /// Soft-knee compression start and asymptotic ceiling for post-effSpeed
        /// touchpad deltas. Below 900 units/event deltas pass through untouched
        /// (preserving exact macOS 10 px slow/medium precision); above 900 they
        /// compress smoothly toward 1600 units/event so Speed=High + SpeedScale=4
        /// keeps genuine proportionality across 20..66.7 tps and stays in parity
        /// with PtpScrollSession.MaxVel (110000 u/s) and MaxPendingY (22000).
        /// </summary>
        private const double PostScaleSoftKneeStart = 900.0;
        public const double MaxPostScaleUnitsPerEvent = 1600.0;
        private const double SwiftPostScaleSoftKneeStart = 4500.0;
        public const double SwiftMaxPostScaleUnitsPerEvent = 10000.0;
        private const double MinClampNotchScale = 0.05;
        // Cap multi-notch scaling at 2.0x (ceil 3200 u/ev << MaxPendingY 22000) so
        // real 2-notch coalesced HID bursts stay proportional while adversarial
        // +/-32767 wrap spikes (~273 notches) cannot explode droppedUnits.
        private const double MaxClampNotchScale = 2.0;

        // --- Config-driven curves (rebuilt by ApplyConfig under _gate) ---

        // When _accelCurve is null the Speed preset is System -> Apple passthrough
        // (px == raw notch count), matching ScrollConfig.swift returning a nil
        // acceleration curve.
        private AccelerationBezier _accelCurve;
        private double _accelMinPxPerTick;
        private double _accelMaxPxPerTick;

        private ScrollSpeedupCurve _speedupCurve;
        private double _swipeMaxInterval;    // exact macOS consecutiveScrollSwipeMaxInterval (s)
        private double _swipeMinTickSpeed;   // exact macOS consecutiveScrollSwipeMinTickSpeed (t/s)
        private bool _fastScrollEnabled;
        private double _fastScrollBoost;     // 1.0 .. 4.0 extra multiplier

        // Quick Scroll (swift mod) & Precise Mod dedicated macOS curves (ScrollConfig.swift).
        private ScrollSpeedupCurve _quickSpeedupCurve;
        private AccelerationBezier _preciseModCurve;
        private AccelerationBezier _swiftModCurve;
        private const double PreciseModMinPx = 1.0;
        private const double PreciseModMaxPx = 20.0;
        private const double SwiftModMinPx = 450.0;
        private const double SwiftModMaxPx = 1350.0;
        private const double SwiftTickIntervalMax = 0.200;
        private const double SwiftSwipeMaxInterval = 0.725;
        private const double SwiftSwipeMinTickSpeed = 12.0;
        private const double QuickScrollMultiplier = 1.0;

        private SpeedPreset _speed;
        private SmoothnessPreset _smoothness;
        private bool _preciseToggle;

        // --- Per-axis mutable state ---

        private readonly AxisState _vertical;
        private readonly AxisState _horizontal;

        private readonly object _gate = new object();

        /// <summary>Monotonic clock ticks-per-second from QueryPerformanceCounter.</summary>
        private readonly double _qpcFrequency;

        public ScrollAnalyzer()
        {
            _vertical = new AxisState();
            _horizontal = new AxisState();
            _qpcFrequency = (double)Stopwatch.Frequency;

            // Default to the shipped preset (High smoothness, Medium speed,
            // precise scroll on, fast scroll on) so the analyzer behaves
            // correctly before the first ApplyConfig call.
            _speed = SpeedPreset.Medium;
            _smoothness = SmoothnessPreset.High;
            _preciseToggle = true;
            _fastScrollEnabled = true;
            _fastScrollBoost = 1.0;
            RebuildCurves();
        }

        /// <summary>
        /// Live-apply a config snapshot. Thread-safe; rebuilds the acceleration
        /// and fast-scroll curves to match the Speed / Smoothness / PreciseScroll
        /// presets and the FastScrollEnabled / FastScrollBoost knobs.
        /// </summary>
        public void ApplyConfig(MmfConfig cfg)
        {
            if (cfg == null) return;
            lock (_gate)
            {
                _speed = cfg.Speed;
                _smoothness = cfg.Smoothness;
                _preciseToggle = cfg.PreciseScroll;
                _fastScrollEnabled = cfg.FastScrollEnabled;
                _fastScrollBoost = ClampBoost(cfg.FastScrollBoost);
                RebuildCurves();
            }
        }

        private static double ClampBoost(double v)
        {
            if (v < 1.0) return 1.0;
            if (v > 4.0) return 4.0;
            return v;
        }

        /// <summary>Clamp a value into [0, 1].</summary>
        private static double Clamp01(double v)
        {
            if (v < 0.0) return 0.0;
            if (v > 1.0) return 1.0;
            return v;
        }

        /// <summary>
        /// Blend SpeedScale against the normalized acceleration speed when
        /// precise mode is active. At speedT = 0 (slow ticks) the effective
        /// scale is 1.0 (razor-precise); at speedT = 1 (fast flicks) it is the
        /// full speedScale, eased with a smoothstep so the ramp is continuous.
        /// When precise is off, or speedScale is at/below 1.0, the scale passes
        /// through unchanged.
        /// </summary>
        public static double BlendPreciseSpeedScale(double speedScale, double speedT, bool preciseActive)
        {
            if (preciseActive && speedScale > 1.0)
            {
                double t = Clamp01(speedT);
                double s = t * t * (3.0 - 2.0 * t);
                return 1.0 + (speedScale - 1.0) * s;
            }
            return speedScale;
        }

        /// <summary>
        /// Apply a gentle C1 soft-knee compression to post-effSpeed touchpad deltas
        /// above 900 units/event (asymptotically approaching 1600 units/event; Swift
        /// mod uses 4500..10000) so fast wheel bursts stay proportional across
        /// 20..66.7 tps and FastScroll boosts without saturating MaxPendingY.
        /// Deltas at or below the knee pass through untouched.
        /// </summary>
        public static double ClampPostScaleDelta(double td)
        {
            return ClampPostScaleDelta(td, false, 1.0);
        }

        public static double ClampPostScaleDelta(double td, bool isSwiftMod)
        {
            return ClampPostScaleDelta(td, isSwiftMod, 1.0);
        }

        public static double ClampPostScaleDelta(double td, double emittedNotches)
        {
            return ClampPostScaleDelta(td, false, emittedNotches);
        }

        public static double ClampPostScaleDelta(double td, bool isSwiftMod, double emittedNotches)
        {
            double scale = emittedNotches;
            if (scale < MinClampNotchScale) scale = MinClampNotchScale;
            if (scale > MaxClampNotchScale) scale = MaxClampNotchScale;
            double knee = (isSwiftMod ? SwiftPostScaleSoftKneeStart : PostScaleSoftKneeStart) * scale;
            double ceil = (isSwiftMod ? SwiftMaxPostScaleUnitsPerEvent : MaxPostScaleUnitsPerEvent) * scale;
            double mag = Math.Abs(td);
            if (mag <= knee) return td;
            double span = ceil - knee;
            double excess = mag - knee;
            double compressed = knee + span * (excess / (excess + span));
            return td >= 0.0 ? compressed : -compressed;
        }

        // Build the acceleration + speedup curves for the current presets.
        // Caller holds _gate (or is the constructor).
        private void RebuildCurves()
        {
            if (_speed == SpeedPreset.System)
            {
                // Apple passthrough: no acceleration curve (px == raw notches).
                _accelCurve = null;
                _accelMinPxPerTick = 0.0;
                _accelMaxPxPerTick = 0.0;
            }
            else
            {
                double minSens, maxSens, curvature;
                GetSensParams(_smoothness, _speed, _preciseToggle, out minSens, out maxSens, out curvature);
                _accelCurve = BuildAccelerationCurve(minSens, maxSens, curvature);
                _accelMinPxPerTick = minSens;
                _accelMaxPxPerTick = maxSens;
            }

            double swipeThreshold, initialSpeedup, exponentialSpeedup;
            GetSpeedupParams(_smoothness, out swipeThreshold, out initialSpeedup, out exponentialSpeedup);
            _speedupCurve = new ScrollSpeedupCurve((int)swipeThreshold, initialSpeedup, exponentialSpeedup);
            GetSwipeParams(_smoothness, out _swipeMaxInterval, out _swipeMinTickSpeed);

            // QuickScroll override curve (swift mod): threshold 1, initial 2.0, exp 10.
            _quickSpeedupCurve = new ScrollSpeedupCurve(1, 2.0, 10.0);
            // Dedicated modifier acceleration curves matching macOS ScrollConfig.swift:
            //   Alt+Scroll (precise mod): 1..20 px/tick, curvature = 2.0
            //   Ctrl+Shift+Scroll (swift/quick mod): ~0.5..1.5 * windowSize (~450..1350 px/tick), curvature = 0.0
            _preciseModCurve = BuildAccelerationCurve(PreciseModMinPx, PreciseModMaxPx, 2.0);
            _swiftModCurve = BuildAccelerationCurve(SwiftModMinPx, SwiftModMaxPx, 0.0);
        }

        // Exact macOS consecutiveScrollSwipeMaxInterval & consecutiveScrollSwipeMinTickSpeed
        // (ScrollConfig.swift lines 380-409).
        private static void GetSwipeParams(SmoothnessPreset smooth, out double maxIntervalSec, out double minTickSpeed)
        {
            if (smooth == SmoothnessPreset.Off)
            {
                maxIntervalSec = 0.325;
                minTickSpeed = 16.0;
            }
            else if (smooth == SmoothnessPreset.Regular)
            {
                maxIntervalSec = 0.375;
                minTickSpeed = 16.0;
            }
            else // High / High+trackpadSim
            {
                maxIntervalSec = 0.600;
                minTickSpeed = 12.0;
            }
        }

        // --- macOS sensitivity / curvature tables (ScrollConfig.swift getAccelerationCurve) ---
        //
        // Each of minSens/maxSens/curvature is a CombinedLinearCurve over
        // [low, medium, high] evaluated at speed_n (low=0.0, medium=0.5, high=1.0)
        // by piecewise-linear interpolation. Off smoothness uses its own table
        // (and is the fallback whenever a non-High/Regular smoothness reaches
        // here via the acceleration path).
        private static void GetSensParams(SmoothnessPreset smooth, SpeedPreset speed, bool precise,
            out double minSens, out double maxSens, out double curvature)
        {
            double[] minT;
            double[] maxT;
            double[] curvT;

            if (smooth == SmoothnessPreset.Off)
            {
                minT = new double[] { 20.0, 30.0, 40.0 };
                maxT = new double[] { 40.0, 60.0, 80.0 };
                curvT = new double[] { 4.25, 3.0, 2.25 };
            }
            else if (smooth == SmoothnessPreset.Regular)
            {
                minT = new double[] { 30.0, 60.0, 120.0 };
                maxT = new double[] { 90.0, 120.0, 180.0 };
                curvT = precise ? new double[] { 0.75, 0.75, 0.25 } : new double[] { 0.25, 0.0, 0.0 };
            }
            else // High
            {
                minT = new double[] { 60.0, 90.0, 150.0 };
                maxT = new double[] { 120.0, 180.0, 240.0 };
                curvT = precise ? new double[] { 1.5, 1.25, 0.75 } : new double[] { 0.0, 0.0, 0.0 };
            }

            double speedN = SpeedToNormalized(speed);
            minSens = CombinedLinear(minT, speedN);
            maxSens = CombinedLinear(maxT, speedN);
            curvature = CombinedLinear(curvT, speedN);

            // Post-processing: the precise toggle floors minSens at 10.
            if (precise)
            {
                minSens = 10.0;
            }
        }

        private static double SpeedToNormalized(SpeedPreset speed)
        {
            if (speed == SpeedPreset.Low) return 0.0;
            if (speed == SpeedPreset.High) return 1.0;
            return 0.5; // Medium (System never reaches here)
        }

        // Piecewise-linear interpolation over equidistant x in [0,1] (macOS
        // CombinedLinearCurve). points holds the y-values at x = 0, 0.5, 1 for a
        // 3-element table; general n uses equidistant x spacing.
        private static double CombinedLinear(double[] points, double x)
        {
            int n = points.Length;
            if (n == 0) return 0.0;
            if (n == 1) return points[0];
            if (x <= 0.0) return points[0];
            if (x >= 1.0) return points[n - 1];
            double seg = x * (n - 1);
            int i = (int)Math.Floor(seg);
            if (i >= n - 1) i = n - 2;
            double t = seg - i;
            return points[i] + (points[i + 1] - points[i]) * t;
        }

        // Build the macOS BezierCappedAccelerationCurve:
        //   degree = curvature + 1 (>= 1); place ceil(degree)+1 control points
        //   x_i = scale(i/degree, 0..1 -> xMin..xMax) (last clamped to xMax)
        //   y_i = (i == 0 ? yMin : yMax)
        // Then wrap in AccelerationBezier (pre/post linear extension), epsilon 0.05.
        private static AccelerationBezier BuildAccelerationCurve(double yMin, double yMax, double curvature)
        {
            double degree = curvature + 1.0;
            if (degree < 1.0) degree = 1.0;
            int count = (int)Math.Ceiling(degree) + 1;
            if (count < 2) count = 2;

            Point2D[] pts = new Point2D[count];
            for (int i = 0; i < count; i++)
            {
                double frac = (double)i / degree;
                if (frac > 1.0) frac = 1.0;
                double x = AccelXMin + frac * (AccelXMax - AccelXMin);
                if (i == count - 1) x = AccelXMax; // clamp the last to xMax
                double y = (i == 0) ? yMin : yMax;
                pts[i] = new Point2D(x, y);
            }
            return new AccelerationBezier(pts, 0.05);
        }

        // Per-smoothness fast-scroll (ScrollSpeedupCurve) params (ScrollConfig.swift).
        private static void GetSpeedupParams(SmoothnessPreset smooth,
            out double swipeThreshold, out double initialSpeedup, out double exponentialSpeedup)
        {
            if (smooth == SmoothnessPreset.Off)
            {
                swipeThreshold = 6.0; initialSpeedup = 1.4; exponentialSpeedup = 3.0;
            }
            else if (smooth == SmoothnessPreset.Regular)
            {
                swipeThreshold = 3.0; initialSpeedup = 1.33; exponentialSpeedup = 7.5;
            }
            else // High / High+trackpadSim
            {
                swipeThreshold = 2.0; initialSpeedup = 1.33; exponentialSpeedup = 7.5;
            }
        }

        /// <summary>
        /// Analyze one wheel event. rawDelta is the signed WHEEL_DELTA multiple
        /// (e.g. +120, -120, or hi-res fractions like -9 / -60). isHorizontal
        /// selects the axis. Thread-safe, allocation-free, no disk I/O.
        /// Preserved for all existing call sites.
        /// </summary>
        public ScrollAnalysis ProcessWheel(int rawDelta, bool isHorizontal)
        {
            return ProcessWheel(rawDelta, isHorizontal, false, false);
        }

        /// <summary>
        /// Analyze one wheel event with the precise (Alt) and swift/quick (Ctrl)
        /// modifiers resolved by the caller. isPreciseMod disables fast-scroll
        /// and uses a fine-grained acceleration; isSwiftMod uses the QuickScroll
        /// speedup override and multiplier.
        /// </summary>
        public ScrollAnalysis ProcessWheel(int rawDelta, bool isHorizontal, bool isPreciseMod, bool isSwiftMod)
        {
            ScrollAnalysis result = new ScrollAnalysis();

            lock (_gate)
            {
                AxisState axis = isHorizontal ? _horizontal : _vertical;

                long nowTicks = Stopwatch.GetTimestamp();

                double notchDelta = rawDelta / WheelDelta;
                int sign = 0;
                if (notchDelta > 0.0) sign = 1;
                else if (notchDelta < 0.0) sign = -1;

                bool directionChanged = false;
                if (sign != 0 && axis.LastSign != 0 && sign != axis.LastSign)
                {
                    directionChanged = true;
                    axis.ResetStreak();
                    axis.Accumulator = 0.0;
                }

                axis.Accumulator += notchDelta;

                bool emittedTick = false;
                double touchpadDelta = 0.0;
                double speedTicksPerSec = axis.LastSpeedTicksPerSec;
                double accelPxPerTick = 0.0;
                double speedupFactor = 1.0;

                // Measure real wall-clock dt ONCE per ProcessWheel call so a
                // multi-notch packet (e.g. raw=-360 or -7500) never injects
                // fake dtSec=0 -> 0.001s intervals inside the while loop.
                bool timingUpdated = false;
                double wholeTicks = Math.Floor(Math.Abs(axis.Accumulator));
                double emittedNotches = 0.0;

                while (Math.Abs(axis.Accumulator) >= 1.0)
                {
                    int tickSign = axis.Accumulator > 0.0 ? 1 : -1;
                    axis.Accumulator -= tickSign;

                    if (!timingUpdated)
                    {
                        timingUpdated = true;
                        UpdateAxisTiming(axis, nowTicks, wholeTicks, isSwiftMod, out speedTicksPerSec);
                    }
                    else
                    {
                        axis.ConsecutiveTicks++;
                    }
                    axis.LastSign = tickSign;

                    // ConsecutiveSwipes is updated strictly across distinct swipe
                    // bursts inside UpdateAxisTiming (matching macOS ScrollAnalyzer.m
                    // + Aug 2025 if ((0)) hotfix disabling continuous free-spin ramp).

                    // --- Acceleration curve: ticks/s -> px/tick ---
                    double perTickPx;
                    if (isPreciseMod)
                    {
                        accelPxPerTick = _preciseModCurve.Evaluate(speedTicksPerSec);
                        if (accelPxPerTick < PreciseModMinPx) accelPxPerTick = PreciseModMinPx;
                        if (accelPxPerTick > PreciseModMaxPx) accelPxPerTick = PreciseModMaxPx;
                        perTickPx = accelPxPerTick;
                    }
                    else if (isSwiftMod)
                    {
                        accelPxPerTick = _swiftModCurve.Evaluate(speedTicksPerSec);
                        if (accelPxPerTick < SwiftModMinPx) accelPxPerTick = SwiftModMinPx;
                        if (accelPxPerTick > SwiftModMaxPx) accelPxPerTick = SwiftModMaxPx;
                        perTickPx = accelPxPerTick;
                    }
                    else if (_accelCurve == null)
                    {
                        accelPxPerTick = 1.0;
                        perTickPx = 40.0;
                    }
                    else
                    {
                        accelPxPerTick = _accelCurve.Evaluate(speedTicksPerSec);
                        if (accelPxPerTick < _accelMinPxPerTick) accelPxPerTick = _accelMinPxPerTick;
                        if (accelPxPerTick > _accelMaxPxPerTick) accelPxPerTick = _accelMaxPxPerTick;
                        perTickPx = accelPxPerTick;
                    }

                    // --- Fast-scroll speedup (ScrollSpeedupCurve * FastScrollBoost) ---
                    speedupFactor = ComputeSpeedup(axis.ConsecutiveSwipes, isPreciseMod, isSwiftMod);

                    // --- Map into virtual touchpad units ---
                    double pxScale = isSwiftMod ? SwiftPxToTouchpadUnits : PxToTouchpadUnits;
                    double tickCap = isSwiftMod ? SwiftMaxTouchpadUnitsPerTick : MaxTouchpadUnitsPerTick;
                    double unitsThisTick = perTickPx * speedupFactor * pxScale;
                    if (!isPreciseMod && unitsThisTick < MinTouchpadUnitsPerTick)
                        unitsThisTick = MinTouchpadUnitsPerTick;
                    if (unitsThisTick > tickCap) unitsThisTick = tickCap;

                    touchpadDelta += tickSign * unitsThisTick;
                    emittedTick = true;
                }
                if (emittedTick)
                {
                    emittedNotches = wholeTicks;
                }

                // High-resolution sub-notch pass-through (e.g. raw=-2 / -8 / -9 / -60):
                // emit proportionally once |Accumulator| reaches HiResEmitThreshold
                // (0.015 notch = 1.8 raw units) so |raw| >= 2 responds on every tick.
                // Tiny sub-notch deltas (< 0.25) scale cleanly without forcing the
                // 240-unit full-notch floor; deltas >= 0.25 keep the floor so full
                // single notches always clear Windows PTP's ~2 mm pan deadzone.
                if (!emittedTick && Math.Abs(rawDelta) < WheelDelta && Math.Abs(axis.Accumulator) >= HiResEmitThreshold)
                {
                    double emitNotches = axis.Accumulator;
                    double absNotches = Math.Abs(emitNotches);
                    int tickSign = emitNotches > 0.0 ? 1 : -1;
                    axis.Accumulator = 0.0;

                    UpdateAxisTiming(axis, nowTicks, absNotches, isSwiftMod, out speedTicksPerSec);
                    axis.LastSign = tickSign;

                    double perTickPx;
                    if (isPreciseMod)
                    {
                        accelPxPerTick = _preciseModCurve.Evaluate(speedTicksPerSec);
                        if (accelPxPerTick < PreciseModMinPx) accelPxPerTick = PreciseModMinPx;
                        if (accelPxPerTick > PreciseModMaxPx) accelPxPerTick = PreciseModMaxPx;
                        perTickPx = accelPxPerTick;
                    }
                    else if (isSwiftMod)
                    {
                        accelPxPerTick = _swiftModCurve.Evaluate(speedTicksPerSec);
                        if (accelPxPerTick < SwiftModMinPx) accelPxPerTick = SwiftModMinPx;
                        if (accelPxPerTick > SwiftModMaxPx) accelPxPerTick = SwiftModMaxPx;
                        perTickPx = accelPxPerTick;
                    }
                    else if (_accelCurve == null)
                    {
                        accelPxPerTick = 1.0;
                        perTickPx = 40.0;
                    }
                    else
                    {
                        accelPxPerTick = _accelCurve.Evaluate(speedTicksPerSec);
                        if (accelPxPerTick < _accelMinPxPerTick) accelPxPerTick = _accelMinPxPerTick;
                        if (accelPxPerTick > _accelMaxPxPerTick) accelPxPerTick = _accelMaxPxPerTick;
                        perTickPx = accelPxPerTick;
                    }

                    speedupFactor = ComputeSpeedup(axis.ConsecutiveSwipes, isPreciseMod, isSwiftMod);

                    double pxScale = isSwiftMod ? SwiftPxToTouchpadUnits : PxToTouchpadUnits;
                    double tickCap = isSwiftMod ? SwiftMaxTouchpadUnitsPerTick : MaxTouchpadUnitsPerTick;
                    double fullNotchUnits = perTickPx * speedupFactor * pxScale;
                    if (!isPreciseMod && absNotches >= MinSubNotchFloorFraction && fullNotchUnits < MinTouchpadUnitsPerTick)
                        fullNotchUnits = MinTouchpadUnitsPerTick;
                    if (fullNotchUnits > tickCap)
                        fullNotchUnits = tickCap;

                    touchpadDelta = tickSign * fullNotchUnits * absNotches;
                    emittedTick = true;
                    emittedNotches = absNotches;
                }

                // Keep LastSign current even when accumulating a sub-notch flip
                // so a subsequent reversal back is detected accurately.
                if (!emittedTick && sign != 0)
                {
                    axis.LastSign = sign;
                }

                result.TouchpadDelta = touchpadDelta;
                result.SpeedTicksPerSec = speedTicksPerSec;
                result.SpeedNormalized = Clamp01((speedTicksPerSec - AccelXMin) / (AccelXMax - AccelXMin));
                result.AccelPxPerTick = accelPxPerTick;
                result.SpeedupFactor = speedupFactor;
                result.ConsecutiveTicks = axis.ConsecutiveTicks;
                result.ConsecutiveSwipes = axis.ConsecutiveSwipes;
                result.DirectionChanged = directionChanged;
                result.EmittedTick = emittedTick;
                result.Accumulator = axis.Accumulator;
                result.EmittedNotches = emittedNotches;
            }

            return result;
        }

        // Update inter-tick timing and burst-separated ConsecutiveSwipes counter
        // verbatim after macOS ScrollAnalyzer.m:147-186 (+ Aug 2025 if ((0)) hotfix
        // keeping continuous single-stream fast-scroll disabled). For hi-res
        // sub-notch emissions (notchScale < 1.0), divide measured dtSec by
        // notchScale and accumulate notchScale so timing & burst thresholds match
        // physical notches.
        private void UpdateAxisTiming(AxisState axis, long nowTicks, double notchScale, bool isSwiftMod, out double speedTicksPerSec)
        {
            double effTickIntervalMax = isSwiftMod ? SwiftTickIntervalMax : TickIntervalMax;
            double effSwipeMaxInterval = isSwiftMod ? SwiftSwipeMaxInterval : _swipeMaxInterval;
            double effSwipeMinTickSpeed = isSwiftMod ? SwiftSwipeMinTickSpeed : _swipeMinTickSpeed;

            double dtSec = effTickIntervalMax;
            if (axis.HasLastTick)
            {
                dtSec = (nowTicks - axis.LastTickTicks) / _qpcFrequency;
                if (dtSec < 0.0) dtSec = effTickIntervalMax;
            }

            axis.TicksInSwipeSequence += notchScale;

            bool isFirstTickOfStreak = !axis.HasLastTick || dtSec > effTickIntervalMax;
            if (isFirstTickOfStreak)
            {
                double streakDuration = (axis.HasLastTick && axis.HasStreakStart)
                    ? ((axis.LastTickTicks - axis.StreakStartTicks) / _qpcFrequency)
                    : 0.0;

                bool resetSwipes = false;
                if (!axis.HasLastTick || !axis.HasSwipeSequenceStart)
                {
                    resetSwipes = true;
                }
                else if (axis.ConsecutiveTicksNotches < SwipeThresholdInTicks - 1e-6)
                {
                    resetSwipes = true;
                }
                else if (axis.ConsecutiveTicksNotches > SwipeMaxInTicks + 1e-6)
                {
                    // Continuous free-spin flywheel (>11 notches unbroken) is not a discrete
                    // finger swipe and must not ramp fast-scroll on a BLE/USB gap or tail.
                    resetSwipes = true;
                }
                else if (streakDuration < MinSwipeDurationSec || streakDuration > MaxSwipeDurationSec)
                {
                    // Reject sub-20ms buffered BLE/HID packet flushes and >650ms free-spins.
                    resetSwipes = true;
                }
                else if (axis.LastSpeedTicksPerSec < effSwipeMinTickSpeed)
                {
                    // Wheel had already decelerated below fast-scroll swipe speed before the gap.
                    resetSwipes = true;
                }
                else if (dtSec > effSwipeMaxInterval)
                {
                    resetSwipes = true;
                }
                else
                {
                    double elapsed = (nowTicks - axis.SwipeSequenceStartTicks) / _qpcFrequency;
                    double tickSpeedThisSeq = elapsed > 0.0001
                        ? (axis.TicksInSwipeSequence / elapsed)
                        : 0.0;
                    if (tickSpeedThisSeq < effSwipeMinTickSpeed)
                        resetSwipes = true;
                }

                if (resetSwipes)
                {
                    double seedNotches = notchScale > 1.0 ? 1.0 : notchScale;
                    if (seedNotches < 0.0) seedNotches = 0.0;
                    axis.ResetSwipeSequence(nowTicks, seedNotches);
                }
                else if (axis.ConsecutiveSwipes < SwipeMaxInTicks)
                {
                    axis.ConsecutiveSwipes++;
                }

                axis.ResetIntervalAndTicks();
                axis.StreakStartTicks = nowTicks;
                axis.HasStreakStart = true;
            }
            else
            {
                double scaledDt = (notchScale > 0.001) ? (dtSec / notchScale) : dtSec;
                if (scaledDt < TickIntervalMin) scaledDt = TickIntervalMin;
                // Seed the rolling smoother with a moderate 60 ms (16.7 tps) anchor
                // when tick #2 arrives fast (< 60 ms), preventing the 14.6x tick-#2
                // cliff (240 -> 3500) while leaving slower ticks (>= 60 ms) exact.
                if (axis.ConsecutiveTicks == 0 && scaledDt < FirstTickSeedInterval)
                {
                    axis.PushInterval(FirstTickSeedInterval);
                }
                axis.PushInterval(scaledDt);
                axis.ConsecutiveTicks++;
                axis.ConsecutiveTicksNotches += notchScale;
            }

            axis.LastTickTicks = nowTicks;
            axis.HasLastTick = true;

            if (isFirstTickOfStreak)
            {
                speedTicksPerSec = AccelXMin;
            }
            else
            {
                double avgDtSec = axis.AverageInterval();
                if (avgDtSec < AccelerationEndInterval) avgDtSec = AccelerationEndInterval;
                if (avgDtSec > TickIntervalMax) avgDtSec = TickIntervalMax;
                speedTicksPerSec = 1.0 / avgDtSec;
            }
            axis.LastSpeedTicksPerSec = speedTicksPerSec;
        }

        // --- New macOS-named entry points (1-arg delegates to the 3-arg form) ---

        /// <summary>Analyze one vertical wheel event (macOS-named alias).</summary>
        public ScrollAnalysis Analyze(int rawDelta)
        {
            return ProcessWheel(rawDelta, false, false, false);
        }

        /// <summary>
        /// Analyze one vertical wheel event with precise / swift modifiers
        /// (macOS-named alias; the 1-arg overload delegates here).
        /// </summary>
        public ScrollAnalysis Analyze(int rawDelta, bool isPreciseMod, bool isSwiftMod)
        {
            return ProcessWheel(rawDelta, false, isPreciseMod, isSwiftMod);
        }

        // Compute the combined fast-scroll factor. Caller holds _gate.
        private double ComputeSpeedup(int consecutiveSwipes, bool isPreciseMod, bool isSwiftMod)
        {
            // Precise mod hard-disables fast scroll (macOS: PreciseScroll curve
            // has no speedup).
            if (isPreciseMod) return 1.0;

            // Swift / Quick Scroll mod: override curve + multiplier, independent
            // of the FastScroll toggle (it is an explicit user gesture).
            if (isSwiftMod)
            {
                double qf = _quickSpeedupCurve.Evaluate(consecutiveSwipes + 1) * QuickScrollMultiplier;
                if (qf < 1.0) qf = 1.0;
                if (qf > SpeedupFactorCap) qf = SpeedupFactorCap;
                return qf;
            }

            // Fast scroll disabled -> no speedup at all.
            if (!_fastScrollEnabled) return 1.0;

            // +1 because consecutiveSwipes starts at 0 and the curve threshold is
            // expressed in swipe count (macOS evaluates at consecutiveSwipes + 1).
            double baseFactor = _speedupCurve.Evaluate(consecutiveSwipes + 1);
            if (baseFactor < 1.0) baseFactor = 1.0;
            if (baseFactor > BaseSpeedupCap) baseFactor = BaseSpeedupCap;

            // FastScrollBoost scales the ABOVE-BASELINE part of the curve so a
            // boost of 1.0 is exact macOS and 4.0 quadruples the extra speedup
            // without ever dropping below 1.0x.
            double factor = 1.0 + (baseFactor - 1.0) * _fastScrollBoost;
            if (factor < 1.0) factor = 1.0;
            if (factor > SpeedupFactorCap) factor = SpeedupFactorCap;
            return factor;
        }

        /// <summary>
        /// Sample the LIVE acceleration curve for the given config so the UI can
        /// draw it. Returns px/tick at `samples` evenly spaced speeds across the
        /// acceleration window [xMin .. xMax] ticks/s. For System speed the curve
        /// is flat passthrough (all samples equal).
        /// </summary>
        public static double[] SampleAccelerationCurve(MmfConfig cfg, int samples)
        {
            if (samples < 2) samples = 2;
            double[] outv = new double[samples];

            if (cfg == null || cfg.Speed == SpeedPreset.System)
            {
                for (int i = 0; i < samples; i++) outv[i] = 40.0; // passthrough px/tick
                return outv;
            }

            double minSens, maxSens, curvature;
            GetSensParams(cfg.Smoothness, cfg.Speed, cfg.PreciseScroll, out minSens, out maxSens, out curvature);
            AccelerationBezier curve = BuildAccelerationCurve(minSens, maxSens, curvature);

            for (int i = 0; i < samples; i++)
            {
                double frac = (double)i / (double)(samples - 1);
                double speed = AccelXMin + frac * (AccelXMax - AccelXMin);
                double y = curve.Evaluate(speed);
                if (y < minSens) y = minSens;
                if (y > maxSens) y = maxSens;
                // Fold in the precise SpeedScale blend so the drawn curve shows
                // the real slow-10px-to-fast-full-speed dynamic range: frac is
                // the normalized speed position in the acceleration window
                // (0 = slowest tick, 1 = fastest flick), the same value fed to
                // BlendPreciseSpeedScale at runtime.
                double effScale = BlendPreciseSpeedScale(cfg.SpeedScale, frac, cfg.PreciseScroll);
                outv[i] = y * effScale;
            }
            return outv;
        }

        /// <summary>Reset both axes to their initial state.</summary>
        public void Reset()
        {
            lock (_gate)
            {
                _vertical.Reset();
                _horizontal.Reset();
            }
        }

        /// <summary>Concise one-line summary of the initialized parameters for the log.</summary>
        public string Summary()
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            lock (_gate)
            {
                string accel = _accelCurve == null
                    ? "system-passthrough"
                    : string.Concat(
                        _accelMinPxPerTick.ToString("0.#", ci), "..", _accelMaxPxPerTick.ToString("0.#", ci));
                return string.Concat(
                    "ScrollAnalyzer: speed=", _speed.ToString(),
                    " smooth=", _smoothness.ToString(),
                    " precise=", _preciseToggle ? "1" : "0",
                    " accelPxPerTick=[", accel, "]",
                    " xMin=", AccelXMin.ToString("0.##", ci), "t/s",
                    " xMax=", AccelXMax.ToString("0.##", ci), "t/s",
                    " swipeThreshold=", SwipeThresholdInTicks.ToString(ci),
                    " swipeMax=", SwipeMaxInTicks.ToString(ci),
                    " swipeMaxInt=", _swipeMaxInterval.ToString("0.###", ci), "s",
                    " swipeMinTps=", _swipeMinTickSpeed.ToString("0.#", ci),
                    " fastScroll=", _fastScrollEnabled ? "on" : "off",
                    " boost=", _fastScrollBoost.ToString("0.##", ci),
                    " suBaseCap=", BaseSpeedupCap.ToString("0.#", ci),
                    " suCap=", SpeedupFactorCap.ToString("0.#", ci),
                    " pxToUnits=", PxToTouchpadUnits.ToString("0.##", ci),
                    " minUnits=", MinTouchpadUnitsPerTick.ToString("0.#", ci),
                    " unitCap=", MaxTouchpadUnitsPerTick.ToString("0.#", ci),
                    " postScaleCap=", MaxPostScaleUnitsPerEvent.ToString("0.#", ci),
                    " hiResEmit=", HiResEmitThreshold.ToString("0.###", ci),
                    " tickMax=", TickIntervalMax.ToString("0.###", ci), "s",
                    " space=2000x2000mm@0.01mm/unit");
            }
        }

        /// <summary>
        /// Independent per-axis tick state. A tiny ring buffer (capacity 3) holds
        /// recent inter-tick intervals for smoothing (macOS RollingAverage,
        /// capacity 3). All mutable fields live here so ProcessWheel never
        /// allocates.
        /// </summary>
        private sealed class AxisState
        {
            private readonly double[] _intervals = new double[RollingAverageWindow];
            private int _intervalCount;
            private int _intervalHead;

            public double Accumulator;
            public long LastTickTicks;
            public bool HasLastTick;
            public long StreakStartTicks;
            public bool HasStreakStart;
            public int LastSign;
            public int ConsecutiveTicks;
            public double ConsecutiveTicksNotches;
            public int ConsecutiveSwipes;
            public double TicksInSwipeSequence;
            public long SwipeSequenceStartTicks;
            public bool HasSwipeSequenceStart;
            public double LastSpeedTicksPerSec;

            public AxisState()
            {
                Reset();
            }

            public void Reset()
            {
                for (int i = 0; i < _intervals.Length; i++) _intervals[i] = 0.0;
                _intervalCount = 0;
                _intervalHead = 0;
                Accumulator = 0.0;
                LastTickTicks = 0;
                HasLastTick = false;
                StreakStartTicks = 0;
                HasStreakStart = false;
                LastSign = 0;
                ConsecutiveTicks = 0;
                ConsecutiveTicksNotches = 0.0;
                ConsecutiveSwipes = 0;
                TicksInSwipeSequence = 0.0;
                SwipeSequenceStartTicks = 0;
                HasSwipeSequenceStart = false;
                LastSpeedTicksPerSec = 0.0;
            }

            /// <summary>Reset rolling interval and per-burst tick counters while keeping swipe streak.</summary>
            public void ResetIntervalAndTicks()
            {
                _intervalCount = 0;
                _intervalHead = 0;
                ConsecutiveTicks = 0;
                ConsecutiveTicksNotches = 0.0;
                StreakStartTicks = 0;
                HasStreakStart = false;
            }

            /// <summary>Reset multi-burst swipe sequence while preserving the opening tick's notches.</summary>
            public void ResetSwipeSequence(long nowTicks, double initialNotches)
            {
                ConsecutiveSwipes = 0;
                TicksInSwipeSequence = initialNotches;
                SwipeSequenceStartTicks = nowTicks;
                HasSwipeSequenceStart = true;
            }

            /// <summary>Break the entire consecutive streak (matches macOS resetState on direction change).</summary>
            public void ResetStreak()
            {
                ResetIntervalAndTicks();
                ConsecutiveSwipes = 0;
                TicksInSwipeSequence = 0.0;
                SwipeSequenceStartTicks = 0;
                HasSwipeSequenceStart = false;
                LastTickTicks = 0;
                HasLastTick = false;
            }

            public void PushInterval(double dtSec)
            {
                _intervals[_intervalHead] = dtSec;
                _intervalHead = (_intervalHead + 1) % _intervals.Length;
                if (_intervalCount < _intervals.Length) _intervalCount++;
            }

            public double AverageInterval()
            {
                if (_intervalCount == 0) return TickIntervalMax;
                double sum = 0.0;
                for (int i = 0; i < _intervalCount; i++) sum += _intervals[i];
                return sum / _intervalCount;
            }
        }
    }
}
