// QaSuite6Shipping.cs -- Suite 6: Shipping Infrastructure E2E Tests (U1..U6).
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet, /platform:x64, /warn:4, 7-bit ASCII).
//
// Tests:
//   U1: Dual-Channel AutoUpdater (Stable vs Beta, PickNewestUpdate & Immediate Channel Switch)
//   U2: Streaming SHA-256 Verification, Corrupt-Download Cache-Busting Retry & URL Rejection
//   U3: TelemetryClient Privacy Redaction, 5-Min Crash Dedupe, Batch Flush & Opt-Out
//   U4: DiagnosticsExporter Redacted .zip Integrity & Zero-PII Verification
//   U5: DriverSetupHelper Live Probe & 3-Path Decision Matrix
//   U6: Real Inno Setup 6 .exe Silent Per-User Install & Clean Uninstall
//
// Zero impact on live user state: isolated temp dirs cleaned up in finally blocks;
// %APPDATA%\MacMouseFix\config.ini SHA-256 verified unchanged.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using MmfWinBridge;

namespace MmfQaSuite
{
    public static class QaSuite6Shipping
    {
        public static void Run(
            QaReport report,
            BridgeProcessManager bridge,
            string bridgeDir,
            string qaDir,
            string installerExeArg)
        {
            RunU1AutoUpdaterDualChannel(report);
            RunU2AutoUpdaterSha256AndRetry(report);
            RunU3TelemetryRedactionDedupeOptOut(report);
            RunU4DiagnosticsExporterZip(report);
            RunU5DriverSetupHelperMatrix(report, bridge, bridgeDir);
            RunU6InnoSetupSilentInstallUninstall(report, bridge, bridgeDir, qaDir, installerExeArg);
        }

        // ------------------------------------------------------------------
        // U1: Dual-Channel AutoUpdater (Stable vs Beta, PickNewestUpdate & Immediate Switch)
        // ------------------------------------------------------------------
        private static void RunU1AutoUpdaterDualChannel(QaReport report)
        {
            report.RunTest("Suite6", "U1", "Dual-Channel AutoUpdater (Stable vs Beta, PickNewestUpdate & Immediate Switch)", delegate(QaTestResult r)
            {
                const string dummySha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
                object stateLock = new object();
                string stableVer = "1.2.0";
                string betaVer = "1.3.0-beta.1";
                string baseUrl = "";

                using (LoopbackHttpServer server = new LoopbackHttpServer(delegate(CapturedHttpRequest req)
                {
                    string curStable;
                    string curBeta;
                    lock (stateLock)
                    {
                        curStable = stableVer;
                        curBeta = betaVer;
                    }
                    if (string.Equals(req.Path, "/appcast.json", StringComparison.OrdinalIgnoreCase))
                    {
                        string json = BuildAppcastJson(curStable, "stable", baseUrl + "/downloads/MacMouseFix-" + curStable + "-Windows-Setup.exe", dummySha, 4096);
                        return LoopbackHttpResponse.Json(200, json);
                    }
                    if (string.Equals(req.Path, "/appcast-beta.json", StringComparison.OrdinalIgnoreCase))
                    {
                        string json = BuildAppcastJson(curBeta, "beta", baseUrl + "/downloads/MacMouseFix-" + curBeta + "-Windows-Setup.exe", dummySha, 4096);
                        return LoopbackHttpResponse.Json(200, json);
                    }
                    return LoopbackHttpResponse.Text(404, "Not Found");
                }))
                {
                    baseUrl = server.BaseUrl;

                    UpdaterOptions opts = new UpdaterOptions();
                    opts.Channel = UpdateChannel.Stable;
                    opts.AutoCheck = false;
                    opts.StableFeedUrl = baseUrl + "/appcast.json";
                    opts.BetaFeedUrl = baseUrl + "/appcast-beta.json";
                    opts.MinInstallerBytes = 16;

                    using (AutoUpdater updater = new AutoUpdater("1.0.0", opts, null, null))
                    {
                        // 1. Stable channel -> 1.2.0
                        UpdateStatusSnapshot s1 = updater.CheckForUpdates(true);
                        if (s1.State != UpdateStateKind.Available || s1.Available == null || s1.Available.Version != "1.2.0")
                        {
                            throw new Exception("U1.1 expected Available 1.2.0 on Stable, got state=" + s1.State + " ver=" + (s1.Available != null ? s1.Available.Version : "<null>") + " msg=" + s1.Message);
                        }
                        if (s1.Available.Channel != UpdateChannel.Stable)
                        {
                            throw new Exception("U1.1 expected Stable channel, got " + s1.Available.Channel);
                        }

                        // 2. Immediate channel switch to Beta (zero 24h throttle) -> 1.3.0-beta.1
                        UpdaterOptions optsBeta = opts.Clone();
                        optsBeta.Channel = UpdateChannel.Beta;
                        updater.UpdateOptions(optsBeta);

                        UpdateStatusSnapshot s2 = updater.CheckForUpdates(true);
                        if (s2.State != UpdateStateKind.Available || s2.Available == null || s2.Available.Version != "1.3.0-beta.1")
                        {
                            throw new Exception("U1.2 expected Available 1.3.0-beta.1 after immediate Beta switch, got state=" + s2.State + " ver=" + (s2.Available != null ? s2.Available.Version : "<null>") + " msg=" + s2.Message);
                        }
                        if (s2.Available.Channel != UpdateChannel.Beta)
                        {
                            throw new Exception("U1.2 expected Beta channel, got " + s2.Available.Channel);
                        }

                        // 3. Stable bumped to 1.4.0 while Beta stays 1.3.0-beta.1 -> Beta channel picks newest (1.4.0 Stable)
                        lock (stateLock)
                        {
                            stableVer = "1.4.0";
                        }
                        UpdateStatusSnapshot s3 = updater.CheckForUpdates(true);
                        if (s3.State != UpdateStateKind.Available || s3.Available == null || s3.Available.Version != "1.4.0")
                        {
                            throw new Exception("U1.3 expected PickNewestUpdate -> 1.4.0 on Beta channel, got state=" + s3.State + " ver=" + (s3.Available != null ? s3.Available.Version : "<null>") + " msg=" + s3.Message);
                        }
                        if (s3.Available.Channel != UpdateChannel.Stable)
                        {
                            throw new Exception("U1.3 expected winning update channel Stable for 1.4.0, got " + s3.Available.Channel);
                        }

                        r.Metrics["step1Version"] = s1.Available.Version;
                        r.Metrics["step2Version"] = s2.Available.Version;
                        r.Metrics["step3Version"] = s3.Available.Version;
                    }

                    // 4. Current version 1.4.0 on Stable -> UpToDate
                    using (AutoUpdater updaterCur = new AutoUpdater("1.4.0", opts, null, null))
                    {
                        UpdateStatusSnapshot s4 = updaterCur.CheckForUpdates(true);
                        if (s4.State != UpdateStateKind.UpToDate || s4.Available != null)
                        {
                            throw new Exception("U1.4 expected UpToDate for 1.4.0 vs 1.4.0, got state=" + s4.State + " msg=" + s4.Message);
                        }
                        r.Metrics["step4State"] = s4.State.ToString();
                    }

                    // 5. Direct SemVer ordering & PickNewestUpdate verification
                    AssertTrue(AutoUpdater.CompareVersions("1.2.0", "1.0.0") > 0, "CompareVersions 1.2.0 > 1.0.0");
                    AssertTrue(AutoUpdater.CompareVersions("1.2.0", "1.2.0-beta.1") > 0, "CompareVersions release > prerelease");
                    AssertTrue(AutoUpdater.CompareVersions("1.3.0-beta.1", "1.2.0") > 0, "CompareVersions 1.3.0-beta.1 > 1.2.0");
                    AssertTrue(AutoUpdater.CompareVersions("1.3.0-beta.10", "1.3.0-beta.2") > 0, "CompareVersions numeric prerelease 10 > 2");
                    AssertTrue(AutoUpdater.CompareVersions("v1.4.0", "1.4.0") == 0, "CompareVersions v-prefix equality");
                    AssertTrue(AutoUpdater.CompareVersions("1.4.0", "1.3.0-beta.1") > 0, "CompareVersions 1.4.0 > 1.3.0-beta.1");

                    UpdateInfo infoStable14 = new UpdateInfo();
                    infoStable14.Version = "1.4.0";
                    infoStable14.Channel = UpdateChannel.Stable;

                    UpdateInfo infoBeta13 = new UpdateInfo();
                    infoBeta13.Version = "1.3.0-beta.1";
                    infoBeta13.Channel = UpdateChannel.Beta;

                    UpdateInfo infoBeta14 = new UpdateInfo();
                    infoBeta14.Version = "1.4.0";
                    infoBeta14.Channel = UpdateChannel.Beta;

                    UpdateInfo pickA = AutoUpdater.PickNewestUpdate(infoStable14, infoBeta13);
                    AssertTrue(pickA != null && pickA.Version == "1.4.0" && pickA.Channel == UpdateChannel.Stable, "PickNewestUpdate(1.4.0, 1.3.0-beta.1) -> Stable 1.4.0");

                    UpdateInfo pickTie = AutoUpdater.PickNewestUpdate(infoStable14, infoBeta14);
                    AssertTrue(pickTie != null && pickTie.Channel == UpdateChannel.Stable, "PickNewestUpdate tie prefers Stable over Beta");

                    List<CapturedHttpRequest> reqs = server.GetRequestsSnapshot();
                    r.Metrics["totalFeedRequests"] = reqs.Count;
                    return string.Format(
                        CultureInfo.InvariantCulture,
                        "Stable=1.2.0, BetaSwitch=1.3.0-beta.1, NewestOnBeta=1.4.0(Stable), UpToDate=OK, CompareVersions/PickNewestUpdate=OK ({0} HTTP requests)",
                        reqs.Count);
                }
            });
        }

        // ------------------------------------------------------------------
        // U2: Streaming SHA-256 Verification, Corrupt-Download Cache-Busting Retry & URL Rejection
        // ------------------------------------------------------------------
        private static void RunU2AutoUpdaterSha256AndRetry(QaReport report)
        {
            report.RunTest("Suite6", "U2", "Streaming SHA-256 Verification, Corrupt-Download Cache-Busting Retry & Rejection", delegate(QaTestResult r)
            {
                byte[] payload = new byte[4096];
                payload[0] = 0x4D; // 'M'
                payload[1] = 0x5A; // 'Z'
                for (int i = 2; i < payload.Length; i++)
                {
                    payload[i] = (byte)((i * 31 + 17) & 0xFF);
                }
                string realSha = ComputeSha256Bytes(payload);
                string flippedFirst = realSha[0] == 'a' ? "b" : "a";
                string badSha = flippedFirst + realSha.Substring(1);

                byte[] nonMzPayload = new byte[4096];
                nonMzPayload[0] = 0x00;
                nonMzPayload[1] = 0x01;
                for (int i = 2; i < nonMzPayload.Length; i++)
                {
                    nonMzPayload[i] = (byte)((i * 19 + 5) & 0xFF);
                }
                string nonMzSha = ComputeSha256Bytes(nonMzPayload);

                string expectedTempInstaller = Path.Combine(Path.Combine(Path.GetTempPath(), "MacMouseFixUpdate"), "MacMouseFix-Setup.exe");
                object stateLock = new object();
                string advertisedSha = realSha;
                string baseUrl = "";
                const string downloadPath = "/downloads/MacMouseFix-1.5.0-Windows-Setup.exe";

                try
                {
                    TryDeleteFileQuiet(expectedTempInstaller);

                    using (LoopbackHttpServer server = new LoopbackHttpServer(delegate(CapturedHttpRequest req)
                    {
                        if (string.Equals(req.Path, "/appcast.json", StringComparison.OrdinalIgnoreCase))
                        {
                            string shaToServe;
                            lock (stateLock)
                            {
                                shaToServe = advertisedSha;
                            }
                            string json = BuildAppcastJson("1.5.0", "stable", baseUrl + downloadPath, shaToServe, payload.Length);
                            return LoopbackHttpResponse.Json(200, json);
                        }
                        if (string.Equals(req.Path, downloadPath, StringComparison.OrdinalIgnoreCase))
                        {
                            return LoopbackHttpResponse.Binary(200, "application/octet-stream", payload);
                        }
                        if (string.Equals(req.Path, "/downloads/html_error.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            byte[] htmlBytes = Encoding.UTF8.GetBytes("<!DOCTYPE html><html><body>502 Bad Gateway</body></html>");
                            return LoopbackHttpResponse.Binary(200, "text/html; charset=utf-8", htmlBytes);
                        }
                        if (string.Equals(req.Path, "/downloads/non_mz.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            return LoopbackHttpResponse.Binary(200, "application/octet-stream", nonMzPayload);
                        }
                        if (string.Equals(req.Path, "/redirect-bad", StringComparison.OrdinalIgnoreCase))
                        {
                            return LoopbackHttpResponse.Redirect(302, "http://example.com/evil.exe");
                        }
                        if (string.Equals(req.Path, "/feed-redirect-bad", StringComparison.OrdinalIgnoreCase))
                        {
                            return LoopbackHttpResponse.Redirect(302, "http://example.com/evil-appcast.json");
                        }
                        if (string.Equals(req.Path, "/redirect-ok", StringComparison.OrdinalIgnoreCase))
                        {
                            return LoopbackHttpResponse.Redirect(302, downloadPath);
                        }
                        return LoopbackHttpResponse.Text(404, "Not Found");
                    }))
                    {
                        baseUrl = server.BaseUrl;

                        UpdaterOptions opts = new UpdaterOptions();
                        opts.Channel = UpdateChannel.Stable;
                        opts.AutoCheck = false;
                        opts.StableFeedUrl = baseUrl + "/appcast.json";
                        opts.MinInstallerBytes = 16;

                        using (AutoUpdater updater = new AutoUpdater("1.0.0", opts, null, null))
                        {
                            // Part 1: Valid SHA-256 streaming download
                            UpdateStatusSnapshot snap1 = updater.CheckForUpdates(true);
                            AssertTrue(snap1.State == UpdateStateKind.Available && snap1.Available != null, "U2.1 CheckForUpdates returned Available");

                            string downloadedPath;
                            string dlErr;
                            bool dlOk = updater.DownloadAndVerify(snap1.Available, out downloadedPath, out dlErr);
                            if (!dlOk)
                            {
                                throw new Exception("U2.1 valid SHA-256 download failed: " + dlErr);
                            }

                            UpdateStatusSnapshot readySnap = updater.GetSnapshot();
                            AssertTrue(readySnap.State == UpdateStateKind.ReadyToInstall, "U2.1 state must be ReadyToInstall, got " + readySnap.State);
                            AssertTrue(!string.IsNullOrEmpty(downloadedPath) && File.Exists(downloadedPath), "U2.1 downloaded installer file must exist");

                            long diskLen = new FileInfo(downloadedPath).Length;
                            string diskSha = ConfigIniHelper.ComputeSha256(downloadedPath);
                            if (diskLen != payload.Length)
                            {
                                throw new Exception("U2.1 byte length mismatch: got " + diskLen + ", expected " + payload.Length);
                            }
                            if (!string.Equals(diskSha, realSha, StringComparison.OrdinalIgnoreCase))
                            {
                                throw new Exception("U2.1 SHA-256 mismatch: got " + diskSha + ", expected " + realSha);
                            }

                            TryDeleteFileQuiet(downloadedPath);
                            r.Metrics["validBytes"] = diskLen;
                            r.Metrics["validSha256"] = diskSha;

                            // Part 2: Corrupt SHA-256 -> cache-busting retry + Error state + zero leftover file
                            server.ClearRequests();
                            lock (stateLock)
                            {
                                advertisedSha = badSha;
                            }

                            UpdateStatusSnapshot snap2 = updater.CheckForUpdates(true);
                            AssertTrue(snap2.State == UpdateStateKind.Available && snap2.Available != null, "U2.2 CheckForUpdates returned Available for corrupt-hash test");

                            string corruptPath;
                            string corruptErr;
                            bool corruptOk = updater.DownloadAndVerify(snap2.Available, out corruptPath, out corruptErr);
                            if (corruptOk || !string.IsNullOrEmpty(corruptPath))
                            {
                                throw new Exception("U2.2 corrupt SHA-256 download unexpectedly succeeded (path=" + corruptPath + ")");
                            }

                            UpdateStatusSnapshot errSnap = updater.GetSnapshot();
                            AssertTrue(errSnap.State == UpdateStateKind.Error, "U2.2 state must be Error after corrupt retry, got " + errSnap.State);
                            AssertTrue(!File.Exists(expectedTempInstaller), "U2.2 corrupt installer file must NOT remain on disk");

                            List<CapturedHttpRequest> allReqs = server.GetRequestsSnapshot();
                            List<CapturedHttpRequest> dlReqs = new List<CapturedHttpRequest>();
                            for (int i = 0; i < allReqs.Count; i++)
                            {
                                if (string.Equals(allReqs[i].Path, downloadPath, StringComparison.OrdinalIgnoreCase))
                                {
                                    dlReqs.Add(allReqs[i]);
                                }
                            }
                            if (dlReqs.Count < 2)
                            {
                                throw new Exception("U2.2 expected >= 2 download requests (initial + cache-busting retry), got " + dlReqs.Count);
                            }
                            bool retryHadCb = false;
                            for (int i = 1; i < dlReqs.Count; i++)
                            {
                                if (dlReqs[i].Query.IndexOf("cb=", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    retryHadCb = true;
                                    break;
                                }
                            }
                            if (!retryHadCb)
                            {
                                throw new Exception("U2.2 retry download request missing cache-busting cb= query: rawTarget=" + dlReqs[1].RawTarget);
                            }

                            r.Metrics["corruptDownloadRequests"] = dlReqs.Count;
                            r.Metrics["corruptRetryQuery"] = dlReqs[1].Query;
                            r.Metrics["corruptError"] = corruptErr;

                            // Part 3: Reject non-HTTPS non-loopback URLs (both feed and download)
                            UpdaterOptions insecureOpts = new UpdaterOptions();
                            insecureOpts.Channel = UpdateChannel.Stable;
                            insecureOpts.AutoCheck = false;
                            insecureOpts.StableFeedUrl = "http://example.com/appcast.json";
                            using (AutoUpdater insecureUpdater = new AutoUpdater("1.0.0", insecureOpts, null, null))
                            {
                                UpdateStatusSnapshot badFeedSnap = insecureUpdater.CheckForUpdates(true);
                                if (badFeedSnap.State != UpdateStateKind.Error)
                                {
                                    throw new Exception("U2.3a non-HTTPS non-loopback feed URL must fail with Error, got " + badFeedSnap.State);
                                }
                                AssertTrue(badFeedSnap.Message.IndexOf("https://", StringComparison.OrdinalIgnoreCase) >= 0,
                                    "U2.3a expected https:// rejection message, got: " + badFeedSnap.Message);
                            }

                            UpdateInfo insecureInfo = new UpdateInfo();
                            insecureInfo.Version = "1.5.0";
                            insecureInfo.Channel = UpdateChannel.Stable;
                            insecureInfo.DownloadUrl = "http://example.com/downloads/MacMouseFix-1.5.0-Windows-Setup.exe";
                            insecureInfo.Sha256 = realSha;
                            insecureInfo.SizeBytes = payload.Length;

                            string badUrlPath;
                            string badUrlErr;
                            bool badUrlOk = updater.DownloadAndVerify(insecureInfo, out badUrlPath, out badUrlErr);
                            if (badUrlOk || !string.IsNullOrEmpty(badUrlPath))
                            {
                                throw new Exception("U2.3b non-HTTPS non-loopback download URL must be rejected");
                            }
                            AssertTrue(badUrlErr.IndexOf("https://", StringComparison.OrdinalIgnoreCase) >= 0,
                                "U2.3b expected https:// rejection error, got: " + badUrlErr);

                            // Part 4: Reject HTML masquerading as installer binary
                            UpdateInfo htmlInfo = new UpdateInfo();
                            htmlInfo.Version = "1.5.0";
                            htmlInfo.Channel = UpdateChannel.Stable;
                            htmlInfo.DownloadUrl = baseUrl + "/downloads/html_error.exe";
                            htmlInfo.Sha256 = realSha;
                            htmlInfo.SizeBytes = 64;

                            string htmlPath;
                            string htmlErr;
                            bool htmlOk = updater.DownloadAndVerify(htmlInfo, out htmlPath, out htmlErr);
                            if (htmlOk || !string.IsNullOrEmpty(htmlPath) || File.Exists(expectedTempInstaller))
                            {
                                throw new Exception("U2.4 HTML response masquerading as installer must be rejected with no leftover file");
                            }
                            AssertTrue(!string.IsNullOrEmpty(htmlErr), "U2.4 expected non-empty error for HTML payload");
                            r.Metrics["htmlError"] = htmlErr;

                            // Part 5: Reject non-MZ binary payload even when SHA-256 matches
                            UpdateInfo nonMzInfo = new UpdateInfo();
                            nonMzInfo.Version = "1.5.0";
                            nonMzInfo.Channel = UpdateChannel.Stable;
                            nonMzInfo.DownloadUrl = baseUrl + "/downloads/non_mz.exe";
                            nonMzInfo.Sha256 = nonMzSha;
                            nonMzInfo.SizeBytes = nonMzPayload.Length;

                            string nonMzPath;
                            string nonMzErr;
                            bool nonMzOk = updater.DownloadAndVerify(nonMzInfo, out nonMzPath, out nonMzErr);
                            if (nonMzOk || !string.IsNullOrEmpty(nonMzPath) || File.Exists(expectedTempInstaller))
                            {
                                throw new Exception("U2.5 non-MZ binary payload must be rejected even with matching SHA-256");
                            }
                            AssertTrue(nonMzErr.IndexOf("MZ", StringComparison.OrdinalIgnoreCase) >= 0,
                                "U2.5 expected MZ header error, got: " + nonMzErr);
                            r.Metrics["nonMzRejected"] = true;
                            r.Metrics["nonMzError"] = nonMzErr;

                            // Part 6: Redirect hop validation (reject bad redirect, reject HTTPS->HTTP downgrade, allow valid loopback redirect)
                            UpdateInfo badRedirectInfo = new UpdateInfo();
                            badRedirectInfo.Version = "1.5.0";
                            badRedirectInfo.Channel = UpdateChannel.Stable;
                            badRedirectInfo.DownloadUrl = baseUrl + "/redirect-bad";
                            badRedirectInfo.Sha256 = realSha;
                            badRedirectInfo.SizeBytes = payload.Length;

                            string badRedirPath;
                            string badRedirErr;
                            bool badRedirOk = updater.DownloadAndVerify(badRedirectInfo, out badRedirPath, out badRedirErr);
                            if (badRedirOk || !string.IsNullOrEmpty(badRedirPath) || File.Exists(expectedTempInstaller))
                            {
                                throw new Exception("U2.6a redirect to http://example.com/evil.exe must be rejected");
                            }
                            AssertTrue(badRedirErr.IndexOf("Redirect blocked", StringComparison.OrdinalIgnoreCase) >= 0
                                || badRedirErr.IndexOf("https://", StringComparison.OrdinalIgnoreCase) >= 0,
                                "U2.6a expected redirect block error, got: " + badRedirErr);

                            UpdaterOptions badFeedRedirOpts = new UpdaterOptions();
                            badFeedRedirOpts.Channel = UpdateChannel.Stable;
                            badFeedRedirOpts.AutoCheck = false;
                            badFeedRedirOpts.StableFeedUrl = baseUrl + "/feed-redirect-bad";
                            using (AutoUpdater badFeedRedirUpdater = new AutoUpdater("1.0.0", badFeedRedirOpts, null, null))
                            {
                                UpdateStatusSnapshot badFeedRedirSnap = badFeedRedirUpdater.CheckForUpdates(true);
                                AssertTrue(badFeedRedirSnap.State == UpdateStateKind.Error,
                                    "U2.6b bad feed redirect must fail with Error, got " + badFeedRedirSnap.State);
                                AssertTrue(badFeedRedirSnap.Message.IndexOf("Redirect blocked", StringComparison.OrdinalIgnoreCase) >= 0,
                                    "U2.6b expected redirect block message, got: " + badFeedRedirSnap.Message);
                            }

                            string downgradeReason;
                            AssertTrue(!AutoUpdater.IsSafeRedirectHop(
                                new Uri("https://updates.example.org/appcast.json"),
                                new Uri("http://updates.example.org/appcast.json"),
                                true,
                                out downgradeReason),
                                "U2.6c HTTPS -> external HTTP downgrade must be rejected");
                            AssertTrue(!AutoUpdater.IsSafeRedirectHop(
                                new Uri("https://updates.example.org/appcast.json"),
                                new Uri("http://127.0.0.1:8080/evil.json"),
                                true,
                                out downgradeReason),
                                "U2.6d HTTPS -> loopback HTTP downgrade must be rejected");
                            AssertTrue(AutoUpdater.IsSafeRedirectHop(
                                new Uri("https://updates.example.org/appcast.json"),
                                new Uri("https://cdn.example.org/appcast.json"),
                                true,
                                out downgradeReason),
                                "U2.6e HTTPS -> HTTPS redirect must be allowed");

                            UpdateInfo okRedirectInfo = new UpdateInfo();
                            okRedirectInfo.Version = "1.5.0";
                            okRedirectInfo.Channel = UpdateChannel.Stable;
                            okRedirectInfo.DownloadUrl = baseUrl + "/redirect-ok";
                            okRedirectInfo.Sha256 = realSha;
                            okRedirectInfo.SizeBytes = payload.Length;

                            string okRedirPath;
                            string okRedirErr;
                            bool okRedirOk = updater.DownloadAndVerify(okRedirectInfo, out okRedirPath, out okRedirErr);
                            if (!okRedirOk || string.IsNullOrEmpty(okRedirPath) || !File.Exists(okRedirPath))
                            {
                                throw new Exception("U2.6f valid loopback redirect failed: " + okRedirErr);
                            }
                            string okRedirSha = ConfigIniHelper.ComputeSha256(okRedirPath);
                            AssertTrue(string.Equals(okRedirSha, realSha, StringComparison.OrdinalIgnoreCase),
                                "U2.6f redirected download SHA-256 mismatch");
                            TryDeleteFileQuiet(okRedirPath);
                            r.Metrics["redirectBadRejected"] = true;
                            r.Metrics["redirectOkVerified"] = true;

                            // Part 7: Batch & VBS script metacharacter safety + .old restore-on-failure verification
                            string trickyDir = @"C:\Users\A&B (Test)\100% App";
                            string trickyInstaller = trickyDir + @"\MacMouseFix-Setup.exe";
                            string batScript = AutoUpdater.BuildUpdaterBatchScript(trickyInstaller, false, trickyDir);

                            AssertTrue(batScript.StartsWith("@echo off\r\n", StringComparison.Ordinal),
                                "U2.7a batch script must start with @echo off");
                            AssertTrue(batScript.IndexOf("DisableDelayedExpansion", StringComparison.OrdinalIgnoreCase) >= 0,
                                "U2.7b batch script must enable DisableDelayedExpansion");
                            AssertTrue(batScript.IndexOf("set \"MMF_INSTALLER=C:\\Users\\A&B (Test)\\100%% App\\MacMouseFix-Setup.exe\"", StringComparison.Ordinal) >= 0,
                                "U2.7c batch script must quote and double-escape % in MMF_INSTALLER");
                            AssertTrue(batScript.IndexOf("set \"MMF_INSTALL_DIR=C:\\Users\\A&B (Test)\\100%% App\"", StringComparison.Ordinal) >= 0,
                                "U2.7d batch script must quote and double-escape % in MMF_INSTALL_DIR");
                            AssertTrue(batScript.IndexOf("set \"MMF_BRIDGE_EXE=C:\\Users\\A&B (Test)\\100%% App\\MmfWinBridge.exe\"", StringComparison.Ordinal) >= 0,
                                "U2.7e batch script must quote and double-escape % in MMF_BRIDGE_EXE");
                            AssertTrue(batScript.IndexOf("set \"MMF_LOG=", StringComparison.Ordinal) >= 0,
                                "U2.7f batch script must define quoted MMF_LOG");
                            AssertTrue(batScript.IndexOf("100% App", StringComparison.Ordinal) < 0,
                                "U2.7g batch script must not contain raw unescaped single-% path");
                            AssertTrue(batScript.IndexOf("set \"SETUP_EXIT=%ERRORLEVEL%\"", StringComparison.Ordinal) >= 0,
                                "U2.7h batch script must capture SETUP_EXIT=%ERRORLEVEL%");
                            AssertTrue(batScript.IndexOf("if NOT \"%SETUP_EXIT%\"==\"0\" goto setup_failed", StringComparison.Ordinal) >= 0,
                                "U2.7i batch script must branch to setup_failed on non-zero SETUP_EXIT");

                            int delOldIdx = batScript.IndexOf("del /f /q \"%MMF_BRIDGE_EXE%.old\"", StringComparison.Ordinal);
                            int setupFailLabelIdx = batScript.IndexOf(":setup_failed", StringComparison.Ordinal);
                            int restoreOldIdx = batScript.IndexOf("move /Y \"%MMF_BRIDGE_EXE%.old\" \"%MMF_BRIDGE_EXE%\"", StringComparison.Ordinal);
                            AssertTrue(setupFailLabelIdx > 0 && restoreOldIdx > setupFailLabelIdx,
                                "U2.7j batch script must restore MmfWinBridge.exe.old via move /Y under :setup_failed");
                            int postSetupDelOldIdx = batScript.IndexOf("if exist \"%MMF_BRIDGE_EXE%.old\" del /f /q \"%MMF_BRIDGE_EXE%.old\"", StringComparison.Ordinal);
                            AssertTrue(postSetupDelOldIdx > 0 && postSetupDelOldIdx < setupFailLabelIdx && delOldIdx > 0,
                                "U2.7k post-setup .old deletion must only run on SETUP_EXIT==0 success path");

                            string[] batLines = batScript.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                            for (int li = 0; li < batLines.Length; li++)
                            {
                                string tl = batLines[li].Trim();
                                if (tl.StartsWith("if ", StringComparison.OrdinalIgnoreCase) && tl.EndsWith("(", StringComparison.Ordinal))
                                {
                                    throw new Exception("U2.7l batch script must not use parenthesized if (...) block: " + tl);
                                }
                            }

                            bool rejectedCr = false;
                            try { AutoUpdater.BuildUpdaterBatchScript("C:\\bad\rpath.exe", false, trickyDir); }
                            catch (ArgumentException) { rejectedCr = true; }
                            bool rejectedLf = false;
                            try { AutoUpdater.BuildUpdaterBatchScript("C:\\bad\npath.exe", false, trickyDir); }
                            catch (ArgumentException) { rejectedLf = true; }
                            bool rejectedNul = false;
                            try { AutoUpdater.BuildUpdaterBatchScript("C:\\bad\0path.exe", false, trickyDir); }
                            catch (ArgumentException) { rejectedNul = true; }
                            bool rejectedQuote = false;
                            try { AutoUpdater.BuildUpdaterBatchScript("C:\\bad\"path.exe", false, trickyDir); }
                            catch (ArgumentException) { rejectedQuote = true; }
                            AssertTrue(rejectedCr && rejectedLf && rejectedNul && rejectedQuote,
                                "U2.7m BuildUpdaterBatchScript must reject CR, LF, NUL, and double-quote characters");

                            bool vbsRejectedLf = false;
                            try { AutoUpdater.BuildUpdaterVbsScript("C:\\bad\nmmf_updater.bat"); }
                            catch (ArgumentException) { vbsRejectedLf = true; }
                            bool vbsRejectedNul = false;
                            try { AutoUpdater.BuildUpdaterVbsScript("C:\\bad\0mmf_updater.bat"); }
                            catch (ArgumentException) { vbsRejectedNul = true; }
                            string vbsOut = AutoUpdater.BuildUpdaterVbsScript(trickyDir + @"\mmf_updater.bat");
                            AssertTrue(vbsRejectedLf && vbsRejectedNul && vbsOut.IndexOf("cmd /S /C", StringComparison.Ordinal) >= 0,
                                "U2.7n BuildUpdaterVbsScript must reject control chars and invoke cmd /S /C safely");

                            r.Metrics["batchHardeningVerified"] = true;
                            r.Metrics["nonHttpsRejected"] = true;
                            r.Metrics["htmlPayloadRejected"] = true;
                            return string.Format(
                                CultureInfo.InvariantCulture,
                                "Valid4096B=ReadyToInstall(SHA256 OK), CorruptReqs={0}(cb=OK,NoLeftoverFile), NonHttps/Html/NonMZ/BadRedir=Rejected, OkRedir=OK, Bat/VbsHardening=OK",
                                dlReqs.Count);
                        }
                    }
                }
                finally
                {
                    TryDeleteFileQuiet(expectedTempInstaller);
                }
            });
        }

        // ------------------------------------------------------------------
        // U3: TelemetryClient Privacy Redaction, 5-Min Crash Dedupe, Batch Flush & Opt-Out
        // ------------------------------------------------------------------
        private static void RunU3TelemetryRedactionDedupeOptOut(QaReport report)
        {
            report.RunTest("Suite6", "U3", "TelemetryClient Privacy Redaction, 5-Min Crash Dedupe, Batch Flush & Opt-Out", delegate(QaTestResult r)
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "mmf_qa_u3_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);

                try
                {
                    // Store isolated test telemetry_id in tempDir (never touching %APPDATA%\MacMouseFix)
                    string testUuid = TelemetryClient.GetOrCreateUuid("");
                    string idFilePath = Path.Combine(tempDir, "telemetry_id");
                    File.WriteAllText(idFilePath, testUuid, new UTF8Encoding(false));
                    string loadedUuid = File.ReadAllText(idFilePath, Encoding.UTF8).Trim();

                    using (LoopbackHttpServer server = new LoopbackHttpServer(delegate(CapturedHttpRequest req)
                    {
                        if (string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase)
                            && string.Equals(req.Path, "/telemetry", StringComparison.OrdinalIgnoreCase))
                        {
                            return LoopbackHttpResponse.Json(200, "{\"ok\":true}");
                        }
                        if (string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase)
                            && string.Equals(req.Path, "/telemetry-500", StringComparison.OrdinalIgnoreCase))
                        {
                            return LoopbackHttpResponse.Text(500, "Internal Server Error");
                        }
                        return LoopbackHttpResponse.Text(404, "Not Found");
                    }))
                    {
                        TelemetryOptions opts = new TelemetryOptions();
                        opts.Enabled = true;
                        opts.EndpointUrl = server.BaseUrl + "/telemetry";
                        opts.Uuid = loadedUuid;
                        opts.AppVersion = "1.5.0-qa";
                        opts.Channel = "beta";
                        opts.InstallScope = "per-user";
                        opts.IsElevated = false;

                        using (TelemetryClient client = new TelemetryClient(opts, null))
                        {
                            // Record synthetic PII / secret events (Windows + spaced username + POSIX paths, JSON-quoted + KV + standalone GitHub tokens)
                            Dictionary<string, object> extra1 = new Dictionary<string, object>();
                            extra1["filePath"] = @"C:\Users\alice_secret\Documents\private.txt";
                            extra1["spacedPath"] = @"C:\Users\Jane Doe\Documents\file.txt";
                            extra1["slashPath"] = "C:/Users/bob_secret/work";
                            extra1["macPath"] = "/Users/macos_secret/Projects/repo";
                            extra1["linuxPath"] = "/home/linux_secret/config";
                            client.RecordEvent(
                                "op",
                                "qa-paths",
                                @"Failed reading C:\Users\alice_secret\Documents\private.txt C:\Users\Jane Doe\Documents\file.txt C:/Users/bob_secret/work /Users/macos_secret/repo /home/linux_secret/docs",
                                extra1);

                            Dictionary<string, object> extra2 = new Dictionary<string, object>();
                            extra2["authToken"] = "extra_secret_tok_999";
                            extra2["windowTitle"] = "PrivateBankingWindow";
                            client.RecordEvent(
                                "op",
                                "qa-secrets",
                                "Header Bearer eyJhbGciOiJIUzI1NiJ9.supersecretpayload.sig token=ghp_1234567890abcdef1234567890abcdef1234 bare ghp_StandaloneSecretToken1234567890 pat github_pat_11StandaloneSecretToken1234567890 url=https://admin:urlpass777@corp.invalid/api json={\"api_key\":\"mysecret123\",\"token\": \"abcdef123456\",\"password\": \"hunter2\"}",
                                extra2);

                            // Direct Redact() assertions for POSIX paths, spaced Windows usernames, JSON-quoted secrets, and standalone GitHub tokens
                            string redPosix = TelemetryClient.Redact("/Users/macos_secret/work /home/linux_secret/docs");
                            AssertTrue(redPosix.IndexOf("/Users/<user>/work", StringComparison.Ordinal) >= 0
                                && redPosix.IndexOf("/home/<user>/docs", StringComparison.Ordinal) >= 0,
                                "U3 Redact() expected POSIX placeholders, got: " + redPosix);
                            string redTok = TelemetryClient.Redact("standalone ghp_StandaloneSecretToken1234567890 and github_pat_11StandaloneSecretToken1234567890");
                            AssertTrue(redTok.IndexOf("<redacted-token>", StringComparison.Ordinal) >= 0
                                && redTok.IndexOf("StandaloneSecretToken", StringComparison.OrdinalIgnoreCase) < 0,
                                "U3 Redact() expected <redacted-token>, got: " + redTok);

                            string redSpacedBs = TelemetryClient.Redact(@"C:\Users\Jane Doe\Documents\file.txt");
                            AssertTrue(redSpacedBs == @"C:\Users\<redacted>\Documents\file.txt"
                                && redSpacedBs.IndexOf("Jane", StringComparison.OrdinalIgnoreCase) < 0
                                && redSpacedBs.IndexOf("Doe", StringComparison.OrdinalIgnoreCase) < 0,
                                "U3 Redact() spaced Windows backslash username failed, got: " + redSpacedBs);
                            string redSpacedSl = TelemetryClient.Redact("C:/Users/Jane Doe/Documents/file.txt");
                            AssertTrue(redSpacedSl == "C:/Users/<redacted>/Documents/file.txt"
                                && redSpacedSl.IndexOf("Jane", StringComparison.OrdinalIgnoreCase) < 0
                                && redSpacedSl.IndexOf("Doe", StringComparison.OrdinalIgnoreCase) < 0,
                                "U3 Redact() spaced Windows slash username failed, got: " + redSpacedSl);

                            string redJson1 = TelemetryClient.Redact("{\"api_key\":\"mysecret123\"}");
                            AssertTrue(redJson1 == "{\"api_key\":\"<redacted>\"}", "U3 Redact() JSON api_key failed: " + redJson1);
                            string redJson2 = TelemetryClient.Redact("{\"token\": \"abcdef123456\"}");
                            AssertTrue(redJson2 == "{\"token\": \"<redacted>\"}", "U3 Redact() JSON token failed: " + redJson2);
                            string redJson3 = TelemetryClient.Redact("{\"password\": \"hunter2\"}");
                            AssertTrue(redJson3 == "{\"password\": \"<redacted>\"}", "U3 Redact() JSON password failed: " + redJson3);
                            string redKv1 = TelemetryClient.Redact("token=abc123");
                            AssertTrue(redKv1 == "token=<redacted>", "U3 Redact() token= failed: " + redKv1);
                            string redKv2 = TelemetryClient.Redact("api_key: xyz789");
                            AssertTrue(redKv2 == "api_key: <redacted>", "U3 Redact() api_key: failed: " + redKv2);

                            client.RecordEvent(
                                "diag",
                                "qa-network",
                                "Contact secret.person@example.org hosts 192.168.42.7 and 10.10.102.1 and 172.16.20.30",
                                null);

                            // Call RecordCrash TWICE with identical exception type & stack trace -> 5-min dedupe collapses to 1
                            Exception crash1 = CreateSyntheticCrashException();
                            Exception crash2 = CreateSyntheticCrashException();
                            client.RecordCrash("qa-dedupe", crash1);
                            client.RecordCrash("qa-dedupe", crash2);

                            // Flush synchronously and wait for any error-triggered async flush to complete cleanly
                            string flushDetail;
                            client.FlushSync(10000, out flushDetail);

                            Stopwatch settleSw = Stopwatch.StartNew();
                            while (settleSw.ElapsedMilliseconds < 4000)
                            {
                                TelemetryStats stNow = client.GetStats();
                                if (stNow.QueuedCount == 0 && CountPostsToPath(server.GetRequestsSnapshot(), "/telemetry") >= 1)
                                {
                                    break;
                                }
                                if (stNow.QueuedCount > 0)
                                {
                                    client.FlushSync(5000, out flushDetail);
                                }
                                Thread.Sleep(100);
                            }
                            Thread.Sleep(150);

                            List<CapturedHttpRequest> posts = GetPostsToPath(server.GetRequestsSnapshot(), "/telemetry");
                            if (posts.Count < 1)
                            {
                                throw new Exception("U3 expected >= 1 HTTP POST to /telemetry, got 0 (detail=" + flushDetail + ")");
                            }

                            JavaScriptSerializer serializer = new JavaScriptSerializer();
                            int totalEvents = 0;
                            int crashEvents = 0;
                            string[] forbiddenTokens = new string[]
                            {
                                "alice_secret",
                                "Jane Doe",
                                "Jane",
                                "Doe",
                                "bob_secret",
                                "macos_secret",
                                "linux_secret",
                                "eyJhbGci",
                                "supersecretpayload",
                                "ghp_123456",
                                "StandaloneSecretToken",
                                "github_pat_11",
                                "urlpass777",
                                "extra_secret_tok_999",
                                "PrivateBankingWindow",
                                "mysecret123",
                                "abcdef123456",
                                "hunter2",
                                "secret.person@example.org",
                                "192.168.42.7",
                                "10.10.102.1",
                                "172.16.20.30"
                            };

                            for (int p = 0; p < posts.Count; p++)
                            {
                                AssertTrue(posts[p].RawBody != null && posts[p].RawBody.Length > 0, "U3 telemetry POST body must be non-empty");
                                string body = posts[p].BodyText ?? "";
                                for (int t = 0; t < forbiddenTokens.Length; t++)
                                {
                                    if (body.IndexOf(forbiddenTokens[t], StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        throw new Exception("U3 PII/secret LEAK detected in telemetry POST body: token=" + forbiddenTokens[t]);
                                    }
                                }

                                Dictionary<string, object> env = serializer.DeserializeObject(body) as Dictionary<string, object>;
                                if (env == null)
                                {
                                    throw new Exception("U3 telemetry POST body did not parse as JSON object");
                                }

                                string uuidVal = ReadDictString(env, "uuid");
                                Guid parsedGuid;
                                AssertTrue(Guid.TryParseExact(uuidVal, "D", out parsedGuid) && string.Equals(uuidVal, loadedUuid, StringComparison.OrdinalIgnoreCase),
                                    "U3 envelope uuid mismatch: " + uuidVal);
                                AssertTrue(ReadDictString(env, "version") == "1.5.0-qa", "U3 envelope version mismatch");
                                AssertTrue(!string.IsNullOrEmpty(ReadDictString(env, "os")), "U3 envelope os must be non-empty");
                                string archVal = ReadDictString(env, "arch");
                                AssertTrue(archVal == "ARM64" || archVal == "x64", "U3 envelope arch unexpected: " + archVal);

                                object eventsObj;
                                IList eventsList = (env.TryGetValue("events", out eventsObj) ? (eventsObj as IList) : null);
                                if (eventsList == null)
                                {
                                    throw new Exception("U3 envelope missing events array");
                                }

                                for (int eIdx = 0; eIdx < eventsList.Count; eIdx++)
                                {
                                    totalEvents++;
                                    Dictionary<string, object> ev = eventsList[eIdx] as Dictionary<string, object>;
                                    if (ev != null && string.Equals(ReadDictString(ev, "cat"), "crash", StringComparison.OrdinalIgnoreCase))
                                    {
                                        crashEvents++;
                                    }
                                }
                            }

                            if (crashEvents != 1)
                            {
                                throw new Exception("U3 expected 5-min crash dedupe to emit exactly 1 crash event, got " + crashEvents);
                            }
                            if (totalEvents != 4)
                            {
                                throw new Exception("U3 expected 4 total events (3 PII events + 1 deduplicated crash), got " + totalEvents);
                            }

                            // Opt-out: disable telemetry, record more events + flush -> 0 new POSTs
                            int postsBeforeOptOut = CountPostsToPath(server.GetRequestsSnapshot(), "/telemetry");
                            TelemetryOptions optOut = opts.Clone();
                            optOut.Enabled = false;
                            client.UpdateOptions(optOut);

                            client.RecordEvent("op", "after-opt-out", "should not be queued or sent", null);
                            client.RecordEvent("error", "after-opt-out", "error should not flush", null);
                            client.RecordCrash("qa-opt-out", crash1);

                            string optOutDetail;
                            bool optOutFlushOk = client.FlushSync(3000, out optOutDetail);
                            Thread.Sleep(250);

                            int postsAfterOptOut = CountPostsToPath(server.GetRequestsSnapshot(), "/telemetry");
                            if (optOutFlushOk)
                            {
                                throw new Exception("U3 FlushSync should return false when telemetry is disabled");
                            }
                            AssertTrue(!string.IsNullOrEmpty(optOutDetail), "U3 disabled FlushSync must return diagnostic detail");
                            r.Metrics["optOutDetail"] = optOutDetail;
                            if (postsAfterOptOut != postsBeforeOptOut)
                            {
                                throw new Exception("U3 opt-out violated: received " + (postsAfterOptOut - postsBeforeOptOut) + " new POST(s) while Enabled=false");
                            }

                            TelemetryStats finalStats = client.GetStats();
                            AssertTrue(!finalStats.Enabled && finalStats.QueuedCount == 0 && string.IsNullOrEmpty(finalStats.Uuid),
                                "U3 disabled TelemetryStats must clear enabled/queue/uuid");

                            // Verify HTTP 500 counts as failed (NOT delivered; sentBatches stays 0)
                            TelemetryOptions opts500 = opts.Clone();
                            opts500.EndpointUrl = server.BaseUrl + "/telemetry-500";
                            using (TelemetryClient client500 = new TelemetryClient(opts500, null))
                            {
                                client500.RecordEvent("op", "qa-500", "http 500 failure verification", null);
                                string flush500Detail;
                                bool flush500Ok = client500.FlushSync(5000, out flush500Detail);
                                TelemetryStats st500 = client500.GetStats();

                                AssertTrue(!flush500Ok, "U3 HTTP 500 FlushSync must return false");
                                AssertTrue(st500.SentBatches == 0 && st500.SentEvents == 0,
                                    "U3 HTTP 500 must NOT increment sentBatches/sentEvents, got sentBatches=" + st500.SentBatches + " sentEvents=" + st500.SentEvents);
                                AssertTrue(st500.FailedBatches >= 1,
                                    "U3 HTTP 500 must increment failedBatches, got " + st500.FailedBatches);
                                AssertTrue(st500.QueuedCount == 1,
                                    "U3 HTTP 500 must re-queue unsent event, got queuedCount=" + st500.QueuedCount);
                                AssertTrue(st500.LastError.IndexOf("500", StringComparison.Ordinal) >= 0,
                                    "U3 HTTP 500 expected 500 in lastError, got: " + st500.LastError);

                                r.Metrics["http500SentBatches"] = st500.SentBatches;
                                r.Metrics["http500FailedBatches"] = st500.FailedBatches;
                                r.Metrics["http500Detail"] = flush500Detail;

                                TelemetryOptions disable500 = opts500.Clone();
                                disable500.Enabled = false;
                                client500.UpdateOptions(disable500);
                            }

                            r.Metrics["postCountBeforeOptOut"] = postsBeforeOptOut;
                            r.Metrics["postCountAfterOptOut"] = postsAfterOptOut;
                            r.Metrics["totalEvents"] = totalEvents;
                            r.Metrics["crashEvents"] = crashEvents;
                            r.Metrics["forbiddenTokensChecked"] = forbiddenTokens.Length;
                            return string.Format(
                                CultureInfo.InvariantCulture,
                                "POSTs={0}, Events={1} (CrashDeduped={2}), 0/{3} PII leaks (JSON+SpacedUser OK), OptOutNewPosts=0, Http500Failed=OK",
                                postsBeforeOptOut, totalEvents, crashEvents, forbiddenTokens.Length);
                        }
                    }
                }
                finally
                {
                    TryDeleteDirectoryQuiet(tempDir);
                }
            });
        }

        // ------------------------------------------------------------------
        // U4: DiagnosticsExporter Redacted .zip Integrity & Zero-PII Verification
        // ------------------------------------------------------------------
        private static void RunU4DiagnosticsExporterZip(QaReport report)
        {
            report.RunTest("Suite6", "U4", "DiagnosticsExporter Redacted .zip Integrity & Zero-PII Verification", delegate(QaTestResult r)
            {
                string tempRoot = Path.Combine(Path.GetTempPath(), "mmf_qa_u4_" + Guid.NewGuid().ToString("N"));
                string logsDir = Path.Combine(tempRoot, "logs");
                string profilesDir = Path.Combine(tempRoot, "profiles");
                string cfgPath = Path.Combine(tempRoot, "config.ini");
                string logPath = Path.Combine(logsDir, "bridge_live.log");
                string profilePath = Path.Combine(profilesDir, "work.ini");
                string zipPath = Path.Combine(tempRoot, "qa_diagnostics.zip");

                Directory.CreateDirectory(logsDir);
                Directory.CreateDirectory(profilesDir);

                try
                {
                    File.WriteAllText(cfgPath,
                        "[global]\r\n"
                        + "Enabled=true\r\n"
                        + "UpdateCustomFeedUrl=https://updates.example.org/appcast.json?token=SUPERSECRET999\r\n"
                        + "LastExportPath=C:\\Users\\charlie_secret\\foo\\config_copy.ini\r\n",
                        new UTF8Encoding(false));

                    File.WriteAllText(logPath,
                        "[2026-12-26 10:00:00] Started from C:\\Users\\charlie_secret\\Desktop\\mmf\r\n"
                        + "[2026-12-26 10:00:01] Auth header Bearer eyJSECRET12345\r\n"
                        + "[2026-12-26 10:00:02] Contact private@corp.example host 10.10.102.1\r\n",
                        new UTF8Encoding(false));

                    File.WriteAllText(profilePath,
                        "[global]\r\n"
                        + "ActiveProfileName=Work\r\n"
                        + "Notes=owner private@corp.example dir C:\\Users\\charlie_secret\\work\r\n",
                        new UTF8Encoding(false));

                    DriverSetupStatus driverSt = new DriverSetupStatus();
                    driverSt.PtpConnected = true;
                    driverSt.PtpDevicePresent = true;
                    driverSt.TestSigningEnabled = true;
                    driverSt.SecureBootEnabled = false;
                    driverSt.Recommendation = DriverSetupRecommendation.Ready;
                    driverSt.DriverDir = @"C:\Users\charlie_secret\AppData\Local\Programs\Mac Mouse Fix\drivers\arm64";
                    driverSt.CertFilePath = @"C:\Users\charlie_secret\cert\MacMouseFixTestDriver.cer";
                    driverSt.UsbipInfPath = @"C:\Users\charlie_secret\AppData\Local\Programs\Mac Mouse Fix\drivers\arm64\usbip\usbip2_ude.inf";

                    TelemetryStats telemStats = new TelemetryStats();
                    telemStats.Enabled = true;
                    telemStats.Uuid = Guid.NewGuid().ToString("D").ToLowerInvariant();
                    telemStats.LastError = "Auth Bearer eyJSECRET12345 from 10.10.102.1";

                    string exportErr;
                    bool exported = DiagnosticsExporter.ExportToZip(
                        zipPath,
                        "1.5.0-qa",
                        cfgPath,
                        profilesDir,
                        logsDir,
                        driverSt,
                        telemStats,
                        "Work",
                        out exportErr);

                    if (!exported)
                    {
                        throw new Exception("U4 DiagnosticsExporter.ExportToZip failed: " + exportErr);
                    }
                    if (!File.Exists(zipPath))
                    {
                        throw new Exception("U4 exported zip file not found at " + zipPath);
                    }
                    long zipBytes = new FileInfo(zipPath).Length;
                    if (zipBytes <= 0)
                    {
                        throw new Exception("U4 exported zip is empty");
                    }

                    string[] forbiddenTokens = new string[]
                    {
                        "charlie_secret",
                        "SUPERSECRET999",
                        "eyJSECRET12345",
                        "private@corp.example",
                        "10.10.102.1"
                    };

                    HashSet<string> entryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int entriesScanned = 0;
                    bool sawRedactedMarker = false;
                    bool sawEmailMarker = false;
                    bool sawPrivateIpMarker = false;
                    string summaryText = "";

                    using (ZipArchive zip = ZipFile.OpenRead(zipPath))
                    {
                        for (int i = 0; i < zip.Entries.Count; i++)
                        {
                            ZipArchiveEntry entry = zip.Entries[i];
                            string normName = entry.FullName.Replace('\\', '/');
                            entryNames.Add(normName);

                            using (Stream es = entry.Open())
                            using (StreamReader sr = new StreamReader(es, Encoding.UTF8))
                            {
                                string text = sr.ReadToEnd();
                                entriesScanned++;
                                if (string.Equals(normName, "summary.json", StringComparison.OrdinalIgnoreCase))
                                {
                                    summaryText = text;
                                }
                                if (text.IndexOf("<redacted>", StringComparison.Ordinal) >= 0) sawRedactedMarker = true;
                                if (text.IndexOf("<redacted-email>", StringComparison.Ordinal) >= 0) sawEmailMarker = true;
                                if (text.IndexOf("<private-ip>", StringComparison.Ordinal) >= 0) sawPrivateIpMarker = true;

                                for (int t = 0; t < forbiddenTokens.Length; t++)
                                {
                                    if (text.IndexOf(forbiddenTokens[t], StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        throw new Exception("U4 PII/secret LEAK in zip entry '" + normName + "': token=" + forbiddenTokens[t]);
                                    }
                                }
                            }
                        }
                    }

                    AssertTrue(entryNames.Contains("summary.json"), "U4 zip missing summary.json");
                    AssertTrue(entryNames.Contains("config.ini"), "U4 zip missing config.ini");
                    AssertTrue(entryNames.Contains("logs/bridge_live.log"), "U4 zip missing logs/bridge_live.log");
                    AssertTrue(entryNames.Contains("profiles/work.ini"), "U4 zip missing profiles/work.ini");
                    AssertTrue(sawRedactedMarker && sawEmailMarker && sawPrivateIpMarker,
                        "U4 expected redaction placeholders (<redacted>, <redacted-email>, <private-ip>) inside exported zip");

                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> summaryObj = ser.DeserializeObject(summaryText) as Dictionary<string, object>;
                    AssertTrue(summaryObj != null && ReadDictString(summaryObj, "version") == "1.5.0-qa",
                        "U4 summary.json must be valid JSON with expected version");
                    Dictionary<string, object> driverSummaryObj = summaryObj["driverStatus"] as Dictionary<string, object>;
                    AssertTrue(driverSummaryObj != null
                        && ReadDictString(driverSummaryObj, "usbipInfPath").IndexOf("<redacted>", StringComparison.Ordinal) >= 0,
                        "U4 summary.json driverStatus.usbipInfPath must be redacted");

                    // Regression check (P0-1): pre-seeded 2-line config.ini with only PtpBackend=usbip
                    // must preserve all default button remaps and default AppRules.
                    string seededCfgPath = Path.Combine(tempRoot, "seeded_usbip.ini");
                    File.WriteAllText(seededCfgPath, "[global]\r\nPtpBackend=usbip\r\n", new UTF8Encoding(false));
                    MmfConfig seededCfg = MmfConfig.LoadFrom(seededCfgPath);
                    AssertTrue(seededCfg != null && seededCfg.PtpBackend == "usbip",
                        "U4 P0-1 seeded config must keep PtpBackend == usbip");
                    ButtonRemap seededMid = seededCfg.GetButtonRemap(MmfConfig.ButtonMiddle);
                    ButtonRemap seededBack = seededCfg.GetButtonRemap(MmfConfig.ButtonBack);
                    ButtonRemap seededFwd = seededCfg.GetButtonRemap(MmfConfig.ButtonForward);
                    AssertTrue(seededMid != null && seededMid.ScrollAction == RemapAction.PinchZoom && seededMid.DragAction == RemapAction.SmoothPanScroll,
                        "U4 P0-1 seeded config lost default Middle button remaps");
                    AssertTrue(seededBack != null && seededBack.ClickAction == RemapAction.BrowserBack && seededBack.ScrollAction == RemapAction.HorizontalScroll && seededBack.DragAction == RemapAction.TaskView,
                        "U4 P0-1 seeded config lost default Back button remaps");
                    AssertTrue(seededFwd != null && seededFwd.ClickAction == RemapAction.BrowserForward && seededFwd.ScrollAction == RemapAction.Volume && seededFwd.DragAction == RemapAction.ShowDesktop,
                        "U4 P0-1 seeded config lost default Forward button remaps");
                    AssertTrue(seededCfg.FindRuleForProcess("rust-explorer.exe") != null
                        && seededCfg.FindRuleForProcess("notepad.exe") != null,
                        "U4 P0-1 seeded config lost default AppRules (rust-explorer.exe, notepad.exe)");

                    // Explicit [button:*] section with zero [app:*] sections must NOT resurrect deleted AppRules.
                    string noAppsCfgPath = Path.Combine(tempRoot, "explicit_buttons_no_apps.ini");
                    File.WriteAllText(
                        noAppsCfgPath,
                        "[global]\r\nPtpBackend=auto\r\n[button:0]\r\nButtonId=3\r\nClickAction=1\r\nScrollAction=3\r\nDragAction=2\r\n",
                        new UTF8Encoding(false));
                    MmfConfig noAppsCfg = MmfConfig.LoadFrom(noAppsCfgPath);
                    AssertTrue(noAppsCfg != null && noAppsCfg.AppRules.Count == 0,
                        "U4 P0-1 explicit button section with no app sections must keep AppRules empty");

                    r.Metrics["zipBytes"] = zipBytes;
                    r.Metrics["entriesScanned"] = entriesScanned;
                    r.Metrics["forbiddenTokensChecked"] = forbiddenTokens.Length;
                    r.Metrics["seededConfigRegressionOk"] = true;
                    return string.Format(
                        CultureInfo.InvariantCulture,
                        "Zip={0}B, Entries={1} (summary.json, config.ini, logs/bridge_live.log, profiles/work.ini), 0/{2} PII leaks, SeededConfigDefaults=OK",
                        zipBytes, entriesScanned, forbiddenTokens.Length);
                }
                finally
                {
                    TryDeleteDirectoryQuiet(tempRoot);
                }
            });
        }

        // ------------------------------------------------------------------
        // U5: DriverSetupHelper Live Probe & 3-Path Decision Matrix
        // ------------------------------------------------------------------
        private static void RunU5DriverSetupHelperMatrix(QaReport report, BridgeProcessManager bridge, string bridgeDir)
        {
            report.RunTest("Suite6", "U5", "DriverSetupHelper Live Probe & 3-Path Decision Matrix", delegate(QaTestResult r)
            {
                string tempRoot = Path.Combine(Path.GetTempPath(), "mmf_qa_u5_" + Guid.NewGuid().ToString("N"));
                string emptyAppDir = Path.Combine(tempRoot, "empty_app");
                string stagedAppDir = Path.Combine(tempRoot, "staged_app");

                try
                {
                    // Stop running bridge briefly so \\.\MmfVhfPtp exclusive handle can be probed directly
                    if (bridge != null)
                    {
                        bridge.StopAllInstances();
                    }

                    MmfPtpStateSnapshot ptpSnap;
                    int ptpErr;
                    bool livePtpConnected = ProbeLivePtpWithRetry(out ptpSnap, out ptpErr);

                    DriverSetupStatus liveStatus = DriverSetupHelper.Probe(livePtpConnected, bridgeDir);
                    r.Metrics["livePtpConnected"] = liveStatus.PtpConnected;
                    r.Metrics["livePtpDevicePresent"] = liveStatus.PtpDevicePresent;
                    r.Metrics["livePtpErr"] = ptpErr;
                    r.Metrics["livePtpInputMode"] = (int)ptpSnap.InputMode;
                    r.Metrics["testSigningEnabled"] = liveStatus.TestSigningEnabled;
                    r.Metrics["secureBootEnabled"] = liveStatus.SecureBootEnabled;
                    r.Metrics["isArm64"] = liveStatus.IsArm64;
                    r.Metrics["liveRecommendation"] = liveStatus.Recommendation.ToString();

                    if (!liveStatus.TestSigningEnabled)
                    {
                        throw new Exception("U5 expected TestSigningEnabled == true on Lux-Tiny11-ARM");
                    }
                    if (liveStatus.SecureBootEnabled)
                    {
                        throw new Exception("U5 expected SecureBootEnabled == false on Lux-Tiny11-ARM");
                    }
                    if (!liveStatus.PtpConnected || !liveStatus.PtpDevicePresent)
                    {
                        throw new Exception("U5 expected live \\\\.\\MmfVhfPtp connected & present (ptpErr=" + ptpErr + ")");
                    }
                    if (liveStatus.Recommendation != DriverSetupRecommendation.Ready)
                    {
                        throw new Exception("U5 expected live Recommendation == Ready, got " + liveStatus.Recommendation);
                    }
                    AssertTrue(!string.IsNullOrEmpty(liveStatus.SummaryText) && !string.IsNullOrEmpty(liveStatus.DetailText),
                        "U5 liveStatus SummaryText and DetailText must be non-empty");

                    Dictionary<string, object> liveDict = liveStatus.ToDictionary();
                    AssertTrue(ReadDictString(liveDict, "recommendation") == "Ready", "U5 ToDictionary recommendation must be Ready");

                    // Verify DriverFilesMissing when ptpConnected=false and appDir has no driver package
                    Directory.CreateDirectory(emptyAppDir);
                    DriverSetupStatus missingStatus = DriverSetupHelper.Probe(false, emptyAppDir);
                    AssertTrue(!missingStatus.DriverFilesPresent, "U5 emptyDir must report DriverFilesPresent == false");
                    AssertTrue(missingStatus.Recommendation == DriverSetupRecommendation.DriverFilesMissing,
                        "U5 emptyDir must recommend DriverFilesMissing, got " + missingStatus.Recommendation);

                    // Verify ptpConnected=true still yields Ready even when driver files are absent
                    DriverSetupStatus readyNoFiles = DriverSetupHelper.Probe(true, emptyAppDir);
                    AssertTrue(readyNoFiles.Recommendation == DriverSetupRecommendation.Ready,
                        "U5 ptpConnected=true must recommend Ready regardless of bundled files");

                    // Verify Path 1 (ptpConnected=false, testSigning=true, secureBoot=false, driverFilesPresent=true) -> InstallDriverNow
                    string archSub = liveStatus.IsArm64 ? "arm64" : "x64";
                    string synthDriverDir = Path.Combine(Path.Combine(stagedAppDir, "drivers"), archSub);
                    Directory.CreateDirectory(synthDriverDir);
                    File.WriteAllText(Path.Combine(stagedAppDir, DriverSetupHelper.InstallScriptName), "# qa stub\r\n", new UTF8Encoding(false));
                    File.WriteAllText(Path.Combine(synthDriverDir, DriverSetupHelper.DriverInfName), "; qa stub\r\n", new UTF8Encoding(false));
                    File.WriteAllText(Path.Combine(synthDriverDir, DriverSetupHelper.DriverSysName), "stub", new UTF8Encoding(false));
                    File.WriteAllText(Path.Combine(synthDriverDir, DriverSetupHelper.DriverCatName), "stub", new UTF8Encoding(false));

                    DriverSetupStatus path1Status = DriverSetupHelper.Probe(false, stagedAppDir);
                    AssertTrue(path1Status.DriverFilesPresent, "U5 stagedDir must report DriverFilesPresent == true");
                    AssertTrue(path1Status.Recommendation == DriverSetupRecommendation.InstallDriverNow,
                        "U5 Path 1 (ptp=false, testSigning=true, secureBoot=false) expected InstallDriverNow, got " + path1Status.Recommendation);

                    // Verify install scope & updater scope flag detection
                    AssertTrue(DriverSetupHelper.DetectInstallScope(@"C:\Program Files\Mac Mouse Fix") == "all-users",
                        "U5 Program Files must detect all-users");
                    AssertTrue(DriverSetupHelper.DetectInstallScope(@"C:\Users\lux\AppData\Local\Programs\Mac Mouse Fix") == "per-user",
                        "U5 LocalAppData must detect per-user");
                    AssertTrue(AutoUpdater.ResolveScopeFlag(@"C:\Program Files\Mac Mouse Fix", false) == "/ALLUSERS",
                        "U5 Program Files must resolve /ALLUSERS");
                    AssertTrue(AutoUpdater.ResolveScopeFlag(@"C:\Users\lux\AppData\Local\Programs\Mac Mouse Fix", true) == "/CURRENTUSER",
                        "U5 LocalAppData must resolve /CURRENTUSER");

                    // Verify all 3 decision paths + Ready + DriverFilesMissing via DriverSetupHelper pure helper if exported
                    // (or verify enum contract + reference decision matrix against observed live Probe outputs).
                    AssertTrue((int)DriverSetupRecommendation.Ready == 0, "Enum Ready == 0");
                    AssertTrue((int)DriverSetupRecommendation.InstallDriverNow == 1, "Enum InstallDriverNow == 1");
                    AssertTrue((int)DriverSetupRecommendation.EnableTestModeAndReboot == 2, "Enum EnableTestModeAndReboot == 2");
                    AssertTrue((int)DriverSetupRecommendation.DisableSecureBootGuide == 3, "Enum DisableSecureBootGuide == 3");
                    AssertTrue((int)DriverSetupRecommendation.DriverFilesMissing == 4, "Enum DriverFilesMissing == 4");

                    MethodInfo evalMethod = FindPureDecisionMethod();
                    if (evalMethod == null)
                    {
                        throw new Exception("U5 expected public static DriverSetupHelper.EvaluateRecommendation(bool,bool,bool,bool,bool)");
                    }
                    bool invokedPureHelper = true;
                    AssertPureDecision(evalMethod, true, true, true, false, false, DriverSetupRecommendation.Ready);
                    AssertPureDecision(evalMethod, false, true, true, false, false, DriverSetupRecommendation.InstallDriverNow);
                    AssertPureDecision(evalMethod, false, true, false, false, false, DriverSetupRecommendation.EnableTestModeAndReboot);
                    AssertPureDecision(evalMethod, false, true, false, true, false, DriverSetupRecommendation.DisableSecureBootGuide);
                    AssertPureDecision(evalMethod, false, false, true, false, false, DriverSetupRecommendation.DriverFilesMissing);
                    AssertPureDecision(evalMethod, false, true, false, true, true, DriverSetupRecommendation.InstallDriverNow);
                    // Cross-check reference matrix consistency too
                    AssertTrue(EvaluateExpectedMatrix(false, true, false, true, false) == DriverSetupRecommendation.DisableSecureBootGuide, "Matrix Path 3");

                    r.Metrics["path1LiveProbe"] = path1Status.Recommendation.ToString();
                    r.Metrics["missingFilesProbe"] = missingStatus.Recommendation.ToString();
                    r.Metrics["pureDecisionHelperInvoked"] = invokedPureHelper;
                    return string.Format(
                        CultureInfo.InvariantCulture,
                        "Live=Ready(TestSigning=True,SecureBoot=False,PTP=True,Arch={0}), Path1=InstallDriverNow, Missing=DriverFilesMissing, PureHelper={1}",
                        archSub, invokedPureHelper);
                }
                finally
                {
                    TryDeleteDirectoryQuiet(tempRoot);
                }
            });
        }

        // ------------------------------------------------------------------
        // U6: Real Inno Setup 6 .exe Silent Per-User Install & Clean Uninstall
        // ------------------------------------------------------------------
        private static void RunU6InnoSetupSilentInstallUninstall(
            QaReport report,
            BridgeProcessManager bridge,
            string bridgeDir,
            string qaDir,
            string installerExeArg)
        {
            report.RunTest("Suite6", "U6", "Real Inno Setup 6 .exe Silent Per-User Install & Clean Uninstall", delegate(QaTestResult r)
            {
                string searchedInfo;
                string installerExe = ResolveInstallerExePath(installerExeArg, bridgeDir, qaDir, out searchedInfo);
                if (string.IsNullOrEmpty(installerExe) || !File.Exists(installerExe))
                {
                    throw new FileNotFoundException(
                        "U6 Inno Setup installer .exe not found. Pass --installer-exe <path>, set MMF_INSTALLER_EXE, or run build_installer.ps1. Searched: " + searchedInfo);
                }

                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string installDir = Path.Combine(localAppData, "MmfInstallerQaTest");
                string uninsExe = Path.Combine(installDir, "unins000.exe");
                string logBase = Path.Combine(Path.GetTempPath(), "mmf_qa_u6_" + Guid.NewGuid().ToString("N"));
                string installLog = logBase + "_install.log";
                string uninstallLog = logBase + "_uninstall.log";

                string configPath = ConfigIniHelper.DefaultConfigPath;
                bool configExistedBefore = File.Exists(configPath);
                string configShaBefore = configExistedBefore ? ConfigIniHelper.ComputeSha256(configPath) : "";
                string startupRegBefore = ConfigIniHelper.ReadStartupRegValue();
                string desktopShortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Mac Mouse Fix.lnk");
                bool desktopExistedBefore = File.Exists(desktopShortcut);
                string desktopShaBefore = desktopExistedBefore ? ConfigIniHelper.ComputeSha256(desktopShortcut) : "";
                string startMenuShortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Mac Mouse Fix.lnk");
                bool startMenuExistedBefore = File.Exists(startMenuShortcut);
                string startMenuShaBefore = startMenuExistedBefore ? ConfigIniHelper.ComputeSha256(startMenuShortcut) : "";

                if (bridge != null)
                {
                    bridge.StopAllInstances();
                }
                MmfPtpStateSnapshot ptpBeforeSnap;
                int ptpBeforeErr;
                bool ptpAliveBefore = ProbeLivePtpWithRetry(out ptpBeforeSnap, out ptpBeforeErr);

                bool uninstalled = false;
                r.Metrics["installerExe"] = installerExe;
                r.Metrics["installDir"] = installDir;
                r.Metrics["configShaBefore"] = configShaBefore;
                r.Metrics["ptpAliveBefore"] = ptpAliveBefore;
                r.Metrics["ptpBeforeInputMode"] = (int)ptpBeforeSnap.InputMode;

                try
                {
                    // Clean any stale leftover from an earlier aborted QA run
                    if (File.Exists(uninsExe))
                    {
                        int staleExit;
                        RunProcessWithTimeout(uninsExe, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", 60000, out staleExit);
                        r.Metrics["staleUninstallExitCode"] = staleExit;
                        WaitForFileGone(Path.Combine(installDir, "MmfWinBridge.exe"), 5000);
                    }
                    TryDeleteDirectoryQuiet(installDir);

                    // 1. Silent isolated per-user install (no icons, no tasks, no autostart, no driver, no launch)
                    string installArgs = string.Format(
                        CultureInfo.InvariantCulture,
                        "/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /DIR=\"{0}\" /TASKS=\"\" --no-launch /LOG=\"{1}\"",
                        installDir,
                        installLog);

                    int installExit;
                    bool installFinished = RunProcessWithTimeout(installerExe, installArgs, 60000, out installExit);
                    r.Metrics["installExitCode"] = installExit;
                    if (!installFinished)
                    {
                        throw new TimeoutException("U6 Inno Setup silent install timed out after 60s");
                    }
                    if (installExit != 0)
                    {
                        throw new Exception("U6 Inno Setup silent install failed with exit code " + installExit + ReadLogTailSummary(installLog));
                    }

                    // 2. Verify all expected payload files installed into installDir
                    string[] expectedFiles = new string[]
                    {
                        "MmfWinBridge.exe",
                        "MmfSettingsApp.html",
                        "MmfWinBridge.exe.manifest",
                        "WebView2Loader.dll",
                        "Microsoft.Web.WebView2.Core.dll",
                        "Microsoft.Web.WebView2.WinForms.dll",
                        "install_driver.ps1",
                        "uninstall_driver.ps1",
                        "install_usbip_driver.ps1",
                        @"drivers\usbip-win2-LICENSE.txt",
                        @"drivers\x64\usbip\usbip2_ude.inf",
                        @"drivers\x64\usbip\usbip2_ude.sys",
                        @"drivers\x64\usbip\usbip2_ude.cat",
                        @"drivers\arm64\usbip\usbip2_ude.inf",
                        @"drivers\arm64\usbip\usbip2_ude.sys",
                        @"drivers\arm64\usbip\usbip2_ude.cat",
                        "unins000.exe"
                    };

                    List<string> missingFiles = new List<string>();
                    for (int i = 0; i < expectedFiles.Length; i++)
                    {
                        string full = Path.Combine(installDir, expectedFiles[i]);
                        if (!File.Exists(full))
                        {
                            missingFiles.Add(expectedFiles[i]);
                        }
                    }
                    if (missingFiles.Count > 0)
                    {
                        throw new Exception("U6 installed folder missing expected file(s): " + string.Join(", ", missingFiles.ToArray()));
                    }

                    // 2b. Verify Win32 app icon on both Setup.exe and installed MmfWinBridge.exe,
                    // plus embedded tray icon manifest resources inside MmfWinBridge.exe.
                    string installedBridgeExe = Path.Combine(installDir, "MmfWinBridge.exe");
                    using (System.Drawing.Icon installerIcon = System.Drawing.Icon.ExtractAssociatedIcon(installerExe))
                    {
                        if (installerIcon == null || installerIcon.Width < 16 || installerIcon.Height < 16)
                        {
                            throw new Exception("U6 installer .exe missing valid embedded Win32 icon: " + installerExe);
                        }
                        r.Metrics["installerIconSize"] = installerIcon.Width.ToString(CultureInfo.InvariantCulture)
                            + "x" + installerIcon.Height.ToString(CultureInfo.InvariantCulture);
                    }
                    using (System.Drawing.Icon bridgeIcon = System.Drawing.Icon.ExtractAssociatedIcon(installedBridgeExe))
                    {
                        if (bridgeIcon == null || bridgeIcon.Width < 16 || bridgeIcon.Height < 16)
                        {
                            throw new Exception("U6 installed MmfWinBridge.exe missing valid embedded Win32 icon: " + installedBridgeExe);
                        }
                        r.Metrics["bridgeIconSize"] = bridgeIcon.Width.ToString(CultureInfo.InvariantCulture)
                            + "x" + bridgeIcon.Height.ToString(CultureInfo.InvariantCulture);
                    }
                    byte[] bridgeBytes = File.ReadAllBytes(installedBridgeExe);
                    bool hasTrayActiveRes = ContainsAsciiToken(bridgeBytes, "MmfWinBridge.mmf-tray-active.ico");
                    bool hasTrayPausedRes = ContainsAsciiToken(bridgeBytes, "MmfWinBridge.mmf-tray-paused.ico");
                    r.Metrics["hasTrayActiveRes"] = hasTrayActiveRes;
                    r.Metrics["hasTrayPausedRes"] = hasTrayPausedRes;
                    if (!hasTrayActiveRes || !hasTrayPausedRes)
                    {
                        throw new Exception("U6 installed MmfWinBridge.exe missing embedded tray icon resource(s): active="
                            + hasTrayActiveRes + " paused=" + hasTrayPausedRes);
                    }

                    // 3. Verify --no-launch and /TASKS="" prevented app launch, desktop icon, and HKCU Run entry
                    Thread.Sleep(400);
                    Process[] launched = Process.GetProcessesByName("MmfWinBridge");
                    int launchedCount = launched.Length;
                    for (int i = 0; i < launched.Length; i++)
                    {
                        try { launched[i].Dispose(); } catch (Exception) { }
                    }
                    if (launchedCount > 0)
                    {
                        throw new Exception("U6 --no-launch violated: MmfWinBridge.exe was launched during silent install (" + launchedCount + " process(es))");
                    }

                    if (!desktopExistedBefore && File.Exists(desktopShortcut))
                    {
                        throw new Exception("U6 /TASKS=\"\" violated: Desktop shortcut was created at " + desktopShortcut);
                    }
                    if (desktopExistedBefore)
                    {
                        if (!File.Exists(desktopShortcut) || !string.Equals(desktopShaBefore, ConfigIniHelper.ComputeSha256(desktopShortcut), StringComparison.OrdinalIgnoreCase))
                        {
                            throw new Exception("U6 /TASKS=\"\" /NOICONS violated: pre-existing Desktop shortcut was modified or deleted");
                        }
                    }
                    if (!startMenuExistedBefore && File.Exists(startMenuShortcut))
                    {
                        throw new Exception("U6 /NOICONS violated: Start Menu shortcut was created at " + startMenuShortcut);
                    }
                    if (startMenuExistedBefore)
                    {
                        if (!File.Exists(startMenuShortcut) || !string.Equals(startMenuShaBefore, ConfigIniHelper.ComputeSha256(startMenuShortcut), StringComparison.OrdinalIgnoreCase))
                        {
                            throw new Exception("U6 /NOICONS violated: pre-existing Start Menu shortcut was modified or deleted during install");
                        }
                    }

                    string startupRegAfterInstall = ConfigIniHelper.ReadStartupRegValue();
                    if (!string.Equals(startupRegAfterInstall, startupRegBefore, StringComparison.Ordinal))
                    {
                        throw new Exception("U6 /TASKS=\"\" violated: HKCU Run\\MacMouseFix changed from '"
                            + (startupRegBefore ?? "<null>") + "' to '" + (startupRegAfterInstall ?? "<null>") + "'");
                    }

                    // 4. Clean silent uninstall
                    string uninsArgs = string.Format(
                        CultureInfo.InvariantCulture,
                        "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=\"{0}\"",
                        uninstallLog);

                    int uninsExit;
                    bool uninsFinished = RunProcessWithTimeout(uninsExe, uninsArgs, 60000, out uninsExit);
                    uninstalled = true;
                    r.Metrics["uninstallExitCode"] = uninsExit;
                    if (!uninsFinished)
                    {
                        throw new TimeoutException("U6 Inno Setup silent uninstall timed out after 60s");
                    }
                    if (uninsExit != 0)
                    {
                        throw new Exception("U6 Inno Setup silent uninstall failed with exit code " + uninsExit + ReadLogTailSummary(uninstallLog));
                    }

                    // 5. Wait for Inno's detached self-deleting uninstaller process to finish removing files
                    bool bridgeGone = WaitForFileGone(Path.Combine(installDir, "MmfWinBridge.exe"), 8000);
                    WaitForFileGone(uninsExe, 6000);
                    if (!bridgeGone)
                    {
                        throw new Exception("U6 MmfWinBridge.exe still present after uninstall at " + installDir);
                    }

                    // Remove installDir if empty (allow brief settle for _iu*.tmp handle release)
                    WaitAndRemoveEmptyDir(installDir, 3000);
                    if (Directory.Exists(installDir))
                    {
                        string[] leftovers = Directory.GetFileSystemEntries(installDir);
                        if (leftovers.Length > 0)
                        {
                            throw new Exception("U6 uninstall left behind unexpected entry(s) in " + installDir + ": " + string.Join(", ", leftovers));
                        }
                    }

                    // 6. Verify %APPDATA%\MacMouseFix\config.ini SHA-256 and pre-existing shortcuts are 100% unchanged
                    bool configExistsAfter = File.Exists(configPath);
                    string configShaAfter = configExistsAfter ? ConfigIniHelper.ComputeSha256(configPath) : "";
                    r.Metrics["configShaAfter"] = configShaAfter;
                    if (configExistedBefore != configExistsAfter
                        || !string.Equals(configShaBefore, configShaAfter, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new Exception("U6 config.ini changed across install/uninstall! before=" + configShaBefore + " after=" + configShaAfter);
                    }
                    if (startMenuExistedBefore)
                    {
                        if (!File.Exists(startMenuShortcut) || !string.Equals(startMenuShaBefore, ConfigIniHelper.ComputeSha256(startMenuShortcut), StringComparison.OrdinalIgnoreCase))
                        {
                            throw new Exception("U6 /NOICONS violated: pre-existing Start Menu shortcut was modified or deleted during uninstall");
                        }
                    }
                    if (desktopExistedBefore)
                    {
                        if (!File.Exists(desktopShortcut) || !string.Equals(desktopShaBefore, ConfigIniHelper.ComputeSha256(desktopShortcut), StringComparison.OrdinalIgnoreCase))
                        {
                            throw new Exception("U6 /NOICONS violated: pre-existing Desktop shortcut was modified or deleted during uninstall");
                        }
                    }

                    // 7. Verify live MmfVhfPtp driver was NOT stripped by per-user uninstall
                    if (ptpAliveBefore)
                    {
                        MmfPtpStateSnapshot ptpAfterSnap;
                        int ptpAfterErr;
                        bool ptpAliveAfter = ProbeLivePtpWithRetry(out ptpAfterSnap, out ptpAfterErr);
                        r.Metrics["ptpAliveAfter"] = ptpAliveAfter;
                        r.Metrics["ptpAfterInputMode"] = (int)ptpAfterSnap.InputMode;
                        if (!ptpAliveAfter)
                        {
                            throw new Exception("U6 CRITICAL: per-user uninstall removed live MmfVhfPtp driver (err=" + ptpAfterErr + ")! Check setup.iss CurUninstallStepChanged IsAdmin() vs IsAdminInstallMode().");
                        }
                    }

                    r.Metrics["expectedFilesVerified"] = expectedFiles.Length;
                    return string.Format(
                        CultureInfo.InvariantCulture,
                        "Installed {0} files (exit=0, no-launch/no-tasks OK), Uninstalled cleanly (exit=0, dir gone), config.ini SHA-256 unchanged",
                        expectedFiles.Length);
                }
                finally
                {
                    // Ensure no orphaned QA install or HKCU Uninstall entry remains even if an assertion threw
                    if (!uninstalled && File.Exists(uninsExe))
                    {
                        try
                        {
                            int cleanupExit;
                            if (RunProcessWithTimeout(uninsExe, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", 60000, out cleanupExit))
                            {
                                r.Metrics["finallyCleanupUninstallExitCode"] = cleanupExit;
                            }
                            WaitForFileGone(Path.Combine(installDir, "MmfWinBridge.exe"), 5000);
                            WaitForFileGone(uninsExe, 4000);
                        }
                        catch (Exception)
                        {
                        }
                    }
                    TryDeleteDirectoryQuiet(installDir);
                    TryDeleteFileQuiet(installLog);
                    TryDeleteFileQuiet(uninstallLog);
                }
            });
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------
        private static Exception CreateSyntheticCrashException()
        {
            try
            {
                throw new InvalidOperationException(@"Synthetic QA crash at C:\Users\alice_secret\crash.log from 10.10.102.1");
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        private static string BuildAppcastJson(string version, string channel, string downloadUrl, string sha256, long sizeBytes)
        {
            Dictionary<string, object> win = new Dictionary<string, object>();
            win["version"] = version;
            win["url"] = downloadUrl;
            win["sha256"] = sha256;
            win["size"] = sizeBytes;

            Dictionary<string, object> root = new Dictionary<string, object>();
            root["version"] = version;
            root["channel"] = channel;
            root["releaseNotes"] = "QA test release " + version;
            root["publishedAt"] = "2026-12-26T00:00:00Z";
            root["windows"] = win;

            JavaScriptSerializer ser = new JavaScriptSerializer();
            return ser.Serialize(root);
        }

        private static bool ContainsAsciiToken(byte[] haystack, string token)
        {
            if (haystack == null || string.IsNullOrEmpty(token))
            {
                return false;
            }
            byte[] needle = Encoding.ASCII.GetBytes(token);
            int limit = haystack.Length - needle.Length;
            for (int i = 0; i <= limit; i++)
            {
                if (haystack[i] != needle[0])
                {
                    continue;
                }
                bool match = true;
                for (int j = 1; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                {
                    return true;
                }
            }
            return false;
        }

        private static string ComputeSha256Bytes(byte[] data)
        {
            using (SHA256Managed sha = new SHA256Managed())
            {
                byte[] hash = sha.ComputeHash(data);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
        }

        private static List<CapturedHttpRequest> GetPostsToPath(List<CapturedHttpRequest> all, string path)
        {
            List<CapturedHttpRequest> list = new List<CapturedHttpRequest>();
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].Method, "POST", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(all[i].Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(all[i]);
                }
            }
            return list;
        }

        private static int CountPostsToPath(List<CapturedHttpRequest> all, string path)
        {
            return GetPostsToPath(all, path).Count;
        }

        private static string ReadDictString(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null)
            {
                return "";
            }
            return v.ToString();
        }

        private static bool ProbeLivePtpWithRetry(out MmfPtpStateSnapshot snap, out int lastErr)
        {
            snap = new MmfPtpStateSnapshot();
            lastErr = 0;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                if (VhfMouseClient.TryReadPtpState(out snap, out lastErr))
                {
                    return true;
                }
                if (lastErr != 32)
                {
                    break;
                }
                Thread.Sleep(200);
            }
            return false;
        }

        private static MethodInfo FindPureDecisionMethod()
        {
            string[] candidateNames = new string[] { "EvaluateRecommendation", "DecideRecommendation", "ComputeRecommendation" };
            Type[] fiveBools = new Type[] { typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool) };
            for (int i = 0; i < candidateNames.Length; i++)
            {
                MethodInfo m = typeof(DriverSetupHelper).GetMethod(
                    candidateNames[i],
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    fiveBools,
                    null);
                if (m != null && m.ReturnType == typeof(DriverSetupRecommendation))
                {
                    return m;
                }
            }
            return null;
        }

        private static void AssertPureDecision(
            MethodInfo evalMethod,
            bool ptpConnected,
            bool driverFilesPresent,
            bool testSigning,
            bool secureBoot,
            bool whqlSigned,
            DriverSetupRecommendation expected)
        {
            object res = evalMethod.Invoke(null, new object[] { ptpConnected, driverFilesPresent, testSigning, secureBoot, whqlSigned });
            DriverSetupRecommendation actual = (DriverSetupRecommendation)res;
            if (actual != expected)
            {
                throw new Exception(string.Format(
                    CultureInfo.InvariantCulture,
                    "U5 decision mismatch (ptp={0},files={1},ts={2},sb={3},whql={4}): expected {5}, got {6}",
                    ptpConnected, driverFilesPresent, testSigning, secureBoot, whqlSigned, expected, actual));
            }
        }

        private static DriverSetupRecommendation EvaluateExpectedMatrix(
            bool ptpConnected,
            bool driverFilesPresent,
            bool testSigning,
            bool secureBoot,
            bool whqlSigned)
        {
            if (ptpConnected) return DriverSetupRecommendation.Ready;
            if (!driverFilesPresent) return DriverSetupRecommendation.DriverFilesMissing;
            if (testSigning || whqlSigned) return DriverSetupRecommendation.InstallDriverNow;
            if (!secureBoot) return DriverSetupRecommendation.EnableTestModeAndReboot;
            return DriverSetupRecommendation.DisableSecureBootGuide;
        }

        private static string ResolveInstallerExePath(string cliArg, string bridgeDir, string qaDir, out string searchedSummary)
        {
            List<string> searched = new List<string>();

            if (!string.IsNullOrEmpty(cliArg))
            {
                string trimmed = cliArg.Trim();
                searched.Add("--installer-exe=" + trimmed);
                if (File.Exists(trimmed))
                {
                    searchedSummary = string.Join("; ", searched.ToArray());
                    return trimmed;
                }
            }

            string envPath = Environment.GetEnvironmentVariable("MMF_INSTALLER_EXE");
            if (!string.IsNullOrEmpty(envPath))
            {
                string trimmedEnv = envPath.Trim();
                searched.Add("MMF_INSTALLER_EXE=" + trimmedEnv);
                if (File.Exists(trimmedEnv))
                {
                    searchedSummary = string.Join("; ", searched.ToArray());
                    return trimmedEnv;
                }
            }

            List<string> candidateDirs = new List<string>();
            AddInstallerCandidateDirs(candidateDirs, qaDir);
            AddInstallerCandidateDirs(candidateDirs, bridgeDir);
            AddUniqueDir(candidateDirs, @"C:\mmf-win-proto\installer\dist");
            AddUniqueDir(candidateDirs, @"C:\mmf-win-proto\installer\output");

            string newestFile = null;
            DateTime newestTime = DateTime.MinValue;
            for (int i = 0; i < candidateDirs.Count; i++)
            {
                string dir = candidateDirs[i];
                searched.Add(dir);
                if (!Directory.Exists(dir))
                {
                    continue;
                }
                string[] matches;
                try
                {
                    matches = Directory.GetFiles(dir, "MacMouseFix-*-Windows-Setup.exe", SearchOption.TopDirectoryOnly);
                }
                catch (Exception)
                {
                    continue;
                }
                for (int j = 0; j < matches.Length; j++)
                {
                    DateTime mtime = File.GetLastWriteTimeUtc(matches[j]);
                    if (newestFile == null || mtime > newestTime)
                    {
                        newestFile = matches[j];
                        newestTime = mtime;
                    }
                }
            }

            searchedSummary = string.Join("; ", searched.ToArray());
            return newestFile ?? "";
        }

        private static void AddInstallerCandidateDirs(List<string> dirs, string subDir)
        {
            if (string.IsNullOrEmpty(subDir))
            {
                return;
            }
            try
            {
                string clean = subDir.TrimEnd('\\', '/');
                string parent = Path.GetDirectoryName(clean);
                if (!string.IsNullOrEmpty(parent))
                {
                    AddUniqueDir(dirs, Path.Combine(Path.Combine(parent, "installer"), "dist"));
                    AddUniqueDir(dirs, Path.Combine(Path.Combine(parent, "installer"), "output"));
                }
            }
            catch (Exception)
            {
            }
        }

        private static void AddUniqueDir(List<string> dirs, string dir)
        {
            if (string.IsNullOrEmpty(dir))
            {
                return;
            }
            for (int i = 0; i < dirs.Count; i++)
            {
                if (string.Equals(dirs[i], dir, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            dirs.Add(dir);
        }

        private static bool RunProcessWithTimeout(string exePath, string arguments, int timeoutMs, out int exitCode)
        {
            exitCode = -1;
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = exePath;
            psi.Arguments = arguments ?? "";
            psi.WorkingDirectory = Path.GetDirectoryName(exePath) ?? "";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;

            using (Process p = Process.Start(psi))
            {
                if (p == null)
                {
                    return false;
                }
                bool exited = p.WaitForExit(timeoutMs);
                if (!exited)
                {
                    try { p.Kill(); } catch (Exception) { }
                    return false;
                }
                exitCode = p.ExitCode;
                return true;
            }
        }

        private static bool WaitForFileGone(string path, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (!File.Exists(path))
                {
                    return true;
                }
                Thread.Sleep(200);
            }
            return !File.Exists(path);
        }

        private static void WaitAndRemoveEmptyDir(string dir, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (!Directory.Exists(dir))
                {
                    return;
                }
                try
                {
                    string[] entries = Directory.GetFileSystemEntries(dir);
                    if (entries.Length == 0)
                    {
                        Directory.Delete(dir, false);
                        return;
                    }
                }
                catch (Exception)
                {
                }
                Thread.Sleep(250);
            }
        }

        private static string ReadLogTailSummary(string logPath)
        {
            try
            {
                if (!File.Exists(logPath))
                {
                    return "";
                }
                string[] lines = File.ReadAllLines(logPath);
                int start = lines.Length > 12 ? (lines.Length - 12) : 0;
                StringBuilder sb = new StringBuilder();
                sb.Append(" | log tail: ");
                for (int i = start; i < lines.Length; i++)
                {
                    if (i > start) sb.Append(" // ");
                    sb.Append(lines[i].Trim());
                }
                return sb.ToString();
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static void AssertTrue(bool cond, string message)
        {
            if (!cond)
            {
                throw new Exception("Assertion failed: " + message);
            }
        }

        private static void TryDeleteFileQuiet(string path)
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

        private static void TryDeleteDirectoryQuiet(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    if (!Directory.Exists(path))
                    {
                        return;
                    }
                    Directory.Delete(path, true);
                    return;
                }
                catch (Exception)
                {
                    Thread.Sleep(150);
                }
            }
        }

        // ------------------------------------------------------------------
        // Lightweight Self-Contained Loopback HTTP/1.1 Server (TcpListener)
        // Zero URLACL requirements, ephemeral loopback port, handles Expect: 100-continue.
        // ------------------------------------------------------------------
        private sealed class CapturedHttpRequest
        {
            public string Method;
            public string RawTarget;
            public string Path;
            public string Query;
            public Dictionary<string, string> Headers;
            public byte[] RawBody;
            public string BodyText;

            public CapturedHttpRequest()
            {
                Method = "";
                RawTarget = "";
                Path = "";
                Query = "";
                Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                RawBody = new byte[0];
                BodyText = "";
            }
        }

        private sealed class LoopbackHttpResponse
        {
            public int StatusCode;
            public string ReasonPhrase;
            public string ContentType;
            public byte[] Body;
            public Dictionary<string, string> Headers;

            public static LoopbackHttpResponse Json(int statusCode, string json)
            {
                LoopbackHttpResponse r = new LoopbackHttpResponse();
                r.StatusCode = statusCode;
                r.ReasonPhrase = StatusReason(statusCode);
                r.ContentType = "application/json; charset=utf-8";
                r.Body = Encoding.UTF8.GetBytes(json ?? "{}");
                return r;
            }

            public static LoopbackHttpResponse Text(int statusCode, string text)
            {
                LoopbackHttpResponse r = new LoopbackHttpResponse();
                r.StatusCode = statusCode;
                r.ReasonPhrase = StatusReason(statusCode);
                r.ContentType = "text/plain; charset=utf-8";
                r.Body = Encoding.UTF8.GetBytes(text ?? "");
                return r;
            }

            public static LoopbackHttpResponse Binary(int statusCode, string contentType, byte[] data)
            {
                LoopbackHttpResponse r = new LoopbackHttpResponse();
                r.StatusCode = statusCode;
                r.ReasonPhrase = StatusReason(statusCode);
                r.ContentType = string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType;
                r.Body = data ?? new byte[0];
                return r;
            }

            public static LoopbackHttpResponse Redirect(int statusCode, string location)
            {
                LoopbackHttpResponse r = new LoopbackHttpResponse();
                r.StatusCode = statusCode;
                r.ReasonPhrase = StatusReason(statusCode);
                r.ContentType = "text/plain; charset=utf-8";
                r.Body = new byte[0];
                r.Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                r.Headers["Location"] = location ?? "";
                return r;
            }

            private static string StatusReason(int code)
            {
                if (code == 200) return "OK";
                if (code == 204) return "No Content";
                if (code == 301) return "Moved Permanently";
                if (code == 302) return "Found";
                if (code == 303) return "See Other";
                if (code == 307) return "Temporary Redirect";
                if (code == 308) return "Permanent Redirect";
                if (code == 400) return "Bad Request";
                if (code == 404) return "Not Found";
                if (code == 500) return "Internal Server Error";
                return "Server Error";
            }
        }

        private sealed class LoopbackHttpServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly int _port;
            private readonly Func<CapturedHttpRequest, LoopbackHttpResponse> _handler;
            private readonly object _reqLock = new object();
            private readonly List<CapturedHttpRequest> _requests = new List<CapturedHttpRequest>();
            private readonly Thread _acceptThread;
            private volatile bool _stopped;

            public LoopbackHttpServer(Func<CapturedHttpRequest, LoopbackHttpResponse> handler)
            {
                _handler = handler;
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _acceptThread = new Thread(AcceptLoop);
                _acceptThread.IsBackground = true;
                _acceptThread.Name = "QaLoopbackHttp_" + _port.ToString(CultureInfo.InvariantCulture);
                _acceptThread.Start();
            }

            public string BaseUrl
            {
                get { return "http://127.0.0.1:" + _port.ToString(CultureInfo.InvariantCulture); }
            }

            public List<CapturedHttpRequest> GetRequestsSnapshot()
            {
                lock (_reqLock)
                {
                    return new List<CapturedHttpRequest>(_requests);
                }
            }

            public void ClearRequests()
            {
                lock (_reqLock)
                {
                    _requests.Clear();
                }
            }

            private void AcceptLoop()
            {
                while (!_stopped)
                {
                    TcpClient client = null;
                    try
                    {
                        client = _listener.AcceptTcpClient();
                    }
                    catch (SocketException)
                    {
                        if (_stopped) break;
                        continue;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    catch (InvalidOperationException)
                    {
                        break;
                    }

                    if (client != null)
                    {
                        TcpClient capturedClient = client;
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            HandleClient(capturedClient);
                        });
                    }
                }
            }

            private void HandleClient(TcpClient client)
            {
                using (client)
                {
                    try
                    {
                        client.ReceiveTimeout = 10000;
                        client.SendTimeout = 10000;
                        using (NetworkStream ns = client.GetStream())
                        {
                            CapturedHttpRequest req = ReadHttpRequest(ns);
                            if (req == null)
                            {
                                return;
                            }

                            lock (_reqLock)
                            {
                                _requests.Add(req);
                            }

                            LoopbackHttpResponse resp;
                            try
                            {
                                resp = _handler != null ? _handler(req) : LoopbackHttpResponse.Text(404, "Not Found");
                            }
                            catch (Exception ex)
                            {
                                resp = LoopbackHttpResponse.Text(500, "Handler error: " + ex.Message);
                            }

                            if (resp == null)
                            {
                                resp = LoopbackHttpResponse.Text(500, "Null response");
                            }
                            WriteHttpResponse(ns, resp);
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            private static CapturedHttpRequest ReadHttpRequest(NetworkStream ns)
            {
                using (MemoryStream headerBuf = new MemoryStream())
                {
                    byte[] chunk = new byte[4096];
                    int headerEnd = -1;
                    while (headerBuf.Length < 65536)
                    {
                        int n = ns.Read(chunk, 0, chunk.Length);
                        if (n <= 0)
                        {
                            break;
                        }
                        headerBuf.Write(chunk, 0, n);
                        byte[] cur = headerBuf.ToArray();
                        headerEnd = FindHeaderTerminator(cur);
                        if (headerEnd >= 0)
                        {
                            return ParseRequestWithBody(ns, cur, headerEnd);
                        }
                    }
                }
                return null;
            }

            private static CapturedHttpRequest ParseRequestWithBody(NetworkStream ns, byte[] initialData, int headerEnd)
            {
                string headerText = Encoding.ASCII.GetString(initialData, 0, headerEnd);
                string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0)
                {
                    return null;
                }

                string[] reqParts = lines[0].Split(' ');
                if (reqParts.Length < 2)
                {
                    return null;
                }

                CapturedHttpRequest req = new CapturedHttpRequest();
                req.Method = reqParts[0].Trim();
                req.RawTarget = reqParts[1].Trim();

                string pathAndQuery = req.RawTarget;
                if (pathAndQuery.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || pathAndQuery.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Uri absUri;
                    if (Uri.TryCreate(pathAndQuery, UriKind.Absolute, out absUri))
                    {
                        pathAndQuery = absUri.PathAndQuery;
                    }
                }

                int qIdx = pathAndQuery.IndexOf('?');
                if (qIdx >= 0)
                {
                    req.Path = pathAndQuery.Substring(0, qIdx);
                    req.Query = pathAndQuery.Substring(qIdx + 1);
                }
                else
                {
                    req.Path = pathAndQuery;
                    req.Query = "";
                }

                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon > 0)
                    {
                        string k = lines[i].Substring(0, colon).Trim();
                        string v = lines[i].Substring(colon + 1).Trim();
                        req.Headers[k] = v;
                    }
                }

                int contentLength = 0;
                string clHeader;
                if (req.Headers.TryGetValue("Content-Length", out clHeader))
                {
                    int parsed;
                    if (int.TryParse(clHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed > 0)
                    {
                        contentLength = parsed;
                    }
                }

                int bodyStart = headerEnd + 4;
                int alreadyRead = initialData.Length - bodyStart;
                if (alreadyRead < 0) alreadyRead = 0;

                string expectHeader;
                if (contentLength > 0
                    && alreadyRead < contentLength
                    && req.Headers.TryGetValue("Expect", out expectHeader)
                    && expectHeader.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    ns.Write(cont, 0, cont.Length);
                    ns.Flush();
                }

                if (contentLength > 0)
                {
                    byte[] body = new byte[contentLength];
                    int copied = alreadyRead > contentLength ? contentLength : alreadyRead;
                    if (copied > 0)
                    {
                        Buffer.BlockCopy(initialData, bodyStart, body, 0, copied);
                    }
                    int offset = copied;
                    while (offset < contentLength)
                    {
                        int n = ns.Read(body, offset, contentLength - offset);
                        if (n <= 0)
                        {
                            break;
                        }
                        offset += n;
                    }
                    if (offset < contentLength)
                    {
                        byte[] shrunk = new byte[offset];
                        Buffer.BlockCopy(body, 0, shrunk, 0, offset);
                        body = shrunk;
                    }
                    req.RawBody = body;
                    req.BodyText = Encoding.UTF8.GetString(body);
                }

                return req;
            }

            private static int FindHeaderTerminator(byte[] data)
            {
                for (int i = 0; i <= data.Length - 4; i++)
                {
                    if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
                    {
                        return i;
                    }
                }
                return -1;
            }

            private static void WriteHttpResponse(NetworkStream ns, LoopbackHttpResponse resp)
            {
                byte[] body = resp.Body ?? new byte[0];
                StringBuilder hdr = new StringBuilder();
                hdr.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "HTTP/1.1 {0} {1}\r\nContent-Type: {2}\r\nContent-Length: {3}\r\nConnection: close\r\n",
                    resp.StatusCode,
                    string.IsNullOrEmpty(resp.ReasonPhrase) ? "OK" : resp.ReasonPhrase,
                    string.IsNullOrEmpty(resp.ContentType) ? "application/octet-stream" : resp.ContentType,
                    body.Length);
                if (resp.Headers != null)
                {
                    foreach (KeyValuePair<string, string> kv in resp.Headers)
                    {
                        hdr.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
                    }
                }
                hdr.Append("\r\n");
                byte[] headerBytes = Encoding.ASCII.GetBytes(hdr.ToString());
                ns.Write(headerBytes, 0, headerBytes.Length);
                if (body.Length > 0)
                {
                    ns.Write(body, 0, body.Length);
                }
                ns.Flush();
            }

            public void Dispose()
            {
                if (_stopped)
                {
                    return;
                }
                _stopped = true;
                try { _listener.Stop(); } catch (Exception) { }
                try { _acceptThread.Join(1000); } catch (Exception) { }
            }
        }
    }
}
