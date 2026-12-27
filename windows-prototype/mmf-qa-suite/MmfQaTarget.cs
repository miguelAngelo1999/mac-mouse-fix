// MmfQaTarget.cs -- Dedicated quantitative QA target application for MmfWinBridge E2E tests.
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet, /platform:x64).
//
// Provides:
//   - Embedded WebView2 10,000x10,000 scrollable + pinch-zoomable DirectManipulation surface
//     (with automatic fallback to a WinForms native 10,000x10,000 scrollable panel).
//   - Switchable Win32 Native mode (TextBox + scrollable Panel) with process-wide IMessageFilter
//     capturing WM_MOUSEWHEEL, WM_MOUSEHWHEEL, WM_MBUTTONDOWN/UP, WM_XBUTTONDOWN/UP,
//     VK_LEFT/VK_RIGHT, Alt+Left/Right, Ctrl+Tab/Ctrl+Shift+Tab, Ctrl+C/Ctrl+V.
//   - Zero-ACL loopback TcpListener HTTP control & JSON telemetry API on 127.0.0.1:<port>
//     (GET /state, /reset, /scrollto, /mode, /bounds, /focus, /quit).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MmfQaSuite
{
    public sealed class QaTargetMessageFilter : IMessageFilter
    {
        private readonly QaTargetForm _owner;

        public QaTargetMessageFilter(QaTargetForm owner)
        {
            _owner = owner;
        }

        public bool PreFilterMessage(ref Message m)
        {
            return _owner.ObserveMessage(ref m);
        }
    }

    public sealed class QaTargetForm : Form
    {
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;
        private const int WM_MOUSEHWHEEL = 0x020E;

        private const int VK_TAB = 0x09;
        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;
        private const int VK_LEFT = 0x25;
        private const int VK_UP = 0x26;
        private const int VK_RIGHT = 0x27;
        private const int VK_DOWN = 0x28;
        private const int VK_C = 0x43;
        private const int VK_K = 0x4B;
        private const int VK_V = 0x56;

        private const int MK_SHIFT = 0x0004;
        private const int MK_CONTROL = 0x0008;

        private const int SW_RESTORE = 9;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        private void ForceForegroundSelf()
        {
            IntPtr fg = GetForegroundWindow();
            uint fgPid;
            uint fgTid = (fg != IntPtr.Zero) ? GetWindowThreadProcessId(fg, out fgPid) : 0;
            uint myTid = GetCurrentThreadId();
            bool attached = false;
            if (fgTid != 0 && fgTid != myTid)
            {
                attached = AttachThreadInput(myTid, fgTid, true);
            }
            try
            {
                ShowWindow(Handle, SW_RESTORE);
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                BringWindowToTop(Handle);
                SetForegroundWindow(Handle);
                Activate();
            }
            finally
            {
                if (attached)
                {
                    AttachThreadInput(myTid, fgTid, false);
                }
            }
        }

        private readonly int _port;
        private readonly string _stateFile;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly object _telemetryLock = new object();

        // Surfaces
        private WebView2 _webView;
        private Panel _nativeContainer;
        private TextBox _textBox;
        private Panel _nativeScrollPanel;
        private Panel _nativeCanvas;
        private Label _statusBanner;

        private bool _webViewReady;
        private string _webViewError = "";
        private string _activeMode = "webview";

        // WebView2 JS telemetry
        private double _wvScrollTop;
        private double _wvScrollLeft;
        private double _wvMinScrollTop;
        private double _wvMaxScrollTop;
        private double _wvMinScrollLeft;
        private double _wvMaxScrollLeft;
        private double _wvVisualScale = 1.0;
        private double _wvHostZoomFactor = 1.0;
        private int _wvWheelCount;
        private int _wvCtrlWheelCount;
        private int _wvShiftWheelCount;
        private double _wvLastWheelDeltaY;
        private double _wvLastWheelDeltaX;
        private long _wvLastEventMs;

        // Win32 IMessageFilter counters
        private int _w32WheelCount;
        private long _w32WheelDeltaSum;
        private int _w32LastWheelDelta;
        private int _w32LastWheelKeys;
        private int _w32CtrlWheelCount;
        private int _w32ShiftWheelCount;
        private readonly List<int> _w32WheelDeltas = new List<int>();

        private int _w32HWheelCount;
        private long _w32HWheelDeltaSum;
        private int _w32LastHWheelDelta;

        private int _w32RButtonDown;
        private int _w32RButtonUp;
        private int _w32MButtonDown;
        private int _w32MButtonUp;
        private int _w32X1Down;
        private int _w32X1Up;
        private int _w32X2Down;
        private int _w32X2Up;

        private int _w32KeyLeft;
        private int _w32KeyRight;
        private int _w32KeyUp;
        private int _w32KeyDown;
        private int _w32AltLeft;
        private int _w32AltRight;
        private int _w32CtrlTab;
        private int _w32CtrlShiftTab;
        private int _w32CtrlC;
        private int _w32CtrlV;
        private int _w32CtrlK;

        // Loopback HTTP server
        private TcpListener _listener;
        private Thread _serverThread;
        private volatile bool _serverStop;

        public QaTargetForm(int port, string title, string initialMode, int x, int y, int w, int h, string stateFile)
        {
            _port = port;
            _stateFile = stateFile;
            _activeMode = string.Equals(initialMode, "native", StringComparison.OrdinalIgnoreCase) ? "native" : "webview";

            Text = string.IsNullOrEmpty(title) ? "MmfQaTarget" : title;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(x, y);
            Size = new Size(w, h);
            MinimumSize = new Size(200, 160);
            BackColor = Color.FromArgb(0x1E, 0x1E, 0x22);

            _statusBanner = new Label();
            _statusBanner.Dock = DockStyle.Top;
            _statusBanner.Height = 26;
            _statusBanner.BackColor = Color.FromArgb(0x28, 0x28, 0x30);
            _statusBanner.ForeColor = Color.FromArgb(0xE8, 0xE8, 0xEE);
            _statusBanner.Font = new Font("Consolas", 9f);
            _statusBanner.TextAlign = ContentAlignment.MiddleLeft;
            _statusBanner.Padding = new Padding(8, 0, 8, 0);
            _statusBanner.Text = string.Format("MmfQaTarget port={0} mode={1} init...", _port, _activeMode);

            // Native WinForms surface (TextBox + 10,000x10,000 AutoScroll Panel)
            _nativeContainer = new Panel();
            _nativeContainer.Dock = DockStyle.Fill;
            _nativeContainer.BackColor = Color.FromArgb(0x1C, 0x1C, 0x20);

            _textBox = new TextBox();
            _textBox.Dock = DockStyle.Top;
            _textBox.Height = 110;
            _textBox.Multiline = true;
            _textBox.AcceptsTab = false;
            _textBox.ScrollBars = ScrollBars.Vertical;
            _textBox.Font = new Font("Consolas", 10f);
            _textBox.BackColor = Color.FromArgb(0x26, 0x26, 0x2C);
            _textBox.ForeColor = Color.FromArgb(0xF0, 0xF0, 0xF4);
            _textBox.ContextMenu = new ContextMenu();
            _textBox.Text = "MMF_QA_COPY_TOKEN";

            _nativeScrollPanel = new Panel();
            _nativeScrollPanel.Dock = DockStyle.Fill;
            _nativeScrollPanel.AutoScroll = true;
            _nativeScrollPanel.BackColor = Color.FromArgb(0x18, 0x18, 0x1C);

            _nativeCanvas = new Panel();
            _nativeCanvas.Location = new Point(0, 0);
            _nativeCanvas.Size = new Size(10000, 10000);
            _nativeCanvas.BackColor = Color.FromArgb(0x18, 0x18, 0x1C);
            _nativeCanvas.Paint += new PaintEventHandler(OnNativeCanvasPaint);
            _nativeScrollPanel.Controls.Add(_nativeCanvas);

            _nativeContainer.Controls.Add(_nativeScrollPanel);
            _nativeContainer.Controls.Add(_textBox);

            // Embedded WebView2 surface
            _webView = new WebView2();
            _webView.Dock = DockStyle.Fill;

            Controls.Add(_webView);
            Controls.Add(_nativeContainer);
            Controls.Add(_statusBanner);

            ApplySurfaceVisibility();

            Shown += new EventHandler(OnFormShown);
            FormClosing += new FormClosingEventHandler(OnFormClosing);
        }

        private void OnNativeCanvasPaint(object sender, PaintEventArgs e)
        {
            Rectangle clip = e.ClipRectangle;
            using (Pen p = new Pen(Color.FromArgb(0x32, 0x32, 0x3C)))
            using (Brush b = new SolidBrush(Color.FromArgb(0x90, 0x90, 0xA0)))
            using (Font f = new Font("Consolas", 9f))
            {
                int startX = (clip.Left / 200) * 200;
                int startY = (clip.Top / 200) * 200;
                for (int gx = startX; gx <= clip.Right; gx += 200)
                {
                    e.Graphics.DrawLine(p, gx, clip.Top, gx, clip.Bottom);
                }
                for (int gy = startY; gy <= clip.Bottom; gy += 200)
                {
                    e.Graphics.DrawLine(p, clip.Left, gy, clip.Right, gy);
                }
                for (int gx = startX; gx <= clip.Right; gx += 400)
                {
                    for (int gy = startY; gy <= clip.Bottom; gy += 400)
                    {
                        e.Graphics.DrawString(string.Format("({0},{1})", gx, gy), f, b, gx + 6, gy + 6);
                    }
                }
            }
        }

        private void OnFormShown(object sender, EventArgs e)
        {
            StartHttpServer();
            InitWebViewAsync();
            UpdateBanner();
            WriteStateFileBestEffort();
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            StopHttpServer();
        }

        private async void InitWebViewAsync()
        {
            try
            {
                string userData = Path.Combine(
                    Path.GetTempPath(),
                    string.Format("MmfQaTarget_WV2_{0}_{1}", _port, System.Diagnostics.Process.GetCurrentProcess().Id));
                if (!Directory.Exists(userData))
                {
                    Directory.CreateDirectory(userData);
                }

                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, userData, null);
                await _webView.EnsureCoreWebView2Async(env);

                CoreWebView2Settings settings = _webView.CoreWebView2.Settings;
                settings.AreDefaultContextMenusEnabled = false;
                settings.AreDevToolsEnabled = false;
                settings.IsZoomControlEnabled = true;
                settings.IsStatusBarEnabled = false;

                _webView.CoreWebView2.WebMessageReceived += new EventHandler<CoreWebView2WebMessageReceivedEventArgs>(OnWebMessageReceived);
                _webView.CoreWebView2.NavigateToString(BuildTargetHtml());

                _webViewReady = true;
                ApplySurfaceVisibility();
                UpdateBanner();
                WriteStateFileBestEffort();
            }
            catch (Exception ex)
            {
                _webViewReady = false;
                _webViewError = ex.Message;
                _activeMode = "native";
                ApplySurfaceVisibility();
                UpdateBanner();
                WriteStateFileBestEffort();
            }
        }

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string raw = e.WebMessageAsJson;
                if (string.IsNullOrEmpty(raw)) return;
                Dictionary<string, object> d = _json.Deserialize<Dictionary<string, object>>(raw);
                if (d == null) return;
                lock (_telemetryLock)
                {
                    _wvScrollTop = ReadDouble(d, "scrollTop", _wvScrollTop);
                    _wvScrollLeft = ReadDouble(d, "scrollLeft", _wvScrollLeft);
                    _wvMinScrollTop = ReadDouble(d, "minScrollTop", _wvMinScrollTop);
                    _wvMaxScrollTop = ReadDouble(d, "maxScrollTop", _wvMaxScrollTop);
                    _wvMinScrollLeft = ReadDouble(d, "minScrollLeft", _wvMinScrollLeft);
                    _wvMaxScrollLeft = ReadDouble(d, "maxScrollLeft", _wvMaxScrollLeft);
                    _wvVisualScale = ReadDouble(d, "visualScale", _wvVisualScale);
                    _wvWheelCount = ReadInt(d, "wheelCount", _wvWheelCount);
                    _wvCtrlWheelCount = ReadInt(d, "ctrlWheelCount", _wvCtrlWheelCount);
                    _wvShiftWheelCount = ReadInt(d, "shiftWheelCount", _wvShiftWheelCount);
                    _wvLastWheelDeltaY = ReadDouble(d, "lastWheelDeltaY", _wvLastWheelDeltaY);
                    _wvLastWheelDeltaX = ReadDouble(d, "lastWheelDeltaX", _wvLastWheelDeltaX);
                    _wvLastEventMs = ReadLong(d, "ts", _wvLastEventMs);
                }
                UpdateBanner();
            }
            catch (Exception)
            {
            }
        }

        private void ApplySurfaceVisibility()
        {
            bool showWeb = string.Equals(_activeMode, "webview", StringComparison.OrdinalIgnoreCase) && _webViewReady;
            _webView.Visible = showWeb;
            _nativeContainer.Visible = !showWeb;
            if (showWeb)
            {
                _webView.BringToFront();
            }
            else
            {
                _nativeContainer.BringToFront();
            }
            _statusBanner.SendToBack();
        }

        private int _lastBannerUpdateTick;

        private void UpdateBanner()
        {
            if (IsDisposed || !IsHandleCreated) return;
            // Throttle WinForms Label repaint to <= 5 Hz so 120 Hz WM_MOUSEWHEEL and
            // WebView2 scroll postMessage bursts never stall the UI thread or cause
            // win32k to coalesce high-resolution SmoothWheel deltas.
            int nowTick = Environment.TickCount;
            if (unchecked(nowTick - _lastBannerUpdateTick) < 200) return;
            _lastBannerUpdateTick = nowTick;
            try
            {
                double st, sl, vs, hz;
                int wc, hwc;
                lock (_telemetryLock)
                {
                    st = _wvScrollTop;
                    sl = _wvScrollLeft;
                    vs = _wvVisualScale;
                    hz = _wvHostZoomFactor;
                    wc = _w32WheelCount;
                    hwc = _w32HWheelCount;
                }
                _statusBanner.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "port={0} mode={1} wv={2} scroll=({3:0.#},{4:0.#}) scale={5:0.##}/{6:0.##} w32W={7} w32H={8}",
                    _port, _activeMode, _webViewReady ? "ok" : "fallback",
                    sl, st, vs, hz, wc, hwc);
            }
            catch (Exception)
            {
            }
        }

        private static int HighWordSigned(IntPtr v)
        {
            return unchecked((short)((v.ToInt64() >> 16) & 0xFFFF));
        }

        private static int HighWordUnsigned(IntPtr v)
        {
            return (int)((v.ToInt64() >> 16) & 0xFFFF);
        }

        public bool ObserveMessage(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_MOUSEWHEEL:
                {
                    int delta = HighWordSigned(m.WParam);
                    int keys = (int)(m.WParam.ToInt64() & 0xFFFF);
                    lock (_telemetryLock)
                    {
                        _w32WheelCount++;
                        _w32WheelDeltaSum += delta;
                        _w32LastWheelDelta = delta;
                        _w32LastWheelKeys = keys;
                        if ((keys & MK_CONTROL) != 0) _w32CtrlWheelCount++;
                        if ((keys & MK_SHIFT) != 0) _w32ShiftWheelCount++;
                        if (_w32WheelDeltas.Count < 128)
                        {
                            _w32WheelDeltas.Add(delta);
                        }
                    }
                    UpdateBanner();
                    return false;
                }
                case WM_MOUSEHWHEEL:
                {
                    int delta = HighWordSigned(m.WParam);
                    lock (_telemetryLock)
                    {
                        _w32HWheelCount++;
                        _w32HWheelDeltaSum += delta;
                        _w32LastHWheelDelta = delta;
                    }
                    UpdateBanner();
                    return false;
                }
                case WM_RBUTTONDOWN:
                    lock (_telemetryLock) { _w32RButtonDown++; }
                    return false;
                case WM_RBUTTONUP:
                    lock (_telemetryLock) { _w32RButtonUp++; }
                    return false;
                case WM_MBUTTONDOWN:
                    lock (_telemetryLock) { _w32MButtonDown++; }
                    return false;
                case WM_MBUTTONUP:
                    lock (_telemetryLock) { _w32MButtonUp++; }
                    return false;
                case WM_XBUTTONDOWN:
                {
                    int xb = HighWordUnsigned(m.WParam);
                    lock (_telemetryLock)
                    {
                        if (xb == 1) _w32X1Down++;
                        else if (xb == 2) _w32X2Down++;
                    }
                    return false;
                }
                case WM_XBUTTONUP:
                {
                    int xb = HighWordUnsigned(m.WParam);
                    lock (_telemetryLock)
                    {
                        if (xb == 1) _w32X1Up++;
                        else if (xb == 2) _w32X2Up++;
                    }
                    return false;
                }
                case WM_KEYDOWN:
                case WM_SYSKEYDOWN:
                {
                    int vk = (int)(m.WParam.ToInt64() & 0xFFFF);
                    bool altDown = ((GetKeyState(VK_MENU) & 0x8000) != 0)
                        || (((m.LParam.ToInt64() >> 29) & 1L) != 0);
                    bool ctrlDown = (GetKeyState(VK_CONTROL) & 0x8000) != 0;
                    bool shiftDown = (GetKeyState(VK_SHIFT) & 0x8000) != 0;

                    if (vk == VK_LEFT)
                    {
                        lock (_telemetryLock)
                        {
                            if (altDown) _w32AltLeft++;
                            else _w32KeyLeft++;
                        }
                        if (altDown) return true; // avoid menu beep
                    }
                    else if (vk == VK_RIGHT)
                    {
                        lock (_telemetryLock)
                        {
                            if (altDown) _w32AltRight++;
                            else _w32KeyRight++;
                        }
                        if (altDown) return true;
                    }
                    else if (vk == VK_UP)
                    {
                        lock (_telemetryLock) { _w32KeyUp++; }
                    }
                    else if (vk == VK_DOWN)
                    {
                        lock (_telemetryLock) { _w32KeyDown++; }
                    }
                    else if (vk == VK_TAB && ctrlDown)
                    {
                        lock (_telemetryLock)
                        {
                            if (shiftDown) _w32CtrlShiftTab++;
                            else _w32CtrlTab++;
                        }
                        return true;
                    }
                    else if (vk == VK_C && ctrlDown)
                    {
                        lock (_telemetryLock) { _w32CtrlC++; }
                    }
                    else if (vk == VK_V && ctrlDown)
                    {
                        lock (_telemetryLock) { _w32CtrlV++; }
                    }
                    else if (vk == VK_K && ctrlDown)
                    {
                        lock (_telemetryLock) { _w32CtrlK++; }
                        return true;
                    }
                    return false;
                }
            }
            return false;
        }

        // ---- Control & Telemetry operations (executed on UI thread) ----

        private Dictionary<string, object> BuildStateDictionary()
        {
            RECT wr;
            GetWindowRect(Handle, out wr);

            Control surf = (_webView.Visible && _webViewReady) ? (Control)_webView : (Control)_nativeScrollPanel;
            Point surfTopLeft = surf.PointToScreen(new Point(0, 0));
            Point surfBottomRight = surf.PointToScreen(new Point(surf.ClientSize.Width, surf.ClientSize.Height));
            int surfCx = (surfTopLeft.X + surfBottomRight.X) / 2;
            int surfCy = (surfTopLeft.Y + surfBottomRight.Y) / 2;

            Point nativeScrollPos = _nativeScrollPanel.AutoScrollPosition;
            double nativeScrollTop = -nativeScrollPos.Y;
            double nativeScrollLeft = -nativeScrollPos.X;

            Dictionary<string, object> rectDict = new Dictionary<string, object>();
            rectDict["left"] = wr.Left;
            rectDict["top"] = wr.Top;
            rectDict["right"] = wr.Right;
            rectDict["bottom"] = wr.Bottom;
            rectDict["width"] = wr.Right - wr.Left;
            rectDict["height"] = wr.Bottom - wr.Top;

            Dictionary<string, object> surfDict = new Dictionary<string, object>();
            surfDict["left"] = surfTopLeft.X;
            surfDict["top"] = surfTopLeft.Y;
            surfDict["right"] = surfBottomRight.X;
            surfDict["bottom"] = surfBottomRight.Y;
            surfDict["centerX"] = surfCx;
            surfDict["centerY"] = surfCy;

            Dictionary<string, object> win32Dict = new Dictionary<string, object>();
            Dictionary<string, object> root = new Dictionary<string, object>();

            bool usingWebView = _webView.Visible && _webViewReady;
            double liveHostZoom = 1.0;
            if (_webViewReady && _webView != null)
            {
                try { liveHostZoom = _webView.ZoomFactor; }
                catch (Exception) { }
            }
            lock (_telemetryLock)
            {
                _wvHostZoomFactor = liveHostZoom;
                double effScrollTop = usingWebView ? _wvScrollTop : nativeScrollTop;
                double effScrollLeft = usingWebView ? _wvScrollLeft : nativeScrollLeft;
                double effScale = Math.Max(_wvVisualScale, _wvHostZoomFactor);

                root["ready"] = true;
                root["webviewReady"] = _webViewReady;
                root["webviewError"] = _webViewError;
                root["activeMode"] = usingWebView ? "webview" : "native";
                root["hwnd"] = Handle.ToInt64();
                root["isVisible"] = IsWindowVisible(Handle);
                root["isIconic"] = IsIconic(Handle);
                root["isZoomed"] = IsZoomed(Handle);
                root["rect"] = rectDict;
                root["surfaceRect"] = surfDict;

                root["scrollTop"] = effScrollTop;
                root["scrollLeft"] = effScrollLeft;
                root["minScrollTop"] = usingWebView ? _wvMinScrollTop : nativeScrollTop;
                root["maxScrollTop"] = usingWebView ? _wvMaxScrollTop : nativeScrollTop;
                root["minScrollLeft"] = usingWebView ? _wvMinScrollLeft : nativeScrollLeft;
                root["maxScrollLeft"] = usingWebView ? _wvMaxScrollLeft : nativeScrollLeft;
                root["nativeScrollTop"] = nativeScrollTop;
                root["nativeScrollLeft"] = nativeScrollLeft;
                root["zoomScale"] = effScale;
                root["visualScale"] = _wvVisualScale;
                root["hostZoomFactor"] = _wvHostZoomFactor;
                root["webviewWheelCount"] = _wvWheelCount;
                root["webviewCtrlWheelCount"] = _wvCtrlWheelCount;
                root["webviewShiftWheelCount"] = _wvShiftWheelCount;
                root["webviewLastWheelDeltaY"] = _wvLastWheelDeltaY;
                root["webviewLastWheelDeltaX"] = _wvLastWheelDeltaX;
                root["webviewLastEventMs"] = _wvLastEventMs;

                win32Dict["wheelCount"] = _w32WheelCount;
                win32Dict["wheelDeltaSum"] = _w32WheelDeltaSum;
                win32Dict["lastWheelDelta"] = _w32LastWheelDelta;
                win32Dict["lastWheelKeys"] = _w32LastWheelKeys;
                win32Dict["ctrlWheelCount"] = _w32CtrlWheelCount;
                win32Dict["shiftWheelCount"] = _w32ShiftWheelCount;
                win32Dict["wheelDeltas"] = new List<int>(_w32WheelDeltas);
                win32Dict["hwheelCount"] = _w32HWheelCount;
                win32Dict["hwheelDeltaSum"] = _w32HWheelDeltaSum;
                win32Dict["lastHWheelDelta"] = _w32LastHWheelDelta;
                win32Dict["rbuttonDown"] = _w32RButtonDown;
                win32Dict["rbuttonUp"] = _w32RButtonUp;
                win32Dict["mbuttonDown"] = _w32MButtonDown;
                win32Dict["mbuttonUp"] = _w32MButtonUp;
                win32Dict["x1Down"] = _w32X1Down;
                win32Dict["x1Up"] = _w32X1Up;
                win32Dict["x2Down"] = _w32X2Down;
                win32Dict["x2Up"] = _w32X2Up;
                win32Dict["keyLeft"] = _w32KeyLeft;
                win32Dict["keyRight"] = _w32KeyRight;
                win32Dict["keyUp"] = _w32KeyUp;
                win32Dict["keyDown"] = _w32KeyDown;
                win32Dict["altLeft"] = _w32AltLeft;
                win32Dict["altRight"] = _w32AltRight;
                win32Dict["ctrlTab"] = _w32CtrlTab;
                win32Dict["ctrlShiftTab"] = _w32CtrlShiftTab;
                win32Dict["ctrlC"] = _w32CtrlC;
                win32Dict["ctrlV"] = _w32CtrlV;
                win32Dict["ctrlK"] = _w32CtrlK;
                win32Dict["textBoxText"] = _textBox.Text;
            }

            root["win32"] = win32Dict;
            return root;
        }

        private void ResetCountersAndScroll(int x, int y)
        {
            lock (_telemetryLock)
            {
                _w32WheelCount = 0;
                _w32WheelDeltaSum = 0;
                _w32LastWheelDelta = 0;
                _w32LastWheelKeys = 0;
                _w32CtrlWheelCount = 0;
                _w32ShiftWheelCount = 0;
                _w32WheelDeltas.Clear();
                _w32HWheelCount = 0;
                _w32HWheelDeltaSum = 0;
                _w32LastHWheelDelta = 0;
                _w32RButtonDown = 0;
                _w32RButtonUp = 0;
                _w32MButtonDown = 0;
                _w32MButtonUp = 0;
                _w32X1Down = 0;
                _w32X1Up = 0;
                _w32X2Down = 0;
                _w32X2Up = 0;
                _w32KeyLeft = 0;
                _w32KeyRight = 0;
                _w32KeyUp = 0;
                _w32KeyDown = 0;
                _w32AltLeft = 0;
                _w32AltRight = 0;
                _w32CtrlTab = 0;
                _w32CtrlShiftTab = 0;
                _w32CtrlC = 0;
                _w32CtrlV = 0;
                _w32CtrlK = 0;

                _wvWheelCount = 0;
                _wvCtrlWheelCount = 0;
                _wvShiftWheelCount = 0;
                _wvLastWheelDeltaY = 0;
                _wvLastWheelDeltaX = 0;
                _wvVisualScale = 1.0;
                _wvHostZoomFactor = 1.0;
            }

            _textBox.Text = "MMF_QA_COPY_TOKEN";
            _textBox.SelectAll();

            ScrollToPosition(x, y, true);
            UpdateBanner();
        }

        private void ScrollToPosition(int x, int y, bool resetZoom)
        {
            if (x < 0) x = 0;
            if (y < 0) y = 0;
            _nativeScrollPanel.AutoScrollPosition = new Point(x, y);

            if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
            {
                try
                {
                    if (resetZoom)
                    {
                        _webView.ZoomFactor = 1.0;
                    }
                    string js = string.Format(
                        CultureInfo.InvariantCulture,
                        "if(window.__qaScrollTo){{window.__qaScrollTo({0},{1},{2});}}",
                        x, y, resetZoom ? "true" : "false");
                    _webView.CoreWebView2.ExecuteScriptAsync(js);
                }
                catch (Exception)
                {
                }
            }
            lock (_telemetryLock)
            {
                _wvScrollLeft = x;
                _wvScrollTop = y;
                _wvMinScrollLeft = x;
                _wvMaxScrollLeft = x;
                _wvMinScrollTop = y;
                _wvMaxScrollTop = y;
            }
        }

        private void WriteStateFileBestEffort()
        {
            if (string.IsNullOrEmpty(_stateFile)) return;
            try
            {
                string dir = Path.GetDirectoryName(_stateFile);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                string payload = _json.Serialize(BuildStateDictionary());
                File.WriteAllText(_stateFile, payload, Encoding.UTF8);
            }
            catch (Exception)
            {
            }
        }

        // ---- Loopback HTTP Server (zero URLACL needed) ----

        private void StartHttpServer()
        {
            _serverStop = false;
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
            _serverThread = new Thread(HttpServerLoop);
            _serverThread.IsBackground = true;
            _serverThread.Name = "MmfQaTargetHttp";
            _serverThread.Start();
        }

        private void StopHttpServer()
        {
            _serverStop = true;
            try
            {
                if (_listener != null) _listener.Stop();
            }
            catch (Exception)
            {
            }
        }

        private void HttpServerLoop()
        {
            while (!_serverStop)
            {
                TcpClient client = null;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    if (_serverStop) break;
                    Thread.Sleep(25);
                    continue;
                }

                try
                {
                    HandleClient(client);
                }
                catch (Exception)
                {
                }
                finally
                {
                    try { client.Close(); } catch (Exception) { }
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            client.ReceiveTimeout = 2000;
            client.SendTimeout = 2000;
            NetworkStream stream = client.GetStream();
            StreamReader reader = new StreamReader(stream, Encoding.ASCII);
            string requestLine = reader.ReadLine();
            if (string.IsNullOrEmpty(requestLine)) return;

            // Drain headers
            while (true)
            {
                string hdr = reader.ReadLine();
                if (string.IsNullOrEmpty(hdr)) break;
            }

            string[] parts = requestLine.Split(' ');
            string rawUrl = parts.Length >= 2 ? parts[1] : "/state";
            string path = rawUrl;
            Dictionary<string, string> query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int qIdx = rawUrl.IndexOf('?');
            if (qIdx >= 0)
            {
                path = rawUrl.Substring(0, qIdx);
                string qs = rawUrl.Substring(qIdx + 1);
                string[] pairs = qs.Split('&');
                for (int i = 0; i < pairs.Length; i++)
                {
                    int eq = pairs[i].IndexOf('=');
                    if (eq > 0)
                    {
                        string k = Uri.UnescapeDataString(pairs[i].Substring(0, eq));
                        string v = Uri.UnescapeDataString(pairs[i].Substring(eq + 1));
                        query[k] = v;
                    }
                }
            }

            string body = HandleRouteOnUiThread(path, query);
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            string respHeaders = string.Format(
                CultureInfo.InvariantCulture,
                "HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {0}\r\nConnection: close\r\n\r\n",
                bodyBytes.Length);
            byte[] hdrBytes = Encoding.ASCII.GetBytes(respHeaders);
            stream.Write(hdrBytes, 0, hdrBytes.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }

        private string HandleRouteOnUiThread(string path, Dictionary<string, string> query)
        {
            if (IsDisposed || !IsHandleCreated)
            {
                return "{\"ok\":false,\"error\":\"disposed\"}";
            }

            string resultJson = "{\"ok\":false}";
            try
            {
                Invoke(new MethodInvoker(delegate
                {
                    if (string.Equals(path, "/state", StringComparison.OrdinalIgnoreCase))
                    {
                        resultJson = _json.Serialize(BuildStateDictionary());
                    }
                    else if (string.Equals(path, "/reset", StringComparison.OrdinalIgnoreCase))
                    {
                        int rx = ParseQueryInt(query, "x", 1000);
                        int ry = ParseQueryInt(query, "y", 2000);
                        ResetCountersAndScroll(rx, ry);
                        resultJson = "{\"ok\":true}";
                    }
                    else if (string.Equals(path, "/scrollto", StringComparison.OrdinalIgnoreCase))
                    {
                        int sx = ParseQueryInt(query, "x", 1000);
                        int sy = ParseQueryInt(query, "y", 2000);
                        ScrollToPosition(sx, sy, false);
                        resultJson = "{\"ok\":true}";
                    }
                    else if (string.Equals(path, "/mode", StringComparison.OrdinalIgnoreCase))
                    {
                        string m;
                        if (!query.TryGetValue("m", out m)) m = "webview";
                        _activeMode = string.Equals(m, "native", StringComparison.OrdinalIgnoreCase) ? "native" : "webview";
                        ApplySurfaceVisibility();
                        UpdateBanner();
                        resultJson = _json.Serialize(BuildStateDictionary());
                    }
                    else if (string.Equals(path, "/bounds", StringComparison.OrdinalIgnoreCase))
                    {
                        ShowWindow(Handle, SW_RESTORE);
                        WindowState = FormWindowState.Normal;
                        int bx = ParseQueryInt(query, "x", Left);
                        int by = ParseQueryInt(query, "y", Top);
                        int bw = ParseQueryInt(query, "w", Width);
                        int bh = ParseQueryInt(query, "h", Height);
                        Bounds = new Rectangle(bx, by, bw, bh);
                        resultJson = _json.Serialize(BuildStateDictionary());
                    }
                    else if (string.Equals(path, "/focus", StringComparison.OrdinalIgnoreCase))
                    {
                        ForceForegroundSelf();
                        if (_webView.Visible && _webViewReady)
                        {
                            _webView.Focus();
                        }
                        else
                        {
                            _textBox.Focus();
                            _textBox.SelectAll();
                        }
                        resultJson = _json.Serialize(BuildStateDictionary());
                    }
                    else if (string.Equals(path, "/quit", StringComparison.OrdinalIgnoreCase))
                    {
                        resultJson = "{\"ok\":true,\"quitting\":true}";
                        BeginInvoke(new MethodInvoker(delegate { Close(); }));
                    }
                    else
                    {
                        resultJson = "{\"ok\":false,\"error\":\"unknown_route\"}";
                    }
                    WriteStateFileBestEffort();
                }));
            }
            catch (Exception ex)
            {
                Dictionary<string, object> err = new Dictionary<string, object>();
                err["ok"] = false;
                err["error"] = ex.Message;
                resultJson = _json.Serialize(err);
            }
            return resultJson;
        }

        private static int ParseQueryInt(Dictionary<string, string> q, string key, int fallback)
        {
            string s;
            int v;
            if (q != null && q.TryGetValue(key, out s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
            {
                return v;
            }
            return fallback;
        }

        private static double ReadDouble(Dictionary<string, object> d, string key, double fallback)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
                catch (Exception) { }
            }
            return fallback;
        }

        private static int ReadInt(Dictionary<string, object> d, string key, int fallback)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }
                catch (Exception) { }
            }
            return fallback;
        }

        private static long ReadLong(Dictionary<string, object> d, string key, long fallback)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); }
                catch (Exception) { }
            }
            return fallback;
        }

        private static string BuildTargetHtml()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html><head><meta charset='UTF-8'>");
            sb.AppendLine("<meta name='viewport' content='width=device-width, initial-scale=1.0, user-scalable=yes'>");
            sb.AppendLine("<title>MmfQaTarget Surface</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("html, body { margin:0; padding:0; background:#15161a; color:#d8dce6; font-family:Consolas,monospace; }");
            sb.AppendLine("#hud { position:fixed; top:6px; left:6px; z-index:10; background:rgba(24,26,34,0.88); border:1px solid #3a4054; border-radius:6px; padding:6px 10px; font-size:12px; pointer-events:none; }");
            sb.AppendLine("#grid { width:10000px; height:60000px; position:relative; background-image: linear-gradient(to right, rgba(120,140,180,0.16) 1px, transparent 1px), linear-gradient(to bottom, rgba(120,140,180,0.16) 1px, transparent 1px); background-size: 100px 100px; }");
            sb.AppendLine(".mark { position:absolute; font-size:11px; color:#6d7892; pointer-events:none; }");
            sb.AppendLine("</style></head><body>");
            sb.AppendLine("<div id='hud'>scroll=(0,0) scale=1.00 wheel=0</div>");
            sb.AppendLine("<div id='grid'></div>");
            sb.AppendLine("<script>");
            sb.AppendLine("(function(){");
            sb.AppendLine("  var g = document.getElementById('grid');");
            sb.AppendLine("  var frag = document.createDocumentFragment();");
            sb.AppendLine("  for (var y=0; y<=59000; y+=1000) {");
            sb.AppendLine("    for (var x=0; x<=9600; x+=1600) {");
            sb.AppendLine("      var d = document.createElement('div'); d.className='mark';");
            sb.AppendLine("      d.style.left=(x+8)+'px'; d.style.top=(y+8)+'px';");
            sb.AppendLine("      d.textContent='('+x+','+y+')'; frag.appendChild(d);");
            sb.AppendLine("    }");
            sb.AppendLine("  }");
            sb.AppendLine("  g.appendChild(frag);");
            sb.AppendLine("  var st = { wheelCount:0, ctrlWheelCount:0, shiftWheelCount:0, lastWheelDeltaY:0, lastWheelDeltaX:0, minY:2000, maxY:2000, minX:1000, maxX:1000 };");
            sb.AppendLine("  var hud = document.getElementById('hud');");
            sb.AppendLine("  function pushState(){");
            sb.AppendLine("    var sx = window.pageXOffset || document.documentElement.scrollLeft || 0;");
            sb.AppendLine("    var sy = window.pageYOffset || document.documentElement.scrollTop || 0;");
            sb.AppendLine("    if (sy < st.minY) st.minY = sy; if (sy > st.maxY) st.maxY = sy;");
            sb.AppendLine("    if (sx < st.minX) st.minX = sx; if (sx > st.maxX) st.maxX = sx;");
            sb.AppendLine("    var sc = (window.visualViewport && window.visualViewport.scale) ? window.visualViewport.scale : 1.0;");
            sb.AppendLine("    hud.textContent = 'scroll=('+Math.round(sx)+','+Math.round(sy)+') scale='+sc.toFixed(2)+' wheel='+st.wheelCount+' ctrlW='+st.ctrlWheelCount;");
            sb.AppendLine("    var msg = { scrollTop:sy, scrollLeft:sx, minScrollTop:st.minY, maxScrollTop:st.maxY, minScrollLeft:st.minX, maxScrollLeft:st.maxX, visualScale:sc, wheelCount:st.wheelCount, ctrlWheelCount:st.ctrlWheelCount, shiftWheelCount:st.shiftWheelCount, lastWheelDeltaY:st.lastWheelDeltaY, lastWheelDeltaX:st.lastWheelDeltaX, ts:Date.now() };");
            sb.AppendLine("    try { if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(msg); } catch(e){}");
            sb.AppendLine("  }");
            sb.AppendLine("  window.addEventListener('scroll', pushState, { passive:true });");
            sb.AppendLine("  if (window.visualViewport) {");
            sb.AppendLine("    window.visualViewport.addEventListener('resize', pushState);");
            sb.AppendLine("    window.visualViewport.addEventListener('scroll', pushState);");
            sb.AppendLine("  }");
            sb.AppendLine("  window.addEventListener('wheel', function(e){");
            sb.AppendLine("    st.wheelCount++; if (e.ctrlKey) st.ctrlWheelCount++; if (e.shiftKey) st.shiftWheelCount++;");
            sb.AppendLine("    st.lastWheelDeltaY = e.deltaY; st.lastWheelDeltaX = e.deltaX; pushState();");
            sb.AppendLine("  }, { passive:true });");
            sb.AppendLine("  window.__qaScrollTo = function(x, y, resetCounters){");
            sb.AppendLine("    window.scrollTo(x, y);");
            sb.AppendLine("    if (resetCounters) { var sx = window.pageXOffset || document.documentElement.scrollLeft || x; var sy = window.pageYOffset || document.documentElement.scrollTop || y; st.wheelCount=0; st.ctrlWheelCount=0; st.shiftWheelCount=0; st.lastWheelDeltaY=0; st.lastWheelDeltaX=0; st.minX=sx; st.maxX=sx; st.minY=sy; st.maxY=sy; }");
            sb.AppendLine("    setTimeout(pushState, 10);");
            sb.AppendLine("  };");
            sb.AppendLine("  window.scrollTo(1000, 2000);");
            sb.AppendLine("  pushState();");
            sb.AppendLine("})();");
            sb.AppendLine("</script></body></html>");
            return sb.ToString();
        }

        [STAThread]
        public static void Main(string[] args)
        {
            int port = 18492;
            string title = "MmfQaTarget";
            string mode = "webview";
            int x = 140;
            int y = 110;
            int w = 780;
            int h = 580;
            string stateFile = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--port" && i + 1 < args.Length) port = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (a == "--title" && i + 1 < args.Length) title = args[++i];
                else if (a == "--mode" && i + 1 < args.Length) mode = args[++i];
                else if (a == "--x" && i + 1 < args.Length) x = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (a == "--y" && i + 1 < args.Length) y = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (a == "--w" && i + 1 < args.Length) w = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (a == "--h" && i + 1 < args.Length) h = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (a == "--state-file" && i + 1 < args.Length) stateFile = args[++i];
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            QaTargetForm form = new QaTargetForm(port, title, mode, x, y, w, h, stateFile);
            Application.AddMessageFilter(new QaTargetMessageFilter(form));
            Application.Run(form);
        }
    }
}
