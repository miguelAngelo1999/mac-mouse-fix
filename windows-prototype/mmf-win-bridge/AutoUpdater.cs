using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MmfWinBridge
{
    public enum UpdateChannel
    {
        Stable = 0,
        Beta = 1
    }

    public enum UpdateStateKind
    {
        Idle = 0,
        Checking = 1,
        Available = 2,
        UpToDate = 3,
        Downloading = 4,
        Verifying = 5,
        ReadyToInstall = 6,
        Installing = 7,
        Error = 8
    }

    public sealed class UpdateInfo
    {
        public string Version;
        public UpdateChannel Channel;
        public string DownloadUrl;
        public string Sha256;
        public long SizeBytes;
        public string ReleaseNotes;
        public string PublishedAt;

        public UpdateInfo()
        {
            Version = "";
            Channel = UpdateChannel.Stable;
            DownloadUrl = "";
            Sha256 = "";
            SizeBytes = 0;
            ReleaseNotes = "";
            PublishedAt = "";
        }

        public UpdateInfo Clone()
        {
            UpdateInfo copy = new UpdateInfo();
            copy.Version = this.Version;
            copy.Channel = this.Channel;
            copy.DownloadUrl = this.DownloadUrl;
            copy.Sha256 = this.Sha256;
            copy.SizeBytes = this.SizeBytes;
            copy.ReleaseNotes = this.ReleaseNotes;
            copy.PublishedAt = this.PublishedAt;
            return copy;
        }

        public Dictionary<string, object> ToDictionary()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["version"] = this.Version ?? "";
            d["channel"] = this.Channel == UpdateChannel.Beta ? "beta" : "stable";
            d["downloadUrl"] = this.DownloadUrl ?? "";
            d["sha256"] = this.Sha256 ?? "";
            d["sizeBytes"] = this.SizeBytes;
            d["releaseNotes"] = this.ReleaseNotes ?? "";
            d["publishedAt"] = this.PublishedAt ?? "";
            return d;
        }
    }

    public sealed class UpdateStatusSnapshot
    {
        public UpdateStateKind State;
        public string CurrentVersion;
        public UpdateInfo Available;
        public double DownloadProgress;
        public string Message;
        public string LastCheckedUtc;
        public UpdateChannel Channel;
        public bool AutoCheckEnabled;
        public string DownloadedInstallerPath;
        public bool FeedConfigured;

        public UpdateStatusSnapshot()
        {
            State = UpdateStateKind.Idle;
            CurrentVersion = "0.1.0";
            Available = null;
            DownloadProgress = 0.0;
            Message = "";
            LastCheckedUtc = "";
            Channel = UpdateChannel.Stable;
            AutoCheckEnabled = true;
            DownloadedInstallerPath = "";
            FeedConfigured = false;
        }

        public UpdateStatusSnapshot Clone()
        {
            UpdateStatusSnapshot copy = new UpdateStatusSnapshot();
            copy.State = this.State;
            copy.CurrentVersion = this.CurrentVersion;
            copy.Available = this.Available != null ? this.Available.Clone() : null;
            copy.DownloadProgress = this.DownloadProgress;
            copy.Message = this.Message;
            copy.LastCheckedUtc = this.LastCheckedUtc;
            copy.Channel = this.Channel;
            copy.AutoCheckEnabled = this.AutoCheckEnabled;
            copy.DownloadedInstallerPath = this.DownloadedInstallerPath;
            copy.FeedConfigured = this.FeedConfigured;
            return copy;
        }

        public Dictionary<string, object> ToDictionary()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["state"] = this.State.ToString();
            d["stateCode"] = (int)this.State;
            d["currentVersion"] = this.CurrentVersion ?? "0.1.0";
            d["available"] = this.Available != null ? this.Available.ToDictionary() : null;
            d["downloadProgress"] = this.DownloadProgress;
            d["message"] = this.Message ?? "";
            d["lastCheckedUtc"] = this.LastCheckedUtc ?? "";
            d["channel"] = this.Channel == UpdateChannel.Beta ? "beta" : "stable";
            d["autoCheckEnabled"] = this.AutoCheckEnabled;
            d["downloadedInstallerPath"] = this.DownloadedInstallerPath ?? "";
            d["feedConfigured"] = this.FeedConfigured;
            return d;
        }
    }

    public sealed class UpdaterOptions
    {
        public UpdateChannel Channel;
        public bool AutoCheck;
        public string StableFeedUrl;
        public string BetaFeedUrl;
        public string CustomFeedUrl;
        public string InstallDir;
        public bool IsAllUsers;
        public long MinInstallerBytes;

        public UpdaterOptions()
        {
            Channel = UpdateChannel.Stable;
            AutoCheck = true;
            StableFeedUrl = "";
            BetaFeedUrl = "";
            CustomFeedUrl = "";
            InstallDir = AppDomain.CurrentDomain.BaseDirectory ?? "";
            IsAllUsers = string.Equals(DriverSetupHelper.DetectInstallScope(InstallDir), "all-users", StringComparison.OrdinalIgnoreCase);
            MinInstallerBytes = 0; // 0 = auto (1 MiB remote, 16 bytes loopback)
        }

        public UpdaterOptions Clone()
        {
            UpdaterOptions copy = new UpdaterOptions();
            copy.Channel = this.Channel;
            copy.AutoCheck = this.AutoCheck;
            copy.StableFeedUrl = this.StableFeedUrl;
            copy.BetaFeedUrl = this.BetaFeedUrl;
            copy.CustomFeedUrl = this.CustomFeedUrl;
            copy.InstallDir = this.InstallDir;
            copy.IsAllUsers = this.IsAllUsers;
            copy.MinInstallerBytes = this.MinInstallerBytes;
            return copy;
        }
    }

    /// <summary>
    /// Lux-grade dual-channel auto-updater for Mac Mouse Fix on Windows.
    /// Supports Stable + Beta JSON appcast feeds, streaming SHA-256 verification
    /// with single cache-busting retry, and detached VBS + BAT silent Inno Setup
    /// installation with scope detection (/ALLUSERS vs /CURRENTUSER).
    /// Pure C# 5.0 / .NET Framework 4.8.
    /// </summary>
    public sealed class AutoUpdater : IDisposable
    {
        public const string DefaultStableFeedUrl = "";
        public const string DefaultBetaFeedUrl = "";
        public const int CheckIntervalMs = 2 * 60 * 60 * 1000;
        public const int InitialCheckDelayMs = 15 * 1000;
        public const long RemoteMinInstallerBytes = 1024L * 1024L;
        public const long LoopbackMinInstallerBytes = 16L;
        public const long MaxInstallerBytes = 256L * 1024L * 1024L;
        public const int MaxFeedBytes = 2 * 1024 * 1024;
        public const int MaxRedirects = 5;
        private const int FeedTimeoutMs = 20000;
        private const int DownloadReadTimeoutMs = 60000;

        private readonly object _lock = new object();
        private readonly string _currentVersion;
        private readonly Func<UpdaterOptions> _getOptions;
        private readonly Action<string> _log;
        private readonly Action<UpdateStatusSnapshot> _onStatusChanged;
        private readonly bool _isArm64;

        private UpdaterOptions _staticOptions;
        private UpdateStatusSnapshot _snapshot;
        private Timer _periodicTimer;
        private HttpWebRequest _activeRequest;
        private volatile bool _cancelDownload;
        private bool _checkInFlight;
        private bool _downloadInFlight;
        private bool _started;
        private bool _disposed;

        public AutoUpdater(
            string currentVersion,
            UpdaterOptions options,
            Action<string> log,
            Action<UpdateStatusSnapshot> onStatusChanged)
            : this(currentVersion, (Func<UpdaterOptions>)null, log, onStatusChanged)
        {
            _staticOptions = options != null ? options.Clone() : new UpdaterOptions();
            SyncSnapshotWithOptions();
        }

        public AutoUpdater(
            string currentVersion,
            Func<UpdaterOptions> getOptions,
            Action<string> log,
            Action<UpdateStatusSnapshot> onStatusChanged)
        {
            _currentVersion = string.IsNullOrEmpty(currentVersion) ? "0.1.0" : currentVersion.Trim();
            _getOptions = getOptions;
            _log = log;
            _onStatusChanged = onStatusChanged;
            _isArm64 = DriverSetupHelper.DetectIsArm64Host();
            _staticOptions = new UpdaterOptions();
            _snapshot = new UpdateStatusSnapshot();
            _snapshot.CurrentVersion = _currentVersion;

            EnsureTls12();
            SyncSnapshotWithOptions();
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
                UpdaterOptions opts = ResolveOptionsLocked();
                if (opts.AutoCheck)
                {
                    _periodicTimer = new Timer(OnPeriodicTimerTick, null, InitialCheckDelayMs, CheckIntervalMs);
                }
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                _started = false;
                if (_periodicTimer != null)
                {
                    try { _periodicTimer.Dispose(); } catch (Exception) { }
                    _periodicTimer = null;
                }
            }
        }

        public void UpdateOptions(UpdaterOptions options)
        {
            if (options == null)
            {
                return;
            }
            UpdateStatusSnapshot emitSnap = null;
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }
                _staticOptions = options.Clone();
                _snapshot.Channel = _staticOptions.Channel;
                _snapshot.AutoCheckEnabled = _staticOptions.AutoCheck;
                _snapshot.FeedConfigured = HasConfiguredFeed(_staticOptions);

                if (_started)
                {
                    if (_staticOptions.AutoCheck && _periodicTimer == null)
                    {
                        _periodicTimer = new Timer(OnPeriodicTimerTick, null, CheckIntervalMs, CheckIntervalMs);
                    }
                    else if (!_staticOptions.AutoCheck && _periodicTimer != null)
                    {
                        try { _periodicTimer.Dispose(); } catch (Exception) { }
                        _periodicTimer = null;
                    }
                }
                emitSnap = _snapshot.Clone();
            }
            NotifyStatusChanged(emitSnap);
        }

        public UpdateStatusSnapshot GetSnapshot()
        {
            lock (_lock)
            {
                UpdaterOptions opts = ResolveOptionsLocked();
                _snapshot.Channel = opts.Channel;
                _snapshot.AutoCheckEnabled = opts.AutoCheck;
                _snapshot.FeedConfigured = HasConfiguredFeed(opts);
                return _snapshot.Clone();
            }
        }

        public void CheckForUpdatesAsync(bool userInitiated)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                CheckForUpdates(userInitiated);
            });
        }

        public UpdateStatusSnapshot CheckForUpdates(bool userInitiated)
        {
            UpdaterOptions opts;
            lock (_lock)
            {
                if (_disposed)
                {
                    return _snapshot.Clone();
                }
                opts = ResolveOptionsLocked();
                if (_checkInFlight || _downloadInFlight)
                {
                    return _snapshot.Clone();
                }
                _checkInFlight = true;
                _snapshot.State = UpdateStateKind.Checking;
                _snapshot.Channel = opts.Channel;
                _snapshot.AutoCheckEnabled = opts.AutoCheck;
                _snapshot.FeedConfigured = HasConfiguredFeed(opts);
                _snapshot.Message = "Checking for updates...";
                _snapshot.DownloadProgress = 0.0;
            }
            NotifyStatusChanged(GetSnapshot());

            try
            {
                string stableUrl = ResolveStableFeedUrl(opts);
                string betaUrl = ResolveBetaFeedUrl(opts);
                string customUrl = opts.CustomFeedUrl != null ? opts.CustomFeedUrl.Trim() : "";

                if (string.IsNullOrEmpty(customUrl) && string.IsNullOrEmpty(stableUrl) && string.IsNullOrEmpty(betaUrl))
                {
                    return FinishCheck(UpdateStateKind.Idle, null,
                        userInitiated ? "Update feed URL is not configured." : "",
                        opts);
                }

                UpdateInfo stableInfo = null;
                UpdateInfo betaInfo = null;
                string firstError = null;

                if (!string.IsNullOrEmpty(customUrl))
                {
                    string err;
                    UpdateInfo customInfo = FetchAndParseFeed(customUrl, opts.Channel, out err);
                    if (customInfo != null)
                    {
                        if (opts.Channel == UpdateChannel.Beta)
                        {
                            betaInfo = customInfo;
                        }
                        else
                        {
                            stableInfo = customInfo;
                        }
                    }
                    else
                    {
                        firstError = err;
                    }
                }
                else if (opts.Channel == UpdateChannel.Beta)
                {
                    string errStable = null;
                    string errBeta = null;
                    if (!string.IsNullOrEmpty(stableUrl))
                    {
                        stableInfo = FetchAndParseFeed(stableUrl, UpdateChannel.Stable, out errStable);
                    }
                    if (!string.IsNullOrEmpty(betaUrl))
                    {
                        betaInfo = FetchAndParseFeed(betaUrl, UpdateChannel.Beta, out errBeta);
                    }
                    if (stableInfo == null && betaInfo == null)
                    {
                        firstError = !string.IsNullOrEmpty(errBeta) ? errBeta : errStable;
                    }
                }
                else
                {
                    if (string.IsNullOrEmpty(stableUrl))
                    {
                        return FinishCheck(UpdateStateKind.Idle, null,
                            userInitiated ? "Stable update feed URL is not configured." : "",
                            opts);
                    }
                    string errStable;
                    stableInfo = FetchAndParseFeed(stableUrl, UpdateChannel.Stable, out errStable);
                    if (stableInfo == null)
                    {
                        firstError = errStable;
                    }
                }

                UpdateInfo best = PickNewestUpdate(stableInfo, betaInfo);
                if (best == null)
                {
                    string errMsg = string.IsNullOrEmpty(firstError) ? "Unable to fetch update manifest." : firstError;
                    Log("Check failed: " + errMsg);
                    return FinishCheck(UpdateStateKind.Error, null, errMsg, opts);
                }

                if (CompareVersions(best.Version, _currentVersion) > 0)
                {
                    Log("Update available: " + _currentVersion + " -> " + best.Version + " (" + best.Channel + ")");
                    return FinishCheck(UpdateStateKind.Available, best,
                        "Update " + best.Version + " is available.",
                        opts);
                }

                Log("Up to date (current=" + _currentVersion + ", feed=" + best.Version + ")");
                return FinishCheck(UpdateStateKind.UpToDate, null,
                    "Mac Mouse Fix " + _currentVersion + " is up to date.",
                    opts);
            }
            catch (Exception ex)
            {
                Log("Check exception: " + ex.Message);
                return FinishCheck(UpdateStateKind.Error, null, "Update check failed: " + ex.Message, opts);
            }
            finally
            {
                lock (_lock)
                {
                    _checkInFlight = false;
                }
            }
        }

        public void DownloadAndVerifyAsync(UpdateInfo info)
        {
            DownloadAndVerifyAsync(info, null);
        }

        public void DownloadAndVerifyAsync(UpdateInfo info, Action<bool, string, string> onComplete)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                string installerPath;
                string error;
                bool ok = DownloadAndVerify(info, out installerPath, out error);
                if (onComplete != null)
                {
                    try { onComplete(ok, installerPath, error); }
                    catch (Exception) { }
                }
            });
        }

        public bool DownloadAndVerify(UpdateInfo info, out string installerPath, out string error)
        {
            installerPath = "";
            error = "";

            if (info == null || string.IsNullOrEmpty(info.DownloadUrl))
            {
                error = "No update download URL provided.";
                SetErrorState(error);
                return false;
            }
            if (!IsAllowedUpdateUrl(info.DownloadUrl))
            {
                error = "Update download URL must use https:// (or http://127.0.0.1 for local tests).";
                SetErrorState(error);
                return false;
            }
            string expectedSha = NormalizeSha256(info.Sha256);
            if (expectedSha.Length != 64)
            {
                error = "Update manifest is missing a valid 64-character SHA-256 checksum.";
                SetErrorState(error);
                return false;
            }

            UpdaterOptions opts;
            lock (_lock)
            {
                if (_disposed)
                {
                    error = "AutoUpdater is disposed.";
                    return false;
                }
                if (_checkInFlight)
                {
                    error = "An update check is currently in progress.";
                    return false;
                }
                if (_downloadInFlight)
                {
                    error = "A download is already in progress.";
                    return false;
                }
                _downloadInFlight = true;
                _cancelDownload = false;
                opts = ResolveOptionsLocked();
                _snapshot.State = UpdateStateKind.Downloading;
                _snapshot.Available = info.Clone();
                _snapshot.DownloadProgress = 0.0;
                _snapshot.DownloadedInstallerPath = "";
                _snapshot.Message = "Downloading Mac Mouse Fix " + info.Version + "...";
            }
            NotifyStatusChanged(GetSnapshot());

            string updateDir = Path.Combine(Path.GetTempPath(), "MacMouseFixUpdate");
            string targetFile = Path.Combine(updateDir, "MacMouseFix-Setup.exe");

            try
            {
                if (!Directory.Exists(updateDir))
                {
                    Directory.CreateDirectory(updateDir);
                }

                long minBytes = ResolveMinInstallerBytes(info.DownloadUrl, opts.MinInstallerBytes);

                string actualSha;
                string dlError;
                bool ok = StreamDownloadAndHash(info.DownloadUrl, targetFile, info.SizeBytes, minBytes, out actualSha, out dlError);
                if (!ok)
                {
                    TryDeleteFile(targetFile);
                    if (_cancelDownload)
                    {
                        error = "Download cancelled.";
                        SetCancelledState(info);
                    }
                    else
                    {
                        error = dlError;
                        SetErrorState(error);
                    }
                    return false;
                }

                UpdateStateProgress(UpdateStateKind.Verifying, 1.0, "Verifying SHA-256 integrity...");

                if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    Log("SHA-256 mismatch on initial download (got=" + actualSha + ", expected=" + expectedSha + "); retrying once with cache-buster...");
                    TryDeleteFile(targetFile);

                    string retryUrl = AppendCacheBuster(info.DownloadUrl);
                    UpdateStateProgress(UpdateStateKind.Downloading, 0.0, "Checksum mismatch; retrying download...");

                    string retrySha;
                    string retryErr;
                    bool retryOk = StreamDownloadAndHash(retryUrl, targetFile, info.SizeBytes, minBytes, out retrySha, out retryErr);
                    if (!retryOk)
                    {
                        TryDeleteFile(targetFile);
                        if (_cancelDownload)
                        {
                            error = "Download cancelled.";
                            SetCancelledState(info);
                        }
                        else
                        {
                            error = "Cache-busting retry failed: " + retryErr;
                            SetErrorState(error);
                        }
                        return false;
                    }

                    UpdateStateProgress(UpdateStateKind.Verifying, 1.0, "Verifying retried download...");
                    if (!string.Equals(retrySha, expectedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteFile(targetFile);
                        error = "SHA-256 verification failed after retry (expected " + expectedSha + ", got " + retrySha + ").";
                        Log(error);
                        SetErrorState(error);
                        return false;
                    }
                }

                UpdateStatusSnapshot readySnap;
                bool disposedBeforeReady = false;
                lock (_lock)
                {
                    if (_disposed)
                    {
                        disposedBeforeReady = true;
                        readySnap = null;
                    }
                    else
                    {
                        _snapshot.State = UpdateStateKind.ReadyToInstall;
                        _snapshot.Available = info.Clone();
                        _snapshot.DownloadProgress = 1.0;
                        _snapshot.DownloadedInstallerPath = targetFile;
                        _snapshot.Message = "Update " + info.Version + " verified and ready to install.";
                        readySnap = _snapshot.Clone();
                    }
                }
                if (disposedBeforeReady)
                {
                    TryDeleteFile(targetFile);
                    error = "Updater disposed.";
                    return false;
                }
                installerPath = targetFile;
                NotifyStatusChanged(readySnap);
                Log("Download verified: " + targetFile + " (sha256=" + expectedSha + ")");
                return true;
            }
            catch (Exception ex)
            {
                TryDeleteFile(targetFile);
                error = "Download failed: " + ex.Message;
                SetErrorState(error);
                return false;
            }
            finally
            {
                lock (_lock)
                {
                    _activeRequest = null;
                    _downloadInFlight = false;
                }
            }
        }

        public void CancelDownload()
        {
            _cancelDownload = true;
            HttpWebRequest req;
            lock (_lock)
            {
                req = _activeRequest;
            }
            if (req != null)
            {
                try { req.Abort(); }
                catch (Exception) { }
            }
        }

        public bool LaunchSilentInstallAndExit(string installerPath, bool isAllUsers, string installDir, Action requestAppExit)
        {
            string ignored;
            return LaunchSilentInstallAndExit(installerPath, isAllUsers, installDir, requestAppExit, out ignored);
        }

        public bool LaunchSilentInstallAndExit(string installerPath, bool isAllUsers, string installDir, Action requestAppExit, out string error)
        {
            error = "";
            if (string.IsNullOrEmpty(installerPath) || !File.Exists(installerPath))
            {
                error = "Verified installer file was not found: " + (installerPath ?? "");
                SetErrorState(error);
                return false;
            }

            string resolvedDir = string.IsNullOrEmpty(installDir)
                ? (AppDomain.CurrentDomain.BaseDirectory ?? "")
                : installDir;
            resolvedDir = resolvedDir.TrimEnd('\\', '/');

            string workDir = Path.GetDirectoryName(installerPath);
            if (string.IsNullOrEmpty(workDir))
            {
                workDir = Path.Combine(Path.GetTempPath(), "MacMouseFixUpdate");
            }

            string batPath = Path.Combine(workDir, "mmf_updater.bat");
            string vbsPath = Path.Combine(workDir, "mmf_updater.vbs");

            if (ContainsIllegalScriptPathChar(installerPath)
                || ContainsIllegalScriptPathChar(resolvedDir)
                || ContainsIllegalScriptPathChar(batPath)
                || ContainsIllegalScriptPathChar(vbsPath))
            {
                error = "Updater path contains illegal characters (CR, LF, NUL, or quote).";
                SetErrorState(error);
                return false;
            }

            try
            {
                UpdateStateProgress(UpdateStateKind.Installing, 1.0, "Launching silent installer...");

                string batContent = BuildUpdaterBatchScript(installerPath, isAllUsers, resolvedDir);
                string vbsContent = BuildUpdaterVbsScript(batPath);

                File.WriteAllText(batPath, batContent, new UTF8Encoding(false));
                File.WriteAllText(vbsPath, vbsContent, Encoding.Unicode);

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "wscript.exe";
                psi.Arguments = "\"" + vbsPath + "\"";
                psi.WorkingDirectory = workDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;

                Process proc = Process.Start(psi);
                if (proc == null)
                {
                    error = "Failed to launch detached wscript.exe updater shim.";
                    SetErrorState(error);
                    return false;
                }

                Log("Detached updater launched via " + vbsPath + "; requesting app exit.");
                Thread.Sleep(350);

                if (requestAppExit != null)
                {
                    try { requestAppExit(); }
                    catch (Exception) { }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to launch installer: " + ex.Message;
                SetErrorState(error);
                return false;
            }
        }

        public static string ResolveScopeFlag(string installDir, bool isAllUsersFallback)
        {
            string scope = DriverSetupHelper.DetectInstallScope(installDir);
            if (string.Equals(scope, "all-users", StringComparison.OrdinalIgnoreCase))
            {
                return "/ALLUSERS";
            }
            if (!string.IsNullOrEmpty(installDir))
            {
                string lower = installDir.Replace('/', '\\').ToLowerInvariant();
                if (lower.IndexOf(@"\appdata\local\", StringComparison.Ordinal) >= 0
                    || lower.EndsWith(@"\appdata\local", StringComparison.Ordinal))
                {
                    return "/CURRENTUSER";
                }
            }
            return isAllUsersFallback ? "/ALLUSERS" : "/CURRENTUSER";
        }

        public static string BuildUpdaterBatchScript(string installerPath, bool isAllUsers, string installDir)
        {
            string cleanInstaller = ValidateBatchScriptPath(installerPath, "installerPath");
            string cleanDir = ValidateBatchScriptPath(installDir, "installDir");
            if (cleanDir.Length > 3)
            {
                cleanDir = cleanDir.TrimEnd('\\');
            }
            string bridgeExe = cleanDir.EndsWith("\\", StringComparison.Ordinal)
                ? (cleanDir + "MmfWinBridge.exe")
                : (cleanDir + "\\MmfWinBridge.exe");

            string scopeFlag = ResolveScopeFlag(cleanDir, isAllUsers);
            bool needElevation = isAllUsers || string.Equals(scopeFlag, "/ALLUSERS", StringComparison.OrdinalIgnoreCase);
            string verbClause = needElevation ? "-Verb RunAs " : "";

            string escapedInstaller = EscapeBatchSetValue(cleanInstaller);
            string escapedDir = EscapeBatchSetValue(cleanDir);
            string escapedBridgeExe = EscapeBatchSetValue(bridgeExe);

            StringBuilder sb = new StringBuilder();
            sb.Append("@echo off\r\n");
            sb.Append("setlocal EnableExtensions DisableDelayedExpansion\r\n");
            sb.Append("chcp 65001 >nul\r\n");
            sb.Append("set \"MMF_LOG=%TEMP%\\mmf_updater.log\"\r\n");
            sb.Append("set \"MMF_INSTALLER=" + escapedInstaller + "\"\r\n");
            sb.Append("set \"MMF_INSTALL_DIR=" + escapedDir + "\"\r\n");
            sb.Append("set \"MMF_BRIDGE_EXE=" + escapedBridgeExe + "\"\r\n");
            sb.Append("set \"MMF_SCOPE=" + scopeFlag + "\"\r\n");
            sb.Append("echo Mac Mouse Fix updater started at %date% %time% > \"%MMF_LOG%\"\r\n");
            sb.Append("\r\n");
            sb.Append("if not exist \"%MMF_INSTALLER%\" goto missing_installer\r\n");
            sb.Append("goto wait_init\r\n");
            sb.Append("\r\n");
            sb.Append(":missing_installer\r\n");
            sb.Append("echo ERROR: installer missing: \"%MMF_INSTALLER%\" >> \"%MMF_LOG%\"\r\n");
            sb.Append("exit /b 1\r\n");
            sb.Append("\r\n");
            sb.Append(":wait_init\r\n");
            sb.Append(":: Request graceful shutdown via --quit so usbip2_ude runs IOCTL_PLUGOUT_HARDWARE\r\n");
            sb.Append("if exist \"%MMF_BRIDGE_EXE%\" \"%MMF_BRIDGE_EXE%\" --quit >nul 2>&1\r\n");
            sb.Append(":: Wait up to 8 seconds for MmfWinBridge.exe to exit gracefully\r\n");
            sb.Append("set /a _wait=0\r\n");
            sb.Append(":wait_exit\r\n");
            sb.Append("tasklist /FI \"IMAGENAME eq MmfWinBridge.exe\" 2>nul | find /i \"MmfWinBridge.exe\" >nul\r\n");
            sb.Append("if errorlevel 1 goto procs_stopped\r\n");
            sb.Append("ping 127.0.0.1 -n 2 >nul\r\n");
            sb.Append("set /a _wait+=1\r\n");
            sb.Append("if %_wait% LSS 8 goto wait_exit\r\n");
            sb.Append("\r\n");
            sb.Append(":: Force-stop any remaining MmfWinBridge.exe instances\r\n");
            sb.Append("taskkill /F /IM MmfWinBridge.exe /T >nul 2>&1\r\n");
            sb.Append("powershell -NoProfile -NonInteractive -WindowStyle Hidden -Command \"Stop-Process -Name MmfWinBridge -Force -ErrorAction SilentlyContinue\" >nul 2>&1\r\n");
            sb.Append("ping 127.0.0.1 -n 2 >nul\r\n");
            sb.Append("\r\n");
            sb.Append(":procs_stopped\r\n");
            sb.Append("echo MmfWinBridge.exe stopped >> \"%MMF_LOG%\"\r\n");
            sb.Append("\r\n");
            sb.Append(":: Rename locked MmfWinBridge.exe out of the way if OS still holds handle\r\n");
            sb.Append("if not exist \"%MMF_BRIDGE_EXE%\" goto run_setup\r\n");
            sb.Append("del /f /q \"%MMF_BRIDGE_EXE%.old\" >nul 2>&1\r\n");
            sb.Append("ren \"%MMF_BRIDGE_EXE%\" \"MmfWinBridge.exe.old\" >nul 2>&1\r\n");
            sb.Append("\r\n");
            sb.Append(":run_setup\r\n");
            sb.Append(":: Run Inno Setup silently with preserved install scope and directory\r\n");
            sb.Append("echo Running setup \"%MMF_INSTALLER%\" \"%MMF_SCOPE%\" >> \"%MMF_LOG%\"\r\n");
            sb.Append("powershell -NoProfile -NonInteractive -WindowStyle Hidden -Command ");
            sb.Append("\"try { $d = $env:MMF_INSTALL_DIR; if ($d.EndsWith('\\')) { $d += '\\' }; $p = Start-Process -FilePath $env:MMF_INSTALLER ");
            sb.Append("-ArgumentList $env:MMF_SCOPE,'/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','--no-launch',('/DIR=' + [char]34 + $d + [char]34),('/LOG=' + [char]34 + $env:TEMP + '\\mmf_setup.log' + [char]34) ");
            sb.Append(verbClause + "-Wait -PassThru; if ($p -and $null -ne $p.ExitCode) { exit $p.ExitCode } else { exit 1 } } catch { exit 1 }\"\r\n");
            sb.Append("set \"SETUP_EXIT=%ERRORLEVEL%\"\r\n");
            sb.Append("echo Setup exited with code %SETUP_EXIT% >> \"%MMF_LOG%\"\r\n");
            sb.Append("\r\n");
            sb.Append("if NOT \"%SETUP_EXIT%\"==\"0\" goto setup_failed\r\n");
            sb.Append("if not exist \"%MMF_BRIDGE_EXE%\" goto setup_failed\r\n");
            sb.Append("\r\n");
            sb.Append(":: Clean up .old binary leftovers only after confirmed setup success\r\n");
            sb.Append("if exist \"%MMF_BRIDGE_EXE%.old\" del /f /q \"%MMF_BRIDGE_EXE%.old\" >nul 2>&1\r\n");
            sb.Append("for /L %%I in (1,1,10) do if exist \"%MMF_BRIDGE_EXE%.old_%%I\" del /f /q \"%MMF_BRIDGE_EXE%.old_%%I\" >nul 2>&1\r\n");
            sb.Append("goto relaunch\r\n");
            sb.Append("\r\n");
            sb.Append(":setup_failed\r\n");
            sb.Append("echo WARNING: Setup failed with exit code %SETUP_EXIT%; checking backup >> \"%MMF_LOG%\"\r\n");
            sb.Append("if exist \"%MMF_BRIDGE_EXE%\" goto relaunch\r\n");
            sb.Append("if not exist \"%MMF_BRIDGE_EXE%.old\" goto relaunch\r\n");
            sb.Append("echo Restoring previous MmfWinBridge.exe from backup >> \"%MMF_LOG%\"\r\n");
            sb.Append("move /Y \"%MMF_BRIDGE_EXE%.old\" \"%MMF_BRIDGE_EXE%\" >nul 2>&1\r\n");
            sb.Append("\r\n");
            sb.Append(":relaunch\r\n");
            sb.Append(":: Relaunch MmfWinBridge.exe in user session\r\n");
            sb.Append("if not exist \"%MMF_BRIDGE_EXE%\" goto cleanup_self\r\n");
            sb.Append("echo Relaunching MmfWinBridge.exe --run >> \"%MMF_LOG%\"\r\n");
            sb.Append("start \"\" \"%MMF_BRIDGE_EXE%\" --run\r\n");
            sb.Append("\r\n");
            sb.Append(":cleanup_self\r\n");
            sb.Append(":: Self-clean VBS shim and batch script\r\n");
            sb.Append("del /f /q \"%~dp0mmf_updater.vbs\" >nul 2>&1\r\n");
            sb.Append("del /f /q \"%~f0\" >nul 2>&1\r\n");
            sb.Append("endlocal\r\n");
            return sb.ToString();
        }

        public static string BuildUpdaterVbsScript(string batchPath)
        {
            if (string.IsNullOrEmpty(batchPath))
            {
                throw new ArgumentException("Batch script path cannot be empty.", "batchPath");
            }
            for (int i = 0; i < batchPath.Length; i++)
            {
                char c = batchPath[i];
                if (c == '\r' || c == '\n' || c == '\0')
                {
                    throw new ArgumentException("Batch script path contains an illegal control character.", "batchPath");
                }
            }
            string escaped = batchPath.Replace("\"", "\"\"");
            return "Set s = CreateObject(\"WScript.Shell\")\r\n"
                + "s.Run \"cmd /S /C \"\"\"\"" + escaped + "\"\"\"\"\", 0, False\r\n";
        }

        public static int CompareVersions(string a, string b)
        {
            ParsedVersion va = ParseVersion(a);
            ParsedVersion vb = ParseVersion(b);

            int maxCore = va.CoreParts.Length > vb.CoreParts.Length ? va.CoreParts.Length : vb.CoreParts.Length;
            for (int i = 0; i < maxCore; i++)
            {
                int pa = i < va.CoreParts.Length ? va.CoreParts[i] : 0;
                int pb = i < vb.CoreParts.Length ? vb.CoreParts[i] : 0;
                if (pa != pb)
                {
                    return pa < pb ? -1 : 1;
                }
            }

            bool aHasPre = !string.IsNullOrEmpty(va.PreRelease);
            bool bHasPre = !string.IsNullOrEmpty(vb.PreRelease);
            if (!aHasPre && !bHasPre)
            {
                return 0;
            }
            // Per SemVer 2.0.0: release (1.2.0) > pre-release (1.2.0-beta.1).
            if (!aHasPre && bHasPre)
            {
                return 1;
            }
            if (aHasPre && !bHasPre)
            {
                return -1;
            }

            string[] aPre = va.PreRelease.Split('.');
            string[] bPre = vb.PreRelease.Split('.');
            int minPre = aPre.Length < bPre.Length ? aPre.Length : bPre.Length;
            for (int i = 0; i < minPre; i++)
            {
                int numA;
                int numB;
                bool isNumA = int.TryParse(aPre[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out numA);
                bool isNumB = int.TryParse(bPre[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out numB);
                if (isNumA && isNumB)
                {
                    if (numA != numB)
                    {
                        return numA < numB ? -1 : 1;
                    }
                }
                else if (isNumA != isNumB)
                {
                    return isNumA ? -1 : 1;
                }
                else
                {
                    int cmp = string.Compare(aPre[i], bPre[i], StringComparison.OrdinalIgnoreCase);
                    if (cmp != 0)
                    {
                        return cmp < 0 ? -1 : 1;
                    }
                }
            }
            if (aPre.Length != bPre.Length)
            {
                return aPre.Length < bPre.Length ? -1 : 1;
            }
            return 0;
        }

        public static UpdateInfo PickNewestUpdate(UpdateInfo stable, UpdateInfo beta)
        {
            if (stable == null)
            {
                return beta;
            }
            if (beta == null)
            {
                return stable;
            }
            int cmp = CompareVersions(beta.Version, stable.Version);
            if (cmp > 0)
            {
                return beta;
            }
            // Strictly newest wins; on equal version prefer Stable over Beta (matches Lux).
            return stable;
        }

        public static UpdateInfo ParseAppcastJson(string json, UpdateChannel fallbackChannel)
        {
            return ParseAppcastJson(json, fallbackChannel, DriverSetupHelper.DetectIsArm64Host());
        }

        public static UpdateInfo ParseAppcastJson(string json, UpdateChannel fallbackChannel, bool isArm64)
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            Dictionary<string, object> root = serializer.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null)
            {
                return null;
            }

            string topVersion = ReadString(root, "version");
            string releaseNotes = ReadString(root, "releaseNotes");
            if (string.IsNullOrEmpty(releaseNotes))
            {
                releaseNotes = ReadString(root, "notes");
            }
            string publishedAt = ReadString(root, "publishedAt");
            string channelStr = ReadString(root, "channel");
            UpdateChannel channel = fallbackChannel;
            if (string.Equals(channelStr, "beta", StringComparison.OrdinalIgnoreCase))
            {
                channel = UpdateChannel.Beta;
            }
            else if (string.Equals(channelStr, "stable", StringComparison.OrdinalIgnoreCase))
            {
                channel = UpdateChannel.Stable;
            }

            Dictionary<string, object> win = ReadDictionary(root, "windows");
            if (win == null)
            {
                return null;
            }

            string winVersion = ReadString(win, "version");
            string resolvedVersion = !string.IsNullOrEmpty(winVersion) ? winVersion : topVersion;
            if (string.IsNullOrEmpty(resolvedVersion))
            {
                return null;
            }

            string url = ReadString(win, "url");
            string sha256 = ReadString(win, "sha256");
            long size = ReadLong(win, "size");

            if (isArm64)
            {
                string arm64Url = ReadString(win, "arm64Url");
                string arm64Sha = ReadString(win, "arm64Sha256");
                long arm64Size = ReadLong(win, "arm64Size");
                if (!string.IsNullOrEmpty(arm64Url))
                {
                    url = arm64Url;
                    if (!string.IsNullOrEmpty(arm64Sha))
                    {
                        sha256 = arm64Sha;
                    }
                    if (arm64Size > 0)
                    {
                        size = arm64Size;
                    }
                }
            }

            if (string.IsNullOrEmpty(url))
            {
                return null;
            }

            UpdateInfo info = new UpdateInfo();
            info.Version = resolvedVersion.Trim();
            info.Channel = channel;
            info.DownloadUrl = url.Trim();
            info.Sha256 = NormalizeSha256(sha256);
            info.SizeBytes = size;
            info.ReleaseNotes = releaseNotes ?? "";
            info.PublishedAt = publishedAt ?? "";
            return info;
        }

        public static bool IsLoopbackUrl(string url)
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
            return uri.IsLoopback;
        }

        public void Dispose()
        {
            CancelDownload();
            lock (_lock)
            {
                _disposed = true;
                _started = false;
                if (_periodicTimer != null)
                {
                    try { _periodicTimer.Dispose(); } catch (Exception) { }
                    _periodicTimer = null;
                }
            }
        }

        private void OnPeriodicTimerTick(object state)
        {
            UpdaterOptions opts;
            lock (_lock)
            {
                if (_disposed || !_started)
                {
                    return;
                }
                opts = ResolveOptionsLocked();
                if (!opts.AutoCheck || !HasConfiguredFeed(opts))
                {
                    return;
                }
            }
            CheckForUpdates(false);
        }

        private UpdaterOptions ResolveOptionsLocked()
        {
            if (_getOptions != null)
            {
                try
                {
                    UpdaterOptions live = _getOptions();
                    if (live != null)
                    {
                        return live.Clone();
                    }
                }
                catch (Exception)
                {
                }
            }
            return _staticOptions != null ? _staticOptions.Clone() : new UpdaterOptions();
        }

        private void SyncSnapshotWithOptions()
        {
            lock (_lock)
            {
                UpdaterOptions opts = ResolveOptionsLocked();
                _snapshot.Channel = opts.Channel;
                _snapshot.AutoCheckEnabled = opts.AutoCheck;
                _snapshot.FeedConfigured = HasConfiguredFeed(opts);
            }
        }

        private UpdateStatusSnapshot FinishCheck(UpdateStateKind state, UpdateInfo available, string message, UpdaterOptions opts)
        {
            UpdateStatusSnapshot snap;
            lock (_lock)
            {
                _snapshot.State = state;
                _snapshot.Available = available != null ? available.Clone() : null;
                _snapshot.Message = message ?? "";
                _snapshot.LastCheckedUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                _snapshot.Channel = opts.Channel;
                _snapshot.AutoCheckEnabled = opts.AutoCheck;
                _snapshot.FeedConfigured = HasConfiguredFeed(opts);
                if (state != UpdateStateKind.ReadyToInstall)
                {
                    _snapshot.DownloadedInstallerPath = "";
                }
                snap = _snapshot.Clone();
            }
            NotifyStatusChanged(snap);
            return snap;
        }

        private void UpdateStateProgress(UpdateStateKind state, double progress, string message)
        {
            UpdateStatusSnapshot snap;
            lock (_lock)
            {
                _snapshot.State = state;
                _snapshot.DownloadProgress = progress;
                _snapshot.Message = message ?? "";
                snap = _snapshot.Clone();
            }
            NotifyStatusChanged(snap);
        }

        private void SetErrorState(string message)
        {
            UpdateStatusSnapshot snap;
            lock (_lock)
            {
                _snapshot.State = UpdateStateKind.Error;
                _snapshot.Message = message ?? "Unknown update error.";
                snap = _snapshot.Clone();
            }
            NotifyStatusChanged(snap);
        }

        private void SetCancelledState(UpdateInfo info)
        {
            UpdateStatusSnapshot snap;
            lock (_lock)
            {
                _snapshot.State = info != null ? UpdateStateKind.Available : UpdateStateKind.Idle;
                _snapshot.Available = info != null ? info.Clone() : null;
                _snapshot.DownloadProgress = 0.0;
                _snapshot.DownloadedInstallerPath = "";
                _snapshot.Message = "Download cancelled.";
                snap = _snapshot.Clone();
            }
            NotifyStatusChanged(snap);
        }

        internal static bool IsSafeRedirectHop(Uri currentUri, Uri nextUri, bool startedHttps, out string rejectReason)
        {
            rejectReason = "";
            if (nextUri == null || !nextUri.IsAbsoluteUri)
            {
                rejectReason = "Redirect target is not a valid absolute URL.";
                return false;
            }
            bool nextIsHttps = string.Equals(nextUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
            bool nextIsHttp = string.Equals(nextUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
            if (!nextIsHttps && !(nextIsHttp && nextUri.IsLoopback))
            {
                rejectReason = "Redirect blocked: target URL must use https:// (or http://127.0.0.1 for local tests).";
                return false;
            }
            bool currentIsHttps = currentUri != null
                && string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
            if ((startedHttps || currentIsHttps) && !nextIsHttps)
            {
                rejectReason = "Redirect blocked: HTTPS to HTTP downgrade is not permitted.";
                return false;
            }
            if (!startedHttps && !currentIsHttps && !(nextIsHttp && nextUri.IsLoopback))
            {
                rejectReason = "Redirect blocked: loopback HTTP URL may only redirect to loopback HTTP.";
                return false;
            }
            return true;
        }

        private bool GetResponseWithSafeRedirects(
            string url,
            int timeoutMs,
            int maxRedirects,
            out HttpWebResponse response,
            out string finalUrl,
            out string error)
        {
            HttpWebRequest ignoredReq;
            return GetResponseWithSafeRedirectsInternal(url, timeoutMs, timeoutMs, maxRedirects, false, out response, out finalUrl, out ignoredReq, out error);
        }

        private bool GetResponseWithSafeRedirectsInternal(
            string url,
            int timeoutMs,
            int readWriteTimeoutMs,
            int maxRedirects,
            bool honorCancelDownload,
            out HttpWebResponse response,
            out string finalUrl,
            out HttpWebRequest activeRequest,
            out string error)
        {
            response = null;
            finalUrl = "";
            activeRequest = null;
            error = "";

            if (!IsAllowedUpdateUrl(url))
            {
                error = "Update URL must use https:// (or http://127.0.0.1 for local tests).";
                return false;
            }

            Uri currentUri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out currentUri))
            {
                error = "Update URL is invalid.";
                return false;
            }

            bool startedHttps = string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
            string currentUrl = currentUri.AbsoluteUri;

            EnsureTls12();

            for (int hop = 0; hop <= maxRedirects; hop++)
            {
                if (!IsAllowedUpdateUrl(currentUrl))
                {
                    error = "Update URL must use https:// (or http://127.0.0.1 for local tests).";
                    return false;
                }

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(currentUrl);
                req.Method = "GET";
                req.AllowAutoRedirect = false;
                req.UserAgent = "MacMouseFix-Windows-Updater/" + _currentVersion;
                req.Proxy = WebRequest.DefaultWebProxy;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = readWriteTimeoutMs;
                req.Headers["Cache-Control"] = "no-cache, no-store";
                req.Headers["Pragma"] = "no-cache";

                lock (_lock)
                {
                    if (_disposed)
                    {
                        error = "AutoUpdater is disposed.";
                        return false;
                    }
                    if (honorCancelDownload && _cancelDownload)
                    {
                        error = "Download cancelled.";
                        return false;
                    }
                    _activeRequest = req;
                }
                activeRequest = req;

                HttpWebResponse resp = null;
                try
                {
                    resp = (HttpWebResponse)req.GetResponse();
                }
                catch (WebException wex)
                {
                    HttpWebResponse webResp = wex.Response as HttpWebResponse;
                    if (webResp != null)
                    {
                        int webCode = (int)webResp.StatusCode;
                        if (IsRedirectStatusCode(webCode))
                        {
                            resp = webResp;
                        }
                        else
                        {
                            try { webResp.Close(); } catch (Exception) { }
                            ClearActiveRequest(req);
                            activeRequest = null;
                            error = (honorCancelDownload && (_cancelDownload || wex.Status == WebExceptionStatus.RequestCanceled))
                                ? "Download cancelled."
                                : ("HTTP " + webCode + ": " + wex.Message);
                            return false;
                        }
                    }
                    else
                    {
                        ClearActiveRequest(req);
                        activeRequest = null;
                        if (honorCancelDownload && (_cancelDownload || wex.Status == WebExceptionStatus.RequestCanceled))
                        {
                            error = "Download cancelled.";
                        }
                        else
                        {
                            error = wex.Message;
                        }
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    ClearActiveRequest(req);
                    activeRequest = null;
                    error = (honorCancelDownload && _cancelDownload) ? "Download cancelled." : ex.Message;
                    return false;
                }

                int statusCode = (int)resp.StatusCode;
                if (IsRedirectStatusCode(statusCode))
                {
                    string location = resp.Headers["Location"];
                    try { resp.Close(); } catch (Exception) { }
                    ClearActiveRequest(req);
                    activeRequest = null;

                    if (hop >= maxRedirects)
                    {
                        error = "Too many HTTP redirects (max " + maxRedirects + ").";
                        return false;
                    }
                    if (string.IsNullOrEmpty(location) || location.Trim().Length == 0)
                    {
                        error = "HTTP " + statusCode + " redirect response missing Location header.";
                        return false;
                    }

                    Uri nextUri;
                    if (!Uri.TryCreate(currentUri, location.Trim(), out nextUri))
                    {
                        error = "HTTP " + statusCode + " redirect contained an invalid Location URL.";
                        return false;
                    }

                    string rejectReason;
                    if (!IsSafeRedirectHop(currentUri, nextUri, startedHttps, out rejectReason))
                    {
                        error = rejectReason;
                        return false;
                    }

                    currentUri = nextUri;
                    currentUrl = nextUri.AbsoluteUri;
                    continue;
                }

                if (statusCode < 200 || statusCode >= 300)
                {
                    try { resp.Close(); } catch (Exception) { }
                    ClearActiveRequest(req);
                    activeRequest = null;
                    error = "Unexpected HTTP status " + statusCode + ".";
                    return false;
                }

                response = resp;
                finalUrl = currentUrl;
                return true;
            }

            error = "Too many HTTP redirects (max " + maxRedirects + ").";
            return false;
        }

        private static bool IsRedirectStatusCode(int statusCode)
        {
            return statusCode == 301 || statusCode == 302 || statusCode == 303 || statusCode == 307 || statusCode == 308;
        }

        private void ClearActiveRequest(HttpWebRequest req)
        {
            if (req == null)
            {
                return;
            }
            lock (_lock)
            {
                if (_activeRequest == req)
                {
                    _activeRequest = null;
                }
            }
        }

        private UpdateInfo FetchAndParseFeed(string feedUrl, UpdateChannel fallbackChannel, out string error)
        {
            error = "";
            if (!IsAllowedUpdateUrl(feedUrl))
            {
                error = "Update feed URL must use https:// (or http://127.0.0.1 for local tests).";
                return null;
            }

            try
            {
                string reqUrl = AppendCacheBuster(feedUrl);
                HttpWebResponse resp;
                string finalUrl;
                string reqErr;
                if (!GetResponseWithSafeRedirects(reqUrl, FeedTimeoutMs, MaxRedirects, out resp, out finalUrl, out reqErr))
                {
                    error = "Feed request failed: " + reqErr;
                    return null;
                }
                if (!string.Equals(finalUrl, reqUrl, StringComparison.OrdinalIgnoreCase))
                {
                    Log("Feed redirect validated: " + finalUrl);
                }

                using (resp)
                using (Stream s = resp.GetResponseStream())
                {
                    if (resp.ContentLength > MaxFeedBytes)
                    {
                        error = "Update feed exceeds maximum allowed size (" + MaxFeedBytes + " bytes).";
                        return null;
                    }
                    string json;
                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[8192];
                        int total = 0;
                        int read;
                        while ((read = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += read;
                            if (total > MaxFeedBytes)
                            {
                                error = "Update feed exceeds maximum allowed size (" + MaxFeedBytes + " bytes).";
                                return null;
                            }
                            ms.Write(buf, 0, read);
                        }
                        ms.Position = 0;
                        using (StreamReader reader = new StreamReader(ms, Encoding.UTF8))
                        {
                            json = reader.ReadToEnd();
                        }
                    }
                    UpdateInfo info = ParseAppcastJson(json, fallbackChannel, _isArm64);
                    if (info == null)
                    {
                        error = "Update feed JSON did not contain a valid Windows release entry.";
                        return null;
                    }
                    return info;
                }
            }
            catch (Exception ex)
            {
                error = "Feed request failed: " + ex.Message;
                return null;
            }
            finally
            {
                lock (_lock)
                {
                    _activeRequest = null;
                }
            }
        }

        private bool StreamDownloadAndHash(
            string url,
            string destPath,
            long expectedSize,
            long minBytes,
            out string sha256Hex,
            out string error)
        {
            sha256Hex = "";
            error = "";
            HttpWebRequest req = null;

            try
            {
                HttpWebResponse resp;
                string finalUrl;
                string reqErr;
                if (!GetResponseWithSafeRedirectsInternal(url, FeedTimeoutMs, DownloadReadTimeoutMs, MaxRedirects, true, out resp, out finalUrl, out req, out reqErr))
                {
                    error = _cancelDownload ? "Download cancelled." : ("Download error: " + reqErr);
                    return false;
                }
                if (!string.Equals(finalUrl, url, StringComparison.OrdinalIgnoreCase))
                {
                    Log("Download redirect validated: " + finalUrl);
                }

                using (resp)
                {
                    string contentType = resp.ContentType ?? "";
                    if (contentType.IndexOf("text/html", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        error = "Download returned an HTML page instead of an installer binary.";
                        return false;
                    }

                    if (resp.ContentLength > MaxInstallerBytes)
                    {
                        error = "Downloaded installer exceeds maximum allowed size (" + MaxInstallerBytes + " bytes).";
                        return false;
                    }

                    long totalBytes = resp.ContentLength > 0 ? resp.ContentLength : expectedSize;
                    long downloaded = 0;
                    double lastReportedProgress = -1.0;
                    int lastReportTick = Environment.TickCount;
                    byte[] headBuf = new byte[64];
                    int headLen = 0;
                    bool headerChecked = false;

                    using (Stream netStream = resp.GetResponseStream())
                    using (FileStream fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (SHA256Managed sha = new SHA256Managed())
                    {
                        byte[] buffer = new byte[64 * 1024];
                        while (true)
                        {
                            if (_cancelDownload)
                            {
                                error = "Download cancelled.";
                                return false;
                            }
                            int read = netStream.Read(buffer, 0, buffer.Length);
                            if (read <= 0)
                            {
                                break;
                            }

                            if (downloaded + read > MaxInstallerBytes)
                            {
                                error = "Downloaded installer exceeds maximum allowed size (" + MaxInstallerBytes + " bytes).";
                                return false;
                            }

                            if (!headerChecked)
                            {
                                int toCopy = headBuf.Length - headLen;
                                if (toCopy > read) toCopy = read;
                                if (toCopy > 0)
                                {
                                    Buffer.BlockCopy(buffer, 0, headBuf, headLen, toCopy);
                                    headLen += toCopy;
                                }

                                if (headLen >= 2 && headBuf[0] == 0x4D && headBuf[1] == 0x5A)
                                {
                                    headerChecked = true;
                                }
                                else if (headLen >= 16)
                                {
                                    if (LooksLikeHtml(headBuf, headLen))
                                    {
                                        error = "Downloaded content appears to be HTML rather than a Windows installer.";
                                        return false;
                                    }
                                    error = "Downloaded file is not a valid Windows executable (missing MZ header).";
                                    return false;
                                }
                            }

                            fs.Write(buffer, 0, read);
                            sha.TransformBlock(buffer, 0, read, null, 0);
                            downloaded += read;

                            double progress = totalBytes > 0 ? ((double)downloaded / (double)totalBytes) : -1.0;
                            if (progress > 1.0) progress = 1.0;
                            int nowTick = Environment.TickCount;
                            if (lastReportedProgress < 0
                                || (progress >= 0 && Math.Abs(progress - lastReportedProgress) >= 0.02)
                                || unchecked(nowTick - lastReportTick) >= 150)
                            {
                                lastReportedProgress = progress;
                                lastReportTick = nowTick;
                                string pctMsg = progress >= 0
                                    ? string.Format(CultureInfo.InvariantCulture, "Downloading update ({0:0}%)...", progress * 100.0)
                                    : string.Format(CultureInfo.InvariantCulture, "Downloading update ({0:0.0} MB)...", downloaded / (1024.0 * 1024.0));
                                UpdateStateProgress(UpdateStateKind.Downloading, progress >= 0 ? progress : 0.0, pctMsg);
                            }
                        }

                        if (!headerChecked)
                        {
                            if (headLen > 0 && LooksLikeHtml(headBuf, headLen))
                            {
                                error = "Downloaded content appears to be HTML rather than a Windows installer.";
                                return false;
                            }
                            error = "Downloaded file is not a valid Windows executable (missing MZ header).";
                            return false;
                        }

                        fs.Flush();
                        sha.TransformFinalBlock(new byte[0], 0, 0);
                        sha256Hex = BytesToLowerHex(sha.Hash);
                    }

                    if (downloaded < minBytes)
                    {
                        error = "Downloaded installer is too small (" + downloaded + " bytes; minimum " + minBytes + " bytes).";
                        return false;
                    }
                    return true;
                }
            }
            catch (WebException wex)
            {
                if (_cancelDownload || wex.Status == WebExceptionStatus.RequestCanceled)
                {
                    error = "Download cancelled.";
                }
                else
                {
                    error = "Download error: " + wex.Message;
                }
                return false;
            }
            catch (Exception ex)
            {
                error = _cancelDownload ? "Download cancelled." : ("Download error: " + ex.Message);
                return false;
            }
            finally
            {
                ClearActiveRequest(req);
            }
        }

        private static bool LooksLikeHtml(byte[] buf, int count)
        {
            int limit = count < 64 ? count : 64;
            string head = Encoding.ASCII.GetString(buf, 0, limit).TrimStart().ToLowerInvariant();
            return head.StartsWith("<!doctype html", StringComparison.Ordinal)
                || head.StartsWith("<html", StringComparison.Ordinal);
        }

        private static long ResolveMinInstallerBytes(string url, long configuredFloor)
        {
            if (configuredFloor > 0)
            {
                return configuredFloor;
            }
            return IsLoopbackUrl(url) ? LoopbackMinInstallerBytes : RemoteMinInstallerBytes;
        }

        private static string ResolveStableFeedUrl(UpdaterOptions opts)
        {
            if (opts != null && !string.IsNullOrEmpty(opts.StableFeedUrl))
            {
                return opts.StableFeedUrl.Trim();
            }
            return DefaultStableFeedUrl;
        }

        private static string ResolveBetaFeedUrl(UpdaterOptions opts)
        {
            if (opts != null && !string.IsNullOrEmpty(opts.BetaFeedUrl))
            {
                return opts.BetaFeedUrl.Trim();
            }
            return DefaultBetaFeedUrl;
        }

        private static bool HasConfiguredFeed(UpdaterOptions opts)
        {
            if (opts == null)
            {
                return !string.IsNullOrEmpty(DefaultStableFeedUrl) || !string.IsNullOrEmpty(DefaultBetaFeedUrl);
            }
            if (!string.IsNullOrEmpty(opts.CustomFeedUrl) && opts.CustomFeedUrl.Trim().Length > 0)
            {
                return true;
            }
            string stable = ResolveStableFeedUrl(opts);
            string beta = ResolveBetaFeedUrl(opts);
            if (opts.Channel == UpdateChannel.Beta)
            {
                return !string.IsNullOrEmpty(beta) || !string.IsNullOrEmpty(stable);
            }
            return !string.IsNullOrEmpty(stable);
        }

        private static bool IsAllowedUpdateUrl(string url)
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

        private static string AppendCacheBuster(string url)
        {
            string sep = url.IndexOf('?') >= 0 ? "&" : "?";
            return url + sep + "cb=" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private static string NormalizeSha256(string sha)
        {
            if (string.IsNullOrEmpty(sha))
            {
                return "";
            }
            string clean = sha.Trim().ToLowerInvariant();
            if (clean.Length != 64)
            {
                return "";
            }
            for (int i = 0; i < clean.Length; i++)
            {
                char c = clean[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!hex)
                {
                    return "";
                }
            }
            return clean;
        }

        private static string BytesToLowerHex(byte[] bytes)
        {
            if (bytes == null)
            {
                return "";
            }
            StringBuilder sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static bool ContainsIllegalScriptPathChar(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            for (int i = 0; i < path.Length; i++)
            {
                char c = path[i];
                if (c == '\r' || c == '\n' || c == '\0' || c == '"')
                {
                    return true;
                }
            }
            return false;
        }

        private static string ValidateBatchScriptPath(string path, string paramName)
        {
            if (string.IsNullOrEmpty(path) || path.Trim().Length == 0)
            {
                throw new ArgumentException("Updater script path cannot be empty.", paramName);
            }
            if (ContainsIllegalScriptPathChar(path))
            {
                throw new ArgumentException("Updater script path contains an illegal character (CR, LF, NUL, or quote).", paramName);
            }
            return path.Replace('/', '\\').Trim();
        }

        private static string EscapeBatchSetValue(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "";
            }
            return value.Replace("%", "%%");
        }

        private static string ReadString(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict == null || !dict.TryGetValue(key, out val) || val == null)
            {
                return "";
            }
            return val.ToString();
        }

        private static long ReadLong(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict == null || !dict.TryGetValue(key, out val) || val == null)
            {
                return 0;
            }
            if (val is int) return (int)val;
            if (val is long) return (long)val;
            if (val is double) return (long)(double)val;
            long parsed;
            if (long.TryParse(val.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
            {
                return parsed;
            }
            return 0;
        }

        private static Dictionary<string, object> ReadDictionary(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict == null || !dict.TryGetValue(key, out val))
            {
                return null;
            }
            return val as Dictionary<string, object>;
        }

        private struct ParsedVersion
        {
            public int[] CoreParts;
            public string PreRelease;
        }

        private static ParsedVersion ParseVersion(string raw)
        {
            ParsedVersion result = new ParsedVersion();
            result.CoreParts = new int[] { 0, 0, 0 };
            result.PreRelease = "";

            if (string.IsNullOrEmpty(raw))
            {
                return result;
            }

            string s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(1);
            }
            int plusIdx = s.IndexOf('+');
            if (plusIdx >= 0)
            {
                s = s.Substring(0, plusIdx);
            }

            string core = s;
            int dashIdx = s.IndexOf('-');
            if (dashIdx >= 0)
            {
                core = s.Substring(0, dashIdx);
                result.PreRelease = s.Substring(dashIdx + 1).Trim();
            }

            string[] parts = core.Split('.');
            int[] nums = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int n;
                if (int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n >= 0)
                {
                    nums[i] = n;
                }
                else
                {
                    nums[i] = 0;
                }
            }
            result.CoreParts = nums;
            return result;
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

        private static void TryDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
            }
        }

        private void NotifyStatusChanged(UpdateStatusSnapshot snapshot)
        {
            if (_onStatusChanged != null && snapshot != null)
            {
                try { _onStatusChanged(snapshot); }
                catch (Exception) { }
            }
        }

        private void Log(string msg)
        {
            if (_log != null)
            {
                try { _log("[AutoUpdater] " + msg); }
                catch (Exception) { }
            }
        }
    }
}
