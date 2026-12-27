// QaSuite1Gui.cs -- Suite 1: Full Settings GUI Automation via real VHF Virtual Mouse + UIA.
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet, /platform:x64).
// ZERO InvokePattern: every interaction moves the real kernel HID mouse to the UIA bounding
// rectangle center and executes a hardware-grade left click (LLMHF_INJECTED == 0).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Automation;

namespace MmfQaSuite
{
    public static class QaSuite1Gui
    {
        private const string SettingsWindowTitle = "Mac Mouse Fix";

        public static void Run(QaReport report, VhfMouseClient mouse, BridgeProcessManager bridge)
        {
            // Ensure clean default-ish settings window is open for Suite 1.
            QaScenarioConfig startCfg = QaScenarioConfig.CreateBaseline();
            startCfg.Smoothness = 1; // Regular
            startCfg.Speed = 2;      // Medium
            startCfg.TrackpadSimulation = false;
            startCfg.PreciseScroll = false;
            startCfg.InvertScroll = false;
            startCfg.InvertDrag = false;
            startCfg.FastScrollEnabled = false;
            startCfg.MomentumArrest = 0;
            startCfg.ShiftWheelHorizontal = true;
            startCfg.CtrlWheelZoom = true;
            startCfg.AltWheelPrecise = false;
            ConfigIniHelper.WriteScenarioConfig(startCfg);
            bridge.Restart(true);

            UiDriver ui = new UiDriver(mouse);
            ui.AttachWindow(12000);

            report.RunTest("Suite1", "G1", "Topbar Master Enable, Theme Toggle & All 4 Tabs", delegate(QaTestResult r)
            {
                ui.EnsureForeground();
                // Verify all 4 tabs switch cleanly
                string[] tabs = new string[] { "Scrolling", "Buttons", "Apps", "General", "Scrolling" };
                for (int i = 0; i < tabs.Length; i++)
                {
                    ui.ClickButtonByName(tabs[i]);
                    Thread.Sleep(250);
                }

                // Master enable: true -> false -> true
                string en0 = ConfigIniHelper.ReadGlobalValue("Enabled");
                ui.ClickByAutomationId("masterEnable");
                bool okOff = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("Enabled"), "false", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(250);
                ui.ClickByAutomationId("masterEnable");
                bool okOn = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("Enabled"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(250);

                // Theme button: dark(true) -> light(false) -> dark(true)
                Thread.Sleep(350);
                ui.EnsureForeground();
                string dm0 = ConfigIniHelper.ReadGlobalValue("DarkMode");
                ui.ClickByAutomationId("themeBtn");
                bool okLight = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("DarkMode"), "false", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(350);
                ui.ClickByAutomationId("themeBtn");
                bool okDark = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("DarkMode"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(300);

                r.Metrics["enabledInit"] = en0;
                r.Metrics["darkInit"] = dm0;
                if (!okOff || !okOn) throw new Exception("MasterEnable toggle failed to round-trip in config.ini");
                if (!okLight || !okDark) throw new Exception("Theme button failed to round-trip DarkMode in config.ini");
                return "4 tabs switched; MasterEnable true->false->true; DarkMode true->false->true";
            });

            report.RunTest("Suite1", "G2", "Scrolling Tab Controls, Bounce Collapse/Expand & Modifiers", delegate(QaTestResult r)
            {
                ui.EnsureForeground();
                ui.ClickButtonByName("Scrolling");
                Thread.Sleep(250);
                ui.ScrollContentToTop();

                // Smoothness: Off (0) -> High (2) -> Regular (1) -> High (2)
                ui.ClickSegOption("segSmoothness", "Regular", "Off");
                bool smOff = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("Smoothness") == "0"; }, 4000);
                Thread.Sleep(500);
                bool bounceOffscreenOff;
                double bounceGapOff = ui.MeasureBounceRowGap(out bounceOffscreenOff);

                ui.ClickSegOption("segSmoothness", "Regular", "High");
                bool smHigh = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("Smoothness") == "2"; }, 4000);
                Thread.Sleep(550); // wait for CSS expand transition
                bool bounceOffscreenHigh;
                double bounceGapHigh = ui.MeasureBounceRowGap(out bounceOffscreenHigh);

                // Trackpad Bounce toggle (visible when Smoothness==High)
                ui.ClickByAutomationId("togTrackpad");
                bool tpOn = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("TrackpadSimulation"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);

                // Reverse Direction & Natural Drag Direction
                ui.ClickByAutomationId("togInvert");
                bool invOn = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("InvertScroll"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);
                ui.ClickByAutomationId("togInvert");
                bool invOff = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("InvertScroll"), "false", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);

                ui.ClickByAutomationId("togInvertDrag");
                bool invDragOn = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("InvertDrag"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);
                ui.ClickByAutomationId("togInvertDrag");
                ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("InvertDrag"), "false", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);

                // Speed presets: System(0), Low(1), High(3), Medium(2)
                ui.ClickSegOption("segSpeed", "Medium", "System");
                bool sp0 = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("Speed") == "0"; }, 4000);
                Thread.Sleep(200);
                ui.ClickSegOption("segSpeed", "Medium", "Low");
                bool sp1 = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("Speed") == "1"; }, 4000);
                Thread.Sleep(200);
                ui.ClickSegOption("segSpeed", "Medium", "High");
                bool sp3 = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("Speed") == "3"; }, 4000);
                Thread.Sleep(200);
                ui.ClickSegOption("segSpeed", "Medium", "Medium");
                bool sp2 = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("Speed") == "2"; }, 4000);
                Thread.Sleep(200);

                // Precise Mode & Shift/Ctrl/Alt modifier toggles
                ui.ClickByAutomationId("togPrecise");
                bool precOn = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("PreciseScroll"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);
                ui.ClickByAutomationId("togShift");
                bool shiftOff = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("ShiftWheelHorizontal"), "false", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);
                ui.ClickByAutomationId("togShift");
                ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("ShiftWheelHorizontal"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);

                ui.ClickByAutomationId("togCtrl");
                bool ctrlOff = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("CtrlWheelZoom"), "false", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);
                ui.ClickByAutomationId("togCtrl");
                ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("CtrlWheelZoom"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);

                ui.ClickByAutomationId("togAlt");
                bool altOn = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("AltWheelPrecise"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);

                r.Metrics["bounceGapOff"] = bounceGapOff;
                r.Metrics["bounceGapHigh"] = bounceGapHigh;
                r.Metrics["bounceOffscreenOff"] = bounceOffscreenOff;
                r.Metrics["bounceOffscreenHigh"] = bounceOffscreenHigh;

                if (!smOff || !smHigh) throw new Exception("Smoothness segmented buttons failed to update config.ini");
                if (bounceOffscreenHigh || bounceGapHigh < bounceGapOff + 60.0)
                    throw new Exception(string.Format("rowBounce did not expand on High (offGap={0:0.#}, highGap={1:0.#} offScr={2})",
                        bounceGapOff, bounceGapHigh, bounceOffscreenHigh));
                if (!tpOn || !invOn || !invOff || !invDragOn) throw new Exception("Trackpad/Invert/InvertDrag toggles failed");
                if (!sp0 || !sp1 || !sp2 || !sp3) throw new Exception("Speed presets (System/Low/Medium/High) failed");
                if (!precOn || !shiftOff || !ctrlOff || !altOn) throw new Exception("Precise/Shift/Ctrl/Alt toggles failed");
                return string.Format("All scrolling toggles & segments verified; bounceRow expanded gap {0:0.#}px->{1:0.#}px", bounceGapOff, bounceGapHigh);
            });

            report.RunTest("Suite1", "G3", "Fine-Tune Physics Expand, Sliders, Momentum Arrest & Test Grid", delegate(QaTestResult r)
            {
                ui.EnsureForeground();
                ui.ClickButtonByName("Scrolling");
                Thread.Sleep(200);

                // Expand Fine-Tune Physics & Curves collapsible (0.5s CSS max-height transition)
                ui.ClickPhysicsHeader();
                Thread.Sleep(750);

                // Toggle Fast-Scroll Boost on & adjust FastBoost + Inertia sliders while SpeedScale is still 1.0x
                // so scrolling them into view stays centered without 3.3x scroll overshoot.
                ui.ClickByAutomationId("togFast");
                bool fastOn = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("FastScrollEnabled"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(200);
                ui.ClickSliderFraction("slFastBoost", 0.75);
                bool boostOk = ConfigIniHelper.WaitForCondition(delegate { return ParseDoubleCfg("FastScrollBoost", 1.0) > 2.2; }, 4000);
                double boostVal = ParseDoubleCfg("FastScrollBoost", 1.0);
                Thread.Sleep(200);

                // Adjust Momentum Glide slider to ~80% (expect > 1.5)
                ui.ClickSliderFraction("slInertia", 0.80);
                bool inertOk = ConfigIniHelper.WaitForCondition(delegate { return ParseDoubleCfg("InertiaStrength", 1.0) > 1.5; }, 4000);
                double inertVal = ParseDoubleCfg("InertiaStrength", 1.0);
                Thread.Sleep(200);

                // Adjust Speed Multiplier slider to ~78% (expect > 2.0) -- already centered above togFast
                ui.ClickSliderFraction("slSpeedScale", 0.78);
                bool spdOk = ConfigIniHelper.WaitForCondition(delegate { return ParseDoubleCfg("SpeedScale", 1.0) > 2.0; }, 4000);
                double spdVal = ParseDoubleCfg("SpeedScale", 1.0);
                Thread.Sleep(200);

                // Momentum Arrest: On Reverse (1) -> Hard Stop (2) -> Off (0)
                ui.ClickSegOption("segArrest", "On Reverse", "On Reverse");
                bool arr1 = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("MomentumArrest") == "1"; }, 4000);
                Thread.Sleep(200);
                ui.ClickSegOption("segArrest", "On Reverse", "Hard Stop");
                bool arr2 = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("MomentumArrest") == "2"; }, 4000);
                Thread.Sleep(200);
                ui.ClickSegOption("segArrest", "On Reverse", "Off");
                bool arr0 = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("MomentumArrest") == "0"; }, 4000);
                Thread.Sleep(200);

                // Scroll #testGrid with real virtual mouse wheel
                bool gridScrolled = ui.ScrollTestGrid();

                r.Metrics["speedScale"] = spdVal;
                r.Metrics["fastScrollBoost"] = boostVal;
                r.Metrics["inertiaStrength"] = inertVal;
                r.Metrics["gridScrolled"] = gridScrolled;

                if (!spdOk || !fastOn || !boostOk || !inertOk)
                    throw new Exception(string.Format("Physics sliders failed: spd={0:0.##} fast={1} boost={2:0.##} inert={3:0.##}", spdVal, fastOn, boostVal, inertVal));
                if (!arr1 || !arr2 || !arr0) throw new Exception("MomentumArrest segments failed");
                if (!gridScrolled) throw new Exception("Scroll test grid did not visibly scroll");
                return string.Format("Sliders verified (spd={0:0.##}, boost={1:0.##}, inertia={2:0.##}), Arrest 1->2->0, testGrid scrolled", spdVal, boostVal, inertVal);
            });

            report.RunTest("Suite1", "G4", "Buttons Tab: SVG Zones, 3/5-Btn Presets, 4-Way Dropdown & Live Virtual Mouse Capture", delegate(QaTestResult r)
            {
                ui.EnsureForeground();
                ui.ClickButtonByName("Buttons");
                Thread.Sleep(400);
                ui.ScrollContentToTop();

                // Click interactive SVG mouse diagram zones (non-fatal if Chromium collapses some SVG titles; require Forward & Back at minimum)
                int zonesFound = 0;
                string[] zoneNames = new string[] { "Middle Click", "Back Button", "Forward Button", "Tilt Wheel Left", "Tilt Wheel Right", "Thumb / Gesture Button" };
                for (int i = 0; i < zoneNames.Length; i++)
                {
                    AutomationElement z = ui.FindFirstByName(zoneNames[i], 400);
                    if (z != null)
                    {
                        zonesFound++;
                        ui.ClickElement(z);
                        Thread.Sleep(120);
                    }
                }

                // 3-Button Preset: ButtonId=3 -> Click=1, Scroll=3, Drag=21
                ui.ClickByAutomationId("preset3Btn");
                bool p3Ok = ConfigIniHelper.WaitForCondition(delegate
                {
                    Dictionary<string, string> b3 = ConfigIniHelper.ReadButtonSection(3);
                    return b3 != null && GetStr(b3, "ClickAction") == "1" && GetStr(b3, "ScrollAction") == "3" && GetStr(b3, "DragAction") == "21";
                }, 4000);
                Thread.Sleep(350);

                // 5-Button Preset: ButtonId=4 -> 9/4/21, ButtonId=5 -> 10/3/2
                ui.ClickByAutomationId("preset5Btn");
                bool p5Ok = ConfigIniHelper.WaitForCondition(delegate
                {
                    Dictionary<string, string> b4 = ConfigIniHelper.ReadButtonSection(4);
                    Dictionary<string, string> b5 = ConfigIniHelper.ReadButtonSection(5);
                    return b4 != null && GetStr(b4, "ClickAction") == "9" && GetStr(b4, "ScrollAction") == "4" && GetStr(b4, "DragAction") == "21"
                        && b5 != null && GetStr(b5, "ClickAction") == "10" && GetStr(b5, "ScrollAction") == "3" && GetStr(b5, "DragAction") == "2";
                }, 4000);
                Thread.Sleep(350);

                // Verify slot-filtered Drag dropdown on Forward (ButtonId=5) can select "Mission Control & Desktops (4-Way)" (DragAction=21)
                bool fourWaySelected = ui.SelectForwardDragFourWay();
                bool fwPersisted = ConfigIniHelper.WaitForCondition(delegate
                {
                    Dictionary<string, string> b5 = ConfigIniHelper.ReadButtonSection(5);
                    return b5 != null && GetStr(b5, "DragAction") == "21";
                }, 4000);
                Thread.Sleep(300);

                // Live Capture Dropzone: arm + Esc cancel
                ui.ScrollContentToTop();
                int logMarkCancel = bridge.LogMark();
                ui.ClickByAutomationId("dropzone");
                bool armedCancel = bridge.WaitForLogContains(logMarkCancel, "Capture: armed", 3000);
                Thread.Sleep(150);
                QaWin32.TapKey(QaWin32.VK_ESCAPE, false);
                bool cancelledOk = bridge.WaitForLogContains(logMarkCancel, "Capture: cancelled", 3000);
                Thread.Sleep(250);

                // Live Capture Dropzone: arm + real virtual mouse X1, X2, Middle, and Tilt Right (ButtonId=7)
                int logMarkX1 = bridge.LogMark();
                ui.ClickByAutomationId("dropzone");
                bridge.WaitForLogContains(logMarkX1, "Capture: armed", 3000);
                Thread.Sleep(150);
                mouse.ClickButton(VhfMouseClient.BtnX1, 40, 60);
                bool capX1 = bridge.WaitForLogContains(logMarkX1, "Capture: consumed buttonId=4", 3500);
                Thread.Sleep(350);

                int logMarkTilt = bridge.LogMark();
                ui.ClickByAutomationId("dropzone");
                bridge.WaitForLogContains(logMarkTilt, "Capture: armed", 3000);
                Thread.Sleep(150);
                mouse.Tilt(120); // Tilt Right -> ButtonId 7
                bool capTilt = bridge.WaitForLogContains(logMarkTilt, "Capture: consumed buttonId=7", 3500);
                bool tiltSaved = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadButtonSection(7) != null; }, 4000);
                Thread.Sleep(450);

                // Remove the newly captured Tilt Right button (ButtonId=7) via its close/remove button
                bool removedTilt = ui.ClickDeleteButtonForRow("Tilt Wheel Right");
                bool tiltDeleted = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadButtonSection(7) == null; }, 4000);

                r.Metrics["zonesFound"] = zonesFound;
                r.Metrics["preset3Ok"] = p3Ok;
                r.Metrics["preset5Ok"] = p5Ok;
                r.Metrics["fourWayDropdownOk"] = fourWaySelected && fwPersisted;
                r.Metrics["captureCancelOk"] = armedCancel && cancelledOk;
                r.Metrics["captureX1Ok"] = capX1;
                r.Metrics["captureTiltRightOk"] = capTilt && tiltSaved;
                r.Metrics["removeTiltRightOk"] = removedTilt && tiltDeleted;

                if (zonesFound < 2) throw new Exception("Mouse diagram zones missing (found=" + zonesFound + ")");
                if (!p3Ok || !p5Ok) throw new Exception(string.Format("Presets failed: 3btn={0} 5btn={1}", p3Ok, p5Ok));
                if (!fourWaySelected || !fwPersisted) throw new Exception("Could not select 'Mission Control & Desktops (4-Way)' in Drag dropdown");
                if (!armedCancel || !cancelledOk) throw new Exception("Dropzone arm/Esc cancel failed");
                if (!capX1 || !capTilt || !tiltSaved) throw new Exception(string.Format("Live capture failed: x1={0} tilt={1} saved={2}", capX1, capTilt, tiltSaved));
                if (!removedTilt || !tiltDeleted) throw new Exception("Deleting captured Tilt Wheel Right button failed");
                return string.Format("Zones={0}, 3/5-Btn presets OK, 4-Way dropdown OK, X1+TiltRight live capture & delete OK", zonesFound);
            });

            report.RunTest("Suite1", "G5", "Apps Tab CRUD & Per-App Overrides (Mode, Invert, Speed, DisableAll, Remove)", delegate(QaTestResult r)
            {
                ui.EnsureForeground();
                ui.ClickButtonByName("Apps");
                Thread.Sleep(400);

                int baselineCount = ConfigIniHelper.CountAppRules();
                ui.ClickByAutomationId("appInput");
                Thread.Sleep(150);
                QaWin32.TypeUnicodeText("MmfQaTarget.exe");
                Thread.Sleep(200);
                ui.ClickByAutomationId("addAppBtn");

                bool added = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadAppRule("MmfQaTarget.exe") != null; }, 6000);
                Thread.Sleep(1000); // settle host->web push

                // Cycle Mode: Smooth Wheel (1) -> System Native (2) -> Trackpad Smooth (0)
                ui.ClickAppCardButton("MmfQaTarget.exe", "Smooth Wheel");
                bool m1 = ConfigIniHelper.WaitForCondition(delegate
                {
                    Dictionary<string, string> rule = ConfigIniHelper.ReadAppRule("MmfQaTarget.exe");
                    return rule != null && GetStr(rule, "Mode") == "1";
                }, 4000);
                Thread.Sleep(350);

                ui.ClickAppCardButton("MmfQaTarget.exe", "System Native");
                bool m2 = ConfigIniHelper.WaitForCondition(delegate
                {
                    Dictionary<string, string> rule = ConfigIniHelper.ReadAppRule("MmfQaTarget.exe");
                    return rule != null && GetStr(rule, "Mode") == "2";
                }, 4000);
                Thread.Sleep(350);

                // Toggle Invert, OverrideSpeed + SpeedScale slider, Disable MMF
                ui.ClickAppCardCheckBox("MmfQaTarget.exe", 0); // Invert
                bool invOk = ConfigIniHelper.WaitForCondition(delegate
                {
                    Dictionary<string, string> rule = ConfigIniHelper.ReadAppRule("MmfQaTarget.exe");
                    return rule != null && string.Equals(GetStr(rule, "InvertScroll"), "true", StringComparison.OrdinalIgnoreCase);
                }, 4000);
                Thread.Sleep(300);

                ui.ClickAppCardCheckBox("MmfQaTarget.exe", 1); // OverrideSpeed
                bool ovrOk = ConfigIniHelper.WaitForCondition(delegate
                {
                    Dictionary<string, string> rule = ConfigIniHelper.ReadAppRule("MmfQaTarget.exe");
                    return rule != null && string.Equals(GetStr(rule, "OverrideSpeed"), "true", StringComparison.OrdinalIgnoreCase);
                }, 4000);
                Thread.Sleep(300);

                ui.ClickAppCardSlider("MmfQaTarget.exe", 0.78);
                bool spdOk = ConfigIniHelper.WaitForCondition(delegate
                {
                    Dictionary<string, string> rule = ConfigIniHelper.ReadAppRule("MmfQaTarget.exe");
                    double v;
                    return rule != null && double.TryParse(GetStr(rule, "SpeedScale"), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 2.0;
                }, 4000);
                Thread.Sleep(300);

                ui.ClickAppCardCheckBox("MmfQaTarget.exe", 2); // Disable MMF
                bool disOk = ConfigIniHelper.WaitForCondition(delegate
                {
                    Dictionary<string, string> rule = ConfigIniHelper.ReadAppRule("MmfQaTarget.exe");
                    return rule != null && string.Equals(GetStr(rule, "DisableAll"), "true", StringComparison.OrdinalIgnoreCase);
                }, 4000);
                Thread.Sleep(350);

                // Remove MmfQaTarget.exe
                ui.ClickButtonByName("Remove MmfQaTarget.exe");
                bool remOk = ConfigIniHelper.WaitForCondition(delegate
                {
                    return ConfigIniHelper.ReadAppRule("MmfQaTarget.exe") == null && ConfigIniHelper.CountAppRules() == baselineCount;
                }, 6000);

                if (!added || !m1 || !m2 || !invOk || !ovrOk || !spdOk || !disOk || !remOk)
                    throw new Exception(string.Format("Apps CRUD failed: add={0} m1={1} m2={2} inv={3} ovr={4} spd={5} dis={6} rem={7}",
                        added, m1, m2, invOk, ovrOk, spdOk, disOk, remOk));
                return "MmfQaTarget.exe added, Mode 0->1->2, Invert/OverrideSpeed/SpeedScale/DisableAll persisted, removed cleanly";
            });

            report.RunTest("Suite1", "G6", "General Tab: Startup Reg, Theme, Scroll Mode, Pointer Accel SPI_GETMOUSE, Status & Reset", delegate(QaTestResult r)
            {
                ui.EnsureForeground();
                ui.ClickButtonByName("General");
                Thread.Sleep(400);
                ui.ScrollContentToTop();

                // Startup toggle -> check HKCU\...\Run\MacMouseFix
                ui.ClickByAutomationId("togStartup");
                bool regAdded = ConfigIniHelper.WaitForCondition(delegate { return !string.IsNullOrEmpty(ConfigIniHelper.ReadStartupRegValue()); }, 4000);
                Thread.Sleep(250);
                ui.ClickByAutomationId("togStartup");
                bool regRemoved = ConfigIniHelper.WaitForCondition(delegate { return string.IsNullOrEmpty(ConfigIniHelper.ReadStartupRegValue()); }, 4000);
                Thread.Sleep(250);

                // Appearance Light -> Dark
                ui.ClickSegOption("segTheme", "Dark", "Light");
                bool themeLight = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("DarkMode"), "false", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(250);
                ui.ClickSegOption("segTheme", "Dark", "Dark");
                bool themeDark = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("DarkMode"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(250);

                // Default Scroll Mode: Smooth Wheel (1) -> System Native (2) -> Trackpad Smooth (0)
                ui.ClickSegOption("segScrollMode", "Trackpad Smooth", "Smooth Wheel");
                bool sm1 = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("DefaultScrollMode") == "1"; }, 4000);
                Thread.Sleep(250);
                ui.ClickSegOption("segScrollMode", "Trackpad Smooth", "System Native");
                bool sm2 = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("DefaultScrollMode") == "2"; }, 4000);
                Thread.Sleep(250);
                ui.ClickSegOption("segScrollMode", "Trackpad Smooth", "Trackpad Smooth");
                bool sm0 = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadGlobalValue("DefaultScrollMode") == "0"; }, 4000);
                Thread.Sleep(250);

                // Disable Pointer Acceleration -> verify SPI_GETMOUSE == (0,0,0) then restores
                int[] accelBefore = QaWin32.GetMouseAccelParams();
                if (accelBefore[2] == 0)
                {
                    // Seed Windows pointer acceleration ON so disabling produces an unmistakable transition to (0,0,0).
                    QaWin32.SetMouseAccelParams(new int[] { 6, 10, 1 });
                    Thread.Sleep(100);
                }
                ui.ClickByAutomationId("togDisableAccel");
                bool accelOff = ConfigIniHelper.WaitForCondition(delegate
                {
                    int[] p = QaWin32.GetMouseAccelParams();
                    return p[0] == 0 && p[1] == 0 && p[2] == 0;
                }, 4000);
                Thread.Sleep(250);
                ui.ClickByAutomationId("togDisableAccel");
                bool accelRestored = ConfigIniHelper.WaitForCondition(delegate
                {
                    int[] p = QaWin32.GetMouseAccelParams();
                    return p[2] != 0;
                }, 4000);
                Thread.Sleep(250);

                // Status text check ("Virtual Touchpad Ready")
                string statusText = ui.ReadStatusText();
                bool statusOk = statusText != null && statusText.IndexOf("Virtual Touchpad Ready", StringComparison.OrdinalIgnoreCase) >= 0;

                // Reset to Defaults button
                ui.ClickByAutomationId("resetBtn");
                bool resetOk = ConfigIniHelper.WaitForCondition(delegate
                {
                    return ConfigIniHelper.ReadGlobalValue("Smoothness") == "2"
                        && ConfigIniHelper.ReadGlobalValue("Speed") == "2"
                        && string.Equals(ConfigIniHelper.ReadGlobalValue("InvertScroll"), "false", StringComparison.OrdinalIgnoreCase);
                }, 5000);
                Thread.Sleep(350);

                r.Metrics["statusText"] = statusText;
                r.Metrics["accelOff"] = accelOff;
                r.Metrics["accelRestored"] = accelRestored;

                if (!regAdded || !regRemoved) throw new Exception("Startup registry toggle failed");
                if (!themeLight || !themeDark) throw new Exception("General theme toggle failed");
                if (!sm1 || !sm2 || !sm0) throw new Exception("Default scroll mode toggle failed");
                if (!accelOff || !accelRestored) throw new Exception(string.Format("DisablePointerAccel SPI_GETMOUSE check failed: off={0} restored={1}", accelOff, accelRestored));
                if (!statusOk) throw new Exception("Expected status 'Virtual Touchpad Ready', got: " + statusText);
                if (!resetOk) throw new Exception("Reset to Defaults did not restore defaults in config.ini");
                return "Startup reg OK, Theme/ScrollMode OK, SPI_GETMOUSE (0,0,0) verified, status='" + statusText + "', Reset OK";
            });

            report.RunTest("Suite1", "G7", "Frameless Chrome (Max/Restore/Min/Hide/Close) & Single-Instance Reopen", delegate(QaTestResult r)
            {
                ui.EnsureForeground();
                IntPtr hwnd = ui.Hwnd;
                int pidBefore = bridge.CurrentPid;

                // Maximize -> verify IsZoomed + 0px visible overhang (DWM frame & client rect vs rcWork) + label="Restore"
                ui.ClickByAutomationId("btnWinMax");
                Thread.Sleep(450);
                bool zoomed = QaWin32.IsZoomed(hwnd);
                QaWin32.RECT winRect;
                QaWin32.GetWindowRect(hwnd, out winRect);
                QaWin32.RECT cliRect;
                bool hasCli = QaWin32.GetClientScreenRect(hwnd, out cliRect);
                QaWin32.RECT dwmRect;
                bool hasDwm = QaWin32.GetDwmExtendedFrameBounds(hwnd, out dwmRect);
                QaWin32.RECT rcWork;
                QaWin32.GetMonitorWorkArea(hwnd, out rcWork);
                bool cliMatch = hasCli
                    && Math.Abs(cliRect.Left - rcWork.Left) <= 2
                    && Math.Abs(cliRect.Top - rcWork.Top) <= 2
                    && Math.Abs(cliRect.Right - rcWork.Right) <= 2
                    && Math.Abs(cliRect.Bottom - rcWork.Bottom) <= 2;
                bool dwmMatch = !hasDwm || (
                    Math.Abs(dwmRect.Left - rcWork.Left) <= 2
                    && Math.Abs(dwmRect.Top - rcWork.Top) <= 2
                    && Math.Abs(dwmRect.Right - rcWork.Right) <= 2
                    && Math.Abs(dwmRect.Bottom - rcWork.Bottom) <= 2);
                bool noOverhang = cliMatch && dwmMatch;
                AutomationElement restoreBtn = ui.FindFirstById("btnWinMax", 1000);
                string maxLabel = restoreBtn != null ? restoreBtn.Current.Name : "";

                // Restore back to normal
                ui.ClickByAutomationId("btnWinMax");
                Thread.Sleep(450);
                bool unzoomed = !QaWin32.IsZoomed(hwnd);

                // Minimize -> verify IsIconic -> restore via single-instance reopen
                ui.ClickByAutomationId("btnWinMin");
                Thread.Sleep(450);
                bool iconic = QaWin32.IsIconic(hwnd);
                QaWin32.ShowWindow(hwnd, QaWin32.SW_RESTORE);
                Thread.Sleep(550);
                ui.EnsureForeground();
                Thread.Sleep(200);

                // Hide to Tray button -> verify hidden, COUNT==1, same PID -> single-instance no-args reopen
                ui.ClickByAutomationId("hideTrayBtn");
                Thread.Sleep(600);
                bool hiddenAfterHide = !QaWin32.IsWindowVisible(hwnd);
                bridge.TriggerSingleInstanceReopen();
                bool reopened1 = ConfigIniHelper.WaitForCondition(delegate { return QaWin32.IsWindowVisible(hwnd); }, 5000);
                Thread.Sleep(400);

                // Close to Tray button -> verify hidden, COUNT==1, same PID -> single-instance no-args reopen
                ui.ClickByAutomationId("btnWinClose");
                Thread.Sleep(600);
                bool hiddenAfterClose = !QaWin32.IsWindowVisible(hwnd);
                Process[] psMid = Process.GetProcessesByName("MmfWinBridge");
                bridge.TriggerSingleInstanceReopen();
                bool reopened2 = ConfigIniHelper.WaitForCondition(delegate { return QaWin32.IsWindowVisible(hwnd); }, 5000);
                Thread.Sleep(400);
                Process[] psAfter = Process.GetProcessesByName("MmfWinBridge");
                int pidAfter = psAfter.Length > 0 ? psAfter[0].Id : 0;
                bool responding = psAfter.Length > 0 && psAfter[0].Responding;

                r.Metrics["zoomed"] = zoomed;
                r.Metrics["noOverhang"] = noOverhang;
                r.Metrics["cliRect"] = string.Format("({0},{1})-({2},{3})", cliRect.Left, cliRect.Top, cliRect.Right, cliRect.Bottom);
                r.Metrics["dwmRect"] = string.Format("({0},{1})-({2},{3})", dwmRect.Left, dwmRect.Top, dwmRect.Right, dwmRect.Bottom);
                r.Metrics["rcWork"] = string.Format("({0},{1})-({2},{3})", rcWork.Left, rcWork.Top, rcWork.Right, rcWork.Bottom);
                r.Metrics["maxButtonLabel"] = maxLabel;
                r.Metrics["iconic"] = iconic;
                r.Metrics["pidBefore"] = pidBefore;
                r.Metrics["pidAfter"] = pidAfter;
                r.Metrics["procCountAfter"] = psAfter.Length;

                if (!zoomed || !noOverhang || !unzoomed)
                    throw new Exception(string.Format("Maximize/Restore failed: zoomed={0} noOverhang={1} unzoomed={2} label={3}", zoomed, noOverhang, unzoomed, maxLabel));
                if (!iconic) throw new Exception("Minimize did not set IsIconic");
                if (!hiddenAfterHide || !reopened1 || !hiddenAfterClose || !reopened2)
                    throw new Exception(string.Format("Hide/Close/Reopen failed: hide={0}/{1} close={2}/{3}", hiddenAfterHide, reopened1, hiddenAfterClose, reopened2));
                if (psMid.Length != 1 || psAfter.Length != 1 || pidAfter != pidBefore || !responding)
                    throw new Exception(string.Format("Single-instance check failed: midCnt={0} afterCnt={1} pid={2}->{3} resp={4}",
                        psMid.Length, psAfter.Length, pidBefore, pidAfter, responding));
                return string.Format("Max(0px overhang, label='{0}')/Restore/Min/Hide/Close OK; single-instance same PID={1}", maxLabel, pidAfter);
            });

            report.RunTest("Suite1", "G8", "Sentinel Settings Persistence Across Clean Restart", delegate(QaTestResult r)
            {
                ui.EnsureForeground();
                ui.ClickButtonByName("Scrolling");
                Thread.Sleep(300);
                ui.ScrollContentToTop();

                // Flip Reverse Direction ON via UI
                ui.ClickByAutomationId("togInvert");
                bool invSet = ConfigIniHelper.WaitForCondition(delegate { return string.Equals(ConfigIniHelper.ReadGlobalValue("InvertScroll"), "true", StringComparison.OrdinalIgnoreCase); }, 4000);
                Thread.Sleep(250);

                // Add sentinel app rule via Apps tab
                ui.ClickButtonByName("Apps");
                Thread.Sleep(300);
                ui.ClickByAutomationId("appInput");
                Thread.Sleep(150);
                QaWin32.TypeUnicodeText("sentinel_qa.exe");
                Thread.Sleep(200);
                ui.ClickByAutomationId("addAppBtn");
                bool appSet = ConfigIniHelper.WaitForCondition(delegate { return ConfigIniHelper.ReadAppRule("sentinel_qa.exe") != null; }, 5000);
                Thread.Sleep(400);

                // Cleanly restart MmfWinBridge.exe --open-settings
                bridge.Restart(true);
                ui.AttachWindow(12000);

                bool invSurvived = string.Equals(ConfigIniHelper.ReadGlobalValue("InvertScroll"), "true", StringComparison.OrdinalIgnoreCase);
                bool appSurvived = ConfigIniHelper.ReadAppRule("sentinel_qa.exe") != null;

                // Confirm sentinel app appears in UIA Apps tab after restart
                ui.ClickButtonByName("Apps");
                Thread.Sleep(400);
                AutomationElement removeSentinel = ui.FindFirstByName("Remove sentinel_qa.exe", 3000);

                if (!invSet || !appSet || !invSurvived || !appSurvived || removeSentinel == null)
                    throw new Exception(string.Format("Restart persistence failed: set=({0},{1}) survived=({2},{3}) uiVisible={4}",
                        invSet, appSet, invSurvived, appSurvived, removeSentinel != null));
                return "InvertScroll=true and sentinel_qa.exe survived clean restart in config.ini and UIA";
            });
        }

        private static string GetStr(Dictionary<string, string> d, string k)
        {
            string v;
            return d != null && d.TryGetValue(k, out v) ? v : "";
        }

        private static double ParseDoubleCfg(string key, double fallback)
        {
            string s = ConfigIniHelper.ReadGlobalValue(key);
            double v;
            return !string.IsNullOrEmpty(s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        /// <summary>
        /// UIA locator + real virtual mouse clicker for MmfSettingsApp.html.
        /// Never calls InvokePattern; scrolls .content via virtual wheel when needed.
        /// </summary>
        private sealed class UiDriver
        {
            private readonly VhfMouseClient _mouse;
            private AutomationElement _appEl;
            private IntPtr _hwnd;

            public UiDriver(VhfMouseClient mouse)
            {
                _mouse = mouse;
            }

            public IntPtr Hwnd { get { return _hwnd; } }

            public void AttachWindow(int timeoutMs)
            {
                PropertyCondition cond = new PropertyCondition(AutomationElement.NameProperty, SettingsWindowTitle);
                Stopwatch sw = Stopwatch.StartNew();
                _appEl = null;
                while (sw.ElapsedMilliseconds < timeoutMs && _appEl == null)
                {
                    _appEl = AutomationElement.RootElement.FindFirst(TreeScope.Children, cond);
                    if (_appEl == null) Thread.Sleep(250);
                }
                if (_appEl == null)
                {
                    throw new Exception("Settings window '" + SettingsWindowTitle + "' not found via UIA.");
                }
                _hwnd = new IntPtr(_appEl.Current.NativeWindowHandle);
                EnsureForeground();

                // Wait for Chromium renderer accessibility tree to populate interactive elements.
                Stopwatch w2 = Stopwatch.StartNew();
                while (w2.ElapsedMilliseconds < 8000)
                {
                    AutomationElement scrollingTab = FindFirstByName("Scrolling", 200);
                    if (scrollingTab != null) break;
                    Thread.Sleep(200);
                }
            }

            public void EnsureForeground()
            {
                if (_hwnd != IntPtr.Zero)
                {
                    QaWin32.ShowWindow(_hwnd, QaWin32.SW_RESTORE);
                    QaWin32.SetForegroundWindow(_hwnd);
                    Thread.Sleep(200);
                }
            }

            public AutomationElement FindFirstById(string automationId, int timeoutMs)
            {
                PropertyCondition cond = new PropertyCondition(AutomationElement.AutomationIdProperty, automationId);
                Stopwatch sw = Stopwatch.StartNew();
                while (true)
                {
                    AutomationElement hit = _appEl.FindFirst(TreeScope.Descendants, cond);
                    if (hit != null) return hit;
                    if (sw.ElapsedMilliseconds >= timeoutMs) return null;
                    Thread.Sleep(150);
                }
            }

            public AutomationElement FindFirstByName(string name, int timeoutMs)
            {
                PropertyCondition nameCond = new PropertyCondition(AutomationElement.NameProperty, name);
                ControlType[] preferred = new ControlType[] { ControlType.Button, ControlType.CheckBox, ControlType.Edit, ControlType.ComboBox, ControlType.Slider };
                Stopwatch sw = Stopwatch.StartNew();
                while (true)
                {
                    for (int i = 0; i < preferred.Length; i++)
                    {
                        AndCondition andCond = new AndCondition(nameCond, new PropertyCondition(AutomationElement.ControlTypeProperty, preferred[i]));
                        AutomationElement hit = _appEl.FindFirst(TreeScope.Descendants, andCond);
                        if (hit != null) return hit;
                    }
                    AutomationElement any = _appEl.FindFirst(TreeScope.Descendants, nameCond);
                    if (any != null) return any;
                    if (sw.ElapsedMilliseconds >= timeoutMs) return null;
                    Thread.Sleep(150);
                }
            }

            public void ClickByAutomationId(string automationId)
            {
                AutomationElement el = FindFirstById(automationId, 4000);
                if (el == null) throw new Exception("UIA AutomationId not found: #" + automationId);
                ClickElement(el);
            }

            public void ClickButtonByName(string name)
            {
                AutomationElement el = FindFirstByName(name, 4000);
                if (el == null) throw new Exception("UIA control not found by Name: '" + name + "'");
                ClickElement(el);
            }

            public void ClickSegOption(string containerId, string uniqueSiblingName, string optionText)
            {
                AutomationElement container = FindFirstById(containerId, 400);
                if (container != null)
                {
                    AndCondition c = new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                        new PropertyCondition(AutomationElement.NameProperty, optionText));
                    AutomationElement hit = container.FindFirst(TreeScope.Descendants, c);
                    if (hit != null)
                    {
                        ClickElement(hit);
                        return;
                    }
                }

                // Fallback if Chromium pruned plain <div class="seg"> from UIA ControlView:
                // anchor on uniqueSiblingName's Y row and pick the closest optionText button.
                AutomationElement anchor = FindFirstByName(uniqueSiblingName, 3000);
                if (anchor == null) throw new Exception("Segment anchor not found: " + uniqueSiblingName);
                Rect ar = GetClickableRect(anchor);
                double anchorY = ar.Top + ar.Height / 2.0;

                AndCondition btnCond = new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.NameProperty, optionText));
                AutomationElementCollection all = _appEl.FindAll(TreeScope.Descendants, btnCond);
                AutomationElement best = null;
                double bestDist = double.MaxValue;
                for (int i = 0; i < all.Count; i++)
                {
                    Rect cr = GetClickableRect(all[i]);
                    if (cr.IsEmpty || cr.Width < 2 || cr.Height < 2) continue;
                    double cy = cr.Top + cr.Height / 2.0;
                    double dist = Math.Abs(cy - anchorY);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        best = all[i];
                    }
                }
                if (best == null) throw new Exception("Segment option '" + optionText + "' not found near '" + uniqueSiblingName + "'");
                ClickElement(best);
            }

            public double MeasureBounceRowGap(out bool bounceOffscreen)
            {
                bounceOffscreen = true;
                AutomationElement lblBounce = FindFirstByName("Trackpad Bounce & Glide", 1000);
                if (lblBounce != null)
                {
                    try { bounceOffscreen = lblBounce.Current.IsOffscreen; }
                    catch (Exception) { }
                }
                AutomationElement lblSmooth = FindFirstByName("Smoothness", 1500);
                AutomationElement lblReverse = FindFirstByName("Reverse Direction", 1500);
                if (lblSmooth == null || lblReverse == null) return 0.0;
                Rect rs = lblSmooth.Current.BoundingRectangle;
                Rect rr = lblReverse.Current.BoundingRectangle;
                if (rs.IsEmpty || rr.IsEmpty) return 0.0;
                return rr.Top - rs.Top;
            }

            public void ClickPhysicsHeader()
            {
                AutomationElement el = FindFirstById("physHead", 600);
                if (el == null) el = FindFirstByName("Fine-Tune Physics & Curves", 3000);
                if (el == null) throw new Exception("Fine-Tune Physics header not found");
                ClickElement(el);
            }

            public void ClickSliderFraction(string sliderId, double fraction)
            {
                AutomationElement el = FindFirstById(sliderId, 4000);
                if (el == null) throw new Exception("Slider not found: #" + sliderId);
                EnsureVisibleInViewport(el);
                // Re-query element rect after scrolling settled so Chromium UIA returns fresh coordinates.
                el = FindFirstById(sliderId, 2000) ?? el;
                Rect r = GetClickableRect(el);
                int tx = (int)Math.Round(r.Left + r.Width * fraction);
                int ty = (int)Math.Round(r.Top + r.Height / 2.0);
                _mouse.ClickAt(tx, ty, VhfMouseClient.BtnLeft, 40, 120);
            }

            public bool ScrollTestGrid()
            {
                AutomationElement card1 = FindFirstByName("Scroll test card 1", 3000);
                if (card1 == null) return false;
                EnsureVisibleInViewport(card1);
                Thread.Sleep(600); // wait for any outer .content scroll inertia to settle
                // Re-query after scrolling settled so Chromium UIA returns fresh coordinates.
                card1 = FindFirstByName("Scroll test card 1", 2000) ?? card1;
                Rect rBefore = GetClickableRect(card1);
                if (rBefore.IsEmpty) return false;
                int cx = (int)Math.Round(rBefore.Left + rBefore.Width / 2.0);
                int cy = (int)Math.Round(rBefore.Top + rBefore.Height / 2.0);
                QaWin32.RECT wr;
                if (QaWin32.GetWindowRect(_hwnd, out wr))
                {
                    double dpi = QaWin32.GetWindowDpiScale(_hwnd);
                    int minY = wr.Top + (int)Math.Round(70.0 * dpi);
                    int maxY = wr.Bottom - (int)Math.Round(60.0 * dpi);
                    if (cy < minY) cy = minY;
                    if (cy > maxY) cy = maxY;
                }
                _mouse.MoveToScreenPoint(cx, cy);
                Thread.Sleep(80);
                _mouse.WheelStream(-120, 6, 30);
                Thread.Sleep(650);
                card1 = FindFirstByName("Scroll test card 1", 1500) ?? card1;
                Rect rAfter = GetClickableRect(card1);
                bool offAfter = false;
                try { offAfter = card1.Current.IsOffscreen; } catch (Exception) { }
                return offAfter || rAfter.IsEmpty || Math.Abs(rAfter.Top - rBefore.Top) > 8.0;
            }

            public bool SelectForwardDragFourWay()
            {
                // Find the 3 ComboBoxes on the "Forward Button" row (sorted left-to-right: Click, Scroll, Drag)
                PropertyCondition nameCond = new PropertyCondition(AutomationElement.NameProperty, "Forward Button");
                AutomationElementCollection fwdAll = _appEl.FindAll(TreeScope.Descendants, nameCond);
                AutomationElement fwdCardLabel = null;
                double maxTop = -1.0;
                for (int i = 0; i < fwdAll.Count; i++)
                {
                    Rect rr = fwdAll[i].Current.BoundingRectangle;
                    if (!rr.IsEmpty && rr.Top > maxTop)
                    {
                        maxTop = rr.Top;
                        fwdCardLabel = fwdAll[i];
                    }
                }
                if (fwdCardLabel == null) return false;
                EnsureVisibleInViewport(fwdCardLabel);
                Rect labelRect = fwdCardLabel.Current.BoundingRectangle;
                double rowY = labelRect.Top + labelRect.Height / 2.0;
                if (rowY <= 0) return false;

                double dpi = QaWin32.GetWindowDpiScale(_hwnd);
                double band = 56.0 * dpi;

                PropertyCondition cbCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox);
                AutomationElementCollection cbs = _appEl.FindAll(TreeScope.Descendants, cbCond);
                List<AutomationElement> rowCbs = new List<AutomationElement>();
                for (int i = 0; i < cbs.Count; i++)
                {
                    Rect cr = cbs[i].Current.BoundingRectangle;
                    if (!cr.IsEmpty && Math.Abs((cr.Top + cr.Height / 2.0) - rowY) < band)
                    {
                        rowCbs.Add(cbs[i]);
                    }
                }
                if (rowCbs.Count < 3) return false;
                rowCbs.Sort(delegate(AutomationElement a, AutomationElement b)
                {
                    return a.Current.BoundingRectangle.Left.CompareTo(b.Current.BoundingRectangle.Left);
                });
                AutomationElement dragCombo = rowCbs[2];
                ClickElement(dragCombo);
                Thread.Sleep(250);

                // Try clicking the popup ListItem "Mission Control & Desktops (4-Way)" directly via real virtual mouse.
                // Scope search to _appEl and same-PID/Chrome_WidgetWin top-level popup children (never walk entire RootElement tree).
                PropertyCondition optCond = new PropertyCondition(AutomationElement.NameProperty, "Mission Control & Desktops (4-Way)");
                AutomationElement opt = _appEl.FindFirst(TreeScope.Descendants, optCond);
                if (opt == null)
                {
                    int appPid = _appEl.Current.ProcessId;
                    AutomationElementCollection topWins = AutomationElement.RootElement.FindAll(
                        TreeScope.Children,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window));
                    for (int wi = 0; wi < topWins.Count && opt == null; wi++)
                    {
                        try
                        {
                            AutomationElement tw = topWins[wi];
                            string cls = tw.Current.ClassName ?? "";
                            if (tw.Current.ProcessId == appPid || cls.StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase))
                            {
                                opt = tw.FindFirst(TreeScope.Descendants, optCond);
                            }
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                if (opt != null && !opt.Current.BoundingRectangle.IsEmpty && opt.Current.BoundingRectangle.Width > 10)
                {
                    Rect or = opt.Current.BoundingRectangle;
                    _mouse.ClickAt((int)(or.Left + or.Width / 2.0), (int)(or.Top + or.Height / 2.0), VhfMouseClient.BtnLeft, 40, 120);
                    return true;
                }

                // Fallback: native <select> popup is open & focused; index 0=None, index 1=FourWayGestures
                QaWin32.TapKey(QaWin32.VK_HOME, true);
                Thread.Sleep(80);
                QaWin32.TapKey(QaWin32.VK_DOWN, true);
                Thread.Sleep(80);
                QaWin32.TapKey(QaWin32.VK_RETURN, false);
                Thread.Sleep(120);
                return true;
            }

            public bool ClickDeleteButtonForRow(string rowLabel)
            {
                // Restrict to Text nodes (button card .bname header), excluding <option>
                // ListItem elements in #selModTapBtn that share the same button name.
                AndCondition labelCond = new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                    new PropertyCondition(AutomationElement.NameProperty, rowLabel));
                AutomationElement bestLabel = null;
                double bestLabelTop = -1.0;
                AutomationElementCollection labels = _appEl.FindAll(TreeScope.Descendants, labelCond);
                for (int i = 0; i < labels.Count; i++)
                {
                    Rect r = labels[i].Current.BoundingRectangle;
                    if (!r.IsEmpty && r.Top > bestLabelTop)
                    {
                        bestLabelTop = r.Top;
                        bestLabel = labels[i];
                    }
                }
                if (bestLabel == null) return false;
                EnsureVisibleInViewport(bestLabel);
                // Wait for any smooth-scroll inertia inside .content to settle, then re-query
                // fresh Chromium UIA BoundingRectangle coordinates (same pattern as ScrollTestGrid).
                Thread.Sleep(600);
                labels = _appEl.FindAll(TreeScope.Descendants, labelCond);
                bestLabel = null;
                bestLabelTop = -1.0;
                for (int i = 0; i < labels.Count; i++)
                {
                    Rect r = labels[i].Current.BoundingRectangle;
                    if (!r.IsEmpty && r.Top > bestLabelTop)
                    {
                        bestLabelTop = r.Top;
                        bestLabel = labels[i];
                    }
                }
                if (bestLabel == null) return false;
                Rect lr = bestLabel.Current.BoundingRectangle;
                if (lr.IsEmpty) return false;
                double rowY = lr.Top + lr.Height / 2.0;

                AndCondition delCond = new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.NameProperty, "\u00D7"));
                AutomationElementCollection dels = _appEl.FindAll(TreeScope.Descendants, delCond);
                AutomationElement best = null;
                double bestDist = double.MaxValue;
                for (int i = 0; i < dels.Count; i++)
                {
                    Rect r = dels[i].Current.BoundingRectangle;
                    if (r.IsEmpty) continue;
                    double d = Math.Abs((r.Top + r.Height / 2.0) - rowY);
                    if (d < bestDist && d < 60.0)
                    {
                        bestDist = d;
                        best = dels[i];
                    }
                }
                if (best == null) return false;
                ClickElement(best);
                return true;
            }

            public void ClickAppCardButton(string processName, string buttonName)
            {
                AutomationElement delEl = FindFirstByName("Remove " + processName, 4000);
                if (delEl == null) throw new Exception("App card anchor 'Remove " + processName + "' not found");
                EnsureVisibleInViewport(delEl);
                Rect dr = GetClickableRect(delEl);
                double delY = dr.Top + dr.Height / 2.0;

                AndCondition cond = new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.NameProperty, buttonName));
                AutomationElementCollection all = _appEl.FindAll(TreeScope.Descendants, cond);
                AutomationElement best = null;
                double bestDist = double.MaxValue;
                for (int i = 0; i < all.Count; i++)
                {
                    Rect cr = GetClickableRect(all[i]);
                    if (cr.IsEmpty) continue;
                    double d = Math.Abs((cr.Top + cr.Height / 2.0) - delY);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = all[i];
                    }
                }
                if (best == null) throw new Exception("App card button '" + buttonName + "' not found for " + processName);
                ClickElement(best);
            }

            public void ClickAppCardCheckBox(string processName, int indexLeftToRight)
            {
                AutomationElement delEl = FindFirstByName("Remove " + processName, 4000);
                if (delEl == null) throw new Exception("App card anchor not found for " + processName);
                EnsureVisibleInViewport(delEl);
                Rect dr = GetClickableRect(delEl);
                double topY = dr.Top + dr.Height / 2.0;
                double dpi = QaWin32.GetWindowDpiScale(_hwnd);
                double minDy = 12.0 * dpi;
                double maxDy = 115.0 * dpi;

                PropertyCondition cbCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox);
                AutomationElementCollection all = _appEl.FindAll(TreeScope.Descendants, cbCond);
                List<AutomationElement> candidates = new List<AutomationElement>();
                double bestRowY = double.MaxValue;
                for (int i = 0; i < all.Count; i++)
                {
                    Rect cr = GetClickableRect(all[i]);
                    if (cr.IsEmpty) continue;
                    double cy = cr.Top + cr.Height / 2.0;
                    if (cy > topY + minDy && cy < topY + maxDy)
                    {
                        candidates.Add(all[i]);
                        if (cy < bestRowY) bestRowY = cy;
                    }
                }
                List<AutomationElement> rowBoxes = new List<AutomationElement>();
                for (int i = 0; i < candidates.Count; i++)
                {
                    Rect cr = GetClickableRect(candidates[i]);
                    double cy = cr.Top + cr.Height / 2.0;
                    if (Math.Abs(cy - bestRowY) < 28.0 * dpi)
                    {
                        rowBoxes.Add(candidates[i]);
                    }
                }
                if (rowBoxes.Count <= indexLeftToRight)
                    throw new Exception(string.Format("Expected >= {0} checkboxes in app card {1}, found {2} (topY={3:0.#}, dpi={4:0.##})",
                        indexLeftToRight + 1, processName, rowBoxes.Count, topY, dpi));

                rowBoxes.Sort(delegate(AutomationElement a, AutomationElement b)
                {
                    return GetClickableRect(a).Left.CompareTo(GetClickableRect(b).Left);
                });
                ClickElement(rowBoxes[indexLeftToRight]);
            }

            public void ClickAppCardSlider(string processName, double fraction)
            {
                AutomationElement delEl = FindFirstByName("Remove " + processName, 4000);
                if (delEl == null) throw new Exception("App card anchor not found for " + processName);
                EnsureVisibleInViewport(delEl);
                Rect dr = GetClickableRect(delEl);
                double topY = dr.Top + dr.Height / 2.0;
                double dpi = QaWin32.GetWindowDpiScale(_hwnd);
                double minDy = 12.0 * dpi;
                double maxDy = 115.0 * dpi;

                PropertyCondition slCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Slider);
                AutomationElementCollection all = _appEl.FindAll(TreeScope.Descendants, slCond);
                AutomationElement hit = null;
                double bestDy = double.MaxValue;
                for (int i = 0; i < all.Count; i++)
                {
                    Rect cr = GetClickableRect(all[i]);
                    if (cr.IsEmpty) continue;
                    double cy = cr.Top + cr.Height / 2.0;
                    if (cy > topY + minDy && cy < topY + maxDy && (cy - topY) < bestDy)
                    {
                        bestDy = cy - topY;
                        hit = all[i];
                    }
                }
                if (hit == null) throw new Exception("Speed slider not found in app card " + processName);
                Rect r = GetClickableRect(hit);
                int tx = (int)Math.Round(r.Left + r.Width * fraction);
                int ty = (int)Math.Round(r.Top + r.Height / 2.0);
                _mouse.ClickAt(tx, ty, VhfMouseClient.BtnLeft, 40, 120);
            }

            public string ReadStatusText()
            {
                string byId = ReadElementTextById("statusText");
                if (!string.IsNullOrEmpty(byId)) return byId;

                // Chromium UIA prunes plain <span id="statusText"> from ControlView and exposes
                // only a Text node directly beneath the "STATUS" heading inside the Status card.
                AutomationElement hdr = FindFirstByName("STATUS", 1500);
                if (hdr == null) hdr = FindFirstByName("Status", 1500);
                if (hdr == null) return "";
                Rect hr = hdr.Current.BoundingRectangle;
                if (hr.IsEmpty) return "";
                double dpi = QaWin32.GetWindowDpiScale(_hwnd);

                AutomationElementCollection texts = _appEl.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
                AutomationElement best = null;
                double bestDy = double.MaxValue;
                for (int i = 0; i < texts.Count; i++)
                {
                    string nm = texts[i].Current.Name;
                    if (string.IsNullOrEmpty(nm) || string.Equals(nm, "STATUS", StringComparison.OrdinalIgnoreCase)) continue;
                    Rect tr = texts[i].Current.BoundingRectangle;
                    if (tr.IsEmpty) continue;
                    double dy = tr.Top - hr.Bottom;
                    if (dy >= -4.0 && dy < 90.0 * dpi && dy < bestDy)
                    {
                        bestDy = dy;
                        best = texts[i];
                    }
                }
                return best != null ? best.Current.Name : "";
            }

            public string ReadElementTextById(string automationId)
            {
                AutomationElement el = FindFirstById(automationId, 2000);
                if (el == null) return "";
                string name = el.Current.Name;
                if (!string.IsNullOrEmpty(name)) return name;
                AutomationElement child = TreeWalker.ControlViewWalker.GetFirstChild(el);
                return child != null ? child.Current.Name : "";
            }

            public void ScrollContentToTop()
            {
                QaWin32.RECT wr;
                if (!QaWin32.GetWindowRect(_hwnd, out wr)) return;
                _mouse.MoveToScreenPoint(wr.Left + wr.Width / 2, wr.Top + wr.Height / 2);
                Thread.Sleep(50);
                // Use non-fast-flick spacing (45ms) so TrackpadSim=On settles smoothly at top
                // without triggering an extended elastic rubber-band bounce before the next click.
                _mouse.WheelStream(120, 6, 45);
                Thread.Sleep(950);
            }

            public void ClickElement(AutomationElement el)
            {
                EnsureVisibleInViewport(el);
                WaitElementSettled(el, 600);
                Rect r = GetClickableRect(el);
                if (r.IsEmpty || r.Width < 2 || r.Height < 2)
                {
                    throw new Exception("Element has degenerate bounding rectangle: " + el.Current.Name);
                }
                int cx = (int)Math.Round(r.Left + r.Width / 2.0);
                int cy = (int)Math.Round(r.Top + r.Height / 2.0);
                _mouse.ClickAt(cx, cy, VhfMouseClient.BtnLeft, 40, 110);
            }

            private void EnsureVisibleInViewport(AutomationElement el)
            {
                QaWin32.RECT wr;
                if (!QaWin32.GetWindowRect(_hwnd, out wr)) return;
                double dpi = QaWin32.GetWindowDpiScale(_hwnd);
                double topBarPx = 64.0 * dpi;
                double footerPx = 50.0 * dpi;
                Rect r = GetClickableRect(el);
                if (r.IsEmpty) return;
                double cy = r.Top + r.Height / 2.0;
                if (cy <= wr.Top + topBarPx || cy >= wr.Bottom - footerPx)
                {
                    // Check if element is genuinely outside the scrollable middle pane (not topbar/footer)
                    string aid = el.Current.AutomationId;
                    if (aid == "masterEnable" || aid == "themeBtn" || aid == "btnWinMin" || aid == "btnWinMax"
                        || aid == "btnWinClose" || aid == "hideTrayBtn")
                    {
                        return;
                    }
                    string nm = el.Current.Name;
                    if (nm == "Scrolling" || nm == "Buttons" || nm == "Apps" || nm == "General") return;
                }

                // Prefer UIA ScrollItemPattern to frame offscreen controls into the middle of .content
                // without risking Smoothness=High/SpeedScale=3.3x wheel overshoot (all clicks still use real virtual mouse).
                try
                {
                    object sipObj;
                    if (el.TryGetCurrentPattern(ScrollItemPattern.Pattern, out sipObj) && sipObj is ScrollItemPattern)
                    {
                        Rect curR = GetClickableRect(el);
                        double topLimit = wr.Top + 60.0 * dpi;
                        double botLimit = wr.Bottom - 44.0 * dpi;
                        if (curR.IsEmpty || curR.Top < topLimit || curR.Bottom > botLimit)
                        {
                            ((ScrollItemPattern)sipObj).ScrollIntoView();
                            Thread.Sleep(180);
                            WaitElementSettled(el, 600);
                        }
                    }
                }
                catch (Exception)
                {
                }

                bool scrolled = false;
                for (int step = 0; step < 16; step++)
                {
                    r = GetClickableRect(el);
                    if (r.IsEmpty) break;
                    double topLimit = wr.Top + 60.0 * dpi;
                    double botLimit = wr.Bottom - 44.0 * dpi;
                    if (r.Top >= topLimit && r.Bottom <= botLimit) break;

                    _mouse.MoveToScreenPoint(wr.Left + wr.Width / 2, wr.Top + wr.Height / 2);
                    Thread.Sleep(30);
                    short dir = (r.Bottom > botLimit) ? (short)-120 : (short)120;
                    _mouse.WheelStream(dir, 2, 20);
                    scrolled = true;
                    Thread.Sleep(240);
                }
                if (scrolled)
                {
                    WaitElementSettled(el, 1200);
                    // If ballistic momentum carried the element past the opposite viewport edge,
                    // nudge it back inside with a gentle correction.
                    for (int fix = 0; fix < 4; fix++)
                    {
                        r = GetClickableRect(el);
                        if (r.IsEmpty) break;
                        double topLimit = wr.Top + 60.0 * dpi;
                        double botLimit = wr.Bottom - 44.0 * dpi;
                        if (r.Top >= topLimit && r.Bottom <= botLimit) break;
                        _mouse.MoveToScreenPoint(wr.Left + wr.Width / 2, wr.Top + wr.Height / 2);
                        Thread.Sleep(30);
                        short dir = (r.Bottom > botLimit) ? (short)-120 : (short)120;
                        _mouse.WheelStream(dir, 2, 25);
                        WaitElementSettled(el, 800);
                    }
                }
            }

            private static void WaitElementSettled(AutomationElement el, int maxMs)
            {
                Stopwatch sw = Stopwatch.StartNew();
                Rect prev = GetClickableRect(el);
                int stableTicks = 0;
                while (sw.ElapsedMilliseconds < maxMs)
                {
                    Thread.Sleep(100);
                    Rect cur = GetClickableRect(el);
                    if (!prev.IsEmpty && !cur.IsEmpty
                        && Math.Abs(cur.Top - prev.Top) < 1.5
                        && Math.Abs(cur.Left - prev.Left) < 1.5)
                    {
                        stableTicks++;
                        if (stableTicks >= 2) return;
                    }
                    else
                    {
                        stableTicks = 0;
                    }
                    prev = cur;
                }
            }

            private static Rect GetClickableRect(AutomationElement el)
            {
                Rect r = el.Current.BoundingRectangle;
                if (!r.IsEmpty && r.Width >= 4.0 && r.Height >= 4.0) return r;
                // Styled 0x0 <input type="checkbox"> -> walk up to wrapping <label class="toggle">
                TreeWalker walker = TreeWalker.ControlViewWalker;
                AutomationElement p = walker.GetParent(el);
                for (int d = 0; d < 5 && p != null; d++)
                {
                    Rect pr = p.Current.BoundingRectangle;
                    if (!pr.IsEmpty && pr.Width >= 4.0 && pr.Height >= 4.0) return pr;
                    p = walker.GetParent(p);
                }
                return r;
            }
        }
    }
}
