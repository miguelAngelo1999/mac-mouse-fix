using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace MmfWinBridge
{
    /// <summary>
    /// Asynchronous, zero-hook-stall scroll input-vs-output debug logger with a
    /// built-in stuck-scroll watchdog. Writes to C:\mmf-win-proto\scroll_debug.log
    /// and auto-rotates at 2 MB so it never fills disk.
    ///
    /// NEVER performs synchronous file I/O on the WH_MOUSE_LL hook thread or the
    /// 120 Hz PTP pump thread: callers enqueue formatted strings into a bounded
    /// memory queue drained by a single low-priority background thread.
    ///
    /// Pure C# 5.0 compatible.
    /// </summary>
    public static class ScrollDebugLog
    {
        public const string LogDir = @"C:\mmf-win-proto";
        public const string LogPath = @"C:\mmf-win-proto\scroll_debug.log";
        public const string OldLogPath = @"C:\mmf-win-proto\scroll_debug.log.old";
        private const long MaxLogBytes = 2L * 1024L * 1024L;
        private const int MaxQueueSize = 4096;
        private const int FlushIntervalMs = 50;

        private const int StuckWindowMs = 250;
        private const int StuckInputThreshold = 3;
        private const int WarnCooldownMs = 500;
        private const int DisabledWarnCooldownMs = 2000;

        private static readonly object _qLock = new object();
        private static readonly Queue<string> _queue = new Queue<string>(512);
        private static readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private static Thread _writer;
        private static volatile bool _initialized;
        private static volatile bool _stop;
        private static int _droppedLines;
        private static int _inputSeq;
        private static int _sessionSeq;

        // Watchdog sliding state (guarded by _wdLock, zero allocations).
        private static readonly object _wdLock = new object();
        private static readonly long[] _recentInMs = new long[16];
        private static int _recentInHead;
        private static int _recentInCount;
        private static long _firstUnemittedInMs;
        private static long _lastOutMs;
        private static long _lastWarnZeroOutMs;
        private static long _lastWarnDisabledMs;
        private static long _lastWarnIoctlFailMs;
        private static long _lastWarnIoctlSlowMs;
        private static long _lastWarnUnhealthyMs;
        private static long _lastWarnPumpDeadMs;

        private static long NowMs()
        {
            return (long)(uint)Environment.TickCount;
        }

        private static string Timestamp()
        {
            return DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        }

        public static void Init()
        {
            Init("unknown");
        }

        public static void Init(string activeBackend)
        {
            if (_initialized) return;
            lock (_qLock)
            {
                if (_initialized) return;
                _stop = false;
                _initialized = true;
                try
                {
                    if (!Directory.Exists(LogDir))
                        Directory.CreateDirectory(LogDir);
                }
                catch (Exception)
                {
                }
                _writer = new Thread(WriterLoop);
                _writer.IsBackground = true;
                _writer.Priority = ThreadPriority.BelowNormal;
                _writer.Name = "MmfScrollDebugLog";
                _writer.Start();
            }
            Enqueue(string.Format("[{0}] [LOG_INIT] path={1} maxBytes={2} watchdog=on backend={3}",
                Timestamp(), LogPath, MaxLogBytes, string.IsNullOrEmpty(activeBackend) ? "unknown" : activeBackend));
        }

        public static void LogBackendSwitch(string requested, string active)
        {
            if (!_initialized) return;
            Enqueue(string.Format("[{0}] [PTP_BACKEND_SWITCH] requested={1} active={2}",
                Timestamp(),
                string.IsNullOrEmpty(requested) ? "unknown" : requested,
                string.IsNullOrEmpty(active) ? "unknown" : active));
        }

        public static int NextSessionId()
        {
            return Interlocked.Increment(ref _sessionSeq);
        }

        public static void Enqueue(string line)
        {
            if (!_initialized || line == null) return;
            lock (_qLock)
            {
                if (_queue.Count >= MaxQueueSize)
                {
                    _queue.Dequeue();
                    _droppedLines++;
                }
                _queue.Enqueue(line);
            }
            _wake.Set();
        }

        public static void LogInput(
            bool isHorizontal,
            int rawDelta,
            bool injected,
            bool enabled,
            string mode,
            double acc,
            bool emitted,
            bool dirFlip,
            double tps,
            double px,
            double speedup,
            double effSpeed,
            double tdUnits,
            string route)
        {
            if (!_initialized) return;
            int seq = Interlocked.Increment(ref _inputSeq);
            CultureInfo ci = CultureInfo.InvariantCulture;
            string line = string.Concat(
                "[", Timestamp(), "] [IN] seq=", seq.ToString(ci),
                " msg=", isHorizontal ? "H" : "V",
                " raw=", rawDelta.ToString(ci),
                " inj=", injected ? "1" : "0",
                " en=", enabled ? "1" : "0",
                " mode=", mode ?? "?",
                " acc=", acc.ToString("0.###", ci),
                " emit=", emitted ? "1" : "0",
                " flip=", dirFlip ? "1" : "0",
                " tps=", tps.ToString("0.##", ci),
                " px=", px.ToString("0.##", ci),
                " su=", speedup.ToString("0.###", ci),
                " eff=", effSpeed.ToString("0.###", ci),
                " td=", tdUnits.ToString("0.#", ci),
                " route=", route ?? "?");
            Enqueue(line);

            CheckWatchdogOnInput(enabled, route, rawDelta, tdUnits, emitted);
        }

        public static void NotifyOutputActivity(double unitsAbs)
        {
            if (unitsAbs <= 0.001) return;
            long now = NowMs();
            lock (_wdLock)
            {
                _lastOutMs = now;
            }
        }

        public static void LogSessionStart(
            int sid,
            double posY,
            double posX,
            double targetY,
            double targetX,
            string smoothness,
            bool trackpadSim,
            string arrest,
            double inertia)
        {
            LogSessionStart(sid, posY, posX, targetY, targetX, smoothness, trackpadSim, arrest, inertia, null, null);
        }

        public static void LogSessionStart(
            int sid,
            double posY,
            double posX,
            double targetY,
            double targetX,
            string smoothness,
            bool trackpadSim,
            string arrest,
            double inertia,
            string backend,
            string fg)
        {
            if (!_initialized) return;
            CultureInfo ci = CultureInfo.InvariantCulture;
            Enqueue(string.Concat(
                "[", Timestamp(), "] [SESSION_START] sid=", sid.ToString(ci),
                " posY=", posY.ToString("0", ci),
                " posX=", posX.ToString("0", ci),
                " targetY=", targetY.ToString("0.#", ci),
                " targetX=", targetX.ToString("0.#", ci),
                " smooth=", smoothness ?? "?",
                " trackpadSim=", trackpadSim ? "1" : "0",
                " arrest=", arrest ?? "?",
                " inertia=", inertia.ToString("0.##", ci),
                " backend=", string.IsNullOrEmpty(backend) ? "?" : backend,
                " fg=", string.IsNullOrEmpty(fg) ? "?" : fg));
        }

        public static void LogDirFlip(int sid, bool isX, double prevVel, double pending, bool arrested)
        {
            if (!_initialized) return;
            CultureInfo ci = CultureInfo.InvariantCulture;
            Enqueue(string.Concat(
                "[", Timestamp(), "] [DIR_FLIP] sid=", sid.ToString(ci),
                " axis=", isX ? "X" : "Y",
                " prevVel=", prevVel.ToString("0", ci),
                " pending=", pending.ToString("0.#", ci),
                " arrested=", arrested ? "1" : "0"));
        }

        public static void LogEdgeClamp(int sid, string axis, double posY, double posX, double preEdgeVelY, double preEdgeVelX)
        {
            if (!_initialized) return;
            CultureInfo ci = CultureInfo.InvariantCulture;
            Enqueue(string.Concat(
                "[", Timestamp(), "] [EDGE_CLAMP] sid=", sid.ToString(ci),
                " axis=", axis ?? "?",
                " posY=", posY.ToString("0", ci),
                " posX=", posX.ToString("0", ci),
                " preEdgeVelY=", preEdgeVelY.ToString("0", ci),
                " preEdgeVelX=", preEdgeVelX.ToString("0", ci)));
        }

        public static void LogClutch(
            int sid,
            string axis,
            double posY,
            double posX,
            double exitVel,
            double nextStartY,
            double nextStartX,
            double pendingY,
            double pendingX,
            double carriedVel)
        {
            if (!_initialized) return;
            CultureInfo ci = CultureInfo.InvariantCulture;
            Enqueue(string.Concat(
                "[", Timestamp(), "] [CLUTCH] sid=", sid.ToString(ci),
                " axis=", axis ?? "?",
                " posY=", posY.ToString("0", ci),
                " posX=", posX.ToString("0", ci),
                " exitVel=", exitVel.ToString("0", ci),
                " nextStartY=", nextStartY.ToString("0", ci),
                " nextStartX=", nextStartX.ToString("0", ci),
                " pendingY=", pendingY.ToString("0.#", ci),
                " pendingX=", pendingX.ToString("0.#", ci),
                " carriedVel=", carriedVel.ToString("0", ci)));
        }

        public static void LogLift(
            int sid,
            string mode,
            double preY,
            double liftY,
            double dy,
            double dx,
            long scanDt,
            double dtMs,
            double vel)
        {
            if (!_initialized) return;
            CultureInfo ci = CultureInfo.InvariantCulture;
            Enqueue(string.Concat(
                "[", Timestamp(), "] [LIFT] sid=", sid.ToString(ci),
                " mode=", mode ?? "?",
                " preY=", preY.ToString("0", ci),
                " liftY=", liftY.ToString("0", ci),
                " dy=", dy.ToString("0.#", ci),
                " dx=", dx.ToString("0.#", ci),
                " scanDt=", scanDt.ToString(ci),
                " dtMs=", dtMs.ToString("0.##", ci),
                " vel=", vel.ToString("0", ci)));
        }

        public static void LogSessionEnd(
            int sid,
            int inEvents,
            double inRawSum,
            double inUnits,
            int outFrames,
            int motionFrames,
            double outUnits,
            double droppedUnits,
            double posYMin,
            double posYMax,
            double posXMin,
            double posXMax,
            int edgeFrames,
            double maxStep,
            int velReversals,
            double accelMax,
            string releaseMode,
            double exitVel,
            double lastDtMs,
            long lastScanDt,
            int ioctlFail,
            double maxIoctlMs)
        {
            if (!_initialized) return;
            CultureInfo ci = CultureInfo.InvariantCulture;
            Enqueue(string.Concat(
                "[", Timestamp(), "] [SESSION_END] sid=", sid.ToString(ci),
                " inEvents=", inEvents.ToString(ci),
                " inRawSum=", inRawSum.ToString("0", ci),
                " inUnits=", inUnits.ToString("0.#", ci),
                " outFrames=", outFrames.ToString(ci),
                " motionFrames=", motionFrames.ToString(ci),
                " outUnits=", outUnits.ToString("0.#", ci),
                " droppedUnits=", droppedUnits.ToString("0.#", ci),
                " posY=[", posYMin.ToString("0", ci), "..", posYMax.ToString("0", ci), "]",
                " posX=[", posXMin.ToString("0", ci), "..", posXMax.ToString("0", ci), "]",
                " edgeFrames=", edgeFrames.ToString(ci),
                " maxStep=", maxStep.ToString("0.#", ci),
                " velReversals=", velReversals.ToString(ci),
                " accelMax=", accelMax.ToString("0", ci),
                " releaseMode=", releaseMode ?? "?",
                " exitVel=", exitVel.ToString("0", ci),
                " lastDtMs=", lastDtMs.ToString("0.##", ci),
                " lastScanDt=", lastScanDt.ToString(ci),
                " ioctlFail=", ioctlFail.ToString(ci),
                " maxIoctlMs=", maxIoctlMs.ToString("0.##", ci)));
        }

        public static void WarnIoctlFail(int err, int consecutiveFail)
        {
            if (!_initialized) return;
            long now = NowMs();
            lock (_wdLock)
            {
                if (_lastWarnIoctlFailMs != 0 && (now - _lastWarnIoctlFailMs) < WarnCooldownMs) return;
                _lastWarnIoctlFailMs = now;
            }
            Enqueue(string.Format(CultureInfo.InvariantCulture,
                "[{0}] [STUCK_WARN] reason=ioctl_fail err={1} consecutive={2}",
                Timestamp(), err, consecutiveFail));
        }

        public static void WarnIoctlSlow(double ioctlMs)
        {
            if (!_initialized) return;
            long now = NowMs();
            lock (_wdLock)
            {
                if (_lastWarnIoctlSlowMs != 0 && (now - _lastWarnIoctlSlowMs) < WarnCooldownMs) return;
                _lastWarnIoctlSlowMs = now;
            }
            Enqueue(string.Format(CultureInfo.InvariantCulture,
                "[{0}] [STUCK_WARN] reason=ioctl_slow ioctlMs={1:0.##}",
                Timestamp(), ioctlMs));
        }

        public static void WarnUnhealthy(string detail)
        {
            if (!_initialized) return;
            long now = NowMs();
            lock (_wdLock)
            {
                if (_lastWarnUnhealthyMs != 0 && (now - _lastWarnUnhealthyMs) < DisabledWarnCooldownMs) return;
                _lastWarnUnhealthyMs = now;
            }
            Enqueue(string.Format(CultureInfo.InvariantCulture,
                "[{0}] [STUCK_WARN] reason=ptp_unhealthy detail={1}",
                Timestamp(), detail ?? "unhealthy"));
        }

        public static void WarnPumpDead(string detail)
        {
            if (!_initialized) return;
            long now = NowMs();
            lock (_wdLock)
            {
                if (_lastWarnPumpDeadMs != 0 && (now - _lastWarnPumpDeadMs) < DisabledWarnCooldownMs) return;
                _lastWarnPumpDeadMs = now;
            }
            Enqueue(string.Format(CultureInfo.InvariantCulture,
                "[{0}] [STUCK_WARN] reason=pump_thread_dead detail={1}",
                Timestamp(), detail ?? "dead"));
        }

        private static void CheckWatchdogOnInput(bool enabled, string route, int rawDelta, double tdUnits, bool emitted)
        {
            long now = NowMs();
            if (!enabled)
            {
                // Intentional bypass (Gaming Mode / ToggleMmf, EnableScroll=false,
                // or Enabled=false) passes raw wheel ticks straight to Windows as
                // Native/PassThrough -- never a stuck-scroll fault.
                if (string.Equals(route, "Native", StringComparison.Ordinal) ||
                    string.Equals(route, "PassThrough", StringComparison.Ordinal))
                {
                    return;
                }
                bool emitWarn = false;
                lock (_wdLock)
                {
                    if (_lastWarnDisabledMs == 0 || (now - _lastWarnDisabledMs) >= DisabledWarnCooldownMs)
                    {
                        _lastWarnDisabledMs = now;
                        emitWarn = true;
                    }
                }
                if (emitWarn)
                {
                    Enqueue(string.Format(CultureInfo.InvariantCulture,
                        "[{0}] [STUCK_WARN] reason=enabled_false raw={1} route={2}",
                        Timestamp(), rawDelta, route ?? "?"));
                }
                return;
            }

            if (emitted && Math.Abs(tdUnits) > 0.001)
            {
                lock (_wdLock)
                {
                    _lastOutMs = now;
                    _recentInCount = 0;
                    _recentInHead = 0;
                    _firstUnemittedInMs = 0;
                }
                return;
            }

            if (string.Equals(route, "Native", StringComparison.Ordinal) ||
                string.Equals(route, "Chord", StringComparison.Ordinal) ||
                string.Equals(route, "PassThrough", StringComparison.Ordinal) ||
                string.Equals(route, "WindowResize", StringComparison.Ordinal) ||
                string.Equals(route, "AppSwitcher", StringComparison.Ordinal) ||
                string.Equals(route, "ArrowKeys", StringComparison.Ordinal) ||
                string.Equals(route, "ArrowKeysVertical", StringComparison.Ordinal))
            {
                return;
            }

            int recentCount = 0;
            bool warnZero = false;
            lock (_wdLock)
            {
                if (_firstUnemittedInMs == 0 || (now - _firstUnemittedInMs) > StuckWindowMs * 2)
                    _firstUnemittedInMs = now;
                _recentInMs[_recentInHead] = now;
                _recentInHead = (_recentInHead + 1) % _recentInMs.Length;
                if (_recentInCount < _recentInMs.Length) _recentInCount++;

                for (int i = 0; i < _recentInCount; i++)
                {
                    int idx = (_recentInHead - 1 - i + _recentInMs.Length) % _recentInMs.Length;
                    if (now - _recentInMs[idx] <= StuckWindowMs)
                        recentCount++;
                    else
                        break;
                }

                long waitedMs = now - _firstUnemittedInMs;
                bool noRecentOut = (_lastOutMs == 0) || ((now - _lastOutMs) > StuckWindowMs);
                // Avoid false positives on the first 3 packets of a normal hi-res
                // raw=-8 burst (which emits on the 4th packet in ~48 ms). Trigger
                // when >=3 inputs stall >=120 ms or >=6 inputs produce zero output.
                if (noRecentOut && ((recentCount >= StuckInputThreshold && waitedMs >= 120) || recentCount >= 6))
                {
                    if (_lastWarnZeroOutMs == 0 || (now - _lastWarnZeroOutMs) >= WarnCooldownMs)
                    {
                        _lastWarnZeroOutMs = now;
                        warnZero = true;
                    }
                }
            }
            if (warnZero)
            {
                Enqueue(string.Format(CultureInfo.InvariantCulture,
                    "[{0}] [STUCK_WARN] reason=zero_output recentInputs={1} windowMs={2} lastRaw={3} route={4}",
                    Timestamp(), recentCount, StuckWindowMs, rawDelta, route ?? "?"));
            }
        }

        public static void Flush(int timeoutMs)
        {
            if (!_initialized) return;
            _wake.Set();
            long deadline = NowMs() + timeoutMs;
            while (NowMs() < deadline)
            {
                bool empty;
                lock (_qLock) { empty = _queue.Count == 0; }
                if (empty)
                {
                    Thread.Sleep(10);
                    return;
                }
                Thread.Sleep(10);
            }
        }

        public static void Shutdown()
        {
            if (!_initialized) return;
            _stop = true;
            _wake.Set();
            Thread w = _writer;
            if (w != null && w.IsAlive && Thread.CurrentThread != w)
                w.Join(500);
            _initialized = false;
        }

        public static void PrintTail(int maxLines)
        {
            if (maxLines <= 0) maxLines = 60;
            try
            {
                if (!File.Exists(LogPath))
                {
                    Console.WriteLine("scroll_debug.log not found at " + LogPath);
                    return;
                }
                string[] lines = File.ReadAllLines(LogPath);
                int start = lines.Length - maxLines;
                if (start < 0) start = 0;
                Console.WriteLine(string.Format("=== {0} (showing {1}/{2} lines) ===",
                    LogPath, lines.Length - start, lines.Length));
                for (int i = start; i < lines.Length; i++)
                    Console.WriteLine(lines[i]);
            }
            catch (Exception e)
            {
                Console.WriteLine("Failed to read scroll_debug.log: " + e.Message);
            }
        }

        private static void WriterLoop()
        {
            List<string> batch = new List<string>(256);
            while (true)
            {
                _wake.WaitOne(FlushIntervalMs);
                batch.Clear();
                int dropped = 0;
                lock (_qLock)
                {
                    while (_queue.Count > 0 && batch.Count < 512)
                        batch.Add(_queue.Dequeue());
                    if (_droppedLines > 0)
                    {
                        dropped = _droppedLines;
                        _droppedLines = 0;
                    }
                }
                if (batch.Count > 0 || dropped > 0)
                {
                    WriteBatch(batch, dropped);
                }
                if (_stop)
                {
                    lock (_qLock)
                    {
                        if (_queue.Count == 0) break;
                    }
                }
            }
        }

        private static void WriteBatch(List<string> batch, int dropped)
        {
            try
            {
                if (!Directory.Exists(LogDir))
                    Directory.CreateDirectory(LogDir);

                if (File.Exists(LogPath))
                {
                    FileInfo fi = new FileInfo(LogPath);
                    if (fi.Length >= MaxLogBytes)
                    {
                        if (File.Exists(OldLogPath))
                            File.Delete(OldLogPath);
                        File.Move(LogPath, OldLogPath);
                    }
                }

                using (FileStream fs = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                using (StreamWriter sw = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    if (dropped > 0)
                    {
                        sw.Write("[");
                        sw.Write(Timestamp());
                        sw.Write("] [LOG_DROP] dropped=");
                        sw.WriteLine(dropped.ToString(CultureInfo.InvariantCulture));
                    }
                    for (int i = 0; i < batch.Count; i++)
                    {
                        sw.WriteLine(batch[i]);
                    }
                    sw.Flush();
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
