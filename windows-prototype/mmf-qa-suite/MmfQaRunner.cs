// MmfQaRunner.cs -- Main automated E2E QA runner orchestrating Suites 1..6 (67 tests).
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet, /platform:x64).
//
// Mandatory safety guarantees:
//   - Snapshots config.ini (+ SHA256), Core Audio volume/mute, SPI_GETMOUSE pointer accel,
//     and HKCU Run\MacMouseFix before running any test.
//   - Unconditionally restores all snapshotted state in finally, resets virtual mouse buttons,
//     releases any held modifier keys, closes Expose & SmartZoom, stops QA target windows,
//     verifies SHA256(config.ini) == SHA256(config.ini.qa_backup), and restarts MmfWinBridge --run.
//   - Writes structured JSON report to C:\mmf-win-proto\qa_report.json (or --report path).

using System;
using System.IO;
using System.Threading;

namespace MmfQaSuite
{
    public static class MmfQaRunner
    {
        [STAThread]
        public static int Main(string[] args)
        {
            string suiteArg = "all";
            string reportPath = @"C:\mmf-win-proto\qa_report.json";
            string bridgeDir = @"C:\mmf-win-proto\mmf-win-bridge";
            string installerExeArg = "";
            string qaDir = AppDomain.CurrentDomain.BaseDirectory;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--suite" && i + 1 < args.Length) suiteArg = args[++i].Trim().ToLowerInvariant();
                else if (a == "--report" && i + 1 < args.Length) reportPath = args[++i];
                else if (a == "--bridge-dir" && i + 1 < args.Length) bridgeDir = args[++i];
                else if (a == "--installer-exe" && i + 1 < args.Length) installerExeArg = args[++i];
                else if (a == "--ptp-backend" && i + 1 < args.Length) BridgeProcessManager.PtpBackendOverride = args[++i].Trim().ToLowerInvariant();
                else if (a.StartsWith("--ptp-backend=", StringComparison.OrdinalIgnoreCase)) BridgeProcessManager.PtpBackendOverride = a.Substring("--ptp-backend=".Length).Trim().ToLowerInvariant();
            }

            bool run1 = (suiteArg == "all" || suiteArg == "1" || suiteArg == "gui");
            bool run2 = (suiteArg == "all" || suiteArg == "2" || suiteArg == "scroll");
            bool run3 = (suiteArg == "all" || suiteArg == "3" || suiteArg == "buttons");
            bool run4 = (suiteArg == "all" || suiteArg == "4" || suiteArg == "realworld");
            bool run5 = (suiteArg == "all" || suiteArg == "5" || suiteArg == "fork" || suiteArg == "forkparity");
            bool run6 = (suiteArg == "all" || suiteArg == "6" || suiteArg == "shipping");

            Console.WriteLine("============================================================");
            Console.WriteLine("  Mac Mouse Fix (Windows) Automated E2E QA Runner");
            Console.WriteLine("  Suite=" + suiteArg + "  Report=" + reportPath);
            Console.WriteLine("============================================================");

            QaReport report = new QaReport();
            ConfigSnapshot snap = new ConfigSnapshot();
            snap.ConfigPath = ConfigIniHelper.DefaultConfigPath;
            snap.BackupPath = snap.ConfigPath + ".qa_backup";

            VhfMouseClient mouse = null;
            AudioVolumeHelper audio = null;
            SmartZoomProbe smartZoom = null;
            BridgeProcessManager bridge = null;
            QaTargetClient target = null;
            QaTargetClient otherTarget = null;

            try
            {
                // ---- 1. Snapshot system & config state BEFORE touching anything ----
                audio = new AudioVolumeHelper();
                smartZoom = new SmartZoomProbe();

                snap.Existed = File.Exists(snap.ConfigPath);
                if (snap.Existed)
                {
                    File.Copy(snap.ConfigPath, snap.BackupPath, true);
                    snap.Sha256 = ConfigIniHelper.ComputeSha256(snap.ConfigPath);
                }
                else
                {
                    snap.Sha256 = "";
                }

                float vol;
                bool muted;
                snap.HasVolume = audio.TryGetVolume(out vol, out muted);
                snap.OrigVolume = vol;
                snap.OrigMuted = muted;
                snap.OrigMouseAccel = QaWin32.GetMouseAccelParams();
                snap.OrigStartupRegValue = ConfigIniHelper.ReadStartupRegValue();
                snap.HadStartupReg = snap.OrigStartupRegValue != null;

                Console.WriteLine(string.Format("Backup snapshot: configExists={0} sha256={1} vol={2:0.##} muted={3} accel=({4},{5},{6})",
                    snap.Existed, snap.Sha256, snap.OrigVolume, snap.OrigMuted,
                    snap.OrigMouseAccel[0], snap.OrigMouseAccel[1], snap.OrigMouseAccel[2]));

                // ---- 2. Open VHF Virtual Mouse (required for Suites 1..5) ----
                if (run1 || run2 || run3 || run4 || run5)
                {
                    mouse = new VhfMouseClient();
                    mouse.Open();
                    MmfMouseDriverState mst = mouse.GetState();
                    Console.WriteLine(string.Format("VhfMouse ready: ResMultV={0} ResMultH={1} Submitted={2} Failed={3}",
                        mst.ResMultV, mst.ResMultH, mst.SubmittedReports, mst.FailedReports));
                    if (mst.ResMultV != 1 || mst.ResMultH != 1)
                    {
                        throw new InvalidOperationException(
                            string.Format("MmfVhfMouse Hi-Res mode not active (ResMultV={0}, ResMultH={1}). Run MmfVhfMouseSmoke.exe first.",
                                mst.ResMultV, mst.ResMultH));
                    }
                }

                bridge = new BridgeProcessManager(bridgeDir);

                // ---- 3. Execute requested suites ----
                if (run1)
                {
                    Console.WriteLine("--- Running Suite 1 (GUI Automation via Real Virtual Mouse + UIA) ---");
                    QaSuite1Gui.Run(report, mouse, bridge);
                }

                if (run2 || run3 || run4 || run5)
                {
                    string targetExe = Path.Combine(qaDir, "MmfQaTarget.exe");
                    string otherExe = Path.Combine(qaDir, "MmfQaOther.exe");
                    if (!File.Exists(targetExe)) throw new FileNotFoundException("MmfQaTarget.exe not found at " + targetExe);
                    if (!File.Exists(otherExe)) File.Copy(targetExe, otherExe, true);

                    target = new QaTargetClient(targetExe, 18492, "MmfQaTarget");
                    otherTarget = new QaTargetClient(otherExe, 18493, "MmfQaOther");
                    target.Start("webview", 140, 110, 780, 580);
                    otherTarget.Start("webview", 640, 110, 540, 520);
                }

                if (run2)
                {
                    Console.WriteLine("--- Running Suite 2 (Scroll Modes & Physics Matrix) ---");
                    QaSuite2Scroll.Run(report, mouse, bridge, target, otherTarget);
                }

                if (run3)
                {
                    Console.WriteLine("--- Running Suite 3 (Buttons, Clicks, Scroll-Chords & Drag-Chords) ---");
                    QaSuite3Buttons.Run(report, mouse, bridge, target, otherTarget, audio, smartZoom);
                }

                if (run4)
                {
                    Console.WriteLine("--- Running Suite 4 (Real Recorded M720 Replay + Flywheel & Human Drag Kinematics) ---");
                    string tracesPath = Path.Combine(qaDir, "m720_real_traces.json");
                    QaSuite4RealWorld.Run(report, mouse, bridge, target, tracesPath);
                }

                if (run5)
                {
                    Console.WriteLine("--- Running Suite 5 (macOS Fork Parity: PointerFreeze, Combos, Multi-Click, Gaming Mode, ModTap, Per-App & Profiles) ---");
                    QaSuite5ForkParity.Run(report, mouse, bridge, target, otherTarget, audio);
                }

                if (run6)
                {
                    Console.WriteLine("--- Running Suite 6 (Shipping Infrastructure: AutoUpdater, Telemetry, Diagnostics, DriverSetup & Inno Setup) ---");
                    QaSuite6Shipping.Run(report, bridge, bridgeDir, qaDir, installerExeArg);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("FATAL RUNNER ERROR: " + ex.ToString());
                QaTestResult fatal = new QaTestResult();
                fatal.Suite = "Runner";
                fatal.Id = "FATAL";
                fatal.Name = "Unhandled Runner Exception";
                fatal.Status = "FAIL";
                fatal.Details = ex.Message;
                fatal.Metrics["exception"] = ex.ToString();
                report.Results.Add(fatal);
            }
            finally
            {
                Console.WriteLine("--- Mandatory Teardown & State Restoration ---");
                try
                {
                    if (mouse != null)
                    {
                        int ignoreErr;
                        mouse.TryReset(out ignoreErr);
                        mouse.Dispose();
                    }
                }
                catch (Exception) { }

                try { QaWin32.ReleaseAllModifiers(); } catch (Exception) { }

                try
                {
                    IntPtr exposeHwnd = QaWin32.FindWindow(null, "MmfWinBridge Mission Control");
                    if (exposeHwnd != IntPtr.Zero && QaWin32.IsWindowVisible(exposeHwnd))
                    {
                        QaWin32.TapKey(QaWin32.VK_ESCAPE, false);
                        Thread.Sleep(200);
                    }
                }
                catch (Exception) { }

                try { if (smartZoom != null) { smartZoom.ResetToNormal(); smartZoom.Dispose(); } } catch (Exception) { }
                try { if (target != null) target.Dispose(); } catch (Exception) { }
                try { if (otherTarget != null) otherTarget.Dispose(); } catch (Exception) { }

                // Stop bridge BEFORE restoring config.ini so it cannot overwrite the restored file.
                try { if (bridge != null) bridge.StopAllInstances(); } catch (Exception) { }

                // Restore config.ini verbatim and verify SHA256
                try
                {
                    if (snap.Existed && File.Exists(snap.BackupPath))
                    {
                        File.Copy(snap.BackupPath, snap.ConfigPath, true);
                        string restoredSha = ConfigIniHelper.ComputeSha256(snap.ConfigPath);
                        report.ConfigBackupVerified = string.Equals(restoredSha, snap.Sha256, StringComparison.OrdinalIgnoreCase);
                        Console.WriteLine(string.Format("Config restored: sha256 match={0} ({1})", report.ConfigBackupVerified, restoredSha));
                    }
                    else
                    {
                        report.ConfigBackupVerified = true;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("ERROR restoring config.ini: " + ex.Message);
                    report.ConfigBackupVerified = false;
                }

                // Restore Core Audio volume, SPI_GETMOUSE, and Startup registry entry
                try
                {
                    if (audio != null)
                    {
                        if (snap.HasVolume) audio.TrySetVolume(snap.OrigVolume, snap.OrigMuted);
                        audio.Dispose();
                    }
                }
                catch (Exception) { }
                try { QaWin32.SetMouseAccelParams(snap.OrigMouseAccel); } catch (Exception) { }
                try { ConfigIniHelper.RestoreStartupRegValue(snap.HadStartupReg, snap.OrigStartupRegValue); } catch (Exception) { }

                // Leave MmfWinBridge running cleanly in tray with the restored config.ini
                try { if (bridge != null) bridge.LaunchDetachedRun(); } catch (Exception) { }

                try
                {
                    report.SaveJson(reportPath);
                    Console.WriteLine("Saved JSON report: " + reportPath);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("ERROR saving report: " + ex.Message);
                }
            }

            Console.WriteLine("============================================================");
            Console.WriteLine(string.Format("  SUMMARY: PASS={0}  FAIL={1}  SKIP={2}  TOTAL={3}  ConfigBackupOK={4}",
                report.PassCount, report.FailCount, report.SkipCount, report.Results.Count, report.ConfigBackupVerified));
            Console.WriteLine("============================================================");

            return (report.FailCount == 0 && report.ConfigBackupVerified) ? 0 : 1;
        }
    }
}
