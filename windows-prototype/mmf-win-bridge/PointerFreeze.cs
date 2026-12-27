// PointerFreeze.cs - Locks the visible Windows cursor at an anchor coordinate
// during drags (Volume/Brightness, SmoothPanScroll, RotateZoom, 4-Way gestures)
// while streaming unbounded hardware-true relative mouse deltas (dx, dy) from
// WM_INPUT (RAWMOUSE lLastX/lLastY) so drags never hit monitor borders or drift
// the cursor off the target window.
//
// Windows port of Helper/Utility/PointerFreeze.m.
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet, pure 7-bit ASCII).

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MmfWinBridge
{
    /// <summary>
    /// Thread-safe, lock-free-on-hot-path cursor freeze controller.
    ///
    /// Usage contract:
    /// 1. Call Freeze(anchorX, anchorY) or Freeze(anchorX, anchorY, onRelativeDelta)
    ///    when a drag begins.
    /// 2. In WH_MOUSE_LL on WM_MOUSEMOVE: if PointerFreeze.IsFrozen is true, return
    ///    (IntPtr)1 to suppress cursor motion without blocking WM_INPUT.
    /// 3. In RawInputListener on WM_INPUT (RIM_TYPEMOUSE): call
    ///    FeedRawMouse(rm.usFlags, rm.lLastX, rm.lLastY) or FeedRawDelta(dx, dy).
    ///    Relative hardware deltas are delivered immediately to onRelativeDelta and
    ///    also accumulated lock-free for TryConsumeDelta(out dx, out dy).
    /// 4. Call Unfreeze() (or Cancel() / Dispose()) on drag end to restore the
    ///    cursor cleanly to (anchorX, anchorY). A 30-second safety timeout also
    ///    auto-unfreezes so the cursor can never stay trapped.
    /// </summary>
    public sealed class PointerFreeze : IDisposable
    {
        public const int DefaultSafetyTimeoutMs = 30000;
        private const int MinSafetyTimeoutMs = 1000;
        private const int MaxSafetyTimeoutMs = 120000;
        private const ushort MouseMoveAbsoluteFlag = 0x0001;
        // Exact macOS PointerFreeze.m:221, 299-302 post-flick cursor suppression:
        // if unfreezing while mouse moved within 40 ms, suppress trailing cursor
        // momentum for 150 ms so the pointer doesn't fling across the screen.
        private const double FlickRecentMoveThresholdMs = 40.0;
        private const int PostFlickSuppressionMs = 150;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT lpPoint);

        private readonly object _gate = new object();
        private readonly Action<string> _log;
        private readonly Timer _watchdogTimer;

        private volatile bool _frozen;
        private volatile bool _disposed;
        private volatile int _anchorX;
        private volatile int _anchorY;

        private int _safetyTimeoutMs = DefaultSafetyTimeoutMs;
        private long _safetyTimeoutTicks;
        private long _freezeStartTicks;
        private long _lastDeltaTicks;
        private long _lastDeltaMag;
        private long _postFlickSuppressUntilTicks;
        private long _accumDx;
        private long _accumDy;
        private volatile Action<int, int> _onRelativeDelta;

        public PointerFreeze()
            : this(null)
        {
        }

        public PointerFreeze(Action<string> log)
        {
            _log = log;
            _safetyTimeoutTicks = MsToStopwatchTicks(DefaultSafetyTimeoutMs);
            _watchdogTimer = new Timer(OnWatchdogTick, null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>
        /// Maximum duration (ms) a freeze may stay active before automatically
        /// unfreezing as a fail-safe against lost button-up events or UAC prompts.
        /// Clamped to [1000..120000], default 30000 (30 s).
        /// </summary>
        public int SafetyTimeoutMs
        {
            get
            {
                return _safetyTimeoutMs;
            }
            set
            {
                int v = value;
                if (v < MinSafetyTimeoutMs) v = MinSafetyTimeoutMs;
                else if (v > MaxSafetyTimeoutMs) v = MaxSafetyTimeoutMs;
                _safetyTimeoutMs = v;
                Interlocked.Exchange(ref _safetyTimeoutTicks, MsToStopwatchTicks(v));
            }
        }

        /// <summary>
        /// True while the cursor is frozen. Lock-free fast path (~1 ns when not
        /// frozen); also enforces the safety timeout inline so WH_MOUSE_LL can
        /// never trap the cursor even if timer threads are delayed.
        /// </summary>
        public bool IsFrozen
        {
            get
            {
                if (!_frozen) return false;
                if (_disposed)
                {
                    Unfreeze();
                    return false;
                }
                long start = Interlocked.Read(ref _freezeStartTicks);
                long limit = Interlocked.Read(ref _safetyTimeoutTicks);
                if (start > 0 && limit > 0 && (Stopwatch.GetTimestamp() - start) >= limit)
                {
                    Log("PointerFreeze: safety timeout reached -> auto-unfreezing cursor.");
                    Unfreeze(false);
                    return false;
                }
                return _frozen;
            }
        }

        /// <summary>
        /// True during the 150 ms post-flick grace window after unfreezing while
        /// the pointer was actively moving (&lt; 40 ms since last delta). Lock-free
        /// (~1 ns fast path when inactive) so WH_MOUSE_LL can absorb trailing hand
        /// momentum without flinging the cursor across the screen (PointerFreeze.m:281-315).
        /// </summary>
        public bool IsPostFlickSuppressed
        {
            get
            {
                if (_disposed || _frozen) return false;
                long until = Interlocked.Read(ref _postFlickSuppressUntilTicks);
                if (until <= 0) return false;
                if (Stopwatch.GetTimestamp() >= until)
                {
                    Interlocked.CompareExchange(ref _postFlickSuppressUntilTicks, 0, until);
                    return false;
                }
                return true;
            }
        }

        /// <summary>
        /// Immediately ends any active 150 ms post-flick cursor suppression (e.g. on
        /// a new mouse button press or Escape so normal interaction is always instant).
        /// </summary>
        public void ClearPostFlickSuppression()
        {
            Interlocked.Exchange(ref _postFlickSuppressUntilTicks, 0);
        }

        public int AnchorX { get { return _anchorX; } }
        public int AnchorY { get { return _anchorY; } }

        /// <summary>
        /// Milliseconds since the last physical relative mouse delta arrived
        /// during the active freeze (or double.MaxValue if none yet).
        /// </summary>
        public double MillisecondsSinceLastDelta
        {
            get
            {
                long last = Interlocked.Read(ref _lastDeltaTicks);
                if (last <= 0) return double.MaxValue;
                double diff = (double)(Stopwatch.GetTimestamp() - last);
                if (diff < 0.0) return 0.0;
                return diff * 1000.0 / (double)Stopwatch.Frequency;
            }
        }

        /// <summary>
        /// Freezes the cursor at (anchorX, anchorY). Relative deltas fed via
        /// FeedRawDelta / FeedRawMouse accumulate lock-free for TryConsumeDelta.
        /// </summary>
        public void Freeze(int anchorX, int anchorY)
        {
            Freeze(anchorX, anchorY, null);
        }

        /// <summary>
        /// Freezes the cursor at (anchorX, anchorY) and optionally invokes
        /// onRelativeDelta(dx, dy) whenever raw physical mouse deltas arrive.
        /// </summary>
        public void Freeze(int anchorX, int anchorY, Action<int, int> onRelativeDelta)
        {
            if (_disposed) return;

            long now = Stopwatch.GetTimestamp();
            int timeoutMs = _safetyTimeoutMs;

            lock (_gate)
            {
                if (_disposed) return;
                _anchorX = anchorX;
                _anchorY = anchorY;
                _onRelativeDelta = onRelativeDelta;
                Interlocked.Exchange(ref _accumDx, 0);
                Interlocked.Exchange(ref _accumDy, 0);
                Interlocked.Exchange(ref _freezeStartTicks, now);
                Interlocked.Exchange(ref _lastDeltaTicks, 0);
                Interlocked.Exchange(ref _lastDeltaMag, 0);
                Interlocked.Exchange(ref _postFlickSuppressUntilTicks, 0);
                _frozen = true;

                try
                {
                    _watchdogTimer.Change(timeoutMs, Timeout.Infinite);
                }
                catch (ObjectDisposedException)
                {
                }
            }

            SafeSetCursorPos(anchorX, anchorY);
        }

        /// <summary>
        /// Captures the current OS cursor position and freezes the pointer there.
        /// </summary>
        public bool FreezeAtCurrentCursor()
        {
            return FreezeAtCurrentCursor(null);
        }

        /// <summary>
        /// Captures the current OS cursor position and freezes the pointer there
        /// with an optional raw relative delta callback.
        /// </summary>
        public bool FreezeAtCurrentCursor(Action<int, int> onRelativeDelta)
        {
            if (_disposed) return false;
            POINT pt;
            if (!GetCursorPos(out pt)) return false;
            Freeze(pt.X, pt.Y, onRelativeDelta);
            return true;
        }

        /// <summary>
        /// Updates the relative-delta callback while already frozen (or clears it).
        /// </summary>
        public void SetDeltaCallback(Action<int, int> onRelativeDelta)
        {
            lock (_gate)
            {
                _onRelativeDelta = onRelativeDelta;
            }
        }

        /// <summary>
        /// Feeds a RAWMOUSE packet from WM_INPUT (RawInputListener). Ignores
        /// absolute digitizer/touchscreen moves (MOUSE_MOVE_ABSOLUTE) so only
        /// true relative mouse deltas are routed. Returns true if consumed.
        /// </summary>
        public bool FeedRawMouse(ushort usFlags, int lLastX, int lLastY)
        {
            if ((usFlags & MouseMoveAbsoluteFlag) != 0) return false;
            return FeedRawDelta(lLastX, lLastY);
        }

        /// <summary>
        /// Lock-free entry point for feeding physical relative mouse deltas
        /// (dx, dy) from WM_INPUT while frozen. Returns true if frozen and
        /// the delta was accepted, false otherwise.
        /// </summary>
        public bool FeedRawDelta(int dx, int dy)
        {
            if (!IsFrozen) return false;
            if (dx == 0 && dy == 0) return true;

            long nowTicks = Stopwatch.GetTimestamp();
            if (!_frozen) return false;

            Interlocked.Add(ref _accumDx, (long)dx);
            Interlocked.Add(ref _accumDy, (long)dy);
            long absDx = dx < 0 ? -(long)dx : (long)dx;
            long absDy = dy < 0 ? -(long)dy : (long)dy;
            Interlocked.Exchange(ref _lastDeltaMag, absDx > absDy ? absDx : absDy);
            Interlocked.Exchange(ref _lastDeltaTicks, nowTicks);

            Action<int, int> cb = _onRelativeDelta;
            if (cb != null)
            {
                try
                {
                    cb(dx, dy);
                }
                catch (Exception ex)
                {
                    Log("PointerFreeze delta callback error: " + ex.Message);
                }
            }
            return true;
        }

        /// <summary>
        /// Atomically drains accumulated raw relative deltas since the last
        /// consume call. Lock-free and allocation-free.
        /// </summary>
        public bool TryConsumeDelta(out int dx, out int dy)
        {
            long rawDx = Interlocked.Exchange(ref _accumDx, 0);
            long rawDy = Interlocked.Exchange(ref _accumDy, 0);
            if (rawDx > int.MaxValue) rawDx = int.MaxValue;
            else if (rawDx < int.MinValue) rawDx = int.MinValue;
            if (rawDy > int.MaxValue) rawDy = int.MaxValue;
            else if (rawDy < int.MinValue) rawDy = int.MinValue;
            dx = (int)rawDx;
            dy = (int)rawDy;
            return dx != 0 || dy != 0;
        }

        /// <summary>
        /// Unfreezes the pointer, clears pending deltas/callbacks, disarms the
        /// safety watchdog, and restores the cursor cleanly to (AnchorX, AnchorY).
        /// Arms the 150 ms post-flick cursor suppression window if the mouse moved
        /// within 40 ms before unfreezing (matching macOS PointerFreeze.m:281-315).
        /// Idempotent and safe to call from any thread.
        /// </summary>
        public void Unfreeze()
        {
            Unfreeze(true);
        }

        /// <summary>
        /// Unfreezes the pointer, optionally arming the 150 ms post-flick cursor
        /// suppression window when allowPostFlickSuppression is true and a delta
        /// arrived within 40 ms before release. Passing false clears any pending
        /// suppression immediately (used for Escape, Cancel, Dispose, timeout).
        /// </summary>
        public void Unfreeze(bool allowPostFlickSuppression)
        {
            if (!_frozen)
            {
                if (!allowPostFlickSuppression)
                {
                    Interlocked.Exchange(ref _postFlickSuppressUntilTicks, 0);
                }
                return;
            }

            int ax;
            int ay;
            bool wasFrozen;
            bool armPostFlick = false;

            lock (_gate)
            {
                wasFrozen = _frozen;
                _frozen = false;
                _onRelativeDelta = null;
                ax = _anchorX;
                ay = _anchorY;

                long nowTicks = Stopwatch.GetTimestamp();
                long lastTicks = Interlocked.Read(ref _lastDeltaTicks);
                long lastMag = Interlocked.Read(ref _lastDeltaMag);
                if (wasFrozen && allowPostFlickSuppression && !_disposed && lastMag > 0 && lastTicks > 0)
                {
                    double msSinceMove = (double)(nowTicks - lastTicks) * 1000.0 / (double)Stopwatch.Frequency;
                    if (msSinceMove >= 0.0 && msSinceMove < FlickRecentMoveThresholdMs)
                    {
                        armPostFlick = true;
                        Interlocked.Exchange(ref _postFlickSuppressUntilTicks, nowTicks + MsToStopwatchTicks(PostFlickSuppressionMs));
                    }
                }
                if (!armPostFlick)
                {
                    Interlocked.Exchange(ref _postFlickSuppressUntilTicks, 0);
                }

                Interlocked.Exchange(ref _accumDx, 0);
                Interlocked.Exchange(ref _accumDy, 0);
                Interlocked.Exchange(ref _freezeStartTicks, 0);
                Interlocked.Exchange(ref _lastDeltaTicks, 0);
                Interlocked.Exchange(ref _lastDeltaMag, 0);

                try
                {
                    if (!_disposed)
                    {
                        _watchdogTimer.Change(Timeout.Infinite, Timeout.Infinite);
                    }
                }
                catch (ObjectDisposedException)
                {
                }
            }

            if (wasFrozen)
            {
                SafeSetCursorPos(ax, ay);
            }
        }

        /// <summary>
        /// Alias for Unfreeze(false) so callers can cancel cleanly on focus loss or ESC.
        /// </summary>
        public void Cancel()
        {
            Unfreeze(false);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Unfreeze(false);
            try
            {
                _watchdogTimer.Dispose();
            }
            catch
            {
            }
        }

        private void OnWatchdogTick(object state)
        {
            if (!_frozen) return;
            long start = Interlocked.Read(ref _freezeStartTicks);
            long limit = Interlocked.Read(ref _safetyTimeoutTicks);
            if (start > 0 && limit > 0 && (Stopwatch.GetTimestamp() - start) >= limit)
            {
                Log("PointerFreeze: watchdog safety timeout expired -> unfreezing cursor.");
                Unfreeze(false);
            }
        }

        private static long MsToStopwatchTicks(int ms)
        {
            double ticks = (double)ms * (double)Stopwatch.Frequency / 1000.0;
            if (ticks < 1.0) return 1L;
            return (long)ticks;
        }

        private static void SafeSetCursorPos(int x, int y)
        {
            try
            {
                SetCursorPos(x, y);
            }
            catch
            {
            }
        }

        private void Log(string msg)
        {
            Action<string> fn = _log;
            if (fn != null)
            {
                try { fn(msg); }
                catch { }
            }
        }
    }
}
