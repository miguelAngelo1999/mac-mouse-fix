// HudOverlay.cs - Sleek, click-through, translucent macOS-style floating OSD
// HUD pill rendered with per-pixel alpha UpdateLayeredWindow (anti-aliased
// rounded pill + soft shadow + crisp GDI+ vector icons).
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet, pure 7-bit ASCII).

using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MmfWinBridge
{
    public enum HudKind
    {
        Volume = 0,
        VolumeMuted = 1,
        Brightness = 2,
        Zoom = 3,
        Desktop = 4,
        Info = 5,
        VolumeBrightness = 6,
        Rotate = 7,
        AudioDevice = 8,
        Profile = 9,
        GamingMode = 10
    }

    /// <summary>
    /// Thread-safe, non-activating, click-through floating pill HUD for Volume,
    /// Brightness, Smart Zoom, Virtual Desktop, and brief status notifications.
    /// Hosts its own hidden STA message-loop thread so ShowLevel never blocks
    /// WH_MOUSE_LL or queues redundant UI delegates.
    /// </summary>
    public sealed class HudOverlay : IDisposable
    {
        private const int BasePillWidth = 220;
        private const int BasePillHeight = 58;
        private const int MaxDynamicPillWidth = 360;
        private const int DualPillWidth = 272;
        private const int DualPillHeight = 92;
        private const int SubtitlePillWidth = 240;
        private const int SubtitlePillHeight = 68;
        private const int BaseShadowPad = 14;
        private const int BaseBottomMargin = 64;
        private const long HoldDurationMs = 1100;
        private const double FadeInMs = 80.0;
        private const double FadeOutMs = 240.0;
        private const int TickIntervalMs = 16;

        private const int WM_APP_SHOW = 0x8000 + 0x42;
        private const int WM_APP_HIDE = 0x8000 + 0x43;

        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_POPUP = unchecked((int)0x80000000);

        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;
        private const uint ULW_ALPHA = 0x00000002;

        private const int MONITOR_DEFAULTTONEAREST = 2;
        private const int MDT_EFFECTIVE_DPI = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct WIN_POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WIN_SIZE
        {
            public int CX;
            public int CY;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd,
            IntPtr hdcDst,
            ref WIN_POINT pptDst,
            ref WIN_SIZE psize,
            IntPtr hdcSrc,
            ref WIN_POINT pptSrc,
            uint crKey,
            ref BLENDFUNCTION pblend,
            uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private const int SW_HIDE = 0;

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(WIN_POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        private sealed class HudSnapshot
        {
            public HudKind Kind;
            public float Level01;
            public float SecondaryLevel01;
            public bool Muted;
            public string Label;
            public string Subtitle;
            public string ActiveAxis;
            public bool Highlighted;
            public bool DarkMode;
        }

        private readonly object _gate = new object();
        private readonly ManualResetEvent _ready = new ManualResetEvent(false);
        private HudSnapshot _pending;
        private int _postQueued;
        private IntPtr _hwnd;
        private Thread _uiThread;
        private HudForm _form;
        private volatile bool _darkMode = true;
        private volatile bool _disposed;

        public bool DarkMode
        {
            get { return _darkMode; }
            set { _darkMode = value; }
        }

        public HudOverlay()
        {
            _uiThread = new Thread(UiThreadMain);
            _uiThread.IsBackground = true;
            _uiThread.Name = "mmf-hud-overlay";
            _uiThread.SetApartmentState(ApartmentState.STA);
            _uiThread.Start();
            _ready.WaitOne(1500);
        }

        /// <summary>
        /// Displays or updates the floating pill HUD on the active monitor.
        /// Thread-safe and non-blocking (safe from WH_MOUSE_LL).
        /// </summary>
        public void ShowLevel(HudKind kind, float level01, string label, bool darkMode)
        {
            if (_disposed) return;

            HudSnapshot snap = new HudSnapshot();
            snap.Kind = kind;
            snap.Level01 = level01;
            snap.SecondaryLevel01 = -1.0f;
            snap.Label = label;
            snap.DarkMode = darkMode;
            EnqueueSnapshot(snap);
        }

        public void ShowVolume(double level01, bool muted)
        {
            ShowVolume(level01, muted, _darkMode);
        }

        public void ShowVolume(double level01, bool muted, bool darkMode)
        {
            float lv = (float)Clamp01Double(SanitizeFinite(level01, 0.0));
            string label = muted ? "Muted" : (((int)Math.Round(lv * 100.0f)).ToString() + "%");
            ShowLevel(muted ? HudKind.VolumeMuted : HudKind.Volume, lv, label, darkMode);
        }

        public void ShowBrightness(double level01)
        {
            ShowBrightness(level01, null, _darkMode);
        }

        public void ShowBrightness(double level01, string monitorName)
        {
            ShowBrightness(level01, monitorName, _darkMode);
        }

        public void ShowBrightness(double level01, string monitorName, bool darkMode)
        {
            if (_disposed) return;
            double v = SanitizeFinite(level01, 0.0);
            HudSnapshot snap = new HudSnapshot();
            snap.Kind = HudKind.Brightness;
            snap.SecondaryLevel01 = -1.0f;
            snap.Subtitle = string.IsNullOrEmpty(monitorName) ? "" : monitorName.Trim();
            snap.DarkMode = darkMode;
            if (v < -0.99)
            {
                snap.Level01 = -1.0f;
                snap.Label = "N/A";
            }
            else if (v < 0.0)
            {
                double dimScale = Clamp01Double(1.0 + v);
                snap.Level01 = (float)dimScale;
                snap.Label = "Dim " + ((int)Math.Round(dimScale * 100.0)).ToString() + "%";
                snap.Highlighted = true;
            }
            else
            {
                double cl = Clamp01Double(v);
                snap.Level01 = (float)cl;
                snap.Label = ((int)Math.Round(cl * 100.0)).ToString() + "%";
            }
            EnqueueSnapshot(snap);
        }

        public void ShowZoom(double zoomFactor)
        {
            ShowZoom(zoomFactor, _darkMode);
        }

        public void ShowZoom(double zoomFactor, bool darkMode)
        {
            double z = SanitizeFinite(zoomFactor, 1.0);
            if (z < 1.0) z = 1.0;
            if (z > 4.0) z = 4.0;
            float lv = (float)((z - 1.0) / 3.0);
            string label = z.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "\u00D7";
            ShowLevel(HudKind.Zoom, lv, label, darkMode);
        }

        public void ShowDesktop(string label)
        {
            ShowDesktop(label, _darkMode);
        }

        public void ShowDesktop(string label, bool darkMode)
        {
            ShowLevel(HudKind.Desktop, -1.0f, string.IsNullOrEmpty(label) ? "Desktop" : label, darkMode);
        }

        public void ShowInfo(string message)
        {
            ShowInfo(message, _darkMode);
        }

        public void ShowInfo(string message, bool darkMode)
        {
            ShowLevel(HudKind.Info, -1.0f, string.IsNullOrEmpty(message) ? "" : message, darkMode);
        }

        /// <summary>
        /// Displays a sleek dual-bar macOS-style Volume + Brightness HUD pill with
        /// the currently active axis highlighted and optional monitor friendly name.
        /// bright01 supports [0..1] hardware brightness, [-0.75..0) sub-zero dim
        /// (dim scale = 1.0 + bright01), or &lt;= -0.99 for unavailable.
        /// </summary>
        public void ShowVolumeBrightness(double vol01, double bright01, bool muted, string activeAxisLabel, string monitorName)
        {
            ShowVolumeBrightness(vol01, bright01, muted, activeAxisLabel, monitorName, _darkMode);
        }

        public void ShowVolumeBrightness(double vol01, double bright01, bool muted, string activeAxisLabel, string monitorName, bool darkMode)
        {
            if (_disposed) return;

            HudSnapshot snap = new HudSnapshot();
            snap.Kind = HudKind.VolumeBrightness;
            snap.Level01 = (float)Clamp01Double(SanitizeFinite(vol01, 0.0));
            snap.SecondaryLevel01 = (float)SanitizeFinite(bright01, -1.0);
            snap.Muted = muted;
            snap.ActiveAxis = string.IsNullOrEmpty(activeAxisLabel) ? "" : activeAxisLabel.Trim();
            snap.Subtitle = string.IsNullOrEmpty(monitorName) ? "" : monitorName.Trim();
            snap.Label = snap.ActiveAxis;
            snap.DarkMode = darkMode;
            EnqueueSnapshot(snap);
        }

        /// <summary>
        /// Displays a crisp rotation badge showing angleDeg and optional 90-degree snap highlight.
        /// </summary>
        public void ShowRotate(double angleDeg, bool snapped90)
        {
            ShowRotate(angleDeg, snapped90, _darkMode);
        }

        public void ShowRotate(double angleDeg, bool snapped90, bool darkMode)
        {
            if (_disposed) return;

            double ang = SanitizeFinite(angleDeg, 0.0);
            int rounded = (int)Math.Round(ang);
            string sign = rounded > 0 ? "+" : "";
            string label = snapped90
                ? (sign + rounded.ToString() + "\u00B0 SNAP")
                : (sign + rounded.ToString() + "\u00B0");

            HudSnapshot snap = new HudSnapshot();
            snap.Kind = HudKind.Rotate;
            snap.Level01 = -1.0f;
            snap.SecondaryLevel01 = -1.0f;
            snap.Label = label;
            snap.Highlighted = snapped90;
            snap.DarkMode = darkMode;
            EnqueueSnapshot(snap);
        }

        /// <summary>
        /// Displays the newly selected audio playback device name in an auto-sized HUD pill.
        /// </summary>
        public void ShowAudioDevice(string deviceName)
        {
            ShowAudioDevice(deviceName, _darkMode);
        }

        public void ShowAudioDevice(string deviceName, bool darkMode)
        {
            if (_disposed) return;

            HudSnapshot snap = new HudSnapshot();
            snap.Kind = HudKind.AudioDevice;
            snap.Level01 = -1.0f;
            snap.SecondaryLevel01 = -1.0f;
            snap.Label = string.IsNullOrEmpty(deviceName) ? "Audio Output" : deviceName.Trim();
            snap.DarkMode = darkMode;
            EnqueueSnapshot(snap);
        }

        /// <summary>
        /// Displays the active named profile badge.
        /// </summary>
        public void ShowProfile(string profileName)
        {
            ShowProfile(profileName, _darkMode);
        }

        public void ShowProfile(string profileName, bool darkMode)
        {
            if (_disposed) return;

            string p = string.IsNullOrEmpty(profileName) ? "Default" : profileName.Trim();
            HudSnapshot snap = new HudSnapshot();
            snap.Kind = HudKind.Profile;
            snap.Level01 = -1.0f;
            snap.SecondaryLevel01 = -1.0f;
            snap.Label = "Profile: " + p;
            snap.DarkMode = darkMode;
            EnqueueSnapshot(snap);
        }

        /// <summary>
        /// Displays Gaming Mode / Mac Mouse Fix pause state badge.
        /// </summary>
        public void ShowGamingMode(bool paused)
        {
            ShowGamingMode(paused, _darkMode);
        }

        public void ShowGamingMode(bool paused, bool darkMode)
        {
            if (_disposed) return;

            HudSnapshot snap = new HudSnapshot();
            snap.Kind = HudKind.GamingMode;
            snap.Level01 = -1.0f;
            snap.SecondaryLevel01 = -1.0f;
            snap.Label = paused ? "Gaming Mode: Paused" : "Mac Mouse Fix: Active";
            snap.Highlighted = paused;
            snap.DarkMode = darkMode;
            EnqueueSnapshot(snap);
        }

        private void EnqueueSnapshot(HudSnapshot snap)
        {
            lock (_gate)
            {
                _pending = snap;
            }

            IntPtr hwnd = _hwnd;
            if (hwnd != IntPtr.Zero && Interlocked.CompareExchange(ref _postQueued, 1, 0) == 0)
            {
                PostMessage(hwnd, WM_APP_SHOW, IntPtr.Zero, IntPtr.Zero);
            }
        }

        /// <summary>
        /// Immediately hides the HUD.
        /// </summary>
        public void Hide()
        {
            if (_disposed) return;
            IntPtr hwnd = _hwnd;
            if (hwnd != IntPtr.Zero)
            {
                PostMessage(hwnd, WM_APP_HIDE, IntPtr.Zero, IntPtr.Zero);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            HudForm form = _form;
            if (form != null && !form.IsDisposed && form.IsHandleCreated)
            {
                try
                {
                    form.BeginInvoke((Action)delegate { form.Close(); });
                }
                catch
                {
                }
            }

            Thread t = _uiThread;
            if (t != null && t.IsAlive && Thread.CurrentThread != t)
            {
                t.Join(400);
            }
            _ready.Dispose();
        }

        private void UiThreadMain()
        {
            try
            {
                _form = new HudForm(this);
                // Force window handle creation without activating or showing it yet.
                IntPtr h = _form.Handle;
                _hwnd = h;
                _ready.Set();
                Application.Run(_form);
            }
            catch
            {
                _ready.Set();
            }
            finally
            {
                _hwnd = IntPtr.Zero;
            }
        }

        private HudSnapshot TakePending()
        {
            Interlocked.Exchange(ref _postQueued, 0);
            lock (_gate)
            {
                HudSnapshot s = _pending;
                _pending = null;
                return s;
            }
        }

        private sealed class HudForm : Form
        {
            private readonly HudOverlay _owner;
            private readonly System.Windows.Forms.Timer _timer;
            private readonly Stopwatch _clock = Stopwatch.StartNew();

            private Bitmap _surface;
            private WIN_POINT _dstPos;
            private WIN_SIZE _winSize;

            private long _lastShowMs;
            private double _opacity;
            private bool _visibleState;
            private bool _fadingOut;
            private long _fadeStartMs;
            private double _fadeStartOpacity;

            public HudForm(HudOverlay owner)
            {
                _owner = owner;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                Width = 1;
                Height = 1;

                _timer = new System.Windows.Forms.Timer();
                _timer.Interval = TickIntervalMs;
                _timer.Tick += OnAnimTick;
            }

            protected override bool ShowWithoutActivation
            {
                get { return true; }
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.Style = WS_POPUP;
                    cp.ExStyle = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE;
                    return cp;
                }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_APP_SHOW)
                {
                    HudSnapshot snap = _owner.TakePending();
                    if (snap != null)
                    {
                        Present(snap);
                    }
                    return;
                }
                if (m.Msg == WM_APP_HIDE)
                {
                    HideImmediate();
                    return;
                }
                base.WndProc(ref m);
            }

            protected override void SetVisibleCore(bool value)
            {
                // Suppress initial Application.Run auto-show until the first Present().
                if (!_visibleState && value)
                {
                    base.SetVisibleCore(false);
                    return;
                }
                base.SetVisibleCore(value);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _timer.Stop();
                    _timer.Dispose();
                    if (_surface != null)
                    {
                        _surface.Dispose();
                        _surface = null;
                    }
                }
                base.Dispose(disposing);
            }

            private void Present(HudSnapshot snap)
            {
                Screen screen = Screen.FromPoint(Cursor.Position);
                float scale = GetMonitorScale(screen);

                int baseW = BasePillWidth;
                int baseH = BasePillHeight;

                if (snap.Kind == HudKind.VolumeBrightness)
                {
                    baseW = DualPillWidth;
                    baseH = DualPillHeight;
                }
                else if (snap.Kind == HudKind.Brightness && !string.IsNullOrEmpty(snap.Subtitle))
                {
                    baseW = SubtitlePillWidth;
                    baseH = SubtitlePillHeight;
                }
                else if (IsTextBadgeKind(snap))
                {
                    string lbl = snap.Label != null ? snap.Label : "";
                    int estW = EstimateTextPillBaseWidth(lbl);
                    if (estW > baseW) baseW = estW;
                    if (baseW > MaxDynamicPillWidth) baseW = MaxDynamicPillWidth;
                }

                int pillW = (int)Math.Round(baseW * scale);
                int pillH = (int)Math.Round(baseH * scale);
                int pad = (int)Math.Round(BaseShadowPad * scale);
                int winW = pillW + pad * 2;
                int winH = pillH + pad * 2;

                Rectangle wa = screen.WorkingArea;
                int dstX = wa.Left + (wa.Width - winW) / 2;
                int dstY = wa.Bottom - pillH - (int)Math.Round(BaseBottomMargin * scale) - pad;

                _dstPos.X = dstX;
                _dstPos.Y = dstY;
                _winSize.CX = winW;
                _winSize.CY = winH;

                if (_surface != null)
                {
                    _surface.Dispose();
                    _surface = null;
                }
                _surface = RenderPillBitmap(snap, winW, winH, pillW, pillH, pad, scale);

                long now = _clock.ElapsedMilliseconds;
                bool wasVisible = _visibleState;
                _lastShowMs = now;
                _fadingOut = false;

                if (!wasVisible)
                {
                    _visibleState = true;
                    _opacity = 0.01;
                    _fadeStartMs = now;
                    _fadeStartOpacity = 0.0;
                    SetWindowPos(Handle, HWND_TOPMOST, dstX, dstY, winW, winH, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                }
                else
                {
                    SetWindowPos(Handle, HWND_TOPMOST, dstX, dstY, winW, winH, SWP_NOACTIVATE);
                }

                PushLayeredFrame();

                if (!_timer.Enabled)
                {
                    _timer.Start();
                }
            }

            private void HideImmediate()
            {
                _timer.Stop();
                _visibleState = false;
                _fadingOut = false;
                _opacity = 0.0;
                if (IsHandleCreated)
                {
                    ShowWindow(Handle, SW_HIDE);
                }
            }

            private void OnAnimTick(object sender, EventArgs e)
            {
                if (!_visibleState)
                {
                    _timer.Stop();
                    return;
                }

                long now = _clock.ElapsedMilliseconds;
                if (!_fadingOut)
                {
                    if (_opacity < 1.0)
                    {
                        double t = (now - _fadeStartMs) / FadeInMs;
                        if (t >= 1.0) _opacity = 1.0;
                        else _opacity = 1.0 - (1.0 - t) * (1.0 - t);
                        PushLayeredFrame();
                        return;
                    }

                    if ((now - _lastShowMs) >= HoldDurationMs)
                    {
                        _fadingOut = true;
                        _fadeStartMs = now;
                        _fadeStartOpacity = _opacity;
                    }
                    return;
                }

                double ft = (now - _fadeStartMs) / FadeOutMs;
                if (ft >= 1.0)
                {
                    HideImmediate();
                    return;
                }
                _opacity = _fadeStartOpacity * (1.0 - ft * ft);
                PushLayeredFrame();
            }

            private void PushLayeredFrame()
            {
                if (_surface == null || !IsHandleCreated) return;

                byte alpha = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(_opacity * 255.0)));

                IntPtr screenDc = IntPtr.Zero;
                IntPtr memDc = IntPtr.Zero;
                IntPtr hBitmap = IntPtr.Zero;
                IntPtr oldBitmap = IntPtr.Zero;
                try
                {
                    screenDc = GetDC(IntPtr.Zero);
                    memDc = CreateCompatibleDC(screenDc);
                    hBitmap = _surface.GetHbitmap(Color.FromArgb(0));
                    oldBitmap = SelectObject(memDc, hBitmap);

                    WIN_POINT srcPos;
                    srcPos.X = 0;
                    srcPos.Y = 0;

                    BLENDFUNCTION blend = new BLENDFUNCTION();
                    blend.BlendOp = AC_SRC_OVER;
                    blend.BlendFlags = 0;
                    blend.SourceConstantAlpha = alpha;
                    blend.AlphaFormat = AC_SRC_ALPHA;

                    UpdateLayeredWindow(Handle, screenDc, ref _dstPos, ref _winSize, memDc, ref srcPos, 0, ref blend, ULW_ALPHA);
                }
                catch
                {
                }
                finally
                {
                    if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldBitmap);
                    if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                    if (memDc != IntPtr.Zero) DeleteDC(memDc);
                    if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
                }
            }

            private static float GetMonitorScale(Screen screen)
            {
                try
                {
                    WIN_POINT pt;
                    pt.X = screen.Bounds.Left + screen.Bounds.Width / 2;
                    pt.Y = screen.Bounds.Top + screen.Bounds.Height / 2;
                    IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
                    if (hMon != IntPtr.Zero)
                    {
                        uint dpiX, dpiY;
                        if (GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out dpiX, out dpiY) == 0 && dpiX >= 72)
                        {
                            return dpiX / 96.0f;
                        }
                    }
                }
                catch
                {
                }
                return 1.0f;
            }
        }

        private static Bitmap RenderPillBitmap(HudSnapshot snap, int winW, int winH, int pillW, int pillH, int pad, float scale)
        {
            Bitmap bmp = new Bitmap(winW, winH, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                RectangleF pill = new RectangleF(pad, pad, pillW, pillH);
                bool isDual = snap.Kind == HudKind.VolumeBrightness;
                float radius = isDual ? (22.0f * scale) : (pillH * 0.5f);

                bool dark = snap.DarkMode;

                // Soft multi-pass drop shadow.
                for (int i = 4; i >= 1; i--)
                {
                    float spread = i * 2.2f * scale;
                    float yOff = i * 1.1f * scale;
                    RectangleF sRect = new RectangleF(pill.X - spread * 0.5f, pill.Y - spread * 0.35f + yOff, pill.Width + spread, pill.Height + spread * 0.85f);
                    float sRadius = isDual ? (radius + spread * 0.45f) : ((pillH + spread) * 0.5f);
                    using (GraphicsPath sPath = RoundedRect(sRect, sRadius))
                    using (SolidBrush sBrush = new SolidBrush(Color.FromArgb(dark ? 18 : 12, 0, 0, 0)))
                    {
                        g.FillPath(sBrush, sPath);
                    }
                }

                Color bgTop = dark ? Color.FromArgb(228, 38, 38, 42) : Color.FromArgb(236, 250, 250, 252);
                Color bgBot = dark ? Color.FromArgb(228, 26, 26, 30) : Color.FromArgb(236, 238, 238, 242);
                Color borderCol = dark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0);
                Color fgCol = dark ? Color.FromArgb(245, 255, 255, 255) : Color.FromArgb(235, 24, 24, 28);
                Color trackCol = dark ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(38, 0, 0, 0);
                Color fillCol = GetAccentColor(snap.Kind, snap.Highlighted, dark);

                using (GraphicsPath pPath = RoundedRect(pill, radius))
                {
                    using (LinearGradientBrush bg = new LinearGradientBrush(pill, bgTop, bgBot, LinearGradientMode.Vertical))
                    {
                        g.FillPath(bg, pPath);
                    }
                    using (Pen borderPen = new Pen(borderCol, Math.Max(1.0f, 1.0f * scale)))
                    {
                        g.DrawPath(borderPen, pPath);
                    }
                }

                if (isDual)
                {
                    RenderDualVolumeBrightnessContent(g, snap, pill, dark, fgCol, trackCol, scale);
                    return bmp;
                }

                // Content layout.
                float innerPadX = 18.0f * scale;
                float iconSize = 22.0f * scale;
                bool hasSubtitle = snap.Kind == HudKind.Brightness && !string.IsNullOrEmpty(snap.Subtitle);
                float mainCenterY = hasSubtitle ? (pill.Top + pill.Height * 0.40f) : (pill.Top + pill.Height * 0.5f);
                float iconX = pill.Left + innerPadX;
                float iconY = mainCenterY - iconSize * 0.5f;

                bool barMode = snap.Level01 >= 0.0f && !IsTextBadgeKind(snap);

                string text = snap.Label;
                if (string.IsNullOrEmpty(text))
                {
                    if (snap.Kind == HudKind.VolumeMuted) text = "Muted";
                    else if (snap.Level01 >= 0.0f) text = ((int)Math.Round(Clamp01(snap.Level01) * 100.0f)).ToString() + "%";
                    else text = "";
                }

                using (Font font = new Font("Segoe UI", 9.5f * scale, FontStyle.Bold, GraphicsUnit.Point))
                using (SolidBrush fgBrush = new SolidBrush(fgCol))
                {
                    if (!barMode)
                    {
                        float gap = string.IsNullOrEmpty(text) ? 0.0f : 10.0f * scale;
                        float maxTextW = Math.Max(24.0f * scale, pill.Width - innerPadX * 2.0f - iconSize - gap);
                        SizeF ts = g.MeasureString(text, font);
                        float drawTextW = Math.Min(ts.Width + 6.0f * scale, maxTextW);
                        float totalW = iconSize + gap + drawTextW;
                        float startX = pill.Left + Math.Max(innerPadX, (pill.Width - totalW) * 0.5f);

                        DrawIcon(g, snap.Kind, snap.Level01, snap.Highlighted, new RectangleF(startX, iconY, iconSize, iconSize), fgCol, fillCol, scale);
                        if (!string.IsNullOrEmpty(text))
                        {
                            using (StringFormat sf = new StringFormat())
                            {
                                sf.LineAlignment = StringAlignment.Center;
                                sf.Alignment = StringAlignment.Near;
                                sf.FormatFlags = StringFormatFlags.NoWrap;
                                sf.Trimming = StringTrimming.EllipsisCharacter;
                                g.DrawString(text, font, fgBrush, new RectangleF(startX + iconSize + gap, pill.Top, drawTextW, pill.Height), sf);
                            }
                        }
                    }
                    else
                    {
                        DrawIcon(g, snap.Kind, snap.Level01, snap.Highlighted, new RectangleF(iconX, iconY, iconSize, iconSize), fgCol, fillCol, scale);

                        float textBoxW = (text.Length > 4 ? 62.0f : 44.0f) * scale;
                        float barLeft = iconX + iconSize + 12.0f * scale;
                        float barRight = pill.Right - innerPadX - textBoxW - 6.0f * scale;
                        float barW = Math.Max(20.0f * scale, barRight - barLeft);
                        float barH = 6.5f * scale;
                        float barY = mainCenterY - barH * 0.5f;

                        RectangleF trackRect = new RectangleF(barLeft, barY, barW, barH);
                        using (GraphicsPath tPath = RoundedRect(trackRect, barH * 0.5f))
                        using (SolidBrush tBrush = new SolidBrush(trackCol))
                        {
                            g.FillPath(tBrush, tPath);
                        }

                        float clamped = Clamp01(snap.Level01);
                        if (snap.Kind == HudKind.VolumeMuted) clamped = 0.0f;

                        if (clamped > 0.005f)
                        {
                            float fw = Math.Max(barH, barW * clamped);
                            if (fw > barW) fw = barW;
                            RectangleF fillRect = new RectangleF(barLeft, barY, fw, barH);
                            using (GraphicsPath fPath = RoundedRect(fillRect, barH * 0.5f))
                            using (SolidBrush fBrush = new SolidBrush(fillCol))
                            {
                                g.FillPath(fBrush, fPath);
                            }
                        }

                        float valRowH = hasSubtitle ? (pill.Height * 0.62f) : pill.Height;
                        float valRowY = hasSubtitle ? (mainCenterY - valRowH * 0.5f) : pill.Top;
                        using (StringFormat sfVal = new StringFormat())
                        {
                            sfVal.Alignment = StringAlignment.Far;
                            sfVal.LineAlignment = StringAlignment.Center;
                            sfVal.FormatFlags = StringFormatFlags.NoWrap;
                            g.DrawString(text, font, fgBrush, new RectangleF(barRight + 2.0f * scale, valRowY, textBoxW + 4.0f * scale, valRowH), sfVal);
                        }

                        if (hasSubtitle)
                        {
                            Color subCol = dark ? Color.FromArgb(165, 225, 225, 232) : Color.FromArgb(170, 52, 52, 60);
                            using (Font subFont = new Font("Segoe UI", 7.6f * scale, FontStyle.Regular, GraphicsUnit.Point))
                            using (SolidBrush subBrush = new SolidBrush(subCol))
                            using (StringFormat sfSub = new StringFormat())
                            {
                                sfSub.Alignment = StringAlignment.Center;
                                sfSub.LineAlignment = StringAlignment.Center;
                                sfSub.FormatFlags = StringFormatFlags.NoWrap;
                                sfSub.Trimming = StringTrimming.EllipsisCharacter;
                                RectangleF subRect = new RectangleF(pill.Left + innerPadX, pill.Bottom - 20.0f * scale, pill.Width - innerPadX * 2.0f, 15.0f * scale);
                                g.DrawString(snap.Subtitle, subFont, subBrush, subRect, sfSub);
                            }
                        }
                    }
                }
            }
            return bmp;
        }

        private static void RenderDualVolumeBrightnessContent(
            Graphics g,
            HudSnapshot snap,
            RectangleF pill,
            bool dark,
            Color fgCol,
            Color trackCol,
            float scale)
        {
            float padX = 16.0f * scale;
            string activeRaw = snap.ActiveAxis != null ? snap.ActiveAxis.Trim() : "";
            string activeLower = activeRaw.ToLowerInvariant();
            bool brightActive = activeLower.StartsWith("bri");
            bool volActive = !brightActive;

            // Top header: active axis indicator on left + monitor name on right.
            float headerY = pill.Top + 9.0f * scale;
            float headerH = 15.0f * scale;
            Color mutedHdrCol = dark ? Color.FromArgb(160, 215, 215, 224) : Color.FromArgb(165, 64, 64, 74);
            Color activeHdrCol = brightActive
                ? GetAccentColor(HudKind.Brightness, false, dark)
                : GetAccentColor(snap.Muted ? HudKind.VolumeMuted : HudKind.Volume, false, dark);

            using (Font hdrFont = new Font("Segoe UI", 7.6f * scale, FontStyle.Bold, GraphicsUnit.Point))
            using (Font monFont = new Font("Segoe UI", 7.5f * scale, FontStyle.Regular, GraphicsUnit.Point))
            using (SolidBrush actBrush = new SolidBrush(activeHdrCol))
            using (SolidBrush monBrush = new SolidBrush(mutedHdrCol))
            {
                string hdrLeft = !string.IsNullOrEmpty(activeRaw) ? activeRaw : (brightActive ? "Brightness" : "Volume");
                using (StringFormat sfL = new StringFormat())
                {
                    sfL.Alignment = StringAlignment.Near;
                    sfL.LineAlignment = StringAlignment.Center;
                    sfL.FormatFlags = StringFormatFlags.NoWrap;
                    g.DrawString(hdrLeft, hdrFont, actBrush, new RectangleF(pill.Left + padX, headerY, pill.Width * 0.48f, headerH), sfL);
                }

                if (!string.IsNullOrEmpty(snap.Subtitle))
                {
                    using (StringFormat sfR = new StringFormat())
                    {
                        sfR.Alignment = StringAlignment.Far;
                        sfR.LineAlignment = StringAlignment.Center;
                        sfR.FormatFlags = StringFormatFlags.NoWrap;
                        sfR.Trimming = StringTrimming.EllipsisCharacter;
                        g.DrawString(snap.Subtitle, monFont, monBrush, new RectangleF(pill.Left + pill.Width * 0.42f, headerY, pill.Width * 0.58f - padX, headerH), sfR);
                    }
                }
            }

            // Row 1: Volume
            float row1Y = pill.Top + 30.0f * scale;
            float rowH = 24.0f * scale;
            HudKind volKind = snap.Muted ? HudKind.VolumeMuted : HudKind.Volume;
            float volLv = Clamp01(snap.Level01);
            string volText = snap.Muted ? "Muted" : (((int)Math.Round(volLv * 100.0f)).ToString() + "%");
            DrawDualRow(g, volKind, volLv, false, volText, volActive,
                new RectangleF(pill.Left + padX, row1Y, pill.Width - padX * 2.0f, rowH),
                dark, fgCol, trackCol, scale);

            // Row 2: Brightness (supports hardware [0..1], sub-zero dim [-0.75..0), or N/A <= -0.99)
            float row2Y = pill.Top + 58.0f * scale;
            float briRaw = snap.SecondaryLevel01;
            float briBar;
            string briText;
            bool briDimmed = false;
            if (briRaw < -0.99f)
            {
                briBar = 0.0f;
                briText = "N/A";
            }
            else if (briRaw < 0.0f)
            {
                briBar = Clamp01(1.0f + briRaw);
                briText = "Dim " + ((int)Math.Round(briBar * 100.0f)).ToString() + "%";
                briDimmed = true;
            }
            else
            {
                briBar = Clamp01(briRaw);
                briText = ((int)Math.Round(briBar * 100.0f)).ToString() + "%";
            }
            DrawDualRow(g, HudKind.Brightness, briBar, briDimmed, briText, brightActive,
                new RectangleF(pill.Left + padX, row2Y, pill.Width - padX * 2.0f, rowH),
                dark, fgCol, trackCol, scale);
        }

        private static void DrawDualRow(
            Graphics g,
            HudKind kind,
            float level01,
            bool highlighted,
            string valueText,
            bool isActiveAxis,
            RectangleF rowRect,
            bool dark,
            Color fgCol,
            Color trackCol,
            float scale)
        {
            float alphaFactor = isActiveAxis ? 1.0f : 0.48f;
            Color rowFg = ScaleAlpha(fgCol, alphaFactor);
            Color rowAccent = ScaleAlpha(GetAccentColor(kind, highlighted, dark), alphaFactor);
            Color rowTrack = ScaleAlpha(trackCol, isActiveAxis ? 1.0f : 0.65f);

            float iconSize = 17.0f * scale;
            float iconY = rowRect.Top + (rowRect.Height - iconSize) * 0.5f;
            DrawIcon(g, kind, level01, highlighted, new RectangleF(rowRect.Left, iconY, iconSize, iconSize), rowFg, rowAccent, scale);

            float textW = 54.0f * scale;
            float barLeft = rowRect.Left + iconSize + 10.0f * scale;
            float barRight = rowRect.Right - textW - 6.0f * scale;
            float barW = Math.Max(24.0f * scale, barRight - barLeft);
            float barH = (isActiveAxis ? 6.0f : 4.5f) * scale;
            float barY = rowRect.Top + (rowRect.Height - barH) * 0.5f;

            using (GraphicsPath tp = RoundedRect(new RectangleF(barLeft, barY, barW, barH), barH * 0.5f))
            using (SolidBrush tb = new SolidBrush(rowTrack))
            {
                g.FillPath(tb, tp);
            }

            float clamped = (kind == HudKind.VolumeMuted) ? 0.0f : Clamp01(level01);
            if (clamped > 0.005f)
            {
                float fw = Math.Max(barH, barW * clamped);
                if (fw > barW) fw = barW;
                using (GraphicsPath fp = RoundedRect(new RectangleF(barLeft, barY, fw, barH), barH * 0.5f))
                using (SolidBrush fb = new SolidBrush(rowAccent))
                {
                    g.FillPath(fb, fp);
                }
            }

            using (Font valFont = new Font("Segoe UI", 8.5f * scale, isActiveAxis ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point))
            using (SolidBrush vb = new SolidBrush(rowFg))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Far;
                sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(valueText, valFont, vb, new RectangleF(barRight + 2.0f * scale, rowRect.Top, textW + 4.0f * scale, rowRect.Height), sf);
            }
        }

        private static bool IsTextBadgeKind(HudSnapshot snap)
        {
            if (snap == null) return true;
            if (snap.Kind == HudKind.Info
                || snap.Kind == HudKind.Rotate
                || snap.Kind == HudKind.AudioDevice
                || snap.Kind == HudKind.Profile
                || snap.Kind == HudKind.GamingMode)
            {
                return true;
            }
            if (snap.Kind == HudKind.Desktop && snap.Level01 < 0.0f) return true;
            return snap.Level01 < 0.0f;
        }

        private static int EstimateTextPillBaseWidth(string text)
        {
            if (string.IsNullOrEmpty(text)) return BasePillWidth;
            int est = 76 + text.Length * 8;
            if (est < BasePillWidth) est = BasePillWidth;
            if (est > MaxDynamicPillWidth) est = MaxDynamicPillWidth;
            return est;
        }

        private static Color ScaleAlpha(Color c, float factor)
        {
            int a = (int)Math.Round(c.A * factor);
            if (a < 0) a = 0;
            else if (a > 255) a = 255;
            return Color.FromArgb(a, c.R, c.G, c.B);
        }

        private static Color GetAccentColor(HudKind kind, bool highlighted, bool dark)
        {
            if (kind == HudKind.Brightness)
            {
                if (highlighted) return dark ? Color.FromArgb(255, 212, 162, 76) : Color.FromArgb(255, 188, 128, 28);
                return dark ? Color.FromArgb(255, 255, 214, 92) : Color.FromArgb(255, 232, 168, 22);
            }
            if (kind == HudKind.Zoom) return dark ? Color.FromArgb(255, 96, 178, 255) : Color.FromArgb(255, 16, 118, 232);
            if (kind == HudKind.VolumeMuted) return dark ? Color.FromArgb(220, 255, 112, 102) : Color.FromArgb(230, 214, 62, 54);
            if (kind == HudKind.Desktop) return dark ? Color.FromArgb(255, 148, 200, 255) : Color.FromArgb(255, 28, 120, 228);
            if (kind == HudKind.Rotate)
            {
                if (highlighted) return dark ? Color.FromArgb(255, 255, 206, 84) : Color.FromArgb(255, 218, 144, 14);
                return dark ? Color.FromArgb(255, 132, 214, 255) : Color.FromArgb(255, 22, 132, 224);
            }
            if (kind == HudKind.AudioDevice) return dark ? Color.FromArgb(255, 136, 224, 192) : Color.FromArgb(255, 20, 152, 112);
            if (kind == HudKind.Profile) return dark ? Color.FromArgb(255, 182, 156, 255) : Color.FromArgb(255, 108, 72, 214);
            if (kind == HudKind.GamingMode)
            {
                if (highlighted) return dark ? Color.FromArgb(255, 255, 126, 108) : Color.FromArgb(255, 214, 66, 52);
                return dark ? Color.FromArgb(255, 104, 224, 144) : Color.FromArgb(255, 26, 162, 82);
            }
            return dark ? Color.FromArgb(250, 255, 255, 255) : Color.FromArgb(245, 36, 36, 40);
        }

        private static void DrawIcon(Graphics g, HudKind kind, float level01, bool highlighted, RectangleF box, Color fg, Color accent, float scale)
        {
            float cx = box.X + box.Width * 0.5f;
            float cy = box.Y + box.Height * 0.5f;
            float stroke = Math.Max(1.4f, 1.7f * scale);

            if (kind == HudKind.Volume || kind == HudKind.VolumeMuted)
            {
                PointF[] body = new PointF[]
                {
                    new PointF(box.X + box.Width * 0.08f, cy - box.Height * 0.16f),
                    new PointF(box.X + box.Width * 0.28f, cy - box.Height * 0.16f),
                    new PointF(box.X + box.Width * 0.50f, cy - box.Height * 0.36f),
                    new PointF(box.X + box.Width * 0.50f, cy + box.Height * 0.36f),
                    new PointF(box.X + box.Width * 0.28f, cy + box.Height * 0.16f),
                    new PointF(box.X + box.Width * 0.08f, cy + box.Height * 0.16f)
                };
                using (SolidBrush sb = new SolidBrush(fg))
                {
                    g.FillPolygon(sb, body);
                }

                if (kind == HudKind.VolumeMuted)
                {
                    using (Pen xp = new Pen(accent, stroke))
                    {
                        xp.StartCap = LineCap.Round;
                        xp.EndCap = LineCap.Round;
                        float x1 = box.X + box.Width * 0.64f;
                        float x2 = box.X + box.Width * 0.90f;
                        float y1 = cy - box.Height * 0.16f;
                        float y2 = cy + box.Height * 0.16f;
                        g.DrawLine(xp, x1, y1, x2, y2);
                        g.DrawLine(xp, x2, y1, x1, y2);
                    }
                }
                else
                {
                    using (Pen wp = new Pen(fg, Math.Max(1.2f, 1.45f * scale)))
                    {
                        wp.StartCap = LineCap.Round;
                        wp.EndCap = LineCap.Round;
                        float lv = Clamp01(level01);
                        if (lv > 0.02f)
                        {
                            float r1 = box.Width * 0.20f;
                            g.DrawArc(wp, box.X + box.Width * 0.44f - r1 * 0.5f, cy - r1, r1 * 1.45f, r1 * 2.0f, -45, 90);
                        }
                        if (lv > 0.50f)
                        {
                            float r2 = box.Width * 0.34f;
                            g.DrawArc(wp, box.X + box.Width * 0.44f - r2 * 0.5f, cy - r2, r2 * 1.45f, r2 * 2.0f, -48, 96);
                        }
                    }
                }
                return;
            }

            if (kind == HudKind.Brightness)
            {
                float r = box.Width * 0.21f;
                using (SolidBrush sb = new SolidBrush(accent))
                {
                    g.FillEllipse(sb, cx - r, cy - r, r * 2.0f, r * 2.0f);
                }
                using (Pen rp = new Pen(accent, Math.Max(1.3f, 1.55f * scale)))
                {
                    rp.StartCap = LineCap.Round;
                    rp.EndCap = LineCap.Round;
                    float inner = box.Width * 0.33f;
                    float outer = box.Width * 0.46f;
                    for (int i = 0; i < 8; i++)
                    {
                        double ang = i * (Math.PI / 4.0);
                        float dx = (float)Math.Cos(ang);
                        float dy = (float)Math.Sin(ang);
                        g.DrawLine(rp, cx + dx * inner, cy + dy * inner, cx + dx * outer, cy + dy * outer);
                    }
                }
                return;
            }

            if (kind == HudKind.Zoom)
            {
                float lr = box.Width * 0.28f;
                float lcx = cx - box.Width * 0.08f;
                float lcy = cy - box.Height * 0.08f;
                using (Pen lp = new Pen(fg, stroke))
                {
                    lp.StartCap = LineCap.Round;
                    lp.EndCap = LineCap.Round;
                    g.DrawEllipse(lp, lcx - lr, lcy - lr, lr * 2.0f, lr * 2.0f);
                    g.DrawLine(lp, lcx + lr * 0.72f, lcy + lr * 0.72f, box.Right - box.Width * 0.12f, box.Bottom - box.Height * 0.12f);
                }
                using (Pen pp = new Pen(accent, Math.Max(1.2f, 1.4f * scale)))
                {
                    pp.StartCap = LineCap.Round;
                    pp.EndCap = LineCap.Round;
                    float pr = lr * 0.45f;
                    g.DrawLine(pp, lcx - pr, lcy, lcx + pr, lcy);
                    g.DrawLine(pp, lcx, lcy - pr, lcx, lcy + pr);
                }
                return;
            }

            if (kind == HudKind.Desktop)
            {
                float rw = box.Width * 0.58f;
                float rh = box.Height * 0.46f;
                RectangleF r1 = new RectangleF(box.X + box.Width * 0.08f, box.Y + box.Height * 0.16f, rw, rh);
                RectangleF r2 = new RectangleF(box.X + box.Width * 0.34f, box.Y + box.Height * 0.38f, rw, rh);
                using (GraphicsPath p1 = RoundedRect(r1, 2.5f * scale))
                using (Pen dp1 = new Pen(Color.FromArgb(150, fg), Math.Max(1.2f, 1.35f * scale)))
                {
                    g.DrawPath(dp1, p1);
                }
                using (GraphicsPath p2 = RoundedRect(r2, 2.5f * scale))
                using (SolidBrush fill2 = new SolidBrush(accent))
                {
                    g.FillPath(fill2, p2);
                }
                return;
            }

            if (kind == HudKind.Rotate)
            {
                float rr = box.Width * 0.34f;
                using (Pen rp = new Pen(accent, stroke))
                {
                    rp.StartCap = LineCap.Round;
                    rp.EndCap = LineCap.Round;
                    g.DrawArc(rp, cx - rr, cy - rr, rr * 2.0f, rr * 2.0f, -60, 285);
                    float ax = cx + rr * 0.52f;
                    float ay = cy - rr * 0.85f;
                    float tip = box.Width * 0.16f;
                    g.DrawLine(rp, ax, ay, ax - tip * 1.05f, ay - tip * 0.15f);
                    g.DrawLine(rp, ax, ay, ax + tip * 0.25f, ay - tip * 1.05f);
                }
                return;
            }

            if (kind == HudKind.AudioDevice)
            {
                float hr = box.Width * 0.34f;
                using (Pen hp = new Pen(accent, stroke))
                {
                    hp.StartCap = LineCap.Round;
                    hp.EndCap = LineCap.Round;
                    g.DrawArc(hp, cx - hr, cy - hr * 0.92f, hr * 2.0f, hr * 1.9f, 180, 180);
                }
                float cupW = box.Width * 0.18f;
                float cupH = box.Height * 0.32f;
                RectangleF leftCup = new RectangleF(cx - hr - cupW * 0.35f, cy + box.Height * 0.02f, cupW, cupH);
                RectangleF rightCup = new RectangleF(cx + hr - cupW * 0.65f, cy + box.Height * 0.02f, cupW, cupH);
                using (GraphicsPath lp = RoundedRect(leftCup, 2.0f * scale))
                using (GraphicsPath rp = RoundedRect(rightCup, 2.0f * scale))
                using (SolidBrush cb = new SolidBrush(fg))
                {
                    g.FillPath(cb, lp);
                    g.FillPath(cb, rp);
                }
                return;
            }

            if (kind == HudKind.Profile)
            {
                PointF[] topDiamond = new PointF[]
                {
                    new PointF(cx, box.Y + box.Height * 0.12f),
                    new PointF(box.Right - box.Width * 0.12f, cy - box.Height * 0.08f),
                    new PointF(cx, cy + box.Height * 0.12f),
                    new PointF(box.X + box.Width * 0.12f, cy - box.Height * 0.08f)
                };
                using (SolidBrush pb = new SolidBrush(accent))
                {
                    g.FillPolygon(pb, topDiamond);
                }
                using (Pen pp = new Pen(fg, Math.Max(1.2f, 1.45f * scale)))
                {
                    pp.StartCap = LineCap.Round;
                    pp.EndCap = LineCap.Round;
                    pp.LineJoin = LineJoin.Round;
                    PointF[] midLine = new PointF[]
                    {
                        new PointF(box.X + box.Width * 0.16f, cy + box.Height * 0.14f),
                        new PointF(cx, cy + box.Height * 0.32f),
                        new PointF(box.Right - box.Width * 0.16f, cy + box.Height * 0.14f)
                    };
                    g.DrawLines(pp, midLine);
                }
                return;
            }

            if (kind == HudKind.GamingMode)
            {
                float gr = box.Width * 0.39f;
                using (Pen gp = new Pen(accent, stroke))
                {
                    g.DrawEllipse(gp, cx - gr, cy - gr, gr * 2.0f, gr * 2.0f);
                }
                if (highlighted)
                {
                    // Paused (two vertical bars)
                    float bw = box.Width * 0.12f;
                    float bh = box.Height * 0.34f;
                    using (SolidBrush pb = new SolidBrush(accent))
                    {
                        g.FillRectangle(pb, cx - bw * 1.45f, cy - bh * 0.5f, bw, bh);
                        g.FillRectangle(pb, cx + bw * 0.45f, cy - bh * 0.5f, bw, bh);
                    }
                }
                else
                {
                    // Active (play triangle)
                    PointF[] tri = new PointF[]
                    {
                        new PointF(cx - box.Width * 0.12f, cy - box.Height * 0.18f),
                        new PointF(cx + box.Width * 0.22f, cy),
                        new PointF(cx - box.Width * 0.12f, cy + box.Height * 0.18f)
                    };
                    using (SolidBrush ab = new SolidBrush(accent))
                    {
                        g.FillPolygon(ab, tri);
                    }
                }
                return;
            }

            // Default: HudKind.Info
            float ir = box.Width * 0.40f;
            using (Pen ip = new Pen(fg, Math.Max(1.3f, 1.5f * scale)))
            {
                ip.StartCap = LineCap.Round;
                ip.EndCap = LineCap.Round;
                g.DrawEllipse(ip, cx - ir, cy - ir, ir * 2.0f, ir * 2.0f);
                g.DrawLine(ip, cx, cy - box.Height * 0.04f, cx, cy + box.Height * 0.22f);
            }
            using (SolidBrush dot = new SolidBrush(fg))
            {
                float dr = Math.Max(1.2f, 1.4f * scale);
                g.FillEllipse(dot, cx - dr, cy - box.Height * 0.22f - dr, dr * 2.0f, dr * 2.0f);
            }
        }

        private static GraphicsPath RoundedRect(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2.0f;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;
            if (d <= 0.1f)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static float Clamp01(float v)
        {
            if (v < 0.0f) return 0.0f;
            if (v > 1.0f) return 1.0f;
            return v;
        }

        private static double Clamp01Double(double v)
        {
            if (v < 0.0) return 0.0;
            if (v > 1.0) return 1.0;
            return v;
        }

        private static double SanitizeFinite(double v, double fallback)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return fallback;
            return v;
        }
    }
}
