// QaSuite5ForkParity.cs -- Suite 5: macOS Fork Parity E2E Tests (F1..F10).
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet, /platform:x64, 7-bit ASCII).
// Every gesture uses genuine hardware HID reports via \\.\MmfVhfMouse (LLMHF_INJECTED == 0).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using MmfWinBridge;

namespace MmfQaSuite
{
    public static class QaSuite5ForkParity
    {
        public static void Run(
            QaReport report,
            VhfMouseClient mouse,
            BridgeProcessManager bridge,
            QaTargetClient target,
            QaTargetClient otherTarget,
            AudioVolumeHelper audio)
        {
            // F1: VolumeBrightness & BrightnessVolume Combos + PointerFreeze
            report.RunTest("Suite5", "F1", "VolumeBrightness & BrightnessVolume Combos + PointerFreeze", delegate(QaTestResult r)
            {
                float origVol = 0.5f;
                bool origMuted = false;
                bool hasAudio = audio != null && audio.TryGetVolume(out origVol, out origMuted);
                if (!hasAudio)
                {
                    throw new Exception("Core Audio endpoint unavailable for F1 VolumeBrightness verification");
                }

                try
                {
                    QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                    cfg.LockPointerDuringDrag = true;
                    cfg.AddButton(3, "Middle Click", 1, 0, 30); // VolumeBrightness (30)
                    cfg.AddButton(4, "Back Button", 1, 0, 31);  // BrightnessVolume (31)
                    ConfigIniHelper.WriteScenarioConfig(cfg);
                    bridge.Restart(false);

                    target.SetBounds(160, 120, 760, 560);
                    QaTargetSnapshot tf = target.Focus();
                    int ax = tf.SurfaceCenterX;
                    int ay = tf.SurfaceCenterY;
                    mouse.MoveToScreenPoint(ax, ay);
                    Thread.Sleep(100);

                    audio.TrySetVolume(0.50f, false);
                    Thread.Sleep(150);
                    float v0; bool m0;
                    audio.TryGetVolume(out v0, out m0);
                    VhfMouseClient.POINT p0 = VhfMouseClient.GetCursorPosition();

                    // Part A: VolumeBrightness vertical drag up -> volume rises AND cursor stays frozen near anchor
                    VhfMouseClient.POINT pFrozenVert;
                    mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                    try
                    {
                        Thread.Sleep(35);
                        mouse.MoveRelative(0, -140, 14, 14);
                        Thread.Sleep(60);
                        pFrozenVert = VhfMouseClient.GetCursorPosition();
                    }
                    finally
                    {
                        mouse.ButtonUp(VhfMouseClient.BtnMiddle);
                    }
                    Thread.Sleep(350);
                    VhfMouseClient.POINT pAfterVert = VhfMouseClient.GetCursorPosition();
                    float v1; bool m1;
                    audio.TryGetVolume(out v1, out m1);

                    // Verify cursor is cleanly unfrozen after release
                    mouse.MoveRelative(35, 0, 6, 8);
                    Thread.Sleep(60);
                    VhfMouseClient.POINT pFreeCheck = VhfMouseClient.GetCursorPosition();
                    int freeMoveDx = Math.Abs(pFreeCheck.X - pAfterVert.X);

                    // Part B: VolumeBrightness horizontal drag -> brightness HUD / zero hook stall + cursor frozen
                    mouse.MoveToScreenPoint(ax, ay);
                    Thread.Sleep(80);
                    VhfMouseClient.POINT p0H = VhfMouseClient.GetCursorPosition();
                    VhfMouseClient.POINT pFrozenHoriz;
                    Stopwatch swH = Stopwatch.StartNew();
                    mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                    try
                    {
                        Thread.Sleep(35);
                        mouse.MoveRelative(140, 0, 14, 14);
                        Thread.Sleep(60);
                        pFrozenHoriz = VhfMouseClient.GetCursorPosition();
                    }
                    finally
                    {
                        mouse.ButtonUp(VhfMouseClient.BtnMiddle);
                    }
                    swH.Stop();
                    Thread.Sleep(250);

                    // Part C: BrightnessVolume horizontal drag left -> volume decreases + cursor frozen
                    mouse.MoveToScreenPoint(ax, ay);
                    Thread.Sleep(80);
                    audio.TrySetVolume(0.50f, false);
                    Thread.Sleep(120);
                    float v2Start; bool m2Start;
                    audio.TryGetVolume(out v2Start, out m2Start);
                    VhfMouseClient.POINT p0Bv = VhfMouseClient.GetCursorPosition();
                    VhfMouseClient.POINT pFrozenBv;
                    mouse.ButtonDown(VhfMouseClient.BtnX1);
                    try
                    {
                        Thread.Sleep(35);
                        mouse.MoveRelative(-140, 0, 14, 14);
                        Thread.Sleep(60);
                        pFrozenBv = VhfMouseClient.GetCursorPosition();
                    }
                    finally
                    {
                        mouse.ButtonUp(VhfMouseClient.BtnX1);
                    }
                    Thread.Sleep(350);
                    float v2End; bool m2End;
                    audio.TryGetVolume(out v2End, out m2End);

                    VhfMouseClient.POINT pAfterBv = VhfMouseClient.GetCursorPosition();
                    mouse.MoveRelative(35, 0, 6, 8);
                    Thread.Sleep(60);
                    VhfMouseClient.POINT pFreeCheck2 = VhfMouseClient.GetCursorPosition();
                    int freeMoveDx2 = Math.Abs(pFreeCheck2.X - pAfterBv.X);

                    int driftVert = Math.Max(Math.Abs(pFrozenVert.X - p0.X), Math.Abs(pFrozenVert.Y - p0.Y));
                    int restoreVert = Math.Max(Math.Abs(pAfterVert.X - p0.X), Math.Abs(pAfterVert.Y - p0.Y));
                    int driftHoriz = Math.Max(Math.Abs(pFrozenHoriz.X - p0H.X), Math.Abs(pFrozenHoriz.Y - p0H.Y));
                    int driftBv = Math.Max(Math.Abs(pFrozenBv.X - p0Bv.X), Math.Abs(pFrozenBv.Y - p0Bv.Y));

                    r.Metrics["v0"] = v0;
                    r.Metrics["v1_afterVertUp"] = v1;
                    r.Metrics["v2_start"] = v2Start;
                    r.Metrics["v2_afterBvHorizLeft"] = v2End;
                    r.Metrics["driftVertPx"] = driftVert;
                    r.Metrics["restoreVertPx"] = restoreVert;
                    r.Metrics["driftHorizPx"] = driftHoriz;
                    r.Metrics["driftBvPx"] = driftBv;
                    r.Metrics["freeMoveDx1"] = freeMoveDx;
                    r.Metrics["freeMoveDx2"] = freeMoveDx2;
                    r.Metrics["horizDragMs"] = swH.ElapsedMilliseconds;

                    if (v1 <= v0 + 0.02f)
                        throw new Exception(string.Format(CultureInfo.InvariantCulture, "VolumeBrightness vertical drag did not increase volume: {0:0.###} -> {1:0.###}", v0, v1));
                    if (v2End >= v2Start - 0.02f)
                        throw new Exception(string.Format(CultureInfo.InvariantCulture, "BrightnessVolume horizontal drag did not decrease volume: {0:0.###} -> {1:0.###}", v2Start, v2End));
                    if (driftVert > 20 || driftHoriz > 20 || driftBv > 20)
                        throw new Exception(string.Format("PointerFreeze failed to lock cursor during drag: driftV={0} driftH={1} driftBv={2}", driftVert, driftHoriz, driftBv));
                    if (restoreVert > 12)
                        throw new Exception("PointerFreeze did not restore cursor to anchor on release: err=" + restoreVert);
                    if (freeMoveDx < 10 || freeMoveDx2 < 10)
                        throw new Exception(string.Format("Cursor remained stuck frozen after release: freeMoveDx1={0} freeMoveDx2={1}", freeMoveDx, freeMoveDx2));

                    return string.Format(CultureInfo.InvariantCulture,
                        "VolBri vol {0:0.##}->{1:0.##}, BriVol vol {2:0.##}->{3:0.##}, freezeDrift<=({4},{5},{6})px, restoreErr={7}px, unfrozenMove={8}px",
                        v0, v1, v2Start, v2End, driftVert, driftHoriz, driftBv, restoreVert, freeMoveDx);
                }
                finally
                {
                    audio.TrySetVolume(origVol, origMuted);
                }
            });

            // F2: RotateZoom Combo + Shift 90-deg Snap + Rotate Scroll Chord
            report.RunTest("Suite5", "F2", "RotateZoom Combo + Shift 90-deg Snap + Rotate Scroll Chord", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.LockPointerDuringDrag = true;
                cfg.AddButton(3, "Middle Click", 1, 37, 34); // Scroll=Rotate(37), Drag=RotateZoom(34)
                ConfigIniHelper.WriteScenarioConfig(cfg);

                // Read kernel MmfVhfPtp counters before starting bridge when using VHF backend.
                bridge.StopAllInstances();
                bool vhfLikely = IsUsingVhfPtpBackend(bridge);
                MmfPtpStateSnapshot ptpBefore = new MmfPtpStateSnapshot();
                int errBefore = 0;
                bool readBefore = vhfLikely && VhfMouseClient.TryReadPtpState(out ptpBefore, out errBefore);
                bridge.Restart(false);
                string activeBackend = bridge.ActivePtpBackend;
                bool usingVhf = string.Equals(activeBackend, "MmfVhfPtp", StringComparison.OrdinalIgnoreCase);

                target.SetMode("webview");
                target.Reset(1000, 2000);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);
                VhfMouseClient.POINT p0 = VhfMouseClient.GetCursorPosition();

                // Part 1: RotateZoom vertical zoom-in then zoom-out drag (restores visualViewport.scale cleanly to 1.0)
                VhfMouseClient.POINT pFrozenZoom;
                mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                try
                {
                    Thread.Sleep(35);
                    mouse.MoveRelative(0, -120, 12, 14);
                    Thread.Sleep(50);
                    pFrozenZoom = VhfMouseClient.GetCursorPosition();
                    mouse.MoveRelative(0, 140, 14, 14);
                    Thread.Sleep(50);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnMiddle);
                }
                Thread.Sleep(250);

                // Part 2: RotateZoom tangential rotate drag
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(60);
                mouse.Drag(VhfMouseClient.BtnMiddle, 160, 0, 14, 12, 35, 35);
                Thread.Sleep(250);

                // Part 3: RotateZoom + Shift 90-degree snap (rotation = sdxDip / 8.0 -> >=720 DIP crosses 90 deg)
                double f2Dpi = QaWin32.GetWindowDpiScale(new IntPtr(tf.Hwnd));
                if (f2Dpi < 1.0) f2Dpi = 1.0;
                int snapDragPx = (int)Math.Round(820.0 * f2Dpi);
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(60);
                QaWin32.SendKey(QaWin32.VK_SHIFT, false, false);
                try
                {
                    Thread.Sleep(35);
                    mouse.Drag(VhfMouseClient.BtnMiddle, snapDragPx, 0, 28, 10, 35, 35);
                    Thread.Sleep(60);
                }
                finally
                {
                    QaWin32.SendKey(QaWin32.VK_SHIFT, true, false);
                }
                Thread.Sleep(250);

                // Part 4: Rotate Scroll Chord (continuous + Shift 90-deg snap)
                mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                try
                {
                    Thread.Sleep(35);
                    mouse.WheelStream(120, 5, 35);
                    Thread.Sleep(50);
                    QaWin32.SendKey(QaWin32.VK_SHIFT, false, false);
                    try
                    {
                        Thread.Sleep(30);
                        mouse.WheelTick(120);
                        Thread.Sleep(60);
                    }
                    finally
                    {
                        QaWin32.SendKey(QaWin32.VK_SHIFT, true, false);
                    }
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnMiddle);
                }
                Thread.Sleep(300);

                // Verify PointerFreeze cleanly released & Shift not stuck
                VhfMouseClient.POINT pBeforeMove = VhfMouseClient.GetCursorPosition();
                mouse.MoveRelative(40, 0, 6, 8);
                Thread.Sleep(60);
                VhfMouseClient.POINT pAfterMove = VhfMouseClient.GetCursorPosition();
                int freeDx = Math.Abs(pAfterMove.X - pBeforeMove.X);
                bool shiftStuck = QaWin32.IsKeyDown(QaWin32.VK_SHIFT);

                // Stop bridge gracefully so it emits [PTP] FinalState for ANY active backend
                // (SyntheticTouchpad, usbip-win2, or MmfVhfPtp), and cross-check kernel
                // MmfVhfPtp counters when running on VHF.
                bridge.StopAllInstances();
                bool hasFinal = bridge.HasFinalPtpState;
                string finalBackend = bridge.FinalPtpBackend;
                byte finalMode = bridge.FinalPtpInputMode;
                uint finalSubmitted = bridge.FinalPtpSubmitted;
                uint finalFailed = bridge.FinalPtpFailed;

                MmfPtpStateSnapshot ptpAfter = new MmfPtpStateSnapshot();
                int errAfter = 0;
                bool readAfter = usingVhf && VhfMouseClient.TryReadPtpState(out ptpAfter, out errAfter);

                int freezeDrift = Math.Max(Math.Abs(pFrozenZoom.X - p0.X), Math.Abs(pFrozenZoom.Y - p0.Y));
                uint submittedDelta;
                uint failedDelta;
                uint failedTotal;
                byte reportedMode;
                bool ptpReadOk;
                if (usingVhf)
                {
                    ptpReadOk = readBefore && readAfter;
                    submittedDelta = (readBefore && readAfter && ptpAfter.SubmittedReports >= ptpBefore.SubmittedReports)
                        ? (ptpAfter.SubmittedReports - ptpBefore.SubmittedReports) : 0u;
                    failedDelta = (readBefore && readAfter && ptpAfter.FailedReports >= ptpBefore.FailedReports)
                        ? (ptpAfter.FailedReports - ptpBefore.FailedReports) : 999u;
                    failedTotal = readAfter ? ptpAfter.FailedReports : 999u;
                    reportedMode = ptpAfter.InputMode;
                }
                else
                {
                    ptpReadOk = hasFinal;
                    submittedDelta = hasFinal ? finalSubmitted : 0u;
                    failedDelta = hasFinal ? finalFailed : 999u;
                    failedTotal = hasFinal ? finalFailed : 999u;
                    reportedMode = finalMode;
                }

                r.Metrics["ptpBackend"] = !string.IsNullOrEmpty(finalBackend) ? finalBackend : activeBackend;
                r.Metrics["ptpReadOk"] = ptpReadOk;
                r.Metrics["ptpInputMode"] = ptpReadOk ? string.Format("0x{0:X2}", reportedMode) : "N/A";
                r.Metrics["ptpSubmittedDelta"] = submittedDelta;
                r.Metrics["ptpFailedTotal"] = failedTotal;
                r.Metrics["ptpFailedDelta"] = failedDelta;
                r.Metrics["freezeDriftPx"] = freezeDrift;
                r.Metrics["freeMoveDx"] = freeDx;
                r.Metrics["shiftStuck"] = shiftStuck;

                if (!ptpReadOk)
                {
                    if (usingVhf)
                        throw new Exception(string.Format("Failed to read MmfVhfPtp state: before={0}(err={1}) after={2}(err={3})", readBefore, errBefore, readAfter, errAfter));
                    throw new Exception("Failed to read [PTP] FinalState from MmfWinBridge shutdown log (backend=" + activeBackend + ")");
                }
                if (failedTotal != 0 || failedDelta != 0)
                    throw new Exception(string.Format("PTP backend {0} reported failures: total={1} delta={2}", r.Metrics["ptpBackend"], failedTotal, failedDelta));
                if (submittedDelta < 20)
                    throw new Exception("RotateZoom + Rotate Scroll Chord submitted too few PTP reports on " + r.Metrics["ptpBackend"] + ": delta=" + submittedDelta);
                if (freezeDrift > 20 || freeDx < 10)
                    throw new Exception(string.Format("PointerFreeze issue in RotateZoom: drift={0}px freeDx={1}px", freezeDrift, freeDx));
                if (shiftStuck)
                    throw new Exception("VK_SHIFT remained stuck down after RotateZoom Shift 90-deg snap");

                return string.Format("PTP[{0}] Submitted=+{1} Failed=0 (InputMode=0x{2:X2}), freezeDrift={3}px, freeDx={4}px, shiftStuck=False",
                    r.Metrics["ptpBackend"], submittedDelta, reportedMode, freezeDrift, freeDx);
            });

            // F3: ArrowKeysVertical, AudioDeviceSwitch, WindowCycle, SwiftScroll, PreciseScrollChord, DesktopAndStart
            report.RunTest("Suite5", "F3", "Extended Scroll/Click Actions (ArrowV, AudioSwitch, WindowCycle, Swift vs Precise, DesktopAndStart)", delegate(QaTestResult r)
            {
                // Config A: Btn3 Scroll=ArrowKeysVertical(38), Btn4 Scroll=SwiftScroll(41), Btn5 Scroll=PreciseScrollChord(42)
                QaScenarioConfig cfgA = QaScenarioConfig.CreateBaseline();
                cfgA.Smoothness = 2;
                cfgA.Speed = 2;
                cfgA.SpeedScale = 1.5;
                cfgA.AddButton(3, "Middle Click", 1, 38, 0);   // ArrowKeysVertical
                cfgA.AddButton(4, "Back Button", 1, 41, 0);    // SwiftScroll
                cfgA.AddButton(5, "Forward Button", 1, 42, 0); // PreciseScrollChord
                ConfigIniHelper.WriteScenarioConfig(cfgA);
                bridge.Restart(false);

                // 3a. ArrowKeysVertical on Native target
                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot nf = target.Focus();
                mouse.MoveToScreenPoint(nf.SurfaceCenterX, nf.SurfaceCenterY);
                Thread.Sleep(90);

                mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                try
                {
                    Thread.Sleep(40);
                    mouse.WheelStream(120, 3, 75);
                    Thread.Sleep(60);
                    mouse.WheelStream(-120, 3, 75);
                    Thread.Sleep(60);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnMiddle);
                }
                Thread.Sleep(250);
                QaTargetSnapshot stArrow = target.GetState();

                // 3b. PreciseScrollChord (Btn5/X2) vs SwiftScroll (Btn4/X1) on WebView2
                target.SetMode("webview");
                target.Reset(1000, 1000);
                QaTargetSnapshot wf = target.Focus();
                mouse.MoveToScreenPoint(wf.SurfaceCenterX, wf.SurfaceCenterY);
                Thread.Sleep(90);

                double yPre0 = target.GetState().ScrollTop;
                mouse.ButtonDown(VhfMouseClient.BtnX2);
                try
                {
                    Thread.Sleep(35);
                    mouse.WheelStream(-120, 8, 35);
                    Thread.Sleep(50);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX2);
                }
                Thread.Sleep(950);
                double dYPrecise = Math.Abs(target.GetState().ScrollTop - yPre0);

                target.Reset(1000, 1000);
                Thread.Sleep(120);
                double ySw0 = target.GetState().ScrollTop;
                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(35);
                    mouse.WheelStream(-120, 8, 35);
                    Thread.Sleep(50);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }
                Thread.Sleep(950);
                double dYSwift = Math.Abs(target.GetState().ScrollTop - ySw0);

                // Config B: Btn3 Click=AudioDeviceSwitch(39), Btn4 Scroll=WindowCycle(40), Btn5 Scroll=DesktopAndStart(43)
                QaScenarioConfig cfgB = QaScenarioConfig.CreateBaseline();
                cfgB.AddButton(3, "Middle Click", 39, 0, 0);   // AudioDeviceSwitch
                cfgB.AddButton(4, "Back Button", 1, 40, 0);    // WindowCycle
                cfgB.AddButton(5, "Forward Button", 1, 43, 0); // DesktopAndStart
                ConfigIniHelper.WriteScenarioConfig(cfgB);
                bridge.Restart(false);

                QaTargetSnapshot tfB = target.Focus();
                mouse.MoveToScreenPoint(tfB.SurfaceCenterX, tfB.SurfaceCenterY);
                Thread.Sleep(90);

                // 3c. AudioDeviceSwitch off-hook zero-stall check
                Stopwatch swAudio = Stopwatch.StartNew();
                mouse.ClickButton(VhfMouseClient.BtnMiddle, 40, 50);
                VhfMouseClient.POINT cBefore = VhfMouseClient.GetCursorPosition();
                mouse.MoveRelative(30, 0, 4, 8);
                swAudio.Stop();
                VhfMouseClient.POINT cAfter = VhfMouseClient.GetCursorPosition();
                int audioHookMoveDx = Math.Abs(cAfter.X - cBefore.X);
                Thread.Sleep(350);

                // 3d. WindowCycle chord
                mouse.MoveToScreenPoint(tfB.SurfaceCenterX, tfB.SurfaceCenterY);
                Thread.Sleep(60);
                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(35);
                    mouse.WheelTick(120);
                    Thread.Sleep(220);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }
                Thread.Sleep(250);

                // 3e. DesktopAndStart chord (scroll down -> Show Desktop, scroll down again -> restore; then clean Esc)
                mouse.ButtonDown(VhfMouseClient.BtnX2);
                try
                {
                    Thread.Sleep(35);
                    mouse.WheelTick(-120);
                    Thread.Sleep(420);
                    mouse.WheelTick(-120);
                    Thread.Sleep(420);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX2);
                }
                Thread.Sleep(250);
                target.Focus();
                Thread.Sleep(150);

                bool anyModStuck = QaWin32.IsKeyDown(QaWin32.VK_MENU)
                    || QaWin32.IsKeyDown(QaWin32.VK_CONTROL)
                    || QaWin32.IsKeyDown(QaWin32.VK_SHIFT)
                    || QaWin32.IsKeyDown(QaWin32.VK_LWIN);
                int bridgePid = bridge.CurrentPid;

                r.Metrics["keyUp"] = stArrow.W32KeyUp;
                r.Metrics["keyDown"] = stArrow.W32KeyDown;
                r.Metrics["dY_swift"] = dYSwift;
                r.Metrics["dY_precise"] = dYPrecise;
                r.Metrics["swiftOverPreciseRatio"] = dYPrecise > 0.1 ? (dYSwift / dYPrecise) : 0.0;
                r.Metrics["audioClickMs"] = swAudio.ElapsedMilliseconds;
                r.Metrics["audioHookMoveDx"] = audioHookMoveDx;
                r.Metrics["anyModStuck"] = anyModStuck;
                r.Metrics["bridgeAlive"] = bridgePid > 0;

                if (stArrow.W32KeyUp < 2 || stArrow.W32KeyDown < 2)
                    throw new Exception(string.Format("ArrowKeysVertical failed: keyUp={0} keyDown={1}", stArrow.W32KeyUp, stArrow.W32KeyDown));
                if (dYPrecise <= 5.0 || dYSwift <= dYPrecise * 2.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "SwiftScroll vs PreciseScrollChord ratio failed: swift={0:0.#}px precise={1:0.#}px", dYSwift, dYPrecise));
                if (audioHookMoveDx < 10 || swAudio.ElapsedMilliseconds > 1500)
                    throw new Exception(string.Format("AudioDeviceSwitch stalled hook: moveDx={0} ms={1}", audioHookMoveDx, swAudio.ElapsedMilliseconds));
                if (anyModStuck || bridgePid <= 0)
                    throw new Exception(string.Format("Modifier stuck or bridge crashed after WindowCycle/DesktopAndStart: modStuck={0} pid={1}", anyModStuck, bridgePid));

                return string.Format(CultureInfo.InvariantCulture,
                    "ArrowV Up={0}/Down={1}, Swift={2:0.#}px > 2x Precise={3:0.#}px ({4:0.##}x), AudioSwitch off-hook ({5}ms), WindowCycle+DesktopAndStart clean",
                    stArrow.W32KeyUp, stArrow.W32KeyDown, dYSwift, dYPrecise, dYSwift / dYPrecise, swAudio.ElapsedMilliseconds);
            });

            // F4: Multi-Click Double-Click + Click & Hold 250ms + KeyboardShortcut Action
            report.RunTest("Suite5", "F4", "Multi-Click Double-Click (Ctrl+K) + Click & Hold 250ms (Ctrl+C) + KeyboardShortcut", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.ClickHoldMs = 250;
                cfg.DoubleClickWindowMs = 320;
                QaButtonSpec back = cfg.AddButton(4, "Back Button", 1, 0, 0);
                back.DoubleClickAction = 45;     // KeyboardShortcut
                back.DoubleClickShortcutVk = 0x4B; // 'K'
                back.DoubleClickShortcutMods = 2;  // Ctrl
                back.HoldAction = 17;            // Copy (Ctrl+C)
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot nf = target.Focus();
                mouse.MoveToScreenPoint(nf.SurfaceCenterX, nf.SurfaceCenterY);
                Thread.Sleep(100);

                // Part 1: Double-Click X1 -> KeyboardShortcut Ctrl+K
                mouse.ClickButton(VhfMouseClient.BtnX1, 35, 65);
                mouse.ClickButton(VhfMouseClient.BtnX1, 35, 100);
                Thread.Sleep(420);
                QaTargetSnapshot stDbl = target.GetState();
                bool ctrlStuckAfterDbl = QaWin32.IsKeyDown(QaWin32.VK_CONTROL);

                // Part 2: Click & Hold X1 for 330ms (> 250ms ClickHoldMs) -> Copy (Ctrl+C)
                target.Reset(1000, 2000);
                target.Focus();
                Thread.Sleep(100);
                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(340);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }
                Thread.Sleep(300);
                QaTargetSnapshot stHold = target.GetState();
                bool ctrlStuckAfterHold = QaWin32.IsKeyDown(QaWin32.VK_CONTROL);

                r.Metrics["dbl_ctrlK"] = stDbl.W32CtrlK;
                r.Metrics["dbl_ctrlC"] = stDbl.W32CtrlC;
                r.Metrics["hold_ctrlC"] = stHold.W32CtrlC;
                r.Metrics["hold_ctrlK"] = stHold.W32CtrlK;
                r.Metrics["ctrlStuck"] = ctrlStuckAfterDbl || ctrlStuckAfterHold;

                if (stDbl.W32CtrlK < 1 || stDbl.W32CtrlC != 0)
                    throw new Exception(string.Format("Double-click KeyboardShortcut(Ctrl+K) failed: ctrlK={0} ctrlC={1}", stDbl.W32CtrlK, stDbl.W32CtrlC));
                if (stHold.W32CtrlC < 1 || stHold.W32CtrlK != 0)
                    throw new Exception(string.Format("Click & Hold(Copy) failed: ctrlC={0} ctrlK={1}", stHold.W32CtrlC, stHold.W32CtrlK));
                if (ctrlStuckAfterDbl || ctrlStuckAfterHold)
                    throw new Exception("VK_CONTROL remained stuck down after F4");

                return string.Format("Double-Click fired Ctrl+K ({0}), 340ms Hold fired Ctrl+C ({1}), zero stuck Ctrl",
                    stDbl.W32CtrlK, stHold.W32CtrlC);
            });

            // F5: ToggleMmf Gaming Mode + Separate EnableScroll / EnableButtons Kill Switches
            report.RunTest("Suite5", "F5", "ToggleMmf Gaming Mode + Separate EnableScroll & EnableButtons Kill Switches", delegate(QaTestResult r)
            {
                // Part 1: ToggleMmf Gaming Mode pause -> raw Native wheel -> unpause -> PTP resumes
                QaScenarioConfig cfg1 = QaScenarioConfig.CreateBaseline();
                cfg1.DefaultScrollMode = 0; // Ptp
                cfg1.EnableScroll = true;
                cfg1.EnableButtons = true;
                cfg1.AddButton(5, "Forward Button", 44, 0, 0); // ToggleMmf (44)
                ConfigIniHelper.WriteScenarioConfig(cfg1);
                bridge.Restart(false);

                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot nf1 = target.Focus();
                mouse.MoveToScreenPoint(nf1.SurfaceCenterX, nf1.SurfaceCenterY);
                Thread.Sleep(90);

                // Toggle Gaming Mode ON
                int markOn = bridge.LogMark();
                mouse.ClickButton(VhfMouseClient.BtnX2, 45, 100);
                bool pausedLog = bridge.WaitForLogContains(markOn, "GamingMode (ToggleMmf): paused=True", 2000);
                Thread.Sleep(150);

                // Wheel must pass through raw Native (-120 x 4 = -480)
                mouse.WheelStream(-120, 4, 55);
                Thread.Sleep(400);
                QaTargetSnapshot stGaming = target.GetState();

                // Toggle Gaming Mode OFF
                int markOff = bridge.LogMark();
                mouse.ClickButton(VhfMouseClient.BtnX2, 45, 100);
                bool resumedLog = bridge.WaitForLogContains(markOff, "GamingMode (ToggleMmf): paused=False", 2000);
                Thread.Sleep(150);

                // Verify PTP scrolling resumes cleanly
                target.SetMode("webview");
                target.Reset(1000, 2000);
                QaTargetSnapshot wf1 = target.Focus();
                mouse.MoveToScreenPoint(wf1.SurfaceCenterX, wf1.SurfaceCenterY);
                Thread.Sleep(90);
                long offResume = ScrollLogReader.MarkOffset();
                double yRes0 = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 6, 30);
                Thread.Sleep(900);
                double dYResumed = target.GetState().ScrollTop - yRes0;
                ScrollLogMetrics mResumed = ScrollLogReader.ReadSince(offResume);

                // Part 2: EnableScroll=false, EnableButtons=true -> scroll raw Native, button still remaps
                QaScenarioConfig cfg2 = QaScenarioConfig.CreateBaseline();
                cfg2.EnableScroll = false;
                cfg2.EnableButtons = true;
                cfg2.AddButton(4, "Back Button", 17, 0, 0); // Copy
                ConfigIniHelper.WriteScenarioConfig(cfg2);
                bridge.Restart(false);

                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot nf2 = target.Focus();
                mouse.MoveToScreenPoint(nf2.SurfaceCenterX, nf2.SurfaceCenterY);
                Thread.Sleep(90);
                mouse.WheelStream(-120, 3, 55);
                Thread.Sleep(300);
                mouse.ClickButton(VhfMouseClient.BtnX1, 45, 100);
                Thread.Sleep(250);
                QaTargetSnapshot stNoScroll = target.GetState();

                // Part 3: EnableScroll=true, EnableButtons=false -> scroll PTP, button passes through native
                QaScenarioConfig cfg3 = QaScenarioConfig.CreateBaseline();
                cfg3.EnableScroll = true;
                cfg3.EnableButtons = false;
                cfg3.AddButton(4, "Back Button", 17, 0, 0); // Copy (must NOT fire!)
                ConfigIniHelper.WriteScenarioConfig(cfg3);
                bridge.Restart(false);

                target.SetMode("webview");
                target.Reset(1000, 2000);
                QaTargetSnapshot wf3 = target.Focus();
                mouse.MoveToScreenPoint(wf3.SurfaceCenterX, wf3.SurfaceCenterY);
                Thread.Sleep(90);
                long offBtnOff = ScrollLogReader.MarkOffset();
                double yB0 = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 6, 30);
                Thread.Sleep(850);
                double dYBtnOff = target.GetState().ScrollTop - yB0;
                ScrollLogMetrics mBtnOff = ScrollLogReader.ReadSince(offBtnOff);

                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot nf3 = target.Focus();
                mouse.MoveToScreenPoint(nf3.SurfaceCenterX, nf3.SurfaceCenterY);
                Thread.Sleep(90);
                mouse.ClickButton(VhfMouseClient.BtnX1, 45, 120);
                Thread.Sleep(250);
                QaTargetSnapshot stNoBtn = target.GetState();

                bool gamingExactNotches = AreAllNegativeNotches(stGaming.W32WheelDeltas);
                bool noScrollExactNotches = AreAllNegativeNotches(stNoScroll.W32WheelDeltas);

                r.Metrics["gamingPausedLog"] = pausedLog;
                r.Metrics["gamingResumedLog"] = resumedLog;
                r.Metrics["gamingWheelSum"] = stGaming.W32WheelDeltaSum;
                r.Metrics["resumedPtpDeltaY"] = dYResumed;
                r.Metrics["enableScrollFalse_wheelSum"] = stNoScroll.W32WheelDeltaSum;
                r.Metrics["enableScrollFalse_ctrlC"] = stNoScroll.W32CtrlC;
                r.Metrics["enableButtonsFalse_ptpDeltaY"] = dYBtnOff;
                r.Metrics["enableButtonsFalse_x1Native"] = stNoBtn.W32X1Down + "/" + stNoBtn.W32X1Up;
                r.Metrics["enableButtonsFalse_ctrlC"] = stNoBtn.W32CtrlC;

                if (!pausedLog || !resumedLog)
                    throw new Exception(string.Format("ToggleMmf gaming mode log missing: paused={0} resumed={1}", pausedLog, resumedLog));
                if (stGaming.W32WheelDeltaSum != -480 || !gamingExactNotches)
                    throw new Exception(string.Format("Gaming Mode did not pass raw native wheel: sum={0} exact={1}", stGaming.W32WheelDeltaSum, gamingExactNotches));
                if (dYResumed <= 20.0 || !mResumed.Routes.Contains("PTP"))
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "PTP scroll did not resume after unpausing Gaming Mode: dY={0:0.#}", dYResumed));
                if (stNoScroll.W32WheelDeltaSum != -360 || !noScrollExactNotches || stNoScroll.W32CtrlC < 1)
                    throw new Exception(string.Format("EnableScroll=false check failed: wheelSum={0} exact={1} ctrlC={2}", stNoScroll.W32WheelDeltaSum, noScrollExactNotches, stNoScroll.W32CtrlC));
                if (dYBtnOff <= 20.0 || !mBtnOff.Routes.Contains("PTP") || stNoBtn.W32X1Down < 1 || stNoBtn.W32X1Up < 1 || stNoBtn.W32CtrlC != 0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "EnableButtons=false check failed: dY={0:0.#} x1={1}/{2} ctrlC={3}", dYBtnOff, stNoBtn.W32X1Down, stNoBtn.W32X1Up, stNoBtn.W32CtrlC));

                return string.Format(CultureInfo.InvariantCulture,
                    "ToggleMmf raw={0}->PTP dY={1:0.#} | ScrollOff raw={2}+Copy={3} | ButtonsOff PTP dY={4:0.#}+X1Native({5}/{6})",
                    stGaming.W32WheelDeltaSum, dYResumed, stNoScroll.W32WheelDeltaSum, stNoScroll.W32CtrlC, dYBtnOff, stNoBtn.W32X1Down, stNoBtn.W32X1Up);
            });

            // F6: RightClickDrag Opt-In & ModTap Primary-Button Layer
            report.RunTest("Suite5", "F6", "RightClickDrag Opt-In (Click Native vs Drag Pan) & ModTap Primary-Button Layer", delegate(QaTestResult r)
            {
                // Part 1: RightClickDragEnabled=true + Button 2 DragAction=SmoothPanScroll(2)
                QaScenarioConfig cfg1 = QaScenarioConfig.CreateBaseline();
                cfg1.RightClickDragEnabled = true;
                cfg1.LockPointerDuringDrag = true;
                cfg1.Smoothness = 2;
                cfg1.AddButton(2, "Right Click", 1, 0, 2); // Click=DefaultPassThrough(1), Drag=SmoothPanScroll(2)
                ConfigIniHelper.WriteScenarioConfig(cfg1);
                bridge.Restart(false);

                // 1a. Clean Right-Click delivers native WM_RBUTTONDOWN / WM_RBUTTONUP
                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot nf = target.Focus();
                mouse.MoveToScreenPoint(nf.SurfaceCenterX, nf.SurfaceCenterY);
                Thread.Sleep(90);
                mouse.ClickButton(VhfMouseClient.BtnRight, 45, 120);
                Thread.Sleep(250);
                QaTargetSnapshot stRClick = target.GetState();

                // 1b. Right-Click + Drag pans without firing WM_RBUTTONUP
                target.SetMode("webview");
                target.Reset(1000, 2500);
                QaTargetSnapshot wf = target.Focus();
                mouse.MoveToScreenPoint(wf.SurfaceCenterX, wf.SurfaceCenterY);
                Thread.Sleep(90);
                double yPan0 = target.GetState().ScrollTop;
                mouse.Drag(VhfMouseClient.BtnRight, 0, -140, 14, 14, 30, 30);
                Thread.Sleep(550);
                QaTargetSnapshot stRDrag = target.GetState();
                double panMove = Math.Abs(stRDrag.ScrollTop - yPan0);

                // Also confirm Right-Click + Drag on Native surface emits ZERO WM_RBUTTONUP
                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot nfDrag = target.Focus();
                mouse.MoveToScreenPoint(nfDrag.SurfaceCenterX, nfDrag.SurfaceCenterY);
                Thread.Sleep(90);
                mouse.Drag(VhfMouseClient.BtnRight, 0, -120, 12, 14, 30, 30);
                Thread.Sleep(300);
                QaTargetSnapshot stRDragNative = target.GetState();

                // Part 2: ModTapEnabled=true (ModTapButtonId=4, ModTapLeftClickAction=Copy)
                QaScenarioConfig cfg2 = QaScenarioConfig.CreateBaseline();
                cfg2.ModTapEnabled = true;
                cfg2.ModTapButtonId = 4;
                cfg2.ModTapLeftClickAction = 17; // Copy (Ctrl+C)
                cfg2.AddButton(4, "Back Button", 1, 0, 0);
                ConfigIniHelper.WriteScenarioConfig(cfg2);
                bridge.Restart(false);

                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot nfMod = target.Focus();
                mouse.MoveToScreenPoint(nfMod.SurfaceCenterX, nfMod.SurfaceCenterY);
                Thread.Sleep(90);

                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(55);
                    mouse.ClickButton(VhfMouseClient.BtnLeft, 45, 70);
                    Thread.Sleep(50);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }
                Thread.Sleep(300);
                QaTargetSnapshot stModTap = target.GetState();
                bool ctrlStuck = QaWin32.IsKeyDown(QaWin32.VK_CONTROL);

                r.Metrics["rclick_downUp"] = stRClick.W32RButtonDown + "/" + stRClick.W32RButtonUp;
                r.Metrics["rdrag_panMovePx"] = panMove;
                r.Metrics["rdrag_nativeRBtnUp"] = stRDragNative.W32RButtonUp;
                r.Metrics["modTap_ctrlC"] = stModTap.W32CtrlC;
                r.Metrics["modTap_x1Native"] = stModTap.W32X1Down + "/" + stModTap.W32X1Up;
                r.Metrics["ctrlStuck"] = ctrlStuck;

                if (stRClick.W32RButtonDown < 1 || stRClick.W32RButtonUp < 1)
                    throw new Exception(string.Format("RightClickDrag clean right-click did not emit native WM_RBUTTON: {0}/{1}", stRClick.W32RButtonDown, stRClick.W32RButtonUp));
                if (panMove <= 20.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "RightClickDrag SmoothPanScroll did not pan: dY={0:0.#}px", panMove));
                if (stRDragNative.W32RButtonUp != 0)
                    throw new Exception("RightClickDrag leaked WM_RBUTTONUP during drag: count=" + stRDragNative.W32RButtonUp);
                if (stModTap.W32CtrlC < 1 || ctrlStuck)
                    throw new Exception(string.Format("ModTap X1+LeftClick Copy failed: ctrlC={0} ctrlStuck={1}", stModTap.W32CtrlC, ctrlStuck));

                return string.Format(CultureInfo.InvariantCulture,
                    "RightClick native={0}/{1}, RightDrag pan={2:0.#}px (0 leaked RBtnUp), ModTap X1+LClick Ctrl+C={3}",
                    stRClick.W32RButtonDown, stRClick.W32RButtonUp, panMove, stModTap.W32CtrlC);
            });

            // F7: Per-App Sparse Button Overrides + 3-State Scroll Direction + ProfileManager + JSON Import/Export
            report.RunTest("Suite5", "F7", "Per-App Sparse Button Overrides + 3-State ScrollDir + ProfileManager & JSON Round-Trip", delegate(QaTestResult r)
            {
                // Part 1: Live virtual-mouse per-app 3-state ScrollDirectionOverride + sparse button override
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.InvertScroll = false;
                cfg.Smoothness = 1;
                cfg.Speed = 2;
                cfg.AddButton(4, "Back Button", 17, 0, 0); // Global Back click = Copy (Ctrl+C)

                QaAppRuleSpec ruleTarget = new QaAppRuleSpec();
                ruleTarget.ProcessName = "MmfQaTarget.exe";
                ruleTarget.Mode = 0; // Ptp
                ruleTarget.ScrollDirectionOverride = 2; // ForceInverted
                QaButtonSpec ovBack = new QaButtonSpec();
                ovBack.ButtonId = 4;
                ovBack.DisplayName = "Back Button";
                ovBack.ClickAction = 18; // Override Back click -> Paste (Ctrl+V) ONLY in MmfQaTarget!
                ruleTarget.ButtonOverrides.Add(ovBack);
                cfg.AppRules.Add(ruleTarget);

                QaAppRuleSpec ruleOther = new QaAppRuleSpec();
                ruleOther.ProcessName = "MmfQaOther.exe";
                ruleOther.Mode = 0; // Ptp
                ruleOther.ScrollDirectionOverride = 1; // ForceNormal (inherits global Back=Copy)
                cfg.AppRules.Add(ruleOther);

                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                // Side-by-side non-overlapping placement for target and otherTarget
                target.SetBounds(60, 100, 560, 480);
                otherTarget.SetBounds(650, 100, 560, 480);

                // 1a. Scroll direction check on WebView2
                target.SetMode("webview");
                otherTarget.SetMode("webview");
                target.Reset(1000, 2000);
                otherTarget.Reset(1000, 2000);

                QaTargetSnapshot tFocus = target.Focus();
                mouse.MoveToScreenPoint(tFocus.SurfaceCenterX, tFocus.SurfaceCenterY);
                Thread.Sleep(120);
                double tY0 = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 6, 30);
                Thread.Sleep(850);
                double tDy = target.GetState().ScrollTop - tY0; // ForceInverted: -120 scrolls UP (< 0)

                QaTargetSnapshot oFocus = otherTarget.Focus();
                mouse.MoveToScreenPoint(oFocus.SurfaceCenterX, oFocus.SurfaceCenterY);
                Thread.Sleep(120);
                double oY0 = otherTarget.GetState().ScrollTop;
                mouse.WheelStream(-120, 6, 30);
                Thread.Sleep(850);
                double oDy = otherTarget.GetState().ScrollTop - oY0; // ForceNormal: -120 scrolls DOWN (> 0)

                // 1b. Per-app sparse button override check on Native mode
                target.SetMode("native");
                otherTarget.SetMode("native");
                target.Reset(1000, 2000);
                otherTarget.Reset(1000, 2000);

                QaTargetSnapshot tn = target.Focus();
                mouse.MoveToScreenPoint(tn.SurfaceCenterX, tn.SurfaceCenterY);
                Thread.Sleep(120);
                mouse.ClickButton(VhfMouseClient.BtnX1, 45, 120);
                Thread.Sleep(250);
                QaTargetSnapshot stTargetBtn = target.GetState();

                QaTargetSnapshot on = otherTarget.Focus();
                mouse.MoveToScreenPoint(on.SurfaceCenterX, on.SurfaceCenterY);
                Thread.Sleep(120);
                mouse.ClickButton(VhfMouseClient.BtnX1, 45, 120);
                Thread.Sleep(250);
                QaTargetSnapshot stOtherBtn = otherTarget.GetState();

                // Part 2: ProfileManager save/list/load/delete + ExportToJson/ImportFromJson round-trip
                string tmpProfileName = "QaTmpProfile";
                string tmpJsonPath = Path.Combine(Path.GetTempPath(), "mmf_qa_tmp_profile_" + Process.GetCurrentProcess().Id + ".json");
                bool profileRoundTripOk = false;
                bool jsonRoundTripOk = false;
                bool profileDeletedCleanly = false;

                Assembly bridgeAsm = Assembly.LoadFrom(bridge.ExePath);
                Type cfgType = bridgeAsm.GetType("MmfWinBridge.MmfConfig", true);
                Type pmType = bridgeAsm.GetType("MmfWinBridge.ProfileManager", true);
                Type ruleType = bridgeAsm.GetType("MmfWinBridge.PerAppRule", true);
                Type btnType = bridgeAsm.GetType("MmfWinBridge.ButtonRemap", true);
                Type actEnum = bridgeAsm.GetType("MmfWinBridge.RemapAction", true);

                object pm = Activator.CreateInstance(pmType);
                try
                {
                    object testCfg = cfgType.GetMethod("CreateDefault").Invoke(null, null);
                    cfgType.GetField("SpeedScale").SetValue(testCfg, 2.75);
                    cfgType.GetField("EnableScroll").SetValue(testCfg, false);
                    cfgType.GetField("RightClickDragEnabled").SetValue(testCfg, true);
                    cfgType.GetField("ModTapEnabled").SetValue(testCfg, true);
                    cfgType.GetField("ModTapButtonId").SetValue(testCfg, 4);
                    cfgType.GetField("ClickHoldMs").SetValue(testCfg, 310);

                    object customRule = Activator.CreateInstance(ruleType);
                    ruleType.GetField("ProcessName").SetValue(customRule, "MmfQaTarget.exe");
                    ruleType.GetMethod("SetScrollDirectionOverride").Invoke(customRule, new object[] { 2 });
                    object ovBtn = Activator.CreateInstance(btnType);
                    btnType.GetField("ButtonId").SetValue(ovBtn, 4);
                    btnType.GetField("DisplayName").SetValue(ovBtn, "Back Button");
                    btnType.GetField("ClickAction").SetValue(ovBtn, Enum.ToObject(actEnum, 18));
                    btnType.GetField("DoubleClickAction").SetValue(ovBtn, Enum.ToObject(actEnum, 45));
                    btnType.GetField("DoubleClickShortcutVk").SetValue(ovBtn, 0x4B);
                    btnType.GetField("DoubleClickShortcutMods").SetValue(ovBtn, 2);
                    btnType.GetField("HoldAction").SetValue(ovBtn, Enum.ToObject(actEnum, 17));
                    IList ovList = (IList)ruleType.GetField("ButtonOverrides").GetValue(customRule);
                    ovList.Add(ovBtn);
                    IList rulesList = (IList)cfgType.GetField("AppRules").GetValue(testCfg);
                    rulesList.Add(customRule);

                    bool saved = (bool)pmType.GetMethod("SaveProfile").Invoke(pm, new object[] { tmpProfileName, testCfg });
                    IList profiles = (IList)pmType.GetMethod("ListProfiles").Invoke(pm, null);
                    bool listed = false;
                    for (int i = 0; i < profiles.Count; i++)
                    {
                        if (string.Equals(profiles[i] as string, tmpProfileName, StringComparison.OrdinalIgnoreCase))
                        {
                            listed = true;
                            break;
                        }
                    }

                    object[] loadArgs = new object[] { tmpProfileName, null };
                    bool loadedOk = (bool)pmType.GetMethod("LoadProfile").Invoke(pm, loadArgs);
                    object loadedCfg = loadArgs[1];
                    if (saved && listed && loadedOk && loadedCfg != null)
                    {
                        double lSpeed = (double)cfgType.GetField("SpeedScale").GetValue(loadedCfg);
                        bool lEnScroll = (bool)cfgType.GetField("EnableScroll").GetValue(loadedCfg);
                        bool lRcd = (bool)cfgType.GetField("RightClickDragEnabled").GetValue(loadedCfg);
                        bool lMt = (bool)cfgType.GetField("ModTapEnabled").GetValue(loadedCfg);
                        int lHoldMs = (int)cfgType.GetField("ClickHoldMs").GetValue(loadedCfg);
                        profileRoundTripOk = (Math.Abs(lSpeed - 2.75) < 0.01) && !lEnScroll && lRcd && lMt && lHoldMs == 310;
                    }

                    // JSON ExportToJson / ImportFromJson + file ExportProfileJson / ImportProfileJson round-trip
                    string json = (string)cfgType.GetMethod("ExportToJson").Invoke(testCfg, null);
                    object[] impArgs = new object[] { json, null };
                    object impCfg = cfgType.GetMethod("ImportFromJson").Invoke(null, impArgs);
                    string impErr = impArgs[1] as string;

                    bool exportedFile = (bool)pmType.GetMethod("ExportProfileJson").Invoke(pm, new object[] { testCfg, tmpJsonPath });
                    object[] impFileArgs = new object[] { tmpJsonPath, null, null };
                    bool impFileOk = (bool)pmType.GetMethod("ImportProfileJson").Invoke(pm, impFileArgs);
                    object impFileCfg = impFileArgs[1];

                    if (!string.IsNullOrEmpty(json) && impCfg != null && string.IsNullOrEmpty(impErr)
                        && exportedFile && impFileOk && impFileCfg != null)
                    {
                        double jSpeed = (double)cfgType.GetField("SpeedScale").GetValue(impFileCfg);
                        bool jRcd = (bool)cfgType.GetField("RightClickDragEnabled").GetValue(impFileCfg);
                        bool jMt = (bool)cfgType.GetField("ModTapEnabled").GetValue(impFileCfg);
                        object effBtn = cfgType.GetMethod("GetEffectiveButtonRemap").Invoke(impFileCfg, new object[] { "MmfQaTarget.exe", 4 });
                        int effClick = effBtn != null ? Convert.ToInt32(btnType.GetField("ClickAction").GetValue(effBtn), CultureInfo.InvariantCulture) : -1;
                        int effDblVk = effBtn != null ? (int)btnType.GetField("DoubleClickShortcutVk").GetValue(effBtn) : -1;
                        jsonRoundTripOk = (Math.Abs(jSpeed - 2.75) < 0.01) && jRcd && jMt && effClick == 18 && effDblVk == 0x4B;
                    }
                }
                finally
                {
                    try
                    {
                        pmType.GetMethod("DeleteProfile").Invoke(pm, new object[] { tmpProfileName });
                        bool stillExists = (bool)pmType.GetMethod("ProfileExists").Invoke(pm, new object[] { tmpProfileName });
                        profileDeletedCleanly = !stillExists;
                    }
                    catch (Exception)
                    {
                    }
                    try
                    {
                        if (File.Exists(tmpJsonPath)) File.Delete(tmpJsonPath);
                    }
                    catch (Exception)
                    {
                    }
                }

                r.Metrics["target_ForceInverted_dY"] = tDy;
                r.Metrics["other_ForceNormal_dY"] = oDy;
                r.Metrics["target_override_ctrlV"] = stTargetBtn.W32CtrlV;
                r.Metrics["target_override_ctrlC"] = stTargetBtn.W32CtrlC;
                r.Metrics["other_inherit_ctrlC"] = stOtherBtn.W32CtrlC;
                r.Metrics["other_inherit_ctrlV"] = stOtherBtn.W32CtrlV;
                r.Metrics["profileRoundTripOk"] = profileRoundTripOk;
                r.Metrics["jsonRoundTripOk"] = jsonRoundTripOk;
                r.Metrics["profileDeletedCleanly"] = profileDeletedCleanly;

                if (tDy >= -20.0 || oDy <= 20.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "3-state per-app scroll direction failed: Target(ForceInv) dY={0:0.#}, Other(ForceNorm) dY={1:0.#}", tDy, oDy));
                if (stTargetBtn.W32CtrlV < 1 || stTargetBtn.W32CtrlC != 0)
                    throw new Exception(string.Format("Per-app sparse button override failed on Target: ctrlV={0} ctrlC={1}", stTargetBtn.W32CtrlV, stTargetBtn.W32CtrlC));
                if (stOtherBtn.W32CtrlC < 1 || stOtherBtn.W32CtrlV != 0)
                    throw new Exception(string.Format("Global button inheritance failed on Other: ctrlC={0} ctrlV={1}", stOtherBtn.W32CtrlC, stOtherBtn.W32CtrlV));
                if (!profileRoundTripOk || !jsonRoundTripOk || !profileDeletedCleanly)
                    throw new Exception(string.Format("ProfileManager/JSON round-trip failed: profile={0} json={1} deleted={2}",
                        profileRoundTripOk, jsonRoundTripOk, profileDeletedCleanly));

                return string.Format(CultureInfo.InvariantCulture,
                    "Target ForceInv dY={0:0.#}+Paste={1}, Other ForceNorm dY={2:0.#}+Copy={3}, ProfileManager+JSON round-trip OK (QaTmpProfile deleted)",
                    tDy, stTargetBtn.W32CtrlV, oDy, stOtherBtn.W32CtrlC);
            });

            // F8: RotateZoom Fling Continuity, Deceleration Tail & Shift 90-deg Snap Recovery
            report.RunTest("Suite5", "F8", "RotateZoom Fling Continuity, Deceleration Tail & Shift 90-deg Snap Recovery", delegate(QaTestResult r)
            {
                // ---- Part 0 (In-process deterministic verification of PinchManual fling tail & in-place SnapRotate90) ----
                int inProcPostFrames = 0;
                int inProcSubHalfTailFrames = 0;
                int inProcPrematureLifts = 0;
                long inProcFlingMs = 0;
                bool inProcActiveAtRelease = false;
                bool inProcEndedClean = false;
                bool inProcSnapKeptActive = false;
                bool inProcSnapZeroMidLift = false;
                double inProcSnapAngleDeg = 0.0;
                double inProcResumeAngleDeg = 0.0;
                double inProcResumeHalfSepGain = 0.0;

                using (RecordingPtpTransport rec = new RecordingPtpTransport())
                using (PtpGestureSession gs = new PtpGestureSession(rec, null))
                using (DragInertiaEngine rzEng = new DragInertiaEngine())
                using (ManualResetEvent flingDone = new ManualResetEvent(false))
                {
                    rzEng.SetFixedMacOsDragLaw(true);
                    if (!gs.BeginRotateZoom())
                        throw new Exception("In-process BeginRotateZoom failed");

                    for (int i = 0; i < 10; i++)
                    {
                        double sdx, sdy;
                        rzEng.TrackDelta(0.0, -12.0, out sdx, out sdy);
                        gs.UpdateRotateZoom(-sdy * 28.0, sdx * 0.125);
                        Thread.Sleep(8);
                    }

                    int framesAtRel = rec.FrameCount;
                    inProcActiveAtRelease = gs.IsActive;

                    int subHalfCount = 0;
                    Stopwatch swInProc = Stopwatch.StartNew();
                    bool launched = rzEng.StartFling(1.0,
                        delegate(double fx, double fy)
                        {
                            double mag = Math.Sqrt(fx * fx + fy * fy);
                            if (mag > 1e-4 && mag < 0.5)
                            {
                                Interlocked.Increment(ref subHalfCount);
                            }
                            gs.UpdateRotateZoom(-fy * 28.0, 0.0);
                        },
                        delegate()
                        {
                            gs.EndRotateZoom();
                            try { flingDone.Set(); } catch (ObjectDisposedException) { }
                        });

                    if (!launched)
                        throw new Exception("In-process RotateZoom StartFling did not launch");

                    bool signaled = flingDone.WaitOne(1800);
                    swInProc.Stop();
                    inProcFlingMs = swInProc.ElapsedMilliseconds;
                    bool idleAfter = WaitForConditionMs(delegate() { return !gs.IsActive; }, 400);
                    inProcEndedClean = signaled && idleAfter;
                    inProcSubHalfTailFrames = subHalfCount;

                    List<RecordedPtpFrame> fFrames = rec.SnapshotFrames();
                    inProcPostFrames = fFrames.Count - framesAtRel;
                    for (int i = framesAtRel; i < fFrames.Count - 1; i++)
                    {
                        if (fFrames[i].Count == 0) inProcPrematureLifts++;
                    }
                    bool finalEmpty = fFrames.Count > 0 && fFrames[fFrames.Count - 1].Count == 0;
                    if (!finalEmpty) inProcEndedClean = false;

                    // In-process Part 2: SnapRotate90 in-place during active PinchManual -> resume continuous RotateZoom
                    rec.Reset();
                    if (!gs.BeginRotateZoom())
                        throw new Exception("In-process BeginRotateZoom (snap test) failed");
                    Thread.Sleep(35);
                    gs.SnapRotate90(1);
                    Thread.Sleep(180);

                    inProcSnapKeptActive = gs.IsActive;
                    List<RecordedPtpFrame> snapFrames = rec.SnapshotFrames();
                    int midLifts = 0;
                    double totalAngleSnap = 0.0;
                    double prevAng = 0.0;
                    bool havePrevAng = false;
                    double halfSepBeforeResume = 0.0;
                    for (int i = 0; i < snapFrames.Count; i++)
                    {
                        if (snapFrames[i].Count == 0) midLifts++;
                        if (snapFrames[i].Count == 2 && snapFrames[i].TipDown)
                        {
                            if (havePrevAng) totalAngleSnap += UnwrapAngleDeltaDeg(prevAng, snapFrames[i].AngleDeg);
                            prevAng = snapFrames[i].AngleDeg;
                            havePrevAng = true;
                            halfSepBeforeResume = snapFrames[i].HalfSepHid;
                        }
                    }
                    inProcSnapZeroMidLift = (midLifts == 0);
                    inProcSnapAngleDeg = totalAngleSnap;

                    int resumeStartIdx = snapFrames.Count;
                    gs.UpdateRotateZoom(2400.0, 20.0);
                    Thread.Sleep(160);
                    gs.EndRotateZoom();
                    bool snapIdle = WaitForConditionMs(delegate() { return !gs.IsActive; }, 400);

                    List<RecordedPtpFrame> allSnapFrames = rec.SnapshotFrames();
                    double resumeAngle = totalAngleSnap;
                    double maxHalfSepAfter = halfSepBeforeResume;
                    for (int i = resumeStartIdx; i < allSnapFrames.Count - 1; i++)
                    {
                        if (allSnapFrames[i].Count == 0) inProcSnapZeroMidLift = false;
                        if (allSnapFrames[i].Count == 2 && allSnapFrames[i].TipDown)
                        {
                            if (havePrevAng) resumeAngle += UnwrapAngleDeltaDeg(prevAng, allSnapFrames[i].AngleDeg);
                            prevAng = allSnapFrames[i].AngleDeg;
                            havePrevAng = true;
                            if (allSnapFrames[i].HalfSepHid > maxHalfSepAfter) maxHalfSepAfter = allSnapFrames[i].HalfSepHid;
                        }
                    }
                    inProcResumeAngleDeg = resumeAngle;
                    inProcResumeHalfSepGain = maxHalfSepAfter - halfSepBeforeResume;
                    bool snapFinalEmpty = snapIdle && allSnapFrames.Count > 0 && allSnapFrames[allSnapFrames.Count - 1].Count == 0;
                    if (!snapFinalEmpty) inProcSnapKeptActive = false;
                }

                // ---- Live E2E via MmfVhfMouse + MmfWinBridge + MmfVhfPtp + MmfQaTarget ----
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.LockPointerDuringDrag = true;
                cfg.Smoothness = 2;
                cfg.InertiaStrength = 1.0;
                cfg.AddButton(4, "Back Button", 1, 0, 34); // X1 Drag = RotateZoom (34)
                ConfigIniHelper.WriteScenarioConfig(cfg);

                bool usingVhfPtp = IsUsingVhfPtpBackend(bridge);
                MmfPtpStateSnapshot ptp0 = new MmfPtpStateSnapshot();
                int err0 = 0;
                bool read0 = usingVhfPtp && ReadPtpStateWithBridgeStopped(bridge, out ptp0, out err0);
                bridge.Restart(false);
                usingVhfPtp = string.Equals(bridge.ActivePtpBackend, "MmfVhfPtp", StringComparison.OrdinalIgnoreCase);

                target.SetBounds(160, 100, 780, 600);
                target.SetMode("webview");
                target.Reset(1000, 2000);
                QaTargetSnapshot tf = target.Focus();
                double dpi = QaWin32.GetWindowDpiScale(new IntPtr(tf.Hwnd));
                if (dpi < 1.0) dpi = 1.0;
                int flickMagPx = (int)Math.Round(Math.Max(70.0, 55.0 * dpi));
                int snapDragPx = (int)Math.Round(820.0 * dpi);

                // Part 1a: Control dwell drag (> 80 ms motionless dwell -> StartFling returns false, lifts at release)
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(90);
                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(35);
                    mouse.MoveRelative(0, -flickMagPx, 7, 8);
                    Thread.Sleep(130);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }
                Thread.Sleep(250);

                MmfPtpStateSnapshot ptpAfterDwell;
                int errDwell;
                bool readDwell = ReadPtpStateWithBridgeStopped(bridge, out ptpAfterDwell, out errDwell);

                // Part 1b: Brisk vertical RotateZoom flick (0 ms dwell -> continuous PinchManual fling tail)
                bridge.Restart(false);
                target.SetMode("webview");
                target.Reset(1000, 2000);
                tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(90);

                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(35);
                    mouse.MoveRelative(0, -flickMagPx, 7, 8);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }
                Stopwatch swLiveFling = Stopwatch.StartNew();
                QaTargetSnapshot stRel = target.GetState();
                double zAtRelease = stRel.ZoomScale;
                int cwAtRelease = stRel.WebViewCtrlWheelCount;
                double zMax = zAtRelease;
                int cwMax = cwAtRelease;
                double zPrev = zAtRelease;
                int cwPrev = cwAtRelease;
                long lastZoomChangeMs = 0;

                while (swLiveFling.ElapsedMilliseconds < 1800)
                {
                    Thread.Sleep(40);
                    QaTargetSnapshot curSt = target.GetState();
                    long elapsed = swLiveFling.ElapsedMilliseconds;
                    if (curSt.ZoomScale > zMax) zMax = curSt.ZoomScale;
                    if (curSt.WebViewCtrlWheelCount > cwMax) cwMax = curSt.WebViewCtrlWheelCount;
                    if (Math.Abs(curSt.ZoomScale - zPrev) > 0.005 || curSt.WebViewCtrlWheelCount != cwPrev)
                    {
                        lastZoomChangeMs = elapsed;
                        zPrev = curSt.ZoomScale;
                        cwPrev = curSt.WebViewCtrlWheelCount;
                    }
                    if (elapsed >= 1350 && (elapsed - lastZoomChangeMs) >= 260)
                    {
                        break;
                    }
                }
                bool liveSettledWithinLimit = (lastZoomChangeMs <= 1750);

                MmfPtpStateSnapshot ptpAfterZoomFling;
                int errZoomFling;
                bool readZoomFling = ReadPtpStateWithBridgeStopped(bridge, out ptpAfterZoomFling, out errZoomFling);

                // Part 1c: Brisk horizontal RotateZoom flick (verifies Rotate fling also holds PinchManual alive)
                bridge.Restart(false);
                target.SetMode("webview");
                target.Reset(1000, 2000);
                tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(90);

                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(35);
                    mouse.MoveRelative(flickMagPx, 0, 7, 8);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }
                Thread.Sleep(1500);

                MmfPtpStateSnapshot ptpAfterRotFling;
                int errRotFling;
                bool readRotFling = ReadPtpStateWithBridgeStopped(bridge, out ptpAfterRotFling, out errRotFling);

                // Part 2: Live Shift 90-deg Snap -> Release Shift while X1 held -> Seamless Continuous Resume
                bridge.Restart(false);
                target.SetMode("webview");
                target.Reset(1000, 2000);
                tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(90);

                double zBeforeResume = 1.0;
                int cwBeforeResume = 0;
                double zAfterResume = 1.0;
                int cwAfterResume = 0;
                bool shiftPressed = false;
                try
                {
                    QaWin32.SendKey(QaWin32.VK_SHIFT, false, false);
                    shiftPressed = true;
                    Thread.Sleep(35);

                    mouse.ButtonDown(VhfMouseClient.BtnX1);
                    try
                    {
                        Thread.Sleep(35);
                        mouse.MoveRelative(snapDragPx, 0, 24, 10);
                        Thread.Sleep(160);

                        // Release Shift while keeping X1 held -> continuous RotateZoom MUST resume seamlessly!
                        QaWin32.SendKey(QaWin32.VK_SHIFT, true, false);
                        shiftPressed = false;
                        Thread.Sleep(45);

                        QaTargetSnapshot preRes = target.GetState();
                        zBeforeResume = preRes.ZoomScale;
                        cwBeforeResume = preRes.WebViewCtrlWheelCount;

                        // Drag vertically UP to verify continuous Zoom resumes on the live session
                        mouse.MoveRelative(0, -(int)Math.Round(120.0 * dpi), 14, 12);
                        Thread.Sleep(180);
                        QaTargetSnapshot postRes = target.GetState();
                        zAfterResume = postRes.ZoomScale;
                        cwAfterResume = postRes.WebViewCtrlWheelCount;

                        // Exercise continuous horizontal rotate + zoom back down, then dwell to settle cleanly
                        mouse.MoveRelative((int)Math.Round(70.0 * dpi), 0, 8, 10);
                        Thread.Sleep(40);
                        mouse.MoveRelative(0, (int)Math.Round(120.0 * dpi), 12, 12);
                        Thread.Sleep(120);
                    }
                    finally
                    {
                        mouse.ButtonUp(VhfMouseClient.BtnX1);
                    }
                }
                finally
                {
                    if (shiftPressed) QaWin32.SendKey(QaWin32.VK_SHIFT, true, false);
                }
                Thread.Sleep(300);

                bool shiftStuck = QaWin32.IsKeyDown(QaWin32.VK_SHIFT);
                VhfMouseClient.POINT pBeforeFree = VhfMouseClient.GetCursorPosition();
                mouse.MoveRelative(40, 0, 6, 8);
                Thread.Sleep(50);
                VhfMouseClient.POINT pAfterFree = VhfMouseClient.GetCursorPosition();
                int freeDx = Math.Abs(pAfterFree.X - pBeforeFree.X);

                // Verify zero stuck contacts by immediately running a normal PTP wheel scroll
                target.Reset(1000, 2000);
                tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                long offPostScroll = ScrollLogReader.MarkOffset();
                double yPost0 = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 4, 35);
                Thread.Sleep(650);
                double postScrollDy = Math.Abs(target.GetState().ScrollTop - yPost0);
                ScrollLogMetrics mPostScroll = ScrollLogReader.ReadSince(offPostScroll);
                int bridgePid = bridge.CurrentPid;

                MmfPtpStateSnapshot ptpEnd;
                int errEnd;
                bool readEnd = ReadPtpStateWithBridgeStopped(bridge, out ptpEnd, out errEnd);

                uint reportsDwell = (read0 && readDwell && ptpAfterDwell.SubmittedReports >= ptp0.SubmittedReports)
                    ? (ptpAfterDwell.SubmittedReports - ptp0.SubmittedReports) : 0u;
                uint reportsZoomFling = (readDwell && readZoomFling && ptpAfterZoomFling.SubmittedReports >= ptpAfterDwell.SubmittedReports)
                    ? (ptpAfterZoomFling.SubmittedReports - ptpAfterDwell.SubmittedReports) : 0u;
                uint reportsRotFling = (readZoomFling && readRotFling && ptpAfterRotFling.SubmittedReports >= ptpAfterZoomFling.SubmittedReports)
                    ? (ptpAfterRotFling.SubmittedReports - ptpAfterZoomFling.SubmittedReports) : 0u;
                uint reportsPart2 = (readRotFling && readEnd && ptpEnd.SubmittedReports >= ptpAfterRotFling.SubmittedReports)
                    ? (ptpEnd.SubmittedReports - ptpAfterRotFling.SubmittedReports) : 0u;
                uint failedDelta = (read0 && readEnd && ptpEnd.FailedReports >= ptp0.FailedReports)
                    ? (ptpEnd.FailedReports - ptp0.FailedReports) : 999u;

                double livePostZoomGain = zMax - zAtRelease;
                int livePostCwGain = cwMax - cwAtRelease;
                bool livePostZoomActive = (livePostZoomGain > 0.03) || (livePostCwGain > 0);
                bool liveResumeWorked = (zAfterResume > zBeforeResume + 0.03) || (cwAfterResume > cwBeforeResume);

                r.Metrics["inProcActiveAtRelease"] = inProcActiveAtRelease;
                r.Metrics["inProcPostFrames"] = inProcPostFrames;
                r.Metrics["inProcSubHalfPxTailFrames"] = inProcSubHalfTailFrames;
                r.Metrics["inProcPrematureLifts"] = inProcPrematureLifts;
                r.Metrics["inProcFlingMs"] = inProcFlingMs;
                r.Metrics["inProcEndedClean"] = inProcEndedClean;
                r.Metrics["inProcSnapKeptActive"] = inProcSnapKeptActive;
                r.Metrics["inProcSnapZeroMidLift"] = inProcSnapZeroMidLift;
                r.Metrics["inProcSnapAngleDeg"] = inProcSnapAngleDeg;
                r.Metrics["inProcResumeAngleDeg"] = inProcResumeAngleDeg;
                r.Metrics["inProcResumeHalfSepGain"] = inProcResumeHalfSepGain;
                r.Metrics["ptpReportsDwell"] = reportsDwell;
                r.Metrics["ptpReportsZoomFling"] = reportsZoomFling;
                r.Metrics["ptpReportsRotFling"] = reportsRotFling;
                r.Metrics["ptpReportsPart2"] = reportsPart2;
                r.Metrics["ptpFailedDelta"] = failedDelta;
                r.Metrics["liveZoomAtRelease"] = zAtRelease;
                r.Metrics["liveZoomMax"] = zMax;
                r.Metrics["livePostZoomGain"] = livePostZoomGain;
                r.Metrics["livePostCwGain"] = livePostCwGain;
                r.Metrics["liveLastZoomChangeMs"] = lastZoomChangeMs;
                r.Metrics["liveResumeZoomBefore"] = zBeforeResume;
                r.Metrics["liveResumeZoomAfter"] = zAfterResume;
                r.Metrics["liveResumeCwGain"] = cwAfterResume - cwBeforeResume;
                r.Metrics["postScrollDy"] = postScrollDy;
                r.Metrics["freeMoveDx"] = freeDx;
                r.Metrics["shiftStuck"] = shiftStuck;

                if (!inProcActiveAtRelease || inProcPostFrames < 30 || inProcSubHalfTailFrames < 3
                    || inProcPrematureLifts != 0 || !inProcEndedClean || inProcFlingMs > 1800)
                    throw new Exception(string.Format(
                        "In-process RotateZoom fling continuity failed: activeRel={0} postFrames={1} sub0.5={2} preLift={3} clean={4} ms={5}",
                        inProcActiveAtRelease, inProcPostFrames, inProcSubHalfTailFrames, inProcPrematureLifts, inProcEndedClean, inProcFlingMs));
                if (!inProcSnapKeptActive || !inProcSnapZeroMidLift || inProcSnapAngleDeg < 75.0
                    || inProcResumeAngleDeg < inProcSnapAngleDeg + 12.0 || inProcResumeHalfSepGain < 150.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "In-process Shift 90-deg snap continuous resume failed: active={0} zeroMidLift={1} snapDeg={2:0.#} resDeg={3:0.#} sepGain={4:0.#}",
                        inProcSnapKeptActive, inProcSnapZeroMidLift, inProcSnapAngleDeg, inProcResumeAngleDeg, inProcResumeHalfSepGain));
                if (!livePostZoomActive || !liveSettledWithinLimit)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "Live RotateZoom post-release fling telemetry failed: z={0:0.##}->{1:0.##} cw=+{2} lastChangeMs={3}",
                        zAtRelease, zMax, livePostCwGain, lastZoomChangeMs));
                if (usingVhfPtp)
                {
                    if (!read0 || !readDwell || !readZoomFling || !readRotFling || !readEnd)
                        throw new Exception(string.Format("Failed to read MmfVhfPtp counters in F8: errs=({0},{1},{2},{3},{4})",
                            err0, errDwell, errZoomFling, errRotFling, errEnd));
                    if (failedDelta != 0 || ptpEnd.FailedReports != 0)
                        throw new Exception(string.Format("MmfVhfPtp reported failures in F8: total={0} delta={1}", ptpEnd.FailedReports, failedDelta));
                    if (reportsZoomFling <= reportsDwell + 25u)
                        throw new Exception(string.Format("RotateZoom zoom flick did not emit post-release PTP tail: dwell={0} flick={1}",
                            reportsDwell, reportsZoomFling));
                    if (reportsRotFling < 40u)
                        throw new Exception("RotateZoom horizontal rotate flick emitted too few PTP reports: " + reportsRotFling);
                }
                if (!liveResumeWorked)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "Live RotateZoom continuous resume after Shift release failed: z={0:0.##}->{1:0.##} cw={2}->{3}",
                        zBeforeResume, zAfterResume, cwBeforeResume, cwAfterResume));
                if (shiftStuck || freeDx < 10 || bridgePid <= 0)
                    throw new Exception(string.Format("Post-F8 state unclean: shiftStuck={0} freeDx={1} pid={2}", shiftStuck, freeDx, bridgePid));
                if (postScrollDy < 15.0 || mPostScroll.StuckWarnCount > 0 || mPostScroll.TotalIoctlFail > 0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "Post-F8 normal PTP scroll failed (possible stuck contact): dY={0:0.#} stuck={1} fail={2}",
                        postScrollDy, mPostScroll.StuckWarnCount, mPostScroll.TotalIoctlFail));

                return string.Format(CultureInfo.InvariantCulture,
                    "InProc postFrames={0} (sub0.5px={1}, {2}ms) | Live PTP dwell={3} vs zoomFling={4} rotFling={5} Failed=0 | Zoom {6:0.##}->{7:0.##} | ShiftSnap->Resume OK",
                    inProcPostFrames, inProcSubHalfTailFrames, inProcFlingMs, reportsDwell, reportsZoomFling, reportsRotFling, zAtRelease, zMax);
            });

            // F9: DragInertiaEngine macOS Law, 4x Brightness Multiplier & 250ms Scroll Zoom/Rotate Ease-Out
            report.RunTest("Suite5", "F9", "DragInertiaEngine macOS Law, 4x Brightness Multiplier & 250ms Scroll Zoom/Rotate Ease-Out", delegate(QaTestResult r)
            {
                // ---- Part 1: Direct deterministic DragInertiaEngine physics verification ----
                bool idleResetBlocked = false;
                bool midPauseResetNeg = false;
                bool rawEmaFlingOk = false;
                int rawTailSubHalfCount = 0;
                long rawFlingMs = 0;
                double rawFlingDist = 0.0;

                using (DragInertiaEngine eng = new DragInertiaEngine())
                {
                    eng.SetFixedMacOsDragLaw(true);

                    // 1a. 80ms idle cutoff cancels stale velocity
                    double trackCheckSum = 0.0;
                    for (int i = 0; i < 6; i++)
                    {
                        double odx, ody;
                        eng.TrackDelta(30.0, 0.0, out odx, out ody);
                        trackCheckSum += Math.Abs(odx) + Math.Abs(ody);
                        Thread.Sleep(8);
                    }
                    Thread.Sleep(105); // > 80ms MouseMovingMaxInterval
                    bool launchedStale = eng.StartFling(1.0, delegate(double fx, double fy) { }, null);
                    idleResetBlocked = (!launchedStale) && (trackCheckSum > 100.0);

                    // 1b. Mid-drag > 80ms pause resets EMA direction cleanly
                    for (int i = 0; i < 6; i++)
                    {
                        double odx, ody;
                        eng.TrackDelta(60.0, 0.0, out odx, out ody);
                        trackCheckSum += Math.Abs(odx) + Math.Abs(ody);
                        Thread.Sleep(8);
                    }
                    Thread.Sleep(105);
                    for (int i = 0; i < 2; i++)
                    {
                        double odx, ody;
                        eng.TrackDelta(-10.0, 0.0, out odx, out ody);
                        trackCheckSum += Math.Abs(odx) + Math.Abs(ody);
                        Thread.Sleep(8);
                    }
                    double dirSumX = 0.0;
                    using (ManualResetEvent dirDone = new ManualResetEvent(false))
                    {
                        bool launchedDir = eng.StartFling(1.0,
                            delegate(double fx, double fy) { dirSumX += fx; },
                            delegate() { try { dirDone.Set(); } catch (ObjectDisposedException) { } });
                        bool dirSignaled = launchedDir && dirDone.WaitOne(1800);
                        midPauseResetNeg = dirSignaled && (dirSumX < -5.0);
                    }

                    // 1c. Raw EMA (alpha=0.3) preserves exit speed >= 4.0 even below PrecisionThreshold (2.5 px),
                    // coasts smoothly to stopSpeed=1.5 with tail deltas < 0.5 px, and fires onFinished <= 1.55 s
                    bool precisionScaledOk = true;
                    for (int i = 0; i < 10; i++)
                    {
                        double odx, ody;
                        eng.TrackDelta(2.4, 0.0, out odx, out ody); // < 2.5 PrecisionThreshold
                        if (odx <= 0.0 || odx >= 2.4 || Math.Abs(ody) > 1e-9) precisionScaledOk = false;
                        Thread.Sleep(8);
                    }
                    int subHalf = 0;
                    double totalDist = 0.0;
                    using (ManualResetEvent rawDone = new ManualResetEvent(false))
                    {
                        Stopwatch swRaw = Stopwatch.StartNew();
                        bool launchedRaw = eng.StartFling(1.0,
                            delegate(double fx, double fy)
                            {
                                double m = Math.Sqrt(fx * fx + fy * fy);
                                totalDist += m;
                                if (m > 1e-4 && m < 0.5) Interlocked.Increment(ref subHalf);
                            },
                            delegate() { try { rawDone.Set(); } catch (ObjectDisposedException) { } });
                        bool rawSignaled = launchedRaw && rawDone.WaitOne(1700);
                        swRaw.Stop();
                        rawFlingMs = swRaw.ElapsedMilliseconds;
                        rawTailSubHalfCount = subHalf;
                        rawFlingDist = totalDist;
                        rawEmaFlingOk = precisionScaledOk && rawSignaled && (rawFlingMs <= 1550) && (subHalf >= 3) && (totalDist >= 10.0);
                    }
                }

                // 1d. Flywheel drag (_flywheelDrag = 0.96) is decoupled from scroll InertiaStrength (2.5 vs 0.5 < 2% diff)
                double fwDistHigh = 0.0;
                double fwDistLow = 0.0;
                double fwRelDiff = 1.0;
                using (DragInertiaEngine fwHigh = new DragInertiaEngine())
                using (DragInertiaEngine fwLow = new DragInertiaEngine())
                {
                    MmfConfig cfgHigh = MmfConfig.CreateDefault();
                    cfgHigh.Smoothness = SmoothnessPreset.High;
                    cfgHigh.InertiaStrength = 2.5;
                    fwHigh.ApplyConfig(cfgHigh);

                    MmfConfig cfgLow = MmfConfig.CreateDefault();
                    cfgLow.Smoothness = SmoothnessPreset.High;
                    cfgLow.InertiaStrength = 0.5;
                    fwLow.ApplyConfig(cfgLow);

                    object sumLockH = new object();
                    object sumLockL = new object();
                    fwHigh.StartFlywheel(delegate(double sx, double sy) { lock (sumLockH) { fwDistHigh += sx; } }, 10.0, 0.0, 0.0, 0.05);
                    fwLow.StartFlywheel(delegate(double sx, double sy) { lock (sumLockL) { fwDistLow += sx; } }, 10.0, 0.0, 0.0, 0.05);
                    fwHigh.ReleaseFlywheel();
                    fwLow.ReleaseFlywheel();

                    bool fwStopped = WaitForConditionMs(delegate() { return !fwHigh.IsFlywheelRunning && !fwLow.IsFlywheelRunning; }, 3000);
                    if (!fwStopped)
                        throw new Exception("Flywheel coast comparison did not finish within 3000ms");

                    double maxDist = Math.Max(fwDistHigh, fwDistLow);
                    fwRelDiff = maxDist > 1e-6 ? (Math.Abs(fwDistHigh - fwDistLow) / maxDist) : 1.0;
                }

                // 1e. MaxAnimationDurationSec = 1.5s cap terminates extreme velocity within <= 1.65 s
                long capElapsedMs = 0;
                bool capSignaled = false;
                using (DragInertiaEngine capEng = new DragInertiaEngine())
                using (ManualResetEvent capDone = new ManualResetEvent(false))
                {
                    capEng.SetFixedMacOsDragLaw(true);
                    Stopwatch swCap = Stopwatch.StartNew();
                    bool capStarted = capEng.StartFlingDirect(100000.0, 0.0,
                        delegate(double fx, double fy) { },
                        delegate() { try { capDone.Set(); } catch (ObjectDisposedException) { } });
                    capSignaled = capStarted && capDone.WaitOne(2000);
                    swCap.Stop();
                    capElapsedMs = swCap.ElapsedMilliseconds;
                }

                // ---- Part 2a: Deterministic 250ms TouchDriverCurve ease-out on PtpGestureSession (Zoom & Rotate) ----
                int inZoomMotionFrames = 0;
                double inZoomSpanMs = 0.0;
                double inZoomTotalMs = 0.0;
                bool inZoomEaseOut = false;
                int inRotMotionFrames = 0;
                double inRotSpanMs = 0.0;
                double inRotTotalMs = 0.0;
                bool inRotEaseOut = false;
                double inRotTotalDeg = 0.0;

                using (RecordingPtpTransport rec2 = new RecordingPtpTransport())
                using (PtpGestureSession gs2 = new PtpGestureSession(rec2, null))
                {
                    // Single 1-notch Zoom tick: rawDelta=120 * 12.0 = 1440.0
                    gs2.StepPinch(1440.0);
                    bool zoomIdle = WaitForConditionMs(delegate() { return !gs2.IsActive && rec2.FrameCount > 4; }, 900);
                    List<RecordedPtpFrame> zFrames = rec2.SnapshotFrames();
                    double firstSep = -1.0;
                    double prevSep = -1.0;
                    double firstMoveMs = -1.0;
                    double lastMoveMs = 0.0;
                    double midSep = -1.0;
                    double finalSep = -1.0;
                    for (int i = 0; i < zFrames.Count; i++)
                    {
                        if (zFrames[i].Count == 2 && zFrames[i].TipDown)
                        {
                            double sep = zFrames[i].HalfSepHid;
                            if (firstSep < 0.0) firstSep = sep;
                            if (prevSep >= 0.0 && Math.Abs(sep - prevSep) > 0.1)
                            {
                                inZoomMotionFrames++;
                                if (firstMoveMs < 0.0) firstMoveMs = zFrames[i].ElapsedMs;
                                lastMoveMs = zFrames[i].ElapsedMs;
                            }
                            prevSep = sep;
                            finalSep = sep;
                        }
                    }
                    inZoomSpanMs = (firstMoveMs >= 0.0) ? (lastMoveMs - firstMoveMs) : 0.0;
                    inZoomTotalMs = (zFrames.Count > 0) ? zFrames[zFrames.Count - 1].ElapsedMs : 9999.0;
                    double halfTimeMs = firstMoveMs + (inZoomSpanMs * 0.5);
                    for (int i = 0; i < zFrames.Count; i++)
                    {
                        if (zFrames[i].Count == 2 && zFrames[i].TipDown && zFrames[i].ElapsedMs >= halfTimeMs)
                        {
                            midSep = zFrames[i].HalfSepHid;
                            break;
                        }
                    }
                    double firstHalfZoom = (midSep > 0.0 && firstSep > 0.0) ? (midSep - firstSep) : 0.0;
                    double secondHalfZoom = (midSep > 0.0 && finalSep > 0.0) ? (finalSep - midSep) : 0.0;
                    bool zoomFinalEmpty = zoomIdle && zFrames.Count > 0 && zFrames[zFrames.Count - 1].Count == 0;
                    inZoomEaseOut = zoomFinalEmpty && (firstHalfZoom > secondHalfZoom) && (finalSep > firstSep + 100.0);

                    // Single 1-notch Rotate tick: rawDelta=120 / 8.0 = 15.0 deg
                    rec2.Reset();
                    gs2.StepRotate(15.0);
                    bool rotIdle = WaitForConditionMs(delegate() { return !gs2.IsActive && rec2.FrameCount > 4; }, 900);
                    List<RecordedPtpFrame> rFrames = rec2.SnapshotFrames();
                    double rFirstMoveMs = -1.0;
                    double rLastMoveMs = 0.0;
                    double rAccum = 0.0;
                    double rPrevAng = 0.0;
                    bool rHavePrev = false;
                    for (int i = 0; i < rFrames.Count; i++)
                    {
                        if (rFrames[i].Count == 2 && rFrames[i].TipDown)
                        {
                            if (rHavePrev)
                            {
                                double dAng = UnwrapAngleDeltaDeg(rPrevAng, rFrames[i].AngleDeg);
                                if (Math.Abs(dAng) > 0.02)
                                {
                                    inRotMotionFrames++;
                                    if (rFirstMoveMs < 0.0) rFirstMoveMs = rFrames[i].ElapsedMs;
                                    rLastMoveMs = rFrames[i].ElapsedMs;
                                }
                                rAccum += dAng;
                            }
                            rPrevAng = rFrames[i].AngleDeg;
                            rHavePrev = true;
                        }
                    }
                    inRotSpanMs = (rFirstMoveMs >= 0.0) ? (rLastMoveMs - rFirstMoveMs) : 0.0;
                    inRotTotalMs = (rFrames.Count > 0) ? rFrames[rFrames.Count - 1].ElapsedMs : 9999.0;
                    inRotTotalDeg = rAccum;
                    double rHalfMs = rFirstMoveMs + (inRotSpanMs * 0.5);
                    double rMidAccum = 0.0;
                    double rTmp = 0.0;
                    rHavePrev = false;
                    for (int i = 0; i < rFrames.Count; i++)
                    {
                        if (rFrames[i].Count == 2 && rFrames[i].TipDown)
                        {
                            if (rHavePrev) rTmp += UnwrapAngleDeltaDeg(rPrevAng, rFrames[i].AngleDeg);
                            rPrevAng = rFrames[i].AngleDeg;
                            rHavePrev = true;
                            if (rFrames[i].ElapsedMs >= rHalfMs)
                            {
                                rMidAccum = rTmp;
                                break;
                            }
                        }
                    }
                    bool rotFinalEmpty = rotIdle && rFrames.Count > 0 && rFrames[rFrames.Count - 1].Count == 0;
                    inRotEaseOut = rotFinalEmpty && (rMidAccum > (rAccum - rMidAccum)) && (Math.Abs(rAccum - 15.0) < 2.0);
                }

                // ---- Part 2b: Live single-tick Zoom & Rotate scroll chord via MmfVhfMouse ----
                QaScenarioConfig cfgZoom = QaScenarioConfig.CreateBaseline();
                cfgZoom.LockPointerDuringDrag = true;
                cfgZoom.AddButton(4, "Back Button", 1, 3, 31);    // X1: Scroll=PinchZoom(3), Drag=BrightnessVolume(31)
                cfgZoom.AddButton(5, "Forward Button", 1, 37, 0); // X2: Scroll=Rotate(37)
                cfgZoom.AddButton(3, "Middle Click", 1, 0, 30);   // Middle: Drag=VolumeBrightness(30)
                ConfigIniHelper.WriteScenarioConfig(cfgZoom);

                bool usingVhfPtp = IsUsingVhfPtpBackend(bridge);
                MmfPtpStateSnapshot ptpZ0 = new MmfPtpStateSnapshot();
                int errZ0 = 0;
                bool readZ0 = usingVhfPtp && ReadPtpStateWithBridgeStopped(bridge, out ptpZ0, out errZ0);
                bridge.Restart(false);
                usingVhfPtp = string.Equals(bridge.ActivePtpBackend, "MmfVhfPtp", StringComparison.OrdinalIgnoreCase);

                target.SetBounds(160, 100, 780, 600);
                target.SetMode("webview");
                target.Reset(1000, 2000);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);

                double liveZ0 = target.GetState().ZoomScale;
                Stopwatch swLiveZoom = Stopwatch.StartNew();
                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(35);
                    swLiveZoom.Restart();
                    mouse.WheelTick(120); // single scroll-wheel Zoom tick
                    Thread.Sleep(30);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }

                double liveZMax = liveZ0;
                int liveCwMax = 0;
                double liveZPrev = liveZ0;
                int liveCwPrev = 0;
                long liveZoomFirstMs = -1;
                long liveZoomLastMs = 0;
                while (swLiveZoom.ElapsedMilliseconds < 520)
                {
                    Thread.Sleep(15);
                    QaTargetSnapshot st = target.GetState();
                    long ms = swLiveZoom.ElapsedMilliseconds;
                    if (st.ZoomScale > liveZMax) liveZMax = st.ZoomScale;
                    if (st.WebViewCtrlWheelCount > liveCwMax) liveCwMax = st.WebViewCtrlWheelCount;
                    if (Math.Abs(st.ZoomScale - liveZPrev) > 0.005 || st.WebViewCtrlWheelCount != liveCwPrev)
                    {
                        if (liveZoomFirstMs < 0) liveZoomFirstMs = ms;
                        liveZoomLastMs = ms;
                        liveZPrev = st.ZoomScale;
                        liveCwPrev = st.WebViewCtrlWheelCount;
                    }
                }

                MmfPtpStateSnapshot ptpZ1;
                int errZ1;
                bool readZ1 = ReadPtpStateWithBridgeStopped(bridge, out ptpZ1, out errZ1);

                // Restore zoom + live single-tick Rotate scroll chord
                bridge.Restart(false);
                target.Reset(1000, 2000);
                tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                mouse.ButtonDown(VhfMouseClient.BtnX2);
                try
                {
                    Thread.Sleep(35);
                    mouse.WheelTick(120); // single scroll-wheel Rotate tick
                    Thread.Sleep(30);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX2);
                }
                Thread.Sleep(450);

                MmfPtpStateSnapshot ptpR1;
                int errR1;
                bool readR1 = ReadPtpStateWithBridgeStopped(bridge, out ptpR1, out errR1);

                // ---- Part 2c: Brightness 4x Multiplier Verification + Live Combo Drag & Clean Restore ----
                Assembly bridgeAsm = Assembly.LoadFrom(bridge.ExePath);
                Type progType = bridgeAsm.GetType("MmfWinBridge.Program", true);
                FieldInfo briMultField = progType.GetField("BrightnessDragMultiplier", BindingFlags.NonPublic | BindingFlags.Static);
                if (briMultField == null)
                    throw new Exception("MmfWinBridge.Program.BrightnessDragMultiplier constant not found");
                float briMult = Convert.ToSingle(briMultField.GetRawConstantValue(), CultureInfo.InvariantCulture);

                // Deterministic flywheel travel-to-brightness gain check: small 60px drag yields >= 15% at 4x
                double fwTravelSum = 0.0;
                using (DragInertiaEngine briFw = new DragInertiaEngine())
                {
                    briFw.SetFixedMacOsDragLaw(true);
                    object bLock = new object();
                    briFw.StartFlywheel(delegate(double sx, double sy)
                    {
                        lock (bLock) { fwTravelSum += Math.Abs(sy); }
                    }, 0.0, 0.0, 0.0, 0.005);
                    for (int i = 0; i < 6; i++)
                    {
                        briFw.PedalFlywheel(0.0, -10.0);
                        Thread.Sleep(10);
                    }
                    briFw.ReleaseFlywheel();
                    WaitForConditionMs(delegate() { return !briFw.IsFlywheelRunning; }, 3500);
                }
                double volDeltaFor60Px = fwTravelSum / 500.0;
                double briDeltaFor60Px = volDeltaFor60Px * (double)briMult;

                // Live BrightnessVolume (X1 vertical) & VolumeBrightness (Middle horizontal) with clean restore
                float origVol = 0.5f;
                bool origMuted = false;
                bool hasAudio = audio != null && audio.TryGetVolume(out origVol, out origMuted);
                bridge.Restart(false);
                int briDriftVert = 0;
                int briDriftHoriz = 0;
                int briFreeDx = 0;
                long briDragMs = 0;
                int briBridgePid = 0;
                try
                {
                    tf = target.Focus();
                    mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                    Thread.Sleep(90);

                    VhfMouseClient.POINT pBv0 = VhfMouseClient.GetCursorPosition();
                    VhfMouseClient.POINT pBvFrozen;
                    Stopwatch swBri = Stopwatch.StartNew();
                    // Modest downward dim drag (60 px) followed immediately by upward restore drag (-100 px)
                    mouse.ButtonDown(VhfMouseClient.BtnX1);
                    try
                    {
                        Thread.Sleep(35);
                        mouse.MoveRelative(0, 60, 8, 10);
                        Thread.Sleep(40);
                        pBvFrozen = VhfMouseClient.GetCursorPosition();
                    }
                    finally
                    {
                        mouse.ButtonUp(VhfMouseClient.BtnX1);
                    }
                    Thread.Sleep(180);
                    mouse.Drag(VhfMouseClient.BtnX1, 0, -100, 10, 10, 30, 30);
                    Thread.Sleep(220);

                    // VolumeBrightness horizontal dim left (-60 px) then restore right (+100 px)
                    mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                    Thread.Sleep(60);
                    VhfMouseClient.POINT pVb0 = VhfMouseClient.GetCursorPosition();
                    VhfMouseClient.POINT pVbFrozen;
                    mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                    try
                    {
                        Thread.Sleep(35);
                        mouse.MoveRelative(-60, 0, 8, 10);
                        Thread.Sleep(40);
                        pVbFrozen = VhfMouseClient.GetCursorPosition();
                    }
                    finally
                    {
                        mouse.ButtonUp(VhfMouseClient.BtnMiddle);
                    }
                    Thread.Sleep(180);
                    mouse.Drag(VhfMouseClient.BtnMiddle, 100, 0, 10, 10, 30, 30);
                    swBri.Stop();
                    briDragMs = swBri.ElapsedMilliseconds;
                    Thread.Sleep(250);

                    VhfMouseClient.POINT pAfterBri = VhfMouseClient.GetCursorPosition();
                    mouse.MoveRelative(35, 0, 6, 8);
                    Thread.Sleep(50);
                    VhfMouseClient.POINT pFreeBri = VhfMouseClient.GetCursorPosition();

                    briDriftVert = Math.Max(Math.Abs(pBvFrozen.X - pBv0.X), Math.Abs(pBvFrozen.Y - pBv0.Y));
                    briDriftHoriz = Math.Max(Math.Abs(pVbFrozen.X - pVb0.X), Math.Abs(pVbFrozen.Y - pVb0.Y));
                    briFreeDx = Math.Abs(pFreeBri.X - pAfterBri.X);
                    briBridgePid = bridge.CurrentPid;
                }
                finally
                {
                    if (hasAudio) audio.TrySetVolume(origVol, origMuted);
                }

                uint singleZoomReports = (readZ0 && readZ1 && ptpZ1.SubmittedReports >= ptpZ0.SubmittedReports)
                    ? (ptpZ1.SubmittedReports - ptpZ0.SubmittedReports) : 0u;
                uint singleRotateReports = (readZ1 && readR1 && ptpR1.SubmittedReports >= ptpZ1.SubmittedReports)
                    ? (ptpR1.SubmittedReports - ptpZ1.SubmittedReports) : 0u;
                uint f9FailedDelta = (readZ0 && readR1 && ptpR1.FailedReports >= ptpZ0.FailedReports)
                    ? (ptpR1.FailedReports - ptpZ0.FailedReports) : 999u;
                bool liveSingleZoomed = (liveZMax > liveZ0 + 0.02) || (liveCwMax >= 1);

                r.Metrics["idleResetBlocked"] = idleResetBlocked;
                r.Metrics["midPauseResetNeg"] = midPauseResetNeg;
                r.Metrics["rawEmaFlingOk"] = rawEmaFlingOk;
                r.Metrics["rawFlingMs"] = rawFlingMs;
                r.Metrics["rawFlingDist"] = rawFlingDist;
                r.Metrics["rawTailSubHalfCount"] = rawTailSubHalfCount;
                r.Metrics["fwDistInertia2_5"] = fwDistHigh;
                r.Metrics["fwDistInertia0_5"] = fwDistLow;
                r.Metrics["fwRelDiffPct"] = fwRelDiff * 100.0;
                r.Metrics["maxDurationCapMs"] = capElapsedMs;
                r.Metrics["inProcZoomMotionFrames"] = inZoomMotionFrames;
                r.Metrics["inProcZoomSpanMs"] = inZoomSpanMs;
                r.Metrics["inProcZoomTotalMs"] = inZoomTotalMs;
                r.Metrics["inProcZoomEaseOut"] = inZoomEaseOut;
                r.Metrics["inProcRotMotionFrames"] = inRotMotionFrames;
                r.Metrics["inProcRotSpanMs"] = inRotSpanMs;
                r.Metrics["inProcRotTotalMs"] = inRotTotalMs;
                r.Metrics["inProcRotTotalDeg"] = inRotTotalDeg;
                r.Metrics["inProcRotEaseOut"] = inRotEaseOut;
                r.Metrics["liveSingleZoomReports"] = singleZoomReports;
                r.Metrics["liveSingleRotateReports"] = singleRotateReports;
                r.Metrics["liveZoomMax"] = liveZMax;
                r.Metrics["liveZoomFirstMs"] = liveZoomFirstMs;
                r.Metrics["liveZoomLastMs"] = liveZoomLastMs;
                r.Metrics["brightnessDragMultiplier"] = briMult;
                r.Metrics["briDelta60Px"] = briDeltaFor60Px;
                r.Metrics["volDelta60Px"] = volDeltaFor60Px;
                r.Metrics["briDriftVertPx"] = briDriftVert;
                r.Metrics["briDriftHorizPx"] = briDriftHoriz;
                r.Metrics["briFreeMoveDx"] = briFreeDx;
                r.Metrics["briDragMs"] = briDragMs;

                if (!idleResetBlocked || !midPauseResetNeg || !rawEmaFlingOk)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "DragInertiaEngine raw EMA/idle/tail check failed: idle={0} midNeg={1} rawOk={2} ms={3} sub0.5={4} dist={5:0.#}",
                        idleResetBlocked, midPauseResetNeg, rawEmaFlingOk, rawFlingMs, rawTailSubHalfCount, rawFlingDist));
                if (fwDistHigh < 100.0 || fwDistLow < 100.0 || fwRelDiff >= 0.02)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "Flywheel drag distorted by InertiaStrength (2.5 vs 0.5): high={0:0.##} low={1:0.##} diff={2:0.##}%",
                        fwDistHigh, fwDistLow, fwRelDiff * 100.0));
                if (!capSignaled || capElapsedMs < 1300 || capElapsedMs > 1650)
                    throw new Exception(string.Format("MaxAnimationDurationSec=1.5s cap failed: signaled={0} elapsedMs={1}", capSignaled, capElapsedMs));
                if (!inZoomEaseOut || inZoomMotionFrames < 10 || inZoomSpanMs < 80.0 || inZoomTotalMs > 450.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "250ms TouchDriverCurve Zoom ease-out failed: easeOut={0} frames={1} span={2:0.#}ms total={3:0.#}ms",
                        inZoomEaseOut, inZoomMotionFrames, inZoomSpanMs, inZoomTotalMs));
                if (!inRotEaseOut || inRotMotionFrames < 10 || inRotSpanMs < 80.0 || inRotTotalMs > 450.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "250ms TouchDriverCurve Rotate ease-out failed: easeOut={0} frames={1} span={2:0.#}ms total={3:0.#}ms deg={4:0.#}",
                        inRotEaseOut, inRotMotionFrames, inRotSpanMs, inRotTotalMs, inRotTotalDeg));
                if (!liveSingleZoomed)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "Live single-tick Zoom scroll chord did not zoom WebView2: z={0:0.##}->{1:0.##} cw={2}",
                        liveZ0, liveZMax, liveCwMax));
                if (usingVhfPtp)
                {
                    if (!readZ0 || !readZ1 || !readR1 || f9FailedDelta != 0)
                        throw new Exception(string.Format("MmfVhfPtp read/failure in F9: errs=({0},{1},{2}) failedDelta={3}",
                            errZ0, errZ1, errR1, f9FailedDelta));
                    if (singleZoomReports < 14u || singleZoomReports > 60u)
                        throw new Exception("Live single Zoom tick PTP report count out of 250ms ease-out window [14..60]: " + singleZoomReports);
                    if (singleRotateReports < 14u || singleRotateReports > 60u)
                        throw new Exception("Live single Rotate tick PTP report count out of 250ms ease-out window [14..60]: " + singleRotateReports);
                }
                if (Math.Abs(briMult - 4.0f) > 0.001f || briDeltaFor60Px < 0.15)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "Brightness 4x multiplier check failed: mult={0:0.##} briDelta60px={1:0.###}", briMult, briDeltaFor60Px));
                if (briDriftVert > 20 || briDriftHoriz > 20 || briFreeDx < 10 || briBridgePid <= 0 || briDragMs > 4000)
                    throw new Exception(string.Format("Live Brightness combo drag check failed: driftV={0} driftH={1} freeDx={2} pid={3} ms={4}",
                        briDriftVert, briDriftHoriz, briFreeDx, briBridgePid, briDragMs));

                return string.Format(CultureInfo.InvariantCulture,
                    "DragInertia EMA/cap={0}ms fwDiff={1:0.##}% | Zoom/Rot 250ms easeOut ({2:0.#}/{3:0.#}ms, live PTP={4}/{5}) | Bri 4x ({6:0.##} on 60px, restored)",
                    capElapsedMs, fwRelDiff * 100.0, inZoomSpanMs, inRotSpanMs, singleZoomReports, singleRotateReports, briDeltaFor60Px);
            });

            // F10: SmoothPanScroll 1x-3x Non-Linear Flick Boost + PointerFreeze 150ms Post-Flick Suppression
            report.RunTest("Suite5", "F10", "SmoothPanScroll 1x-3x Non-Linear Flick Boost + PointerFreeze 150ms Post-Flick Suppression", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.InertiaStrength = 1.0;
                cfg.TrackpadSimulation = true;
                cfg.LockPointerDuringDrag = true;
                cfg.AddButton(4, "Back Button", 1, 0, 2); // X1 Drag = SmoothPanScroll (2)
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                target.SetBounds(160, 100, 780, 640);
                target.SetMode("webview");
                target.Reset(1000, 4000);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);

                // ---- Part 1a: Brisk SmoothPanScroll flick (>= 120 px in ~63 ms, immediate release) ----
                long offFlick = ScrollLogReader.MarkOffset();
                double yF0 = target.GetState().ScrollTop;
                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(30);
                    mouse.MoveRelative(0, -168, 7, 9);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }
                Stopwatch swFlick = Stopwatch.StartNew();
                double yAtRelease = target.GetState().ScrollTop;
                double yPrev = yAtRelease;
                double yFinal = yAtRelease;
                long lastScrollMs = 0;

                while (swFlick.ElapsedMilliseconds < 1800)
                {
                    Thread.Sleep(40);
                    double yCur = target.GetState().ScrollTop;
                    long ms = swFlick.ElapsedMilliseconds;
                    if (Math.Abs(yCur - yPrev) > 0.5)
                    {
                        lastScrollMs = ms;
                        yPrev = yCur;
                    }
                    yFinal = yCur;
                    if (ms >= 450 && (ms - lastScrollMs) >= 260)
                    {
                        break;
                    }
                }
                Thread.Sleep(150);
                ScrollLogMetrics mFlick = ScrollLogReader.ReadSince(offFlick);
                double flickTotalMove = yFinal - yF0;
                double flickPostRelease = yFinal - yAtRelease;
                bool flickDirectMode = mFlick.ReleaseModes.Contains("directFling");

                // ---- Part 1b: Gentle stop/settle (100 px drag + 135 ms motionless dwell > 80 ms idle cutoff) ----
                target.Reset(1000, 4000);
                tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);

                long offSettle = ScrollLogReader.MarkOffset();
                double yS0 = target.GetState().ScrollTop;
                double yBeforeRelease;
                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(30);
                    mouse.MoveRelative(0, -100, 10, 12);
                    Thread.Sleep(135); // > 80ms FlickIdleMaxSec -> SettleWithoutMomentum
                    yBeforeRelease = target.GetState().ScrollTop;
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }
                Thread.Sleep(600);
                double yAfterSettle = target.GetState().ScrollTop;
                ScrollLogMetrics mSettle = ScrollLogReader.ReadSince(offSettle);

                double settleDragMove = yBeforeRelease - yS0;
                double settlePostDelta = yAfterSettle - yBeforeRelease;
                bool settleIsReverse = (Math.Sign(settleDragMove) != 0) && (Math.Sign(settlePostDelta) == -Math.Sign(settleDragMove));
                double settleReversePx = settleIsReverse ? Math.Abs(settlePostDelta) : 0.0;
                bool settleHadFling = mSettle.ReleaseModes.Contains("directFling") || mSettle.ReleaseModes.Contains("ballistic");

                // ---- Part 2a: Live PointerFreeze 150ms post-flick cursor suppression via MmfVhfMouse ----
                target.Reset(1000, 4000);
                tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);
                VhfMouseClient.POINT anchor = VhfMouseClient.GetCursorPosition();

                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(30);
                    mouse.MoveRelative(0, -168, 7, 8);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }
                Stopwatch swSup = Stopwatch.StartNew();

                // Inject relative motion at 25..55 ms post-release -> MUST be suppressed!
                Thread.Sleep(25);
                mouse.MoveRelative(80, 0, 4, 7);
                Thread.Sleep(10);
                long suppressSampleMs = swSup.ElapsedMilliseconds;
                VhfMouseClient.POINT pDuringSup = VhfMouseClient.GetCursorPosition();
                int suppressedDrift = Math.Max(Math.Abs(pDuringSup.X - anchor.X), Math.Abs(pDuringSup.Y - anchor.Y));

                // After 215 ms (> 150 ms window) -> cursor movement MUST resume 100% normally!
                while (swSup.ElapsedMilliseconds < 215)
                {
                    Thread.Sleep(10);
                }
                VhfMouseClient.POINT pBeforeResume = VhfMouseClient.GetCursorPosition();
                mouse.MoveRelative(60, 0, 6, 8);
                Thread.Sleep(45);
                VhfMouseClient.POINT pAfterResume = VhfMouseClient.GetCursorPosition();
                int resumedMoveDx = Math.Abs(pAfterResume.X - pBeforeResume.X);

                // Immediate button-press cancellation of post-flick suppression (live)
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);
                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(30);
                    mouse.MoveRelative(0, -168, 7, 8);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnX1);
                }
                Stopwatch swBtnClr = Stopwatch.StartNew();
                Thread.Sleep(20);
                mouse.ClickButton(VhfMouseClient.BtnLeft, 15, 10); // WM_LBUTTONDOWN -> ClearPostFlickSuppression()
                VhfMouseClient.POINT pBeforeBtnClr = VhfMouseClient.GetCursorPosition();
                mouse.MoveRelative(60, 0, 4, 6);
                Thread.Sleep(25);
                long btnClrElapsedMs = swBtnClr.ElapsedMilliseconds;
                VhfMouseClient.POINT pAfterBtnClr = VhfMouseClient.GetCursorPosition();
                int btnClrMoveDx = Math.Abs(pAfterBtnClr.X - pBeforeBtnClr.X);
                Thread.Sleep(250);

                // Verify zero stuck contacts with a clean normal PTP scroll after all F10 gestures
                target.Reset(1000, 4000);
                tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                long offAfter = ScrollLogReader.MarkOffset();
                double yAfter0 = target.GetState().ScrollTop;
                mouse.WheelStream(-120, 4, 35);
                Thread.Sleep(600);
                double postCheckDy = Math.Abs(target.GetState().ScrollTop - yAfter0);
                ScrollLogMetrics mAfter = ScrollLogReader.ReadSince(offAfter);

                // ---- Part 2b: Direct in-process PointerFreeze state-machine verification ----
                VhfMouseClient.POINT origCur = VhfMouseClient.GetCursorPosition();
                bool pfArmedImmediate = false;
                bool pfActiveAt50Ms = false;
                bool pfExpiredAt200Ms = false;
                bool pfClearedImmediately = false;
                bool pfDwellNotArmed = false;
                bool pfCancelNotArmed = false;

                using (PointerFreeze pf = new PointerFreeze())
                {
                    // Case A: fast flick -> armed for 150ms -> expires cleanly by 200ms
                    pf.Freeze(origCur.X, origCur.Y);
                    pf.FeedRawDelta(0, -24);
                    pf.Unfreeze(true);
                    Stopwatch swPf = Stopwatch.StartNew();
                    pfArmedImmediate = (!pf.IsFrozen) && pf.IsPostFlickSuppressed;
                    Thread.Sleep(50);
                    pfActiveAt50Ms = pf.IsPostFlickSuppressed;
                    while (swPf.ElapsedMilliseconds < 200) Thread.Sleep(10);
                    pfExpiredAt200Ms = !pf.IsPostFlickSuppressed;

                    // Case B: ClearPostFlickSuppression clears instantly
                    pf.Freeze(origCur.X, origCur.Y);
                    pf.FeedRawDelta(20, 0);
                    pf.Unfreeze(true);
                    bool armedB = pf.IsPostFlickSuppressed;
                    pf.ClearPostFlickSuppression();
                    pfClearedImmediately = armedB && !pf.IsPostFlickSuppressed;

                    // Case C: dwell > 40ms before unfreeze does NOT arm suppression
                    pf.Freeze(origCur.X, origCur.Y);
                    pf.FeedRawDelta(0, -20);
                    Thread.Sleep(65);
                    pf.Unfreeze(true);
                    pfDwellNotArmed = !pf.IsPostFlickSuppressed;

                    // Case D: Cancel() does NOT arm suppression
                    pf.Freeze(origCur.X, origCur.Y);
                    pf.FeedRawDelta(0, -20);
                    pf.Cancel();
                    pfCancelNotArmed = !pf.IsPostFlickSuppressed;
                }

                r.Metrics["flickTotalMovePx"] = flickTotalMove;
                r.Metrics["flickPostReleasePx"] = flickPostRelease;
                r.Metrics["flickLastScrollMs"] = lastScrollMs;
                r.Metrics["flickDirectMode"] = flickDirectMode;
                r.Metrics["settleDragMovePx"] = settleDragMove;
                r.Metrics["settlePostDeltaPx"] = settlePostDelta;
                r.Metrics["settleReversePx"] = settleReversePx;
                r.Metrics["settleHadFling"] = settleHadFling;
                r.Metrics["liveSuppressSampleMs"] = suppressSampleMs;
                r.Metrics["liveSuppressedDriftPx"] = suppressedDrift;
                r.Metrics["liveResumedMoveDx"] = resumedMoveDx;
                r.Metrics["liveBtnClearElapsedMs"] = btnClrElapsedMs;
                r.Metrics["liveBtnClearMoveDx"] = btnClrMoveDx;
                r.Metrics["postCheckScrollDy"] = postCheckDy;
                r.Metrics["pfArmedImmediate"] = pfArmedImmediate;
                r.Metrics["pfActiveAt50Ms"] = pfActiveAt50Ms;
                r.Metrics["pfExpiredAt200Ms"] = pfExpiredAt200Ms;
                r.Metrics["pfClearedImmediately"] = pfClearedImmediately;
                r.Metrics["pfDwellNotArmed"] = pfDwellNotArmed;
                r.Metrics["pfCancelNotArmed"] = pfCancelNotArmed;

                if (mFlick.StuckWarnCount > 0 || mFlick.TotalIoctlFail > 0 || mFlick.NanOrInfCount > 0)
                    throw new Exception(string.Format("F10 flick log invariant failed: stuck={0} fail={1} nan={2}",
                        mFlick.StuckWarnCount, mFlick.TotalIoctlFail, mFlick.NanOrInfCount));
                if (!flickDirectMode || Math.Abs(flickPostRelease) < 15.0 || lastScrollMs > 1800
                    || (Math.Sign(flickTotalMove) != 0 && Math.Sign(flickPostRelease) != Math.Sign(flickTotalMove)))
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "SmoothPanScroll brisk flick failed: directMode={0} total={1:0.#}px post={2:0.#}px lastMs={3}",
                        flickDirectMode, flickTotalMove, flickPostRelease, lastScrollMs));
                if (Math.Abs(settleDragMove) < 15.0 || settleHadFling || Math.Abs(settlePostDelta) > 15.0 || settleReversePx > 2.0
                    || Math.Abs(flickPostRelease) <= Math.Abs(settlePostDelta) + 10.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "SmoothPanScroll gentle settle failed: drag={0:0.#}px post={1:0.#}px rev={2:0.#}px hadFling={3} flickPost={4:0.#}px",
                        settleDragMove, settlePostDelta, settleReversePx, settleHadFling, flickPostRelease));
                if (mSettle.StuckWarnCount > 0 || mSettle.TotalIoctlFail > 0 || mSettle.NanOrInfCount > 0)
                    throw new Exception(string.Format("F10 settle log invariant failed: stuck={0} fail={1} nan={2}",
                        mSettle.StuckWarnCount, mSettle.TotalIoctlFail, mSettle.NanOrInfCount));
                if (suppressedDrift > 16 || resumedMoveDx < 20 || btnClrMoveDx < 20)
                    throw new Exception(string.Format(
                        "Live PointerFreeze post-flick suppression failed: supDrift={0}px (@{1}ms) resumedDx={2}px btnClrDx={3}px (@{4}ms)",
                        suppressedDrift, suppressSampleMs, resumedMoveDx, btnClrMoveDx, btnClrElapsedMs));
                if (!pfArmedImmediate || !pfActiveAt50Ms || !pfExpiredAt200Ms || !pfClearedImmediately || !pfDwellNotArmed || !pfCancelNotArmed)
                    throw new Exception(string.Format(
                        "Direct PointerFreeze state check failed: armed={0} at50={1} exp200={2} clr={3} dwell={4} cancel={5}",
                        pfArmedImmediate, pfActiveAt50Ms, pfExpiredAt200Ms, pfClearedImmediately, pfDwellNotArmed, pfCancelNotArmed));
                if (postCheckDy < 15.0 || mAfter.StuckWarnCount > 0 || mAfter.TotalIoctlFail > 0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture,
                        "Post-F10 normal PTP scroll check failed: dY={0:0.#} stuck={1} fail={2}",
                        postCheckDy, mAfter.StuckWarnCount, mAfter.TotalIoctlFail));

                return string.Format(CultureInfo.InvariantCulture,
                    "Flick directFling post=+{0:0.#}px ({1}ms) vs Settle post={2:0.#}px (rev=0) | PostFlick supDrift={3}px->resume={4}px btnClr={5}px | PF unit OK",
                    Math.Abs(flickPostRelease), lastScrollMs, settlePostDelta, suppressedDrift, resumedMoveDx, btnClrMoveDx);
            });
        }

        private struct RecordedPtpFrame
        {
            public double ElapsedMs;
            public int Count;
            public bool TipDown;
            public double HalfSepHid;
            public double AngleDeg;
        }

        private sealed class RecordingPtpTransport : IPtpTransport
        {
            private readonly object _sessionLock = new object();
            private readonly object _recLock = new object();
            private readonly List<RecordedPtpFrame> _frames = new List<RecordedPtpFrame>();
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private long _scanTimeUnits;

            public string BackendName { get { return "RecordingMockPtp"; } }
            public bool IsConnected { get { return true; } }
            public object SessionLock { get { return _sessionLock; } }

            public int FrameCount
            {
                get { lock (_recLock) { return _frames.Count; } }
            }

            public void Reset()
            {
                lock (_recLock)
                {
                    _frames.Clear();
                    _scanTimeUnits = 0;
                    _clock.Restart();
                }
            }

            public List<RecordedPtpFrame> SnapshotFrames()
            {
                lock (_recLock)
                {
                    return new List<RecordedPtpFrame>(_frames);
                }
            }

            public bool TryOpen(out int lastError)
            {
                lastError = 0;
                return true;
            }

            public bool TryGetState(out MmfPtpDriverState state, out int lastError)
            {
                state = new MmfPtpDriverState();
                state.InputMode = 0x03;
                lock (_recLock)
                {
                    state.SubmittedReports = (uint)_frames.Count;
                }
                lastError = 0;
                return true;
            }

            public void BeginGesture()
            {
                lock (_recLock) { _scanTimeUnits = 0; }
            }

            public void BeginGestureFixed()
            {
                lock (_recLock) { _scanTimeUnits = 0; }
            }

            public void AdvanceScanTime(long units100us)
            {
                lock (_recLock) { _scanTimeUnits += units100us; }
            }

            public void AdvanceScanTimeExact(long units100us)
            {
                lock (_recLock)
                {
                    _scanTimeUnits += (units100us < 1L ? 1L : units100us);
                }
            }

            public bool SubmitFrame(MmfPtpContact[] contacts, int count, byte buttons, out int lastError)
            {
                RecordedPtpFrame f = new RecordedPtpFrame();
                f.Count = count;
                if (count >= 2 && contacts != null && contacts.Length >= 2)
                {
                    f.TipDown = (contacts[0].Flags & VhfPtpClient.FlagTipSwitch) != 0;
                    double dx = (double)contacts[1].X - (double)contacts[0].X;
                    double dy = (double)contacts[1].Y - (double)contacts[0].Y;
                    f.HalfSepHid = 0.5 * Math.Sqrt(dx * dx + dy * dy);
                    f.AngleDeg = Math.Atan2(dy, dx) * (180.0 / Math.PI);
                }
                lock (_recLock)
                {
                    f.ElapsedMs = _clock.Elapsed.TotalMilliseconds;
                    if (_scanTimeUnits < 0L) _scanTimeUnits = 0L;
                    _frames.Add(f);
                }
                lastError = 0;
                return true;
            }

            public bool StopInertia()
            {
                return false;
            }

            public void Dispose()
            {
            }
        }

        private static bool IsUsingVhfPtpBackend(BridgeProcessManager bridge)
        {
            if (bridge != null && !string.IsNullOrEmpty(bridge.ActivePtpBackend))
            {
                return string.Equals(bridge.ActivePtpBackend, "MmfVhfPtp", StringComparison.OrdinalIgnoreCase);
            }
            string b = BridgeProcessManager.PtpBackendOverride;
            return string.Equals(b, "vhf", StringComparison.OrdinalIgnoreCase);
        }

        private static bool ReadPtpStateWithBridgeStopped(
            BridgeProcessManager bridge,
            out MmfPtpStateSnapshot snap,
            out int lastErr)
        {
            bridge.StopAllInstances();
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
                Thread.Sleep(150);
            }
            return false;
        }

        private static bool WaitForConditionMs(Func<bool> predicate, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (predicate()) return true;
                Thread.Sleep(12);
            }
            return predicate();
        }

        private static double UnwrapAngleDeltaDeg(double prevDeg, double nextDeg)
        {
            double d = nextDeg - prevDeg;
            while (d > 180.0) d -= 360.0;
            while (d < -180.0) d += 360.0;
            return d;
        }

        private static bool AreAllNegativeNotches(List<int> deltas)
        {
            if (deltas == null || deltas.Count == 0) return false;
            for (int i = 0; i < deltas.Count; i++)
            {
                if (deltas[i] >= 0 || (deltas[i] % 120) != 0) return false;
            }
            return true;
        }
    }
}
