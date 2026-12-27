using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace MmfWinBridge
{
    public sealed class TelemetryOptions
    {
        public bool Enabled;
        public string EndpointUrl;
        public string Uuid;
        public string AppVersion;
        public string Channel;
        public string InstallScope;
        public bool IsElevated;

        public TelemetryOptions()
        {
            Enabled = true;
            EndpointUrl = "";
            Uuid = "";
            AppVersion = "0.1.0";
            Channel = "stable";
            InstallScope = "per-user";
            IsElevated = false;
        }

        public TelemetryOptions Clone()
        {
            TelemetryOptions copy = new TelemetryOptions();
            copy.Enabled = this.Enabled;
            copy.EndpointUrl = this.EndpointUrl;
            copy.Uuid = this.Uuid;
            copy.AppVersion = this.AppVersion;
            copy.Channel = this.Channel;
            copy.InstallScope = this.InstallScope;
            copy.IsElevated = this.IsElevated;
            return copy;
        }
    }

    public sealed class TelemetryStats
    {
        public bool Enabled;
        public string Uuid;
        public bool EndpointConfigured;
        public int QueuedCount;
        public int SentBatches;
        public int SentEvents;
        public int FailedBatches;
        public string LastSentUtc;
        public string LastError;

        public TelemetryStats()
        {
            Uuid = "";
            LastSentUtc = "";
            LastError = "";
        }

        public TelemetryStats Clone()
        {
            TelemetryStats copy = new TelemetryStats();
            copy.Enabled = this.Enabled;
            copy.Uuid = this.Uuid;
            copy.EndpointConfigured = this.EndpointConfigured;
            copy.QueuedCount = this.QueuedCount;
            copy.SentBatches = this.SentBatches;
            copy.SentEvents = this.SentEvents;
            copy.FailedBatches = this.FailedBatches;
            copy.LastSentUtc = this.LastSentUtc;
            copy.LastError = this.LastError;
            return copy;
        }

        public Dictionary<string, object> ToDictionary()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["enabled"] = this.Enabled;
            d["uuid"] = this.Uuid ?? "";
            d["endpointConfigured"] = this.EndpointConfigured;
            d["queuedCount"] = this.QueuedCount;
            d["sentBatches"] = this.SentBatches;
            d["sentEvents"] = this.SentEvents;
            d["failedBatches"] = this.FailedBatches;
            d["lastSentUtc"] = this.LastSentUtc ?? "";
            d["lastError"] = this.LastError ?? "";
            return d;
        }
    }

    public sealed class TelemetryHeartbeatInfo
    {
        public bool PtpConnected;
        public string PtpBackend;
        public int HidppCount;
        public string ScrollMode;
        public string ActiveProfile;

        public TelemetryHeartbeatInfo()
        {
            PtpBackend = "";
            ScrollMode = "Ptp";
            ActiveProfile = "Default";
        }
    }

    /// <summary>
    /// Lux-compatible buffered telemetry client with strict PII/secret redaction,
    /// 60s periodic batch flush, 1-hour heartbeat timer, 5-minute crash signature
    /// deduplication, and clean offline/empty-endpoint no-op behavior.
    /// Pure C# 5.0 / .NET Framework 4.8.
    /// </summary>
    public sealed class TelemetryClient : IDisposable
    {
        public const string DefaultEndpointUrl = "";
        public const int MaxQueuedEvents = 200;
        public const int ImmediateFlushThreshold = 40;
        public const int FlushIntervalMs = 60 * 1000;
        public const int HeartbeatIntervalMs = 60 * 60 * 1000;
        public const int ShutdownFlushTimeoutMs = 2500;
        public const int CrashDedupeWindowMs = 5 * 60 * 1000;
        public const int MaxTelemetryMessageLength = 400;
        private const int MaxCrashDedupeEntries = 64;

        private static readonly Regex RxWindowsUserPathBackslash = new Regex(
            @"([A-Za-z]:\\Users\\)(?:[^\\/:*?""<>|\r\n\t]+(?=\\|[""']|\r|\n|$)|[^\\/:*?""<>|\r\n\t\s]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex RxWindowsUserPathSlash = new Regex(
            @"([A-Za-z]:/Users/)(?:[^\\/:*?""<>|\r\n\t]+(?=/|[""']|\r|\n|$)|[^\\/:*?""<>|\r\n\t\s]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex RxPosixUsersPath = new Regex(
            @"/Users/[^/\s""'\\<>|]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex RxPosixHomePath = new Regex(
            @"/home/[^/\s""'\\<>|]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex RxStandaloneToken = new Regex(
            @"\b(?:gh[pousr]_[A-Za-z0-9_]{16,}|github_pat_[A-Za-z0-9_]{20,})\b",
            RegexOptions.Compiled);

        private static readonly Regex RxUrlCreds = new Regex(
            @"://[^/\s:@]+:[^/\s@]+@",
            RegexOptions.Compiled);

        private static readonly Regex RxAuthHeader = new Regex(
            @"\b(Bearer|Basic)\s+[A-Za-z0-9\-._~+/=]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex RxSecretKv = new Regex(
            @"\b(api[_-]?key|access[_-]?token|refresh[_-]?token|id[_-]?token|auth[_-]?token|client[_-]?secret|private[_-]?key|token|secret|password|passwd|pwd|key)([""']?\s*[=:]\s*)(?:("")((?:\\.|[^""\\\r\n])+)(?="")|(')((?:\\.|[^'\\\r\n])+)(?=')|([""']?)([^\s&"",;'}\]\r\n]+))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex RxEmail = new Regex(
            @"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b",
            RegexOptions.Compiled);

        private static readonly Regex RxRfc1918Ten = new Regex(
            @"\b10\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\b",
            RegexOptions.Compiled);

        private static readonly Regex RxRfc1918OneSevenTwo = new Regex(
            @"\b172\.(?:1[6-9]|2\d|3[0-1])\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\b",
            RegexOptions.Compiled);

        private static readonly Regex RxRfc1918OneNineTwo = new Regex(
            @"\b192\.168\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\b",
            RegexOptions.Compiled);

        private readonly object _lock = new object();
        private readonly List<Dictionary<string, object>> _queue = new List<Dictionary<string, object>>();
        private readonly Dictionary<string, DateTime> _crashDedupe = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly Action<string> _log;
        private readonly DateTime _startedUtc;
        private readonly string _osVersion;
        private readonly string _arch;

        private TelemetryOptions _options;
        private Func<TelemetryHeartbeatInfo> _heartbeatProvider;
        private Timer _flushTimer;
        private Timer _heartbeatTimer;
        private Timer _retryTimer;
        private bool _flushing;
        private bool _started;
        private bool _disposed;
        private int _consecutiveFailures;
        private int _sentBatches;
        private int _sentEvents;
        private int _failedBatches;
        private string _lastSentUtc;
        private string _lastError;

        public TelemetryClient(TelemetryOptions options, Action<string> log)
            : this(options, log, null)
        {
        }

        public TelemetryClient(TelemetryOptions options, Action<string> log, Func<TelemetryHeartbeatInfo> heartbeatProvider)
        {
            _log = log;
            _heartbeatProvider = heartbeatProvider;
            _startedUtc = DateTime.UtcNow;
            _osVersion = DetectOsVersionString();
            _arch = DriverSetupHelper.DetectIsArm64Host() ? "ARM64" : "x64";
            _lastSentUtc = "";
            _lastError = "";

            TelemetryOptions initial = options != null ? options.Clone() : new TelemetryOptions();
            if (initial.Enabled)
            {
                initial.Uuid = GetOrCreateUuid(initial.Uuid);
            }
            _options = initial;
            EnsureTls12();
        }

        public static string GetOrCreateUuid(string existing)
        {
            if (!string.IsNullOrEmpty(existing))
            {
                Guid parsed;
                if (Guid.TryParseExact(existing.Trim(), "D", out parsed) && parsed != Guid.Empty)
                {
                    return parsed.ToString("D").ToLowerInvariant();
                }
            }
            return Guid.NewGuid().ToString("D").ToLowerInvariant();
        }

        /// <summary>
        /// Redacts Windows and POSIX user profile paths, embedded URL credentials,
        /// Bearer/Basic headers, standalone GitHub/API tokens, token/password/secret/key
        /// pairs, email addresses, and RFC1918 private IPv4 addresses. Preserves line
        /// breaks so logs and config files can be passed through cleanly.
        /// </summary>
        public static string Redact(string input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return "";
            }
            string s = input;
            s = RxWindowsUserPathBackslash.Replace(s, "$1<redacted>");
            s = RxWindowsUserPathSlash.Replace(s, "$1<redacted>");
            s = RxPosixUsersPath.Replace(s, "/Users/<user>");
            s = RxPosixHomePath.Replace(s, "/home/<user>");
            s = RxUrlCreds.Replace(s, "://<redacted>@");
            s = RxAuthHeader.Replace(s, "$1 <redacted>");
            s = RxSecretKv.Replace(s, "$1$2$3$5$7<redacted>");
            s = RxStandaloneToken.Replace(s, "<redacted-token>");
            s = RxEmail.Replace(s, "<redacted-email>");
            s = RxRfc1918Ten.Replace(s, "<private-ip>");
            s = RxRfc1918OneSevenTwo.Replace(s, "<private-ip>");
            s = RxRfc1918OneNineTwo.Replace(s, "<private-ip>");
            return s;
        }

        public void SetHeartbeatProvider(Func<TelemetryHeartbeatInfo> provider)
        {
            lock (_lock)
            {
                _heartbeatProvider = provider;
            }
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_disposed || _started)
                {
                    return;
                }
                _started = true;
                if (_options.Enabled)
                {
                    StartTimersLocked();
                }
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                _started = false;
                StopTimersLocked();
            }
        }

        public void UpdateOptions(TelemetryOptions options)
        {
            if (options == null)
            {
                return;
            }
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }
                TelemetryOptions next = options.Clone();
                if (next.Enabled)
                {
                    next.Uuid = GetOrCreateUuid(string.IsNullOrEmpty(next.Uuid) ? _options.Uuid : next.Uuid);
                }
                _options = next;

                if (!_options.Enabled)
                {
                    _queue.Clear();
                    _consecutiveFailures = 0;
                    StopTimersLocked();
                }
                else if (_started)
                {
                    StartTimersLocked();
                }
            }
        }

        public void RecordEvent(string evt, string category, string message, Dictionary<string, object> extra)
        {
            bool triggerFlush = false;
            lock (_lock)
            {
                if (_disposed || !_options.Enabled)
                {
                    return;
                }

                Dictionary<string, object> item = new Dictionary<string, object>();
                item["ts"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                item["event"] = string.IsNullOrEmpty(evt) ? "op" : evt;
                item["cat"] = string.IsNullOrEmpty(category) ? "general" : category;
                item["msg"] = RedactTelemetryMessage(message);
                if (extra != null && extra.Count > 0)
                {
                    item["extra"] = RedactExtraDictionary(extra);
                }
                else
                {
                    item["extra"] = new Dictionary<string, object>();
                }

                _queue.Add(item);
                while (_queue.Count > MaxQueuedEvents)
                {
                    _queue.RemoveAt(0);
                }

                if (_queue.Count >= ImmediateFlushThreshold || string.Equals(evt, "error", StringComparison.OrdinalIgnoreCase))
                {
                    triggerFlush = true;
                }
            }

            if (triggerFlush)
            {
                FlushNowAsync();
            }
        }

        public void RecordAppStart()
        {
            RecordAppStart(false, 0, "Ptp", "Default", "");
        }

        public void RecordAppStart(bool ptpConnected, int hidppCount, string scrollMode, string activeProfile)
        {
            RecordAppStart(ptpConnected, hidppCount, scrollMode, activeProfile, "");
        }

        public void RecordAppStart(bool ptpConnected, int hidppCount, string scrollMode, string activeProfile, string ptpBackend)
        {
            string scope;
            bool elevated;
            lock (_lock)
            {
                scope = _options != null ? (_options.InstallScope ?? "per-user") : "per-user";
                elevated = _options != null && _options.IsElevated;
            }
            Dictionary<string, object> extra = new Dictionary<string, object>();
            extra["ptpConnected"] = ptpConnected;
            extra["ptpBackend"] = ptpBackend ?? "";
            extra["hidppCount"] = hidppCount;
            extra["scrollMode"] = scrollMode ?? "Ptp";
            extra["activeProfile"] = activeProfile ?? "Default";
            extra["installScope"] = scope;
            extra["isElevated"] = elevated;
            RecordEvent("op", "app-start", "MmfWinBridge started", extra);
        }

        public void RecordUpdateEvent(string category, string fromVersion, string toVersion, string channel, string detail, bool isError)
        {
            Dictionary<string, object> extra = new Dictionary<string, object>();
            extra["fromVersion"] = fromVersion ?? "";
            extra["toVersion"] = toVersion ?? "";
            extra["channel"] = channel ?? "stable";
            RecordEvent(isError ? "error" : "op", string.IsNullOrEmpty(category) ? "update" : category, detail ?? "", extra);
        }

        public void RecordDriverStatus(bool ptpConnected, bool testSigningOn, bool secureBootOn, string recommendation, string arch)
        {
            RecordDriverStatus(ptpConnected, testSigningOn, secureBootOn, recommendation, arch, null);
        }

        public void RecordDriverStatus(bool ptpConnected, bool testSigningOn, bool secureBootOn, string recommendation, string arch, string ptpBackend)
        {
            Dictionary<string, object> extra = new Dictionary<string, object>();
            extra["ptpConnected"] = ptpConnected;
            extra["testSigning"] = testSigningOn;
            extra["secureBoot"] = secureBootOn;
            extra["recommendation"] = recommendation ?? "";
            extra["arch"] = string.IsNullOrEmpty(arch) ? _arch : arch;
            if (!string.IsNullOrEmpty(ptpBackend))
            {
                extra["ptpBackend"] = ptpBackend;
            }
            RecordEvent("diag", "driver-status", ptpConnected ? "PTP driver connected" : ("PTP unavailable: " + (recommendation ?? "unknown")), extra);
        }

        public void RecordCrash(string source, Exception ex)
        {
            if (ex == null)
            {
                return;
            }
            string src = string.IsNullOrEmpty(source) ? "unhandled" : source;
            string exType = ex.GetType().FullName ?? "System.Exception";
            List<string> frames = ExtractRedactedTopFrames(ex.StackTrace, 5);
            string firstFrame = frames.Count > 0 ? frames[0] : "no-stack";
            string sig = src + "|" + exType + "|" + firstFrame;

            DateTime now = DateTime.UtcNow;
            lock (_lock)
            {
                if (_disposed || !_options.Enabled)
                {
                    return;
                }
                DateTime prev;
                if (_crashDedupe.TryGetValue(sig, out prev))
                {
                    if ((now - prev).TotalMilliseconds < CrashDedupeWindowMs)
                    {
                        return;
                    }
                }
                if (_crashDedupe.Count >= MaxCrashDedupeEntries)
                {
                    PruneCrashDedupeLocked(now);
                }
                _crashDedupe[sig] = now;
            }

            Dictionary<string, object> extra = new Dictionary<string, object>();
            extra["source"] = src;
            extra["exceptionType"] = exType;
            extra["stack"] = frames;
            RecordEvent("error", "crash", exType + ": " + (ex.Message ?? ""), extra);
        }

        public void FlushNowAsync()
        {
            lock (_lock)
            {
                if (_disposed || !_options.Enabled || _flushing || _queue.Count == 0)
                {
                    return;
                }
                if (!IsEndpointValid(_options.EndpointUrl))
                {
                    return;
                }
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                string ignored;
                FlushInternal(15000, false, out ignored);
            });
        }

        public bool FlushSync(int timeoutMs, out string detail)
        {
            if (timeoutMs <= 0)
            {
                timeoutMs = ShutdownFlushTimeoutMs;
            }
            return FlushInternal(timeoutMs, true, out detail);
        }

        public bool SendTestEvent(out string detail)
        {
            detail = "";
            string endpoint;
            bool enabled;
            lock (_lock)
            {
                if (_disposed)
                {
                    detail = "Telemetry client is disposed.";
                    return false;
                }
                enabled = _options.Enabled;
                endpoint = _options.EndpointUrl;
            }

            if (!enabled)
            {
                detail = "Telemetry is currently disabled.";
                return false;
            }
            if (string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(endpoint.Trim()))
            {
                detail = "Telemetry endpoint is not configured.";
                return false;
            }
            if (!IsEndpointValid(endpoint))
            {
                detail = "Telemetry endpoint URL must use https:// (or http://127.0.0.1 for local tests).";
                return false;
            }

            Dictionary<string, object> extra = new Dictionary<string, object>();
            extra["manualTest"] = true;
            extra["uptimeMinutes"] = Math.Round((DateTime.UtcNow - _startedUtc).TotalMinutes, 1);
            RecordEvent("diag", "TEST", "Manual telemetry connectivity test", extra);

            return FlushInternal(15000, true, out detail);
        }

        public void SendTestEventAsync(Action<bool, string> onComplete)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                string detail;
                bool ok = SendTestEvent(out detail);
                if (onComplete != null)
                {
                    try { onComplete(ok, detail); }
                    catch (Exception) { }
                }
            });
        }

        public TelemetryStats GetStats()
        {
            lock (_lock)
            {
                TelemetryStats stats = new TelemetryStats();
                stats.Enabled = _options.Enabled;
                stats.Uuid = _options.Enabled ? (_options.Uuid ?? "") : "";
                stats.EndpointConfigured = IsEndpointValid(_options.EndpointUrl);
                stats.QueuedCount = _queue.Count;
                stats.SentBatches = _sentBatches;
                stats.SentEvents = _sentEvents;
                stats.FailedBatches = _failedBatches;
                stats.LastSentUtc = _lastSentUtc ?? "";
                stats.LastError = _lastError ?? "";
                return stats;
            }
        }

        public void Dispose()
        {
            bool shouldFlush = false;
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }
                _started = false;
                StopTimersLocked();
                shouldFlush = _options.Enabled && _queue.Count > 0 && IsEndpointValid(_options.EndpointUrl);
            }

            if (shouldFlush)
            {
                try
                {
                    string ignored;
                    FlushInternal(ShutdownFlushTimeoutMs, true, out ignored);
                }
                catch (Exception)
                {
                }
            }

            lock (_lock)
            {
                _disposed = true;
                StopTimersLocked();
            }
        }

        private void StartTimersLocked()
        {
            if (_flushTimer == null)
            {
                _flushTimer = new Timer(OnFlushTimerTick, null, FlushIntervalMs, FlushIntervalMs);
            }
            if (_heartbeatTimer == null)
            {
                _heartbeatTimer = new Timer(OnHeartbeatTimerTick, null, HeartbeatIntervalMs, HeartbeatIntervalMs);
            }
        }

        private void StopTimersLocked()
        {
            if (_flushTimer != null)
            {
                try { _flushTimer.Dispose(); } catch (Exception) { }
                _flushTimer = null;
            }
            if (_heartbeatTimer != null)
            {
                try { _heartbeatTimer.Dispose(); } catch (Exception) { }
                _heartbeatTimer = null;
            }
            if (_retryTimer != null)
            {
                try { _retryTimer.Dispose(); } catch (Exception) { }
                _retryTimer = null;
            }
        }

        private void OnFlushTimerTick(object state)
        {
            FlushNowAsync();
        }

        private void OnHeartbeatTimerTick(object state)
        {
            Func<TelemetryHeartbeatInfo> provider;
            bool enabled;
            lock (_lock)
            {
                if (_disposed || !_options.Enabled)
                {
                    return;
                }
                enabled = _options.Enabled;
                provider = _heartbeatProvider;
            }
            if (!enabled)
            {
                return;
            }

            TelemetryHeartbeatInfo info = null;
            if (provider != null)
            {
                try { info = provider(); }
                catch (Exception) { info = null; }
            }
            if (info == null)
            {
                info = new TelemetryHeartbeatInfo();
            }

            Dictionary<string, object> extra = new Dictionary<string, object>();
            extra["uptimeHours"] = Math.Round((DateTime.UtcNow - _startedUtc).TotalHours, 2);
            extra["ptpConnected"] = info.PtpConnected;
            extra["ptpBackend"] = info.PtpBackend ?? "";
            extra["hidppCount"] = info.HidppCount;
            extra["scrollMode"] = info.ScrollMode ?? "Ptp";
            extra["activeProfile"] = info.ActiveProfile ?? "Default";

            RecordEvent("op", "heartbeat", "Periodic telemetry heartbeat", extra);
        }

        private void ScheduleRetryLocked()
        {
            if (_disposed || !_options.Enabled || _retryTimer != null)
            {
                return;
            }
            int delaySec = _consecutiveFailures <= 1 ? 10 : (_consecutiveFailures == 2 ? 20 : 40);
            _retryTimer = new Timer(delegate
            {
                lock (_lock)
                {
                    if (_retryTimer != null)
                    {
                        try { _retryTimer.Dispose(); } catch (Exception) { }
                        _retryTimer = null;
                    }
                }
                FlushNowAsync();
            }, null, delaySec * 1000, Timeout.Infinite);
        }

        private bool FlushInternal(int timeoutMs, bool waitIfBusy, out string detail)
        {
            detail = "";
            List<Dictionary<string, object>> batch = null;
            TelemetryOptions snapOptions = null;

            int waitAttempts = waitIfBusy ? 15 : 0;
            while (true)
            {
                lock (_lock)
                {
                    if (!_options.Enabled)
                    {
                        detail = "Telemetry is disabled.";
                        return false;
                    }
                    if (!IsEndpointValid(_options.EndpointUrl))
                    {
                        detail = "Telemetry endpoint is not configured.";
                        return false;
                    }
                    if (!_flushing)
                    {
                        if (_queue.Count == 0)
                        {
                            detail = "No queued events to flush.";
                            return true;
                        }
                        _flushing = true;
                        batch = new List<Dictionary<string, object>>(_queue);
                        _queue.Clear();
                        snapOptions = _options.Clone();
                        break;
                    }
                }
                if (waitAttempts <= 0)
                {
                    detail = "Flush already in progress.";
                    return false;
                }
                waitAttempts--;
                Thread.Sleep(150);
            }

            bool bodySent = false;
            try
            {
                string jsonPayload = BuildBatchPayloadJson(snapOptions, batch);
                int statusCode;
                string errMsg;
                bool ok = PostPayload(snapOptions.EndpointUrl.Trim(), jsonPayload, timeoutMs, out statusCode, out bodySent, out errMsg);

                lock (_lock)
                {
                    if (ok)
                    {
                        _consecutiveFailures = 0;
                        _sentBatches++;
                        _sentEvents += batch.Count;
                        _lastSentUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                        _lastError = "";
                        detail = "Delivered " + batch.Count + " event(s) (HTTP " + statusCode + ").";
                        Log("Telemetry flushed " + batch.Count + " event(s), HTTP " + statusCode);
                        return true;
                    }

                    if (bodySent && statusCode == 0)
                    {
                        // Apps Script may have already appended rows before timing out on 302.
                        // Only assume delivered when no HTTP error status was returned.
                        // Do not re-queue to prevent duplicate rows.
                        _sentBatches++;
                        _sentEvents += batch.Count;
                        _lastSentUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                        _lastError = "Post-send timeout (assumed delivered): " + errMsg;
                        detail = _lastError;
                        Log("Telemetry post-send timeout (" + batch.Count + " events not re-queued): " + errMsg);
                        return false;
                    }

                    _consecutiveFailures++;
                    _failedBatches++;
                    _lastError = errMsg;
                    detail = errMsg;

                    if (_options.Enabled && !_disposed)
                    {
                        _queue.InsertRange(0, batch);
                        while (_queue.Count > MaxQueuedEvents)
                        {
                            _queue.RemoveAt(0);
                        }
                        ScheduleRetryLocked();
                    }
                    Log("Telemetry flush failed (" + batch.Count + " event(s)): " + errMsg);
                    return false;
                }
            }
            finally
            {
                lock (_lock)
                {
                    _flushing = false;
                }
            }
        }

        private string BuildBatchPayloadJson(TelemetryOptions opts, List<Dictionary<string, object>> batch)
        {
            Dictionary<string, object> envelope = new Dictionary<string, object>();
            envelope["uuid"] = GetOrCreateUuid(opts.Uuid);
            envelope["version"] = opts.AppVersion ?? "0.1.0";
            envelope["os"] = _osVersion;
            envelope["arch"] = _arch;
            envelope["channel"] = string.IsNullOrEmpty(opts.Channel) ? "stable" : opts.Channel;
            envelope["installScope"] = string.IsNullOrEmpty(opts.InstallScope) ? "per-user" : opts.InstallScope;
            envelope["events"] = batch;

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 2 * 1024 * 1024;
            return serializer.Serialize(envelope);
        }

        private static bool PostPayload(string url, string jsonBody, int timeoutMs, out int statusCode, out bool bodySent, out string error)
        {
            statusCode = 0;
            bodySent = false;
            error = "";

            try
            {
                EnsureTls12();
                byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "application/json; charset=utf-8";
                req.UserAgent = "MacMouseFix-Windows-Telemetry/1.0";
                req.AllowAutoRedirect = false; // Google Apps Script returns 302 on success
                req.Proxy = WebRequest.DefaultWebProxy;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.ContentLength = bytes.Length;

                using (Stream reqStream = req.GetRequestStream())
                {
                    reqStream.Write(bytes, 0, bytes.Length);
                    reqStream.Flush();
                }
                bodySent = true;

                try
                {
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        statusCode = (int)resp.StatusCode;
                        if (statusCode == 200 || statusCode == 201 || statusCode == 202 || statusCode == 204 || statusCode == 302)
                        {
                            return true;
                        }
                        error = "HTTP " + statusCode;
                        return false;
                    }
                }
                catch (WebException wex)
                {
                    HttpWebResponse errResp = wex.Response as HttpWebResponse;
                    if (errResp != null)
                    {
                        try
                        {
                            statusCode = (int)errResp.StatusCode;
                            if (statusCode == 302 || statusCode == 200 || statusCode == 204)
                            {
                                return true;
                            }
                            error = "HTTP " + statusCode;
                            return false;
                        }
                        finally
                        {
                            errResp.Close();
                        }
                    }
                    error = wex.Message;
                    return false;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool IsEndpointValid(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return false;
            }
            Uri uri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
            {
                return false;
            }
            if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && uri.IsLoopback)
            {
                return true;
            }
            return false;
        }

        private static string RedactTelemetryMessage(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return "";
            }
            string s = Redact(message);
            s = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
            while (s.IndexOf("  ", StringComparison.Ordinal) >= 0)
            {
                s = s.Replace("  ", " ");
            }
            if (s.Length > MaxTelemetryMessageLength)
            {
                s = s.Substring(0, MaxTelemetryMessageLength) + "...";
            }
            return s;
        }

        private static Dictionary<string, object> RedactExtraDictionary(Dictionary<string, object> extra)
        {
            Dictionary<string, object> clean = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> kv in extra)
            {
                string key = kv.Key ?? "";
                string kl = key.ToLowerInvariant();
                if (kl.IndexOf("password", StringComparison.Ordinal) >= 0
                    || kl.IndexOf("passwd", StringComparison.Ordinal) >= 0
                    || kl.IndexOf("secret", StringComparison.Ordinal) >= 0
                    || kl.IndexOf("token", StringComparison.Ordinal) >= 0
                    || kl.IndexOf("auth", StringComparison.Ordinal) >= 0
                    || kl.IndexOf("apikey", StringComparison.Ordinal) >= 0
                    || kl.IndexOf("api_key", StringComparison.Ordinal) >= 0
                    || kl.IndexOf("windowtitle", StringComparison.Ordinal) >= 0)
                {
                    clean[key] = "<redacted>";
                }
                else
                {
                    clean[key] = RedactExtraValue(kv.Value, 0);
                }
            }
            return clean;
        }

        private static object RedactExtraValue(object val, int depth)
        {
            if (val == null || depth > 4)
            {
                return null;
            }
            string s = val as string;
            if (s != null)
            {
                return RedactTelemetryMessage(s);
            }
            Dictionary<string, object> nestedDict = val as Dictionary<string, object>;
            if (nestedDict != null)
            {
                return RedactExtraDictionary(nestedDict);
            }
            IList list = val as IList;
            if (list != null)
            {
                List<object> outList = new List<object>();
                int limit = list.Count > 20 ? 20 : list.Count;
                for (int i = 0; i < limit; i++)
                {
                    outList.Add(RedactExtraValue(list[i], depth + 1));
                }
                return outList;
            }
            return val;
        }

        private static List<string> ExtractRedactedTopFrames(string stackTrace, int maxFrames)
        {
            List<string> frames = new List<string>();
            if (string.IsNullOrEmpty(stackTrace))
            {
                return frames;
            }
            string[] lines = stackTrace.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length && frames.Count < maxFrames; i++)
            {
                string line = Redact(lines[i]).Trim();
                if (line.Length == 0)
                {
                    continue;
                }
                if (line.Length > 140)
                {
                    line = line.Substring(0, 140) + "...";
                }
                frames.Add(line);
            }
            return frames;
        }

        private void PruneCrashDedupeLocked(DateTime now)
        {
            List<string> expired = new List<string>();
            foreach (KeyValuePair<string, DateTime> kv in _crashDedupe)
            {
                if ((now - kv.Value).TotalMilliseconds >= CrashDedupeWindowMs)
                {
                    expired.Add(kv.Key);
                }
            }
            for (int i = 0; i < expired.Count; i++)
            {
                _crashDedupe.Remove(expired[i]);
            }
            if (_crashDedupe.Count >= MaxCrashDedupeEntries)
            {
                _crashDedupe.Clear();
            }
        }

        private static string DetectOsVersionString()
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey cv = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", false))
                {
                    if (cv != null)
                    {
                        object prod = cv.GetValue("ProductName");
                        object build = cv.GetValue("CurrentBuildNumber");
                        object ubr = cv.GetValue("UBR");
                        string prodStr = prod != null ? prod.ToString() : "Windows";
                        string buildStr = build != null ? build.ToString() : "";
                        string ubrStr = ubr != null ? ("." + ubr.ToString()) : "";
                        if (!string.IsNullOrEmpty(buildStr))
                        {
                            return prodStr + " (Build " + buildStr + ubrStr + ")";
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            return Environment.OSVersion.VersionString;
        }

        private static void EnsureTls12()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            }
            catch (Exception)
            {
            }
        }

        private void Log(string msg)
        {
            if (_log != null)
            {
                try { _log("[Telemetry] " + msg); }
                catch (Exception) { }
            }
        }
    }
}
