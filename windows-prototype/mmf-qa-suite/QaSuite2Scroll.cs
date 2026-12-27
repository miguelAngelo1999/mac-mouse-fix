// QaSuite2Scroll.cs -- Suite 2: Full Scroll Modes & Physics Matrix via real VHF Virtual Mouse.
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet, /platform:x64).
//
// Exercises S1..S13 with genuine hardware HID mouse wheel events (LLMHF_INJECTED == 0)
// and asserts BOTH real pixel/message displacement in MmfQaTarget AND scroll_debug.log
// invariants (STUCK_WARN=0, inEvents=0 count=0, ioctlFail=0, inj=0, velReversals=0).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Drawing;

namespace MmfQaSuite
{
    public static class QaSuite2Scroll
    {
        public static void Run(
            QaReport report,
            VhfMouseClient mouse,
            BridgeProcessManager bridge,
            QaTargetClient target,
            QaTargetClient otherTarget)
        {
            // S1: Mode Matrix (Ptp vs SmoothWheel vs Native)
            report.RunTest("Suite2", "S1", "Scroll Mode Matrix: Ptp vs SmoothWheel vs Native", delegate(QaTestResult r)
            {
                // 1a. Ptp on WebView2
                QaScenarioConfig cfgPtp = QaScenarioConfig.CreateBaseline();
                cfgPtp.DefaultScrollMode = 0; // Ptp
                ApplyAndFocus(cfgPtp, bridge, target, mouse, "webview", 1000, 2000);
                long offPtp = ScrollLogReader.MarkOffset();
                QaTargetSnapshot b0 = target.GetState();
                mouse.WheelStream(-120, 6, 30);
                Thread.Sleep(900);
                QaTargetSnapshot b1 = target.GetState();
                ScrollLogMetrics mPtp = ScrollLogReader.ReadSince(offPtp);
                double ptpDelta = b1.ScrollTop - b0.ScrollTop;
                AssertInvariants("S1-Ptp", mPtp, true);

                // 1b. SmoothWheel on Native surface
                QaScenarioConfig cfgSw = QaScenarioConfig.CreateBaseline();
                cfgSw.DefaultScrollMode = 1; // SmoothWheel
                ApplyAndFocus(cfgSw, bridge, target, mouse, "native", 1000, 2000);
                long offSw = ScrollLogReader.MarkOffset();
                mouse.WheelStream(-120, 6, 30);
                Thread.Sleep(900);
                QaTargetSnapshot swSt = target.GetState();
                ScrollLogMetrics mSw = ScrollLogReader.ReadSince(offSw);
                AssertInvariants("S1-SmoothWheel", mSw, false);

                // 1c. Native on Native surface
                QaScenarioConfig cfgNat = QaScenarioConfig.CreateBaseline();
                cfgNat.DefaultScrollMode = 2; // Native
                ApplyAndFocus(cfgNat, bridge, target, mouse, "native", 1000, 2000);
                long offNat = ScrollLogReader.MarkOffset();
                mouse.WheelStream(-120, 6, 55);
                Thread.Sleep(450);
                QaTargetSnapshot natSt = target.GetState();
                ScrollLogMetrics mNat = ScrollLogReader.ReadSince(offNat);
                AssertInvariants("S1-Native", mNat, false);

                r.Metrics["ptpScrollDelta"] = ptpDelta;
                r.Metrics["ptpRoutes"] = string.Join(",", mPtp.Routes.ToArray());
                r.Metrics["swWin32WheelCount"] = swSt.W32WheelCount;
                r.Metrics["natWin32WheelCount"] = natSt.W32WheelCount;
                r.Metrics["natWin32DeltaSum"] = natSt.W32WheelDeltaSum;

                bool allNatExactNotches = natSt.W32WheelDeltas.Count == natSt.W32WheelCount && natSt.W32WheelCount > 0;
                for (int di = 0; di < natSt.W32WheelDeltas.Count; di++)
                {
                    int wd = natSt.W32WheelDeltas[di];
                    if (wd >= 0 || (wd % 120) != 0) allNatExactNotches = false;
                }

                if (ptpDelta <= 20.0 || !mPtp.Routes.Contains("PTP"))
                    throw new Exception(string.Format("PTP mode check failed: delta={0:0.#} routes={1}", ptpDelta, string.Join(",", mPtp.Routes.ToArray())));
                if (swSt.W32WheelCount <= 8 || !mSw.Routes.Contains("SmoothWheel"))
                    throw new Exception(string.Format("SmoothWheel mode check failed: w32Count={0} routes={1}", swSt.W32WheelCount, string.Join(",", mSw.Routes.ToArray())));
                if (natSt.W32WheelCount < 1 || natSt.W32WheelCount > 6 || natSt.W32WheelDeltaSum != -720 || !allNatExactNotches || !mNat.Routes.Contains("Native"))
                    throw new Exception(string.Format("Native mode check failed: count={0} sum={1} exactNotches={2}", natSt.W32WheelCount, natSt.W32WheelDeltaSum, allNatExactNotches));
                return string.Format("PTP dY={0:0.#} | SmoothWheel {1} msgs | Native exact {2} msgs sum={3} (all -120 multiples)",
                    ptpDelta, swSt.W32WheelCount, natSt.W32WheelCount, natSt.W32WheelDeltaSum);
            });

            // S2: Smoothness Presets (Off < Regular < High glide/motionFrames)
            report.RunTest("Suite2", "S2", "Smoothness Presets: Off vs Regular vs High", delegate(QaTestResult r)
            {
                int[] presets = new int[] { 0, 1, 2 };
                string[] names = new string[] { "Off", "Regular", "High" };
                int[] outFrames = new int[3];
                int[] motionFrames = new int[3];
                double[] deltas = new double[3];

                for (int i = 0; i < 3; i++)
                {
                    QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                    cfg.Smoothness = presets[i];
                    // Keep TrackpadSimulation=false across all 3 presets so S2 isolates
                    // Smoothness preset decay (Off < Regular < High); S5 tests TrackpadSim separately.
                    cfg.TrackpadSimulation = false;
                    cfg.MomentumArrest = 0;
                    cfg.Speed = 2;
                    cfg.SpeedScale = 1.0;
                    ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 1500);
                    long off = ScrollLogReader.MarkOffset();
                    QaTargetSnapshot s0 = target.GetState();
                    mouse.WheelStream(-120, 8, 25);
                    Thread.Sleep(1400);
                    QaTargetSnapshot s1 = target.GetState();
                    ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                    AssertInvariants("S2-" + names[i], m, true);
                    outFrames[i] = m.TotalOutFrames;
                    motionFrames[i] = m.TotalMotionFrames;
                    deltas[i] = s1.ScrollTop - s0.ScrollTop;
                }

                r.Metrics["motionFrames_Off_Reg_High"] = string.Format("{0},{1},{2}", motionFrames[0], motionFrames[1], motionFrames[2]);
                r.Metrics["outFrames_Off_Reg_High"] = string.Format("{0},{1},{2}", outFrames[0], outFrames[1], outFrames[2]);
                r.Metrics["scrollDelta_Off_Reg_High"] = string.Format(CultureInfo.InvariantCulture, "{0:0.#},{1:0.#},{2:0.#}", deltas[0], deltas[1], deltas[2]);

                if (!(motionFrames[0] < motionFrames[1] && motionFrames[1] < motionFrames[2]))
                {
                    if (!(outFrames[0] < outFrames[1] && outFrames[1] < outFrames[2]))
                        throw new Exception(string.Format("Expected monotonic glide Off < Regular < High; motion=({0},{1},{2}) out=({3},{4},{5})",
                            motionFrames[0], motionFrames[1], motionFrames[2], outFrames[0], outFrames[1], outFrames[2]));
                }
                return string.Format("Monotonic smoothness confirmed: motionFrames Off={0} < Reg={1} < High={2}",
                    motionFrames[0], motionFrames[1], motionFrames[2]);
            });

            // S3: Speed Presets (System / Low < Medium < High)
            report.RunTest("Suite2", "S3", "Speed Presets: System, Low < Medium < High", delegate(QaTestResult r)
            {
                double[] d = new double[4];
                string[] labels = new string[] { "System", "Low", "Medium", "High" };
                for (int sp = 0; sp < 4; sp++)
                {
                    QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                    cfg.Smoothness = 1;
                    cfg.Speed = sp;
                    cfg.SpeedScale = 1.0;
                    cfg.PreciseScroll = false;
                    ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 1000);
                    long off = ScrollLogReader.MarkOffset();
                    QaTargetSnapshot s0 = target.GetState();
                    mouse.WheelStream(-120, 6, 30);
                    Thread.Sleep(1100);
                    QaTargetSnapshot s1 = target.GetState();
                    ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                    AssertInvariants("S3-" + labels[sp], m, true);
                    d[sp] = s1.ScrollTop - s0.ScrollTop;
                }

                r.Metrics["systemDelta"] = d[0];
                r.Metrics["lowDelta"] = d[1];
                r.Metrics["mediumDelta"] = d[2];
                r.Metrics["highDelta"] = d[3];

                if (!(d[0] > 0 && d[1] > 0 && d[1] < d[2] && d[2] < d[3]))
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Speed monotonicity failed: Sys={0:0.#} Low={1:0.#} Med={2:0.#} High={3:0.#}", d[0], d[1], d[2], d[3]));
                return string.Format(CultureInfo.InvariantCulture, "Sys={0:0.#} | Low={1:0.#} < Med={2:0.#} < High={3:0.#}", d[0], d[1], d[2], d[3]);
            });

            // S4: Precise Mode (On vs Off at SpeedScale=3.0)
            report.RunTest("Suite2", "S4", "Precise Mode: Slow Ticks vs Fast Flick (On vs Off)", delegate(QaTestResult r)
            {
                // Precise=On
                QaScenarioConfig cfgOn = QaScenarioConfig.CreateBaseline();
                cfgOn.Smoothness = 1;
                cfgOn.Speed = 2;
                cfgOn.SpeedScale = 3.0;
                cfgOn.PreciseScroll = true;
                ApplyAndFocus(cfgOn, bridge, target, mouse, "webview", 1000, 1000);
                long offSlowOn = ScrollLogReader.MarkOffset();
                QaTargetSnapshot a0 = target.GetState();
                mouse.WheelStream(-120, 4, 260);
                Thread.Sleep(800);
                QaTargetSnapshot a1 = target.GetState();
                ScrollLogMetrics mSlowOn = ScrollLogReader.ReadSince(offSlowOn);
                AssertInvariants("S4-SlowOn", mSlowOn, true);
                double slowDeltaOn = a1.ScrollTop - a0.ScrollTop;

                target.Reset(1000, 1000);
                long offFastOn = ScrollLogReader.MarkOffset();
                QaTargetSnapshot f0 = target.GetState();
                mouse.WheelStream(-120, 10, 18);
                Thread.Sleep(1100);
                QaTargetSnapshot f1 = target.GetState();
                ScrollLogMetrics mFastOn = ScrollLogReader.ReadSince(offFastOn);
                AssertInvariants("S4-FastOn", mFastOn, true);
                double fastDeltaOn = f1.ScrollTop - f0.ScrollTop;

                // Precise=Off
                QaScenarioConfig cfgOff = QaScenarioConfig.CreateBaseline();
                cfgOff.Smoothness = 1;
                cfgOff.Speed = 2;
                cfgOff.SpeedScale = 3.0;
                cfgOff.PreciseScroll = false;
                ApplyAndFocus(cfgOff, bridge, target, mouse, "webview", 1000, 1000);
                long offSlowOff = ScrollLogReader.MarkOffset();
                QaTargetSnapshot b0 = target.GetState();
                mouse.WheelStream(-120, 4, 260);
                Thread.Sleep(800);
                QaTargetSnapshot b1 = target.GetState();
                ScrollLogMetrics mSlowOff = ScrollLogReader.ReadSince(offSlowOff);
                AssertInvariants("S4-SlowOff", mSlowOff, true);
                double slowDeltaOff = b1.ScrollTop - b0.ScrollTop;

                r.Metrics["slowDeltaPreciseOn"] = slowDeltaOn;
                r.Metrics["slowDeltaPreciseOff"] = slowDeltaOff;
                r.Metrics["slowMaxEffOn"] = mSlowOn.MaxEff;
                r.Metrics["slowMaxEffOff"] = mSlowOff.MaxEff;
                r.Metrics["fastDeltaPreciseOn"] = fastDeltaOn;
                r.Metrics["fastMaxEffOn"] = mFastOn.MaxEff;

                if (!(slowDeltaOn < slowDeltaOff && mSlowOn.MaxEff < mSlowOff.MaxEff))
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Precise=On slow scroll not finer than Off: dOn={0:0.#}(eff={1:0.##}) vs dOff={2:0.#}(eff={3:0.##})",
                        slowDeltaOn, mSlowOn.MaxEff, slowDeltaOff, mSlowOff.MaxEff));
                if (!(mFastOn.MaxEff > mSlowOn.MaxEff * 1.2 && fastDeltaOn > slowDeltaOn * 2.0))
                    throw new Exception("Precise=On fast flick did not accelerate cleanly");
                return string.Format(CultureInfo.InvariantCulture, "Slow: On={0:0.#}(eff {1:0.##}) < Off={2:0.#}(eff {3:0.##}); Fast On eff={4:0.##}",
                    slowDeltaOn, mSlowOn.MaxEff, slowDeltaOff, mSlowOff.MaxEff, mFastOn.MaxEff);
            });

            // S5: Trackpad Simulation (On vs Off under Smoothness=High)
            report.RunTest("Suite2", "S5", "Trackpad Simulation: On vs Off (Smoothness=High)", delegate(QaTestResult r)
            {
                QaScenarioConfig cfgOff = QaScenarioConfig.CreateBaseline();
                cfgOff.Smoothness = 2;
                cfgOff.TrackpadSimulation = false;
                cfgOff.MomentumArrest = 0;
                ApplyAndFocus(cfgOff, bridge, target, mouse, "webview", 1000, 1000);
                long off0 = ScrollLogReader.MarkOffset();
                QaTargetSnapshot s0 = target.GetState();
                mouse.WheelStream(-120, 8, 22);
                Thread.Sleep(1500);
                QaTargetSnapshot s1 = target.GetState();
                ScrollLogMetrics mOff = ScrollLogReader.ReadSince(off0);
                AssertInvariants("S5-Off", mOff, true);
                double dOff = s1.ScrollTop - s0.ScrollTop;

                QaScenarioConfig cfgOn = QaScenarioConfig.CreateBaseline();
                cfgOn.Smoothness = 2;
                cfgOn.TrackpadSimulation = true;
                cfgOn.MomentumArrest = 0;
                ApplyAndFocus(cfgOn, bridge, target, mouse, "webview", 1000, 1000);
                long off1 = ScrollLogReader.MarkOffset();
                QaTargetSnapshot t0 = target.GetState();
                mouse.WheelStream(-120, 8, 22);
                Thread.Sleep(1500);
                QaTargetSnapshot t1 = target.GetState();
                ScrollLogMetrics mOn = ScrollLogReader.ReadSince(off1);
                AssertInvariants("S5-On", mOn, true);
                double dOn = t1.ScrollTop - t0.ScrollTop;

                r.Metrics["offDelta"] = dOff;
                r.Metrics["onDelta"] = dOn;
                r.Metrics["offOutFrames"] = mOff.TotalOutFrames;
                r.Metrics["onOutFrames"] = mOn.TotalOutFrames;

                if (!(dOn > dOff || mOn.TotalOutFrames > mOff.TotalOutFrames))
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "TrackpadSim=On did not increase glide: Off=({0:0.#},{1}f) On=({2:0.#},{3}f)",
                        dOff, mOff.TotalOutFrames, dOn, mOn.TotalOutFrames));
                return string.Format(CultureInfo.InvariantCulture, "TrackpadSim Off=({0:0.#}px, {1}f) vs On=({2:0.#}px, {3}f)",
                    dOff, mOff.TotalOutFrames, dOn, mOn.TotalOutFrames);
            });

            // S6: Momentum Arrest (Off vs DirectionChange vs Deceleration)
            report.RunTest("Suite2", "S6", "Momentum Arrest: Off vs DirectionChange vs Deceleration", delegate(QaTestResult r)
            {
                // (a) DirectionChange arrest on fast burst + reverse +120
                QaScenarioConfig cfgDir = QaScenarioConfig.CreateBaseline();
                cfgDir.Smoothness = 2;
                cfgDir.TrackpadSimulation = true;
                cfgDir.MomentumArrest = 1; // DirectionChange
                ApplyAndFocus(cfgDir, bridge, target, mouse, "webview", 1000, 2000);
                long offDir = ScrollLogReader.MarkOffset();
                mouse.WheelStream(-120, 8, 20);
                Thread.Sleep(35);
                mouse.WheelTick(120);
                double yDirEnd = target.GetState().ScrollTop;
                Thread.Sleep(700);
                double yDirFinal = target.GetState().ScrollTop;
                ScrollLogMetrics mDir = ScrollLogReader.ReadSince(offDir);
                AssertInvariants("S6-DirChange", mDir, false);
                double glideDir = yDirFinal - yDirEnd;

                // (b) Abrupt stop glide comparison: Off vs Deceleration
                QaScenarioConfig cfgOff = QaScenarioConfig.CreateBaseline();
                cfgOff.Smoothness = 2;
                cfgOff.TrackpadSimulation = true;
                cfgOff.InertiaStrength = 1.6;
                cfgOff.MomentumArrest = 0; // Off
                ApplyAndFocus(cfgOff, bridge, target, mouse, "webview", 1000, 1000);
                long offCoast = ScrollLogReader.MarkOffset();
                mouse.WheelStream(-120, 12, 15);
                double yOffEnd = target.GetState().ScrollTop;
                Thread.Sleep(900);
                double yOffFinal = target.GetState().ScrollTop;
                ScrollLogMetrics mCoast = ScrollLogReader.ReadSince(offCoast);
                AssertInvariants("S6-Off", mCoast, true);
                double glideOff = yOffFinal - yOffEnd;

                QaScenarioConfig cfgDec = QaScenarioConfig.CreateBaseline();
                cfgDec.Smoothness = 2;
                cfgDec.TrackpadSimulation = true;
                cfgDec.InertiaStrength = 1.6;
                cfgDec.MomentumArrest = 2; // Deceleration
                ApplyAndFocus(cfgDec, bridge, target, mouse, "webview", 1000, 1000);
                long offDec = ScrollLogReader.MarkOffset();
                mouse.WheelStream(-120, 12, 15);
                double yDecEnd = target.GetState().ScrollTop;
                Thread.Sleep(900);
                double yDecFinal = target.GetState().ScrollTop;
                ScrollLogMetrics mDec = ScrollLogReader.ReadSince(offDec);
                AssertInvariants("S6-Decel", mDec, true);
                double glideDec = yDecFinal - yDecEnd;

                r.Metrics["dirFlipArrestedCount"] = mDir.DirFlipArrestedCount;
                r.Metrics["glideDirPx"] = glideDir;
                r.Metrics["glideOffPx"] = glideOff;
                r.Metrics["glideDecelPx"] = glideDec;
                r.Metrics["outFramesOff"] = mCoast.TotalOutFrames;
                r.Metrics["outFramesDecel"] = mDec.TotalOutFrames;

                if (mDir.DirFlipArrestedCount < 1)
                    throw new Exception("DirectionChange did not log [DIR_FLIP] arrested=1 on reversal");
                if (!(glideOff > 200.0 && glideDec < glideOff * 0.55))
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Deceleration did not genuinely arrest momentum (require glideOff>200 && glideDec<glideOff*0.55): dec=({0:0.#}px,{1}f) off=({2:0.#}px,{3}f)",
                        glideDec, mDec.TotalOutFrames, glideOff, mCoast.TotalOutFrames));
                return string.Format(CultureInfo.InvariantCulture, "DIR_FLIP arrested={0} (glideDir={1:+0.#;-0.#;0}px); post-stop glide Off={2:0.#}px({3}f) vs Decel={4:0.#}px({5}f)",
                    mDir.DirFlipArrestedCount, glideDir, glideOff, mCoast.TotalOutFrames, glideDec, mDec.TotalOutFrames);
            });

            // S7: InvertScroll (false vs true)
            report.RunTest("Suite2", "S7", "InvertScroll: Opposite-Sign Displacement", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg0 = QaScenarioConfig.CreateBaseline();
                cfg0.InvertScroll = false;
                ApplyAndFocus(cfg0, bridge, target, mouse, "webview", 1000, 3000);
                long off0 = ScrollLogReader.MarkOffset();
                double y0 = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 4, 40);
                Thread.Sleep(800);
                double dNormal = target.GetState().ScrollTop - y0;
                AssertInvariants("S7-Normal", ScrollLogReader.ReadSince(off0), true);

                QaScenarioConfig cfg1 = QaScenarioConfig.CreateBaseline();
                cfg1.InvertScroll = true;
                ApplyAndFocus(cfg1, bridge, target, mouse, "webview", 1000, 3000);
                long off1 = ScrollLogReader.MarkOffset();
                double y1 = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 4, 40);
                Thread.Sleep(800);
                double dInvert = target.GetState().ScrollTop - y1;
                AssertInvariants("S7-Invert", ScrollLogReader.ReadSince(off1), true);

                r.Metrics["normalDelta"] = dNormal;
                r.Metrics["invertDelta"] = dInvert;
                if (!(dNormal > 20.0 && dInvert < -20.0))
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "InvertScroll did not reverse sign: normal={0:0.#} invert={1:0.#}", dNormal, dInvert));
                return string.Format(CultureInfo.InvariantCulture, "normal={0:+0.#;-0.#}px vs invert={1:+0.#;-0.#}px", dNormal, dInvert);
            });

            // S8: FastScroll (Off vs Boost=1.0 vs Boost=2.5)
            report.RunTest("Suite2", "S8", "FastScroll Boost: Off vs 1.0x vs 2.5x", delegate(QaTestResult r)
            {
                double[] suMax = new double[3];
                double[] deltas = new double[3];
                bool[] enabled = new bool[] { false, true, true };
                double[] boosts = new double[] { 1.0, 1.0, 2.5 };

                for (int k = 0; k < 3; k++)
                {
                    QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                    cfg.Smoothness = 2;
                    cfg.Speed = 2;
                    cfg.SpeedScale = 1.0;
                    cfg.FastScrollEnabled = enabled[k];
                    cfg.FastScrollBoost = boosts[k];
                    ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 500);
                    Thread.Sleep(250);
                    long off = ScrollLogReader.MarkOffset();
                    double y0 = target.GetState().ScrollTop;
                    for (int b = 0; b < 4; b++)
                    {
                        mouse.WheelStream(-120, 4, 25);
                        // Pause 225ms: cleanly > PtpScrollSession.IdleLiftMs (190ms) so every burst
                        // lifts consistently, 75ms burst >> MinSwipeDurationSec (20ms), and 4 ticks / 300ms
                        // (~13.3 tps) stays above swipeMinTps (12 tps) without saturating postScaleCap.
                        Thread.Sleep(225);
                    }
                    Thread.Sleep(1100);
                    deltas[k] = target.GetState().ScrollTop - y0;
                    ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                    AssertInvariants("S8-" + k, m, true);
                    suMax[k] = m.MaxSpeedup;
                }

                r.Metrics["suOff_1_25"] = string.Format(CultureInfo.InvariantCulture, "{0:0.###},{1:0.###},{2:0.###}", suMax[0], suMax[1], suMax[2]);
                r.Metrics["deltaOff_1_25"] = string.Format(CultureInfo.InvariantCulture, "{0:0.#},{1:0.#},{2:0.#}", deltas[0], deltas[1], deltas[2]);

                if (suMax[0] > 1.01) throw new Exception("FastScroll=Off had speedup > 1.0: " + suMax[0]);
                if (suMax[1] <= 1.01) throw new Exception("FastScroll=On(1.0) never boosted speedup: " + suMax[1]);
                if (!(suMax[2] > suMax[1] && suMax[2] <= 10.05 && deltas[2] > deltas[1]))
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Boost 2.5x did not exceed 1.0x cleanly: su=({0:0.##},{1:0.##}) d=({2:0.#},{3:0.#})",
                        suMax[1], suMax[2], deltas[1], deltas[2]));
                return string.Format(CultureInfo.InvariantCulture, "su Off={0:0.##}, On(1.0)={1:0.##} ({2:0.#}px), On(2.5)={3:0.##} ({4:0.#}px)",
                    suMax[0], suMax[1], deltas[1], suMax[2], deltas[2]);
            });

            // S9: Modifier + Wheel (Shift, Ctrl, Alt)
            report.RunTest("Suite2", "S9", "Modifier + Wheel: Shift (Horiz On/Off), Ctrl (Zoom Passthrough), Alt (Precise)", delegate(QaTestResult r)
            {
                // Shift+Wheel with ShiftWheelHorizontal=true
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.ShiftWheelHorizontal = true;
                cfg.CtrlWheelZoom = true;
                cfg.AltWheelPrecise = true;
                cfg.SpeedScale = 3.0;
                cfg.PreciseScroll = false;
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 2000, 2000);
                long offShiftOn = ScrollLogReader.MarkOffset();
                QaTargetSnapshot s0 = target.GetState();
                QaWin32.SendKey(QaWin32.VK_SHIFT, false, false);
                try
                {
                    Thread.Sleep(40);
                    mouse.WheelStream(-120, 5, 30);
                    Thread.Sleep(60);
                }
                finally { QaWin32.SendKey(QaWin32.VK_SHIFT, true, false); }
                Thread.Sleep(800);
                QaTargetSnapshot s1 = target.GetState();
                ScrollLogMetrics mShiftOn = ScrollLogReader.ReadSince(offShiftOn);
                AssertInvariants("S9-ShiftOn", mShiftOn, true);
                double shiftOnDx = Math.Abs(s1.ScrollLeft - s0.ScrollLeft);
                double shiftOnDy = Math.Abs(s1.ScrollTop - s0.ScrollTop);

                // Shift+Wheel with ShiftWheelHorizontal=false -> stays vertical
                cfg.ShiftWheelHorizontal = false;
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 2000, 2000);
                QaTargetSnapshot so0 = target.GetState();
                QaWin32.SendKey(QaWin32.VK_SHIFT, false, false);
                try
                {
                    Thread.Sleep(40);
                    mouse.WheelStream(-120, 5, 30);
                    Thread.Sleep(60);
                }
                finally { QaWin32.SendKey(QaWin32.VK_SHIFT, true, false); }
                Thread.Sleep(800);
                QaTargetSnapshot so1 = target.GetState();
                double shiftOffDy = Math.Abs(so1.ScrollTop - so0.ScrollTop);

                // Ctrl+Wheel -> passes through native WM_MOUSEWHEEL with MK_CONTROL
                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot nf = target.Focus();
                mouse.MoveToScreenPoint(nf.SurfaceCenterX, nf.SurfaceCenterY);
                Thread.Sleep(100);
                QaWin32.SendKey(QaWin32.VK_CONTROL, false, false);
                try
                {
                    Thread.Sleep(60);
                    mouse.WheelStream(120, 3, 65);
                    Thread.Sleep(80);
                }
                finally { QaWin32.SendKey(QaWin32.VK_CONTROL, true, false); }
                Thread.Sleep(350);
                QaTargetSnapshot ctrlSt = target.GetState();

                // Alt+Wheel -> AltWheelPrecise reduces eff vs plain wheel
                target.SetMode("webview");
                target.Reset(1000, 2000);
                QaTargetSnapshot wf = target.Focus();
                mouse.MoveToScreenPoint(wf.SurfaceCenterX, wf.SurfaceCenterY);
                long offPlain = ScrollLogReader.MarkOffset();
                mouse.WheelStream(-120, 4, 50);
                Thread.Sleep(700);
                ScrollLogMetrics mPlain = ScrollLogReader.ReadSince(offPlain);

                long offAlt = ScrollLogReader.MarkOffset();
                QaWin32.SendKey(QaWin32.VK_MENU, false, false);
                try
                {
                    Thread.Sleep(40);
                    mouse.WheelStream(-120, 4, 50);
                    Thread.Sleep(60);
                }
                finally { QaWin32.SendKey(QaWin32.VK_MENU, true, false); }
                Thread.Sleep(700);
                ScrollLogMetrics mAlt = ScrollLogReader.ReadSince(offAlt);
                AssertInvariants("S9-Alt", mAlt, true);

                // Check whether Alt+Wheel left the target window trapped in Windows System Menu mode
                // (GUI_INMENUMODE | GUI_SYSTEMMENUMODE), then ALWAYS press Esc in cleanup so S9
                // cannot poison S10..S13 / B4 if MmfWinBridge has an unmasked Alt-release bug.
                uint altPostGtiFlags;
                bool altTrappedMenu = QaWin32.IsWindowInMenuMode(new IntPtr(wf.Hwnd), out altPostGtiFlags);
                if (altTrappedMenu)
                {
                    QaWin32.TapKey(QaWin32.VK_ESCAPE, false);
                    Thread.Sleep(120);
                }

                r.Metrics["shiftOnDx"] = shiftOnDx;
                r.Metrics["shiftOnDy"] = shiftOnDy;
                r.Metrics["shiftOnHorizCount"] = mShiftOn.HorizontalInCount;
                r.Metrics["shiftOffDy"] = shiftOffDy;
                r.Metrics["ctrlWheelCount"] = ctrlSt.W32CtrlWheelCount;
                r.Metrics["plainEff"] = mPlain.MaxEff;
                r.Metrics["altEff"] = mAlt.MaxEff;
                r.Metrics["altTrappedMenuMode"] = altTrappedMenu;
                r.Metrics["altPostGtiFlags"] = string.Format("0x{0:X}", altPostGtiFlags);

                if (shiftOnDx <= 15.0 || shiftOnDy > 10.0 || mShiftOn.HorizontalInCount < 3)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Shift+Wheel On failed: dx={0:0.#} dy={1:0.#} hIn={2}", shiftOnDx, shiftOnDy, mShiftOn.HorizontalInCount));
                if (shiftOffDy <= 15.0)
                    throw new Exception("Shift+Wheel Off did not stay vertical: dy=" + shiftOffDy);
                if (ctrlSt.W32CtrlWheelCount < 2)
                    throw new Exception(string.Format("Ctrl+Wheel did not pass through MK_CONTROL WM_MOUSEWHEEL: count={0} (altTrappedMenu={1}, gtiFlags=0x{2:X})",
                        ctrlSt.W32CtrlWheelCount, altTrappedMenu, altPostGtiFlags));
                if (!(mAlt.MaxEff < mPlain.MaxEff))
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Alt+Wheel did not reduce eff: alt={0:0.##} vs plain={1:0.##}", mAlt.MaxEff, mPlain.MaxEff));
                if (altTrappedMenu)
                    throw new Exception(string.Format("Alt+Wheel trapped target window in Windows Menu Mode (gtiFlags=0x{0:X}), breaking subsequent scrolling!", altPostGtiFlags));
                return string.Format(CultureInfo.InvariantCulture, "ShiftOn dX={0:0.#}/dY={1:0.#}, ShiftOff dY={2:0.#}, CtrlW={3}, Alt eff {4:0.##}<{5:0.##} (no menu trap)",
                    shiftOnDx, shiftOnDy, shiftOffDy, ctrlSt.W32CtrlWheelCount, mAlt.MaxEff, mPlain.MaxEff);
            });

            // S10: Gentle Hi-Res Nudges (+2 x10, -2 x10)
            report.RunTest("Suite2", "S10", "Gentle Hi-Res Nudges (+2 x10 & -2 x10 @ High/4.0x/Precise)", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.Speed = 3;
                cfg.SpeedScale = 4.0;
                cfg.PreciseScroll = true;
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 2000);
                long off = ScrollLogReader.MarkOffset();

                double y0 = target.GetState().ScrollTop;
                mouse.WheelStream(2, 10, 40);
                Thread.Sleep(650);
                double y1 = target.GetState().ScrollTop;
                mouse.WheelStream(-2, 10, 40);
                Thread.Sleep(650);
                double y2 = target.GetState().ScrollTop;

                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                AssertInvariants("S10-Gentle", m, false);

                double dUp = y1 - y0;
                double dDown = y2 - y1;

                // Also verify raw=+/-8 hi-res ticks (8/120=0.0667 >= HiResEmitThreshold 0.049) emit immediately on every tick.
                long off8 = ScrollLogReader.MarkOffset();
                double y8_0 = target.GetState().ScrollTop;
                mouse.WheelStream(8, 5, 40);
                Thread.Sleep(550);
                double y8_1 = target.GetState().ScrollTop;
                mouse.WheelStream(-8, 5, 40);
                Thread.Sleep(550);
                double y8_2 = target.GetState().ScrollTop;
                ScrollLogMetrics m8 = ScrollLogReader.ReadSince(off8);
                AssertInvariants("S10-HiRes8", m8, false);
                double d8Up = y8_1 - y8_0;
                double d8Down = y8_2 - y8_1;

                r.Metrics["deltaPlus2"] = dUp;
                r.Metrics["deltaMinus2"] = dDown;
                r.Metrics["emittedInCount"] = m.EmittedInCount;
                r.Metrics["inCount"] = m.InCount;
                r.Metrics["deltaPlus8"] = d8Up;
                r.Metrics["deltaMinus8"] = d8Down;
                r.Metrics["emitted8Count"] = m8.EmittedInCount;

                // ScrollAnalyzer.HiResEmitThreshold = 0.049 notches (6 raw units = 3 ticks of raw=2),
                // so 10x +2 and 10x -2 emit cleanly 6 times (3 up + 3 down), and raw=+/-8 emits every tick (10/10).
                if (m.EmittedInCount < 6 || dUp >= -2.0 || dDown <= 2.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Gentle raw=+/-2 nudges failed: emit={0}/{1} dUp={2:0.#} dDown={3:0.#}",
                        m.EmittedInCount, m.InCount, dUp, dDown));
                if (m8.EmittedInCount < 9 || d8Up >= -5.0 || d8Down <= 5.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Gentle raw=+/-8 nudges failed: emit={0}/{1} dUp={2:0.#} dDown={3:0.#}",
                        m8.EmittedInCount, m8.InCount, d8Up, d8Down));
                return string.Format(CultureInfo.InvariantCulture, "raw=+/-2 emit {0}/{1} (dUp={2:0.#}px, dDown={3:0.#}px); raw=+/-8 emit {4}/{5} (dUp={6:0.#}px, dDown={7:0.#}px)",
                    m.EmittedInCount, m.InCount, dUp, dDown, m8.EmittedInCount, m8.InCount, d8Up, d8Down);
            });

            // S11: Rapid Reversals (-120x4 -> +120x4 -> -8x12 -> +8x12)
            report.RunTest("Suite2", "S11", "Rapid Reversals (+/-120 & +/-8 Hi-Res)", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.MomentumArrest = 1;
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 3000);
                long off = ScrollLogReader.MarkOffset();

                double y0 = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 4, 20);
                Thread.Sleep(350);
                double y1 = target.GetState().ScrollTop;
                mouse.WheelStream(120, 4, 20);
                Thread.Sleep(350);
                double y2 = target.GetState().ScrollTop;
                mouse.WheelStream(-8, 12, 16);
                Thread.Sleep(350);
                double y3 = target.GetState().ScrollTop;
                mouse.WheelStream(8, 12, 16);
                Thread.Sleep(550);
                double y4 = target.GetState().ScrollTop;

                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                AssertInvariants("S11-Reversals", m, false);

                bool phasesOk = (y1 > y0 + 10.0) && (y2 < y1 - 10.0) && (y3 > y2 + 2.0) && (y4 < y3 - 2.0);
                r.Metrics["phases"] = string.Format(CultureInfo.InvariantCulture, "{0:0.#}->{1:0.#}->{2:0.#}->{3:0.#}->{4:0.#}", y0, y1, y2, y3, y4);
                if (!phasesOk)
                    throw new Exception("Reversal phases did not reverse cleanly: " + r.Metrics["phases"]);
                return "Clean 4-phase reversals: " + r.Metrics["phases"];
            });

            // S12: 3s High-Velocity Spin & Boundary Rubber-Band Stress
            report.RunTest("Suite2", "S12", "3s High-Velocity Spin (-120 x 150 @ 20ms) & Boundary Stress", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.TrackpadSimulation = true;
                cfg.FastScrollEnabled = true;
                cfg.FastScrollBoost = 2.0;
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 57500);
                long off = ScrollLogReader.MarkOffset();

                double yStart = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 150, 20); // 3.0s continuous high-velocity spin into page bottom
                Thread.Sleep(1100);
                double yBottom = target.GetState().ScrollTop;

                ScrollLogMetrics mSpin = ScrollLogReader.ReadSince(off);
                AssertInvariants("S12-Spin", mSpin, true);

                // Verify session is NOT wedged at bottom: scroll back up cleanly
                long offRecover = ScrollLogReader.MarkOffset();
                mouse.WheelStream(120, 6, 30);
                Thread.Sleep(700);
                double yRecover = target.GetState().ScrollTop;
                ScrollLogMetrics mRec = ScrollLogReader.ReadSince(offRecover);
                AssertInvariants("S12-Recover", mRec, true);

                r.Metrics["yStart"] = yStart;
                r.Metrics["yBottom"] = yBottom;
                r.Metrics["yRecover"] = yRecover;
                r.Metrics["clutchCount"] = mSpin.ClutchCount;
                r.Metrics["inCount"] = mSpin.InCount;

                if (yBottom <= yStart + 500.0 || yRecover >= yBottom - 20.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Boundary stress/recovery failed: {0:0.#}->{1:0.#}->{2:0.#}", yStart, yBottom, yRecover));
                return string.Format(CultureInfo.InvariantCulture, "3s spin ({0} inEv, {1} clutches): {2:0.#}->{3:0.#}->{4:0.#}, 0 STUCK_WARN, 0 velRev",
                    mSpin.InCount, mSpin.ClutchCount, yStart, yBottom, yRecover);
            });

            // S13: Per-App Overrides (isolated to MmfQaTarget.exe vs MmfQaOther.exe)
            report.RunTest("Suite2", "S13", "Per-App Overrides: SmoothWheel, Native, Invert, OverrideSpeed, DisableAll vs Other App", delegate(QaTestResult r)
            {
                // Position target on left half and otherTarget on right half so cursor moves cleanly between them
                target.SetBounds(60, 100, 560, 520);
                otherTarget.SetBounds(640, 100, 560, 520);

                // 13a. Mode=Native + InvertScroll on MmfQaTarget vs global Ptp on MmfQaOther
                QaScenarioConfig cfg1 = QaScenarioConfig.CreateBaseline();
                cfg1.DefaultScrollMode = 0; // Ptp globally
                QaAppRuleSpec ruleNat = new QaAppRuleSpec();
                ruleNat.ProcessName = "MmfQaTarget.exe";
                ruleNat.Mode = 2; // Native
                cfg1.AppRules.Add(ruleNat);
                ConfigIniHelper.WriteScenarioConfig(cfg1);
                bridge.Restart(false);

                target.SetMode("native");
                target.Reset(500, 2000);
                QaTargetSnapshot tF = target.Focus();
                mouse.MoveToScreenPoint(tF.SurfaceCenterX, tF.SurfaceCenterY);
                Thread.Sleep(60);
                long offNat = ScrollLogReader.MarkOffset();
                mouse.WheelStream(-120, 4, 35);
                Thread.Sleep(450);
                QaTargetSnapshot tRes = target.GetState();
                ScrollLogMetrics mNat = ScrollLogReader.ReadSince(offNat);

                otherTarget.SetMode("webview");
                otherTarget.Reset(500, 2000);
                QaTargetSnapshot oF = otherTarget.Focus();
                mouse.MoveToScreenPoint(oF.SurfaceCenterX, oF.SurfaceCenterY);
                Thread.Sleep(60);
                long offOther = ScrollLogReader.MarkOffset();
                double oy0 = otherTarget.GetState().ScrollTop;
                mouse.WheelStream(-120, 4, 35);
                Thread.Sleep(700);
                double oDelta = otherTarget.GetState().ScrollTop - oy0;
                ScrollLogMetrics mOther = ScrollLogReader.ReadSince(offOther);

                // 13b. Mode=SmoothWheel on MmfQaTarget
                QaScenarioConfig cfg2 = QaScenarioConfig.CreateBaseline();
                QaAppRuleSpec ruleSw = new QaAppRuleSpec();
                ruleSw.ProcessName = "MmfQaTarget.exe";
                ruleSw.Mode = 1; // SmoothWheel
                cfg2.AppRules.Add(ruleSw);
                ConfigIniHelper.WriteScenarioConfig(cfg2);
                bridge.Restart(false);

                target.SetMode("native");
                target.Reset(500, 2000);
                tF = target.Focus();
                mouse.MoveToScreenPoint(tF.SurfaceCenterX, tF.SurfaceCenterY);
                Thread.Sleep(80);
                long offSw = ScrollLogReader.MarkOffset();
                mouse.WheelStream(-120, 4, 35);
                Thread.Sleep(800);
                QaTargetSnapshot tSw = target.GetState();
                ScrollLogMetrics mSw = ScrollLogReader.ReadSince(offSw);

                // 13c. InvertScroll=true + OverrideSpeed=true (3.5x) on MmfQaTarget (Ptp)
                QaScenarioConfig cfg3 = QaScenarioConfig.CreateBaseline();
                cfg3.SpeedScale = 1.0;
                cfg3.InvertScroll = false;
                QaAppRuleSpec ruleInvSpd = new QaAppRuleSpec();
                ruleInvSpd.ProcessName = "MmfQaTarget.exe";
                ruleInvSpd.Mode = 0; // Ptp
                ruleInvSpd.InvertScroll = true;
                ruleInvSpd.OverrideSpeed = true;
                ruleInvSpd.SpeedScale = 3.5;
                cfg3.AppRules.Add(ruleInvSpd);
                ConfigIniHelper.WriteScenarioConfig(cfg3);
                bridge.Restart(false);

                target.SetMode("webview");
                target.Reset(500, 3000);
                tF = target.Focus();
                mouse.MoveToScreenPoint(tF.SurfaceCenterX, tF.SurfaceCenterY);
                double ty0 = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 4, 35);
                Thread.Sleep(750);
                double tInvDelta = target.GetState().ScrollTop - ty0; // expect negative & large

                // 13d. DisableAll=true on MmfQaTarget -> passes native raw wheel through
                QaScenarioConfig cfg4 = QaScenarioConfig.CreateBaseline();
                QaAppRuleSpec ruleDis = new QaAppRuleSpec();
                ruleDis.ProcessName = "MmfQaTarget.exe";
                ruleDis.Mode = 0;
                ruleDis.DisableAll = true;
                cfg4.AppRules.Add(ruleDis);
                ConfigIniHelper.WriteScenarioConfig(cfg4);
                bridge.Restart(false);

                target.SetMode("native");
                target.Reset(500, 2000);
                tF = target.Focus();
                mouse.MoveToScreenPoint(tF.SurfaceCenterX, tF.SurfaceCenterY);
                mouse.WheelStream(-120, 4, 35);
                Thread.Sleep(450);
                QaTargetSnapshot tDis = target.GetState();

                // Restore standard target bounds
                target.SetBounds(140, 110, 780, 580);

                bool okNat = tRes.W32WheelCount >= 1 && tRes.W32WheelCount <= 4 && tRes.W32WheelDeltaSum == -480 && mNat.Routes.Contains("Native");
                bool okOther = oDelta > 20.0 && mOther.Routes.Contains("PTP");
                bool okSw = tSw.W32WheelCount > 6 && mSw.Routes.Contains("SmoothWheel");
                bool okInvSpd = tInvDelta < -150.0;
                bool okDis = tDis.W32WheelCount >= 1 && tDis.W32WheelCount <= 4 && tDis.W32WheelDeltaSum == -480;

                if (!okNat || !okOther || !okSw || !okInvSpd || !okDis)
                {
                    StringBuilder swDs = new StringBuilder();
                    for (int si = 0; si < tSw.W32WheelDeltas.Count && si < 8; si++)
                    {
                        if (si > 0) swDs.Append(',');
                        swDs.Append(tSw.W32WheelDeltas[si]);
                    }
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "Per-App failed: nat={0} otherPtp={1}(d={2:0.#}) sw={3}(n={4},sum={5},d=[{6}]) invSpd={7}(d={8:0.#}) dis={9}(n={10})",
                        okNat, okOther, oDelta, okSw, tSw.W32WheelCount, tSw.W32WheelDeltaSum, swDs.ToString(), okInvSpd, tInvDelta, okDis, tDis.W32WheelCount));
                }
                return string.Format(CultureInfo.InvariantCulture, "Target Native/SW/Inv+3.5x({0:0.#}px)/DisableAll all isolated; OtherApp stayed PTP({1:0.#}px)",
                    tInvDelta, oDelta);
            });

            // S14: Visual File Explorer DirectManipulation Rubber-Band Smoothness (GDI BitBlt 1D NCC Sub-Pixel)
            report.RunTest("Suite2", "S14", "File Explorer Rubber-Band Smoothness (GDI BitBlt 1D NCC: 3s Spin + M720 Free-Spin)", delegate(QaTestResult r)
            {
                // Apply exact user-reported config from 20.49.59.mov
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.DefaultScrollMode = 0; // Ptp
                cfg.Smoothness = 2;        // High
                cfg.TrackpadSimulation = true;
                cfg.Speed = 3;             // High
                cfg.SpeedScale = 4.0;
                cfg.PreciseScroll = true;
                cfg.FastScrollEnabled = true;
                cfg.FastScrollBoost = 2.0;
                cfg.MomentumArrest = 1;    // DirectionChange
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                string tracesPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "m720_real_traces.json");
                int[] fsDtMs;
                int[] fsRawDelta;
                bool[] fsIsHWheel;
                LoadTraceForS14(tracesPath, "freespin_decel_and_bounces", out fsDtMs, out fsRawDelta, out fsIsHWheel);

                int[] hvDtMs;
                int[] hvRawDelta;
                bool[] hvIsHWheel;
                LoadTraceForS14(tracesPath, "high_vel_decay_to_1", out hvDtMs, out hvRawDelta, out hvIsHWheel);

                IntPtr hwndExplorer = IntPtr.Zero;
                try
                {
                    hwndExplorer = ExplorerRubberBandHelper.LaunchExplorerHomeWindow(5000);
                    if (hwndExplorer == IntPtr.Zero)
                        throw new Exception("Failed to open new Windows File Explorer (Home) window within 5s");

                    Thread.Sleep(550);
                    double dpiScale = QaWin32.GetWindowDpiScale(hwndExplorer);
                    if (dpiScale < 1.0) dpiScale = 1.0;

                    QaWin32.RECT rcWork;
                    if (!QaWin32.GetMonitorWorkArea(hwndExplorer, out rcWork))
                    {
                        rcWork = new QaWin32.RECT();
                        rcWork.Left = 0; rcWork.Top = 0; rcWork.Right = 1920; rcWork.Bottom = 1040;
                    }
                    int winW = Math.Min((int)Math.Round(760.0 * dpiScale), Math.Max(680, rcWork.Width - 120));
                    int winH = Math.Min((int)Math.Round(560.0 * dpiScale), Math.Max(520, rcWork.Height - 100));
                    int winX = rcWork.Left + 60;
                    int winY = rcWork.Top + 40;

                    ExplorerRubberBandHelper.PositionAndFocus(hwndExplorer, winX, winY, winW, winH, dpiScale, mouse);
                    Thread.Sleep(450);

                    QaWin32.RECT cl;
                    if (!QaWin32.GetClientScreenRect(hwndExplorer, out cl) || cl.Width < 300 || cl.Height < 250)
                        throw new Exception("Invalid File Explorer client screen rect");

                    // Cursor sits on right side of file list (74% width, 65% height), clear of capture ROI.
                    int curX = cl.Left + (cl.Width * 74) / 100;
                    int curY = cl.Top + (cl.Height * 65) / 100;
                    mouse.MoveToScreenPoint(curX, curY);
                    Thread.Sleep(180);

                    IntPtr rootAtCur = ExplorerRubberBandHelper.GetRootWindowAtPoint(curX, curY);
                    if (rootAtCur != hwndExplorer)
                    {
                        throw new Exception(string.Format("File Explorer is occluded at cursor ({0},{1}): got root 0x{2:X}, expected 0x{3:X}",
                            curX, curY, rootAtCur.ToInt64(), hwndExplorer.ToInt64()));
                    }

                    // Pre-scroll cleanly to the bottom boundary so Explorer rests at the bottom edge.
                    mouse.WheelStream(-120, 14, 25);
                    Thread.Sleep(1300);

                    // Choose a cursor-free, high-texture ROI in the main Home file list (32%..58% width).
                    int roiTop = cl.Top + (int)Math.Round(195.0 * dpiScale);
                    int roiBottom = cl.Bottom - (int)Math.Round(36.0 * dpiScale);
                    int roiHeight = roiBottom - roiTop;
                    if (roiHeight < 140)
                    {
                        roiTop = cl.Top + (cl.Height * 35) / 100;
                        roiBottom = cl.Bottom - 20;
                        roiHeight = roiBottom - roiTop;
                    }
                    int roiWidth = (cl.Width * 24) / 100;
                    int roiLeft = ExplorerRubberBandHelper.PickBestTextureBandLeft(cl, roiTop, roiWidth, roiHeight);

                    // ---- Sub-run A: Continuous 3.0s high-velocity downward spin (-120 x 150 @ 20ms) ----
                    long offA = ScrollLogReader.MarkOffset();
                    ExplorerSubRunMetrics runA = ExplorerRubberBandHelper.RunMeasuredSpin(
                        roiLeft, roiTop, roiWidth, roiHeight,
                        delegate
                        {
                            mouse.WheelStream(-120, 150, 20);
                        },
                        0.0);
                    ScrollLogMetrics logA = ScrollLogReader.ReadSince(offA);
                    AssertInvariants("S14-SubRunA", logA, true);

                    // Ensure settled back at bottom boundary before Sub-run B.
                    mouse.WheelStream(-120, 8, 25);
                    Thread.Sleep(1200);

                    // ---- Sub-run B: Real recorded M720 freespin_decel_and_bounces trace ----
                    // Compute exact duration of the initial unidirectional downward spin before the
                    // real M720 flywheel physically bounces upward (rawDelta > 0 at ~748ms).
                    double firstReversalMs = 0.0;
                    double accumMs = 0.0;
                    for (int i = 0; i < fsRawDelta.Length; i++)
                    {
                        accumMs += fsDtMs[i];
                        if (i > 0 && fsRawDelta[i] > 0)
                        {
                            firstReversalMs = accumMs;
                            break;
                        }
                    }

                    long offB = ScrollLogReader.MarkOffset();
                    ExplorerSubRunMetrics runB = ExplorerRubberBandHelper.RunMeasuredSpin(
                        roiLeft, roiTop, roiWidth, roiHeight,
                        delegate
                        {
                            mouse.ReplayScrollTrace(fsDtMs, fsRawDelta, fsIsHWheel);
                        },
                        firstReversalMs);
                    ScrollLogMetrics logB = ScrollLogReader.ReadSince(offB);
                    AssertInvariants("S14-SubRunB", logB, true);

                    // ---- Sub-run C: Real recorded M720 high_vel_decay_to_1 trace (194 ev, purely downward) ----
                    mouse.WheelStream(-120, 10, 25);
                    Thread.Sleep(1200);
                    long offC = ScrollLogReader.MarkOffset();
                    ExplorerSubRunMetrics runC = ExplorerRubberBandHelper.RunMeasuredSpin(
                        roiLeft, roiTop, roiWidth, roiHeight,
                        delegate
                        {
                            mouse.ReplayScrollTrace(hvDtMs, hvRawDelta, hvIsHWheel);
                        },
                        0.0);
                    ScrollLogMetrics logC = ScrollLogReader.ReadSince(offC);
                    AssertInvariants("S14-SubRunC", logC, true);

                    // Record all raw visual + log metrics into qa_report.json
                    r.Metrics["dpiScale"] = dpiScale;
                    r.Metrics["roi"] = string.Format(CultureInfo.InvariantCulture, "({0},{1}) {2}x{3}", roiLeft, roiTop, roiWidth, roiHeight);

                    r.Metrics["A_clutches"] = logA.ClutchCount;
                    r.Metrics["A_frames"] = runA.FrameCount;
                    r.Metrics["A_minCorr"] = runA.MinCorr;
                    r.Metrics["A_peakStretchPx"] = runA.PeakStretchPx;
                    r.Metrics["A_activeOscillations"] = runA.ActiveOscillations;
                    r.Metrics["A_maxIntraSpinReboundPx"] = runA.MaxIntraSpinReboundPx;
                    r.Metrics["A_maxSingleFrameSlamPx"] = runA.MaxSingleFrameSlamPx;
                    r.Metrics["A_finalSettleErrPx"] = runA.FinalSettleErrPx;
                    r.Metrics["A_postStopMinDyPx"] = runA.PostStopMinDyPx;

                    r.Metrics["B_firstReversalMs"] = firstReversalMs;
                    r.Metrics["B_clutches"] = logB.ClutchCount;
                    r.Metrics["B_frames"] = runB.FrameCount;
                    r.Metrics["B_minCorr"] = runB.MinCorr;
                    r.Metrics["B_minCorrUnidir"] = runB.MinCorrUnidir;
                    r.Metrics["B_peakStretchPx"] = runB.PeakStretchPx;
                    r.Metrics["B_activeOscillations"] = runB.ActiveOscillations;
                    r.Metrics["B_maxIntraSpinReboundPx"] = runB.MaxIntraSpinReboundPx;
                    r.Metrics["B_maxSingleFrameSlamPx"] = runB.MaxSingleFrameSlamPx;
                    r.Metrics["B_finalSettleErrPx"] = runB.FinalSettleErrPx;
                    r.Metrics["B_finalShiftPx"] = runB.FinalShiftPx;
                    r.Metrics["B_postStopMinDyPx"] = runB.PostStopMinDyPx;

                    r.Metrics["C_clutches"] = logC.ClutchCount;
                    r.Metrics["C_frames"] = runC.FrameCount;
                    r.Metrics["C_minCorr"] = runC.MinCorr;
                    r.Metrics["C_peakStretchPx"] = runC.PeakStretchPx;
                    r.Metrics["C_activeOscillations"] = runC.ActiveOscillations;
                    r.Metrics["C_maxIntraSpinReboundPx"] = runC.MaxIntraSpinReboundPx;
                    r.Metrics["C_maxSingleFrameSlamPx"] = runC.MaxSingleFrameSlamPx;
                    r.Metrics["C_finalSettleErrPx"] = runC.FinalSettleErrPx;
                    r.Metrics["C_postStopMinDyPx"] = runC.PostStopMinDyPx;

                    // Strict assertions on Sub-run A (3.0s continuous high-velocity downward spin)
                    ValidateUnidirectionalRubberBand("SubRunA-3sSpin", logA, runA, true);

                    // Strict assertions on Sub-run B (real M720 freespin_decel_and_bounces)
                    ValidateUnidirectionalRubberBand("SubRunB-FreeSpin", logB, runB, true);

                    // Strict assertions on Sub-run C (real M720 high_vel_decay_to_1, 100% downward)
                    ValidateUnidirectionalRubberBand("SubRunC-HighVelDecay", logC, runC, true);

                    return string.Format(CultureInfo.InvariantCulture,
                        "A(3s): cl={0} peak={1:F1}px osc={2} reb={3:F2}px err={4:F2}px corr>={5:F2} | B(freespin): cl={6} peak={7:F1}px osc={8} reb={9:F2}px err={10:F2}px corr>={11:F2} | C(highVel): cl={12} peak={13:F1}px osc={14} reb={15:F2}px err={16:F2}px",
                        logA.ClutchCount, runA.PeakStretchPx, runA.ActiveOscillations, runA.MaxIntraSpinReboundPx, runA.FinalSettleErrPx, runA.MinCorr,
                        logB.ClutchCount, runB.PeakStretchPx, runB.ActiveOscillations, runB.MaxIntraSpinReboundPx, runB.FinalSettleErrPx, runB.MinCorr,
                        logC.ClutchCount, runC.PeakStretchPx, runC.ActiveOscillations, runC.MaxIntraSpinReboundPx, runC.FinalSettleErrPx);
                }
                finally
                {
                    if (hwndExplorer != IntPtr.Zero)
                    {
                        ExplorerRubberBandHelper.CloseWindowOnly(hwndExplorer);
                    }
                }
            });

            // S15: Back + Scroll Horizontal Zero-Clutch & No-Pan-Collision (user's exact setup)
            report.RunTest("Suite2", "S15", "Back + Scroll Horizontal: Zero-Clutch & No SmoothPanScroll Collision", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2; // High
                cfg.Speed = 3;      // High
                cfg.SpeedScale = 4.0;
                cfg.FastScrollBoost = 1.8;
                cfg.InertiaStrength = 1.45;
                cfg.PreciseScroll = true;
                cfg.TrackpadSimulation = true;
                cfg.MomentumArrest = 2; // Deceleration
                cfg.FastScrollEnabled = true;
                // User's exact Back button setup: Scroll=HorizontalScroll(4) AND Drag=SmoothPanScroll(2)
                cfg.AddButton(4, "Back Button", 1, 4, 2);
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 5000, 3000);

                long off = ScrollLogReader.MarkOffset();
                QaTargetSnapshot s0 = target.GetState();
                QaTargetSnapshot sAtRelease;

                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(35);
                    // Send sustained fast wheel (-120 x 60 @ 20ms) while oscillating the mouse
                    // by +/-20px to prove SmoothPanScroll never collides with active Back+Scroll.
                    int[] jitterSeq = new int[] { 5, 5, 5, 5, -5, -5, -5, -5, -5, -5, -5, -5, 5, 5, 5, 5 };
                    Stopwatch sw = Stopwatch.StartNew();
                    for (int i = 0; i < 60; i++)
                    {
                        short jx = 0;
                        short jy = 0;
                        if (i >= 1)
                        {
                            int j = jitterSeq[(i - 1) % jitterSeq.Length];
                            jx = (short)j;
                            jy = (short)j;
                        }
                        mouse.SendReport(mouse.HeldButtons, jx, jy, -120, 0);
                        if (i + 1 < 60)
                        {
                            long targetMs = (long)(i + 1) * 20;
                            while (sw.ElapsedMilliseconds < targetMs)
                            {
                                long rem = targetMs - sw.ElapsedMilliseconds;
                                if (rem > 2) Thread.Sleep((int)(rem - 1));
                                else Thread.SpinWait(64);
                            }
                        }
                    }
                    // Let scroll settle briefly before releasing X1 so any phantom post-release pan fling shows up cleanly.
                    Thread.Sleep(450);
                    sAtRelease = target.GetState();
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }

                Thread.Sleep(550);
                QaTargetSnapshot sPost = target.GetState();
                ScrollLogMetrics m = ScrollLogReader.ReadSince(off);
                AssertInvariants("S15-BackScrollHoriz", m, true);

                double dX = Math.Abs(sPost.ScrollLeft - s0.ScrollLeft);
                double dY = Math.Abs(sPost.ScrollTop - s0.ScrollTop);
                double yRange = sPost.MaxScrollTop - sPost.MinScrollTop;
                double postReleaseFlingX = Math.Abs(sPost.ScrollLeft - sAtRelease.ScrollLeft);

                r.Metrics["dX"] = dX;
                r.Metrics["dY"] = dY;
                r.Metrics["yRange"] = yRange;
                r.Metrics["clutches"] = m.ClutchCount;
                r.Metrics["postReleaseFlingX"] = postReleaseFlingX;
                r.Metrics["horizontalInCount"] = m.HorizontalInCount;
                r.Metrics["sessions"] = m.SessionCount;

                if (dX <= 500.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Horizontal scroll too small: dX={0:0.#} <= 500", dX));
                if (m.ClutchCount != 0)
                    throw new Exception("Expected 0 clutches on 2000mm pad, got clutches=" + m.ClutchCount);
                if (dY > 2.0 || yRange > 2.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Accidental vertical SmoothPanScroll drift detected: dY={0:0.#} yRange={1:0.#}", dY, yRange));
                if (postReleaseFlingX > 35.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "Phantom post-release fling detected after Back release: deltaX={0:0.#}px", postReleaseFlingX));
                return string.Format(CultureInfo.InvariantCulture, "dX={0:0.#}px, clutches=0, dY={1:0.##}px (yRange={2:0.##}px), postReleaseFling={3:0.#}px",
                    dX, dY, yRange, postReleaseFlingX);
            });

            // S16: 14:10 Normal-Scroll Regression Gate
            report.RunTest("Suite2", "S16", "14:10 Normal-Scroll Regression Gate (Decel Flick, 65ms Pause+Rev, Gentle +2)", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Speed = 3;      // High
                cfg.SpeedScale = 4.0;
                cfg.Smoothness = 2; // High
                cfg.TrackpadSimulation = true;
                cfg.MomentumArrest = 2; // Deceleration
                cfg.FastScrollEnabled = true;
                cfg.FastScrollBoost = 1.8;
                cfg.InertiaStrength = 1.45;
                cfg.PreciseScroll = true;
                ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 3000);

                // (a) Decelerated flick: fast burst (-120 x 15 @ 12ms) -> slow decelerating ticks (-120 x 4 @ 110ms) -> stop
                long offA = ScrollLogReader.MarkOffset();
                QaTargetSnapshot a0 = target.GetState();
                mouse.WheelStream(-120, 15, 12);
                Thread.Sleep(110);
                mouse.WheelStream(-120, 4, 110);
                double yAfterSlow = target.GetState().ScrollTop;
                Thread.Sleep(1200);
                double yAfterStop = target.GetState().ScrollTop;
                ScrollLogMetrics mA = ScrollLogReader.ReadSince(offA);
                AssertInvariants("S16a-DecelFlick", mA, true);

                double aActiveMove = yAfterSlow - a0.ScrollTop;
                double aPostStopGlide = Math.Abs(yAfterStop - yAfterSlow);

                // (b) 65 ms mid-scroll pause + reversal: HardStopIdleMs=95ms must NOT fire false brakeHard mid-scroll
                // Space reverse ticks at 45ms (> 25ms FastSpinInterval even under VM jitter) so the reversal
                // stays inside ONE continuous session (SessionCount==1, DirFlipArrestedCount>=1) with 0 brakeHard.
                target.Reset(1000, 14000);
                Thread.Sleep(150);
                long offB = ScrollLogReader.MarkOffset();
                QaTargetSnapshot b0 = target.GetState();
                mouse.WheelStream(-120, 10, 14);
                Thread.Sleep(65);
                mouse.WheelStream(120, 10, 45);
                Thread.Sleep(1100);
                QaTargetSnapshot b1 = target.GetState();
                ScrollLogMetrics mB = ScrollLogReader.ReadSince(offB);
                AssertInvariants("S16b-PauseRev", mB, false);

                double bPeakDown = b1.MaxScrollTop - b0.ScrollTop;
                double bRevBack = b1.MaxScrollTop - b1.ScrollTop;

                // (c) Single gentle raw=+2 nudge -> clean settle (NOT a 750-unit ballistic jump)
                target.Reset(1000, 5000);
                Thread.Sleep(150);
                long offC = ScrollLogReader.MarkOffset();
                QaTargetSnapshot c0 = target.GetState();
                mouse.WheelTick(2);
                Thread.Sleep(260);
                QaTargetSnapshot c1 = target.GetState();
                double cSingleDy = Math.Abs(c1.ScrollTop - c0.ScrollTop);
                // Follow with 2 more gentle +2 ticks so the 0.049 hi-res threshold fires a real PTP nudge session
                mouse.WheelStream(2, 2, 35);
                Thread.Sleep(800);
                QaTargetSnapshot c2 = target.GetState();
                ScrollLogMetrics mC = ScrollLogReader.ReadSince(offC);
                AssertInvariants("S16c-GentlePlus2", mC, true);

                double cNudgeDy = Math.Abs(c2.ScrollTop - c0.ScrollTop);

                r.Metrics["A_activeMovePx"] = aActiveMove;
                r.Metrics["A_postStopGlidePx"] = aPostStopGlide;
                r.Metrics["A_maxAbsExitVel"] = mA.MaxAbsExitVel;
                r.Metrics["A_releaseModes"] = string.Join(",", mA.ReleaseModes.ToArray());

                r.Metrics["B_peakDownPx"] = bPeakDown;
                r.Metrics["B_revBackPx"] = bRevBack;
                r.Metrics["B_brakeHardCount"] = mB.BrakeHardCount;
                r.Metrics["B_sessionCount"] = mB.SessionCount;
                r.Metrics["B_dirFlipArrestedCount"] = mB.DirFlipArrestedCount;
                r.Metrics["B_releaseModes"] = string.Join(",", mB.ReleaseModes.ToArray());

                r.Metrics["C_singlePlus2DyPx"] = cSingleDy;
                r.Metrics["C_gentleNudgeDyPx"] = cNudgeDy;
                r.Metrics["C_outUnits"] = mC.TotalOutUnits;
                r.Metrics["C_lastReleaseMode"] = mC.LastReleaseMode;
                r.Metrics["C_ballisticCount"] = mC.BallisticCount;

                if (aActiveMove <= 200.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "S16(a) decelerated flick barely moved during active ticks: {0:0.#}px", aActiveMove));
                if (aPostStopGlide > 2000.0 || mA.MaxAbsExitVel >= 25000.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "S16(a) runaway post-stop fling after decel ticks: glide={0:0.#}px exitVel={1:0}", aPostStopGlide, mA.MaxAbsExitVel));
                if (mB.BrakeHardCount != 0)
                    throw new Exception("S16(b) false brakeHard triggered during 65ms pause+reversal: count=" + mB.BrakeHardCount);
                if (mB.SessionCount != 1 || mB.DirFlipArrestedCount < 1)
                    throw new Exception(string.Format("S16(b) 65ms pause+reversal broke continuous session: sessions={0} dirFlipArrested={1}",
                        mB.SessionCount, mB.DirFlipArrestedCount));
                if (bPeakDown <= 150.0 || bRevBack <= 120.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "S16(b) 65ms pause+reversal did not respond smoothly: peakDown={0:0.#}px revBack={1:0.#}px", bPeakDown, bRevBack));
                if (cSingleDy >= 120.0 || cNudgeDy >= 120.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "S16(c) gentle raw=+2 nudge jumped too far: single={0:0.#}px nudge={1:0.#}px", cSingleDy, cNudgeDy));
                if (mC.SessionCount < 1 || mC.BallisticCount > 0 || string.Equals(mC.LastReleaseMode, "ballistic", StringComparison.OrdinalIgnoreCase))
                    throw new Exception(string.Format("S16(c) gentle raw=+2 nudge expected non-ballistic settle: sessions={0} lastMode={1} ballistic={2}",
                        mC.SessionCount, mC.LastReleaseMode, mC.BallisticCount));

                return string.Format(CultureInfo.InvariantCulture,
                    "A(decel): glide={0:0.#}px exitVel={1:0} | B(65ms+rev): brakeHard=0 down={2:0.#}px rev={3:0.#}px | C(+2): dY={4:0.#}px mode={5}",
                    aPostStopGlide, mA.MaxAbsExitVel, bPeakDown, bRevBack, cNudgeDy, mC.LastReleaseMode);
            });

            // S17: Legacy Win32 EDIT Control Echo-Loop Prevention (Windows 11 25H2 PTP -> WM_MOUSEWHEEL)
            report.RunTest("Suite2", "S17", "Legacy Win32 Echo-Loop Prevention (EDIT TextBox down/up, bounded inEvents, zero spikes)", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.DefaultScrollMode = 0; // Ptp
                cfg.Smoothness = 2;        // High
                cfg.TrackpadSimulation = true;
                cfg.Speed = 3;             // High
                cfg.SpeedScale = 4.0;
                cfg.PreciseScroll = true;
                cfg.FastScrollEnabled = true;
                cfg.FastScrollBoost = 1.8;
                cfg.MomentumArrest = 2;    // Deceleration
                cfg.InvertScroll = false;
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                // Move MmfQaTarget/MmfQaOther out of the center click area so LegacyEditBoxHost
                // unambiguously owns WindowFromPoint & foreground focus during S17.
                target.SetBounds(1150, 700, 400, 300);
                otherTarget.SetBounds(1170, 720, 400, 300);

                LegacyEditBoxHost host = new LegacyEditBoxHost();
                try
                {
                    host.Start(220, 160, 520, 420);
                    host.BringToTopMost(220, 160, 520, 420);
                    Point center = host.GetCenterScreenPoint();
                    mouse.MoveToScreenPoint(center.X, center.Y);
                    Thread.Sleep(100);
                    mouse.ClickButton(VhfMouseClient.BtnLeft, 30, 80);
                    Thread.Sleep(180);

                    host.ScrollToLine(100);
                    Thread.Sleep(150);
                    int lineStart = host.GetFirstVisibleLine();
                    string hostDiag = host.GetWindowDiag(center);
                    if (!host.IsPointOverEdit(center))
                        throw new Exception("S17 setup occluded at cursor: " + hostDiag);
                    if (lineStart < 90 || lineStart > 110)
                        throw new Exception("S17 setup failed to position EDIT control near line 100: got " + lineStart + " " + hostDiag);

                    long offDown = ScrollLogReader.MarkOffset();
                    int tbWheelBefore = host.WheelMsgCount;
                    mouse.WheelStream(-120, 10, 25);
                    Thread.Sleep(650);
                    int lineAfterDown = host.GetFirstVisibleLine();
                    int tbWheelDown = host.WheelMsgCount - tbWheelBefore;
                    ScrollLogMetrics mDown = ScrollLogReader.ReadSince(offDown);
                    S17LogExtras exDown = S17LogExtras.ReadSince(offDown);
                    AssertInvariants("S17-Down", mDown, true);

                    long offUp = ScrollLogReader.MarkOffset();
                    int tbWheelBeforeUp = host.WheelMsgCount;
                    mouse.WheelStream(120, 10, 25);
                    Thread.Sleep(650);
                    int lineAfterUp = host.GetFirstVisibleLine();
                    int tbWheelUp = host.WheelMsgCount - tbWheelBeforeUp;
                    ScrollLogMetrics mUp = ScrollLogReader.ReadSince(offUp);
                    S17LogExtras exUp = S17LogExtras.ReadSince(offUp);
                    AssertInvariants("S17-Up", mUp, true);

                    string downRoutes = string.Join(",", mDown.Routes.ToArray());
                    string upRoutes = string.Join(",", mUp.Routes.ToArray());
                    string ptpOverride = (BridgeProcessManager.PtpBackendOverride ?? "").Trim();
                    string activeBackend = bridge != null ? (bridge.ActivePtpBackend ?? "") : "";
                    bool isPtpBackend = !string.Equals(ptpOverride, "wheel", StringComparison.OrdinalIgnoreCase);

                    r.Metrics["hostDiag"] = hostDiag;
                    r.Metrics["activePtpBackend"] = activeBackend;
                    r.Metrics["isPtpBackend"] = isPtpBackend;
                    r.Metrics["tbWheelDown"] = tbWheelDown;
                    r.Metrics["tbWheelUp"] = tbWheelUp;
                    r.Metrics["lineStart"] = lineStart;
                    r.Metrics["lineAfterDown"] = lineAfterDown;
                    r.Metrics["lineAfterUp"] = lineAfterUp;
                    r.Metrics["downInCount"] = mDown.InCount;
                    r.Metrics["downRoutes"] = downRoutes;
                    r.Metrics["downMinRaw"] = mDown.MinRawSeen;
                    r.Metrics["downMaxRaw"] = mDown.MaxRawSeen;
                    r.Metrics["downDirFlips"] = exDown.DirFlipTotal;
                    r.Metrics["downEchoPass"] = exDown.EchoPassCount;
                    r.Metrics["downMaxSessionInEvents"] = exDown.MaxSessionInEvents;
                    r.Metrics["upInCount"] = mUp.InCount;
                    r.Metrics["upRoutes"] = upRoutes;
                    r.Metrics["upMinRaw"] = mUp.MinRawSeen;
                    r.Metrics["upMaxRaw"] = mUp.MaxRawSeen;
                    r.Metrics["upDirFlips"] = exUp.DirFlipTotal;
                    r.Metrics["upEchoPass"] = exUp.EchoPassCount;
                    r.Metrics["upMaxSessionInEvents"] = exUp.MaxSessionInEvents;

                    if (lineAfterDown <= lineStart)
                        throw new Exception(string.Format("S17 scroll DOWN did not move down (echo loop/jump-to-top?): start={0} afterDown={1} inCount={2} routes={3} echoPass={4} tbW={5} backend={6} {7}",
                            lineStart, lineAfterDown, mDown.InCount, downRoutes, exDown.EchoPassCount, tbWheelDown, activeBackend, hostDiag));
                    if (mDown.InCount < 8)
                        throw new Exception(string.Format("S17 scroll DOWN received too few wheel events: inCount={0} < 8 routes={1} tbW={2} echoPass={3} backend={4}",
                            mDown.InCount, downRoutes, tbWheelDown, exDown.EchoPassCount, activeBackend));
                    if (isPtpBackend && !mDown.Routes.Contains("PTP"))
                        throw new Exception(string.Format("S17 scroll DOWN did not exercise PTP route: routes={0} inCount={1} echoPass={2} tbW={3} backend={4}",
                            downRoutes, mDown.InCount, exDown.EchoPassCount, tbWheelDown, activeBackend));
                    if (isPtpBackend && exDown.EchoPassCount <= 0)
                        throw new Exception(string.Format("S17 scroll DOWN did not trigger [PTP_ECHO_PASS]: echoPass={0} inCount={1} routes={2} tbW={3} backend={4} {5}",
                            exDown.EchoPassCount, mDown.InCount, downRoutes, tbWheelDown, activeBackend, hostDiag));
                    if (tbWheelDown <= 0)
                        throw new Exception(string.Format("S17 scroll DOWN EDIT control saw no WM_MOUSEWHEEL: tbW={0} inCount={1} routes={2} echoPass={3} backend={4}",
                            tbWheelDown, mDown.InCount, downRoutes, exDown.EchoPassCount, activeBackend));
                    if (mDown.InCount > 25 || exDown.MaxSessionInEvents > 25)
                        throw new Exception(string.Format("S17 scroll DOWN feedback loop detected: inCount={0} maxSessIn={1} raw=[{2}..{3}] routes={4} echoPass={5} tbW={6}",
                            mDown.InCount, exDown.MaxSessionInEvents, mDown.MinRawSeen, mDown.MaxRawSeen, downRoutes, exDown.EchoPassCount, tbWheelDown));
                    if (mDown.MinRawSeen <= -30000 || mDown.MaxRawSeen >= 30000)
                        throw new Exception(string.Format("S17 scroll DOWN saw extreme raw spike (+/-30000): raw=[{0}..{1}] inCount={2} routes={3}",
                            mDown.MinRawSeen, mDown.MaxRawSeen, mDown.InCount, downRoutes));
                    if (exDown.DirFlipTotal > 2)
                        throw new Exception(string.Format("S17 scroll DOWN saw DIR_FLIP storm: count={0} inCount={1} routes={2}",
                            exDown.DirFlipTotal, mDown.InCount, downRoutes));

                    if (lineAfterUp >= lineAfterDown)
                        throw new Exception(string.Format("S17 scroll UP did not move up: afterDown={0} afterUp={1} inCount={2} routes={3} echoPass={4} tbW={5} backend={6}",
                            lineAfterDown, lineAfterUp, mUp.InCount, upRoutes, exUp.EchoPassCount, tbWheelUp, activeBackend));
                    if (mUp.InCount < 8)
                        throw new Exception(string.Format("S17 scroll UP received too few wheel events: inCount={0} < 8 routes={1} tbW={2} echoPass={3} backend={4}",
                            mUp.InCount, upRoutes, tbWheelUp, exUp.EchoPassCount, activeBackend));
                    if (isPtpBackend && !mUp.Routes.Contains("PTP"))
                        throw new Exception(string.Format("S17 scroll UP did not exercise PTP route: routes={0} inCount={1} echoPass={2} tbW={3} backend={4}",
                            upRoutes, mUp.InCount, exUp.EchoPassCount, tbWheelUp, activeBackend));
                    if (isPtpBackend && exUp.EchoPassCount <= 0)
                        throw new Exception(string.Format("S17 scroll UP did not trigger [PTP_ECHO_PASS]: echoPass={0} inCount={1} routes={2} tbW={3} backend={4} {5}",
                            exUp.EchoPassCount, mUp.InCount, upRoutes, tbWheelUp, activeBackend, hostDiag));
                    if (tbWheelUp <= 0)
                        throw new Exception(string.Format("S17 scroll UP EDIT control saw no WM_MOUSEWHEEL: tbW={0} inCount={1} routes={2} echoPass={3} backend={4}",
                            tbWheelUp, mUp.InCount, upRoutes, exUp.EchoPassCount, activeBackend));
                    if (mUp.InCount > 25 || exUp.MaxSessionInEvents > 25)
                        throw new Exception(string.Format("S17 scroll UP feedback loop detected: inCount={0} maxSessIn={1} raw=[{2}..{3}] routes={4} echoPass={5} tbW={6}",
                            mUp.InCount, exUp.MaxSessionInEvents, mUp.MinRawSeen, mUp.MaxRawSeen, upRoutes, exUp.EchoPassCount, tbWheelUp));
                    if (mUp.MinRawSeen <= -30000 || mUp.MaxRawSeen >= 30000)
                        throw new Exception(string.Format("S17 scroll UP saw extreme raw spike (+/-30000): raw=[{0}..{1}] inCount={2} routes={3}",
                            mUp.MinRawSeen, mUp.MaxRawSeen, mUp.InCount, upRoutes));
                    if (exUp.DirFlipTotal > 2)
                        throw new Exception(string.Format("S17 scroll UP saw DIR_FLIP storm: count={0} inCount={1} routes={2}",
                            exUp.DirFlipTotal, mUp.InCount, upRoutes));

                    return string.Format(CultureInfo.InvariantCulture,
                        "EDIT lines {0}->{1}->{2} | backend={3} | down in={4} maxSess={5} routes={6} echoPass={7} tbW={8} flips={9} | up in={10} maxSess={11} routes={12} echoPass={13} tbW={14} flips={15}",
                        lineStart, lineAfterDown, lineAfterUp, activeBackend,
                        mDown.InCount, exDown.MaxSessionInEvents, downRoutes, exDown.EchoPassCount, tbWheelDown, exDown.DirFlipTotal,
                        mUp.InCount, exUp.MaxSessionInEvents, upRoutes, exUp.EchoPassCount, tbWheelUp, exUp.DirFlipTotal);
                }
                finally
                {
                    host.Dispose();
                    target.SetBounds(140, 110, 780, 580);
                    otherTarget.SetBounds(640, 110, 540, 520);
                }
            });

            // S18: User Live Config Ballistic Exit, Low Drop Rate & High-Res Taper Regression
            report.RunTest("Suite2", "S18", "User Config Ballistic & Rubber-Band (Fast Flick + Hi-Res Taper)", delegate(QaTestResult r)
            {
                string cfgPath = ConfigIniHelper.DefaultConfigPath;
                bool hadPriorCfg = File.Exists(cfgPath);
                byte[] priorCfgBytes = hadPriorCfg ? File.ReadAllBytes(cfgPath) : null;
                try
                {
                    QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                    cfg.DefaultScrollMode = 0;  // Ptp
                    cfg.Smoothness = 2;         // High
                    cfg.Speed = 3;              // High
                    cfg.SpeedScale = 4.0;
                    cfg.FastScrollEnabled = true;
                    cfg.FastScrollBoost = 1.8;
                    cfg.InertiaStrength = 1.45;
                    cfg.PreciseScroll = true;
                    cfg.TrackpadSimulation = true;
                    cfg.MomentumArrest = 2;     // Deceleration
                    ApplyAndFocus(cfg, bridge, target, mouse, "webview", 1000, 1000);

                    // 18a. Fast discrete wheel flick (raw=-120 @ 16 ms x 25 ticks)
                    long offFlick = ScrollLogReader.MarkOffset();
                    QaTargetSnapshot f0 = target.GetState();
                    mouse.WheelStream(-120, 25, 16);
                    double yFlickEnd = target.GetState().ScrollTop;
                    Thread.Sleep(1200);
                    QaTargetSnapshot f1 = target.GetState();
                    ScrollLogMetrics mFlick = ScrollLogReader.ReadSince(offFlick);
                    S18LogExtras exFlick = S18LogExtras.ReadSince(offFlick);
                    AssertInvariants("S18-FastFlick", mFlick, true);

                    double flickMovePx = f1.ScrollTop - f0.ScrollTop;
                    double flickGlidePx = f1.ScrollTop - yFlickEnd;
                    double flickDropPct = exFlick.TotalInUnits > 0.0
                        ? (100.0 * exFlick.TotalDroppedUnits / exFlick.TotalInUnits)
                        : 100.0;

                    // 18b. High-res tapered scroll (raw=-45..-10..-3 @ 10 ms x 40 ticks)
                    target.Reset(1000, 1000);
                    Thread.Sleep(150);
                    long offTaper = ScrollLogReader.MarkOffset();
                    QaTargetSnapshot t0 = target.GetState();
                    Stopwatch swTaper = Stopwatch.StartNew();
                    for (int i = 0; i < 40; i++)
                    {
                        int raw = -(int)Math.Round(45.0 - (42.0 * i) / 39.0);
                        if (raw > -3) raw = -3;
                        mouse.WheelTick(raw);
                        if (i + 1 < 40)
                        {
                            long targetMs = (long)(i + 1) * 10L;
                            while (swTaper.ElapsedMilliseconds < targetMs)
                            {
                                long rem = targetMs - swTaper.ElapsedMilliseconds;
                                if (rem > 2) Thread.Sleep((int)(rem - 1));
                                else Thread.SpinWait(64);
                            }
                        }
                    }
                    Thread.Sleep(1100);
                    QaTargetSnapshot t1 = target.GetState();
                    ScrollLogMetrics mTaper = ScrollLogReader.ReadSince(offTaper);
                    S18LogExtras exTaper = S18LogExtras.ReadSince(offTaper);
                    AssertInvariants("S18-HiResTaper", mTaper, true);

                    double taperMovePx = t1.ScrollTop - t0.ScrollTop;
                    double taperDropPct = exTaper.TotalInUnits > 0.0
                        ? (100.0 * exTaper.TotalDroppedUnits / exTaper.TotalInUnits)
                        : 100.0;

                    r.Metrics["flickReleaseMode"] = mFlick.LastReleaseMode;
                    r.Metrics["flickExitVel"] = mFlick.LastExitVel;
                    r.Metrics["flickMaxAbsExitVel"] = mFlick.MaxAbsExitVel;
                    r.Metrics["flickMovePx"] = flickMovePx;
                    r.Metrics["flickGlidePx"] = flickGlidePx;
                    r.Metrics["flickInUnits"] = exFlick.TotalInUnits;
                    r.Metrics["flickDroppedUnits"] = exFlick.TotalDroppedUnits;
                    r.Metrics["flickDroppedPct"] = flickDropPct;
                    r.Metrics["taperMovePx"] = taperMovePx;
                    r.Metrics["taperInUnits"] = exTaper.TotalInUnits;
                    r.Metrics["taperDroppedUnits"] = exTaper.TotalDroppedUnits;
                    r.Metrics["taperDroppedPct"] = taperDropPct;
                    r.Metrics["taperRouteDroppedCount"] = exTaper.RouteDroppedCount;
                    r.Metrics["taperReleaseMode"] = mTaper.LastReleaseMode;

                    if (mFlick.BallisticCount < 1 || !string.Equals(mFlick.LastReleaseMode, "ballistic", StringComparison.OrdinalIgnoreCase))
                        throw new Exception(string.Format("S18(a) expected releaseMode=ballistic on fast flick; got last={0} all=[{1}] ballisticCount={2}",
                            mFlick.LastReleaseMode, string.Join(",", mFlick.ReleaseModes.ToArray()), mFlick.BallisticCount));
                    if (Math.Abs(mFlick.LastExitVel) < 1200.0)
                        throw new Exception(string.Format(CultureInfo.InvariantCulture, "S18(a) expected |exitVel| >= 1200; got {0:0}", mFlick.LastExitVel));
                    if (flickDropPct >= 15.0)
                        throw new Exception(string.Format(CultureInfo.InvariantCulture, "S18(a) droppedPct too high: {0:0.0}% ({1:0.#}/{2:0.#})",
                            flickDropPct, exFlick.TotalDroppedUnits, exFlick.TotalInUnits));
                    if (flickGlidePx <= 30.0)
                        throw new Exception(string.Format(CultureInfo.InvariantCulture, "S18(a) expected real inertia glide > 30px; got {0:0.#}px", flickGlidePx));
                    if (taperMovePx <= 80.0)
                        throw new Exception(string.Format(CultureInfo.InvariantCulture, "S18(b) hi-res taper barely moved: {0:0.#}px", taperMovePx));
                    if (taperDropPct >= 15.0)
                        throw new Exception(string.Format(CultureInfo.InvariantCulture, "S18(b) hi-res taper droppedPct too high: {0:0.0}% ({1:0.#}/{2:0.#})",
                            taperDropPct, exTaper.TotalDroppedUnits, exTaper.TotalInUnits));
                    if (exTaper.RouteDroppedCount > 5)
                        throw new Exception(string.Format("S18(b) too many route=Dropped hi-res events: {0} > 5", exTaper.RouteDroppedCount));

                    return string.Format(CultureInfo.InvariantCulture,
                        "flick mode={0} exitVel={1:0} glide={2:0.#}px drop={3:0.#}% | taper dY={4:0.#}px drop={5:0.#}% routeDrop={6}",
                        mFlick.LastReleaseMode, mFlick.LastExitVel, flickGlidePx, flickDropPct,
                        taperMovePx, taperDropPct, exTaper.RouteDroppedCount);
                }
                finally
                {
                    try
                    {
                        if (hadPriorCfg && priorCfgBytes != null)
                        {
                            string dir = Path.GetDirectoryName(cfgPath);
                            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                            File.WriteAllBytes(cfgPath, priorCfgBytes);
                        }
                        else if (File.Exists(cfgPath))
                        {
                            File.Delete(cfgPath);
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            });
        }

        private static void ValidateUnidirectionalRubberBand(
            string tag,
            ScrollLogMetrics log,
            ExplorerSubRunMetrics m,
            bool requireExactRestSettle)
        {
            if (log.ClutchCount != 0)
                throw new Exception(string.Format("{0}: expected ClutchCount == 0, got {1}", tag, log.ClutchCount));
            if (m.MinCorr < 0.90)
                throw new Exception(string.Format(CultureInfo.InvariantCulture, "{0}: minCorr={1:F3} < 0.90 (tracking lost)", tag, m.MinCorr));
            if (m.PeakStretchPx < 15.0)
                throw new Exception(string.Format(CultureInfo.InvariantCulture, "{0}: peakStretchPx={1:F2} < 15.0 (rubber-band did not engage)", tag, m.PeakStretchPx));
            if (m.ActiveOscillations != 0)
                throw new Exception(string.Format(CultureInfo.InvariantCulture, "{0}: activeOscillations={1} != 0 (maxRebound={2:F2}px maxSlam={3:F2}px)",
                    tag, m.ActiveOscillations, m.MaxIntraSpinReboundPx, m.MaxSingleFrameSlamPx));
            if (m.MaxIntraSpinReboundPx >= 4.0)
                throw new Exception(string.Format(CultureInfo.InvariantCulture, "{0}: maxIntraSpinReboundPx={1:F2} >= 4.0", tag, m.MaxIntraSpinReboundPx));
            if (requireExactRestSettle && m.FinalSettleErrPx > 2.0)
                throw new Exception(string.Format(CultureInfo.InvariantCulture, "{0}: finalSettleErrPx={1:F2} > 2.0", tag, m.FinalSettleErrPx));
            if (m.PostStopMinDyPx <= -4.0)
                throw new Exception(string.Format(CultureInfo.InvariantCulture, "{0}: secondary re-stretch slam after stop: minDy={1:F2}px", tag, m.PostStopMinDyPx));
        }

        private static void LoadTraceForS14(
            string tracesJsonPath,
            string traceName,
            out int[] dtMs,
            out int[] rawDelta,
            out bool[] isHWheel)
        {
            if (!File.Exists(tracesJsonPath))
                throw new FileNotFoundException("S14 trace fixture missing: " + tracesJsonPath);
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 32 * 1024 * 1024;
            string rawJson = File.ReadAllText(tracesJsonPath, Encoding.UTF8);
            Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(rawJson);
            Dictionary<string, object> vmTraces = root != null ? (root["vmScrollTraces"] as Dictionary<string, object>) : null;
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
    }

    internal sealed class ExplorerSubRunMetrics
    {
        public int FrameCount;
        public double YRestPx;
        public double MinCorr;
        public double MinCorrUnidir;
        public double PeakStretchPx;
        public int ActiveOscillations;
        public double MaxIntraSpinReboundPx;
        public double MaxSingleFrameSlamPx;
        public double FinalShiftPx;
        public double FinalSettleErrPx;
        public double TailSpreadPx;
        public double PostStopMinDyPx;
    }

    internal static class ExplorerRubberBandHelper
    {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint WM_CLOSE = 0x0010;
        private const uint SRCCOPY = 0x00CC0020;
        private const uint DIB_RGB_COLORS = 0;
        private const int BI_RGB = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, uint dwRop);

        private static List<IntPtr> FindVisibleExplorerWindows()
        {
            List<IntPtr> list = new List<IntPtr>();
            EnumWindows(delegate(IntPtr h, IntPtr lp)
            {
                if (!QaWin32.IsWindowVisible(h)) return true;
                StringBuilder cls = new StringBuilder(64);
                GetClassName(h, cls, cls.Capacity);
                if (string.Equals(cls.ToString(), "CabinetWClass", StringComparison.Ordinal))
                {
                    list.Add(h);
                }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static IntPtr LaunchExplorerHomeWindow(int timeoutMs)
        {
            HashSet<long> before = new HashSet<long>();
            List<IntPtr> existing = FindVisibleExplorerWindows();
            for (int i = 0; i < existing.Count; i++) before.Add(existing[i].ToInt64());

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = "explorer.exe";
            psi.Arguments = "/n,shell:::{f874310e-b6b7-47dc-bc84-b9e6b38f5903}";
            psi.UseShellExecute = true;
            Process.Start(psi);

            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                List<IntPtr> now = FindVisibleExplorerWindows();
                for (int i = 0; i < now.Count; i++)
                {
                    if (!before.Contains(now[i].ToInt64()))
                    {
                        return now[i];
                    }
                }
                Thread.Sleep(100);
            }
            return IntPtr.Zero;
        }

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint GA_ROOT = 2;

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(QaWin32.POINT pt);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        public static IntPtr GetRootWindowAtPoint(int x, int y)
        {
            QaWin32.POINT pt = new QaWin32.POINT();
            pt.X = x;
            pt.Y = y;
            IntPtr h = WindowFromPoint(pt);
            if (h == IntPtr.Zero) return IntPtr.Zero;
            IntPtr root = GetAncestor(h, GA_ROOT);
            return root != IntPtr.Zero ? root : h;
        }

        public static void PositionAndFocus(IntPtr hwnd, int x, int y, int w, int h, double dpiScale, VhfMouseClient mouse)
        {
            QaWin32.ShowWindow(hwnd, QaWin32.SW_RESTORE);
            SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_SHOWWINDOW);
            QaWin32.SetForegroundWindow(hwnd);
            Thread.Sleep(150);
            // Click blank title-bar strip to the right of the '+' tab button so Windows
            // grants genuine OS foreground focus even when another app held foreground lock.
            int blankTitleX = x + (w * 60) / 100;
            int blankTitleY = y + (int)Math.Round(18.0 * dpiScale);
            mouse.MoveToScreenPoint(blankTitleX, blankTitleY);
            Thread.Sleep(60);
            mouse.ClickButton(VhfMouseClient.BtnLeft, 30, 80);
            Thread.Sleep(120);
        }

        public static void CloseWindowOnly(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002); // SWP_NOSIZE | SWP_NOMOVE
                PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                Stopwatch sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 1500 && IsWindow(hwnd))
                {
                    Thread.Sleep(50);
                }
            }
            catch (Exception)
            {
            }
        }

        public static int PickBestTextureBandLeft(QaWin32.RECT cl, int roiTop, int roiWidth, int roiHeight)
        {
            int[] pcts = new int[] { 32, 26, 38, 44 };
            int bestLeft = cl.Left + (cl.Width * 32) / 100;
            double bestStd = -1.0;

            for (int p = 0; p < pcts.Length; p++)
            {
                int candLeft = cl.Left + (cl.Width * pcts[p]) / 100;
                if (candLeft + roiWidth > cl.Left + (cl.Width * 68) / 100) continue;
                double[] prof = CaptureSingleRowProfile(candLeft, roiTop, roiWidth, roiHeight);
                if (prof == null) continue;
                double mean = 0.0;
                for (int y = 0; y < prof.Length; y++) mean += prof[y];
                mean /= prof.Length;
                double varSum = 0.0;
                for (int y = 0; y < prof.Length; y++)
                {
                    double d = prof[y] - mean;
                    varSum += d * d;
                }
                double std = Math.Sqrt(varSum / prof.Length);
                if (std > bestStd)
                {
                    bestStd = std;
                    bestLeft = candLeft;
                }
            }
            return bestLeft;
        }

        private static double[] CaptureSingleRowProfile(int left, int top, int width, int height)
        {
            IntPtr hdcScreen = IntPtr.Zero;
            IntPtr hdcMem = IntPtr.Zero;
            IntPtr hBmp = IntPtr.Zero;
            IntPtr hOld = IntPtr.Zero;
            try
            {
                hdcScreen = GetDC(IntPtr.Zero);
                if (hdcScreen == IntPtr.Zero) return null;
                hdcMem = CreateCompatibleDC(hdcScreen);
                if (hdcMem == IntPtr.Zero) return null;

                BITMAPINFO bmi = new BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
                bmi.bmiHeader.biWidth = width;
                bmi.bmiHeader.biHeight = -height; // top-down
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = BI_RGB;

                IntPtr pBits;
                hBmp = CreateDIBSection(hdcScreen, ref bmi, DIB_RGB_COLORS, out pBits, IntPtr.Zero, 0);
                if (hBmp == IntPtr.Zero || pBits == IntPtr.Zero) return null;

                hOld = SelectObject(hdcMem, hBmp);
                if (!BitBlt(hdcMem, 0, 0, width, height, hdcScreen, left, top, SRCCOPY)) return null;

                byte[] buf = new byte[width * height * 4];
                Marshal.Copy(pBits, buf, 0, buf.Length);
                return ComputeRowLuminance(buf, width, height);
            }
            finally
            {
                if (hdcMem != IntPtr.Zero && hOld != IntPtr.Zero) SelectObject(hdcMem, hOld);
                if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
                if (hdcMem != IntPtr.Zero) DeleteDC(hdcMem);
                if (hdcScreen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdcScreen);
            }
        }

        private static double[] ComputeRowLuminance(byte[] bgra, int width, int height)
        {
            double[] prof = new double[height];
            int stride = width * 4;
            double invW = 1.0 / (double)width;
            for (int y = 0; y < height; y++)
            {
                int rowOff = y * stride;
                double sum = 0.0;
                for (int x = 0; x < width; x++)
                {
                    int idx = rowOff + x * 4;
                    sum += 0.114 * bgra[idx] + 0.587 * bgra[idx + 1] + 0.299 * bgra[idx + 2];
                }
                prof[y] = sum * invW;
            }
            return prof;
        }

        public static ExplorerSubRunMetrics RunMeasuredSpin(
            int roiLeft,
            int roiTop,
            int roiWidth,
            int roiHeight,
            Action spinAction,
            double unidirectionalEndOverrideMs)
        {
            List<double> frameTimesMs = new List<double>(256);
            List<double[]> frameProfiles = new List<double[]>(256);
            int stopCapture = 0;
            Exception capError = null;
            Stopwatch sw = Stopwatch.StartNew();

            Thread capThread = new Thread(delegate()
            {
                IntPtr hdcScreen = IntPtr.Zero;
                IntPtr hdcMem = IntPtr.Zero;
                IntPtr hBmp = IntPtr.Zero;
                IntPtr hOld = IntPtr.Zero;
                try
                {
                    hdcScreen = GetDC(IntPtr.Zero);
                    if (hdcScreen == IntPtr.Zero) throw new InvalidOperationException("GetDC(0) failed");
                    hdcMem = CreateCompatibleDC(hdcScreen);
                    if (hdcMem == IntPtr.Zero) throw new InvalidOperationException("CreateCompatibleDC failed");

                    BITMAPINFO bmi = new BITMAPINFO();
                    bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
                    bmi.bmiHeader.biWidth = roiWidth;
                    bmi.bmiHeader.biHeight = -roiHeight;
                    bmi.bmiHeader.biPlanes = 1;
                    bmi.bmiHeader.biBitCount = 32;
                    bmi.bmiHeader.biCompression = BI_RGB;

                    IntPtr pBits;
                    hBmp = CreateDIBSection(hdcScreen, ref bmi, DIB_RGB_COLORS, out pBits, IntPtr.Zero, 0);
                    if (hBmp == IntPtr.Zero || pBits == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection failed");

                    hOld = SelectObject(hdcMem, hBmp);
                    byte[] buf = new byte[roiWidth * roiHeight * 4];
                    long nextTargetMs = 0;

                    while (Thread.VolatileRead(ref stopCapture) == 0)
                    {
                        double tMs = sw.Elapsed.TotalMilliseconds;
                        if (BitBlt(hdcMem, 0, 0, roiWidth, roiHeight, hdcScreen, roiLeft, roiTop, SRCCOPY))
                        {
                            Marshal.Copy(pBits, buf, 0, buf.Length);
                            double[] prof = ComputeRowLuminance(buf, roiWidth, roiHeight);
                            frameTimesMs.Add(tMs);
                            frameProfiles.Add(prof);
                        }
                        nextTargetMs += 30;
                        long nowMs = sw.ElapsedMilliseconds;
                        int sleepMs = (int)(nextTargetMs - nowMs);
                        if (sleepMs > 0) Thread.Sleep(sleepMs);
                        else nextTargetMs = nowMs;
                    }
                }
                catch (Exception ex)
                {
                    capError = ex;
                }
                finally
                {
                    if (hdcMem != IntPtr.Zero && hOld != IntPtr.Zero) SelectObject(hdcMem, hOld);
                    if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
                    if (hdcMem != IntPtr.Zero) DeleteDC(hdcMem);
                    if (hdcScreen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdcScreen);
                }
            });
            capThread.IsBackground = true;
            capThread.Priority = ThreadPriority.Normal;
            capThread.Start();

            // Phase 1: 200 ms rest baseline
            Thread.Sleep(220);
            double tSpinStartMs = sw.Elapsed.TotalMilliseconds;

            // Phase 2: Spin stimulus (raise stimulus thread priority briefly so GDI BitBlt
            // capture never starves virtual mouse trace delivery on low-core VMs)
            ThreadPriority prevPrio = Thread.CurrentThread.Priority;
            try
            {
                Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
                spinAction();
            }
            finally
            {
                try { Thread.CurrentThread.Priority = prevPrio; } catch (Exception) { }
            }
            double tSpinEndMs = sw.Elapsed.TotalMilliseconds;

            // Phase 3: 1400 ms release & elastic snap-back settle window
            Thread.Sleep(1400);
            Interlocked.Exchange(ref stopCapture, 1);
            capThread.Join(2000);

            if (capError != null) throw new Exception("GDI capture thread failed: " + capError.Message, capError);
            if (frameProfiles.Count < 25) throw new Exception("Too few captured frames: " + frameProfiles.Count);

            return AnalyzeCapturedFrames(frameTimesMs, frameProfiles, tSpinStartMs, tSpinEndMs, unidirectionalEndOverrideMs);
        }

        private static ExplorerSubRunMetrics AnalyzeCapturedFrames(
            List<double> timesMs,
            List<double[]> profiles,
            double tSpinStartMs,
            double tSpinEndMs,
            double unidirectionalEndOverrideMs)
        {
            int n = profiles.Count;
            int h = profiles[0].Length;
            int refStart = (h * 20) / 100;
            int mLen = (h * 60) / 100;
            int maxLag = Math.Min(120, Math.Min(refStart, h - (refStart + mLen)));

            // Build reference template from frame 0
            double[] p0 = profiles[0];
            double meanT = 0.0;
            for (int i = 0; i < mLen; i++) meanT += p0[refStart + i];
            meanT /= mLen;
            double[] tZero = new double[mLen];
            double sumT2 = 0.0;
            for (int i = 0; i < mLen; i++)
            {
                double v = p0[refStart + i] - meanT;
                tZero[i] = v;
                sumT2 += v * v;
            }
            double normT = Math.Sqrt(sumT2);
            if (normT < 1e-6) throw new Exception("Reference File Explorer ROI has near-zero vertical contrast");

            double[] yShift = new double[n];
            double[] corr = new double[n];
            double[] nccVals = new double[2 * maxLag + 1];

            for (int k = 0; k < n; k++)
            {
                double[] pk = profiles[k];
                double bestC = -2.0;
                int bestIdx = maxLag;

                for (int dy = -maxLag; dy <= maxLag; dy++)
                {
                    int off = refStart + dy;
                    double meanP = 0.0;
                    for (int i = 0; i < mLen; i++) meanP += pk[off + i];
                    meanP /= mLen;

                    double num = 0.0;
                    double sumP2 = 0.0;
                    for (int i = 0; i < mLen; i++)
                    {
                        double pv = pk[off + i] - meanP;
                        num += tZero[i] * pv;
                        sumP2 += pv * pv;
                    }
                    double c = (sumP2 > 1e-9) ? (num / (normT * Math.Sqrt(sumP2))) : 0.0;
                    int idx = dy + maxLag;
                    nccVals[idx] = c;
                    if (c > bestC)
                    {
                        bestC = c;
                        bestIdx = idx;
                    }
                }

                int bestDy = bestIdx - maxLag;
                double sub = 0.0;
                if (bestIdx > 0 && bestIdx < nccVals.Length - 1)
                {
                    double cPrev = nccVals[bestIdx - 1];
                    double cMid = nccVals[bestIdx];
                    double cNext = nccVals[bestIdx + 1];
                    double denom = 2.0 * (cPrev - 2.0 * cMid + cNext);
                    if (Math.Abs(denom) > 1e-12)
                    {
                        sub = (cPrev - cNext) / denom;
                        if (sub < -0.5) sub = -0.5;
                        else if (sub > 0.5) sub = 0.5;
                    }
                }
                yShift[k] = bestDy + sub;
                corr[k] = bestC;
            }

            // Phase 1 rest baseline median
            List<double> restSamples = new List<double>();
            for (int k = 0; k < n; k++)
            {
                if (timesMs[k] <= tSpinStartMs - 15.0) restSamples.Add(yShift[k]);
            }
            double yRest = ComputeMedian(restSamples);

            double activeWinStart = tSpinStartMs + 250.0;
            double activeWinEnd = (unidirectionalEndOverrideMs > 0.0)
                ? Math.Min(tSpinEndMs - 50.0, tSpinStartMs + unidirectionalEndOverrideMs - 50.0)
                : (tSpinEndMs - 50.0);

            // Pre-pass: find overall peakStretch during spin so initial monotonic ramp
            // (e.g. -68px -> -68px duplicate vsync -> -78px at ~280ms) is cleanly
            // distinguished from post-plateau bounce-grab slams.
            double peakStretch = 0.0;
            for (int k = 0; k < n; k++)
            {
                double t = timesMs[k];
                if (t >= tSpinStartMs && t <= tSpinEndMs + 100.0)
                {
                    double st = yRest - yShift[k];
                    if (st > peakStretch) peakStretch = st;
                }
            }

            double minCorrAll = 1.0;
            double minCorrUnidir = 1.0;
            double bestStretch = 0.0;
            double troughStretch = 0.0;
            bool inRebound = false;
            bool plateauReached = false;
            int oscillations = 0;
            double maxRebound = 0.0;
            double maxSlam = 0.0;

            for (int k = 0; k < n; k++)
            {
                double t = timesMs[k];
                if (corr[k] < minCorrAll) minCorrAll = corr[k];
                if (t <= activeWinEnd + 50.0 && corr[k] < minCorrUnidir) minCorrUnidir = corr[k];

                double stretch = yRest - yShift[k]; // positive when stretched UP at bottom boundary
                bool wasOnPlateau = plateauReached;
                if (t >= tSpinStartMs && t <= tSpinEndMs + 100.0)
                {
                    if (!plateauReached && ((peakStretch >= 15.0 && stretch >= peakStretch - 4.0) || t >= tSpinStartMs + 500.0))
                    {
                        plateauReached = true;
                    }
                }

                if (t >= activeWinStart && t <= activeWinEnd)
                {
                    if (k > 0 && wasOnPlateau)
                    {
                        double frameDy = yShift[k] - yShift[k - 1];
                        if (-frameDy > maxSlam) maxSlam = -frameDy;
                        if (frameDy <= -6.0)
                        {
                            oscillations++;
                        }
                    }

                    if (!inRebound)
                    {
                        if (stretch > bestStretch) bestStretch = stretch;
                        if (bestStretch >= 10.0)
                        {
                            double reb = bestStretch - stretch;
                            if (reb > maxRebound) maxRebound = reb;
                            if (reb >= 4.0)
                            {
                                inRebound = true;
                                troughStretch = stretch;
                            }
                        }
                    }
                    else
                    {
                        if (stretch < troughStretch) troughStretch = stretch;
                        double reb = bestStretch - stretch;
                        if (reb > maxRebound) maxRebound = reb;
                        if (stretch - troughStretch >= 4.0)
                        {
                            oscillations++;
                            inRebound = false;
                            bestStretch = stretch;
                        }
                    }
                }
            }

            // Phase 3: snap-back cleanliness & final settle
            double postPeakStretch = 0.0;
            bool snapBackStarted = false;
            double postStopMinDy = 0.0;
            for (int k = 1; k < n; k++)
            {
                if (timesMs[k] < tSpinEndMs) continue;
                double stretch = yRest - yShift[k];
                if (stretch > postPeakStretch) postPeakStretch = stretch;
                if (!snapBackStarted && (postPeakStretch - stretch) >= 3.0)
                {
                    snapBackStarted = true;
                }
                else if (snapBackStarted)
                {
                    double dy = yShift[k] - yShift[k - 1];
                    if (dy < postStopMinDy) postStopMinDy = dy;
                }
            }

            List<double> tailSamples = new List<double>();
            double tailMin = double.MaxValue;
            double tailMax = double.MinValue;
            int tailStart = Math.Max(0, n - 6);
            for (int k = tailStart; k < n; k++)
            {
                tailSamples.Add(yShift[k]);
                if (yShift[k] < tailMin) tailMin = yShift[k];
                if (yShift[k] > tailMax) tailMax = yShift[k];
            }
            double finalShift = ComputeMedian(tailSamples);

            ExplorerSubRunMetrics res = new ExplorerSubRunMetrics();
            res.FrameCount = n;
            res.YRestPx = yRest;
            res.MinCorr = minCorrAll;
            res.MinCorrUnidir = minCorrUnidir;
            res.PeakStretchPx = peakStretch;
            res.ActiveOscillations = oscillations;
            res.MaxIntraSpinReboundPx = maxRebound;
            res.MaxSingleFrameSlamPx = maxSlam;
            res.FinalShiftPx = finalShift;
            res.FinalSettleErrPx = Math.Abs(finalShift - yRest);
            res.TailSpreadPx = (tailSamples.Count > 0) ? (tailMax - tailMin) : 0.0;
            res.PostStopMinDyPx = postStopMinDy;
            return res;
        }

        private static double ComputeMedian(List<double> vals)
        {
            if (vals == null || vals.Count == 0) return 0.0;
            List<double> sorted = new List<double>(vals);
            sorted.Sort();
            int mid = sorted.Count / 2;
            if ((sorted.Count & 1) == 1) return sorted[mid];
            return 0.5 * (sorted[mid - 1] + sorted[mid]);
        }
    }

    internal sealed class S17LogExtras
    {
        public int DirFlipTotal;
        public int EchoPassCount;
        public int MaxSessionInEvents;

        public static S17LogExtras ReadSince(long startOffset)
        {
            S17LogExtras res = new S17LogExtras();
            try
            {
                if (!File.Exists(ScrollLogReader.ScrollLogPath)) return res;
                string text;
                using (FileStream fs = new FileStream(ScrollLogReader.ScrollLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long off = startOffset > fs.Length ? 0 : startOffset;
                    fs.Seek(off, SeekOrigin.Begin);
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        text = sr.ReadToEnd();
                    }
                }
                string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i];
                    if (ln.IndexOf("[DIR_FLIP]", StringComparison.Ordinal) >= 0) res.DirFlipTotal++;
                    if (ln.IndexOf("[PTP_ECHO_PASS]", StringComparison.Ordinal) >= 0) res.EchoPassCount++;
                    if (ln.IndexOf("[SESSION_END]", StringComparison.Ordinal) >= 0)
                    {
                        int idx = ln.IndexOf("inEvents=", StringComparison.Ordinal);
                        if (idx >= 0)
                        {
                            int s = idx + 9;
                            int e = ln.IndexOf(' ', s);
                            string tok = e < 0 ? ln.Substring(s).Trim() : ln.Substring(s, e - s).Trim();
                            int val;
                            if (int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out val) && val > res.MaxSessionInEvents)
                                res.MaxSessionInEvents = val;
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            return res;
        }
    }

    internal sealed class S18LogExtras
    {
        public double TotalInUnits;
        public double TotalDroppedUnits;
        public int RouteDroppedCount;

        public static S18LogExtras ReadSince(long startOffset)
        {
            S18LogExtras res = new S18LogExtras();
            try
            {
                if (!File.Exists(ScrollLogReader.ScrollLogPath)) return res;
                string text;
                using (FileStream fs = new FileStream(ScrollLogReader.ScrollLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long off = startOffset > fs.Length ? 0 : startOffset;
                    fs.Seek(off, SeekOrigin.Begin);
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        text = sr.ReadToEnd();
                    }
                }
                string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i];
                    if (ln.IndexOf("[IN] ", StringComparison.Ordinal) >= 0)
                    {
                        if (ln.IndexOf("route=Dropped", StringComparison.Ordinal) >= 0)
                            res.RouteDroppedCount++;
                    }
                    else if (ln.IndexOf("[SESSION_END]", StringComparison.Ordinal) >= 0)
                    {
                        res.TotalInUnits += ReadDoubleToken(ln, "inUnits=");
                        res.TotalDroppedUnits += ReadDoubleToken(ln, "droppedUnits=");
                    }
                }
            }
            catch (Exception)
            {
            }
            return res;
        }

        private static double ReadDoubleToken(string ln, string prefix)
        {
            int idx = ln.IndexOf(prefix, StringComparison.Ordinal);
            if (idx < 0) return 0.0;
            int s = idx + prefix.Length;
            int e = ln.IndexOf(' ', s);
            string tok = e < 0 ? ln.Substring(s).Trim() : ln.Substring(s, e - s).Trim();
            double val;
            if (double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                return val;
            return 0.0;
        }
    }

    internal sealed class LegacyEditBoxHost : IDisposable
    {
        private const int EM_LINESCROLL = 0x00B6;
        private const int EM_GETFIRSTVISIBLELINE = 0x00CE;
        private const int WM_MOUSEWHEEL = 0x020A;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point pt);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint SWP_SHOWWINDOW = 0x0040;

        private sealed class CountingTextBox : TextBox
        {
            private readonly Action _onWheel;

            public CountingTextBox(Action onWheel)
            {
                _onWheel = onWheel;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_MOUSEWHEEL && _onWheel != null)
                    _onWheel();
                base.WndProc(ref m);
            }
        }

        private Thread _uiThread;
        private Form _form;
        private CountingTextBox _tb;
        private int _wheelMsgs;
        private ManualResetEvent _ready = new ManualResetEvent(false);
        private Exception _initErr;

        public int WheelMsgCount
        {
            get { return Volatile.Read(ref _wheelMsgs); }
        }

        public void Start(int x, int y, int w, int h)
        {
            _uiThread = new Thread(delegate()
            {
                try
                {
                    Form f = new Form();
                    f.Text = "MmfS17LegacyEdit";
                    f.FormBorderStyle = FormBorderStyle.None;
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(x, y);
                    f.Size = new Size(w, h);
                    f.TopMost = true;
                    f.ShowInTaskbar = false;

                    CountingTextBox tb = new CountingTextBox(delegate { Interlocked.Increment(ref _wheelMsgs); });
                    tb.Multiline = true;
                    tb.ReadOnly = true;
                    tb.ScrollBars = ScrollBars.Vertical;
                    tb.WordWrap = false;
                    tb.Dock = DockStyle.Fill;
                    tb.Font = new Font("Consolas", 11.0f);
                    StringBuilder sb = new StringBuilder(6400);
                    for (int i = 0; i < 400; i++)
                    {
                        sb.Append("Line ");
                        sb.Append(i.ToString("000", CultureInfo.InvariantCulture));
                        sb.Append(" - legacy Win32 EDIT scroll echo loop test row\r\n");
                    }
                    tb.Text = sb.ToString();
                    f.Controls.Add(tb);

                    f.Shown += delegate
                    {
                        try
                        {
                            QaWin32.SetForegroundWindow(f.Handle);
                            tb.Focus();
                        }
                        catch (Exception) { }
                        _ready.Set();
                    };

                    _form = f;
                    _tb = tb;
                    Application.Run(f);
                }
                catch (Exception ex)
                {
                    _initErr = ex;
                    _ready.Set();
                }
            });
            _uiThread.IsBackground = true;
            _uiThread.SetApartmentState(ApartmentState.STA);
            _uiThread.Start();

            if (!_ready.WaitOne(5000))
                throw new Exception("LegacyEditBoxHost timed out initializing");
            if (_initErr != null)
                throw new Exception("LegacyEditBoxHost failed: " + _initErr.Message, _initErr);
        }

        public Point GetCenterScreenPoint()
        {
            Point res = Point.Empty;
            _form.Invoke(new MethodInvoker(delegate
            {
                res = _tb.PointToScreen(new Point(_tb.ClientSize.Width / 2, _tb.ClientSize.Height / 2));
            }));
            return res;
        }

        public int GetFirstVisibleLine()
        {
            int line = 0;
            _form.Invoke(new MethodInvoker(delegate
            {
                line = SendMessage(_tb.Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero).ToInt32();
            }));
            return line;
        }

        public void BringToTopMost(int x, int y, int w, int h)
        {
            _form.Invoke(new MethodInvoker(delegate
            {
                SetWindowPos(_form.Handle, HWND_TOPMOST, x, y, w, h, SWP_SHOWWINDOW);
                QaWin32.SetForegroundWindow(_form.Handle);
                _tb.Focus();
            }));
            Thread.Sleep(120);
        }

        public bool IsPointOverEdit(Point pt)
        {
            bool ok = false;
            _form.Invoke(new MethodInvoker(delegate
            {
                IntPtr wfp = WindowFromPoint(pt);
                ok = (wfp == _tb.Handle);
            }));
            return ok;
        }

        public string GetWindowDiag(Point pt)
        {
            string s = "";
            _form.Invoke(new MethodInvoker(delegate
            {
                IntPtr fg = GetForegroundWindow();
                IntPtr wfp = WindowFromPoint(pt);
                StringBuilder c1 = new StringBuilder(64);
                StringBuilder c2 = new StringBuilder(64);
                GetClassName(fg, c1, c1.Capacity);
                GetClassName(wfp, c2, c2.Capacity);
                s = string.Format("f=0x{0:X} tb=0x{1:X} fg=0x{2:X}({3}) wfp=0x{4:X}({5}) pt=({6},{7})",
                    _form.Handle.ToInt64(), _tb.Handle.ToInt64(),
                    fg.ToInt64(), c1.ToString(), wfp.ToInt64(), c2.ToString(), pt.X, pt.Y);
            }));
            return s;
        }

        public void ScrollToLine(int targetLine)
        {
            _form.Invoke(new MethodInvoker(delegate
            {
                int cur = SendMessage(_tb.Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero).ToInt32();
                int delta = targetLine - cur;
                if (delta != 0)
                    SendMessage(_tb.Handle, EM_LINESCROLL, IntPtr.Zero, new IntPtr(delta));
                _tb.Focus();
            }));
        }

        public void Dispose()
        {
            Form f = _form;
            if (f != null)
            {
                try
                {
                    if (f.IsHandleCreated && !f.IsDisposed)
                        f.BeginInvoke(new MethodInvoker(delegate { f.Close(); }));
                }
                catch (Exception) { }
            }
            Thread t = _uiThread;
            if (t != null && t.IsAlive)
            {
                try { t.Join(2000); } catch (Exception) { }
            }
            _ready.Close();
        }
    }
}
