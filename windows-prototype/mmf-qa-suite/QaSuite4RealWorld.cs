// QaSuite4RealWorld.cs -- Suite 4: Real Recorded M720 Replay (R1..R8) +
// Parametric M720 Flywheel & Human Minimum-Jerk Drag Kinematics (P1..P5).
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet, /platform:x64, pure 7-bit ASCII).
// Every event travels through \\.\MmfVhfMouse (kernel HID, LLMHF_INJECTED == 0).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MmfQaSuite
{
    public static class QaSuite4RealWorld
    {
        private const string ExposeWindowTitle = "MmfWinBridge Mission Control";

        public static void Run(
            QaReport report,
            VhfMouseClient mouse,
            BridgeProcessManager bridge,
            QaTargetClient target,
            string tracesJsonPath)
        {
            if (!File.Exists(tracesJsonPath))
            {
                throw new FileNotFoundException("Suite 4 trace fixture missing: " + tracesJsonPath);
            }

            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 32 * 1024 * 1024;
            string rawJson = File.ReadAllText(tracesJsonPath, Encoding.UTF8);
            Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(rawJson);
            if (root == null)
            {
                throw new InvalidOperationException("Failed to deserialize m720_real_traces.json");
            }

            // ================================================================
            // R1: gentle_precision_nudges (117 real events, -23..-2, 1.33s)
            // ================================================================
            report.RunTest("Suite4", "R1", "Real M720 Trace: gentle_precision_nudges (117 ev, -23..-2)", delegate(QaTestResult r)
            {
                int[] dtMs;
                int[] rawDelta;
                bool[] isHWheel;
                LoadVmScrollTrace(root, "gentle_precision_nudges", out dtMs, out rawDelta, out isHWheel);

                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2; // High
                cfg.Speed = 2;      // Medium
                cfg.SpeedScale = 1.0;
                cfg.PreciseScroll = true;
                cfg.TrackpadSimulation = true;
                cfg.MomentumArrest = 1;
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 2000);

                long off = ScrollLogReader.MarkOffset();
                double y0 = target.GetState().ScrollTop;
                mouse.ReplayScrollTrace(dtMs, rawDelta, isHWheel);
                Thread.Sleep(850);
                double y1 = target.GetState().ScrollTop;
                Thread.Sleep(250);
                double ySettled = target.GetState().ScrollTop;

                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                AssertInvariants("R1", m, true);

                double dY = y1 - y0;
                double postSettleDrift = Math.Abs(ySettled - y1);
                r.Metrics["eventCount"] = rawDelta.Length;
                r.Metrics["inCount"] = m.InCount;
                r.Metrics["dY"] = dY;
                r.Metrics["postSettleDrift"] = postSettleDrift;
                r.Metrics["sessions"] = m.SessionCount;
                r.Metrics["velReversals"] = m.TotalVelReversals;
                r.Metrics["stuckWarn"] = m.StuckWarnCount;

                if (dY <= 10.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Expected smooth downward scroll dY > 10, got {0:0.#}", dY));
                if (postSettleDrift > 2.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Scroll did not settle cleanly: drift={0:0.##}px", postSettleDrift));
                if (m.InCount < rawDelta.Length - 2)
                    throw new Exception(string.Format("Expected >= {0} hook inputs, got {1}", rawDelta.Length - 2, m.InCount));
                return string.Format(CultureInfo.InvariantCulture,
                    "dY={0:+0.#;-0.#}px ({1}/{2} ev), drift={3:0.##}px, 0 STUCK_WARN, 0 velRev, 0 inEv0",
                    dY, m.InCount, rawDelta.Length, postSettleDrift);
            });

            // ================================================================
            // R2: gentle_with_reversal_and_pause (387 real events, 989ms pause + -2->+8)
            // ================================================================
            report.RunTest("Suite4", "R2", "Real M720 Trace: gentle_with_reversal_and_pause (387 ev, 989ms pause + flip)", delegate(QaTestResult r)
            {
                int[] dtMs;
                int[] rawDelta;
                bool[] isHWheel;
                LoadVmScrollTrace(root, "gentle_with_reversal_and_pause", out dtMs, out rawDelta, out isHWheel);

                // Find the 989ms pause index and the first positive reversal index dynamically.
                int pauseIdx = -1;
                int flipIdx = -1;
                for (int i = 1; i < rawDelta.Length; i++)
                {
                    if (pauseIdx < 0 && dtMs[i] >= 500) pauseIdx = i;
                    if (flipIdx < 0 && rawDelta[i] > 0 && rawDelta[i - 1] < 0) flipIdx = i;
                }
                if (pauseIdx < 0 || flipIdx < 0)
                    throw new Exception(string.Format("Could not locate pause ({0}) or flip ({1}) in trace", pauseIdx, flipIdx));

                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.Speed = 2;
                cfg.SpeedScale = 1.0;
                cfg.PreciseScroll = true;
                cfg.TrackpadSimulation = true;
                cfg.MomentumArrest = 1; // DirectionChange
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 3000);

                long off = ScrollLogReader.MarkOffset();
                double y0 = target.GetState().ScrollTop;
                double yAtPause = y0;
                int sessionsAtPause = 0;
                double yBeforeRev = y0;

                mouse.ReplayScrollTrace(dtMs, rawDelta, isHWheel, delegate(int idx)
                {
                    if (idx == pauseIdx)
                    {
                        yAtPause = target.GetState().ScrollTop;
                        sessionsAtPause = ScrollLogReader.ReadSince(off).SessionCount;
                    }
                    else if (idx == flipIdx)
                    {
                        yBeforeRev = target.GetState().ScrollTop;
                    }
                });
                Thread.Sleep(850);
                double yEnd = target.GetState().ScrollTop;

                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                AssertInvariants("R2", m, true);

                double dYBeforePause = yAtPause - y0;
                double dYBeforeRev = yBeforeRev - y0;
                double dYAfter = yEnd - yBeforeRev;
                r.Metrics["eventCount"] = rawDelta.Length;
                r.Metrics["inCount"] = m.InCount;
                r.Metrics["dYBeforePause"] = dYBeforePause;
                r.Metrics["sessionsAtPause"] = sessionsAtPause;
                r.Metrics["dYBeforeRev"] = dYBeforeRev;
                r.Metrics["dYAfterRev"] = dYAfter;
                r.Metrics["totalSessions"] = m.SessionCount;
                r.Metrics["velReversals"] = m.TotalVelReversals;

                if (dYBeforePause <= 10.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "No downward scroll before 989ms pause: dY={0:0.#}", dYBeforePause));
                if (sessionsAtPause < 1 || m.SessionCount < 2)
                    throw new Exception(string.Format("Expected clean pause session boundary: atPause={0} total={1}", sessionsAtPause, m.SessionCount));
                if (dYAfter >= -10.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Expected upward scroll after reversal (dY_after < -10), got {0:0.#}", dYAfter));
                return string.Format(CultureInfo.InvariantCulture,
                    "prePause={0:+0.#;-0.#}px (sess={1}), preRev={2:+0.#;-0.#}px, postRev={3:+0.#;-0.#}px (totalSess={4}), 0 STUCK_WARN, 0 velRev",
                    dYBeforePause, sessionsAtPause, dYBeforeRev, dYAfter, m.SessionCount);
            });

            // ================================================================
            // R3: normal_flick_ramp (71 real events, -9..-127, 689ms)
            // ================================================================
            report.RunTest("Suite4", "R3", "Real M720 Trace: normal_flick_ramp (71 ev, -9..-127)", delegate(QaTestResult r)
            {
                int[] dtMs;
                int[] rawDelta;
                bool[] isHWheel;
                LoadVmScrollTrace(root, "normal_flick_ramp", out dtMs, out rawDelta, out isHWheel);

                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.Speed = 2;
                cfg.SpeedScale = 1.0;
                cfg.PreciseScroll = true;
                cfg.TrackpadSimulation = true;
                cfg.MomentumArrest = 1;
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 1000);

                long off = ScrollLogReader.MarkOffset();
                double y0 = target.GetState().ScrollTop;
                mouse.ReplayScrollTrace(dtMs, rawDelta, isHWheel);
                double yAtInputEnd = target.GetState().ScrollTop;
                Thread.Sleep(1100);
                double yFinal = target.GetState().ScrollTop;

                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                AssertInvariants("R3", m, true);

                double dY = yFinal - y0;
                double glidePx = yFinal - yAtInputEnd;
                r.Metrics["eventCount"] = rawDelta.Length;
                r.Metrics["inCount"] = m.InCount;
                r.Metrics["dY"] = dY;
                r.Metrics["glidePx"] = glidePx;
                r.Metrics["motionFrames"] = m.TotalMotionFrames;
                r.Metrics["velReversals"] = m.TotalVelReversals;

                if (dY <= 150.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Expected strong downward scroll > 150px, got {0:0.#}", dY));
                if (glidePx <= 5.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Expected ballistic glide after flick ramp > 5px, got {0:0.#}", glidePx));
                return string.Format(CultureInfo.InvariantCulture,
                    "dY={0:+0.#;-0.#}px (ballistic glide +{1:0.#}px, {2} motionF), 0 STUCK_WARN, 0 velRev",
                    dY, glidePx, m.TotalMotionFrames);
            });

            // ================================================================
            // R4: rapid_reversals_scrub (509 real events, 5ms cadence, 3 flips)
            // ================================================================
            report.RunTest("Suite4", "R4", "Real M720 Trace: rapid_reversals_scrub (509 ev, 3 flips, -817..+1203)", delegate(QaTestResult r)
            {
                int[] dtMs;
                int[] rawDelta;
                bool[] isHWheel;
                LoadVmScrollTrace(root, "rapid_reversals_scrub", out dtMs, out rawDelta, out isHWheel);

                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.Speed = 2;
                cfg.SpeedScale = 1.0;
                cfg.PreciseScroll = true;
                cfg.TrackpadSimulation = true;
                cfg.MomentumArrest = 1; // DirectionChange
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 20000);

                long off = ScrollLogReader.MarkOffset();
                mouse.ReplayScrollTrace(dtMs, rawDelta, isHWheel);
                Thread.Sleep(900);
                QaTargetSnapshot endSt = target.GetState();
                double yEnd = endSt.ScrollTop;
                double rangePx = endSt.MaxScrollTop - endSt.MinScrollTop;

                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                AssertInvariants("R4", m, true);

                // Verify viewport remains immediately responsive after rapid scrub.
                long offPost = ScrollLogReader.MarkOffset();
                mouse.WheelStream(-120, 3, 35);
                Thread.Sleep(550);
                double yPost = target.GetState().ScrollTop;
                double postDy = yPost - yEnd;
                ScrollLogMetrics mPost = ScrollLogReader.ReadSince(offPost);
                AssertInvariants("R4-Post", mPost, true);

                r.Metrics["eventCount"] = rawDelta.Length;
                r.Metrics["inCount"] = m.InCount;
                r.Metrics["dirFlipArrested"] = m.DirFlipArrestedCount;
                r.Metrics["minScrollTop"] = endSt.MinScrollTop;
                r.Metrics["maxScrollTop"] = endSt.MaxScrollTop;
                r.Metrics["rangePx"] = rangePx;
                r.Metrics["postDy"] = postDy;
                r.Metrics["velReversals"] = m.TotalVelReversals;

                if (m.DirFlipArrestedCount < 1)
                    throw new Exception("Expected DIR_FLIP arrested >= 1 during rapid reversals scrub");
                if (rangePx < 50.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Viewport barely moved during scrub: range={0:0.#}px", rangePx));
                if (postDy <= 15.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Viewport unresponsive after scrub: postDy={0:0.#}px", postDy));
                return string.Format(CultureInfo.InvariantCulture,
                    "{0} ev, DIR_FLIP arrested={1}, range={2:0.#}px, postDy={3:+0.#;-0.#}px, 0 STUCK_WARN, 0 velRev",
                    m.InCount, m.DirFlipArrestedCount, rangePx, postDy);
            });

            // ================================================================
            // R5: freespin_decel_and_bounces near 60,000px boundary (y=58000)
            // ================================================================
            report.RunTest("Suite4", "R5", "Real M720 Trace: freespin_decel_and_bounces at Scroll Boundary (y=58000)", delegate(QaTestResult r)
            {
                int[] dtMs;
                int[] rawDelta;
                bool[] isHWheel;
                LoadVmScrollTrace(root, "freespin_decel_and_bounces", out dtMs, out rawDelta, out isHWheel);

                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.Speed = 2;
                cfg.SpeedScale = 1.0;
                cfg.PreciseScroll = true;
                cfg.TrackpadSimulation = true;
                cfg.MomentumArrest = 1;
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 58000);

                long off = ScrollLogReader.MarkOffset();
                double yStart = target.GetState().ScrollTop;
                mouse.ReplayScrollTrace(dtMs, rawDelta, isHWheel);
                Thread.Sleep(950);
                QaTargetSnapshot afterSt = target.GetState();
                double yPeakBoundary = afterSt.MaxScrollTop;
                double yAfterTrace = afterSt.ScrollTop;
                Thread.Sleep(250);
                double ySettled = target.GetState().ScrollTop;
                double settleDrift = Math.Abs(ySettled - yAfterTrace);

                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                AssertInvariants("R5-Boundary", m, true);

                // Verify zero freeze/wedge at bottom boundary: scroll UP immediately.
                long offRec = ScrollLogReader.MarkOffset();
                mouse.WheelStream(120, 6, 30);
                Thread.Sleep(750);
                double yRecover = target.GetState().ScrollTop;
                ScrollLogMetrics mRec = ScrollLogReader.ReadSince(offRec);
                AssertInvariants("R5-Recover", mRec, true);

                r.Metrics["eventCount"] = rawDelta.Length;
                r.Metrics["inCount"] = m.InCount;
                r.Metrics["yStart"] = yStart;
                r.Metrics["yPeakBoundary"] = yPeakBoundary;
                r.Metrics["yAfterTrace"] = yAfterTrace;
                r.Metrics["settleDrift"] = settleDrift;
                r.Metrics["yRecover"] = yRecover;
                r.Metrics["velReversals"] = m.TotalVelReversals;
                r.Metrics["clutches"] = m.ClutchCount;

                if (yPeakBoundary <= yStart + 500.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Did not reach scroll boundary before bounces: {0:0.#}->peak {1:0.#}", yStart, yPeakBoundary));
                if (settleDrift > 2.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Tail did not settle cleanly: drift={0:0.##}px", settleDrift));
                if (yRecover >= yAfterTrace - 20.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Wedged after boundary; upward recovery failed: {0:0.#}->{1:0.#}", yAfterTrace, yRecover));
                return string.Format(CultureInfo.InvariantCulture,
                    "{0:0.#}->peak {1:0.#}->bounces {2:0.#}->recover {3:0.#}px ({4} ev, {5} clutches, drift={6:0.##}), 0 STUCK, 0 velRev",
                    yStart, yPeakBoundary, yAfterTrace, yRecover, m.InCount, m.ClutchCount, settleDrift);
            });

            // ================================================================
            // R6: high_vel_decay_to_1 (194 real events, -2079..-1)
            // ================================================================
            report.RunTest("Suite4", "R6", "Real M720 Trace: high_vel_decay_to_1 (194 ev, -2079..-1)", delegate(QaTestResult r)
            {
                int[] dtMs;
                int[] rawDelta;
                bool[] isHWheel;
                LoadVmScrollTrace(root, "high_vel_decay_to_1", out dtMs, out rawDelta, out isHWheel);

                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.Speed = 2;
                cfg.SpeedScale = 1.0;
                cfg.PreciseScroll = true;
                cfg.TrackpadSimulation = true;
                cfg.FastScrollEnabled = true;
                cfg.FastScrollBoost = 2.0;
                cfg.MomentumArrest = 1;
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 500);

                long off = ScrollLogReader.MarkOffset();
                double y0 = target.GetState().ScrollTop;
                mouse.ReplayScrollTrace(dtMs, rawDelta, isHWheel);
                Thread.Sleep(1050);
                double y1 = target.GetState().ScrollTop;

                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                AssertInvariants("R6", m, true);

                double dY = y1 - y0;
                r.Metrics["eventCount"] = rawDelta.Length;
                r.Metrics["inCount"] = m.InCount;
                r.Metrics["dY"] = dY;
                r.Metrics["maxSu"] = m.MaxSpeedup;
                r.Metrics["minRaw"] = m.MinRawSeen;
                r.Metrics["maxRaw"] = m.MaxRawSeen;
                r.Metrics["velReversals"] = m.TotalVelReversals;

                if (dY <= 500.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Expected substantial scroll > 500px, got {0:0.#}", dY));
                if (m.MaxSpeedup > 10.001)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Runaway speedup explosion: maxSu={0:0.###}", m.MaxSpeedup));
                return string.Format(CultureInfo.InvariantCulture,
                    "dY={0:+0.#;-0.#}px ({1} ev, raw=[{2}..{3}]), maxSu={4:0.###}, 0 STUCK_WARN, 0 velRev",
                    dY, m.InCount, m.MinRawSeen, m.MaxRawSeen, m.MaxSpeedup);
            });

            // ================================================================
            // R7: int16_wrap_extreme_anomaly (95 real events, +/-32767/-32768, 49 flips)
            // ================================================================
            report.RunTest("Suite4", "R7", "Real M720 Trace: int16_wrap_extreme_anomaly (95 ev, +/-32767, 49 flips)", delegate(QaTestResult r)
            {
                int[] dtMs;
                int[] rawDelta;
                bool[] isHWheel;
                LoadVmScrollTrace(root, "int16_wrap_extreme_anomaly", out dtMs, out rawDelta, out isHWheel);

                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.Speed = 2;
                cfg.SpeedScale = 1.0;
                cfg.PreciseScroll = true;
                cfg.TrackpadSimulation = true;
                cfg.FastScrollEnabled = true;
                cfg.FastScrollBoost = 2.0;
                cfg.MomentumArrest = 1;
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 20000);

                long off = ScrollLogReader.MarkOffset();
                mouse.ReplayScrollTrace(dtMs, rawDelta, isHWheel);
                Thread.Sleep(950);
                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);

                Process[] ps = Process.GetProcessesByName("MmfWinBridge");
                bool bridgeAlive = (ps.Length == 1 && ps[0].Responding);

                // Immediately verify normal gentle scroll still works cleanly afterward.
                target.Reset(1000, 2000);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                long offAfter = ScrollLogReader.MarkOffset();
                double yAfter0 = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 4, 40);
                Thread.Sleep(750);
                double yAfter1 = target.GetState().ScrollTop;
                double dYAfter = yAfter1 - yAfter0;
                ScrollLogMetrics mAfter = ScrollLogReader.ReadSince(offAfter);

                r.Metrics["eventCount"] = rawDelta.Length;
                r.Metrics["inCount"] = m.InCount;
                r.Metrics["minRawReceived"] = m.MinRawSeen;
                r.Metrics["maxRawReceived"] = m.MaxRawSeen;
                r.Metrics["totalDroppedUnits"] = m.TotalDroppedUnits;
                r.Metrics["maxDroppedUnits"] = m.MaxDroppedUnits;
                r.Metrics["nanOrInf"] = m.NanOrInfCount;
                r.Metrics["stuckWarn"] = m.StuckWarnCount;
                r.Metrics["ioctlFail"] = m.TotalIoctlFail;
                r.Metrics["bridgeAlive"] = bridgeAlive;
                r.Metrics["postGentleDy"] = dYAfter;

                if (!bridgeAlive)
                    throw new Exception("MmfWinBridge crashed or hung during int16 wrap anomaly!");
                if (m.NanOrInfCount > 0)
                    throw new Exception("NaN/Infinity detected in scroll_debug.log during R7: count=" + m.NanOrInfCount);
                if (m.TotalIoctlFail > 0)
                    throw new Exception("ioctlFail > 0 during R7: " + m.TotalIoctlFail);
                if (m.StuckWarnCount > 0)
                    throw new Exception("STUCK_WARN > 0 during R7: " + string.Join(" | ", m.StuckLines.ToArray()));
                if (m.ZeroInEventSessionCount > 0)
                    throw new Exception("inEvents=0 session during R7: " + m.ZeroInEventSessionCount);
                if (m.InjectedInCount > 0)
                    throw new Exception("Expected inj=0 hardware events in R7, got inj=" + m.InjectedInCount);
                if (m.MinRawSeen > -30000 || m.MaxRawSeen < 30000)
                    throw new Exception(string.Format("Expected extreme +/-32767 raw deltas at WH_MOUSE_LL, got [{0}..{1}]", m.MinRawSeen, m.MaxRawSeen));
                if (m.TotalDroppedUnits >= 500000.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Runaway droppedUnits explosion: total={0:0.#} (maxSession={1:0.#})", m.TotalDroppedUnits, m.MaxDroppedUnits));
                AssertInvariants("R7-Post", mAfter, true);
                if (dYAfter <= 20.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Post-anomaly gentle scroll failed: dY={0:0.#}", dYAfter));
                return string.Format(CultureInfo.InvariantCulture,
                    "Survived {0} ev raw=[{1}..{2}], droppedU={3:0.#} (max {4:0.#}), 0 NaN/crash/STUCK, postGentle dY={5:+0.#;-0.#}px",
                    m.InCount, m.MinRawSeen, m.MaxRawSeen, m.TotalDroppedUnits, m.MaxDroppedUnits, dYAfter);
            });

            // ================================================================
            // R8: real_hwheel_subtick_15 (M720 8x Hi-Res HWheel raw=+/-15)
            // ================================================================
            report.RunTest("Suite4", "R8", "Real M720 HWheel: 8x Hi-Res Sub-Ticks (raw=+/-15 Single & Burst)", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.DefaultScrollMode = 0; // Ptp
                cfg.Smoothness = 2;
                cfg.Speed = 2;
                cfg.SpeedScale = 1.0;
                cfg.PreciseScroll = true;
                cfg.TrackpadSimulation = true;
                cfg.MomentumArrest = 1;
                // Tilt Wheel Left (6) & Right (7) in horizontal scroll / DefaultPassThrough mode!
                cfg.AddButton(6, "Tilt Wheel Left", 1, 0, 0);
                cfg.AddButton(7, "Tilt Wheel Right", 1, 0, 0);
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 3000, 2000);

                long off = ScrollLogReader.MarkOffset();
                QaTargetSnapshot s0 = target.GetState();

                // Single +15 sub-tick
                mouse.Tilt(15);
                Thread.Sleep(550);
                QaTargetSnapshot s1 = target.GetState();

                // Single -15 sub-tick
                mouse.Tilt(-15);
                Thread.Sleep(550);
                QaTargetSnapshot s2 = target.GetState();

                // Burst +15 x 16 @ 15ms
                mouse.TiltStream(15, 16, 15);
                Thread.Sleep(750);
                QaTargetSnapshot s3 = target.GetState();

                // Burst -15 x 16 @ 15ms
                mouse.TiltStream(-15, 16, 15);
                Thread.Sleep(750);
                QaTargetSnapshot s4 = target.GetState();

                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                AssertInvariants("R8", m, false);

                double dSinglePos = s1.ScrollLeft - s0.ScrollLeft;
                double dSingleNeg = s2.ScrollLeft - s1.ScrollLeft;
                double dBurstPos = s3.ScrollLeft - s2.ScrollLeft;
                double dBurstNeg = s4.ScrollLeft - s3.ScrollLeft;
                double maxVertDrift = Math.Max(
                    Math.Max(Math.Abs(s1.ScrollTop - s0.ScrollTop), Math.Abs(s2.ScrollTop - s1.ScrollTop)),
                    Math.Max(Math.Abs(s3.ScrollTop - s2.ScrollTop), Math.Abs(s4.ScrollTop - s3.ScrollTop)));

                r.Metrics["dSinglePlus15"] = dSinglePos;
                r.Metrics["dSingleMinus15"] = dSingleNeg;
                r.Metrics["dBurstPlus15"] = dBurstPos;
                r.Metrics["dBurstMinus15"] = dBurstNeg;
                r.Metrics["maxVertDrift"] = maxVertDrift;
                r.Metrics["hInCount"] = m.HorizontalInCount;
                r.Metrics["hEmitCount"] = m.EmittedHorizontalInCount;
                r.Metrics["w32AltLeft"] = s4.W32AltLeft;
                r.Metrics["w32AltRight"] = s4.W32AltRight;

                // Exact Win32 WM_MOUSEHWHEEL direction parity (InvertScroll=false):
                // +15 (Tilt Right) MUST scroll RIGHT (+dX), -15 (Tilt Left) MUST scroll LEFT (-dX).
                bool singleMovedBoth = dSinglePos > 1.0 && dSingleNeg < -1.0;
                bool burstMovedBoth = dBurstPos > 15.0 && dBurstNeg < -15.0;

                if (s4.W32AltLeft != 0 || s4.W32AltRight != 0)
                    throw new Exception(string.Format("False tilt-click action fired! AltLeft={0} AltRight={1}", s4.W32AltLeft, s4.W32AltRight));
                if (m.HorizontalInCount < 32 || m.EmittedHorizontalInCount < 32)
                    throw new Exception(string.Format("Hi-res HWheel +/-15 events swallowed: hIn={0} hEmit={1}", m.HorizontalInCount, m.EmittedHorizontalInCount));
                if (!singleMovedBoth || !burstMovedBoth)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "HWheel +/-15 did not scroll cleanly in both directions: single=({0:+0.#;-0.#},{1:+0.#;-0.#}) burst=({2:+0.#;-0.#},{3:+0.#;-0.#})",
                        dSinglePos, dSingleNeg, dBurstPos, dBurstNeg));
                if (maxVertDrift > 10.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Unexpected vertical scroll drift during HWheel: {0:0.#}px", maxVertDrift));
                return string.Format(CultureInfo.InvariantCulture,
                    "Single +/-15 dX=({0:+0.#;-0.#},{1:+0.#;-0.#})px | Burst dX=({2:+0.#;-0.#},{3:+0.#;-0.#})px | hEmit={4}/{5}, 0 false tilt",
                    dSinglePos, dSingleNeg, dBurstPos, dBurstNeg, m.EmittedHorizontalInCount, m.HorizontalInCount);
            });

            // ================================================================
            // P1: M720FlywheelViscousCoulomb (3.5s free-spin + +15 resting bounce)
            // ================================================================
            report.RunTest("Suite4", "P1", "Parametric M720 Flywheel: Viscous+Coulomb Free-Spin + Optical Slit Bounce", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.Speed = 2;
                cfg.SpeedScale = 1.0;
                cfg.PreciseScroll = true;
                cfg.TrackpadSimulation = true;
                cfg.FastScrollEnabled = true;
                cfg.FastScrollBoost = 2.0;
                cfg.MomentumArrest = 1; // DirectionChange
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 500);

                long off = ScrollLogReader.MarkOffset();
                double y0 = target.GetState().ScrollTop;
                double yPreBounce = y0;

                mouse.SpinM720Flywheel(
                    -1,     // scroll down
                    90.0,   // initial 90 notches/s
                    0.85,   // viscous damping b
                    5.5,    // Coulomb friction c (stops ~3.18s)
                    8,      // 8x hi-res M720 sub-ticks (raw=+/-15)
                    11.25,  // BLE report cadence
                    2.0,    // +/-2ms jitter
                    3500,   // max duration 3.5s
                    true,   // inject +15 resting optical slit bounce 45ms after rest
                    0,
                    0,
                    7201,
                    delegate
                    {
                        yPreBounce = target.GetState().ScrollTop;
                    });
                Thread.Sleep(800);
                double yPostBounce = target.GetState().ScrollTop;

                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                AssertInvariants("P1", m, true);

                double dY = yPostBounce - y0;
                double reverseJump = Math.Max(0.0, yPreBounce - yPostBounce);
                r.Metrics["inCount"] = m.InCount;
                r.Metrics["dY"] = dY;
                r.Metrics["yPreBounce"] = yPreBounce;
                r.Metrics["yPostBounce"] = yPostBounce;
                r.Metrics["reverseJumpPx"] = reverseJump;
                r.Metrics["maxSu"] = m.MaxSpeedup;
                r.Metrics["velReversals"] = m.TotalVelReversals;
                r.Metrics["clutches"] = m.ClutchCount;

                if (dY <= 500.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Flywheel scroll too short: dY={0:0.#}px", dY));
                if (m.MaxSpeedup > 1.5)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "ConsecutiveSwipes exploded on single continuous flywheel spin: maxSu={0:0.###} (expected <= 1.5)", m.MaxSpeedup));
                if (reverseJump >= 80.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Resting +15 optical slit bounce caused large reverse jump: {0:0.#}px (expected < 80px)", reverseJump));
                return string.Format(CultureInfo.InvariantCulture,
                    "dY={0:+0.#;-0.#}px ({1} ev, {2} clutches), maxSu={3:0.###}<=1.5, bounceRevJump={4:0.#}px<80, 0 velRev, 0 STUCK",
                    dY, m.InCount, m.ClutchCount, m.MaxSpeedup, reverseJump);
            });

            // ================================================================
            // P2: M720FingerCatchStop (80 notches/s caught to 0 over 35ms)
            // ================================================================
            report.RunTest("Suite4", "P2", "Parametric M720 Finger-Catch Stop: MomentumArrest Off vs Deceleration", delegate(QaTestResult r)
            {
                // Run A: MomentumArrest = Off
                QaScenarioConfig cfgOff = QaScenarioConfig.CreateBaseline();
                cfgOff.Smoothness = 2;
                cfgOff.Speed = 2;
                cfgOff.SpeedScale = 1.0;
                cfgOff.TrackpadSimulation = true;
                cfgOff.InertiaStrength = 1.6;
                cfgOff.MomentumArrest = 0; // Off
                ApplyAndFocus(cfgOff, bridge, target, mouse, "webview", 1000, 1000);

                long off0 = ScrollLogReader.MarkOffset();
                mouse.SpinM720Flywheel(-1, 80.0, 0.85, 5.5, 8, 11.25, 1.5, 1200, false, 260, 35, 7202);
                double yEndOff = target.GetState().ScrollTop;
                Thread.Sleep(950);
                double yFinalOff = target.GetState().ScrollTop;
                ScrollLogMetrics mOff = ScrollLogReader.ReadSince(off0);
                AssertInvariants("P2-Off", mOff, true);
                double glideOff = yFinalOff - yEndOff;

                // Run B: MomentumArrest = Deceleration
                QaScenarioConfig cfgDec = QaScenarioConfig.CreateBaseline();
                cfgDec.Smoothness = 2;
                cfgDec.Speed = 2;
                cfgDec.SpeedScale = 1.0;
                cfgDec.TrackpadSimulation = true;
                cfgDec.InertiaStrength = 1.6;
                cfgDec.MomentumArrest = 2; // Deceleration
                ApplyAndFocus(cfgDec, bridge, target, mouse, "webview", 1000, 1000);

                long off1 = ScrollLogReader.MarkOffset();
                mouse.SpinM720Flywheel(-1, 80.0, 0.85, 5.5, 8, 11.25, 1.5, 1200, false, 260, 35, 7202);
                double yEndDec = target.GetState().ScrollTop;
                Thread.Sleep(950);
                double yFinalDec = target.GetState().ScrollTop;
                ScrollLogMetrics mDec = ScrollLogReader.ReadSince(off1);
                AssertInvariants("P2-Decel", mDec, true);
                double glideDec = yFinalDec - yEndDec;

                r.Metrics["glideOffPx"] = glideOff;
                r.Metrics["glideDecPx"] = glideDec;
                r.Metrics["outFramesOff"] = mOff.TotalOutFrames;
                r.Metrics["outFramesDec"] = mDec.TotalOutFrames;
                r.Metrics["ratio"] = glideOff > 0.1 ? (glideDec / glideOff) : 1.0;

                if (!(glideOff > 200.0 && glideDec < glideOff * 0.55))
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "Finger-catch Hard-Stop failed (need glideOff>200 && glideDec<glideOff*0.55): Off={0:0.#}px({1}f) vs Decel={2:0.#}px({3}f)",
                        glideOff, mOff.TotalOutFrames, glideDec, mDec.TotalOutFrames));
                return string.Format(CultureInfo.InvariantCulture,
                    "Finger-catch glide: Off={0:0.#}px({1}f) vs Decel={2:0.#}px({3}f) (ratio={4:0.##})",
                    glideOff, mOff.TotalOutFrames, glideDec, mDec.TotalOutFrames, glideDec / glideOff);
            });

            // ================================================================
            // P3: MinJerkCurvedDrag_4Way (8% bow + 10Hz tremor + 6px/20ms slip)
            // ================================================================
            report.RunTest("Suite4", "P3", "Human Minimum-Jerk Curved Drag (8% Bow + 10Hz Tremor + 6px Slip) on 4-Way", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.InvertDrag = false;
                cfg.AddButton(3, "Middle Click", 1, 0, 21); // FourWayGestures
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                target.SetBounds(160, 120, 740, 520);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);

                // 3a. Curved drag UP with 6px/20ms downward release slip -> Mission Control opens AND stays open!
                int mUp = bridge.LogMark();
                mouse.DragHuman(VhfMouseClient.BtnMiddle, 0, -240, 260, 0.08, 1.2, 10.0, 0, 6, 20, 3001);
                bool upLocked = bridge.WaitForLogContains(mUp, "Drag[4-Way]: locked UP", 2500);
                bool upOpen = WaitExposeVisible(true, 2000);
                Thread.Sleep(450);
                bool upStayedOpen = IsExposeVisible();

                // Curved drag DOWN -> closes Mission Control cleanly
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                int mClose = bridge.LogMark();
                mouse.DragHuman(VhfMouseClient.BtnMiddle, 0, 240, 260, -0.08, 1.2, 10.0, 0, -6, 20, 3002);
                bool closeLog = bridge.WaitForLogContains(mClose, "driving OPEN Expose closed", 2500);
                bool upClosed = WaitExposeVisible(false, 2000);
                DismissExpose();

                // 3b. Curved drag DOWN with upward release slip -> App Expose opens cleanly & stays open, then dismisses
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);
                int mDown = bridge.LogMark();
                mouse.DragHuman(VhfMouseClient.BtnMiddle, 0, 240, 260, 0.08, 1.2, 10.0, 0, -6, 20, 3003);
                bool downLocked = bridge.WaitForLogContains(mDown, "Drag[4-Way]: locked DOWN", 2500);
                bool downOpen = WaitExposeVisible(true, 2000);
                Thread.Sleep(400);
                bool downStayedOpen = IsExposeVisible();
                DismissExpose();

                // 3c. Curved drag LEFT then RIGHT (paired return to Desktop 1)
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);
                int mHoriz = bridge.LogMark();
                mouse.DragHuman(VhfMouseClient.BtnMiddle, -240, 0, 240, 0.08, 1.2, 10.0, 6, 0, 20, 3004);
                Thread.Sleep(550);
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                mouse.DragHuman(VhfMouseClient.BtnMiddle, 240, 0, 240, -0.08, 1.2, 10.0, -6, 0, 20, 3005);
                Thread.Sleep(550);

                bool horizLocked = bridge.WaitForLogContains(mHoriz, "Drag[4-Way]: locked HORIZONTAL", 2000);
                List<string> horizLogs = bridge.ReadLogSince(mHoriz);
                int commitCount = CountLogMatches(horizLogs, "PtpGestureSession VD release: COMMIT");
                int submitFailCount = CountLogMatches(horizLogs, "PtpGestureSession 4-finger SubmitFrame failed");

                r.Metrics["mcUpOpenStayedClosed"] = upLocked && upOpen && upStayedOpen && closeLog && upClosed;
                r.Metrics["appExposeDownOpenStayed"] = downLocked && downOpen && downStayedOpen;
                r.Metrics["horizLocked"] = horizLocked;
                r.Metrics["vdCommitCount"] = commitCount;
                r.Metrics["vdSubmitFailCount"] = submitFailCount;

                if (!upLocked || !upOpen || !upStayedOpen || !closeLog || !upClosed)
                    throw new Exception(string.Format("Curved UP/Close failed: lock={0} open={1} stayed={2} closeLog={3} closed={4}",
                        upLocked, upOpen, upStayedOpen, closeLog, upClosed));
                if (!downLocked || !downOpen || !downStayedOpen)
                    throw new Exception(string.Format("Curved DOWN AppExpose failed: lock={0} open={1} stayed={2}",
                        downLocked, downOpen, downStayedOpen));
                if (!horizLocked || commitCount < 2 || submitFailCount > 0)
                    throw new Exception(string.Format("Curved L/R VD swipe failed: lock={0} commits={1} fail={2}",
                        horizLocked, commitCount, submitFailCount));
                return string.Format("Curved 4-Way verified: MC open+stay+close, AppExpose open+stay, VD L/R commits={0} fail={1}",
                    commitCount, submitFailCount);
            });

            // ================================================================
            // P4: FittsOvershootPanScroll (10% overshoot + 120ms corrective settle)
            // ================================================================
            report.RunTest("Suite4", "P4", "Fitts Overshoot + Corrective Sub-Movement on SmoothPanScroll", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.InertiaStrength = 1.4;
                cfg.AddButton(3, "Middle Click", 1, 0, 2); // SmoothPanScroll
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                target.SetBounds(160, 100, 780, 640);
                target.SetMode("webview");
                target.Reset(1000, 3000);
                QaTargetSnapshot tf = target.Focus();
                int startX = tf.SurfaceCenterX;
                int startY = tf.RectBottom - 90;
                mouse.MoveToScreenPoint(startX, startY);
                Thread.Sleep(250);

                long off = ScrollLogReader.MarkOffset();
                double y0 = target.GetState().ScrollTop;
                mouse.DragFittsOvershoot(VhfMouseClient.BtnMiddle, 0, -140, 280, 0.10, 120, 4001);
                // Allow WebView2 DirectManipulation scroll event & postMessage IPC to flush
                // (especially right after P3's Virtual Desktop transition).
                double yAtRelease = target.GetState().ScrollTop;
                Stopwatch flushSw = Stopwatch.StartNew();
                while (Math.Abs(yAtRelease - y0) < 25.0 && flushSw.ElapsedMilliseconds < 180)
                {
                    Thread.Sleep(25);
                    yAtRelease = target.GetState().ScrollTop;
                }
                Thread.Sleep(650);
                double yFinal = target.GetState().ScrollTop;

                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                double panMove = yAtRelease - y0;
                double postDelta = yFinal - yAtRelease;
                bool isReverseFling = (Math.Sign(panMove) != 0) && (Math.Sign(postDelta) == -Math.Sign(panMove));
                double reverseFlingPx = isReverseFling ? Math.Abs(postDelta) : 0.0;

                r.Metrics["panMovePx"] = panMove;
                r.Metrics["postReleaseDeltaPx"] = postDelta;
                r.Metrics["reverseFlingPx"] = reverseFlingPx;
                r.Metrics["ioctlFail"] = m.TotalIoctlFail;
                r.Metrics["stuckWarn"] = m.StuckWarnCount;

                if (m.TotalIoctlFail > 0 || m.StuckWarnCount > 0 || m.NanOrInfCount > 0)
                    throw new Exception(string.Format("Log invariant failed: ioctlFail={0} stuck={1} nan={2}",
                        m.TotalIoctlFail, m.StuckWarnCount, m.NanOrInfCount));
                if (Math.Abs(panMove) < 25.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "SmoothPanScroll moved too little: {0:0.#}px", panMove));
                if (reverseFlingPx >= 40.0 || reverseFlingPx >= Math.Abs(panMove) * 0.25)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "Erratic reverse fling after Fitts corrective settle: pan={0:0.#}px post={1:+0.#;-0.#}px", panMove, postDelta));
                return string.Format(CultureInfo.InvariantCulture,
                    "Pan={0:+0.#;-0.#}px, postRelease={1:+0.#;-0.#}px (revFling={2:0.#}px), 0 ioctlFail",
                    panMove, postDelta, reverseFlingPx);
            });

            // ================================================================
            // P5: NcDragCurveReplay (macOS nc_drag.log 3 real horizontal profiles)
            // ================================================================
            report.RunTest("Suite4", "P5", "Real macOS nc_drag.log Replay: slow_cancel, smooth_ended, reversal_ended", delegate(QaTestResult r)
            {
                double[] slowCancel = LoadMacNcDragTrace(root, "nc_drag_slow_cancel");
                double[] smoothEnded = LoadMacNcDragTrace(root, "nc_drag_smooth_ended");
                double[] reversalEnded = LoadMacNcDragTrace(root, "nc_drag_reversal_ended");

                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.InvertDrag = false;
                cfg.AddButton(3, "Middle Click", 1, 0, 22); // VirtualDesktopSwipe
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                target.SetBounds(140, 110, 780, 580);
                target.SetMode("webview");
                target.Reset(1000, 2000);
                QaTargetSnapshot tf = target.Focus();
                double dpiScale = QaWin32.GetWindowDpiScale(new IntPtr(tf.Hwnd));
                if (dpiScale < 1.0) dpiScale = 1.0;

                // 5a. nc_drag_slow_cancel -> MUST cleanly CANCEL without unintended desktop switch
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                int mSlow = bridge.LogMark();
                mouse.ReplayHorizontalDragProfile(VhfMouseClient.BtnMiddle, slowCancel, 0.06 * dpiScale, 8);
                Thread.Sleep(500);
                List<string> slowLogs = bridge.ReadLogSince(mSlow);
                bool slowCancelled = CountLogMatches(slowLogs, "PtpGestureSession VD release: CANCEL") >= 1;
                bool slowCommitted = CountLogMatches(slowLogs, "PtpGestureSession VD release: COMMIT") >= 1;
                int slowFail = CountLogMatches(slowLogs, "PtpGestureSession 4-finger SubmitFrame failed");

                // 5b. nc_drag_smooth_ended -> completes cleanly (pair return if COMMIT shifted desktop)
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                int mSmooth = bridge.LogMark();
                mouse.ReplayHorizontalDragProfile(VhfMouseClient.BtnMiddle, smoothEnded, 0.25 * dpiScale, 8);
                Thread.Sleep(550);
                List<string> smoothLogs = bridge.ReadLogSince(mSmooth);
                bool smoothReleased = CountLogMatches(smoothLogs, "PtpGestureSession VD release:") >= 1;
                int smoothFail = CountLogMatches(smoothLogs, "PtpGestureSession 4-finger SubmitFrame failed");
                if (CountLogMatches(smoothLogs, "PtpGestureSession VD release: COMMIT dir=+1") >= 1)
                {
                    mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                    Thread.Sleep(60);
                    mouse.Drag(VhfMouseClient.BtnMiddle, -240, 0, 14, 12, 25, 15);
                    Thread.Sleep(450);
                }
                else if (CountLogMatches(smoothLogs, "PtpGestureSession VD release: COMMIT dir=-1") >= 1)
                {
                    mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                    Thread.Sleep(60);
                    mouse.Drag(VhfMouseClient.BtnMiddle, 240, 0, 14, 12, 25, 15);
                    Thread.Sleep(450);
                }

                // 5c. nc_drag_reversal_ended -> completes cleanly (pair return if COMMIT shifted desktop)
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                int mRev = bridge.LogMark();
                mouse.ReplayHorizontalDragProfile(VhfMouseClient.BtnMiddle, reversalEnded, 0.22 * dpiScale, 8);
                Thread.Sleep(550);
                List<string> revLogs = bridge.ReadLogSince(mRev);
                bool revReleased = CountLogMatches(revLogs, "PtpGestureSession VD release:") >= 1;
                int revFail = CountLogMatches(revLogs, "PtpGestureSession 4-finger SubmitFrame failed");
                if (CountLogMatches(revLogs, "PtpGestureSession VD release: COMMIT dir=+1") >= 1)
                {
                    mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                    Thread.Sleep(60);
                    mouse.Drag(VhfMouseClient.BtnMiddle, -240, 0, 14, 12, 25, 15);
                    Thread.Sleep(450);
                }
                else if (CountLogMatches(revLogs, "PtpGestureSession VD release: COMMIT dir=-1") >= 1)
                {
                    mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                    Thread.Sleep(60);
                    mouse.Drag(VhfMouseClient.BtnMiddle, 240, 0, 14, 12, 25, 15);
                    Thread.Sleep(450);
                }

                // Verify zero stuck contacts: normal PTP vertical scroll immediately works cleanly.
                tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                long offPost = ScrollLogReader.MarkOffset();
                double yPost0 = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 4, 35);
                Thread.Sleep(650);
                double yPost1 = target.GetState().ScrollTop;
                double postDy = yPost1 - yPost0;
                ScrollLogMetrics mPost = ScrollLogReader.ReadSince(offPost);
                AssertInvariants("P5-Post", mPost, true);

                int totalFail = slowFail + smoothFail + revFail + mPost.TotalIoctlFail;
                r.Metrics["dpiScale"] = dpiScale;
                r.Metrics["slowCancelled"] = slowCancelled;
                r.Metrics["slowCommitted"] = slowCommitted;
                r.Metrics["smoothReleased"] = smoothReleased;
                r.Metrics["revReleased"] = revReleased;
                r.Metrics["totalSubmitFail"] = totalFail;
                r.Metrics["postScrollDy"] = postDy;

                if (!slowCancelled || slowCommitted)
                    throw new Exception(string.Format("nc_drag_slow_cancel did not cleanly CANCEL: cancel={0} commit={1}", slowCancelled, slowCommitted));
                if (!smoothReleased || !revReleased)
                    throw new Exception(string.Format("nc_drag smooth/reversal did not release cleanly: smooth={0} rev={1}", smoothReleased, revReleased));
                if (totalFail > 0)
                    throw new Exception("PTP submit failures during nc_drag replay: " + totalFail);
                if (postDy <= 15.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Stuck contacts/preempt after nc_drag replay: postDy={0:0.#}px", postDy));
                return string.Format(CultureInfo.InvariantCulture,
                    "slow_cancel=CANCEL, smooth_ended=OK, reversal_ended=OK, 0 failed, postScroll dY={0:+0.#;-0.#}px",
                    postDy);
            });
        }

        private static void LoadVmScrollTrace(
            Dictionary<string, object> root,
            string traceName,
            out int[] dtMs,
            out int[] rawDelta,
            out bool[] isHWheel)
        {
            Dictionary<string, object> vmTraces = root["vmScrollTraces"] as Dictionary<string, object>;
            if (vmTraces == null || !vmTraces.ContainsKey(traceName))
                throw new KeyNotFoundException("vmScrollTraces missing key: " + traceName);
            Dictionary<string, object> tr = vmTraces[traceName] as Dictionary<string, object>;
            ArrayList events = tr != null ? (tr["events"] as ArrayList) : null;
            if (events == null || events.Count == 0)
                throw new InvalidOperationException("Trace has no events: " + traceName);

            int n = events.Count;
            dtMs = new int[n];
            rawDelta = new int[n];
            isHWheel = new bool[n];
            for (int i = 0; i < n; i++)
            {
                Dictionary<string, object> ev = events[i] as Dictionary<string, object>;
                dtMs[i] = Convert.ToInt32(ev["dtMs"], CultureInfo.InvariantCulture);
                rawDelta[i] = Convert.ToInt32(ev["rawDelta"], CultureInfo.InvariantCulture);
                isHWheel[i] = Convert.ToBoolean(ev["hwheel"], CultureInfo.InvariantCulture);
            }
        }

        private static double[] LoadMacNcDragTrace(Dictionary<string, object> root, string traceName)
        {
            Dictionary<string, object> ncTraces = root["macNcDragTraces"] as Dictionary<string, object>;
            if (ncTraces == null || !ncTraces.ContainsKey(traceName))
                throw new KeyNotFoundException("macNcDragTraces missing key: " + traceName);
            Dictionary<string, object> tr = ncTraces[traceName] as Dictionary<string, object>;
            ArrayList events = tr != null ? (tr["events"] as ArrayList) : null;
            if (events == null || events.Count == 0)
                throw new InvalidOperationException("macNcDragTrace has no events: " + traceName);

            double[] dx = new double[events.Count];
            for (int i = 0; i < events.Count; i++)
            {
                Dictionary<string, object> ev = events[i] as Dictionary<string, object>;
                dx[i] = Convert.ToDouble(ev["dx"], CultureInfo.InvariantCulture);
            }
            return dx;
        }

        private static void ApplyAndFocus(
            QaScenarioConfig cfg,
            BridgeProcessManager bridge,
            QaTargetClient target,
            VhfMouseClient mouse,
            string mode,
            int scrollX,
            int scrollY)
        {
            ConfigIniHelper.WriteScenarioConfig(cfg);
            bridge.Restart(false);
            target.SetMode(mode);
            target.Reset(scrollX, scrollY);
            QaTargetSnapshot st = target.Focus();
            mouse.MoveToScreenPoint(st.SurfaceCenterX, st.SurfaceCenterY);
            Thread.Sleep(80);
        }

        private static void AssertInvariants(string tag, ScrollLogMetrics m, bool requireZeroVelRev)
        {
            string reason;
            if (!m.PassesGlobalInvariants(requireZeroVelRev, out reason))
            {
                throw new Exception(string.Format("[{0}] scroll_debug.log invariant failed: {1}", tag, reason));
            }
        }

        private static bool IsExposeVisible()
        {
            IntPtr h = QaWin32.FindWindow(null, ExposeWindowTitle);
            return h != IntPtr.Zero && QaWin32.IsWindowVisible(h);
        }

        private static bool WaitExposeVisible(bool expected, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (IsExposeVisible() == expected) return true;
                Thread.Sleep(45);
            }
            return IsExposeVisible() == expected;
        }

        private static void DismissExpose()
        {
            if (IsExposeVisible())
            {
                QaWin32.TapKey(QaWin32.VK_ESCAPE, false);
                WaitExposeVisible(false, 1500);
                Thread.Sleep(150);
            }
        }

        private static int CountLogMatches(List<string> lines, string needle)
        {
            int c = 0;
            if (lines == null) return 0;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) c++;
            }
            return c;
        }
    }
}
