using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MmfWinBridge
{
    /// <summary>
    /// Non-blocking executor for Mac Mouse Fix-style Button Click, Button + Scroll,
    /// and Button + Drag remaps on Windows. Key sequences are synthesized with
    /// SendInput off the WH_MOUSE_LL thread (via the thread pool) so the low-level
    /// mouse hook callback stays fast and never hits LowLevelHooksTimeout.
    ///
    /// The RemapAction enum is defined in MmfConfig.cs (owned by another file).
    /// This file assumes the member names listed in its implementation brief:
    /// None, DefaultPassThrough, TaskView, ShowDesktop, DesktopLeft, DesktopRight,
    /// BrowserBack, BrowserForward, TabPrev, TabNext, Volume, SnapLeft, SnapRight,
    /// PlayPause, Copy, Paste, PinchZoom, HorizontalScroll, SmoothPanScroll.
    /// </summary>
    public sealed class RemapEngine
    {
        // --- Virtual-key codes (winuser.h) ---
        private const ushort VK_LWIN = 0x5B;
        private const ushort VK_RWIN = 0x5C;
        private const ushort VK_CONTROL = 0x11;
        private const ushort VK_MENU = 0x12;   // Alt
        private const ushort VK_SHIFT = 0x10;
        private const ushort VK_ESCAPE = 0x1B;
        private const ushort VK_SPACE = 0x20;
        private const ushort VK_LEFT = 0x25;
        private const ushort VK_UP = 0x26;
        private const ushort VK_RIGHT = 0x27;
        private const ushort VK_DOWN = 0x28;
        private const ushort VK_TAB = 0x09;
        private const ushort VK_A = 0x41;
        private const ushort VK_C = 0x43;
        private const ushort VK_D = 0x44;
        private const ushort VK_N = 0x4E;
        private const ushort VK_R = 0x52;
        private const ushort VK_S = 0x53;
        private const ushort VK_V = 0x56;
        private const ushort VK_VOLUME_MUTE = 0xAD;
        private const ushort VK_VOLUME_DOWN = 0xAE;
        private const ushort VK_VOLUME_UP = 0xAF;
        private const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
        private const ushort VK_MEDIA_PREV_TRACK = 0xB1;
        private const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;

        // --- SendInput constants (winuser.h) ---
        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;

        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;

        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;

        // Signature stamped into dwExtraInfo on our own synthetic wheel events so a
        // cooperating hook can recognize and ignore them. 'MMFW' little-endian.
        // NOTE: the current WH_MOUSE_LL hook in MmfWinBridge.cs already discards all
        // injected events via LLMHF_INJECTED, so it ignores this wheel regardless;
        // the tag is set for forward-compatibility if the hook later inspects it.
        private const ulong MMF_EXTRA_INFO = 0x4D4D4657UL;

        // --- Private input structs with exact x64 layout ---

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        // On x64 MOUSEINPUT (24 bytes) is the largest member, so the union sizes to
        // it. INPUT is then 4 (type) + 4 (x64 union padding) + 24 = 32 bytes, which
        // is what SendInput expects for cbSize.
        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        private readonly Action<string> _logger;

        // Shared SendInput serialization lock used by both RemapEngine and
        // Win32Input (AppSwitcher / ArrowKeys / ReEmitNativeButton) so no two
        // threads can ever interleave modifier down/up events (P0-5).
        public static readonly object SharedSendLock = new object();
        private readonly object _sendLock = SharedSendLock;

        // --- Scroll-chord coalescing / throttle state ---
        // A high-resolution wheel (e.g. Logitech MX) emits ~80 WM_MOUSEWHEEL
        // events per second with small sub-notch deltas (raw = -3, -9, -15...).
        // Firing a chord on every event turns one physical scroll into dozens of
        // Volume / TabNext / Ctrl+Wheel actions per second. We accumulate raw
        // delta per chord and only emit ONE discrete step per full 120-unit
        // notch, and additionally gate each action behind a per-action minimum
        // cooldown so even a notch-per-event device can never rapid-fire.
        private const int WheelNotch = 120;
        private readonly object _accumLock = new object();
        private RemapAction _accumAction = RemapAction.None;
        private int _accumSign;          // sign of the accumulated direction
        private int _accumUnits;         // |accumulated raw units| toward next notch
        private long _lastFireTicks;     // Environment.TickCount of last emitted step

        // --- Stage 2 live controllers (optional; attached by Program.Main) ---
        private volatile IPtpTransport _ptp;
        private volatile PtpGestureSession _gestures;
        private ExposeOverlay _expose;
        private AudioController _audio;
        private AudioDeviceSwitcher _audioSwitcher;
        private BrightnessController _brightness;
        private SmartZoomController _smartZoom;
        private HudOverlay _hud;
        private Action _beforePtpGesture;
        private Action _stopScroll;
        private Action _toggleMmf;
        private Action<bool> _onExposeOpened;
        private Func<bool> _darkModeProvider;

        // Coalesced continuous volume adjustment (keeps WH_MOUSE_LL non-blocking).
        private readonly object _volLock = new object();
        private float _pendingVolDelta;
        private int _volWorkerQueued;

        // Coalesced dual Volume/Brightness combo adjustment (keeps WH_MOUSE_LL and
        // 120 Hz flywheel completely free of blocking Core Audio COM calls).
        private readonly object _comboLock = new object();
        private float _pendingComboVolDelta;
        private float _pendingComboBriDelta;
        private string _pendingComboAxis = "";
        private int _pendingComboX;
        private int _pendingComboY;
        private int _comboWorkerQueued;

        // Scroll-chord rotation HUD angle accumulator (resets on chord release).
        private double _scrollRotateHudDeg;

        [StructLayout(LayoutKind.Sequential)]
        private struct WIN_POINT
        {
            public int x;
            public int y;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out WIN_POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x00000080L;
        private const int DWMWA_CLOAKED = 14;
        private const int SW_RESTORE = 9;

        public RemapEngine(Action<string> logger)
        {
            _logger = logger;
        }

        public void AttachControllers(
            IPtpTransport ptp,
            PtpGestureSession gestures,
            ExposeOverlay expose,
            AudioController audio,
            BrightnessController brightness,
            SmartZoomController smartZoom,
            HudOverlay hud,
            Action beforePtpGesture,
            Func<bool> darkModeProvider)
        {
            _ptp = ptp;
            _gestures = gestures;
            _expose = expose;
            _audio = audio;
            _brightness = brightness;
            _smartZoom = smartZoom;
            _hud = hud;
            _beforePtpGesture = beforePtpGesture;
            _darkModeProvider = darkModeProvider;
        }

        public void SetTransport(IPtpTransport transport)
        {
            _ptp = transport;
        }

        public void SetGestureSession(PtpGestureSession gestures)
        {
            _gestures = gestures;
        }

        public void SetStopScrollCallback(Action stopScroll)
        {
            _stopScroll = stopScroll;
        }

        public void SetAudioDeviceSwitcher(AudioDeviceSwitcher switcher)
        {
            _audioSwitcher = switcher;
        }

        public void SetToggleMmfCallback(Action toggleMmf)
        {
            _toggleMmf = toggleMmf;
        }

        public void SetExposeOpenedCallback(Action<bool> onExposeOpened)
        {
            _onExposeOpened = onExposeOpened;
        }

        private void NotifyExposeOpened(bool appOnly)
        {
            Action<bool> fn = _onExposeOpened;
            if (fn != null)
            {
                try { fn(appOnly); }
                catch (Exception) { }
            }
        }

        private void InvokeToggleMmf()
        {
            Action fn = _toggleMmf;
            if (fn != null)
            {
                try { fn(); }
                catch (Exception ex) { Log("ToggleMmf callback failed: " + ex.Message); }
            }
        }

        private void InvokeStopScroll()
        {
            Action fn = _stopScroll;
            if (fn != null)
            {
                try { fn(); }
                catch (Exception) { }
            }
        }

        private bool GetDarkMode()
        {
            Func<bool> fn = _darkModeProvider;
            if (fn != null)
            {
                try { return fn(); }
                catch (Exception) { }
            }
            return true;
        }

        private void NotifyBeforePtpGesture()
        {
            Action fn = _beforePtpGesture;
            if (fn != null)
            {
                try { fn(); }
                catch (Exception) { }
            }
        }

        private static void ReadCursor(out int x, out int y)
        {
            WIN_POINT pt;
            if (GetCursorPos(out pt))
            {
                x = pt.x;
                y = pt.y;
            }
            else
            {
                x = 0;
                y = 0;
            }
        }

        private bool CanUsePtpGestures()
        {
            IPtpTransport ptp = _ptp;
            return ptp != null && ptp.IsConnected && _gestures != null;
        }

        /// <summary>
        /// Coalesces continuous volume adjustments onto a thread-pool worker so
        /// WH_MOUSE_LL never blocks on Core Audio COM calls.
        /// </summary>
        public void AdjustVolumeContinuous(float delta)
        {
            if (Math.Abs(delta) < 0.0001f)
            {
                return;
            }
            lock (_volLock)
            {
                _pendingVolDelta += delta;
            }
            if (Interlocked.CompareExchange(ref _volWorkerQueued, 1, 0) == 0)
            {
                ThreadPool.QueueUserWorkItem(delegate(object state)
                {
                    try
                    {
                        DrainVolumeQueue();
                    }
                    catch (Exception ex)
                    {
                        Log("AdjustVolumeContinuous failed: " + ex.Message);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _volWorkerQueued, 0);
                        bool more;
                        lock (_volLock) { more = Math.Abs(_pendingVolDelta) >= 0.0001f; }
                        if (more && Interlocked.CompareExchange(ref _volWorkerQueued, 1, 0) == 0)
                        {
                            ThreadPool.QueueUserWorkItem(delegate(object s2)
                            {
                                try { DrainVolumeQueue(); }
                                catch (Exception ex2) { Log("AdjustVolumeContinuous retry failed: " + ex2.Message); }
                                finally { Interlocked.Exchange(ref _volWorkerQueued, 0); }
                            });
                        }
                    }
                });
            }
        }

        private void DrainVolumeQueue()
        {
            while (true)
            {
                float delta;
                lock (_volLock)
                {
                    delta = _pendingVolDelta;
                    _pendingVolDelta = 0.0f;
                }
                if (Math.Abs(delta) < 0.0001f)
                {
                    break;
                }

                if (_audio != null && _audio.HasAudioDevice)
                {
                    float level = _audio.AdjustVolume(delta);
                    bool muted = _audio.IsMuted();
                    if (_hud != null)
                    {
                        _hud.ShowVolume(level, muted, GetDarkMode());
                    }
                }
                else
                {
                    TapKey(delta >= 0.0f ? VK_VOLUME_UP : VK_VOLUME_DOWN);
                }
            }
        }

        /// <summary>
        /// Non-blocking continuous brightness adjustment backed by BrightnessController's
        /// dedicated worker thread, paired with sub-zero dimming and monitor-name HUD feedback.
        /// </summary>
        public void AdjustBrightnessContinuous(int deltaPct, int cursorX, int cursorY)
        {
            if (deltaPct == 0)
            {
                return;
            }
            AdjustBrightnessFloatContinuous(deltaPct / 100.0f, cursorX, cursorY);
        }

        /// <summary>
        /// Continuous fractional brightness adjustment (for 120 Hz flywheel drags and
        /// scroll chords) supporting sub-zero gamma dimming and monitor-name HUD pill.
        /// </summary>
        public void AdjustBrightnessFloatContinuous(float delta, int cursorX, int cursorY)
        {
            if (Math.Abs(delta) < 0.00005f || _brightness == null)
            {
                return;
            }
            double hw01;
            double swScale;
            string monName;
            bool ok = _brightness.TryAdjustBrightness(delta, cursorX, cursorY, true, out hw01, out swScale, out monName);
            if (_hud != null)
            {
                if (!ok)
                {
                    _hud.ShowLevel(HudKind.Brightness, -1.0f, "Virtual Display", GetDarkMode());
                }
                else
                {
                    double hudLevel = ToHudBrightnessLevel(hw01, swScale);
                    _hud.ShowBrightness(hudLevel, monName, GetDarkMode());
                }
            }
        }

        /// <summary>
        /// Coalesces dual-axis Volume + Brightness combo drag updates onto a single
        /// thread-pool worker so WH_MOUSE_LL and the 120 Hz flywheel never block on
        /// Core Audio COM calls. Renders the dual-bar HudOverlay.ShowVolumeBrightness.
        /// </summary>
        public void AdjustVolumeBrightnessCombo(float volDelta, float brightDelta, string activeAxisLabel, int cursorX, int cursorY)
        {
            if (Math.Abs(volDelta) < 0.00005f && Math.Abs(brightDelta) < 0.00005f)
            {
                return;
            }
            lock (_comboLock)
            {
                _pendingComboVolDelta += volDelta;
                _pendingComboBriDelta += brightDelta;
                if (!string.IsNullOrEmpty(activeAxisLabel))
                {
                    _pendingComboAxis = activeAxisLabel;
                }
                _pendingComboX = cursorX;
                _pendingComboY = cursorY;
            }
            if (Interlocked.CompareExchange(ref _comboWorkerQueued, 1, 0) == 0)
            {
                ThreadPool.QueueUserWorkItem(delegate(object state)
                {
                    try
                    {
                        DrainComboQueue();
                    }
                    catch (Exception ex)
                    {
                        Log("AdjustVolumeBrightnessCombo failed: " + ex.Message);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _comboWorkerQueued, 0);
                        bool more;
                        lock (_comboLock)
                        {
                            more = Math.Abs(_pendingComboVolDelta) >= 0.00005f
                                || Math.Abs(_pendingComboBriDelta) >= 0.00005f;
                        }
                        if (more && Interlocked.CompareExchange(ref _comboWorkerQueued, 1, 0) == 0)
                        {
                            ThreadPool.QueueUserWorkItem(delegate(object s2)
                            {
                                try { DrainComboQueue(); }
                                catch (Exception ex2) { Log("AdjustVolumeBrightnessCombo retry failed: " + ex2.Message); }
                                finally { Interlocked.Exchange(ref _comboWorkerQueued, 0); }
                            });
                        }
                    }
                });
            }
        }

        private void DrainComboQueue()
        {
            while (true)
            {
                float vDelta;
                float bDelta;
                string axisLabel;
                int cx;
                int cy;
                lock (_comboLock)
                {
                    vDelta = _pendingComboVolDelta;
                    bDelta = _pendingComboBriDelta;
                    axisLabel = _pendingComboAxis;
                    cx = _pendingComboX;
                    cy = _pendingComboY;
                    _pendingComboVolDelta = 0.0f;
                    _pendingComboBriDelta = 0.0f;
                }
                if (Math.Abs(vDelta) < 0.00005f && Math.Abs(bDelta) < 0.00005f)
                {
                    break;
                }

                double vol01 = 0.0;
                bool muted = false;
                if (_audio != null && _audio.HasAudioDevice)
                {
                    if (Math.Abs(vDelta) >= 0.00005f)
                    {
                        vol01 = _audio.AdjustVolume(vDelta);
                    }
                    else
                    {
                        vol01 = _audio.GetVolume();
                    }
                    muted = _audio.IsMuted();
                }
                else if (Math.Abs(vDelta) >= 0.00005f)
                {
                    TapKey(vDelta >= 0.0f ? VK_VOLUME_UP : VK_VOLUME_DOWN);
                }

                double brightHud = -1.0;
                string monName = "";
                if (_brightness != null)
                {
                    double hw01;
                    double swScale;
                    if (_brightness.TryAdjustBrightness(bDelta, cx, cy, true, out hw01, out swScale, out monName))
                    {
                        brightHud = ToHudBrightnessLevel(hw01, swScale);
                    }
                    else
                    {
                        monName = _brightness.GetMonitorName(cx, cy);
                    }
                }

                if (_hud != null)
                {
                    _hud.ShowVolumeBrightness(vol01, brightHud, muted, axisLabel, monName, GetDarkMode());
                }
            }
        }

        private static double ToHudBrightnessLevel(double hw01, double swScale)
        {
            if (hw01 <= 0.0001 && swScale < 0.999)
            {
                double sub = swScale - 1.0;
                if (sub < -0.75) sub = -0.75;
                return sub;
            }
            if (hw01 > 0.0)
            {
                return hw01 > 1.0 ? 1.0 : hw01;
            }
            return swScale > 1.0 ? 1.0 : swScale;
        }

        /// <summary>
        /// Synthesizes a Middle-Button down or up transition off-hook (for CAD / 3D /
        /// browser MiddleButtonDrag) stamped with MMF_EXTRA_INFO so WH_MOUSE_LL ignores it.
        /// </summary>
        public void ExecuteMiddleButtonDragTransition(bool isDown)
        {
            uint flag = isDown ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    INPUT[] inp = new INPUT[1];
                    inp[0].type = INPUT_MOUSE;
                    inp[0].u.mi.dwFlags = flag;
                    inp[0].u.mi.dwExtraInfo = new UIntPtr(MMF_EXTRA_INFO);
                    lock (_sendLock)
                    {
                        SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
                    }
                }
                catch (Exception ex)
                {
                    Log("ExecuteMiddleButtonDragTransition failed: " + ex.Message);
                }
            });
        }

        /// <summary>
        /// Triggers Windows Notification Center (Win+N), Quick Settings (Win+A), or
        /// Escape dismissal off-hook for NotificationCenter click / edge-drag.
        /// </summary>
        public void ExecuteNotificationCenter(bool quickSettings, bool dismiss)
        {
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    if (dismiss)
                    {
                        TapKey(VK_ESCAPE);
                    }
                    else if (quickSettings)
                    {
                        SendChord(new ushort[] { VK_LWIN, VK_A });
                    }
                    else
                    {
                        SendChord(new ushort[] { VK_LWIN, VK_N });
                    }
                }
                catch (Exception ex)
                {
                    Log("ExecuteNotificationCenter failed: " + ex.Message);
                }
            });
        }

        /// <summary>
        /// Executes a user-recorded keyboard shortcut (Win32 VK + modifier bitmask)
        /// off-hook with atomic press/reverse-release ordering so no modifier sticks.
        /// </summary>
        public void ExecuteCustomShortcut(int vk, int mods)
        {
            if (vk <= 0 && (mods & MmfConfig.KeyModAllMask) == 0)
            {
                return;
            }
            int capVk = vk;
            int capMods = mods;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    SendCustomShortcut(capVk, capMods);
                }
                catch (Exception ex)
                {
                    Log("ExecuteCustomShortcut failed: " + ex.Message);
                }
            });
        }

        public void ExecuteRotate90Fallback(bool clockwise)
        {
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    if (clockwise)
                    {
                        SendChord(new ushort[] { VK_CONTROL, VK_R });
                    }
                    else
                    {
                        SendChord(new ushort[] { VK_CONTROL, VK_SHIFT, VK_R });
                    }
                }
                catch (Exception ex)
                {
                    Log("ExecuteRotate90Fallback failed: " + ex.Message);
                }
            });
        }

        private void ShowZoomHud(float targetZoom)
        {
            if (_hud == null)
            {
                return;
            }
            float level01 = (targetZoom - 1.0f) / 3.0f;
            if (level01 < 0.0f) level01 = 0.0f;
            else if (level01 > 1.0f) level01 = 1.0f;
            string label = string.Format("{0:F1}\u00D7", targetZoom);
            _hud.ShowLevel(HudKind.Zoom, level01, label, GetDarkMode());
        }

        // Minimum milliseconds between two emitted steps of the same scroll chord.
        // Discrete "navigational" chords that must never rapid-fire get a long
        // cooldown; Volume is allowed to repeat fairly quickly; PinchZoom (a
        // Ctrl+Wheel zoom step) is the most continuous so it gets the shortest.
        private static int CooldownMsFor(RemapAction action)
        {
            switch (action)
            {
                case RemapAction.PinchZoom:
                case RemapAction.SmartZoom:
                case RemapAction.Rotate:
                    return 16;
                case RemapAction.Brightness:
                    return 25;
                case RemapAction.Volume:
                    return 40;
                case RemapAction.ArrowKeysVertical:
                    return 45;
                case RemapAction.WindowCycle:
                    return 150;
                case RemapAction.AudioDeviceSwitch:
                    return 300;
                case RemapAction.DesktopAndStart:
                case RemapAction.NotificationCenter:
                case RemapAction.ToggleMmf:
                case RemapAction.StartMenu:
                case RemapAction.WindowsSearch:
                case RemapAction.QuickLookPeek:
                    return 350;
                // One-shot-feeling actions: a long cooldown so a single scroll
                // gesture can fire them at most ~twice a second.
                case RemapAction.TaskView:
                case RemapAction.ShowDesktop:
                case RemapAction.PlayPause:
                case RemapAction.Copy:
                case RemapAction.Paste:
                case RemapAction.SnapLeft:
                case RemapAction.SnapRight:
                case RemapAction.MissionControl:
                case RemapAction.AppExpose:
                case RemapAction.FourWayGestures:
                    return 450;
                // Remaining discrete key chords (desktop switch, tab, browser nav).
                default:
                    return 120;
            }
        }

        // Reset the scroll-chord accumulator. Called by the caller's state machine
        // on button release so a new hold starts clean, and internally on a
        // direction change or when the active chord action changes.
        public void ResetScrollChord()
        {
            lock (_accumLock)
            {
                _accumAction = RemapAction.None;
                _accumSign = 0;
                _accumUnits = 0;
                _scrollRotateHudDeg = 0.0;
                // Leave _lastFireTicks alone: the cooldown should still apply
                // across a quick release/re-press so a tap-scroll-tap can't
                // bypass the throttle.
            }
        }

        private void Log(string msg)
        {
            if (_logger != null)
            {
                _logger(msg);
            }
        }

        // ------------------------------------------------------------------
        // Public API
        // ------------------------------------------------------------------

        /// <summary>
        /// Executes a discrete click action. Any action that synthesizes keys is
        /// dispatched to a thread-pool item so the caller (which may be the
        /// WH_MOUSE_LL hook thread) never blocks inside SendInput.
        /// </summary>
        public void ExecuteClick(RemapAction action)
        {
            ExecuteClick(action, 0, 0);
        }

        public void ExecuteClick(RemapAction action, int shortcutVk, int shortcutMods)
        {
            switch (action)
            {
                case RemapAction.None:
                case RemapAction.DefaultPassThrough:
                    return;
                case RemapAction.KeyboardShortcut:
                    ExecuteCustomShortcut(shortcutVk, shortcutMods);
                    return;
                case RemapAction.ToggleMmf:
                    ThreadPool.QueueUserWorkItem(delegate(object state)
                    {
                        InvokeToggleMmf();
                    });
                    return;
                default:
                    break;
            }

            RemapAction captured = action;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    RunDiscreteAction(captured, 0);
                }
                catch (Exception ex)
                {
                    Log("ExecuteClick failed for " + captured.ToString() + ": " + ex.Message);
                }
            });
        }

        /// <summary>
        /// Executes a scroll chord action. directionSign is derived from rawDelta's
        /// sign (+1 scroll up/forward, -1 scroll down/back). Returns true if the
        /// action was handled here as a discrete/key/zoom/volume action; false if
        /// the caller should route the delta as a smooth pan / horizontal scroll
        /// through the PTP path.
        /// </summary>
        public bool ExecuteScrollChord(RemapAction action, int rawDelta)
        {
            switch (action)
            {
                case RemapAction.None:
                case RemapAction.DefaultPassThrough:
                    return false;

                // Caller owns smooth/continuous routing through PTP/SmoothWheel.
                case RemapAction.HorizontalScroll:
                case RemapAction.SmoothPanScroll:
                case RemapAction.SwiftScroll:
                case RemapAction.PreciseScrollChord:
                    return false;

                // Hook-owned continuous chords; safely acknowledge if routed here.
                case RemapAction.WindowMove:
                case RemapAction.WindowResize:
                case RemapAction.AppSwitcher:
                case RemapAction.VolumeBrightness:
                case RemapAction.BrightnessVolume:
                case RemapAction.VolumeHorizontal:
                case RemapAction.BrightnessHorizontal:
                case RemapAction.RotateZoom:
                case RemapAction.MiddleButtonDrag:
                    return true;

                case RemapAction.StopScroll:
                    InvokeStopScroll();
                    return true;

                default:
                    break;
            }

            // Coalesce sub-notch events into whole 120-unit notches and throttle
            // each emitted step behind the action's cooldown. This runs on the
            // WH_MOUSE_LL hook thread; it only touches small integer state under
            // a short lock and dispatches the actual SendInput work to the thread
            // pool, so the hook stays fast.
            if (rawDelta == 0)
            {
                // A genuine zero-delta wheel event carries no direction; swallow
                // it (the chord owns this wheel) without firing anything.
                return true;
            }

            // Continuous 1:1 scroll-chord actions bypass the 120-unit notch coalescer
            // so high-resolution mice feel genuinely analog.
            // New P0-2 fix: PtpGestureSession now owns RequestPreempt internally
            // after validation succeeds, so callers never pre-leak _preemptRequested.
            if (action == RemapAction.PinchZoom && CanUsePtpGestures())
            {
                _gestures.StepPinch(rawDelta * 12.0);
                return true;
            }
            if (action == RemapAction.Rotate)
            {
                bool shiftHeld = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
                if (!shiftHeld && CanUsePtpGestures())
                {
                    double deg = rawDelta / 8.0;
                    _gestures.StepRotate(deg);
                    double totalDeg;
                    lock (_accumLock)
                    {
                        _scrollRotateHudDeg += deg;
                        totalDeg = _scrollRotateHudDeg;
                    }
                    if (_hud != null)
                    {
                        _hud.ShowRotate(totalDeg, false, GetDarkMode());
                    }
                    return true;
                }
                // Shift-held 90-degree snap or non-PTP fallback coalesces per notch below.
            }
            if (action == RemapAction.SmartZoom && _smartZoom != null)
            {
                int cx, cy;
                ReadCursor(out cx, out cy);
                float zoomDelta = (rawDelta / 120.0f) * 0.25f;
                float target = _smartZoom.AdjustZoom(zoomDelta, cx, cy);
                ShowZoomHud(target);
                return true;
            }

            int directionSign = rawDelta > 0 ? 1 : -1;
            bool fire = false;
            int fireSign = directionSign;

            lock (_accumLock)
            {
                // A change of chord action or scroll direction resets the
                // accumulator so a half-filled notch from the previous direction
                // can never combine with the new one into a spurious step.
                if (_accumAction != action || _accumSign != directionSign)
                {
                    _accumAction = action;
                    _accumSign = directionSign;
                    _accumUnits = 0;
                }

                _accumUnits += Math.Abs(rawDelta);
                if (_accumUnits >= WheelNotch)
                {
                    long now = (long)Environment.TickCount;
                    long since = now - _lastFireTicks;
                    // TickCount wraps roughly every 49 days; treat a negative or
                    // huge gap as "long enough" so a wrap never blocks firing.
                    if (_lastFireTicks == 0 || since < 0 || since >= CooldownMsFor(action))
                    {
                        fire = true;
                        fireSign = _accumSign;
                        _lastFireTicks = now;
                        // Consume exactly one notch; keep the remainder so a fast
                        // scroll still advances at one step per notch.
                        _accumUnits -= WheelNotch;
                    }
                    else
                    {
                        // Within cooldown: hold the accumulator at one full notch
                        // (don't let it grow unbounded) so the very next event
                        // after the cooldown fires promptly without over-firing.
                        _accumUnits = WheelNotch;
                    }
                }
            }

            if (!fire)
            {
                // Chord owns this wheel event; swallow it without acting.
                return true;
            }

            // Resolve direction-dependent actions from the FIRED notch's sign.
            int signedDelta = fireSign >= 0 ? WheelNotch : -WheelNotch;
            switch (action)
            {
                case RemapAction.Volume:
                {
                    AdjustVolumeContinuous(fireSign >= 0 ? 0.04f : -0.04f);
                    return true;
                }

                case RemapAction.Brightness:
                {
                    int cx, cy;
                    ReadCursor(out cx, out cy);
                    AdjustBrightnessContinuous(fireSign >= 0 ? 4 : -4, cx, cy);
                    return true;
                }

                case RemapAction.PinchZoom:
                {
                    if (CanUsePtpGestures())
                    {
                        _gestures.StepPinch(signedDelta * 12.0);
                        return true;
                    }
                    int delta = signedDelta;
                    ThreadPool.QueueUserWorkItem(delegate(object state)
                    {
                        try { SendCtrlWheel(delta); }
                        catch (Exception ex) { Log("PinchZoom chord failed: " + ex.Message); }
                    });
                    return true;
                }

                case RemapAction.VirtualDesktopSwipe:
                case RemapAction.DesktopLeft:
                case RemapAction.DesktopRight:
                {
                    RemapAction resolved = fireSign >= 0 ? RemapAction.DesktopRight : RemapAction.DesktopLeft;
                    DispatchDiscrete(resolved, signedDelta);
                    return true;
                }

                case RemapAction.FourWayGestures:
                {
                    RemapAction resolved = fireSign >= 0 ? RemapAction.DesktopRight : RemapAction.DesktopLeft;
                    DispatchDiscrete(resolved, signedDelta);
                    return true;
                }

                case RemapAction.BrowserBack:
                case RemapAction.BrowserForward:
                {
                    RemapAction resolved = fireSign >= 0 ? RemapAction.BrowserForward : RemapAction.BrowserBack;
                    DispatchDiscrete(resolved, signedDelta);
                    return true;
                }

                case RemapAction.TabPrev:
                case RemapAction.TabNext:
                {
                    RemapAction resolved = fireSign >= 0 ? RemapAction.TabNext : RemapAction.TabPrev;
                    DispatchDiscrete(resolved, signedDelta);
                    return true;
                }

                case RemapAction.ArrowKeys:
                {
                    DispatchDiscrete(RemapAction.ArrowKeys, signedDelta);
                    return true;
                }

                case RemapAction.ArrowKeysVertical:
                {
                    DispatchDiscrete(RemapAction.ArrowKeysVertical, signedDelta);
                    return true;
                }

                case RemapAction.Rotate:
                {
                    int dir = fireSign >= 0 ? 1 : -1;
                    if (CanUsePtpGestures())
                    {
                        _gestures.SnapRotate90(dir);
                    }
                    else
                    {
                        ExecuteRotate90Fallback(dir > 0);
                    }
                    if (_hud != null)
                    {
                        _hud.ShowRotate(dir * 90.0, true, GetDarkMode());
                    }
                    return true;
                }

                case RemapAction.AudioDeviceSwitch:
                {
                    DispatchDiscrete(RemapAction.AudioDeviceSwitch, signedDelta);
                    return true;
                }

                case RemapAction.WindowCycle:
                {
                    DispatchDiscrete(RemapAction.WindowCycle, signedDelta);
                    return true;
                }

                case RemapAction.DesktopAndStart:
                {
                    DispatchDiscrete(RemapAction.DesktopAndStart, signedDelta);
                    return true;
                }

                default:
                    // Any other discrete action fires once per throttled notch.
                    DispatchDiscrete(action, signedDelta);
                    return true;
            }
        }

        /// <summary>
        /// Executes a drag chord trigger. Called once when the drag threshold is
        /// crossed; for directional actions the dominant axis / sign of the total
        /// movement selects the direction.
        /// </summary>
        public void ExecuteDragTrigger(RemapAction action, int totalDx, int totalDy)
        {
            switch (action)
            {
                case RemapAction.None:
                case RemapAction.DefaultPassThrough:
                case RemapAction.HorizontalScroll:
                case RemapAction.SmoothPanScroll:
                case RemapAction.MissionControl:
                case RemapAction.AppExpose:
                case RemapAction.FourWayGestures:
                case RemapAction.VirtualDesktopSwipe:
                case RemapAction.Brightness:
                case RemapAction.Volume:
                case RemapAction.PinchZoom:
                case RemapAction.WindowMove:
                case RemapAction.WindowResize:
                case RemapAction.AppSwitcher:
                case RemapAction.VolumeBrightness:
                case RemapAction.BrightnessVolume:
                case RemapAction.VolumeHorizontal:
                case RemapAction.BrightnessHorizontal:
                case RemapAction.RotateZoom:
                case RemapAction.NotificationCenter:
                case RemapAction.MiddleButtonDrag:
                    return;

                case RemapAction.ArrowKeys:
                    DispatchDiscrete(RemapAction.ArrowKeys, totalDx >= 0 ? WheelNotch : -WheelNotch);
                    return;

                case RemapAction.ArrowKeysVertical:
                    DispatchDiscrete(RemapAction.ArrowKeysVertical, totalDy <= 0 ? WheelNotch : -WheelNotch);
                    return;

                case RemapAction.StopScroll:
                    InvokeStopScroll();
                    return;

                case RemapAction.DesktopLeft:
                case RemapAction.DesktopRight:
                {
                    RemapAction resolved = totalDx >= 0 ? RemapAction.DesktopRight : RemapAction.DesktopLeft;
                    DispatchDiscrete(resolved, 0);
                    return;
                }

                case RemapAction.BrowserBack:
                case RemapAction.BrowserForward:
                {
                    RemapAction resolved = totalDx >= 0 ? RemapAction.BrowserForward : RemapAction.BrowserBack;
                    DispatchDiscrete(resolved, 0);
                    return;
                }

                case RemapAction.SnapLeft:
                case RemapAction.SnapRight:
                {
                    RemapAction resolved = totalDx >= 0 ? RemapAction.SnapRight : RemapAction.SnapLeft;
                    DispatchDiscrete(resolved, 0);
                    return;
                }

                default:
                    DispatchDiscrete(action, 0);
                    return;
            }
        }

        private void DispatchDiscrete(RemapAction action, int rawDelta)
        {
            RemapAction captured = action;
            int capturedDelta = rawDelta;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    RunDiscreteAction(captured, capturedDelta);
                }
                catch (Exception ex)
                {
                    Log("DispatchDiscrete failed for " + captured.ToString() + ": " + ex.Message);
                }
            });
        }

        // ------------------------------------------------------------------
        // Action -> key sequence mapping (runs on a thread-pool thread)
        // ------------------------------------------------------------------

        private void RunDiscreteAction(RemapAction action, int rawDelta)
        {
            switch (action)
            {
                case RemapAction.TaskView:
                    SendChord(new ushort[] { VK_LWIN, VK_TAB });
                    break;
                case RemapAction.ShowDesktop:
                    SendChord(new ushort[] { VK_LWIN, VK_D });
                    break;
                case RemapAction.DesktopLeft:
                    if (CanUsePtpGestures())
                    {
                        _gestures.NudgeVirtualDesktop(-1);
                    }
                    else
                    {
                        SendChord(new ushort[] { VK_LWIN, VK_CONTROL, VK_LEFT });
                    }
                    break;
                case RemapAction.DesktopRight:
                    if (CanUsePtpGestures())
                    {
                        _gestures.NudgeVirtualDesktop(1);
                    }
                    else
                    {
                        SendChord(new ushort[] { VK_LWIN, VK_CONTROL, VK_RIGHT });
                    }
                    break;
                case RemapAction.VirtualDesktopSwipe:
                {
                    int dir = rawDelta >= 0 ? 1 : -1;
                    if (CanUsePtpGestures())
                    {
                        _gestures.NudgeVirtualDesktop(dir);
                    }
                    else
                    {
                        SendChord(new ushort[] { VK_LWIN, VK_CONTROL, dir >= 0 ? VK_RIGHT : VK_LEFT });
                    }
                    break;
                }
                case RemapAction.MissionControl:
                case RemapAction.FourWayGestures:
                    if (_expose != null)
                    {
                        bool opening = !_expose.IsOpen;
                        _expose.Toggle(false, GetDarkMode());
                        if (opening) NotifyExposeOpened(false);
                    }
                    break;
                case RemapAction.AppExpose:
                    if (_expose != null)
                    {
                        bool opening = !_expose.IsOpen;
                        _expose.Toggle(true, GetDarkMode());
                        if (opening) NotifyExposeOpened(true);
                    }
                    break;
                case RemapAction.SmartZoom:
                    if (_smartZoom != null)
                    {
                        int cx, cy;
                        ReadCursor(out cx, out cy);
                        float target = _smartZoom.ToggleSmartZoom(cx, cy);
                        ShowZoomHud(target);
                    }
                    break;
                case RemapAction.Brightness:
                {
                    int cx, cy;
                    ReadCursor(out cx, out cy);
                    AdjustBrightnessContinuous(rawDelta >= 0 ? 4 : -4, cx, cy);
                    break;
                }
                case RemapAction.BrowserBack:
                    SendChord(new ushort[] { VK_MENU, VK_LEFT });
                    break;
                case RemapAction.BrowserForward:
                    SendChord(new ushort[] { VK_MENU, VK_RIGHT });
                    break;
                case RemapAction.TabPrev:
                    SendChord(new ushort[] { VK_CONTROL, VK_SHIFT, VK_TAB });
                    break;
                case RemapAction.TabNext:
                    SendChord(new ushort[] { VK_CONTROL, VK_TAB });
                    break;
                case RemapAction.SnapLeft:
                    SendChord(new ushort[] { VK_LWIN, VK_LEFT });
                    break;
                case RemapAction.SnapRight:
                    SendChord(new ushort[] { VK_LWIN, VK_RIGHT });
                    break;
                case RemapAction.PlayPause:
                    TapKey(VK_MEDIA_PLAY_PAUSE);
                    break;
                case RemapAction.Copy:
                    SendChord(new ushort[] { VK_CONTROL, VK_C });
                    break;
                case RemapAction.Paste:
                    SendChord(new ushort[] { VK_CONTROL, VK_V });
                    break;
                case RemapAction.Volume:
                    AdjustVolumeContinuous(rawDelta >= 0 ? 0.04f : -0.04f);
                    break;
                case RemapAction.PinchZoom:
                    if (rawDelta == 0) break;
                    if (CanUsePtpGestures())
                    {
                        _gestures.StepPinch(rawDelta * 12.0);
                    }
                    else
                    {
                        SendCtrlWheel(rawDelta);
                    }
                    break;
                case RemapAction.ArrowKeys:
                    TapKey(rawDelta >= 0 ? VK_RIGHT : VK_LEFT);
                    break;
                case RemapAction.ArrowKeysVertical:
                    TapKey(rawDelta >= 0 ? VK_UP : VK_DOWN);
                    break;
                case RemapAction.StopScroll:
                    InvokeStopScroll();
                    break;
                case RemapAction.NotificationCenter:
                {
                    bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
                    SendChord(new ushort[] { VK_LWIN, shift ? VK_A : VK_N });
                    break;
                }
                case RemapAction.AudioDeviceSwitch:
                {
                    int dir = rawDelta < 0 ? -1 : 1;
                    string devName = (_audioSwitcher != null) ? _audioSwitcher.CycleDevice(dir) : "Audio Switcher unavailable";
                    if (_hud != null)
                    {
                        _hud.ShowAudioDevice(devName, GetDarkMode());
                    }
                    break;
                }
                case RemapAction.WindowCycle:
                {
                    int dir = rawDelta < 0 ? -1 : 1;
                    CycleForegroundAppWindows(dir);
                    break;
                }
                case RemapAction.DesktopAndStart:
                {
                    if (rawDelta >= 0)
                    {
                        TapKey(VK_LWIN);
                    }
                    else
                    {
                        SendChord(new ushort[] { VK_LWIN, VK_D });
                    }
                    break;
                }
                case RemapAction.ToggleMmf:
                    InvokeToggleMmf();
                    break;
                case RemapAction.PrimaryClick:
                    SendMouseClick(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, 1);
                    break;
                case RemapAction.SecondaryClick:
                    SendMouseClick(MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP, 1);
                    break;
                case RemapAction.MiddleClick:
                    SendMouseClick(MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP, 1);
                    break;
                case RemapAction.DoubleClickAction:
                    SendMouseClick(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, 2);
                    break;
                case RemapAction.VolumeMute:
                {
                    if (_audio != null && _audio.HasAudioDevice)
                    {
                        bool muted = _audio.ToggleMute();
                        float level = _audio.GetVolume();
                        if (_hud != null)
                        {
                            _hud.ShowVolume(level, muted, GetDarkMode());
                        }
                    }
                    else
                    {
                        TapKey(VK_VOLUME_MUTE);
                    }
                    break;
                }
                case RemapAction.VolumeUp:
                    AdjustVolumeContinuous(0.05f);
                    break;
                case RemapAction.VolumeDown:
                    AdjustVolumeContinuous(-0.05f);
                    break;
                case RemapAction.MediaPrev:
                    TapKey(VK_MEDIA_PREV_TRACK);
                    break;
                case RemapAction.MediaNext:
                    TapKey(VK_MEDIA_NEXT_TRACK);
                    break;
                case RemapAction.BrightnessUp:
                {
                    int cx, cy;
                    ReadCursor(out cx, out cy);
                    AdjustBrightnessContinuous(5, cx, cy);
                    break;
                }
                case RemapAction.BrightnessDown:
                {
                    int cx, cy;
                    ReadCursor(out cx, out cy);
                    AdjustBrightnessContinuous(-5, cx, cy);
                    break;
                }
                case RemapAction.QuickLookPeek:
                {
                    bool hasQuickLook = false;
                    try
                    {
                        Process[] ql = Process.GetProcessesByName("QuickLook");
                        hasQuickLook = ql != null && ql.Length > 0;
                        if (ql != null)
                        {
                            for (int qi = 0; qi < ql.Length; qi++)
                            {
                                try { ql[qi].Dispose(); } catch { }
                            }
                        }
                    }
                    catch (Exception)
                    {
                    }
                    if (hasQuickLook)
                    {
                        TapKey(VK_SPACE);
                    }
                    else
                    {
                        SendChord(new ushort[] { VK_CONTROL, VK_SPACE });
                    }
                    break;
                }
                case RemapAction.StartMenu:
                    TapKey(VK_LWIN);
                    break;
                case RemapAction.WindowsSearch:
                    SendChord(new ushort[] { VK_LWIN, VK_S });
                    break;
                case RemapAction.Rotate:
                {
                    int dir = rawDelta < 0 ? -1 : 1;
                    if (CanUsePtpGestures())
                    {
                        _gestures.SnapRotate90(dir);
                    }
                    else
                    {
                        ExecuteRotate90Fallback(dir > 0);
                    }
                    if (_hud != null)
                    {
                        _hud.ShowRotate(dir * 90.0, true, GetDarkMode());
                    }
                    break;
                }
                case RemapAction.WindowMove:
                case RemapAction.WindowResize:
                case RemapAction.AppSwitcher:
                case RemapAction.None:
                case RemapAction.DefaultPassThrough:
                case RemapAction.HorizontalScroll:
                case RemapAction.SmoothPanScroll:
                case RemapAction.VolumeBrightness:
                case RemapAction.BrightnessVolume:
                case RemapAction.VolumeHorizontal:
                case RemapAction.BrightnessHorizontal:
                case RemapAction.RotateZoom:
                case RemapAction.MiddleButtonDrag:
                case RemapAction.SwiftScroll:
                case RemapAction.PreciseScrollChord:
                case RemapAction.KeyboardShortcut:
                    break;
                default:
                    Log("RunDiscreteAction: unhandled action " + action.ToString());
                    break;
            }
        }

        private void SendCustomShortcut(int vk, int mods)
        {
            List<ushort> keys = new List<ushort>(5);
            int m = mods & MmfConfig.KeyModAllMask;
            if ((m & MmfConfig.KeyModCtrl) != 0) keys.Add(VK_CONTROL);
            if ((m & MmfConfig.KeyModAlt) != 0) keys.Add(VK_MENU);
            if ((m & MmfConfig.KeyModShift) != 0) keys.Add(VK_SHIFT);
            if ((m & MmfConfig.KeyModWin) != 0) keys.Add(VK_LWIN);

            if (vk > 0 && vk <= 0xFF)
            {
                ushort keyVk = (ushort)vk;
                bool dupMod = ((keyVk == VK_SHIFT || keyVk == 0xA0 || keyVk == 0xA1) && (m & MmfConfig.KeyModShift) != 0)
                    || ((keyVk == VK_CONTROL || keyVk == 0xA2 || keyVk == 0xA3) && (m & MmfConfig.KeyModCtrl) != 0)
                    || ((keyVk == VK_MENU || keyVk == 0xA4 || keyVk == 0xA5) && (m & MmfConfig.KeyModAlt) != 0)
                    || ((keyVk == VK_LWIN || keyVk == VK_RWIN) && (m & MmfConfig.KeyModWin) != 0);
                if (!dupMod)
                {
                    keys.Add(keyVk);
                }
            }

            if (keys.Count > 0)
            {
                SendChord(keys.ToArray());
            }
        }

        private void SendMouseClick(uint downFlag, uint upFlag, int count)
        {
            if (count < 1) count = 1;
            if (count > 3) count = 3;
            INPUT[] inputs = new INPUT[count * 2];
            UIntPtr tag = new UIntPtr(MMF_EXTRA_INFO);
            for (int i = 0; i < count; i++)
            {
                inputs[i * 2].type = INPUT_MOUSE;
                inputs[i * 2].u.mi.dwFlags = downFlag;
                inputs[i * 2].u.mi.dwExtraInfo = tag;

                inputs[i * 2 + 1].type = INPUT_MOUSE;
                inputs[i * 2 + 1].u.mi.dwFlags = upFlag;
                inputs[i * 2 + 1].u.mi.dwExtraInfo = tag;
            }
            lock (_sendLock)
            {
                SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
            }
        }

        private void CycleForegroundAppWindows(int direction)
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero)
            {
                SendChord(new ushort[] { VK_MENU, VK_ESCAPE });
                return;
            }

            uint fgPid;
            uint fgThread = GetWindowThreadProcessId(fg, out fgPid);
            if (fgPid == 0)
            {
                SendChord(new ushort[] { VK_MENU, VK_ESCAPE });
                return;
            }

            IntPtr shell = GetShellWindow();
            List<IntPtr> windows = new List<IntPtr>();
            EnumWindowsProc cb = delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (hWnd == shell) return true;
                if (!IsWindowVisible(hWnd)) return true;
                if (GetWindow(hWnd, GW_OWNER) != IntPtr.Zero) return true;
                if (GetWindowTextLength(hWnd) <= 0) return true;

                long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
                if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

                int cloaked = 0;
                if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                {
                    return true;
                }

                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid == fgPid)
                {
                    windows.Add(hWnd);
                }
                return true;
            };
            EnumWindows(cb, IntPtr.Zero);

            if (windows.Count < 2)
            {
                // Fallback when the foreground app has only one top-level window.
                SendChord(new ushort[] { VK_MENU, VK_ESCAPE });
                return;
            }

            // Deterministic ordering by HWND value so repeated scrolling cycles stably.
            windows.Sort(delegate(IntPtr a, IntPtr b)
            {
                return a.ToInt64().CompareTo(b.ToInt64());
            });

            int curIdx = windows.IndexOf(fg);
            if (curIdx < 0) curIdx = 0;
            int step = direction < 0 ? -1 : 1;
            int nextIdx = ((curIdx + step) % windows.Count + windows.Count) % windows.Count;
            IntPtr target = windows[nextIdx];

            if (IsIconic(target))
            {
                ShowWindow(target, SW_RESTORE);
            }

            uint thisThread = GetCurrentThreadId();
            bool attached = false;
            if (fgThread != 0 && fgThread != thisThread)
            {
                attached = AttachThreadInput(thisThread, fgThread, true);
            }
            try
            {
                SetForegroundWindow(target);
                BringWindowToTop(target);
            }
            finally
            {
                if (attached)
                {
                    AttachThreadInput(thisThread, fgThread, false);
                }
            }

            if (_hud != null)
            {
                StringBuilder sb = new StringBuilder(128);
                GetWindowText(target, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                if (title.Length > 42) title = title.Substring(0, 39) + "...";
                _hud.ShowInfo(string.IsNullOrEmpty(title) ? "Window Switched" : title, GetDarkMode());
            }
        }

        // ------------------------------------------------------------------
        // SendInput helpers
        // ------------------------------------------------------------------

        /// <summary>
        /// Presses the given keys in order, then releases them in reverse order,
        /// all in one SendInput array. Reverse-order release guarantees no modifier
        /// can stay stuck down even if the batch is interrupted mid-stream.
        /// </summary>
        private void SendChord(ushort[] keys)
        {
            if (keys == null || keys.Length == 0)
            {
                return;
            }

            int n = keys.Length;
            INPUT[] inputs = new INPUT[n * 2];

            // Key-down in order.
            for (int i = 0; i < n; i++)
            {
                inputs[i] = MakeKeyInput(keys[i], false);
            }
            // Key-up in reverse order.
            for (int i = 0; i < n; i++)
            {
                inputs[n + i] = MakeKeyInput(keys[n - 1 - i], true);
            }

            // Serialize the whole press+release so it can never interleave with
            // another chord's SendInput (which would strand a modifier down).
            lock (_sendLock)
            {
                uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
                if (sent != (uint)inputs.Length)
                {
                    Log("SendChord: SendInput sent " + sent.ToString() + " of " + inputs.Length.ToString() + " events, err=" + Marshal.GetLastWin32Error().ToString());
                }
            }
        }

        /// <summary>Presses and releases a single key.</summary>
        private void TapKey(ushort vk)
        {
            INPUT[] inputs = new INPUT[2];
            inputs[0] = MakeKeyInput(vk, false);
            inputs[1] = MakeKeyInput(vk, true);
            lock (_sendLock)
            {
                uint sent = SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
                if (sent != 2)
                {
                    Log("TapKey: SendInput sent " + sent.ToString() + " of 2 events, err=" + Marshal.GetLastWin32Error().ToString());
                }
            }
        }

        private static INPUT MakeKeyInput(ushort vk, bool keyUp)
        {
            INPUT inp = new INPUT();
            inp.type = INPUT_KEYBOARD;
            inp.u.ki.wVk = vk;
            inp.u.ki.wScan = 0;
            inp.u.ki.dwFlags = keyUp ? KEYEVENTF_KEYUP : 0;
            if (IsExtendedKey(vk))
            {
                inp.u.ki.dwFlags |= KEYEVENTF_EXTENDEDKEY;
            }
            inp.u.ki.time = 0;
            inp.u.ki.dwExtraInfo = UIntPtr.Zero;
            return inp;
        }

        // Arrow keys and some others must carry the extended-key flag so they are
        // reported with the right scan code (and so Win+Arrow snaps correctly).
        private static bool IsExtendedKey(ushort vk)
        {
            switch (vk)
            {
                case VK_LEFT:
                case VK_UP:
                case VK_RIGHT:
                case VK_DOWN:
                case VK_LWIN:
                case VK_RWIN:
                case 0x21: // PageUp
                case 0x22: // PageDown
                case 0x23: // End
                case 0x24: // Home
                case 0x2C: // PrintScreen
                case 0x2D: // Insert
                case 0x2E: // Delete
                case 0x6F: // Numpad Divide
                case 0xA3: // Right Ctrl
                case 0xA5: // Right Alt
                case VK_VOLUME_UP:
                case VK_VOLUME_DOWN:
                case VK_VOLUME_MUTE:
                case VK_MEDIA_NEXT_TRACK:
                case VK_MEDIA_PREV_TRACK:
                case VK_MEDIA_PLAY_PAUSE:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Synthesizes a Ctrl+Wheel zoom step. The wheel event is tagged in
        /// dwExtraInfo with MMF_EXTRA_INFO so a cooperating hook can ignore it.
        /// Ctrl is pressed around the wheel so the foreground app sees a zoom.
        /// </summary>
        private void SendCtrlWheel(int rawDelta)
        {
            if (rawDelta == 0)
            {
                return;
            }

            INPUT[] inputs = new INPUT[3];

            // Ctrl down.
            inputs[0] = MakeKeyInput(VK_CONTROL, false);

            // Tagged wheel.
            INPUT wheel = new INPUT();
            wheel.type = INPUT_MOUSE;
            wheel.u.mi.dx = 0;
            wheel.u.mi.dy = 0;
            wheel.u.mi.mouseData = unchecked((uint)rawDelta);
            wheel.u.mi.dwFlags = MOUSEEVENTF_WHEEL;
            wheel.u.mi.time = 0;
            wheel.u.mi.dwExtraInfo = new UIntPtr(MMF_EXTRA_INFO);
            inputs[1] = wheel;

            // Ctrl up.
            inputs[2] = MakeKeyInput(VK_CONTROL, true);

            lock (_sendLock)
            {
                uint sent = SendInput(3, inputs, Marshal.SizeOf(typeof(INPUT)));
                if (sent != 3)
                {
                    Log("SendCtrlWheel: SendInput sent " + sent.ToString() + " of 3 events, err=" + Marshal.GetLastWin32Error().ToString());
                }
            }
        }

        // ------------------------------------------------------------------
        // App picker helper
        // ------------------------------------------------------------------

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetShellWindow();

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        private const uint GW_OWNER = 4;

        /// <summary>
        /// Returns a sorted, unique list of process names (e.g. "chrome.exe") that
        /// own at least one visible, titled, top-level window. Intended for the
        /// Settings GUI's per-app picker.
        /// </summary>
        public static string[] GetRunningAppProcessNames()
        {
            Dictionary<uint, bool> pidsWithVisibleWindows = new Dictionary<uint, bool>();
            IntPtr shell = GetShellWindow();

            EnumWindowsProc cb = delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (hWnd == shell)
                {
                    return true;
                }
                if (!IsWindowVisible(hWnd))
                {
                    return true;
                }
                // Skip owned (tool/dialog) windows; keep only real top-level apps.
                if (GetWindow(hWnd, GW_OWNER) != IntPtr.Zero)
                {
                    return true;
                }
                if (GetWindowTextLength(hWnd) == 0)
                {
                    return true;
                }

                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid != 0 && !pidsWithVisibleWindows.ContainsKey(pid))
                {
                    pidsWithVisibleWindows.Add(pid, true);
                }
                return true;
            };

            EnumWindows(cb, IntPtr.Zero);

            Dictionary<string, bool> names = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (uint pid in pidsWithVisibleWindows.Keys)
            {
                try
                {
                    using (Process p = Process.GetProcessById((int)pid))
                    {
                        string name = p.ProcessName;
                        if (!string.IsNullOrEmpty(name))
                        {
                            string exeName = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
                            if (!names.ContainsKey(exeName))
                            {
                                names.Add(exeName, true);
                            }
                        }
                    }
                }
                catch (ArgumentException)
                {
                    // Process exited between enumeration and lookup; skip it.
                }
                catch (InvalidOperationException)
                {
                    // Process has no accessible name; skip it.
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // Elevated/protected process; skip it.
                }
            }

            List<string> result = new List<string>(names.Keys);
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result.ToArray();
        }
    }
}
