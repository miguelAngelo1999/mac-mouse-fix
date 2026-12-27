using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace MmfWinBridge
{
    public enum ScrollMode { Ptp = 0, SmoothWheel = 1, Native = 2 }

    public enum RemapButton { Middle = 0, Back = 1, Forward = 2 }

    // Smoothness preset -> macOS animationCurve family.
    //   Off     = no animation (direct line scroll)
    //   Regular = LowInertia  (DragCurve a=23, b=1.0, vs=30)
    //   High    = HighInertia / HighInertiaPlusTrackpadSim (DragCurve a=40, b=0.7, vs=30)
    public enum SmoothnessPreset { Off = 0, Regular = 1, High = 2 }

    // Speed preset -> macOS acceleration curve. System = Apple passthrough.
    public enum SpeedPreset { System = 0, Low = 1, Medium = 2, High = 3 }

    // Momentum arrest -> how an in-flight glide/spring is stopped.
    //   Off             = let inertia finish naturally
    //   DirectionChange = kill momentum on an opposite-sign tick
    //   Deceleration    = also brake when a fast spin stops abruptly
    public enum MomentumArrestMode { Off = 0, DirectionChange = 1, Deceleration = 2 }

    public enum RemapAction
    {
        None = 0,
        DefaultPassThrough = 1,
        SmoothPanScroll = 2,      // Button+Drag -> 2-finger pan/scroll
        PinchZoom = 3,            // Button+Drag or Button+Scroll -> Zoom
        HorizontalScroll = 4,     // Button+Scroll -> horizontal scroll
        TaskView = 5,             // Win+Tab / 3-finger swipe up
        ShowDesktop = 6,          // Win+D
        DesktopLeft = 7,          // Win+Ctrl+Left
        DesktopRight = 8,         // Win+Ctrl+Right
        BrowserBack = 9,          // Alt+Left
        BrowserForward = 10,      // Alt+Right
        TabPrev = 11,             // Ctrl+Shift+Tab
        TabNext = 12,             // Ctrl+Tab
        Volume = 13,              // Button+Scroll -> Volume up/down
        SnapLeft = 14,            // Win+Left
        SnapRight = 15,           // Win+Right
        PlayPause = 16,           // Media Play/Pause
        Copy = 17,                // Ctrl+C
        Paste = 18,               // Ctrl+V
        MissionControl = 19,      // Click toggles / Hold+Drag drives 1:1 Mission Control Expose
        AppExpose = 20,           // Click toggles / Hold+Drag drives 1:1 App Expose
        FourWayGestures = 21,     // Hold+Drag: Up=Mission Control, Down=App Expose, Left/Right=Virtual Desktops
        VirtualDesktopSwipe = 22, // Hold+Drag/Scroll: 1:1 native 4-finger Virtual Desktop swipe
        SmartZoom = 23,           // Click toggles 1.0x<->2.0x / Hold+Scroll zooms 1.0x..4.0x
        Brightness = 24,          // Hold+Scroll or Hold+Drag -> continuous DDC/CI + WMI brightness
        WindowMove = 25,          // Hold+Drag -> smoothly move top-level window under cursor
        WindowResize = 26,        // Hold+Scroll -> resize top-level non-maximized window under cursor
        AppSwitcher = 27,         // Hold+Scroll -> hold Alt, scrub Alt+Tab, release Alt on button up
        ArrowKeys = 28,           // Hold+Scroll -> send Left/Right arrow keys
        StopScroll = 29,          // Click -> immediately stop active scroll momentum / pending pan

        // --- Extended macOS fork parity actions (30..59) ---
        // Drag combos & directions
        VolumeBrightness = 30,    // Hold+Drag: Vertical=Volume, Horizontal=Brightness (axis-locked)
        BrightnessVolume = 31,    // Hold+Drag: Vertical=Brightness, Horizontal=Volume (axis-locked)
        VolumeHorizontal = 32,    // Hold+Drag: Horizontal=Volume
        BrightnessHorizontal = 33,// Hold+Drag: Horizontal=Brightness
        RotateZoom = 34,          // Hold+Drag: Horizontal=Rotate (Shift 90-deg snap), Vertical=Zoom
        NotificationCenter = 35,  // Click or edge drag -> Notification Center / Quick Settings (Win+N / Win+A)
        MiddleButtonDrag = 36,    // Hold+Drag -> synthetic Middle-Button drag (CAD/3D/browsers)

        // Scroll chords
        Rotate = 37,              // Button+Scroll -> continuous 2-finger rotation gesture
        ArrowKeysVertical = 38,   // Button+Scroll -> Up / Down arrow keys
        AudioDeviceSwitch = 39,   // Button+Scroll or Click -> cycle active default audio playback devices
        WindowCycle = 40,         // Button+Scroll or Click -> cycle windows of foreground app
        SwiftScroll = 41,         // Button+Scroll -> quick / swift scroll speed boost
        PreciseScrollChord = 42,  // Button+Scroll -> fine / precise scroll speed
        DesktopAndStart = 43,     // Button+Scroll -> 4-Finger Pinch equivalent (Show Desktop / Start)

        // Click / System / Media / Gaming / Mouse Emulation / Custom Shortcut
        ToggleMmf = 44,           // Click -> Gaming Mode (pause/resume all MMF remaps & scroll)
        KeyboardShortcut = 45,    // Click/DoubleClick/Hold -> user-recorded custom shortcut (vk + mods)
        PrimaryClick = 46,        // Click -> Left Click emulation
        SecondaryClick = 47,      // Click -> Right Click emulation
        MiddleClick = 48,         // Click -> Middle Click emulation
        DoubleClickAction = 49,   // Click -> Double Left-Click emulation
        VolumeMute = 50,          // Click -> Mute / unmute audio
        VolumeUp = 51,            // Click -> Volume step up
        VolumeDown = 52,          // Click -> Volume step down
        MediaPrev = 53,           // Click -> Previous media track
        MediaNext = 54,           // Click -> Next media track
        BrightnessUp = 55,        // Click -> Brightness step up
        BrightnessDown = 56,      // Click -> Brightness step down
        QuickLookPeek = 57,       // Click -> QuickLook / Peek (Space / Ctrl+Space)
        StartMenu = 58,           // Click -> Start Menu (Win key / Launchpad equivalent)
        WindowsSearch = 59        // Click -> Windows Search (Win+S / Spotlight equivalent)
    }

    public sealed class PerAppRule
    {
        public string ProcessName;     // e.g. "winrust.exe" (case-insensitive match, with or without .exe)
        public ScrollMode Mode;        // Ptp / SmoothWheel / Native
        public bool InvertScroll;
        public bool OverrideSpeed;
        public double SpeedScale;      // 0.25..4.0
        public bool DisableAll;

        // 0 = Inherit (global), 1 = ForceNormal, 2 = ForceInverted
        public int ScrollDirectionOverride;
        // Sparse per-app button/drag/scroll/hold/double-click overrides
        public List<ButtonRemap> ButtonOverrides;

        public PerAppRule()
        {
            ButtonOverrides = new List<ButtonRemap>();
        }

        public ButtonRemap GetButtonOverride(int buttonId)
        {
            if (ButtonOverrides == null)
            {
                return null;
            }
            for (int i = 0; i < ButtonOverrides.Count; i++)
            {
                ButtonRemap b = ButtonOverrides[i];
                if (b != null && b.ButtonId == buttonId)
                {
                    return b;
                }
            }
            return null;
        }

        public void SetScrollDirectionOverride(int directionOverride)
        {
            if (directionOverride < MmfConfig.ScrollDirInherit)
            {
                directionOverride = MmfConfig.ScrollDirInherit;
            }
            else if (directionOverride > MmfConfig.ScrollDirForceInverted)
            {
                directionOverride = MmfConfig.ScrollDirForceInverted;
            }
            ScrollDirectionOverride = directionOverride;
            InvertScroll = (directionOverride == MmfConfig.ScrollDirForceInverted);
        }

        public bool ResolveInvertScroll(bool globalInvertScroll)
        {
            if (ScrollDirectionOverride == MmfConfig.ScrollDirForceNormal)
            {
                return false;
            }
            if (ScrollDirectionOverride == MmfConfig.ScrollDirForceInverted)
            {
                return true;
            }
            // Inherit (0): preserve legacy XOR only if legacy code set InvertScroll=true without setting override.
            return globalInvertScroll ^ InvertScroll;
        }

        public PerAppRule Clone()
        {
            PerAppRule copy = new PerAppRule();
            copy.ProcessName = this.ProcessName;
            copy.Mode = this.Mode;
            copy.InvertScroll = this.InvertScroll;
            copy.OverrideSpeed = this.OverrideSpeed;
            copy.SpeedScale = this.SpeedScale;
            copy.DisableAll = this.DisableAll;
            copy.ScrollDirectionOverride = this.ScrollDirectionOverride;
            if (this.ButtonOverrides != null)
            {
                for (int i = 0; i < this.ButtonOverrides.Count; i++)
                {
                    ButtonRemap ov = this.ButtonOverrides[i];
                    if (ov != null)
                    {
                        copy.ButtonOverrides.Add(ov.Clone());
                    }
                }
            }
            return copy;
        }
    }

    public sealed class ButtonRemap
    {
        public int ButtonId;          // 2=Right(opt-in), 3=Middle, 4=Back(X1), 5=Forward(X2), 6+=Logitech CID / extra buttons
        public ushort Cid;            // 0 for standard Win32 buttons (2,3,4,5); HID++ CID for extra buttons
        public string DisplayName;    // e.g. "Middle Click", "Thumb / Gesture Button"
        public RemapAction ClickAction;
        public RemapAction ScrollAction;
        public RemapAction DragAction;

        // Extended multi-click, hold, custom keyboard shortcut, and keyboard+button chord fields
        public RemapAction DoubleClickAction;
        public RemapAction TripleClickAction;
        public RemapAction HoldAction;
        public int ClickShortcutVk;
        public int ClickShortcutMods;       // bitmask: 1=Shift, 2=Ctrl, 4=Alt, 8=Win
        public int DoubleClickShortcutVk;
        public int DoubleClickShortcutMods; // bitmask: 1=Shift, 2=Ctrl, 4=Alt, 8=Win
        public int HoldShortcutVk;
        public int HoldShortcutMods;        // bitmask: 1=Shift, 2=Ctrl, 4=Alt, 8=Win
        public int RequiredKeyMods;         // optional keyboard modifier prerequisite (1=Shift, 2=Ctrl, 4=Alt, 8=Win)

        // Backward-compatible property (maps 3->Middle, 4->Back, 5->Forward).
        public RemapButton Button
        {
            get
            {
                if (ButtonId == MmfConfig.ButtonBack)
                {
                    return RemapButton.Back;
                }
                if (ButtonId == MmfConfig.ButtonForward)
                {
                    return RemapButton.Forward;
                }
                return RemapButton.Middle;
            }
            set
            {
                if (value == RemapButton.Back)
                {
                    ButtonId = MmfConfig.ButtonBack;
                }
                else if (value == RemapButton.Forward)
                {
                    ButtonId = MmfConfig.ButtonForward;
                }
                else
                {
                    ButtonId = MmfConfig.ButtonMiddle;
                }
            }
        }

        public static string FormatModifierMaskLabel(int mods)
        {
            int m = mods & MmfConfig.KeyModAllMask;
            if (m == 0)
            {
                return "None";
            }
            StringBuilder sb = new StringBuilder();
            if ((m & MmfConfig.KeyModCtrl) != 0)
            {
                sb.Append("Ctrl");
            }
            if ((m & MmfConfig.KeyModAlt) != 0)
            {
                if (sb.Length > 0) sb.Append('+');
                sb.Append("Alt");
            }
            if ((m & MmfConfig.KeyModShift) != 0)
            {
                if (sb.Length > 0) sb.Append('+');
                sb.Append("Shift");
            }
            if ((m & MmfConfig.KeyModWin) != 0)
            {
                if (sb.Length > 0) sb.Append('+');
                sb.Append("Win");
            }
            return sb.ToString();
        }

        public static string FormatShortcutLabel(int vk, int mods)
        {
            int m = mods & MmfConfig.KeyModAllMask;
            StringBuilder sb = new StringBuilder();
            if ((m & MmfConfig.KeyModCtrl) != 0)
            {
                sb.Append("Ctrl");
            }
            if ((m & MmfConfig.KeyModAlt) != 0)
            {
                if (sb.Length > 0) sb.Append('+');
                sb.Append("Alt");
            }
            if ((m & MmfConfig.KeyModShift) != 0)
            {
                if (sb.Length > 0) sb.Append('+');
                sb.Append("Shift");
            }
            if ((m & MmfConfig.KeyModWin) != 0)
            {
                if (sb.Length > 0) sb.Append('+');
                sb.Append("Win");
            }

            if (vk <= 0 || vk > 255)
            {
                return sb.ToString();
            }

            // Avoid duplicating a standalone modifier VK if already represented in mods.
            if ((vk == 0x10 || vk == 0xA0 || vk == 0xA1) && (m & MmfConfig.KeyModShift) != 0)
            {
                return sb.ToString();
            }
            if ((vk == 0x11 || vk == 0xA2 || vk == 0xA3) && (m & MmfConfig.KeyModCtrl) != 0)
            {
                return sb.ToString();
            }
            if ((vk == 0x12 || vk == 0xA4 || vk == 0xA5) && (m & MmfConfig.KeyModAlt) != 0)
            {
                return sb.ToString();
            }
            if ((vk == 0x5B || vk == 0x5C) && (m & MmfConfig.KeyModWin) != 0)
            {
                return sb.ToString();
            }

            string keyName = VirtualKeyToName(vk);
            if (!string.IsNullOrEmpty(keyName))
            {
                if (sb.Length > 0)
                {
                    sb.Append('+');
                }
                sb.Append(keyName);
            }
            return sb.ToString();
        }

        private static string VirtualKeyToName(int vk)
        {
            if (vk >= 0x41 && vk <= 0x5A)
            {
                return ((char)vk).ToString();
            }
            if (vk >= 0x30 && vk <= 0x39)
            {
                return ((char)vk).ToString();
            }
            if (vk >= 0x70 && vk <= 0x87)
            {
                return "F" + (vk - 0x6F).ToString(CultureInfo.InvariantCulture);
            }
            if (vk >= 0x60 && vk <= 0x69)
            {
                return "Num" + (vk - 0x60).ToString(CultureInfo.InvariantCulture);
            }

            switch (vk)
            {
                case 0x08: return "Backspace";
                case 0x09: return "Tab";
                case 0x0D: return "Enter";
                case 0x10:
                case 0xA0:
                case 0xA1: return "Shift";
                case 0x11:
                case 0xA2:
                case 0xA3: return "Ctrl";
                case 0x12:
                case 0xA4:
                case 0xA5: return "Alt";
                case 0x13: return "Pause";
                case 0x14: return "CapsLock";
                case 0x1B: return "Esc";
                case 0x20: return "Space";
                case 0x21: return "PageUp";
                case 0x22: return "PageDown";
                case 0x23: return "End";
                case 0x24: return "Home";
                case 0x25: return "Left";
                case 0x26: return "Up";
                case 0x27: return "Right";
                case 0x28: return "Down";
                case 0x2C: return "PrintScreen";
                case 0x2D: return "Insert";
                case 0x2E: return "Delete";
                case 0x5B:
                case 0x5C: return "Win";
                case 0x5D: return "Apps";
                case 0x6A: return "Num*";
                case 0x6B: return "Num+";
                case 0x6C: return "NumSep";
                case 0x6D: return "Num-";
                case 0x6E: return "Num.";
                case 0x6F: return "Num/";
                case 0x90: return "NumLock";
                case 0x91: return "ScrollLock";
                case 0xA6: return "BrowserBack";
                case 0xA7: return "BrowserForward";
                case 0xA8: return "BrowserRefresh";
                case 0xA9: return "BrowserStop";
                case 0xAA: return "BrowserSearch";
                case 0xAB: return "BrowserFavorites";
                case 0xAC: return "BrowserHome";
                case 0xAD: return "VolumeMute";
                case 0xAE: return "VolumeDown";
                case 0xAF: return "VolumeUp";
                case 0xB0: return "MediaNext";
                case 0xB1: return "MediaPrev";
                case 0xB2: return "MediaStop";
                case 0xB3: return "MediaPlayPause";
                case 0xBA: return ";";
                case 0xBB: return "=";
                case 0xBC: return ",";
                case 0xBD: return "-";
                case 0xBE: return ".";
                case 0xBF: return "/";
                case 0xC0: return "`";
                case 0xDB: return "[";
                case 0xDC: return "\\";
                case 0xDD: return "]";
                case 0xDE: return "'";
                default:
                    return "VK_0x" + vk.ToString("X2", CultureInfo.InvariantCulture);
            }
        }

        public ButtonRemap Clone()
        {
            ButtonRemap copy = new ButtonRemap();
            copy.ButtonId = this.ButtonId;
            copy.Cid = this.Cid;
            copy.DisplayName = this.DisplayName;
            copy.ClickAction = this.ClickAction;
            copy.ScrollAction = this.ScrollAction;
            copy.DragAction = this.DragAction;
            copy.DoubleClickAction = this.DoubleClickAction;
            copy.TripleClickAction = this.TripleClickAction;
            copy.HoldAction = this.HoldAction;
            copy.ClickShortcutVk = this.ClickShortcutVk;
            copy.ClickShortcutMods = this.ClickShortcutMods;
            copy.DoubleClickShortcutVk = this.DoubleClickShortcutVk;
            copy.DoubleClickShortcutMods = this.DoubleClickShortcutMods;
            copy.HoldShortcutVk = this.HoldShortcutVk;
            copy.HoldShortcutMods = this.HoldShortcutMods;
            copy.RequiredKeyMods = this.RequiredKeyMods;
            return copy;
        }
    }

    public sealed class MmfConfig
    {
        // Global scroll settings
        public bool Enabled;
        public ScrollMode DefaultScrollMode;
        public string PtpBackend;                // "auto", "synthetic", "usbip", "vhf", "wheel"
        public bool InvertScroll;
        public double SpeedScale;            // 0.25..4.0 (default 1.0)
        public double FastScrollBoost;       // 1.0..4.0 (default 1.0 multiplier on speedup curve)
        public double InertiaStrength;       // 0.25..2.5 (default 1.0)
        public bool ShiftWheelHorizontal;    // default true
        public bool StartWithWindows;        // default false

        // --- Mac Mouse Fix scroll physics presets (wired into the engine) ---
        public SmoothnessPreset Smoothness;      // default High
        public SpeedPreset Speed;                // default Medium
        public bool PreciseScroll;               // default true (the toggle, not the Alt mod)
        public bool TrackpadSimulation;          // default true (controls glide/bounce on Regular & High)
        public MomentumArrestMode MomentumArrest;// default DirectionChange
        public bool FastScrollEnabled;           // default true (gates the speedup curve)
        public bool CtrlWheelZoom;               // default true
        public bool AltWheelPrecise;             // default true
        public bool DarkMode;                    // default true
        public bool InvertDrag;                  // default false (Natural Drag Direction)
        public bool DisablePointerAccel;         // default false (Raw Linear Pointer)

        // --- Extended macOS fork parity global settings ---
        public bool EnableScroll;                // default true (separate Scroll kill switch)
        public bool EnableButtons;               // default true (separate Buttons kill switch)
        public bool LockPointerDuringDrag;       // default true (Pointer Freeze during drag modes)
        public bool SwiftScrollEnabled;          // default true (visible Swift Scroll modifier toggle)
        public int ModHorizontalMask;            // default KeyModShift (1)
        public int ModZoomMask;                  // default KeyModCtrl (2)
        public int ModPreciseMask;               // default KeyModAlt (4)
        public int ModSwiftMask;                 // default KeyModCtrl | KeyModShift (3)
        public bool RightClickDragEnabled;       // default false (opt-in Button 2 right-click drag)
        public int ClickHoldMs;                  // default 250, clamped 150..800
        public int DoubleClickWindowMs;          // default 280, clamped 150..500
        public bool ModTapEnabled;               // default false (QMK-style ModTap primary button layer)
        public int ModTapButtonId;               // default ButtonThumb (8)
        public int ModTapThresholdMs;            // default 180, clamped 80..500
        public RemapAction ModTapLeftClickAction;  // default None
        public RemapAction ModTapRightClickAction; // default None
        public string ActiveProfileName;         // default "Default"

        // --- Software Updates & Telemetry settings ---
        public string UpdateChannel;             // "stable" or "beta" (default "stable")
        public bool AutoCheckUpdates;            // default true
        public string CustomAppcastUrl;          // default ""
        public bool TelemetryEnabled;            // default true
        public string TelemetryEndpointUrl;      // default ""

        // Persisted original Windows SPI_GETMOUSE values captured before MMF
        // first disables pointer acceleration, so turning DisablePointerAccel
        // back off after a restart restores the user's real settings (P0-12).
        public bool HasOrigMouseParams;
        public int OrigMouseThresh1;
        public int OrigMouseThresh2;
        public int OrigMouseSpeed;

        // Per-app rules (default includes winrust / common non-PTP explorer replacements -> SmoothWheel)
        public List<PerAppRule> AppRules;

        // Button remaps (Right opt-in, Middle, Back, Forward, and extra CID-based buttons)
        public List<ButtonRemap> Buttons;

        // Standard button IDs (match Win32 XBUTTON semantics for extra buttons).
        public const int ButtonRight = 2;
        public const int ButtonMiddle = 3;
        public const int ButtonBack = 4;
        public const int ButtonForward = 5;
        public const int ButtonTiltLeft = 6;
        public const int ButtonTiltRight = 7;
        public const int ButtonThumb = 8;

        public const int MaxRemapAction = 59;

        // Keyboard modifier bitmask flags (shared by Scroll Modifiers, Shortcuts, RequiredKeyMods).
        public const int KeyModNone = 0;
        public const int KeyModShift = 1;
        public const int KeyModCtrl = 2;
        public const int KeyModAlt = 4;
        public const int KeyModWin = 8;
        public const int KeyModAllMask = 15;

        // PerAppRule.ScrollDirectionOverride constants.
        public const int ScrollDirInherit = 0;
        public const int ScrollDirForceNormal = 1;
        public const int ScrollDirForceInverted = 2;

        // Timing clamp bounds.
        public const int ClickHoldMsMin = 150;
        public const int ClickHoldMsMax = 800;
        public const int DoubleClickWindowMsMin = 150;
        public const int DoubleClickWindowMsMax = 500;
        public const int ModTapThresholdMsMin = 80;
        public const int ModTapThresholdMsMax = 500;

        public const string AppVersion = "1.0.0";

        public const int JsonSchemaVersion = 2;
        public const string JsonFormatId = "MacMouseFix-Windows";

        private static readonly object SaveLock = new object();

        private const double SpeedMin = 0.25;
        private const double SpeedMax = 4.0;
        private const double BoostMin = 1.0;
        private const double BoostMax = 4.0;
        private const double InertiaMin = 0.25;
        private const double InertiaMax = 2.5;

        private const string StartupRegKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        private const string StartupValueName = "MacMouseFix";

        private struct GlobalLoadFlags
        {
            public bool SawShiftWheelHorizontal;
            public bool SawCtrlWheelZoom;
            public bool SawAltWheelPrecise;
            public bool SawSwiftScrollEnabled;
            public bool SawModHorizontalMask;
            public bool SawModZoomMask;
            public bool SawModPreciseMask;
            public bool SawModSwiftMask;
        }

        public MmfConfig()
        {
            AppRules = new List<PerAppRule>();
            Buttons = new List<ButtonRemap>();

            // Seed physics presets and extended settings to their shipped defaults
            // so any construction path (including Load, which starts from a bare
            // instance and only overwrites keys that are present) keeps the Mac
            // Mouse Fix feel when an older config.ini omits these keys.
            Smoothness = SmoothnessPreset.High;
            Speed = SpeedPreset.Medium;
            PreciseScroll = true;
            TrackpadSimulation = true;
            MomentumArrest = MomentumArrestMode.DirectionChange;
            FastScrollEnabled = true;
            CtrlWheelZoom = true;
            AltWheelPrecise = true;
            DarkMode = true;
            InvertDrag = false;
            DisablePointerAccel = false;

            EnableScroll = true;
            EnableButtons = true;
            LockPointerDuringDrag = true;
            SwiftScrollEnabled = true;
            ModHorizontalMask = KeyModShift;
            ModZoomMask = KeyModCtrl;
            ModPreciseMask = KeyModAlt;
            ModSwiftMask = KeyModCtrl | KeyModShift;
            RightClickDragEnabled = false;
            ClickHoldMs = 250;
            DoubleClickWindowMs = 280;
            ModTapEnabled = false;
            ModTapButtonId = ButtonThumb;
            ModTapThresholdMs = 180;
            ModTapLeftClickAction = RemapAction.None;
            ModTapRightClickAction = RemapAction.None;
            ActiveProfileName = "Default";
            PtpBackend = "auto";

            UpdateChannel = "stable";
            AutoCheckUpdates = true;
            CustomAppcastUrl = "";
            TelemetryEnabled = true;
            TelemetryEndpointUrl = "";
        }

        public static string NormalizePtpBackend(string backend)
        {
            if (string.IsNullOrEmpty(backend))
            {
                return "auto";
            }
            string b = backend.Trim().ToLowerInvariant();
            if (b == "synthetic" || b == "usbip" || b == "vhf" || b == "wheel" || b == "auto")
            {
                return b;
            }
            return "auto";
        }

        public static string NormalizeUpdateChannel(string channel)
        {
            if (!string.IsNullOrEmpty(channel)
                && string.Equals(channel.Trim(), "beta", StringComparison.OrdinalIgnoreCase))
            {
                return "beta";
            }
            return "stable";
        }

        public static string TelemetryUuidPath
        {
            get
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(Path.Combine(appData, "MacMouseFix"), "telemetry_uuid");
            }
        }

        public static string LoadOrCreateTelemetryUuid()
        {
            string path = TelemetryUuidPath;
            try
            {
                if (File.Exists(path))
                {
                    string raw = File.ReadAllText(path, Encoding.UTF8).Trim();
                    Guid parsed;
                    if (!string.IsNullOrEmpty(raw)
                        && Guid.TryParseExact(raw, "D", out parsed)
                        && parsed != Guid.Empty)
                    {
                        return parsed.ToString("D").ToLowerInvariant();
                    }
                }
            }
            catch (Exception)
            {
            }

            string created = Guid.NewGuid().ToString("D").ToLowerInvariant();
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(path, created, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            return created;
        }

        public static string ConfigPath
        {
            get
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(Path.Combine(appData, "MacMouseFix"), "config.ini");
            }
        }

        public static MmfConfig LoadOrCreateDefault()
        {
            string path = ConfigPath;
            try
            {
                if (File.Exists(path))
                {
                    bool normalizedChanged;
                    MmfConfig loaded = Load(path, out normalizedChanged);
                    if (loaded != null)
                    {
                        // P1-10.7 fix: persist cleaned legacy display names once so
                        // old "(CID 0xXXXX)" labels on disk are upgraded while
                        // preserving every user setting and button remap.
                        if (normalizedChanged)
                        {
                            try { loaded.Save(); } catch (Exception) { }
                        }
                        return loaded;
                    }
                }
            }
            catch (Exception)
            {
                // Fall through to default on any read/parse failure.
            }

            MmfConfig def = CreateDefault();
            try
            {
                def.Save();
            }
            catch (Exception)
            {
                // Best effort; return in-memory default even if disk write fails.
            }
            return def;
        }

        public static MmfConfig CreateDefault()
        {
            MmfConfig c = new MmfConfig();
            c.Enabled = true;
            c.DefaultScrollMode = ScrollMode.Ptp;
            c.PtpBackend = "auto";
            c.InvertScroll = false;
            c.SpeedScale = 1.0;
            c.FastScrollBoost = 1.0;
            c.InertiaStrength = 1.0;
            c.ShiftWheelHorizontal = true;
            c.StartWithWindows = false;
            c.Smoothness = SmoothnessPreset.High;
            c.Speed = SpeedPreset.Medium;
            c.PreciseScroll = true;
            c.TrackpadSimulation = true;
            c.MomentumArrest = MomentumArrestMode.DirectionChange;
            c.FastScrollEnabled = true;
            c.CtrlWheelZoom = true;
            c.AltWheelPrecise = true;
            c.DarkMode = true;
            c.InvertDrag = false;
            c.DisablePointerAccel = false;
            c.EnableScroll = true;
            c.EnableButtons = true;
            c.LockPointerDuringDrag = true;
            c.SwiftScrollEnabled = true;
            c.ModHorizontalMask = KeyModShift;
            c.ModZoomMask = KeyModCtrl;
            c.ModPreciseMask = KeyModAlt;
            c.ModSwiftMask = KeyModCtrl | KeyModShift;
            c.RightClickDragEnabled = false;
            c.ClickHoldMs = 250;
            c.DoubleClickWindowMs = 280;
            c.ModTapEnabled = false;
            c.ModTapButtonId = ButtonThumb;
            c.ModTapThresholdMs = 180;
            c.ModTapLeftClickAction = RemapAction.None;
            c.ModTapRightClickAction = RemapAction.None;
            c.ActiveProfileName = "Default";
            c.UpdateChannel = "stable";
            c.AutoCheckUpdates = true;
            c.CustomAppcastUrl = "";
            c.TelemetryEnabled = true;
            c.TelemetryEndpointUrl = "";

            // Default per-app rules: WinRust (rust-explorer) scrolls smoothly out of the box.
            PerAppRule rustExplorer = new PerAppRule();
            rustExplorer.ProcessName = "rust-explorer.exe";
            rustExplorer.Mode = ScrollMode.SmoothWheel;
            rustExplorer.InvertScroll = false;
            rustExplorer.OverrideSpeed = false;
            rustExplorer.SpeedScale = 1.0;
            rustExplorer.DisableAll = false;
            c.AppRules.Add(rustExplorer);

            // Common non-PTP apps also get smooth wheel.
            // NOTE: native Windows File Explorer (explorer.exe) is intentionally left on
            // its default PTP mode so it keeps rubber-band Precision Touchpad scrolling.
            c.AppRules.Add(MakeRule("notepad.exe", ScrollMode.SmoothWheel));

            // Mac Mouse Fix-style button defaults.
            ButtonRemap middle = new ButtonRemap();
            middle.ButtonId = ButtonMiddle;
            middle.Cid = 0;
            middle.DisplayName = DefaultDisplayNameForButton(ButtonMiddle, 0);
            middle.ClickAction = RemapAction.DefaultPassThrough;
            middle.ScrollAction = RemapAction.PinchZoom;
            middle.DragAction = RemapAction.SmoothPanScroll;
            c.Buttons.Add(middle);

            ButtonRemap back = new ButtonRemap();
            back.ButtonId = ButtonBack;
            back.Cid = 0;
            back.DisplayName = DefaultDisplayNameForButton(ButtonBack, 0);
            back.ClickAction = RemapAction.BrowserBack;
            back.ScrollAction = RemapAction.HorizontalScroll;
            back.DragAction = RemapAction.TaskView;
            c.Buttons.Add(back);

            ButtonRemap forward = new ButtonRemap();
            forward.ButtonId = ButtonForward;
            forward.Cid = 0;
            forward.DisplayName = DefaultDisplayNameForButton(ButtonForward, 0);
            forward.ClickAction = RemapAction.BrowserForward;
            forward.ScrollAction = RemapAction.Volume;
            forward.DragAction = RemapAction.ShowDesktop;
            c.Buttons.Add(forward);

            return c;
        }

        private static PerAppRule MakeRule(string process, ScrollMode mode)
        {
            PerAppRule r = new PerAppRule();
            r.ProcessName = process;
            r.Mode = mode;
            r.InvertScroll = false;
            r.OverrideSpeed = false;
            r.SpeedScale = 1.0;
            r.DisableAll = false;
            return r;
        }

        public void Save()
        {
            SaveTo(ConfigPath);
        }

        public void SaveTo(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("Config path cannot be empty.", "path");
            }
            lock (SaveLock)
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string tmp = path + ".tmp";
                using (StreamWriter w = new StreamWriter(tmp, false))
                {
                    WriteTo(w);
                }

                // P2-4e fix: atomic NTFS File.Replace when target exists, with
                // fallback to Delete+Move if Replace is unavailable.
                if (File.Exists(path))
                {
                    string bak = path + ".bak";
                    try
                    {
                        File.Replace(tmp, path, bak, true);
                        try { if (File.Exists(bak)) File.Delete(bak); } catch (Exception) { }
                    }
                    catch (Exception)
                    {
                        File.Delete(path);
                        File.Move(tmp, path);
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
        }

        public static MmfConfig LoadFrom(string path)
        {
            string ignoredError;
            MmfConfig cfg;
            if (TryLoadFrom(path, out cfg, out ignoredError))
            {
                return cfg;
            }
            return null;
        }

        public static bool TryLoadFrom(string path, out MmfConfig cfg, out string error)
        {
            cfg = null;
            error = null;
            if (string.IsNullOrEmpty(path))
            {
                error = "Config path is empty.";
                return false;
            }
            if (!File.Exists(path))
            {
                error = "Config file does not exist.";
                return false;
            }
            try
            {
                bool normalizedChanged;
                MmfConfig loaded = Load(path, out normalizedChanged);
                if (loaded == null)
                {
                    error = "Failed to parse config file.";
                    return false;
                }
                cfg = loaded;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private void WriteTo(StreamWriter w)
        {
            w.WriteLine("; Mac Mouse Fix (Windows) configuration");
            w.WriteLine("; Auto-generated. Edit with care.");
            w.WriteLine();

            w.WriteLine("[global]");
            w.WriteLine("Enabled=" + BoolStr(Enabled));
            w.WriteLine("DefaultScrollMode=" + ((int)DefaultScrollMode).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("PtpBackend=" + NormalizePtpBackend(PtpBackend));
            w.WriteLine("InvertScroll=" + BoolStr(InvertScroll));
            w.WriteLine("SpeedScale=" + DoubleStr(SpeedScale));
            w.WriteLine("FastScrollBoost=" + DoubleStr(FastScrollBoost));
            w.WriteLine("InertiaStrength=" + DoubleStr(InertiaStrength));
            w.WriteLine("ShiftWheelHorizontal=" + BoolStr(ShiftWheelHorizontal));
            w.WriteLine("StartWithWindows=" + BoolStr(StartWithWindows));
            w.WriteLine("Smoothness=" + ((int)Smoothness).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("Speed=" + ((int)Speed).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("PreciseScroll=" + BoolStr(PreciseScroll));
            w.WriteLine("TrackpadSimulation=" + BoolStr(TrackpadSimulation));
            w.WriteLine("MomentumArrest=" + ((int)MomentumArrest).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("FastScrollEnabled=" + BoolStr(FastScrollEnabled));
            w.WriteLine("CtrlWheelZoom=" + BoolStr(CtrlWheelZoom));
            w.WriteLine("AltWheelPrecise=" + BoolStr(AltWheelPrecise));
            w.WriteLine("DarkMode=" + BoolStr(DarkMode));
            w.WriteLine("InvertDrag=" + BoolStr(InvertDrag));
            w.WriteLine("DisablePointerAccel=" + BoolStr(DisablePointerAccel));
            w.WriteLine("EnableScroll=" + BoolStr(EnableScroll));
            w.WriteLine("EnableButtons=" + BoolStr(EnableButtons));
            w.WriteLine("LockPointerDuringDrag=" + BoolStr(LockPointerDuringDrag));
            w.WriteLine("SwiftScrollEnabled=" + BoolStr(SwiftScrollEnabled));
            w.WriteLine("ModHorizontalMask=" + (ModHorizontalMask & KeyModAllMask).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("ModZoomMask=" + (ModZoomMask & KeyModAllMask).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("ModPreciseMask=" + (ModPreciseMask & KeyModAllMask).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("ModSwiftMask=" + (ModSwiftMask & KeyModAllMask).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("RightClickDragEnabled=" + BoolStr(RightClickDragEnabled));
            w.WriteLine("ClickHoldMs=" + ClampInt(ClickHoldMs, ClickHoldMsMin, ClickHoldMsMax).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("DoubleClickWindowMs=" + ClampInt(DoubleClickWindowMs, DoubleClickWindowMsMin, DoubleClickWindowMsMax).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("ModTapEnabled=" + BoolStr(ModTapEnabled));
            w.WriteLine("ModTapButtonId=" + (ModTapButtonId >= ButtonRight ? ModTapButtonId : ButtonThumb).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("ModTapThresholdMs=" + ClampInt(ModTapThresholdMs, ModTapThresholdMsMin, ModTapThresholdMsMax).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("ModTapLeftClickAction=" + ((int)ModTapLeftClickAction).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("ModTapRightClickAction=" + ((int)ModTapRightClickAction).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("ActiveProfileName=" + Escape(string.IsNullOrEmpty(ActiveProfileName) ? "Default" : ActiveProfileName));
            if (HasOrigMouseParams)
            {
                w.WriteLine("HasOrigMouseParams=true");
                w.WriteLine("OrigMouseThresh1=" + OrigMouseThresh1.ToString(CultureInfo.InvariantCulture));
                w.WriteLine("OrigMouseThresh2=" + OrigMouseThresh2.ToString(CultureInfo.InvariantCulture));
                w.WriteLine("OrigMouseSpeed=" + OrigMouseSpeed.ToString(CultureInfo.InvariantCulture));
            }
            w.WriteLine();

            if (AppRules != null)
            {
                for (int i = 0; i < AppRules.Count; i++)
                {
                    PerAppRule r = AppRules[i];
                    if (r == null)
                    {
                        continue;
                    }
                    int effectiveDir = r.ScrollDirectionOverride;
                    if (effectiveDir == ScrollDirInherit && r.InvertScroll)
                    {
                        effectiveDir = ScrollDirForceInverted;
                    }
                    effectiveDir = ClampInt(effectiveDir, ScrollDirInherit, ScrollDirForceInverted);
                    bool effectiveInvert = (effectiveDir == ScrollDirForceInverted);

                    w.WriteLine("[app:" + i.ToString(CultureInfo.InvariantCulture) + "]");
                    w.WriteLine("ProcessName=" + Escape(r.ProcessName));
                    w.WriteLine("Mode=" + ((int)r.Mode).ToString(CultureInfo.InvariantCulture));
                    w.WriteLine("InvertScroll=" + BoolStr(effectiveInvert));
                    w.WriteLine("ScrollDirectionOverride=" + effectiveDir.ToString(CultureInfo.InvariantCulture));
                    w.WriteLine("OverrideSpeed=" + BoolStr(r.OverrideSpeed));
                    w.WriteLine("SpeedScale=" + DoubleStr(r.SpeedScale));
                    w.WriteLine("DisableAll=" + BoolStr(r.DisableAll));
                    w.WriteLine();

                    if (r.ButtonOverrides != null)
                    {
                        for (int j = 0; j < r.ButtonOverrides.Count; j++)
                        {
                            ButtonRemap ov = r.ButtonOverrides[j];
                            if (ov == null)
                            {
                                continue;
                            }
                            w.WriteLine("[app:" + i.ToString(CultureInfo.InvariantCulture)
                                + ":button:" + j.ToString(CultureInfo.InvariantCulture) + "]");
                            WriteButtonFields(w, ov);
                            w.WriteLine();
                        }
                    }
                }
            }

            if (Buttons != null)
            {
                for (int i = 0; i < Buttons.Count; i++)
                {
                    ButtonRemap b = Buttons[i];
                    if (b == null)
                    {
                        continue;
                    }
                    w.WriteLine("[button:" + i.ToString(CultureInfo.InvariantCulture) + "]");
                    WriteButtonFields(w, b);
                    w.WriteLine();
                }
            }

            w.WriteLine("[Updates]");
            w.WriteLine("UpdateChannel=" + NormalizeUpdateChannel(UpdateChannel));
            w.WriteLine("AutoCheckUpdates=" + BoolStr(AutoCheckUpdates));
            w.WriteLine("CustomAppcastUrl=" + Escape(CustomAppcastUrl));
            w.WriteLine();

            w.WriteLine("[Telemetry]");
            w.WriteLine("TelemetryEnabled=" + BoolStr(TelemetryEnabled));
            w.WriteLine("TelemetryEndpointUrl=" + Escape(TelemetryEndpointUrl));
            w.WriteLine();
        }

        private static void WriteButtonFields(StreamWriter w, ButtonRemap b)
        {
            w.WriteLine("ButtonId=" + b.ButtonId.ToString(CultureInfo.InvariantCulture));
            w.WriteLine("Cid=" + ((int)b.Cid).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("DisplayName=" + Escape(b.DisplayName));
            w.WriteLine("ClickAction=" + ((int)b.ClickAction).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("ScrollAction=" + ((int)b.ScrollAction).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("DragAction=" + ((int)b.DragAction).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("DoubleClickAction=" + ((int)b.DoubleClickAction).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("TripleClickAction=" + ((int)b.TripleClickAction).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("HoldAction=" + ((int)b.HoldAction).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("ClickShortcutVk=" + ClampInt(b.ClickShortcutVk, 0, 255).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("ClickShortcutMods=" + (b.ClickShortcutMods & KeyModAllMask).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("DoubleClickShortcutVk=" + ClampInt(b.DoubleClickShortcutVk, 0, 255).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("DoubleClickShortcutMods=" + (b.DoubleClickShortcutMods & KeyModAllMask).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("HoldShortcutVk=" + ClampInt(b.HoldShortcutVk, 0, 255).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("HoldShortcutMods=" + (b.HoldShortcutMods & KeyModAllMask).ToString(CultureInfo.InvariantCulture));
            w.WriteLine("RequiredKeyMods=" + (b.RequiredKeyMods & KeyModAllMask).ToString(CultureInfo.InvariantCulture));
        }

        private static MmfConfig Load(string path, out bool normalizedChanged)
        {
            normalizedChanged = false;
            MmfConfig c = new MmfConfig();
            // Start from defaults for globals so missing keys keep sane values.
            MmfConfig baseline = new MmfConfig();
            baseline.Enabled = true;
            baseline.DefaultScrollMode = ScrollMode.Ptp;
            baseline.SpeedScale = 1.0;
            baseline.FastScrollBoost = 1.0;
            baseline.InertiaStrength = 1.0;
            baseline.ShiftWheelHorizontal = true;
            c.Enabled = baseline.Enabled;
            c.DefaultScrollMode = baseline.DefaultScrollMode;
            c.SpeedScale = baseline.SpeedScale;
            c.FastScrollBoost = baseline.FastScrollBoost;
            c.InertiaStrength = baseline.InertiaStrength;
            c.ShiftWheelHorizontal = baseline.ShiftWheelHorizontal;

            GlobalLoadFlags globalFlags = new GlobalLoadFlags();
            Dictionary<int, PerAppRule> appRulesByIniIndex = new Dictionary<int, PerAppRule>();
            bool sawAnyButtonSection = false;
            bool sawAnyAppSection = false;

            string currentSection = null;
            PerAppRule currentRule = null;
            int currentRuleIniIndex = -1;
            bool currentRuleSawScrollDir = false;
            ButtonRemap currentButton = null;
            ButtonRemap currentAppButton = null;
            int currentAppButtonOwnerIndex = -1;

            string[] lines = File.ReadAllLines(path);
            for (int li = 0; li < lines.Length; li++)
            {
                string raw = lines[li];
                if (raw == null)
                {
                    continue;
                }
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#')
                {
                    continue;
                }

                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    // Finalize previous dynamic section.
                    FlushSection(
                        c,
                        currentRule,
                        currentRuleIniIndex,
                        currentRuleSawScrollDir,
                        appRulesByIniIndex,
                        currentButton,
                        currentAppButton,
                        currentAppButtonOwnerIndex);
                    currentRule = null;
                    currentRuleIniIndex = -1;
                    currentRuleSawScrollDir = false;
                    currentButton = null;
                    currentAppButton = null;
                    currentAppButtonOwnerIndex = -1;

                    currentSection = line.Substring(1, line.Length - 2).Trim();
                    int appOwnerIdx;
                    int appRuleIdx;
                    if (TryParseAppButtonSection(currentSection, out appOwnerIdx))
                    {
                        currentAppButton = new ButtonRemap();
                        currentAppButtonOwnerIndex = appOwnerIdx;
                    }
                    else if (TryParseAppSection(currentSection, out appRuleIdx))
                    {
                        sawAnyAppSection = true;
                        currentRule = MakeRule("", ScrollMode.Ptp);
                        currentRuleIniIndex = appRuleIdx;
                        currentRuleSawScrollDir = false;
                    }
                    else if (SectionIs(currentSection, "button"))
                    {
                        sawAnyButtonSection = true;
                        currentButton = new ButtonRemap();
                    }
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq < 0)
                {
                    continue;
                }
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();

                if (string.Equals(currentSection, "global", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyGlobal(c, key, val, ref globalFlags);
                }
                else if (string.Equals(currentSection, "Updates", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyUpdates(c, key, val);
                }
                else if (string.Equals(currentSection, "Telemetry", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyTelemetry(c, key, val);
                }
                else if (currentRule != null)
                {
                    ApplyRule(currentRule, key, val, ref currentRuleSawScrollDir);
                }
                else if (currentAppButton != null)
                {
                    ApplyButton(currentAppButton, key, val);
                }
                else if (currentButton != null)
                {
                    ApplyButton(currentButton, key, val);
                }
            }
            FlushSection(
                c,
                currentRule,
                currentRuleIniIndex,
                currentRuleSawScrollDir,
                appRulesByIniIndex,
                currentButton,
                currentAppButton,
                currentAppButtonOwnerIndex);

            ReconcileScrollModifiers(c, globalFlags);
            if (string.IsNullOrEmpty(c.ActiveProfileName))
            {
                c.ActiveProfileName = "Default";
            }

            if (!sawAnyButtonSection)
            {
                MmfConfig defaults = CreateDefault();
                c.Buttons = defaults.Buttons;
                if (!sawAnyAppSection)
                {
                    c.AppRules = defaults.AppRules;
                }
                normalizedChanged = true;
            }
            if (c.NormalizeButtons())
            {
                normalizedChanged = true;
            }
            return c;
        }

        // Deduplicate buttons by ButtonId (first wins) and guarantee that the
        // standard buttons 3, 4, 5 always exist. Returns true if any row was
        // dropped, added, deduplicated, or renamed during normalization.
        private bool NormalizeButtons()
        {
            bool changed = false;
            if (Buttons == null)
            {
                Buttons = new List<ButtonRemap>();
            }

            // Drop spurious rows and normalize legacy display names before dedup.
            if (CleanupLegacyButtons())
            {
                changed = true;
            }

            List<ButtonRemap> deduped = new List<ButtonRemap>();
            Dictionary<int, bool> seen = new Dictionary<int, bool>();
            for (int i = 0; i < Buttons.Count; i++)
            {
                ButtonRemap b = Buttons[i];
                if (b == null)
                {
                    changed = true;
                    continue;
                }
                if (seen.ContainsKey(b.ButtonId))
                {
                    changed = true;
                    continue;
                }
                seen[b.ButtonId] = true;
                deduped.Add(b);
            }
            Buttons = deduped;

            if (EnsureStandardButton(ButtonMiddle)) changed = true;
            if (EnsureStandardButton(ButtonBack)) changed = true;
            if (EnsureStandardButton(ButtonForward)) changed = true;
            return changed;
        }

        // Remove previously-saved junk rows and normalize legacy display names,
        // preserving each row's user-configured actions. The spurious
        // ButtonId==2001 (= 2000 + consumer usage 0x01) rows came from the old
        // Raw Input HID heuristic firing on Logitech HID++ keep-alive packets;
        // drop any whose DisplayName mentions the 0x000C consumer page.
        private bool CleanupLegacyButtons()
        {
            if (Buttons == null)
            {
                return false;
            }
            bool changed = false;
            List<ButtonRemap> kept = new List<ButtonRemap>();
            for (int i = 0; i < Buttons.Count; i++)
            {
                ButtonRemap b = Buttons[i];
                if (b == null)
                {
                    changed = true;
                    continue;
                }
                string name = b.DisplayName == null ? "" : b.DisplayName;
                if (b.ButtonId == 2001 && name.IndexOf("0x000C", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    changed = true;
                    continue;
                }
                string cleaned = CleanButtonDisplayName(name, b.Cid, b.ButtonId);
                if (!string.Equals(b.DisplayName, cleaned, StringComparison.Ordinal))
                {
                    b.DisplayName = cleaned;
                    changed = true;
                }
                kept.Add(b);
            }
            Buttons = kept;
            return changed;
        }

        // Strip "(CID 0xXXXX)" clutter and map raw legacy / Logitech names onto clean
        // canonical human names while preserving CID metadata separately in ButtonRemap.Cid.
        public static string CleanButtonDisplayName(string name, ushort cid, int buttonId)
        {
            string s = name == null ? "" : name.Trim();
            int cidIdx = s.IndexOf("(CID 0x", StringComparison.OrdinalIgnoreCase);
            if (cidIdx >= 0)
            {
                s = s.Substring(0, cidIdx).Trim();
            }

            if (buttonId == ButtonRight || string.Equals(s, "Right Button", StringComparison.OrdinalIgnoreCase))
            {
                return "Right Click";
            }
            if (buttonId == ButtonMiddle || string.Equals(s, "Middle Button", StringComparison.OrdinalIgnoreCase))
            {
                return "Middle Click";
            }
            if (buttonId == ButtonBack || string.Equals(s, "Back Button (X1)", StringComparison.OrdinalIgnoreCase))
            {
                return "Back Button";
            }
            if (buttonId == ButtonForward || string.Equals(s, "Forward Button (X2)", StringComparison.OrdinalIgnoreCase))
            {
                return "Forward Button";
            }
            if (cid == 0x005B || string.Equals(s, "Wheel Tilt Left", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "Tilt Wheel Left", StringComparison.OrdinalIgnoreCase))
            {
                return "Tilt Wheel Left";
            }
            if (cid == 0x005D || string.Equals(s, "Wheel Tilt Right", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "Tilt Wheel Right", StringComparison.OrdinalIgnoreCase))
            {
                return "Tilt Wheel Right";
            }
            if (cid == 0x00D0 || cid == 0x00C3 || cid == 0x00D7
                || string.Equals(s, "Virtual Gesture", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "Virtual Gesture (alt)", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "Thumb / Gesture", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "Thumb / Gesture Button", StringComparison.OrdinalIgnoreCase))
            {
                return "Thumb / Gesture Button";
            }
            if (s.Length > 0)
            {
                return s;
            }
            return DefaultDisplayNameForButton(buttonId, cid);
        }

        // Map raw legacy display names onto the current clean human names.
        private static string NormalizeLegacyButtonName(string name)
        {
            return CleanButtonDisplayName(name, 0, 0);
        }

        private bool EnsureStandardButton(int buttonId)
        {
            for (int i = 0; i < Buttons.Count; i++)
            {
                ButtonRemap b = Buttons[i];
                if (b != null && b.ButtonId == buttonId)
                {
                    if (string.IsNullOrEmpty(b.DisplayName))
                    {
                        b.DisplayName = DefaultDisplayNameForButton(buttonId, 0);
                        return true;
                    }
                    return false;
                }
            }
            ButtonRemap added = new ButtonRemap();
            added.ButtonId = buttonId;
            added.Cid = 0;
            added.DisplayName = DefaultDisplayNameForButton(buttonId, 0);
            added.ClickAction = RemapAction.DefaultPassThrough;
            added.ScrollAction = RemapAction.None;
            added.DragAction = RemapAction.None;
            Buttons.Add(added);
            return true;
        }

        private static void FlushSection(
            MmfConfig c,
            PerAppRule rule,
            int ruleIniIndex,
            bool ruleSawScrollDir,
            Dictionary<int, PerAppRule> appRulesByIniIndex,
            ButtonRemap button,
            ButtonRemap appButton,
            int appButtonOwnerIndex)
        {
            if (rule != null)
            {
                if (ruleSawScrollDir)
                {
                    rule.ScrollDirectionOverride = ClampInt(rule.ScrollDirectionOverride, ScrollDirInherit, ScrollDirForceInverted);
                    rule.InvertScroll = (rule.ScrollDirectionOverride == ScrollDirForceInverted);
                }
                else
                {
                    rule.ScrollDirectionOverride = rule.InvertScroll ? ScrollDirForceInverted : ScrollDirInherit;
                }

                if (!string.IsNullOrEmpty(rule.ProcessName))
                {
                    c.AppRules.Add(rule);
                    if (ruleIniIndex >= 0)
                    {
                        appRulesByIniIndex[ruleIniIndex] = rule;
                    }
                }
            }
            if (appButton != null)
            {
                PerAppRule owner = null;
                if (appButtonOwnerIndex >= 0 && appRulesByIniIndex.ContainsKey(appButtonOwnerIndex))
                {
                    owner = appRulesByIniIndex[appButtonOwnerIndex];
                }
                else if (appButtonOwnerIndex < 0 && c.AppRules.Count > 0)
                {
                    owner = c.AppRules[c.AppRules.Count - 1];
                }

                if (owner != null)
                {
                    if (appButton.ButtonId == 0)
                    {
                        appButton.ButtonId = ButtonMiddle;
                    }
                    appButton.DisplayName = CleanButtonDisplayName(appButton.DisplayName, appButton.Cid, appButton.ButtonId);
                    if (owner.ButtonOverrides == null)
                    {
                        owner.ButtonOverrides = new List<ButtonRemap>();
                    }
                    if (owner.GetButtonOverride(appButton.ButtonId) == null)
                    {
                        owner.ButtonOverrides.Add(appButton);
                    }
                }
            }
            if (button != null)
            {
                // A section with neither ButtonId nor legacy Button defaults to Middle.
                if (button.ButtonId == 0)
                {
                    button.ButtonId = ButtonMiddle;
                }
                if (string.IsNullOrEmpty(button.DisplayName))
                {
                    button.DisplayName = DefaultDisplayNameForButton(button.ButtonId, button.Cid);
                }
                c.Buttons.Add(button);
            }
        }

        private static bool TryParseAppButtonSection(string section, out int appIndex)
        {
            appIndex = -1;
            if (string.IsNullOrEmpty(section))
            {
                return false;
            }
            string[] parts = section.Split(':');
            if (parts.Length < 3)
            {
                return false;
            }
            if (!string.Equals(parts[0].Trim(), "app", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (!string.Equals(parts[2].Trim(), "button", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            int parsedIdx;
            if (!int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedIdx) || parsedIdx < 0)
            {
                return false;
            }
            appIndex = parsedIdx;
            return true;
        }

        private static bool TryParseAppSection(string section, out int appIndex)
        {
            appIndex = -1;
            if (string.IsNullOrEmpty(section))
            {
                return false;
            }
            if (string.Equals(section, "app", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            string[] parts = section.Split(':');
            if (parts.Length != 2)
            {
                return false;
            }
            if (!string.Equals(parts[0].Trim(), "app", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            int parsedIdx;
            if (int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedIdx) && parsedIdx >= 0)
            {
                appIndex = parsedIdx;
            }
            return true;
        }

        private static bool SectionIs(string section, string prefix)
        {
            if (section == null)
            {
                return false;
            }
            return section.StartsWith(prefix + ":", StringComparison.OrdinalIgnoreCase)
                || string.Equals(section, prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static void ReconcileScrollModifiers(MmfConfig c, GlobalLoadFlags f)
        {
            // Keep legacy ShiftWheelHorizontal / CtrlWheelZoom / AltWheelPrecise / SwiftScrollEnabled
            // flags synchronized seamlessly with customizable modifier masks.
            if (!f.SawModHorizontalMask)
            {
                c.ModHorizontalMask = c.ShiftWheelHorizontal ? KeyModShift : KeyModNone;
            }
            else if (c.ModHorizontalMask == KeyModNone)
            {
                c.ShiftWheelHorizontal = false;
            }
            else if (!f.SawShiftWheelHorizontal)
            {
                c.ShiftWheelHorizontal = true;
            }

            if (!f.SawModZoomMask)
            {
                c.ModZoomMask = c.CtrlWheelZoom ? KeyModCtrl : KeyModNone;
            }
            else if (c.ModZoomMask == KeyModNone)
            {
                c.CtrlWheelZoom = false;
            }
            else if (!f.SawCtrlWheelZoom)
            {
                c.CtrlWheelZoom = true;
            }

            if (!f.SawModPreciseMask)
            {
                c.ModPreciseMask = c.AltWheelPrecise ? KeyModAlt : KeyModNone;
            }
            else if (c.ModPreciseMask == KeyModNone)
            {
                c.AltWheelPrecise = false;
            }
            else if (!f.SawAltWheelPrecise)
            {
                c.AltWheelPrecise = true;
            }

            if (!f.SawModSwiftMask)
            {
                c.ModSwiftMask = c.SwiftScrollEnabled ? (KeyModCtrl | KeyModShift) : KeyModNone;
            }
            else if (c.ModSwiftMask == KeyModNone)
            {
                c.SwiftScrollEnabled = false;
            }
            else if (!f.SawSwiftScrollEnabled)
            {
                c.SwiftScrollEnabled = true;
            }
        }

        private static void ApplyGlobal(MmfConfig c, string key, string val, ref GlobalLoadFlags flags)
        {
            if (string.Equals(key, "Enabled", StringComparison.OrdinalIgnoreCase))
            {
                c.Enabled = ParseBool(val, c.Enabled);
            }
            else if (string.Equals(key, "DefaultScrollMode", StringComparison.OrdinalIgnoreCase))
            {
                c.DefaultScrollMode = (ScrollMode)ParseEnumInt(val, (int)c.DefaultScrollMode, 0, 2);
            }
            else if (string.Equals(key, "PtpBackend", StringComparison.OrdinalIgnoreCase))
            {
                c.PtpBackend = NormalizePtpBackend(Unescape(val));
            }
            else if (string.Equals(key, "InvertScroll", StringComparison.OrdinalIgnoreCase))
            {
                c.InvertScroll = ParseBool(val, c.InvertScroll);
            }
            else if (string.Equals(key, "SpeedScale", StringComparison.OrdinalIgnoreCase))
            {
                c.SpeedScale = ClampDouble(ParseDouble(val, c.SpeedScale), SpeedMin, SpeedMax);
            }
            else if (string.Equals(key, "FastScrollBoost", StringComparison.OrdinalIgnoreCase))
            {
                c.FastScrollBoost = ClampDouble(ParseDouble(val, c.FastScrollBoost), BoostMin, BoostMax);
            }
            else if (string.Equals(key, "InertiaStrength", StringComparison.OrdinalIgnoreCase))
            {
                c.InertiaStrength = ClampDouble(ParseDouble(val, c.InertiaStrength), InertiaMin, InertiaMax);
            }
            else if (string.Equals(key, "ShiftWheelHorizontal", StringComparison.OrdinalIgnoreCase))
            {
                c.ShiftWheelHorizontal = ParseBool(val, c.ShiftWheelHorizontal);
                flags.SawShiftWheelHorizontal = true;
            }
            else if (string.Equals(key, "StartWithWindows", StringComparison.OrdinalIgnoreCase))
            {
                c.StartWithWindows = ParseBool(val, c.StartWithWindows);
            }
            else if (string.Equals(key, "Smoothness", StringComparison.OrdinalIgnoreCase))
            {
                c.Smoothness = (SmoothnessPreset)ParseEnumInt(val, (int)c.Smoothness, 0, 2);
            }
            else if (string.Equals(key, "Speed", StringComparison.OrdinalIgnoreCase))
            {
                c.Speed = (SpeedPreset)ParseEnumInt(val, (int)c.Speed, 0, 3);
            }
            else if (string.Equals(key, "PreciseScroll", StringComparison.OrdinalIgnoreCase))
            {
                c.PreciseScroll = ParseBool(val, c.PreciseScroll);
            }
            else if (string.Equals(key, "TrackpadSimulation", StringComparison.OrdinalIgnoreCase))
            {
                c.TrackpadSimulation = ParseBool(val, c.TrackpadSimulation);
            }
            else if (string.Equals(key, "MomentumArrest", StringComparison.OrdinalIgnoreCase))
            {
                c.MomentumArrest = (MomentumArrestMode)ParseEnumInt(val, (int)c.MomentumArrest, 0, 2);
            }
            else if (string.Equals(key, "FastScrollEnabled", StringComparison.OrdinalIgnoreCase))
            {
                c.FastScrollEnabled = ParseBool(val, c.FastScrollEnabled);
            }
            else if (string.Equals(key, "CtrlWheelZoom", StringComparison.OrdinalIgnoreCase))
            {
                c.CtrlWheelZoom = ParseBool(val, c.CtrlWheelZoom);
                flags.SawCtrlWheelZoom = true;
            }
            else if (string.Equals(key, "AltWheelPrecise", StringComparison.OrdinalIgnoreCase))
            {
                c.AltWheelPrecise = ParseBool(val, c.AltWheelPrecise);
                flags.SawAltWheelPrecise = true;
            }
            else if (string.Equals(key, "DarkMode", StringComparison.OrdinalIgnoreCase))
            {
                c.DarkMode = ParseBool(val, c.DarkMode);
            }
            else if (string.Equals(key, "InvertDrag", StringComparison.OrdinalIgnoreCase))
            {
                c.InvertDrag = ParseBool(val, c.InvertDrag);
            }
            else if (string.Equals(key, "DisablePointerAccel", StringComparison.OrdinalIgnoreCase))
            {
                c.DisablePointerAccel = ParseBool(val, c.DisablePointerAccel);
            }
            else if (string.Equals(key, "EnableScroll", StringComparison.OrdinalIgnoreCase))
            {
                c.EnableScroll = ParseBool(val, c.EnableScroll);
            }
            else if (string.Equals(key, "EnableButtons", StringComparison.OrdinalIgnoreCase))
            {
                c.EnableButtons = ParseBool(val, c.EnableButtons);
            }
            else if (string.Equals(key, "LockPointerDuringDrag", StringComparison.OrdinalIgnoreCase))
            {
                c.LockPointerDuringDrag = ParseBool(val, c.LockPointerDuringDrag);
            }
            else if (string.Equals(key, "SwiftScrollEnabled", StringComparison.OrdinalIgnoreCase))
            {
                c.SwiftScrollEnabled = ParseBool(val, c.SwiftScrollEnabled);
                flags.SawSwiftScrollEnabled = true;
            }
            else if (string.Equals(key, "ModHorizontalMask", StringComparison.OrdinalIgnoreCase))
            {
                c.ModHorizontalMask = ParseModMask(val, c.ModHorizontalMask);
                flags.SawModHorizontalMask = true;
            }
            else if (string.Equals(key, "ModZoomMask", StringComparison.OrdinalIgnoreCase))
            {
                c.ModZoomMask = ParseModMask(val, c.ModZoomMask);
                flags.SawModZoomMask = true;
            }
            else if (string.Equals(key, "ModPreciseMask", StringComparison.OrdinalIgnoreCase))
            {
                c.ModPreciseMask = ParseModMask(val, c.ModPreciseMask);
                flags.SawModPreciseMask = true;
            }
            else if (string.Equals(key, "ModSwiftMask", StringComparison.OrdinalIgnoreCase))
            {
                c.ModSwiftMask = ParseModMask(val, c.ModSwiftMask);
                flags.SawModSwiftMask = true;
            }
            else if (string.Equals(key, "RightClickDragEnabled", StringComparison.OrdinalIgnoreCase))
            {
                c.RightClickDragEnabled = ParseBool(val, c.RightClickDragEnabled);
            }
            else if (string.Equals(key, "ClickHoldMs", StringComparison.OrdinalIgnoreCase))
            {
                c.ClickHoldMs = ParseClampedInt(val, c.ClickHoldMs, ClickHoldMsMin, ClickHoldMsMax);
            }
            else if (string.Equals(key, "DoubleClickWindowMs", StringComparison.OrdinalIgnoreCase))
            {
                c.DoubleClickWindowMs = ParseClampedInt(val, c.DoubleClickWindowMs, DoubleClickWindowMsMin, DoubleClickWindowMsMax);
            }
            else if (string.Equals(key, "ModTapEnabled", StringComparison.OrdinalIgnoreCase))
            {
                c.ModTapEnabled = ParseBool(val, c.ModTapEnabled);
            }
            else if (string.Equals(key, "ModTapButtonId", StringComparison.OrdinalIgnoreCase))
            {
                int parsedBtn;
                if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedBtn) && parsedBtn >= ButtonRight)
                {
                    c.ModTapButtonId = parsedBtn;
                }
            }
            else if (string.Equals(key, "ModTapThresholdMs", StringComparison.OrdinalIgnoreCase))
            {
                c.ModTapThresholdMs = ParseClampedInt(val, c.ModTapThresholdMs, ModTapThresholdMsMin, ModTapThresholdMsMax);
            }
            else if (string.Equals(key, "ModTapLeftClickAction", StringComparison.OrdinalIgnoreCase))
            {
                c.ModTapLeftClickAction = (RemapAction)ParseEnumInt(val, (int)c.ModTapLeftClickAction, 0, MaxRemapAction);
            }
            else if (string.Equals(key, "ModTapRightClickAction", StringComparison.OrdinalIgnoreCase))
            {
                c.ModTapRightClickAction = (RemapAction)ParseEnumInt(val, (int)c.ModTapRightClickAction, 0, MaxRemapAction);
            }
            else if (string.Equals(key, "ActiveProfileName", StringComparison.OrdinalIgnoreCase))
            {
                string profileName = Unescape(val).Trim();
                c.ActiveProfileName = profileName.Length > 0 ? profileName : "Default";
            }
            else if (string.Equals(key, "HasOrigMouseParams", StringComparison.OrdinalIgnoreCase))
            {
                c.HasOrigMouseParams = ParseBool(val, c.HasOrigMouseParams);
            }
            else if (string.Equals(key, "OrigMouseThresh1", StringComparison.OrdinalIgnoreCase))
            {
                c.OrigMouseThresh1 = ParseEnumInt(val, c.OrigMouseThresh1, 0, 1000);
            }
            else if (string.Equals(key, "OrigMouseThresh2", StringComparison.OrdinalIgnoreCase))
            {
                c.OrigMouseThresh2 = ParseEnumInt(val, c.OrigMouseThresh2, 0, 1000);
            }
            else if (string.Equals(key, "OrigMouseSpeed", StringComparison.OrdinalIgnoreCase))
            {
                c.OrigMouseSpeed = ParseEnumInt(val, c.OrigMouseSpeed, 0, 100);
            }
        }

        private static void ApplyUpdates(MmfConfig c, string key, string val)
        {
            if (string.Equals(key, "UpdateChannel", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "Channel", StringComparison.OrdinalIgnoreCase))
            {
                c.UpdateChannel = NormalizeUpdateChannel(Unescape(val));
            }
            else if (string.Equals(key, "AutoCheckUpdates", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "AutoCheck", StringComparison.OrdinalIgnoreCase))
            {
                c.AutoCheckUpdates = ParseBool(val, c.AutoCheckUpdates);
            }
            else if (string.Equals(key, "CustomAppcastUrl", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "CustomFeedUrl", StringComparison.OrdinalIgnoreCase))
            {
                c.CustomAppcastUrl = Unescape(val).Trim();
            }
        }

        private static void ApplyTelemetry(MmfConfig c, string key, string val)
        {
            if (string.Equals(key, "TelemetryEnabled", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "Enabled", StringComparison.OrdinalIgnoreCase))
            {
                c.TelemetryEnabled = ParseBool(val, c.TelemetryEnabled);
            }
            else if (string.Equals(key, "TelemetryEndpointUrl", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "EndpointUrl", StringComparison.OrdinalIgnoreCase))
            {
                c.TelemetryEndpointUrl = Unescape(val).Trim();
            }
        }

        private static void ApplyRule(PerAppRule r, string key, string val, ref bool sawScrollDir)
        {
            if (string.Equals(key, "ProcessName", StringComparison.OrdinalIgnoreCase))
            {
                r.ProcessName = Unescape(val);
            }
            else if (string.Equals(key, "Mode", StringComparison.OrdinalIgnoreCase))
            {
                r.Mode = (ScrollMode)ParseEnumInt(val, (int)r.Mode, 0, 2);
            }
            else if (string.Equals(key, "InvertScroll", StringComparison.OrdinalIgnoreCase))
            {
                r.InvertScroll = ParseBool(val, r.InvertScroll);
            }
            else if (string.Equals(key, "ScrollDirectionOverride", StringComparison.OrdinalIgnoreCase))
            {
                r.ScrollDirectionOverride = ParseEnumInt(val, r.ScrollDirectionOverride, ScrollDirInherit, ScrollDirForceInverted);
                sawScrollDir = true;
            }
            else if (string.Equals(key, "OverrideSpeed", StringComparison.OrdinalIgnoreCase))
            {
                r.OverrideSpeed = ParseBool(val, r.OverrideSpeed);
            }
            else if (string.Equals(key, "SpeedScale", StringComparison.OrdinalIgnoreCase))
            {
                r.SpeedScale = ClampDouble(ParseDouble(val, r.SpeedScale), SpeedMin, SpeedMax);
            }
            else if (string.Equals(key, "DisableAll", StringComparison.OrdinalIgnoreCase))
            {
                r.DisableAll = ParseBool(val, r.DisableAll);
            }
        }

        private static void ApplyButton(ButtonRemap b, string key, string val)
        {
            if (string.Equals(key, "ButtonId", StringComparison.OrdinalIgnoreCase))
            {
                int parsed;
                if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed >= ButtonRight)
                {
                    b.ButtonId = parsed;
                }
            }
            else if (string.Equals(key, "Cid", StringComparison.OrdinalIgnoreCase))
            {
                int parsedCid;
                if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedCid)
                    && parsedCid >= 0 && parsedCid <= 0xFFFF)
                {
                    b.Cid = (ushort)parsedCid;
                }
            }
            else if (string.Equals(key, "DisplayName", StringComparison.OrdinalIgnoreCase))
            {
                b.DisplayName = Unescape(val);
            }
            else if (string.Equals(key, "Button", StringComparison.OrdinalIgnoreCase))
            {
                // Legacy key: only apply if ButtonId has not been set yet (maps 0->3, 1->4, 2->5).
                if (b.ButtonId == 0)
                {
                    int legacy = ParseEnumInt(val, 0, 0, 2);
                    if (legacy == 1)
                    {
                        b.ButtonId = ButtonBack;
                    }
                    else if (legacy == 2)
                    {
                        b.ButtonId = ButtonForward;
                    }
                    else
                    {
                        b.ButtonId = ButtonMiddle;
                    }
                }
            }
            else if (string.Equals(key, "ClickAction", StringComparison.OrdinalIgnoreCase))
            {
                b.ClickAction = (RemapAction)ParseEnumInt(val, (int)b.ClickAction, 0, MaxRemapAction);
            }
            else if (string.Equals(key, "ScrollAction", StringComparison.OrdinalIgnoreCase))
            {
                b.ScrollAction = (RemapAction)ParseEnumInt(val, (int)b.ScrollAction, 0, MaxRemapAction);
            }
            else if (string.Equals(key, "DragAction", StringComparison.OrdinalIgnoreCase))
            {
                b.DragAction = (RemapAction)ParseEnumInt(val, (int)b.DragAction, 0, MaxRemapAction);
            }
            else if (string.Equals(key, "DoubleClickAction", StringComparison.OrdinalIgnoreCase))
            {
                b.DoubleClickAction = (RemapAction)ParseEnumInt(val, (int)b.DoubleClickAction, 0, MaxRemapAction);
            }
            else if (string.Equals(key, "TripleClickAction", StringComparison.OrdinalIgnoreCase))
            {
                b.TripleClickAction = (RemapAction)ParseEnumInt(val, (int)b.TripleClickAction, 0, MaxRemapAction);
            }
            else if (string.Equals(key, "HoldAction", StringComparison.OrdinalIgnoreCase))
            {
                b.HoldAction = (RemapAction)ParseEnumInt(val, (int)b.HoldAction, 0, MaxRemapAction);
            }
            else if (string.Equals(key, "ClickShortcutVk", StringComparison.OrdinalIgnoreCase))
            {
                b.ClickShortcutVk = ParseEnumInt(val, b.ClickShortcutVk, 0, 255);
            }
            else if (string.Equals(key, "ClickShortcutMods", StringComparison.OrdinalIgnoreCase))
            {
                b.ClickShortcutMods = ParseModMask(val, b.ClickShortcutMods);
            }
            else if (string.Equals(key, "DoubleClickShortcutVk", StringComparison.OrdinalIgnoreCase))
            {
                b.DoubleClickShortcutVk = ParseEnumInt(val, b.DoubleClickShortcutVk, 0, 255);
            }
            else if (string.Equals(key, "DoubleClickShortcutMods", StringComparison.OrdinalIgnoreCase))
            {
                b.DoubleClickShortcutMods = ParseModMask(val, b.DoubleClickShortcutMods);
            }
            else if (string.Equals(key, "HoldShortcutVk", StringComparison.OrdinalIgnoreCase))
            {
                b.HoldShortcutVk = ParseEnumInt(val, b.HoldShortcutVk, 0, 255);
            }
            else if (string.Equals(key, "HoldShortcutMods", StringComparison.OrdinalIgnoreCase))
            {
                b.HoldShortcutMods = ParseModMask(val, b.HoldShortcutMods);
            }
            else if (string.Equals(key, "RequiredKeyMods", StringComparison.OrdinalIgnoreCase))
            {
                b.RequiredKeyMods = ParseModMask(val, b.RequiredKeyMods);
            }
        }

        public MmfConfig Clone()
        {
            MmfConfig copy = new MmfConfig();
            copy.CopyFrom(this);
            return copy;
        }

        public void CopyFrom(MmfConfig src)
        {
            if (src == null)
            {
                return;
            }
            this.Enabled = src.Enabled;
            this.DefaultScrollMode = src.DefaultScrollMode;
            this.PtpBackend = NormalizePtpBackend(src.PtpBackend);
            this.InvertScroll = src.InvertScroll;
            this.SpeedScale = src.SpeedScale;
            this.FastScrollBoost = src.FastScrollBoost;
            this.InertiaStrength = src.InertiaStrength;
            this.ShiftWheelHorizontal = src.ShiftWheelHorizontal;
            this.StartWithWindows = src.StartWithWindows;
            this.Smoothness = src.Smoothness;
            this.Speed = src.Speed;
            this.PreciseScroll = src.PreciseScroll;
            this.TrackpadSimulation = src.TrackpadSimulation;
            this.MomentumArrest = src.MomentumArrest;
            this.FastScrollEnabled = src.FastScrollEnabled;
            this.CtrlWheelZoom = src.CtrlWheelZoom;
            this.AltWheelPrecise = src.AltWheelPrecise;
            this.DarkMode = src.DarkMode;
            this.InvertDrag = src.InvertDrag;
            this.DisablePointerAccel = src.DisablePointerAccel;

            this.EnableScroll = src.EnableScroll;
            this.EnableButtons = src.EnableButtons;
            this.LockPointerDuringDrag = src.LockPointerDuringDrag;
            this.SwiftScrollEnabled = src.SwiftScrollEnabled;
            this.ModHorizontalMask = src.ModHorizontalMask & KeyModAllMask;
            this.ModZoomMask = src.ModZoomMask & KeyModAllMask;
            this.ModPreciseMask = src.ModPreciseMask & KeyModAllMask;
            this.ModSwiftMask = src.ModSwiftMask & KeyModAllMask;
            this.RightClickDragEnabled = src.RightClickDragEnabled;
            this.ClickHoldMs = ClampInt(src.ClickHoldMs, ClickHoldMsMin, ClickHoldMsMax);
            this.DoubleClickWindowMs = ClampInt(src.DoubleClickWindowMs, DoubleClickWindowMsMin, DoubleClickWindowMsMax);
            this.ModTapEnabled = src.ModTapEnabled;
            this.ModTapButtonId = src.ModTapButtonId >= ButtonRight ? src.ModTapButtonId : ButtonThumb;
            this.ModTapThresholdMs = ClampInt(src.ModTapThresholdMs, ModTapThresholdMsMin, ModTapThresholdMsMax);
            this.ModTapLeftClickAction = src.ModTapLeftClickAction;
            this.ModTapRightClickAction = src.ModTapRightClickAction;
            this.ActiveProfileName = string.IsNullOrEmpty(src.ActiveProfileName) ? "Default" : src.ActiveProfileName;
            this.UpdateChannel = NormalizeUpdateChannel(src.UpdateChannel);
            this.AutoCheckUpdates = src.AutoCheckUpdates;
            this.CustomAppcastUrl = src.CustomAppcastUrl == null ? "" : src.CustomAppcastUrl.Trim();
            this.TelemetryEnabled = src.TelemetryEnabled;
            this.TelemetryEndpointUrl = src.TelemetryEndpointUrl == null ? "" : src.TelemetryEndpointUrl.Trim();

            if (src.HasOrigMouseParams)
            {
                this.HasOrigMouseParams = src.HasOrigMouseParams;
                this.OrigMouseThresh1 = src.OrigMouseThresh1;
                this.OrigMouseThresh2 = src.OrigMouseThresh2;
                this.OrigMouseSpeed = src.OrigMouseSpeed;
            }

            this.AppRules = new List<PerAppRule>();
            if (src.AppRules != null)
            {
                for (int i = 0; i < src.AppRules.Count; i++)
                {
                    PerAppRule r = src.AppRules[i];
                    this.AppRules.Add(r == null ? null : r.Clone());
                }
            }
            this.Buttons = new List<ButtonRemap>();
            if (src.Buttons != null)
            {
                for (int i = 0; i < src.Buttons.Count; i++)
                {
                    ButtonRemap b = src.Buttons[i];
                    this.Buttons.Add(b == null ? null : b.Clone());
                }
            }
        }

        public void SetScrollModifierMasks(int horizontalMask, int zoomMask, int preciseMask, int swiftMask)
        {
            ModHorizontalMask = horizontalMask & KeyModAllMask;
            ModZoomMask = zoomMask & KeyModAllMask;
            ModPreciseMask = preciseMask & KeyModAllMask;
            ModSwiftMask = swiftMask & KeyModAllMask;
            ShiftWheelHorizontal = (ModHorizontalMask != KeyModNone);
            CtrlWheelZoom = (ModZoomMask != KeyModNone);
            AltWheelPrecise = (ModPreciseMask != KeyModNone);
            SwiftScrollEnabled = (ModSwiftMask != KeyModNone);
        }

        public void RestoreDefaultScrollModifiers()
        {
            SetScrollModifierMasks(KeyModShift, KeyModCtrl, KeyModAlt, KeyModCtrl | KeyModShift);
        }

        public int GetEffectiveModHorizontalMask()
        {
            return ShiftWheelHorizontal ? (ModHorizontalMask & KeyModAllMask) : KeyModNone;
        }

        public int GetEffectiveModZoomMask()
        {
            return CtrlWheelZoom ? (ModZoomMask & KeyModAllMask) : KeyModNone;
        }

        public int GetEffectiveModPreciseMask()
        {
            return AltWheelPrecise ? (ModPreciseMask & KeyModAllMask) : KeyModNone;
        }

        public int GetEffectiveModSwiftMask()
        {
            return SwiftScrollEnabled ? (ModSwiftMask & KeyModAllMask) : KeyModNone;
        }

        public static string FormatShortcutLabel(int vk, int mods)
        {
            return ButtonRemap.FormatShortcutLabel(vk, mods);
        }

        public static string FormatModifierMaskLabel(int mods)
        {
            return ButtonRemap.FormatModifierMaskLabel(mods);
        }

        public PerAppRule FindRuleForProcess(string processName)
        {
            if (string.IsNullOrEmpty(processName) || AppRules == null)
            {
                return null;
            }
            string wanted = NormalizeProcess(processName);
            for (int i = 0; i < AppRules.Count; i++)
            {
                PerAppRule r = AppRules[i];
                if (r == null || string.IsNullOrEmpty(r.ProcessName))
                {
                    continue;
                }
                if (string.Equals(NormalizeProcess(r.ProcessName), wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return r;
                }
            }
            return null;
        }

        public ScrollMode GetEffectiveScrollMode(string processName)
        {
            PerAppRule r = FindRuleForProcess(processName);
            if (r != null)
            {
                return r.Mode;
            }
            return DefaultScrollMode;
        }

        public bool GetEffectiveInvertScroll(string processName)
        {
            PerAppRule r = FindRuleForProcess(processName);
            if (r != null)
            {
                return r.ResolveInvertScroll(InvertScroll);
            }
            return InvertScroll;
        }

        public ButtonRemap GetEffectiveButtonRemap(string processName, int buttonId)
        {
            PerAppRule r = FindRuleForProcess(processName);
            if (r != null)
            {
                ButtonRemap ov = r.GetButtonOverride(buttonId);
                if (ov != null)
                {
                    return ov;
                }
            }
            return GetButtonRemap(buttonId);
        }

        public ButtonRemap GetButtonRemap(int buttonId)
        {
            if (Buttons == null)
            {
                return null;
            }
            for (int i = 0; i < Buttons.Count; i++)
            {
                ButtonRemap b = Buttons[i];
                if (b != null && b.ButtonId == buttonId)
                {
                    return b;
                }
            }
            return null;
        }

        public ButtonRemap GetButtonRemap(RemapButton button)
        {
            int buttonId;
            if (button == RemapButton.Back)
            {
                buttonId = ButtonBack;
            }
            else if (button == RemapButton.Forward)
            {
                buttonId = ButtonForward;
            }
            else
            {
                buttonId = ButtonMiddle;
            }
            return GetButtonRemap(buttonId);
        }

        public static bool IsThumbGestureCid(ushort cid)
        {
            return cid == 0x00D0 || cid == 0x00C3 || cid == 0x00D7;
        }

        private ButtonRemap FindButtonByCid(ushort cid)
        {
            if (cid == 0 || Buttons == null)
            {
                return null;
            }
            for (int i = 0; i < Buttons.Count; i++)
            {
                ButtonRemap b = Buttons[i];
                if (b != null && b.Cid == cid)
                {
                    return b;
                }
            }
            return null;
        }

        public bool TryMergeDiscoveredButton(int buttonId, ushort cid, string displayName)
        {
            bool changed;
            EnsureButtonRemapInternal(buttonId, cid, displayName, out changed);
            return changed;
        }

        public ButtonRemap EnsureButtonRemap(int buttonId, ushort cid, string displayName)
        {
            bool changed;
            return EnsureButtonRemapInternal(buttonId, cid, displayName, out changed);
        }

        private ButtonRemap EnsureButtonRemapInternal(int buttonId, ushort cid, string displayName, out bool changed)
        {
            changed = false;
            if (Buttons == null)
            {
                Buttons = new List<ButtonRemap>();
            }

            ButtonRemap existing = GetButtonRemap(buttonId);
            if (existing == null && cid != 0)
            {
                existing = FindButtonByCid(cid);
            }
            if (existing != null)
            {
                if (cid != 0 && existing.Cid != cid)
                {
                    existing.Cid = cid;
                    changed = true;
                }
                string candidate = !string.IsNullOrEmpty(displayName) ? displayName : existing.DisplayName;
                string cleaned = CleanButtonDisplayName(candidate, existing.Cid, existing.ButtonId);
                if (!string.IsNullOrEmpty(cleaned) && !string.Equals(existing.DisplayName, cleaned, StringComparison.Ordinal))
                {
                    existing.DisplayName = cleaned;
                    changed = true;
                }
                return existing;
            }

            ButtonRemap added = new ButtonRemap();
            added.ButtonId = buttonId;
            added.Cid = cid;
            added.DisplayName = CleanButtonDisplayName(displayName, cid, buttonId);
            added.ClickAction = RemapAction.DefaultPassThrough;
            added.ScrollAction = RemapAction.None;
            // Newly discovered Thumb / Gesture buttons default straight to signature 4-Way Drag!
            added.DragAction = IsThumbGestureCid(cid) ? RemapAction.FourWayGestures : RemapAction.None;
            Buttons.Add(added);
            changed = true;
            return added;
        }

        public bool RemoveExtraButton(int buttonId)
        {
            if (buttonId == ButtonMiddle || buttonId == ButtonBack || buttonId == ButtonForward)
            {
                return false;
            }
            if ((buttonId < 6 && buttonId != ButtonRight) || Buttons == null)
            {
                return false;
            }
            for (int i = 0; i < Buttons.Count; i++)
            {
                ButtonRemap b = Buttons[i];
                if (b != null && b.ButtonId == buttonId)
                {
                    Buttons.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        public static string DefaultDisplayNameForButton(int buttonId, ushort cid)
        {
            if (buttonId == ButtonRight)
            {
                return "Right Click";
            }
            if (buttonId == ButtonMiddle)
            {
                return "Middle Click";
            }
            if (buttonId == ButtonBack)
            {
                return "Back Button";
            }
            if (buttonId == ButtonForward)
            {
                return "Forward Button";
            }
            if (buttonId == ButtonTiltLeft || cid == 0x005B)
            {
                return "Tilt Wheel Left";
            }
            if (buttonId == ButtonTiltRight || cid == 0x005D)
            {
                return "Tilt Wheel Right";
            }
            if (buttonId == ButtonThumb || IsThumbGestureCid(cid))
            {
                return "Thumb / Gesture Button";
            }
            return "Button " + buttonId.ToString(CultureInfo.InvariantCulture);
        }

        // Global live change notification (GUI raises this on Save/Apply)
        public static event Action<MmfConfig> ConfigChanged;

        public static void NotifyChanged(MmfConfig newConfig)
        {
            Action<MmfConfig> handler = ConfigChanged;
            if (handler != null)
            {
                handler(newConfig);
            }
        }

        public static void SetStartWithWindows(bool enable, string exePath)
        {
            RegistryKey key = null;
            try
            {
                key = Registry.CurrentUser.OpenSubKey(StartupRegKey, true);
                if (key == null)
                {
                    key = Registry.CurrentUser.CreateSubKey(StartupRegKey);
                }
                if (key == null)
                {
                    return;
                }

                if (enable)
                {
                    string quoted = exePath;
                    if (!string.IsNullOrEmpty(quoted) && quoted[0] != '"')
                    {
                        quoted = "\"" + quoted + "\"";
                    }
                    // Append --run so the bridge stays resident in the tray at startup
                    // instead of exiting immediately.
                    string value = string.IsNullOrEmpty(quoted) ? "" : (quoted + " --run");
                    key.SetValue(StartupValueName, value, RegistryValueKind.String);
                }
                else
                {
                    object existing = key.GetValue(StartupValueName);
                    if (existing != null)
                    {
                        key.DeleteValue(StartupValueName, false);
                    }
                }
            }
            catch (Exception)
            {
                // Best effort; startup registration failures are non-fatal.
            }
            finally
            {
                if (key != null)
                {
                    key.Close();
                }
            }
        }

        // ---- JSON Export / Import ----

        public Dictionary<string, object> ToJsonDictionary()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["format"] = JsonFormatId;
            d["schemaVersion"] = JsonSchemaVersion;

            d["enabled"] = Enabled;
            d["defaultScrollMode"] = DefaultScrollMode.ToString();
            d["ptpBackend"] = NormalizePtpBackend(PtpBackend);
            d["invertScroll"] = InvertScroll;
            d["speedScale"] = SpeedScale;
            d["fastScrollBoost"] = FastScrollBoost;
            d["inertiaStrength"] = InertiaStrength;
            d["shiftWheelHorizontal"] = ShiftWheelHorizontal;
            d["startWithWindows"] = StartWithWindows;
            d["smoothness"] = Smoothness.ToString();
            d["speed"] = Speed.ToString();
            d["preciseScroll"] = PreciseScroll;
            d["trackpadSimulation"] = TrackpadSimulation;
            d["momentumArrest"] = MomentumArrest.ToString();
            d["fastScrollEnabled"] = FastScrollEnabled;
            d["ctrlWheelZoom"] = CtrlWheelZoom;
            d["altWheelPrecise"] = AltWheelPrecise;
            d["darkMode"] = DarkMode;
            d["invertDrag"] = InvertDrag;
            d["disablePointerAccel"] = DisablePointerAccel;

            d["enableScroll"] = EnableScroll;
            d["enableButtons"] = EnableButtons;
            d["lockPointerDuringDrag"] = LockPointerDuringDrag;
            d["swiftScrollEnabled"] = SwiftScrollEnabled;
            d["modHorizontalMask"] = ModHorizontalMask & KeyModAllMask;
            d["modZoomMask"] = ModZoomMask & KeyModAllMask;
            d["modPreciseMask"] = ModPreciseMask & KeyModAllMask;
            d["modSwiftMask"] = ModSwiftMask & KeyModAllMask;
            d["rightClickDragEnabled"] = RightClickDragEnabled;
            d["clickHoldMs"] = ClampInt(ClickHoldMs, ClickHoldMsMin, ClickHoldMsMax);
            d["doubleClickWindowMs"] = ClampInt(DoubleClickWindowMs, DoubleClickWindowMsMin, DoubleClickWindowMsMax);
            d["modTapEnabled"] = ModTapEnabled;
            d["modTapButtonId"] = ModTapButtonId >= ButtonRight ? ModTapButtonId : ButtonThumb;
            d["modTapThresholdMs"] = ClampInt(ModTapThresholdMs, ModTapThresholdMsMin, ModTapThresholdMsMax);
            d["modTapLeftClickAction"] = ModTapLeftClickAction.ToString();
            d["modTapRightClickAction"] = ModTapRightClickAction.ToString();
            d["activeProfileName"] = string.IsNullOrEmpty(ActiveProfileName) ? "Default" : ActiveProfileName;

            List<object> rules = new List<object>();
            if (AppRules != null)
            {
                for (int i = 0; i < AppRules.Count; i++)
                {
                    PerAppRule r = AppRules[i];
                    if (r == null)
                    {
                        continue;
                    }
                    int effectiveDir = r.ScrollDirectionOverride;
                    if (effectiveDir == ScrollDirInherit && r.InvertScroll)
                    {
                        effectiveDir = ScrollDirForceInverted;
                    }
                    effectiveDir = ClampInt(effectiveDir, ScrollDirInherit, ScrollDirForceInverted);
                    bool effectiveInvert = (effectiveDir == ScrollDirForceInverted);

                    Dictionary<string, object> rd = new Dictionary<string, object>();
                    rd["processName"] = r.ProcessName == null ? "" : r.ProcessName;
                    rd["mode"] = r.Mode.ToString();
                    rd["invertScroll"] = effectiveInvert;
                    rd["scrollDirectionOverride"] = effectiveDir;
                    rd["overrideSpeed"] = r.OverrideSpeed;
                    rd["speedScale"] = r.SpeedScale;
                    rd["disableAll"] = r.DisableAll;

                    List<object> overrides = new List<object>();
                    if (r.ButtonOverrides != null)
                    {
                        for (int j = 0; j < r.ButtonOverrides.Count; j++)
                        {
                            ButtonRemap ov = r.ButtonOverrides[j];
                            if (ov != null)
                            {
                                overrides.Add(ButtonRemapToJsonDict(ov));
                            }
                        }
                    }
                    rd["buttonOverrides"] = overrides;
                    rules.Add(rd);
                }
            }
            d["appRules"] = rules;

            List<object> buttons = new List<object>();
            if (Buttons != null)
            {
                for (int i = 0; i < Buttons.Count; i++)
                {
                    ButtonRemap b = Buttons[i];
                    if (b != null)
                    {
                        buttons.Add(ButtonRemapToJsonDict(b));
                    }
                }
            }
            d["buttons"] = buttons;
            return d;
        }

        public string ExportToJson()
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 4 * 1024 * 1024;
            string compact = js.Serialize(ToJsonDictionary());
            return FormatJsonPretty(compact);
        }

        public static MmfConfig ImportFromJson(string json, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(json) || json.Trim().Length == 0)
            {
                error = "JSON content is empty.";
                return null;
            }

            object parsed;
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = 4 * 1024 * 1024;
                parsed = js.DeserializeObject(json);
            }
            catch (Exception ex)
            {
                error = "Invalid JSON syntax: " + ex.Message;
                return null;
            }

            Dictionary<string, object> rawRoot = parsed as Dictionary<string, object>;
            if (rawRoot == null)
            {
                error = "JSON root must be an object.";
                return null;
            }

            Dictionary<string, object> d = ToCaseInsensitiveDict(rawRoot);
            if (!HasAnyRecognizedConfigKey(d))
            {
                error = "JSON does not contain any recognized Mac Mouse Fix settings.";
                return null;
            }

            MmfConfig c = CreateDefault();
            GlobalLoadFlags flags = new GlobalLoadFlags();

            c.Enabled = JsonGetBool(d, "enabled", c.Enabled);
            c.DefaultScrollMode = (ScrollMode)JsonGetEnumInt(d, "defaultScrollMode", (int)c.DefaultScrollMode, typeof(ScrollMode), 0, 2);
            c.PtpBackend = NormalizePtpBackend(JsonGetString(d, "ptpBackend", c.PtpBackend));
            c.InvertScroll = JsonGetBool(d, "invertScroll", c.InvertScroll);
            c.SpeedScale = ClampDouble(JsonGetDouble(d, "speedScale", c.SpeedScale), SpeedMin, SpeedMax);
            c.FastScrollBoost = ClampDouble(JsonGetDouble(d, "fastScrollBoost", c.FastScrollBoost), BoostMin, BoostMax);
            c.InertiaStrength = ClampDouble(JsonGetDouble(d, "inertiaStrength", c.InertiaStrength), InertiaMin, InertiaMax);
            if (d.ContainsKey("shiftWheelHorizontal"))
            {
                c.ShiftWheelHorizontal = JsonGetBool(d, "shiftWheelHorizontal", c.ShiftWheelHorizontal);
                flags.SawShiftWheelHorizontal = true;
            }
            c.StartWithWindows = JsonGetBool(d, "startWithWindows", c.StartWithWindows);
            c.Smoothness = (SmoothnessPreset)JsonGetEnumInt(d, "smoothness", (int)c.Smoothness, typeof(SmoothnessPreset), 0, 2);
            c.Speed = (SpeedPreset)JsonGetEnumInt(d, "speed", (int)c.Speed, typeof(SpeedPreset), 0, 3);
            c.PreciseScroll = JsonGetBool(d, "preciseScroll", c.PreciseScroll);
            c.TrackpadSimulation = JsonGetBool(d, "trackpadSimulation", c.TrackpadSimulation);
            c.MomentumArrest = (MomentumArrestMode)JsonGetEnumInt(d, "momentumArrest", (int)c.MomentumArrest, typeof(MomentumArrestMode), 0, 2);
            c.FastScrollEnabled = JsonGetBool(d, "fastScrollEnabled", c.FastScrollEnabled);
            if (d.ContainsKey("ctrlWheelZoom"))
            {
                c.CtrlWheelZoom = JsonGetBool(d, "ctrlWheelZoom", c.CtrlWheelZoom);
                flags.SawCtrlWheelZoom = true;
            }
            if (d.ContainsKey("altWheelPrecise"))
            {
                c.AltWheelPrecise = JsonGetBool(d, "altWheelPrecise", c.AltWheelPrecise);
                flags.SawAltWheelPrecise = true;
            }
            c.DarkMode = JsonGetBool(d, "darkMode", c.DarkMode);
            c.InvertDrag = JsonGetBool(d, "invertDrag", c.InvertDrag);
            c.DisablePointerAccel = JsonGetBool(d, "disablePointerAccel", c.DisablePointerAccel);

            c.EnableScroll = JsonGetBool(d, "enableScroll", c.EnableScroll);
            c.EnableButtons = JsonGetBool(d, "enableButtons", c.EnableButtons);
            c.LockPointerDuringDrag = JsonGetBool(d, "lockPointerDuringDrag", c.LockPointerDuringDrag);
            if (d.ContainsKey("swiftScrollEnabled"))
            {
                c.SwiftScrollEnabled = JsonGetBool(d, "swiftScrollEnabled", c.SwiftScrollEnabled);
                flags.SawSwiftScrollEnabled = true;
            }
            if (d.ContainsKey("modHorizontalMask"))
            {
                c.ModHorizontalMask = JsonGetModMask(d, "modHorizontalMask", c.ModHorizontalMask);
                flags.SawModHorizontalMask = true;
            }
            if (d.ContainsKey("modZoomMask"))
            {
                c.ModZoomMask = JsonGetModMask(d, "modZoomMask", c.ModZoomMask);
                flags.SawModZoomMask = true;
            }
            if (d.ContainsKey("modPreciseMask"))
            {
                c.ModPreciseMask = JsonGetModMask(d, "modPreciseMask", c.ModPreciseMask);
                flags.SawModPreciseMask = true;
            }
            if (d.ContainsKey("modSwiftMask"))
            {
                c.ModSwiftMask = JsonGetModMask(d, "modSwiftMask", c.ModSwiftMask);
                flags.SawModSwiftMask = true;
            }
            c.RightClickDragEnabled = JsonGetBool(d, "rightClickDragEnabled", c.RightClickDragEnabled);
            c.ClickHoldMs = JsonGetClampedInt(d, "clickHoldMs", c.ClickHoldMs, ClickHoldMsMin, ClickHoldMsMax);
            c.DoubleClickWindowMs = JsonGetClampedInt(d, "doubleClickWindowMs", c.DoubleClickWindowMs, DoubleClickWindowMsMin, DoubleClickWindowMsMax);
            c.ModTapEnabled = JsonGetBool(d, "modTapEnabled", c.ModTapEnabled);
            c.ModTapButtonId = JsonGetMinInt(d, "modTapButtonId", c.ModTapButtonId, ButtonRight);
            c.ModTapThresholdMs = JsonGetClampedInt(d, "modTapThresholdMs", c.ModTapThresholdMs, ModTapThresholdMsMin, ModTapThresholdMsMax);
            c.ModTapLeftClickAction = (RemapAction)JsonGetEnumInt(d, "modTapLeftClickAction", (int)c.ModTapLeftClickAction, typeof(RemapAction), 0, MaxRemapAction);
            c.ModTapRightClickAction = (RemapAction)JsonGetEnumInt(d, "modTapRightClickAction", (int)c.ModTapRightClickAction, typeof(RemapAction), 0, MaxRemapAction);
            string profileName = JsonGetString(d, "activeProfileName", c.ActiveProfileName);
            profileName = profileName == null ? "" : profileName.Trim();
            c.ActiveProfileName = profileName.Length > 0 ? Escape(profileName) : "Default";

            ReconcileScrollModifiers(c, flags);

            if (d.ContainsKey("appRules"))
            {
                object[] rawRules = CoerceToObjectArray(d["appRules"]);
                if (rawRules != null)
                {
                    List<PerAppRule> rules = new List<PerAppRule>();
                    for (int i = 0; i < rawRules.Length; i++)
                    {
                        Dictionary<string, object> rawRule = rawRules[i] as Dictionary<string, object>;
                        if (rawRule == null)
                        {
                            continue;
                        }
                        Dictionary<string, object> rd = ToCaseInsensitiveDict(rawRule);
                        PerAppRule r = new PerAppRule();
                        r.ProcessName = Escape(JsonGetString(rd, "processName", "").Trim());
                        if (string.IsNullOrEmpty(r.ProcessName))
                        {
                            continue;
                        }
                        r.Mode = (ScrollMode)JsonGetEnumInt(rd, "mode", (int)ScrollMode.Ptp, typeof(ScrollMode), 0, 2);
                        r.InvertScroll = JsonGetBool(rd, "invertScroll", false);
                        if (rd.ContainsKey("scrollDirectionOverride"))
                        {
                            int dir = JsonGetClampedInt(rd, "scrollDirectionOverride", ScrollDirInherit, ScrollDirInherit, ScrollDirForceInverted);
                            r.SetScrollDirectionOverride(dir);
                        }
                        else
                        {
                            r.ScrollDirectionOverride = r.InvertScroll ? ScrollDirForceInverted : ScrollDirInherit;
                        }
                        r.OverrideSpeed = JsonGetBool(rd, "overrideSpeed", false);
                        r.SpeedScale = ClampDouble(JsonGetDouble(rd, "speedScale", 1.0), SpeedMin, SpeedMax);
                        r.DisableAll = JsonGetBool(rd, "disableAll", false);

                        if (rd.ContainsKey("buttonOverrides"))
                        {
                            object[] rawOverrides = CoerceToObjectArray(rd["buttonOverrides"]);
                            if (rawOverrides != null)
                            {
                                for (int j = 0; j < rawOverrides.Length; j++)
                                {
                                    Dictionary<string, object> rawOv = rawOverrides[j] as Dictionary<string, object>;
                                    if (rawOv == null)
                                    {
                                        continue;
                                    }
                                    ButtonRemap ov = JsonDictToButtonRemap(ToCaseInsensitiveDict(rawOv));
                                    if (ov != null && r.GetButtonOverride(ov.ButtonId) == null)
                                    {
                                        r.ButtonOverrides.Add(ov);
                                    }
                                }
                            }
                        }
                        rules.Add(r);
                    }
                    c.AppRules = rules;
                }
            }

            if (d.ContainsKey("buttons"))
            {
                object[] rawButtons = CoerceToObjectArray(d["buttons"]);
                if (rawButtons != null)
                {
                    List<ButtonRemap> buttons = new List<ButtonRemap>();
                    for (int i = 0; i < rawButtons.Length; i++)
                    {
                        Dictionary<string, object> rawBtn = rawButtons[i] as Dictionary<string, object>;
                        if (rawBtn == null)
                        {
                            continue;
                        }
                        ButtonRemap b = JsonDictToButtonRemap(ToCaseInsensitiveDict(rawBtn));
                        if (b != null)
                        {
                            buttons.Add(b);
                        }
                    }
                    c.Buttons = buttons;
                }
            }

            c.NormalizeButtons();
            return c;
        }

        private static Dictionary<string, object> ButtonRemapToJsonDict(ButtonRemap b)
        {
            Dictionary<string, object> bd = new Dictionary<string, object>();
            bd["buttonId"] = b.ButtonId;
            bd["cid"] = (int)b.Cid;
            bd["displayName"] = b.DisplayName == null ? "" : b.DisplayName;
            bd["clickAction"] = b.ClickAction.ToString();
            bd["scrollAction"] = b.ScrollAction.ToString();
            bd["dragAction"] = b.DragAction.ToString();
            bd["doubleClickAction"] = b.DoubleClickAction.ToString();
            bd["tripleClickAction"] = b.TripleClickAction.ToString();
            bd["holdAction"] = b.HoldAction.ToString();
            bd["clickShortcutVk"] = ClampInt(b.ClickShortcutVk, 0, 255);
            bd["clickShortcutMods"] = b.ClickShortcutMods & KeyModAllMask;
            bd["doubleClickShortcutVk"] = ClampInt(b.DoubleClickShortcutVk, 0, 255);
            bd["doubleClickShortcutMods"] = b.DoubleClickShortcutMods & KeyModAllMask;
            bd["holdShortcutVk"] = ClampInt(b.HoldShortcutVk, 0, 255);
            bd["holdShortcutMods"] = b.HoldShortcutMods & KeyModAllMask;
            bd["requiredKeyMods"] = b.RequiredKeyMods & KeyModAllMask;
            return bd;
        }

        private static ButtonRemap JsonDictToButtonRemap(Dictionary<string, object> bd)
        {
            if (bd == null)
            {
                return null;
            }
            int buttonId = JsonGetMinInt(bd, "buttonId", 0, ButtonRight);
            if (buttonId < ButtonRight)
            {
                return null;
            }
            ButtonRemap b = new ButtonRemap();
            b.ButtonId = buttonId;
            b.Cid = (ushort)JsonGetClampedInt(bd, "cid", 0, 0, 0xFFFF);
            b.DisplayName = CleanButtonDisplayName(Escape(JsonGetString(bd, "displayName", "")), b.Cid, b.ButtonId);
            b.ClickAction = (RemapAction)JsonGetEnumInt(bd, "clickAction", (int)RemapAction.None, typeof(RemapAction), 0, MaxRemapAction);
            b.ScrollAction = (RemapAction)JsonGetEnumInt(bd, "scrollAction", (int)RemapAction.None, typeof(RemapAction), 0, MaxRemapAction);
            b.DragAction = (RemapAction)JsonGetEnumInt(bd, "dragAction", (int)RemapAction.None, typeof(RemapAction), 0, MaxRemapAction);
            b.DoubleClickAction = (RemapAction)JsonGetEnumInt(bd, "doubleClickAction", (int)RemapAction.None, typeof(RemapAction), 0, MaxRemapAction);
            b.TripleClickAction = (RemapAction)JsonGetEnumInt(bd, "tripleClickAction", (int)RemapAction.None, typeof(RemapAction), 0, MaxRemapAction);
            b.HoldAction = (RemapAction)JsonGetEnumInt(bd, "holdAction", (int)RemapAction.None, typeof(RemapAction), 0, MaxRemapAction);
            b.ClickShortcutVk = JsonGetClampedInt(bd, "clickShortcutVk", 0, 0, 255);
            b.ClickShortcutMods = JsonGetModMask(bd, "clickShortcutMods", 0);
            b.DoubleClickShortcutVk = JsonGetClampedInt(bd, "doubleClickShortcutVk", 0, 0, 255);
            b.DoubleClickShortcutMods = JsonGetModMask(bd, "doubleClickShortcutMods", 0);
            b.HoldShortcutVk = JsonGetClampedInt(bd, "holdShortcutVk", 0, 0, 255);
            b.HoldShortcutMods = JsonGetModMask(bd, "holdShortcutMods", 0);
            b.RequiredKeyMods = JsonGetModMask(bd, "requiredKeyMods", 0);
            return b;
        }

        private static Dictionary<string, object> ToCaseInsensitiveDict(Dictionary<string, object> src)
        {
            Dictionary<string, object> dst = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (src != null)
            {
                foreach (KeyValuePair<string, object> kv in src)
                {
                    if (kv.Key != null)
                    {
                        dst[kv.Key] = kv.Value;
                    }
                }
            }
            return dst;
        }

        private static bool HasAnyRecognizedConfigKey(Dictionary<string, object> d)
        {
            if (d == null || d.Count == 0)
            {
                return false;
            }
            string[] knownKeys = new string[]
            {
                "format", "schemaVersion", "enabled", "defaultScrollMode", "ptpBackend", "invertScroll",
                "speedScale", "fastScrollBoost", "inertiaStrength", "shiftWheelHorizontal",
                "smoothness", "speed", "preciseScroll", "trackpadSimulation", "momentumArrest",
                "fastScrollEnabled", "ctrlWheelZoom", "altWheelPrecise", "darkMode",
                "invertDrag", "disablePointerAccel", "enableScroll", "enableButtons",
                "lockPointerDuringDrag", "swiftScrollEnabled", "modHorizontalMask",
                "modZoomMask", "modPreciseMask", "modSwiftMask", "rightClickDragEnabled",
                "clickHoldMs", "doubleClickWindowMs", "modTapEnabled", "modTapButtonId",
                "modTapThresholdMs", "modTapLeftClickAction", "modTapRightClickAction",
                "activeProfileName", "appRules", "buttons"
            };
            for (int i = 0; i < knownKeys.Length; i++)
            {
                if (d.ContainsKey(knownKeys[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private static object[] CoerceToObjectArray(object raw)
        {
            object[] arr = raw as object[];
            if (arr != null)
            {
                return arr;
            }
            IList list = raw as IList;
            if (list == null)
            {
                return null;
            }
            object[] tmp = new object[list.Count];
            list.CopyTo(tmp, 0);
            return tmp;
        }

        private static bool JsonGetBool(Dictionary<string, object> d, string key, bool fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            object v = d[key];
            if (v is bool)
            {
                return (bool)v;
            }
            string s = v as string;
            if (s != null)
            {
                return ParseBool(s, fallback);
            }
            try
            {
                return Convert.ToBoolean(v, CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static double JsonGetDouble(Dictionary<string, object> d, string key, double fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            try
            {
                double val = Convert.ToDouble(d[key], CultureInfo.InvariantCulture);
                if (double.IsNaN(val) || double.IsInfinity(val))
                {
                    return fallback;
                }
                return val;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static int JsonGetClampedInt(Dictionary<string, object> d, string key, int fallback, int min, int max)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            try
            {
                int val = Convert.ToInt32(d[key], CultureInfo.InvariantCulture);
                return ClampInt(val, min, max);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static int JsonGetMinInt(Dictionary<string, object> d, string key, int fallback, int min)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            try
            {
                int val = Convert.ToInt32(d[key], CultureInfo.InvariantCulture);
                return val >= min ? val : fallback;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static int JsonGetModMask(Dictionary<string, object> d, string key, int fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            try
            {
                int val = Convert.ToInt32(d[key], CultureInfo.InvariantCulture);
                if (val < 0)
                {
                    return fallback;
                }
                return val & KeyModAllMask;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static string JsonGetString(Dictionary<string, object> d, string key, string fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            return Convert.ToString(d[key], CultureInfo.InvariantCulture);
        }

        private static int JsonGetEnumInt(Dictionary<string, object> d, string key, int fallback, Type enumType, int min, int max)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            object raw = d[key];
            string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(s) && s.IndexOf(',') < 0)
            {
                try
                {
                    object parsed = Enum.Parse(enumType, s, true);
                    int ev = Convert.ToInt32(parsed, CultureInfo.InvariantCulture);
                    if (ev >= min && ev <= max)
                    {
                        return ev;
                    }
                }
                catch (Exception)
                {
                    // Fall through to integer parse below.
                }
            }
            try
            {
                int iv = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
                if (iv >= min && iv <= max)
                {
                    return iv;
                }
            }
            catch (Exception)
            {
            }
            return fallback;
        }

        private static string FormatJsonPretty(string compactJson)
        {
            if (string.IsNullOrEmpty(compactJson))
            {
                return "";
            }
            StringBuilder sb = new StringBuilder(compactJson.Length + 256);
            bool inString = false;
            bool escaped = false;
            int indent = 0;
            int len = compactJson.Length;

            for (int i = 0; i < len; i++)
            {
                char ch = compactJson[i];
                if (inString)
                {
                    sb.Append(ch);
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (ch == '\\')
                    {
                        escaped = true;
                    }
                    else if (ch == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (ch == '"')
                {
                    inString = true;
                    sb.Append(ch);
                }
                else if (ch == '{' || ch == '[')
                {
                    char closing = (ch == '{') ? '}' : ']';
                    int nextIdx = i + 1;
                    while (nextIdx < len && (compactJson[nextIdx] == ' ' || compactJson[nextIdx] == '\t'
                        || compactJson[nextIdx] == '\r' || compactJson[nextIdx] == '\n'))
                    {
                        nextIdx++;
                    }
                    if (nextIdx < len && compactJson[nextIdx] == closing)
                    {
                        sb.Append(ch);
                        sb.Append(closing);
                        i = nextIdx;
                    }
                    else
                    {
                        sb.Append(ch);
                        indent++;
                        sb.Append('\n');
                        AppendIndent(sb, indent);
                    }
                }
                else if (ch == '}' || ch == ']')
                {
                    if (indent > 0)
                    {
                        indent--;
                    }
                    sb.Append('\n');
                    AppendIndent(sb, indent);
                    sb.Append(ch);
                }
                else if (ch == ',')
                {
                    sb.Append(',');
                    sb.Append('\n');
                    AppendIndent(sb, indent);
                }
                else if (ch == ':')
                {
                    sb.Append(": ");
                }
                else if (ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n')
                {
                    // Skip unquoted whitespace.
                }
                else
                {
                    sb.Append(ch);
                }
            }
            return sb.ToString();
        }

        private static void AppendIndent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level; i++)
            {
                sb.Append("  ");
            }
        }

        // ---- Helpers ----

        private static string NormalizeProcess(string name)
        {
            string n = name.Trim();
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                n = n.Substring(0, n.Length - 4);
            }
            return n;
        }

        private static string BoolStr(bool b)
        {
            return b ? "true" : "false";
        }

        private static string DoubleStr(double d)
        {
            return d.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static bool ParseBool(string s, bool fallback)
        {
            if (s == null)
            {
                return fallback;
            }
            string t = s.Trim();
            if (string.Equals(t, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "yes", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "on", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (string.Equals(t, "false", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "0", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "no", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "off", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return fallback;
        }

        private static double ParseDouble(string s, double fallback)
        {
            double result;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                && !double.IsNaN(result) && !double.IsInfinity(result))
            {
                return result;
            }
            return fallback;
        }

        private static int ParseEnumInt(string s, int fallback, int min, int max)
        {
            int result;
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                if (result < min || result > max)
                {
                    return fallback;
                }
                return result;
            }
            return fallback;
        }

        private static int ParseClampedInt(string s, int fallback, int min, int max)
        {
            int result;
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return ClampInt(result, min, max);
            }
            return fallback;
        }

        private static int ParseModMask(string s, int fallback)
        {
            int result;
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out result) && result >= 0)
            {
                return result & KeyModAllMask;
            }
            return fallback;
        }

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min)
            {
                return min;
            }
            if (value > max)
            {
                return max;
            }
            return value;
        }

        private static double ClampDouble(double value, double min, double max)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return min;
            }
            if (value < min)
            {
                return min;
            }
            if (value > max)
            {
                return max;
            }
            return value;
        }

        private static string Escape(string s)
        {
            if (s == null)
            {
                return "";
            }
            // Keep values single-line; replace control chars that would corrupt the INI.
            return s.Replace("\r", "").Replace("\n", "");
        }

        private static string Unescape(string s)
        {
            if (s == null)
            {
                return "";
            }
            return s;
        }
    }
}
