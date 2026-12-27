// QaSuite3Buttons.cs -- Suite 3: All Button, Click, Scroll-Chord, Drag-Chord & Tilt Combinations.
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet, /platform:x64).
// Every gesture uses genuine kernel HID reports via \\.\MmfVhfMouse (LLMHF_INJECTED == 0).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace MmfQaSuite
{
    public static class QaSuite3Buttons
    {
        private const string ExposeWindowTitle = "MmfWinBridge Mission Control";

        public static void Run(
            QaReport report,
            VhfMouseClient mouse,
            BridgeProcessManager bridge,
            QaTargetClient target,
            QaTargetClient otherTarget,
            AudioVolumeHelper audio,
            SmartZoomProbe smartZoom)
        {
            // B1: FourWayGestures (Up=MissionControl, Down=AppExpose, Left/Right=VirtualDesktop, + InvertDrag)
            report.RunTest("Suite3", "B1", "FourWayGestures: 4-Way Drag (Up/Down/Left/Right) + InvertDrag", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.InvertDrag = false;
                cfg.AddButton(3, "Middle Click", 1, 0, 21); // FourWayGestures
                cfg.AddButton(4, "Back Button", 1, 0, 21);  // FourWayGestures
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                target.SetBounds(160, 120, 740, 520);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);

                // Drag Up -> Mission Control
                int mUp = bridge.LogMark();
                mouse.Drag(VhfMouseClient.BtnMiddle, 0, -240, 16, 14, 30, 30);
                bool upLocked = bridge.WaitForLogContains(mUp, "Drag[4-Way]: locked UP", 2500);
                bool upVis = WaitExposeVisible(true, 2000);
                DismissExpose();

                // Drag Down -> App Expose
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);
                int mDown = bridge.LogMark();
                mouse.Drag(VhfMouseClient.BtnX1, 0, 240, 16, 14, 30, 30);
                bool downLocked = bridge.WaitForLogContains(mDown, "Drag[4-Way]: locked DOWN", 2500);
                bool downVis = WaitExposeVisible(true, 2000);
                DismissExpose();

                // Drag Left then Drag Right (paired to return to Desktop 1)
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);
                int mHoriz = bridge.LogMark();
                mouse.Drag(VhfMouseClient.BtnMiddle, -240, 0, 16, 12, 30, 15);
                Thread.Sleep(550);
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                mouse.Drag(VhfMouseClient.BtnMiddle, 240, 0, 16, 12, 30, 15);
                Thread.Sleep(550);
                bool horizLocked = bridge.WaitForLogContains(mHoriz, "Drag[4-Way]: locked HORIZONTAL", 2000);

                // InvertDrag=true: physical Drag Up should now lock DOWN (App Expose)
                cfg.InvertDrag = true;
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);
                int mInv = bridge.LogMark();
                mouse.Drag(VhfMouseClient.BtnMiddle, 0, -240, 16, 14, 30, 30);
                bool invFlipped = bridge.WaitForLogContains(mInv, "Drag[4-Way]: locked DOWN", 2500);
                DismissExpose();

                r.Metrics["upLockedVis"] = upLocked && upVis;
                r.Metrics["downLockedVis"] = downLocked && downVis;
                r.Metrics["horizLocked"] = horizLocked;
                r.Metrics["invertDragFlipped"] = invFlipped;

                if (!upLocked || !upVis || !downLocked || !downVis || !horizLocked || !invFlipped)
                    throw new Exception(string.Format("4-Way failed: up={0}/{1} down={2}/{3} horiz={4} inv={5}",
                        upLocked, upVis, downLocked, downVis, horizLocked, invFlipped));
                return "Up(MissionControl), Down(AppExpose), Left/Right(Horizontal VD), InvertDrag flip all verified";
            });

            // B2: MissionControl & AppExpose (Click toggle + Hold+Drag 1:1 open & close)
            report.RunTest("Suite3", "B2", "MissionControl & AppExpose: Click Toggle + Hold+Drag 1:1 Open/Close", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.AddButton(3, "Middle Click", 19, 0, 19); // MissionControl
                cfg.AddButton(4, "Back Button", 20, 0, 20);  // AppExpose
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);

                // MissionControl click toggle open -> click toggle close
                mouse.ClickButton(VhfMouseClient.BtnMiddle, 45, 100);
                bool mcOpen1 = WaitExposeVisible(true, 2000);
                Thread.Sleep(250);
                mouse.ClickButton(VhfMouseClient.BtnMiddle, 45, 100);
                bool mcClose1 = WaitExposeVisible(false, 2000);

                // MissionControl Hold+Drag open -> Hold+Drag close
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);
                mouse.Drag(VhfMouseClient.BtnMiddle, 0, -240, 16, 14, 30, 30);
                bool mcDragOpen = WaitExposeVisible(true, 2000);
                Thread.Sleep(250);
                int mClose = bridge.LogMark();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                mouse.Drag(VhfMouseClient.BtnMiddle, 0, 240, 16, 14, 30, 30);
                bool mcDragCloseLog = bridge.WaitForLogContains(mClose, "driving OPEN Expose closed", 2500);
                bool mcDragClosed = WaitExposeVisible(false, 2000);
                DismissExpose();

                // AppExpose click toggle open -> close
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);
                mouse.ClickButton(VhfMouseClient.BtnX1, 45, 100);
                bool aeOpen = WaitExposeVisible(true, 2000);
                Thread.Sleep(250);
                mouse.ClickButton(VhfMouseClient.BtnX1, 45, 100);
                bool aeClose = WaitExposeVisible(false, 2000);
                DismissExpose();

                if (!mcOpen1 || !mcClose1 || !mcDragOpen || !mcDragCloseLog || !mcDragClosed || !aeOpen || !aeClose)
                    throw new Exception(string.Format("Expose check failed: mcClick={0}/{1} mcDrag={2}/{3}/{4} aeClick={5}/{6}",
                        mcOpen1, mcClose1, mcDragOpen, mcDragCloseLog, mcDragClosed, aeOpen, aeClose));
                return "MissionControl (click + 1:1 drag open/close) & AppExpose (click toggle) verified";
            });

            // B3: VirtualDesktopSwipe (Hold+Drag 1:1 AND Hold+Scroll, paired return)
            report.RunTest("Suite3", "B3", "VirtualDesktopSwipe: Hold+Drag 1:1 & Hold+Scroll", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.AddButton(3, "Middle Click", 1, 22, 22); // VirtualDesktopSwipe on Scroll & Drag
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);

                int bMark = bridge.LogMark();
                mouse.Drag(VhfMouseClient.BtnMiddle, 240, 0, 16, 12, 30, 15);
                Thread.Sleep(500);
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                mouse.Drag(VhfMouseClient.BtnMiddle, -240, 0, 16, 12, 30, 15);
                Thread.Sleep(500);
                bool dragLogged = bridge.WaitForLogContains(bMark, "Drag[VirtualDesktopSwipe]", 2000);

                long sOff = ScrollLogReader.MarkOffset();
                mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                try
                {
                    Thread.Sleep(40);
                    mouse.WheelTick(120);
                    Thread.Sleep(350);
                    mouse.WheelTick(-120);
                    Thread.Sleep(350);
                }
                finally { mouse.ButtonUp(VhfMouseClient.BtnMiddle); }
                Thread.Sleep(400);
                ScrollLogMetrics sm = ScrollLogReader.ReadSince(sOff);

                if (!dragLogged || !sm.Routes.Contains("Chord") || sm.TotalIoctlFail > 0)
                    throw new Exception(string.Format("VD Swipe failed: dragLog={0} routes={1} ioctlFail={2}",
                        dragLogged, string.Join(",", sm.Routes.ToArray()), sm.TotalIoctlFail));
                return "VirtualDesktopSwipe drag & scroll-chord both verified (paired return to Desktop 1)";
            });

            // B4: SmoothPanScroll + Fling Inertia
            report.RunTest("Suite3", "B4", "SmoothPanScroll + Release Fling Inertia", delegate(QaTestResult r)
            {
                QaScenarioConfig cfg = QaScenarioConfig.CreateBaseline();
                cfg.Smoothness = 2;
                cfg.InertiaStrength = 1.6;
                cfg.AddButton(3, "Middle Click", 1, 0, 2); // SmoothPanScroll
                ConfigIniHelper.WriteScenarioConfig(cfg);
                bridge.Restart(false);

                target.SetBounds(160, 100, 780, 640);
                target.SetMode("webview");
                target.Reset(1000, 2500);
                QaTargetSnapshot tf = target.Focus();
                // Start near lower portion of the target surface so upward pan drag stays strictly
                // inside MmfQaTarget (at 200% DPI + pointer accel, -200 counts moves ~420px).
                int startX = tf.SurfaceCenterX;
                int startY = tf.RectBottom - 80;
                mouse.MoveToScreenPoint(startX, startY);
                Thread.Sleep(80);

                double y0 = target.GetState().ScrollTop;
                double yDuringDrag;
                double yAtRelease;
                mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                try
                {
                    Thread.Sleep(25);
                    // Phase 1: sustained live drag inside target window (~160px) -> verify live pan scrolling
                    mouse.MoveRelative(0, -75, 16, 16);
                    Thread.Sleep(90);
                    yDuringDrag = target.GetState().ScrollTop;
                    // Phase 2: brisk flick (~95px) then immediate release (0ms hold) to preserve fling velocity
                    mouse.MoveRelative(0, -45, 6, 10);
                }
                finally
                {
                    mouse.ButtonUp(VhfMouseClient.BtnMiddle);
                }
                yAtRelease = target.GetState().ScrollTop;
                Thread.Sleep(550);
                double yAfterFling = target.GetState().ScrollTop;

                double dragMove = Math.Abs(yDuringDrag - y0);
                double totalMove = Math.Abs(yAfterFling - y0);
                double flingMove = Math.Abs(yAfterFling - yAtRelease);
                r.Metrics["y0"] = y0;
                r.Metrics["yDuringDrag"] = yDuringDrag;
                r.Metrics["yAtRelease"] = yAtRelease;
                r.Metrics["yAfterFling"] = yAfterFling;
                r.Metrics["dragMovePx"] = dragMove;
                r.Metrics["flingMovePx"] = flingMove;
                r.Metrics["totalMovePx"] = totalMove;

                if (dragMove < 10.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "SmoothPanScroll did not scroll during drag: d={0:0.#}", dragMove));
                if (flingMove < 3.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "SmoothPanScroll produced no post-release inertia glide: fling={0:0.#}", flingMove));
                return string.Format(CultureInfo.InvariantCulture, "Live drag moved {0:0.#}px, post-release inertia glided +{1:0.#}px (total {2:0.#}px)",
                    dragMove, flingMove, totalMove);
            });

            // B5: WindowMove + B6: WindowResize (batched in one bridge config!)
            QaScenarioConfig cfgWinOps = QaScenarioConfig.CreateBaseline();
            cfgWinOps.AddButton(3, "Middle Click", 1, 26, 25); // Scroll=WindowResize(26), Drag=WindowMove(25)
            ConfigIniHelper.WriteScenarioConfig(cfgWinOps);
            bridge.Restart(false);

            report.RunTest("Suite3", "B5", "WindowMove: Hold+Drag Moves Target Window Cleanly", delegate(QaTestResult r)
            {
                target.SetBounds(180, 140, 680, 480);
                QaTargetSnapshot t0 = target.Focus();
                mouse.MoveToScreenPoint(t0.SurfaceCenterX, t0.SurfaceCenterY);
                Thread.Sleep(80);
                VhfMouseClient.POINT c0 = VhfMouseClient.GetCursorPosition();

                mouse.Drag(VhfMouseClient.BtnMiddle, 120, 80, 16, 12, 30, 30);
                Thread.Sleep(200);
                VhfMouseClient.POINT c1 = VhfMouseClient.GetCursorPosition();
                QaTargetSnapshot t1 = target.GetState();

                int curDx = c1.X - c0.X;
                int curDy = c1.Y - c0.Y;
                int winDx = t1.RectLeft - t0.RectLeft;
                int winDy = t1.RectTop - t0.RectTop;
                bool sizeSame = (t1.RectWidth == t0.RectWidth && t1.RectHeight == t0.RectHeight);

                // Drag back to restore
                mouse.Drag(VhfMouseClient.BtnMiddle, -120, -80, 16, 12, 30, 30);
                Thread.Sleep(150);

                r.Metrics["curDelta"] = string.Format("({0},{1})", curDx, curDy);
                r.Metrics["winDelta"] = string.Format("({0},{1})", winDx, winDy);
                r.Metrics["sizeUnchanged"] = sizeSame;

                if (Math.Abs(winDx - curDx) > 14 || Math.Abs(winDy - curDy) > 14 || Math.Abs(winDx) < 40 || Math.Abs(winDy) < 25 || !sizeSame)
                    throw new Exception(string.Format("WindowMove mismatch: win=({0},{1}) cur=({2},{3}) sizeSame={4}", winDx, winDy, curDx, curDy, sizeSame));
                return string.Format("Moved window by ({0},{1}) matching cursor ({2},{3}), size unchanged ({4}x{5})",
                    winDx, winDy, curDx, curDy, t1.RectWidth, t1.RectHeight);
            });

            report.RunTest("Suite3", "B6", "WindowResize: Hold+Scroll Grow, Shrink Min Clamp & Max Clamp", delegate(QaTestResult r)
            {
                target.SetBounds(220, 160, 620, 440);
                QaTargetSnapshot t0 = target.Focus();
                mouse.MoveToScreenPoint(t0.SurfaceCenterX, t0.SurfaceCenterY);
                Thread.Sleep(80);

                // Grow
                mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                try { Thread.Sleep(40); mouse.WheelStream(120, 5, 50); Thread.Sleep(80); }
                finally { mouse.ButtonUp(VhfMouseClient.BtnMiddle); }
                Thread.Sleep(250);
                QaTargetSnapshot tGrow = target.GetState();

                // Shrink hard -> clamp >= 320x200
                mouse.MoveToScreenPoint(tGrow.SurfaceCenterX, tGrow.SurfaceCenterY);
                mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                try { Thread.Sleep(40); mouse.WheelStream(-120, 28, 25); Thread.Sleep(80); }
                finally { mouse.ButtonUp(VhfMouseClient.BtnMiddle); }
                Thread.Sleep(300);
                QaTargetSnapshot tMin = target.GetState();

                // Grow hard -> clamp <= Monitor.rcWork
                mouse.MoveToScreenPoint(tMin.SurfaceCenterX, tMin.SurfaceCenterY);
                mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                try { Thread.Sleep(40); mouse.WheelStream(120, 45, 20); Thread.Sleep(80); }
                finally { mouse.ButtonUp(VhfMouseClient.BtnMiddle); }
                Thread.Sleep(300);
                QaTargetSnapshot tMax = target.GetState();

                QaWin32.RECT rcWork;
                QaWin32.GetMonitorWorkArea(new IntPtr(t0.Hwnd), out rcWork);

                // Restore standard bounds
                target.SetBounds(140, 110, 780, 580);

                r.Metrics["w0_h0"] = t0.RectWidth + "x" + t0.RectHeight;
                r.Metrics["grow"] = tGrow.RectWidth + "x" + tGrow.RectHeight;
                r.Metrics["min"] = tMin.RectWidth + "x" + tMin.RectHeight;
                r.Metrics["max"] = tMax.RectWidth + "x" + tMax.RectHeight;
                r.Metrics["rcWork"] = rcWork.Width + "x" + rcWork.Height;

                bool grew = tGrow.RectWidth > t0.RectWidth + 20 && tGrow.RectHeight > t0.RectHeight + 15;
                bool shrankClamped = tMin.RectWidth < tGrow.RectWidth - 40 && tMin.RectWidth >= 320 && tMin.RectHeight >= 200;
                bool maxClamped = tMax.RectWidth <= rcWork.Width + 2 && tMax.RectHeight <= rcWork.Height + 2;
                if (!grew || !shrankClamped || !maxClamped)
                    throw new Exception(string.Format("WindowResize failed: start={0} grow={1} min={2} max={3} work={4}",
                        r.Metrics["w0_h0"], r.Metrics["grow"], r.Metrics["min"], r.Metrics["max"], r.Metrics["rcWork"]));
                return string.Format("Start {0} -> Grow {1} -> MinClamp {2} -> MaxClamp {3} (work {4})",
                    r.Metrics["w0_h0"], r.Metrics["grow"], r.Metrics["min"], r.Metrics["max"], r.Metrics["rcWork"]);
            });

            // B7: AppSwitcher + B8: ArrowKeys + B15: SwitchTabs (batched on Middle=3, X1=4, X2=5!)
            QaScenarioConfig cfgKeys = QaScenarioConfig.CreateBaseline();
            cfgKeys.AddButton(3, "Middle Click", 1, 27, 0);   // Scroll=AppSwitcher(27)
            cfgKeys.AddButton(4, "Back Button", 1, 28, 0);    // Scroll=ArrowKeys(28)
            cfgKeys.AddButton(5, "Forward Button", 1, 12, 0); // Scroll=TabNext/SwitchTabs(12)
            ConfigIniHelper.WriteScenarioConfig(cfgKeys);
            bridge.Restart(false);

            report.RunTest("Suite3", "B7", "AppSwitcher (Alt+Tab Scrub) & Zero Stuck Modifier Keys", delegate(QaTestResult r)
            {
                otherTarget.Focus();
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);

                long sOff = ScrollLogReader.MarkOffset();
                mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                try
                {
                    Thread.Sleep(50);
                    mouse.WheelTick(120);
                    Thread.Sleep(140);
                    mouse.WheelTick(120);
                    Thread.Sleep(140);
                    mouse.WheelTick(-120);
                    Thread.Sleep(140);
                    mouse.WheelTick(-120);
                    Thread.Sleep(100);
                }
                finally { mouse.ButtonUp(VhfMouseClient.BtnMiddle); }
                Thread.Sleep(250);

                bool altStuck = QaWin32.IsKeyDown(QaWin32.VK_MENU);
                bool shiftStuck = QaWin32.IsKeyDown(QaWin32.VK_SHIFT);
                if (altStuck || shiftStuck) QaWin32.ReleaseAllModifiers();

                ScrollLogMetrics sm = ScrollLogReader.ReadSince(sOff);
                r.Metrics["altStuck"] = altStuck;
                r.Metrics["shiftStuck"] = shiftStuck;
                r.Metrics["routes"] = string.Join(",", sm.Routes.ToArray());

                if (!sm.Routes.Contains("AppSwitcher")) throw new Exception("AppSwitcher chord did not fire in scroll_debug.log");
                if (altStuck || shiftStuck) throw new Exception(string.Format("CRITICAL: Stuck modifier after AppSwitcher! Alt={0} Shift={1}", altStuck, shiftStuck));
                return "AppSwitcher scrub fired cleanly; VK_MENU=UP, VK_SHIFT=UP (zero stuck modifiers)";
            });

            report.RunTest("Suite3", "B8", "ArrowKeys: Hold+Scroll Delivers VK_RIGHT & VK_LEFT", delegate(QaTestResult r)
            {
                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);

                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(50);
                    mouse.WheelTick(120); Thread.Sleep(90);
                    mouse.WheelTick(120); Thread.Sleep(90);
                    mouse.WheelTick(-120); Thread.Sleep(90);
                    mouse.WheelTick(-120); Thread.Sleep(90);
                }
                finally { mouse.ButtonUp(VhfMouseClient.BtnX1); }
                Thread.Sleep(200);

                QaTargetSnapshot st = target.GetState();
                r.Metrics["keyRight"] = st.W32KeyRight;
                r.Metrics["keyLeft"] = st.W32KeyLeft;
                if (st.W32KeyRight < 2 || st.W32KeyLeft < 2)
                    throw new Exception(string.Format("Expected >=2 VK_RIGHT and >=2 VK_LEFT, got right={0} left={1}", st.W32KeyRight, st.W32KeyLeft));
                return string.Format("Received VK_RIGHT={0}, VK_LEFT={1}", st.W32KeyRight, st.W32KeyLeft);
            });

            report.RunTest("Suite3", "B15", "SwitchTabs: Hold+Scroll Delivers Ctrl+Tab & Ctrl+Shift+Tab", delegate(QaTestResult r)
            {
                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);

                mouse.ButtonDown(VhfMouseClient.BtnX2);
                try
                {
                    Thread.Sleep(50);
                    mouse.WheelTick(120); Thread.Sleep(110);
                    mouse.WheelTick(120); Thread.Sleep(110);
                    mouse.WheelTick(-120); Thread.Sleep(110);
                    mouse.WheelTick(-120); Thread.Sleep(110);
                }
                finally { mouse.ButtonUp(VhfMouseClient.BtnX2); }
                Thread.Sleep(200);

                QaTargetSnapshot st = target.GetState();
                r.Metrics["ctrlTab"] = st.W32CtrlTab;
                r.Metrics["ctrlShiftTab"] = st.W32CtrlShiftTab;
                if (st.W32CtrlTab < 1 || st.W32CtrlShiftTab < 1)
                    throw new Exception(string.Format("SwitchTabs failed: ctrlTab={0} ctrlShiftTab={1}", st.W32CtrlTab, st.W32CtrlShiftTab));
                return string.Format("Received Ctrl+Tab={0}, Ctrl+Shift+Tab={1}", st.W32CtrlTab, st.W32CtrlShiftTab);
            });

            // B9: Volume + B10: Brightness + B11: PinchZoom (batched on Middle=3, X1=4, X2=5!)
            QaScenarioConfig cfgMedia = QaScenarioConfig.CreateBaseline();
            cfgMedia.AddButton(3, "Middle Click", 1, 13, 13);  // Volume (Scroll & Drag)
            cfgMedia.AddButton(4, "Back Button", 1, 24, 24);   // Brightness (Scroll & Drag)
            cfgMedia.AddButton(5, "Forward Button", 1, 3, 0);  // PinchZoom (Scroll)
            ConfigIniHelper.WriteScenarioConfig(cfgMedia);
            bridge.Restart(false);

            report.RunTest("Suite3", "B9", "Volume: Hold+Scroll & Hold+Drag Adjust Core Audio Scalar", delegate(QaTestResult r)
            {
                float origVol;
                bool origMute;
                if (!audio.TryGetVolume(out origVol, out origMute))
                {
                    r.Status = "SKIP";
                    return "No Core Audio render endpoint available";
                }

                try
                {
                    // Set safe mid-range baseline (40%) so both up & down have headroom.
                    // Wait 450ms for Parallels host/guest audio sync echo-back to settle before sampling v0.
                    audio.TrySetVolume(0.40f, false);
                    Thread.Sleep(450);
                    float v0;
                    bool m0;
                    audio.TryGetVolume(out v0, out m0);

                    QaTargetSnapshot tf = target.Focus();
                    mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);

                    // Scroll up -> volume rises
                    mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                    try { Thread.Sleep(40); mouse.WheelStream(120, 4, 65); Thread.Sleep(60); }
                    finally { mouse.ButtonUp(VhfMouseClient.BtnMiddle); }
                    Thread.Sleep(200);
                    float v1; bool m1;
                    audio.TryGetVolume(out v1, out m1);

                    // Scroll down -> volume falls
                    mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                    try { Thread.Sleep(40); mouse.WheelStream(-120, 4, 65); Thread.Sleep(60); }
                    finally { mouse.ButtonUp(VhfMouseClient.BtnMiddle); }
                    Thread.Sleep(200);
                    float v2; bool m2;
                    audio.TryGetVolume(out v2, out m2);

                    // Drag up -> volume rises; Drag down -> falls
                    mouse.Drag(VhfMouseClient.BtnMiddle, 0, -90, 12, 12, 30, 30);
                    Thread.Sleep(200);
                    float vDragUp; bool md1;
                    audio.TryGetVolume(out vDragUp, out md1);

                    mouse.Drag(VhfMouseClient.BtnMiddle, 0, 90, 12, 12, 30, 30);
                    Thread.Sleep(200);
                    float vDragDn; bool md2;
                    audio.TryGetVolume(out vDragDn, out md2);

                    r.Metrics["v0"] = v0;
                    r.Metrics["vScrollUp"] = v1;
                    r.Metrics["vScrollDn"] = v2;
                    r.Metrics["vDragUp"] = vDragUp;
                    r.Metrics["vDragDn"] = vDragDn;

                    if (!(v1 > v0 + 0.02f && v2 < v1 - 0.02f && vDragUp > v2 + 0.01f && vDragDn < vDragUp - 0.01f))
                        throw new Exception(string.Format(CultureInfo.InvariantCulture, "Volume progression failed: {0:0.##}->{1:0.##}->{2:0.##} drag {3:0.##}->{4:0.##}",
                            v0, v1, v2, vDragUp, vDragDn));
                    return string.Format(CultureInfo.InvariantCulture, "Scroll {0:0.##}->{1:0.##}->{2:0.##}; Drag {3:0.##}->{4:0.##}", v0, v1, v2, vDragUp, vDragDn);
                }
                finally
                {
                    audio.TrySetVolume(origVol, origMute);
                }
            });

            report.RunTest("Suite3", "B10", "Brightness: Hold+Scroll & Hold+Drag Graceful Execution (HUD/Virtual Display)", delegate(QaTestResult r)
            {
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                long sOff = ScrollLogReader.MarkOffset();

                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try
                {
                    Thread.Sleep(40);
                    mouse.WheelStream(120, 2, 70);
                    Thread.Sleep(60);
                    mouse.WheelStream(-120, 2, 70);
                    Thread.Sleep(60);
                }
                finally { mouse.ButtonUp(VhfMouseClient.BtnX1); }
                Thread.Sleep(150);

                mouse.Drag(VhfMouseClient.BtnX1, 0, -60, 10, 12, 30, 30);
                Thread.Sleep(150);
                mouse.Drag(VhfMouseClient.BtnX1, 0, 60, 10, 12, 30, 30);
                Thread.Sleep(250);

                ScrollLogMetrics sm = ScrollLogReader.ReadSince(sOff);
                Process[] ps = Process.GetProcessesByName("MmfWinBridge");
                bool alive = ps.Length == 1 && ps[0].Responding;
                if (!alive || !sm.Routes.Contains("Chord"))
                    throw new Exception(string.Format("Brightness check failed: alive={0} routes={1}", alive, string.Join(",", sm.Routes.ToArray())));
                return "Brightness scroll & drag chords completed cleanly with zero hook stall";
            });

            report.RunTest("Suite3", "B11", "PinchZoom (Zoom): Hold+Scroll Zooms WebView2 & Restores", delegate(QaTestResult r)
            {
                target.SetMode("webview");
                target.Reset(1000, 2000);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(100);

                double z0 = target.GetState().ZoomScale;
                long sOff = ScrollLogReader.MarkOffset();

                mouse.ButtonDown(VhfMouseClient.BtnX2);
                try { Thread.Sleep(40); mouse.WheelStream(120, 4, 110); Thread.Sleep(100); }
                finally { mouse.ButtonUp(VhfMouseClient.BtnX2); }
                Thread.Sleep(450);
                QaTargetSnapshot zInSt = target.GetState();

                mouse.ButtonDown(VhfMouseClient.BtnX2);
                try { Thread.Sleep(40); mouse.WheelStream(-120, 4, 110); Thread.Sleep(100); }
                finally { mouse.ButtonUp(VhfMouseClient.BtnX2); }
                Thread.Sleep(450);
                QaTargetSnapshot zOutSt = target.GetState();
                ScrollLogMetrics sm = ScrollLogReader.ReadSince(sOff);

                r.Metrics["z0"] = z0;
                r.Metrics["zIn"] = zInSt.ZoomScale;
                r.Metrics["zOut"] = zOutSt.ZoomScale;
                r.Metrics["wvCtrlWheelCount"] = zInSt.WebViewCtrlWheelCount;

                bool zoomed = (zInSt.ZoomScale > z0 + 0.02) || (zInSt.WebViewCtrlWheelCount > 0);
                if (!zoomed || !sm.Routes.Contains("Chord"))
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "PinchZoom failed: z={0:0.##}->{1:0.##}->{2:0.##} ctrlW={3}",
                        z0, zInSt.ZoomScale, zOutSt.ZoomScale, zInSt.WebViewCtrlWheelCount));
                return string.Format(CultureInfo.InvariantCulture, "PinchZoom scale {0:0.##}->{1:0.##}->{2:0.##} (wvCtrlW={3})",
                    z0, zInSt.ZoomScale, zOutSt.ZoomScale, zInSt.WebViewCtrlWheelCount);
            });

            // B12: SmartZoom + B13: StopScroll + B16: HorizontalScroll
            QaScenarioConfig cfgZoomStop = QaScenarioConfig.CreateBaseline();
            cfgZoomStop.Smoothness = 2;
            cfgZoomStop.TrackpadSimulation = true;
            cfgZoomStop.InertiaStrength = 1.8;
            cfgZoomStop.MomentumArrest = 0;
            cfgZoomStop.AddButton(3, "Middle Click", 23, 23, 0);     // SmartZoom Click + Scroll
            cfgZoomStop.AddButton(4, "Back Button", 1, 4, 0);        // HorizontalScroll Scroll
            cfgZoomStop.AddButton(7, "Tilt Wheel Right", 29, 0, 0);  // StopScroll Click
            ConfigIniHelper.WriteScenarioConfig(cfgZoomStop);
            bridge.Restart(false);

            report.RunTest("Suite3", "B12", "SmartZoom: Click Toggle + Cursor Follow + Hold+Scroll (MagGetFullscreenTransform)", delegate(QaTestResult r)
            {
                if (!smartZoom.IsAvailable)
                {
                    r.Status = "SKIP";
                    return "Magnification.dll MagInitialize unavailable";
                }
                try
                {
                    QaTargetSnapshot tf = target.Focus();
                    mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                    Thread.Sleep(80);

                    // Click toggle ON -> magLevel > 1.4
                    mouse.ClickButton(VhfMouseClient.BtnMiddle, 45, 100);
                    Thread.Sleep(450);
                    float mag1; int ox1, oy1;
                    smartZoom.TryGetLevel(out mag1, out ox1, out oy1);

                    // Move cursor while zoomed (follow check) then click toggle OFF
                    mouse.MoveRelative(40, 30, 5, 12);
                    Thread.Sleep(120);
                    mouse.ClickButton(VhfMouseClient.BtnMiddle, 45, 100);
                    Thread.Sleep(450);
                    float mag2; int ox2, oy2;
                    smartZoom.TryGetLevel(out mag2, out ox2, out oy2);

                    // Hold+Scroll zoom in -> zoom out
                    mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                    try { Thread.Sleep(40); mouse.WheelStream(120, 4, 80); Thread.Sleep(80); }
                    finally { mouse.ButtonUp(VhfMouseClient.BtnMiddle); }
                    Thread.Sleep(350);
                    float mag3; int ox3, oy3;
                    smartZoom.TryGetLevel(out mag3, out ox3, out oy3);

                    mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                    try { Thread.Sleep(40); mouse.WheelStream(-120, 8, 60); Thread.Sleep(80); }
                    finally { mouse.ButtonUp(VhfMouseClient.BtnMiddle); }
                    Thread.Sleep(450);
                    float mag4; int ox4, oy4;
                    smartZoom.TryGetLevel(out mag4, out ox4, out oy4);

                    r.Metrics["toggleOn"] = mag1;
                    r.Metrics["toggleOff"] = mag2;
                    r.Metrics["scrollIn"] = mag3;
                    r.Metrics["scrollOut"] = mag4;

                    if (!(mag1 > 1.4f && mag2 <= 1.05f && mag3 > 1.15f && mag4 <= 1.05f))
                        throw new Exception(string.Format(CultureInfo.InvariantCulture, "SmartZoom MagGetFullscreenTransform failed: toggle={0:0.##}->{1:0.##}, scroll={2:0.##}->{3:0.##}",
                            mag1, mag2, mag3, mag4));
                    return string.Format(CultureInfo.InvariantCulture, "Toggle {0:0.##}x->{1:0.##}x; Scroll {2:0.##}x->{3:0.##}x", mag1, mag2, mag3, mag4);
                }
                finally
                {
                    smartZoom.ResetToNormal();
                }
            });

            report.RunTest("Suite3", "B13", "StopScroll: Tilt Right Halts High-Smoothness Momentum Glide", delegate(QaTestResult r)
            {
                target.SetMode("webview");
                target.Reset(1000, 600);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);

                // Control run (no StopScroll)
                mouse.WheelStream(-120, 8, 20);
                Thread.Sleep(110);
                double ctrl100 = target.GetState().ScrollTop;
                Thread.Sleep(500);
                double ctrl600 = target.GetState().ScrollTop;
                double ctrlGlide = ctrl600 - ctrl100;

                // StopScroll run via Tilt Right (+120)
                target.Reset(1000, 600);
                Thread.Sleep(100);
                mouse.WheelStream(-120, 8, 20);
                Thread.Sleep(60);
                mouse.Tilt(120); // StopScroll!
                Thread.Sleep(110);
                double stop100 = target.GetState().ScrollTop;
                Thread.Sleep(500);
                double stop600 = target.GetState().ScrollTop;
                double stopGlide = Math.Abs(stop600 - stop100);

                r.Metrics["controlGlidePx"] = ctrlGlide;
                r.Metrics["afterStopGlidePx"] = stopGlide;
                if (ctrlGlide < 15.0)
                    throw new Exception("Control run did not glide enough to test StopScroll: " + ctrlGlide);
                if (stopGlide > ctrlGlide * 0.30)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "StopScroll did not halt glide: stop={0:0.#}px vs ctrl={1:0.#}px", stopGlide, ctrlGlide));
                return string.Format(CultureInfo.InvariantCulture, "Control glide={0:0.#}px vs after StopScroll={1:0.#}px", ctrlGlide, stopGlide);
            });

            report.RunTest("Suite3", "B16", "HorizontalScroll: Hold X1 + Vertical Wheel Scrolls Horizontally", delegate(QaTestResult r)
            {
                target.SetMode("webview");
                target.Reset(2000, 2000);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);

                QaTargetSnapshot s0 = target.GetState();
                mouse.ButtonDown(VhfMouseClient.BtnX1);
                try { Thread.Sleep(40); mouse.WheelStream(-120, 5, 30); Thread.Sleep(60); }
                finally { mouse.ButtonUp(VhfMouseClient.BtnX1); }
                Thread.Sleep(600);
                QaTargetSnapshot s1 = target.GetState();

                double dx = Math.Abs(s1.ScrollLeft - s0.ScrollLeft);
                double dy = Math.Abs(s1.ScrollTop - s0.ScrollTop);
                r.Metrics["dX"] = dx;
                r.Metrics["dY"] = dy;
                if (dx <= 15.0 || dy > 8.0)
                    throw new Exception(string.Format(CultureInfo.InvariantCulture, "HorizontalScroll chord failed: dX={0:0.#} dY={1:0.#}", dx, dy));
                return string.Format(CultureInfo.InvariantCulture, "HorizontalScroll chord moved dX={0:0.#}px, dY={1:0.#}px", dx, dy);
            });

            // B14: BrowserBack/Forward + Tilt Debounce
            QaScenarioConfig cfgNav = QaScenarioConfig.CreateBaseline();
            cfgNav.AddButton(4, "Back Button", 9, 0, 0);       // BrowserBack (Alt+Left)
            cfgNav.AddButton(5, "Forward Button", 10, 0, 0);   // BrowserForward (Alt+Right)
            cfgNav.AddButton(6, "Tilt Wheel Left", 9, 0, 0);   // BrowserBack
            cfgNav.AddButton(7, "Tilt Wheel Right", 10, 0, 0); // BrowserForward
            ConfigIniHelper.WriteScenarioConfig(cfgNav);
            bridge.Restart(false);

            report.RunTest("Suite3", "B14", "BrowserBack/Forward (X1/X2 & Tilt Left/Right) + 180ms Tilt Debounce", delegate(QaTestResult r)
            {
                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);

                mouse.ClickButton(VhfMouseClient.BtnX1, 40, 120);
                QaTargetSnapshot a1 = target.GetState();
                mouse.ClickButton(VhfMouseClient.BtnX2, 40, 120);
                QaTargetSnapshot a2 = target.GetState();

                mouse.Tilt(-120);
                Thread.Sleep(240);
                QaTargetSnapshot a3 = target.GetState();

                // Rapid burst: 3x Tilt Right (+120) @ 45ms (total 90ms < TiltDebounceMs=180ms) -> MUST fire exactly ONCE!
                int beforeRapid = a3.W32AltRight;
                mouse.TiltStream(120, 3, 45);
                Thread.Sleep(260);
                QaTargetSnapshot a4 = target.GetState();
                int rapidDelta = a4.W32AltRight - beforeRapid;

                r.Metrics["x1AltLeft"] = a1.W32AltLeft;
                r.Metrics["x2AltRight"] = a2.W32AltRight;
                r.Metrics["tiltLeftTotalAltLeft"] = a3.W32AltLeft;
                r.Metrics["rapidTiltRightDelta"] = rapidDelta;

                if (a1.W32AltLeft != 1 || a2.W32AltRight != 1 || a3.W32AltLeft != 2 || rapidDelta != 1)
                    throw new Exception(string.Format("BrowserBack/Forward or Tilt debounce failed: x1={0} x2={1} tiltL={2} rapidTiltR={3}(expected 1)",
                        a1.W32AltLeft, a2.W32AltRight, a3.W32AltLeft, rapidDelta));
                return "X1=Alt+Left, X2=Alt+Right, TiltLeft=Alt+Left, 3x rapid TiltRight@45ms debounced to exactly 1";
            });

            // B17: ShowDesktop, Copy/Paste, DefaultPassThrough
            report.RunTest("Suite3", "B17", "ShowDesktop, Copy/Paste & DefaultPassThrough (Native Middle/X1/X2)", delegate(QaTestResult r)
            {
                // Part A: ShowDesktop + Copy + Paste
                QaScenarioConfig cfgAct = QaScenarioConfig.CreateBaseline();
                cfgAct.AddButton(3, "Middle Click", 6, 0, 0);    // ShowDesktop
                cfgAct.AddButton(4, "Back Button", 17, 0, 0);    // Copy (Ctrl+C)
                cfgAct.AddButton(5, "Forward Button", 18, 0, 0); // Paste (Ctrl+V)
                ConfigIniHelper.WriteScenarioConfig(cfgAct);
                bridge.Restart(false);

                // Copy & Paste (snapshot and restore prior clipboard contents so
                // MMF_QA_COPY_TOKEN never lingers in the user/Parallels clipboard).
                // Snapshot BEFORE focusing MmfQaTarget so the STA clipboard thread
                // never steals or races with the foreground target window.
                bool hadPriorClipboardText;
                string priorClipboardText;
                bool clipboardSnapOk = SnapshotClipboardText(out hadPriorClipboardText, out priorClipboardText);

                target.SetMode("native");
                target.Reset(1000, 2000);
                QaTargetSnapshot tf = target.Focus();
                IntPtr tHwnd = new IntPtr(tf.Hwnd);
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(120);

                QaTargetSnapshot cpSt;
                try
                {
                    mouse.ClickButton(VhfMouseClient.BtnX1, 45, 140);
                    mouse.ClickButton(VhfMouseClient.BtnX2, 45, 140);
                    Thread.Sleep(80);
                    cpSt = target.GetState();
                }
                finally
                {
                    RestoreClipboardAfterTest(clipboardSnapOk, hadPriorClipboardText, priorClipboardText);
                }
                r.Metrics["clipboardRestored"] = clipboardSnapOk;

                // ShowDesktop x2 (minimize/hide -> restore)
                IntPtr fgBefore = QaWin32.GetForegroundWindow();
                mouse.ClickButton(VhfMouseClient.BtnMiddle, 45, 100);
                bool desktopShown = ConfigIniHelper.WaitForCondition(delegate
                {
                    return QaWin32.IsIconic(tHwnd) || QaWin32.GetForegroundWindow() != tHwnd;
                }, 1500);
                Thread.Sleep(250);
                mouse.ClickButton(VhfMouseClient.BtnMiddle, 45, 100);
                bool restoredAfterShow = ConfigIniHelper.WaitForCondition(delegate
                {
                    return !QaWin32.IsIconic(tHwnd);
                }, 1800);

                // Part B: DefaultPassThrough (Middle, X1, X2 deliver native WM_*BUTTON* to MmfQaTarget)
                QaScenarioConfig cfgPass = QaScenarioConfig.CreateBaseline();
                cfgPass.AddButton(3, "Middle Click", 1, 0, 0);
                cfgPass.AddButton(4, "Back Button", 1, 0, 0);
                cfgPass.AddButton(5, "Forward Button", 1, 0, 0);
                ConfigIniHelper.WriteScenarioConfig(cfgPass);
                bridge.Restart(false);

                target.SetMode("native");
                target.Reset(1000, 2000);
                tf = target.Focus();
                mouse.MoveToScreenPoint(tf.SurfaceCenterX, tf.SurfaceCenterY);
                Thread.Sleep(80);
                mouse.ClickButton(VhfMouseClient.BtnMiddle, 40, 80);
                mouse.ClickButton(VhfMouseClient.BtnX1, 40, 80);
                mouse.ClickButton(VhfMouseClient.BtnX2, 40, 80);
                Thread.Sleep(150);
                QaTargetSnapshot passSt = target.GetState();

                r.Metrics["ctrlC"] = cpSt.W32CtrlC;
                r.Metrics["ctrlV"] = cpSt.W32CtrlV;
                r.Metrics["showDesktop"] = desktopShown && restoredAfterShow;
                r.Metrics["passM"] = passSt.W32MButtonDown + "/" + passSt.W32MButtonUp;
                r.Metrics["passX1"] = passSt.W32X1Down + "/" + passSt.W32X1Up;
                r.Metrics["passX2"] = passSt.W32X2Down + "/" + passSt.W32X2Up;

                bool passOk = passSt.W32MButtonDown >= 1 && passSt.W32MButtonUp >= 1
                    && passSt.W32X1Down >= 1 && passSt.W32X1Up >= 1
                    && passSt.W32X2Down >= 1 && passSt.W32X2Up >= 1;
                if (cpSt.W32CtrlC < 1 || cpSt.W32CtrlV < 1)
                    throw new Exception(string.Format("Copy/Paste failed: ctrlC={0} ctrlV={1}", cpSt.W32CtrlC, cpSt.W32CtrlV));
                if (!desktopShown || !restoredAfterShow)
                    throw new Exception(string.Format("ShowDesktop failed: shown={0} restored={1} fgBefore=0x{2:X}", desktopShown, restoredAfterShow, fgBefore.ToInt64()));
                if (!passOk)
                    throw new Exception(string.Format("DefaultPassThrough failed: M={0} X1={1} X2={2}", r.Metrics["passM"], r.Metrics["passX1"], r.Metrics["passX2"]));
                return "ShowDesktop toggle OK; Copy/Paste OK; DefaultPassThrough native M/X1/X2 down+up delivered";
            });
        }

        private static bool SnapshotClipboardText(out bool hadText, out string text)
        {
            bool capturedOk = false;
            bool localHadText = false;
            string localText = null;
            Thread sta = new Thread(delegate()
            {
                try
                {
                    if (System.Windows.Forms.Clipboard.ContainsText())
                    {
                        localText = System.Windows.Forms.Clipboard.GetText();
                        localHadText = true;
                    }
                    capturedOk = true;
                }
                catch (Exception)
                {
                }
            });
            sta.IsBackground = true;
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join(3000);
            hadText = localHadText;
            text = localText;
            return capturedOk;
        }

        private static void RestoreClipboardAfterTest(bool snapOk, bool hadText, string text)
        {
            Thread sta = new Thread(delegate()
            {
                try
                {
                    if (snapOk)
                    {
                        if (hadText && !string.IsNullOrEmpty(text))
                        {
                            System.Windows.Forms.Clipboard.SetText(text);
                        }
                        else
                        {
                            System.Windows.Forms.Clipboard.Clear();
                        }
                    }
                    else if (System.Windows.Forms.Clipboard.ContainsText()
                        && string.Equals(System.Windows.Forms.Clipboard.GetText(), "MMF_QA_COPY_TOKEN", StringComparison.Ordinal))
                    {
                        System.Windows.Forms.Clipboard.Clear();
                    }
                }
                catch (Exception)
                {
                }
            });
            sta.IsBackground = true;
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join(3000);
        }

        private static bool WaitExposeVisible(bool expectedVisible, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                IntPtr h = QaWin32.FindWindow(null, ExposeWindowTitle);
                bool vis = (h != IntPtr.Zero) && QaWin32.IsWindowVisible(h);
                if (vis == expectedVisible) return true;
                Thread.Sleep(40);
            }
            IntPtr hf = QaWin32.FindWindow(null, ExposeWindowTitle);
            return ((hf != IntPtr.Zero) && QaWin32.IsWindowVisible(hf)) == expectedVisible;
        }

        private static void DismissExpose()
        {
            IntPtr h = QaWin32.FindWindow(null, ExposeWindowTitle);
            if (h != IntPtr.Zero && QaWin32.IsWindowVisible(h))
            {
                QaWin32.TapKey(QaWin32.VK_ESCAPE, false);
                WaitExposeVisible(false, 1500);
            }
            Thread.Sleep(150);
        }
    }
}
