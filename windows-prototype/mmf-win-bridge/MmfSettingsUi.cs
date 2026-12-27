using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MmfWinBridge
{
    // Settings UI + system-tray host for the Windows prototype.
    //
    // Strict C# 5 / .NET Framework 4.x only: NO interpolated strings, NO null-conditional,
    // NO nameof, NO expression-bodied members, NO switch expressions, NO inline out
    // declarations. async void IS valid in C# 5 (.NET 4.5+) and is used for the WebView2
    // async bootstrap.
    //
    // The old bespoke GDI+ control UI (MmfUiControls.cs / MmfSettingsTabs.cs) is gone.
    // The window is now a thin Microsoft Edge WebView2 host that renders the single-page
    // app in MmfSettingsApp.html. All UI logic lives in HTML/JS; this file only brokers
    // config state, physics-curve samples, button capture, and Logitech scans across the
    // Web/Host message bridge.
    public delegate bool DriverInstallDelegate(out string error);
    public delegate bool DriverTestModeDelegate(bool rebootAfter, out string error);
    public delegate bool ElevatedProcessLaunchDelegate(out System.Diagnostics.Process launchedProcess, out string error);
    public delegate bool ElevatedTestModeLaunchDelegate(bool rebootAfter, out System.Diagnostics.Process launchedProcess, out string error);
    public delegate bool DiagnosticsExportDelegate(string zipPath, out string error);

    public sealed class ShippingHostServices
    {
        public Func<UpdateStatusSnapshot> GetUpdateStatus;
        public Action<bool> CheckForUpdates;
        public Action DownloadAndInstallUpdate;
        public Action CancelUpdateDownload;
        public Action<MmfConfig, bool> ApplyUpdateConfig;
        public Func<TelemetryStats> GetTelemetryStats;
        public Action<MmfConfig> ApplyTelemetryConfig;
        public Action<Action<bool, string>> SendTestTelemetry;
        public Func<DriverSetupStatus> ProbeDriverStatus;
        public DriverInstallDelegate LaunchInstallDriverElevated;
        public DriverInstallDelegate LaunchInstallUsbipDriverElevated;
        public DriverTestModeDelegate LaunchEnableTestModeElevated;
        public ElevatedProcessLaunchDelegate LaunchInstallUsbipDriverElevatedProc;
        public ElevatedProcessLaunchDelegate LaunchInstallDriverElevatedProc;
        public ElevatedTestModeLaunchDelegate LaunchEnableTestModeElevatedProc;
        public Action<string> ForceReopenPtpBackend;
        public Func<string> GetActivePtpBackend;
        public DiagnosticsExportDelegate ExportDiagnosticsZip;
    }

    public sealed class MmfTrayApp : ApplicationContext
    {
        private readonly MmfConfig _currentConfig;
        private readonly Func<string> _statusProvider;
        private readonly Action _onExitRequested;
        private readonly Action<Action<int, ushort, string>> _beginCaptureButton;
        private readonly Action _cancelCaptureButton;
        private readonly Func<DiscoveredCidButton[]> _rescanLogitech;
        private readonly Func<string> _logitechStatus;
        private Func<Dictionary<string, object>> _debugSnapshotProvider;
        private Action _reprobeLogitechInPlace;
        private ProfileManager _profileManager;
        private Action<string> _onProfileSwitched;
        private Func<bool> _gamingModeProvider;
        private Action _toggleGamingMode;
        private ShippingHostServices _shipping;
        private int _scanNotifySeq;

        private const string TrayActiveIconResource = "MmfWinBridge.mmf-tray-active.ico";
        private const string TrayPausedIconResource = "MmfWinBridge.mmf-tray-paused.ico";

        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _menuOpen;
        private ToolStripMenuItem _menuEnabled;
        private ToolStripMenuItem _menuEnableScroll;
        private ToolStripMenuItem _menuEnableButtons;
        private ToolStripMenuItem _menuGamingMode;
        private ToolStripMenuItem _menuProfiles;
        private ToolStripMenuItem _menuStartup;
        private ToolStripMenuItem _menuCheckUpdates;
        private ToolStripMenuItem _menuQuit;
        private Icon _trayActiveIcon;
        private Icon _trayPausedIcon;
        private Icon _trayFallbackIcon;
        private IntPtr _iconHandle = IntPtr.Zero;

        private WebViewSettingsForm _form;
        private bool _disposed;

        // Hidden handle created on the UI thread so background threads (e.g. the
        // single-instance reopen-Settings listener) can marshal work back onto the
        // WinForms message pump via Invoke/BeginInvoke.
        private Control _uiMarshal;

        // Cached plain-English Logitech note (updated on every discovery/scan) so the
        // host can push it into the WebView even before a scan is triggered from the UI.
        private string _logitechNote = "";

        public MmfTrayApp(
            MmfConfig initialConfig,
            Func<string> statusProvider,
            Action onExitRequested,
            Action<Action<int, ushort, string>> beginCaptureButton,
            Action cancelCaptureButton,
            Func<DiscoveredCidButton[]> rescanLogitech,
            Func<string> logitechStatus)
        {
            if (initialConfig == null)
            {
                throw new ArgumentNullException("initialConfig");
            }
            _currentConfig = initialConfig;
            _statusProvider = statusProvider;
            _onExitRequested = onExitRequested;
            _beginCaptureButton = beginCaptureButton;
            _cancelCaptureButton = cancelCaptureButton;
            _rescanLogitech = rescanLogitech;
            _logitechStatus = logitechStatus;
        }

        public void ConfigureDebugCallbacks(Func<Dictionary<string, object>> debugSnapshotProvider, Action reprobeLogitechInPlace)
        {
            _debugSnapshotProvider = debugSnapshotProvider;
            _reprobeLogitechInPlace = reprobeLogitechInPlace;
        }

        public void ConfigureProfileAndGaming(
            ProfileManager profileManager,
            Action<string> onProfileSwitched,
            Func<bool> gamingModeProvider,
            Action toggleGamingMode)
        {
            _profileManager = profileManager;
            _onProfileSwitched = onProfileSwitched;
            _gamingModeProvider = gamingModeProvider;
            _toggleGamingMode = toggleGamingMode;
            SyncTrayFromConfig();
        }

        public void ConfigureShippingServices(ShippingHostServices services)
        {
            _shipping = services;
        }

        public void NotifyBackendChanged()
        {
            MarshalToUi(delegate
            {
                if (_disposed) return;
                SyncTrayFromConfig();
                if (_form != null && !_form.IsDisposed)
                {
                    _form.RefreshDriverStatusFromHost();
                }
            });
        }

        public void SyncExternalConfig(MmfConfig updated)
        {
            if (updated == null || _disposed) return;
            MmfConfig copy = updated.Clone();
            MarshalToUi(delegate
            {
                if (_disposed) return;
                _currentConfig.CopyFrom(copy);
                SyncTrayFromConfig();
                RebuildProfilesTraySubmenu();
                if (_form != null && !_form.IsDisposed)
                {
                    _form.PushState();
                }
            });
        }

        public void NotifyUpdateStatus(UpdateStatusSnapshot snap)
        {
            if (snap == null || _disposed) return;
            UpdateStatusSnapshot copy = snap.Clone();
            MarshalToUi(delegate
            {
                if (_disposed) return;
                if (_form != null && !_form.IsDisposed)
                {
                    _form.NotifyUpdateStatus(copy);
                }
            });
        }

        public void OpenSettingsAndCheckUpdates()
        {
            MarshalToUi(delegate
            {
                if (_disposed) return;
                ShowSettings();
                if (_form != null && !_form.IsDisposed)
                {
                    _form.SelectTabAndScroll("general", "card-updates");
                }
                ShippingHostServices svc = _shipping;
                if (svc != null && svc.CheckForUpdates != null)
                {
                    svc.CheckForUpdates(true);
                }
            });
        }

        public void RequestExitFromAnyThread()
        {
            MarshalToUi(delegate
            {
                if (_onExitRequested != null)
                {
                    _onExitRequested();
                }
            });
        }

        public void NotifyGamingModeChanged(bool paused)
        {
            MarshalToUi(delegate
            {
                if (_disposed) return;
                SyncTrayFromConfig();
                if (_form != null && !_form.IsDisposed)
                {
                    _form.PushState();
                }
            });
        }

        private int GetScanNotifySeq()
        {
            return Thread.VolatileRead(ref _scanNotifySeq);
        }

        public void Initialize(bool openSettingsNow)
        {
            BuildTray();
            // Force-create a hidden handle on this (UI) thread so cross-thread callers
            // can marshal via Invoke. Accessing Handle creates the window handle.
            _uiMarshal = new Control();
            IntPtr forceHandle = _uiMarshal.Handle;
            GC.KeepAlive(forceHandle);
            if (openSettingsNow)
            {
                ShowSettings();
            }
        }

        // Invoked from the single-instance listener thread when a second launch asks
        // the primary instance to reopen Settings. Marshals onto the UI thread, then
        // shows + restores + foregrounds the Settings window.
        public void ReopenSettingsFromAnotherInstance()
        {
            Control marshal = _uiMarshal;
            if (marshal == null || marshal.IsDisposed)
            {
                return;
            }
            try
            {
                if (marshal.InvokeRequired)
                {
                    marshal.BeginInvoke(new MethodInvoker(DoReopenSettingsOnUiThread));
                }
                else
                {
                    DoReopenSettingsOnUiThread();
                }
            }
            catch (Exception)
            {
            }
        }

        private void DoReopenSettingsOnUiThread()
        {
            ShowSettings();
            if (_form != null && !_form.IsDisposed)
            {
                _form.BringToForegroundForced();
            }
        }

        public void ShowSettings()
        {
            if (_form == null || _form.IsDisposed)
            {
                _form = new WebViewSettingsForm(
                    _currentConfig,
                    _statusProvider,
                    _beginCaptureButton,
                    _cancelCaptureButton,
                    _rescanLogitech,
                    _logitechStatus,
                    GetLogitechNote,
                    OnConfigAppliedFromForm,
                    _debugSnapshotProvider,
                    _reprobeLogitechInPlace,
                    GetScanNotifySeq,
                    _profileManager,
                    _onProfileSwitched,
                    _gamingModeProvider,
                    _shipping);
            }
            if (!_form.Visible)
            {
                _form.Show();
            }
            if (_form.WindowState == FormWindowState.Minimized)
            {
                _form.WindowState = FormWindowState.Normal;
            }
            // Force real foreground activation + WebView2 focus on EVERY show, not just
            // the reopen-from-second-instance path. When Settings is opened from the
            // background tray process (first launch, tray double-click, shortcut), a
            // plain Activate()/BringToFront() does not reliably pull the window to the
            // foreground, so the hosted WebView2 never gains focus and silently drops
            // the first clicks -- the "nothing was clickable" report. BringToForeground-
            // Forced defeats the foreground lock (AttachThreadInput) and focuses the
            // WebView2 so clicks land immediately.
            _form.BringToForegroundForced();
            SyncTrayFromConfig();
        }

        // CRITICAL FIX (P0-6): marshal config mutation, disk Save(), broadcast, and
        // WebView push onto the UI thread via _uiMarshal so WH_MOUSE_LL / background
        // threads never do disk I/O or mutate _currentConfig.Buttons concurrently
        // with the UI thread.
        public void NotifyButtonCaptured(int buttonId, string displayName, ushort cid)
        {
            MethodInvoker work = delegate
            {
                if (_disposed) return;
                _currentConfig.EnsureButtonRemap(buttonId, cid, displayName);
                PersistAndBroadcast();
                if (_form != null && !_form.IsDisposed)
                {
                    _form.PushButtonCaptured(buttonId, displayName, cid);
                }
            };
            MarshalToUi(work);
        }

        public void NotifyDiscoveredButtons(DiscoveredCidButton[] buttons, string statusText)
        {
            Interlocked.Increment(ref _scanNotifySeq);
            DiscoveredCidButton[] captured = buttons;
            string capturedStatus = statusText;
            MethodInvoker work = delegate
            {
                if (_disposed) return;
                bool changed = false;
                if (captured != null)
                {
                    for (int i = 0; i < captured.Length; i++)
                    {
                        DiscoveredCidButton b = captured[i];
                        if (b == null)
                        {
                            continue;
                        }
                        if (_currentConfig.TryMergeDiscoveredButton(b.ButtonId, b.Cid, b.DisplayName))
                        {
                            changed = true;
                        }
                    }
                }
                _logitechNote = CleanLogitechNote(capturedStatus);
                if (changed)
                {
                    PersistAndBroadcast();
                }
                if (_form != null && !_form.IsDisposed)
                {
                    _form.PushScanResult(captured, _logitechNote);
                }
            };
            MarshalToUi(work);
        }

        private void MarshalToUi(MethodInvoker work)
        {
            if (work == null || _disposed) return;
            Control marshal = _uiMarshal;
            if (marshal != null && !marshal.IsDisposed && marshal.IsHandleCreated)
            {
                if (marshal.InvokeRequired)
                {
                    try { marshal.BeginInvoke(work); }
                    catch (Exception) { }
                    return;
                }
            }
            work();
        }

        public void NotifyLiveActivity(string summary)
        {
            int buttonId = MapActivityToButtonId(summary);
            if (_form != null && !_form.IsDisposed)
            {
                _form.PushLiveActivity(buttonId, summary);
            }
        }

        // Map a known live-activity label to a button id so the UI can flash the right
        // button. 0 means no specific button.
        private static int MapActivityToButtonId(string summary)
        {
            if (string.IsNullOrEmpty(summary))
            {
                return 0;
            }
            if (summary.IndexOf("Middle", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return 3;
            }
            // P1-10.1 fix: match both "Tilt Left" and "Tilt Wheel Left" (and Right).
            if (summary.IndexOf("Tilt", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (summary.IndexOf("Left", StringComparison.OrdinalIgnoreCase) >= 0) return 6;
                if (summary.IndexOf("Right", StringComparison.OrdinalIgnoreCase) >= 0) return 7;
            }
            if (summary.IndexOf("Back", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return 4;
            }
            if (summary.IndexOf("Forward", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return 5;
            }
            if (summary.IndexOf("Gesture", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return 8;
            }
            return 0;
        }

        // Strip parenthesized hex error codes (e.g. "(0x09)") from a Logitech scan
        // summary without truncating the rest of the human-readable sentence.
        internal static string CleanLogitechNote(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return "";
            }
            string s = raw.Replace("\r", " ").Replace("\n", " ").Trim();
            s = Regex.Replace(s, @"\s*\(0x[0-9A-Fa-f]+\)", "");
            s = Regex.Replace(s, @"\s{2,}", " ").Trim();
            return s;
        }

        // Invoked by the form whenever it applies config from the WebView so the tray
        // menu checkmarks stay in sync with the live config.
        private void OnConfigAppliedFromForm()
        {
            SyncTrayFromConfig();
        }

        // Exposed to the form so it can read the current clean Logitech note.
        private string GetLogitechNote()
        {
            return _logitechNote;
        }

        // Save the live config to disk and broadcast the change to the engine.
        private void PersistAndBroadcast()
        {
            try
            {
                _currentConfig.Save();
            }
            catch (Exception)
            {
            }
            MmfConfig.NotifyChanged(_currentConfig);
        }

        private void BuildTray()
        {
            _trayMenu = new ContextMenuStrip();

            _menuOpen = new ToolStripMenuItem("Open Settings\u2026");
            _menuOpen.Click += delegate { ShowSettings(); };

            _menuEnabled = new ToolStripMenuItem("Enabled");
            _menuEnabled.CheckOnClick = true;
            _menuEnabled.Checked = _currentConfig.Enabled;
            _menuEnabled.Click += delegate
            {
                _currentConfig.Enabled = _menuEnabled.Checked;
                PersistAndBroadcast();
                SyncTrayFromConfig();
                if (_form != null && !_form.IsDisposed)
                {
                    _form.PushState();
                }
            };

            _menuEnableScroll = new ToolStripMenuItem("Enable Smooth Scrolling");
            _menuEnableScroll.CheckOnClick = true;
            _menuEnableScroll.Checked = _currentConfig.EnableScroll;
            _menuEnableScroll.Click += delegate
            {
                _currentConfig.EnableScroll = _menuEnableScroll.Checked;
                PersistAndBroadcast();
                if (_form != null && !_form.IsDisposed)
                {
                    _form.PushState();
                }
            };

            _menuEnableButtons = new ToolStripMenuItem("Enable Button Remaps");
            _menuEnableButtons.CheckOnClick = true;
            _menuEnableButtons.Checked = _currentConfig.EnableButtons;
            _menuEnableButtons.Click += delegate
            {
                _currentConfig.EnableButtons = _menuEnableButtons.Checked;
                PersistAndBroadcast();
                if (_form != null && !_form.IsDisposed)
                {
                    _form.PushState();
                }
            };

            _menuGamingMode = new ToolStripMenuItem("Gaming Mode (Pause All)");
            _menuGamingMode.Checked = IsGamingModePaused();
            _menuGamingMode.Click += delegate
            {
                if (_toggleGamingMode != null)
                {
                    _toggleGamingMode();
                }
            };

            _menuProfiles = new ToolStripMenuItem("Profiles");
            _menuProfiles.DropDownOpening += delegate { RebuildProfilesTraySubmenu(); };

            _menuStartup = new ToolStripMenuItem("Start with Windows");
            _menuStartup.CheckOnClick = true;
            _menuStartup.Checked = _currentConfig.StartWithWindows;
            _menuStartup.Click += delegate
            {
                _currentConfig.StartWithWindows = _menuStartup.Checked;
                MmfConfig.SetStartWithWindows(_currentConfig.StartWithWindows, GetExePath());
                PersistAndBroadcast();
                if (_form != null && !_form.IsDisposed)
                {
                    _form.PushState();
                }
            };

            _menuCheckUpdates = new ToolStripMenuItem("Check for Updates...");
            _menuCheckUpdates.Click += delegate { OpenSettingsAndCheckUpdates(); };

            _menuQuit = new ToolStripMenuItem("Quit");
            _menuQuit.Click += delegate
            {
                if (_onExitRequested != null)
                {
                    _onExitRequested();
                }
            };

            _trayMenu.Items.Add(_menuOpen);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(_menuEnabled);
            _trayMenu.Items.Add(_menuEnableScroll);
            _trayMenu.Items.Add(_menuEnableButtons);
            _trayMenu.Items.Add(_menuGamingMode);
            _trayMenu.Items.Add(_menuProfiles);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(_menuStartup);
            _trayMenu.Items.Add(_menuCheckUpdates);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(_menuQuit);

            _trayActiveIcon = LoadEmbeddedIcon(TrayActiveIconResource, SystemInformation.SmallIconSize);
            if (_trayActiveIcon == null)
            {
                _trayActiveIcon = ExtractAssociatedIconSafe();
            }
            if (_trayActiveIcon == null)
            {
                _trayActiveIcon = EnsureFallbackTrayIcon();
            }

            _trayPausedIcon = LoadEmbeddedIcon(TrayPausedIconResource, SystemInformation.SmallIconSize);
            if (_trayPausedIcon == null)
            {
                _trayPausedIcon = _trayActiveIcon;
            }

            _trayIcon = new NotifyIcon();
            _trayIcon.Text = BuildTrayTooltip();
            Icon initialIcon = ResolveCurrentTrayIcon();
            if (initialIcon != null)
            {
                _trayIcon.Icon = initialIcon;
            }
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { ShowSettings(); };
        }

        private bool IsGamingModePaused()
        {
            Func<bool> fn = _gamingModeProvider;
            if (fn != null)
            {
                try { return fn(); }
                catch (Exception) { }
            }
            return false;
        }

        private string BuildTrayTooltip()
        {
            string prof = string.IsNullOrEmpty(_currentConfig.ActiveProfileName)
                ? ProfileManager.DefaultProfileName
                : _currentConfig.ActiveProfileName;
            string suffix = IsGamingModePaused()
                ? " [Gaming: Paused]"
                : (!_currentConfig.Enabled ? " [Off]" : "");
            string backendTag = "";
            if (_shipping != null && _shipping.GetActivePtpBackend != null)
            {
                try
                {
                    string b = _shipping.GetActivePtpBackend();
                    if (!string.IsNullOrEmpty(b))
                    {
                        if (string.Equals(b, "SyntheticTouchpad", StringComparison.OrdinalIgnoreCase)) backendTag = " [Zero-Driver]";
                        else if (string.Equals(b, "usbip-win2", StringComparison.OrdinalIgnoreCase)) backendTag = " [USB/IP]";
                        else if (string.Equals(b, "MmfVhfPtp", StringComparison.OrdinalIgnoreCase)) backendTag = " [VHF]";
                    }
                }
                catch (Exception) { }
            }
            string text = "Mac Mouse Fix (" + prof + ")" + backendTag + suffix;
            if (text.Length > 63)
            {
                text = "Mac Mouse Fix (" + prof + ")" + suffix;
            }
            if (text.Length > 63)
            {
                text = text.Substring(0, 60) + "...";
            }
            return text;
        }

        private void RebuildProfilesTraySubmenu()
        {
            if (_menuProfiles == null) return;
            _menuProfiles.DropDownItems.Clear();
            List<string> profiles = (_profileManager != null)
                ? _profileManager.ListProfiles()
                : new List<string>(new string[] { ProfileManager.DefaultProfileName });
            string active = string.IsNullOrEmpty(_currentConfig.ActiveProfileName)
                ? ProfileManager.DefaultProfileName
                : _currentConfig.ActiveProfileName;
            for (int i = 0; i < profiles.Count; i++)
            {
                string profName = profiles[i];
                ToolStripMenuItem item = new ToolStripMenuItem(profName);
                item.Checked = string.Equals(profName, active, StringComparison.OrdinalIgnoreCase);
                string capturedName = profName;
                item.Click += delegate { SwitchProfileFromTray(capturedName); };
                _menuProfiles.DropDownItems.Add(item);
            }
        }

        private void SwitchProfileFromTray(string profileName)
        {
            if (_profileManager == null) return;
            MmfConfig loaded;
            if (!_profileManager.LoadProfile(profileName, out loaded) || loaded == null)
            {
                return;
            }
            bool prevStartup = _currentConfig.StartWithWindows;
            string prevChannel = _currentConfig.UpdateChannel;
            bool prevAutoCheck = _currentConfig.AutoCheckUpdates;
            string prevAppcast = _currentConfig.CustomAppcastUrl;
            bool prevTelEnabled = _currentConfig.TelemetryEnabled;
            string prevTelEndpoint = _currentConfig.TelemetryEndpointUrl;
            _currentConfig.CopyFrom(loaded);
            _currentConfig.UpdateChannel = prevChannel;
            _currentConfig.AutoCheckUpdates = prevAutoCheck;
            _currentConfig.CustomAppcastUrl = prevAppcast;
            _currentConfig.TelemetryEnabled = prevTelEnabled;
            _currentConfig.TelemetryEndpointUrl = prevTelEndpoint;
            _currentConfig.ActiveProfileName = profileName;
            if (_currentConfig.StartWithWindows != prevStartup)
            {
                MmfConfig.SetStartWithWindows(_currentConfig.StartWithWindows, GetExePath());
            }
            PersistAndBroadcast();
            SyncTrayFromConfig();
            if (_onProfileSwitched != null)
            {
                try { _onProfileSwitched(profileName); }
                catch (Exception) { }
            }
            if (_form != null && !_form.IsDisposed)
            {
                _form.SyncThemeAndPushState();
            }
        }

        private void SyncTrayFromConfig()
        {
            if (_menuEnabled != null)
            {
                _menuEnabled.Checked = _currentConfig.Enabled;
            }
            if (_menuEnableScroll != null)
            {
                _menuEnableScroll.Checked = _currentConfig.EnableScroll;
            }
            if (_menuEnableButtons != null)
            {
                _menuEnableButtons.Checked = _currentConfig.EnableButtons;
            }
            if (_menuGamingMode != null)
            {
                _menuGamingMode.Checked = IsGamingModePaused();
            }
            if (_menuStartup != null)
            {
                _menuStartup.Checked = _currentConfig.StartWithWindows;
            }
            if (_trayIcon != null)
            {
                try { _trayIcon.Text = BuildTrayTooltip(); }
                catch (Exception) { }
                try
                {
                    Icon desired = ResolveCurrentTrayIcon();
                    if (desired != null && !object.ReferenceEquals(_trayIcon.Icon, desired))
                    {
                        _trayIcon.Icon = desired;
                    }
                }
                catch (Exception) { }
            }
        }

        private static string GetExePath()
        {
            try
            {
                Assembly asm = Assembly.GetEntryAssembly();
                if (asm == null)
                {
                    asm = Assembly.GetExecutingAssembly();
                }
                if (asm != null)
                {
                    return asm.Location;
                }
            }
            catch (Exception)
            {
            }
            return Application.ExecutablePath;
        }

        private Icon ResolveCurrentTrayIcon()
        {
            bool active = _currentConfig.Enabled && !IsGamingModePaused();
            Icon chosen = active ? _trayActiveIcon : _trayPausedIcon;
            if (chosen == null)
            {
                chosen = active ? _trayPausedIcon : _trayActiveIcon;
            }
            if (chosen == null)
            {
                chosen = EnsureFallbackTrayIcon();
            }
            return chosen;
        }

        private Icon EnsureFallbackTrayIcon()
        {
            if (_trayFallbackIcon == null)
            {
                _trayFallbackIcon = CreateMouseIcon();
            }
            return _trayFallbackIcon;
        }

        internal static Icon LoadEmbeddedIcon(string resourceName, Size preferredSize)
        {
            if (string.IsNullOrEmpty(resourceName))
            {
                return null;
            }
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream stream = asm.GetManifestResourceStream(resourceName))
                {
                    if (stream == null)
                    {
                        return null;
                    }
                    if (preferredSize.Width > 0 && preferredSize.Height > 0)
                    {
                        try
                        {
                            return new Icon(stream, preferredSize);
                        }
                        catch (Exception)
                        {
                            if (stream.CanSeek)
                            {
                                stream.Position = 0;
                            }
                        }
                    }
                    return new Icon(stream);
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static Icon LoadAppIcon()
        {
            Icon associated = ExtractAssociatedIconSafe();
            if (associated != null)
            {
                return associated;
            }
            return LoadEmbeddedIcon(TrayActiveIconResource, SystemInformation.IconSize);
        }

        private static Icon ExtractAssociatedIconSafe()
        {
            try
            {
                string exePath = Application.ExecutablePath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    return Icon.ExtractAssociatedIcon(exePath);
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        // Draw a minimal 16x16 vector mouse glyph and turn it into an Icon via GetHicon().
        // Kept only as a defensive fallback if embedded icon resources are unavailable.
        private Icon CreateMouseIcon()
        {
            Bitmap bmp = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                Rectangle body = new Rectangle(3, 1, 10, 14);
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(70, 70, 75)))
                {
                    g.FillEllipse(fill, body);
                }
                using (Pen outline = new Pen(Color.FromArgb(230, 230, 235), 1f))
                {
                    g.DrawEllipse(outline, body);
                    g.DrawLine(outline, 8, 1, 8, 7);
                }
                using (SolidBrush wheel = new SolidBrush(Color.FromArgb(120, 170, 255)))
                {
                    g.FillRectangle(wheel, 7, 3, 2, 4);
                }
            }

            IntPtr hicon = bmp.GetHicon();
            _iconHandle = hicon;
            Icon icon = Icon.FromHandle(hicon);
            bmp.Dispose();
            return icon;
        }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                _disposed = true;

                if (_form != null)
                {
                    try
                    {
                        if (!_form.IsDisposed)
                        {
                            _form.AllowRealClose();
                            _form.Close();
                        }
                    }
                    catch (Exception)
                    {
                    }
                    _form = null;
                }

                if (_uiMarshal != null)
                {
                    try { _uiMarshal.Dispose(); } catch (Exception) { }
                    _uiMarshal = null;
                }

                if (_trayIcon != null)
                {
                    try { _trayIcon.Icon = null; } catch (Exception) { }
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
                if (_trayMenu != null)
                {
                    _trayMenu.Dispose();
                    _trayMenu = null;
                }
                Icon activeIco = _trayActiveIcon;
                Icon pausedIco = _trayPausedIcon;
                Icon fallbackIco = _trayFallbackIcon;
                _trayActiveIcon = null;
                _trayPausedIcon = null;
                _trayFallbackIcon = null;
                if (activeIco != null)
                {
                    try { activeIco.Dispose(); } catch (Exception) { }
                }
                if (pausedIco != null && !object.ReferenceEquals(pausedIco, activeIco))
                {
                    try { pausedIco.Dispose(); } catch (Exception) { }
                }
                if (fallbackIco != null
                    && !object.ReferenceEquals(fallbackIco, activeIco)
                    && !object.ReferenceEquals(fallbackIco, pausedIco))
                {
                    try { fallbackIco.Dispose(); } catch (Exception) { }
                }
                if (_iconHandle != IntPtr.Zero)
                {
                    NativeMethods.DestroyIcon(_iconHandle);
                    _iconHandle = IntPtr.Zero;
                }
            }
            base.Dispose(disposing);
        }

        private static class NativeMethods
        {
            [DllImport("user32.dll", SetLastError = true)]
            public static extern bool DestroyIcon(IntPtr handle);
        }
    }

    // Thin WebView2-hosted settings window. All visible UI is HTML/JS from
    // MmfSettingsApp.html; this form only brokers the message bridge.
    public sealed class WebViewSettingsForm : Form
    {
        private readonly MmfConfig _currentConfig;
        private readonly Func<string> _statusProvider;
        private readonly Action<Action<int, ushort, string>> _beginCaptureButton;
        private readonly Action _cancelCaptureButton;
        private readonly Func<DiscoveredCidButton[]> _rescanLogitech;
        private readonly Func<string> _logitechStatus;
        private readonly Func<string> _logitechNoteProvider;
        private readonly Action _onConfigChanged;
        private readonly Func<Dictionary<string, object>> _debugSnapshotProvider;
        private readonly Action _reprobeLogitechInPlace;
        private readonly Func<int> _scanNotifySeqProvider;
        private readonly ProfileManager _profileManager;
        private readonly Action<string> _onProfileSwitched;
        private readonly Func<bool> _gamingModeProvider;
        private readonly ShippingHostServices _shipping;

        private WebView2 _webView;
        private Label _errorLabel;
        private Icon _windowIcon;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private System.Windows.Forms.Timer _debugTimer;
        private readonly InputDebugEntry[] _debugDrainBuf = new InputDebugEntry[64];
        private bool _debugStreamEnabled;
        private int _lastSnapshotPushTick;

        private bool _allowRealClose;
        private bool _captureArmed;
        private bool _webViewReady;
        private bool _darkMode;
        private bool _dpiSizeApplied;
        private volatile DriverSetupStatus _cachedDriverStatus;
        private readonly object _autoReopenLock = new object();
        private volatile bool _autoReopenUsbipTried;
        private volatile bool _autoReopenVhfTried;
        private volatile bool _autoReopenAutoTried;
        private string _lastExportedDiagnosticsPath;
        private string _pendingSelectTab;
        private string _pendingScrollTo;

        // Base window sizes defined at 96 DPI (100% scale). Scaled to the real
        // monitor DPI in OnShown via ApplyDpiScaledSize.
        private const int BaseClientWidth = 900;
        private const int BaseClientHeight = 680;
        private const int BaseMinWidth = 800;
        private const int BaseMinHeight = 580;

        // Dark / light chrome colors. Painted on the form (and set as the WebView2
        // default background) so there is ZERO white flash while WebView2 initializes.
        private static readonly Color DarkBack = Color.FromArgb(0x11, 0x12, 0x16);
        private static readonly Color LightBack = Color.FromArgb(0xF5, 0xF5, 0xF7);

        public WebViewSettingsForm(
            MmfConfig currentConfig,
            Func<string> statusProvider,
            Action<Action<int, ushort, string>> beginCaptureButton,
            Action cancelCaptureButton,
            Func<DiscoveredCidButton[]> rescanLogitech,
            Func<string> logitechStatus,
            Func<string> logitechNoteProvider,
            Action onConfigChanged,
            Func<Dictionary<string, object>> debugSnapshotProvider,
            Action reprobeLogitechInPlace,
            Func<int> scanNotifySeqProvider,
            ProfileManager profileManager,
            Action<string> onProfileSwitched,
            Func<bool> gamingModeProvider,
            ShippingHostServices shipping)
        {
            _currentConfig = currentConfig;
            _statusProvider = statusProvider;
            _beginCaptureButton = beginCaptureButton;
            _cancelCaptureButton = cancelCaptureButton;
            _rescanLogitech = rescanLogitech;
            _logitechStatus = logitechStatus;
            _logitechNoteProvider = logitechNoteProvider;
            _onConfigChanged = onConfigChanged;
            _debugSnapshotProvider = debugSnapshotProvider;
            _reprobeLogitechInPlace = reprobeLogitechInPlace;
            _scanNotifySeqProvider = scanNotifySeqProvider;
            _profileManager = profileManager != null ? profileManager : new ProfileManager();
            _onProfileSwitched = onProfileSwitched;
            _gamingModeProvider = gamingModeProvider;
            _shipping = shipping;
            _darkMode = _currentConfig.DarkMode;

            InitializeShell();
        }

        public void SelectTabAndScroll(string tabName, string scrollToId)
        {
            BeginInvokeSafe(delegate
            {
                if (!_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    _pendingSelectTab = tabName;
                    _pendingScrollTo = scrollToId;
                    return;
                }
                PostSelectTab(tabName, scrollToId);
            });
        }

        private void PostSelectTab(string tabName, string scrollToId)
        {
            if (string.IsNullOrEmpty(tabName)) return;
            Dictionary<string, object> p = new Dictionary<string, object>();
            p["type"] = "selectTab";
            p["tab"] = tabName;
            p["scrollTo"] = scrollToId == null ? "" : scrollToId;
            PostJson(p);
        }

        public void NotifyUpdateStatus(UpdateStatusSnapshot snap)
        {
            if (snap == null) return;
            UpdateStatusSnapshot copy = snap.Clone();
            BeginInvokeSafe(delegate
            {
                if (IsDisposed || !IsHandleCreated || !_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                Dictionary<string, object> payload = new Dictionary<string, object>();
                Dictionary<string, object> upd = copy.ToDictionary();
                upd["customAppcastUrl"] = _currentConfig.CustomAppcastUrl == null ? "" : _currentConfig.CustomAppcastUrl;
                payload["type"] = "updateStatus";
                payload["updateStatus"] = upd;
                PostJson(payload);
            });
        }

        public void SyncThemeAndPushState()
        {
            BeginInvokeSafe(delegate
            {
                _darkMode = _currentConfig.DarkMode;
                ApplyImmersiveChrome(_darkMode);
                if (_webView != null)
                {
                    _webView.DefaultBackgroundColor = _darkMode ? DarkBack : LightBack;
                }
                BackColor = _darkMode ? DarkBack : LightBack;
                PushState();
            });
        }

        private void InitializeShell()
        {
            // Keep Text ("Mac Mouse Fix") so the taskbar button, Alt+Tab, and UIA window
            // discovery (FindWindow / automation name) still work; the native title bar
            // itself is stripped by handling WM_NCCALCSIZE in WndProc. FormBorderStyle
            // stays Sizable so WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU
            // remain set, which keeps Aero Snap, taskbar maximize, and native drag intact.
            Text = "Mac Mouse Fix";
            _windowIcon = MmfTrayApp.LoadAppIcon();
            if (_windowIcon != null)
            {
                try { Icon = _windowIcon; } catch (Exception) { }
            }
            FormBorderStyle = FormBorderStyle.Sizable;
            // Sizes are declared at 96 DPI (100%). The process is per-monitor DPI
            // aware (set in Main via EnablePerMonitorDpiAwareness), so we scale the
            // window ourselves in OnShown (ApplyDpiScaledSize) from the real monitor
            // DPI and keep WinForms' own AutoScale OUT of it: AutoScaleMode.Dpi on a
            // frameless form (custom WM_NCCALCSIZE) races the per-monitor scaling and
            // can leave the Settings window never shown. None + explicit scaling is
            // the proven path: the card is crisp and 1:1 with the Per-Monitor-v2
            // WebView2 surface, and GetWindowRect reports true physical pixels.
            ClientSize = new Size(BaseClientWidth, BaseClientHeight);
            MinimumSize = new Size(BaseMinWidth, BaseMinHeight);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = _darkMode ? DarkBack : LightBack;
            // Repaint cleanly on resize so the frameless edges never flash native chrome.
            SetStyle(ControlStyles.ResizeRedraw, true);

            _webView = new WebView2();
            _webView.Dock = DockStyle.Fill;
            _webView.DefaultBackgroundColor = _darkMode ? DarkBack : LightBack;
            Controls.Add(_webView);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyImmersiveChrome(_darkMode);
        }

        private static Rectangle GetMonitorWorkArea(IntPtr hwnd)
        {
            IntPtr monitor = Win32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                Win32.MONITORINFO mi = new Win32.MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(Win32.MONITORINFO));
                if (Win32.GetMonitorInfo(monitor, ref mi))
                {
                    return Rectangle.FromLTRB(mi.rcWork.left, mi.rcWork.top, mi.rcWork.right, mi.rcWork.bottom);
                }
            }
            return Screen.FromHandle(hwnd).WorkingArea;
        }

        // Scale the outer window + minimum sizes from their 96-DPI base to the real
        // monitor DPI exactly once, now that the window is shown and associated
        // with its monitor (GetDpiForWindow is reliable here). Clamps outer bounds
        // strictly inside the monitor's working area (excluding the Windows Taskbar)
        // and uses Size/Bounds directly because WM_NCCALCSIZE collapses the frame to
        // 0px (setting ClientSize on a frameless Form adds phantom AdjustWindowRectEx
        // chrome that overflows behind the Taskbar at 200% DPI / 1440p).
        private void ApplyDpiScaledSize()
        {
            if (_dpiSizeApplied)
            {
                return;
            }
            _dpiSizeApplied = true;
            try
            {
                double dpi = 0.0;
                try { dpi = Win32.GetDpiForWindow(Handle); } catch (Exception) { dpi = 0.0; }
                if (dpi <= 0.0) { dpi = DeviceDpi; }
                double scale = dpi / 96.0;
                if (scale <= 0.0)
                {
                    scale = 1.0;
                }
                int minW = (int)Math.Round(BaseMinWidth * scale);
                int minH = (int)Math.Round(BaseMinHeight * scale);
                int winW = (int)Math.Round(BaseClientWidth * scale);
                int winH = (int)Math.Round(BaseClientHeight * scale);

                Rectangle wa = GetMonitorWorkArea(Handle);
                if (wa.Width > 0 && wa.Height > 0)
                {
                    int maxW = Math.Min(wa.Width, Math.Max(640, wa.Width - 24));
                    int maxH = Math.Min(wa.Height, Math.Max(480, wa.Height - 24));
                    if (minW > maxW) minW = maxW;
                    if (minH > maxH) minH = maxH;
                    if (winW > maxW) winW = maxW;
                    if (winH > maxH) winH = maxH;
                    if (winW < minW) winW = minW;
                    if (winH < minH) winH = minH;

                    MinimumSize = new Size(minW, minH);
                    if (WindowState == FormWindowState.Normal)
                    {
                        int x = wa.Left + Math.Max(0, (wa.Width - winW) / 2);
                        int y = wa.Top + Math.Max(0, (wa.Height - winH) / 2);
                        Bounds = new Rectangle(x, y, winW, winH);
                    }
                }
                else
                {
                    MinimumSize = new Size(minW, minH);
                    Size = new Size(winW, winH);
                    CenterToScreen();
                }
            }
            catch (Exception)
            {
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyDpiScaledSize();
            if (!_webViewReady && _errorLabel == null)
            {
                InitWebView();
            }
        }

        // Width of the invisible outer resize band (in client pixels) in normal mode.
        // WebView2 owns its child HWND and swallows mouse hits inside it, so the resize
        // grips live in this thin band handled by WM_NCHITTEST. Drops to 0 when maximized.
        private const int ResizeBorder = 6;

        // Frameless window plumbing: strip the non-client frame (WM_NCCALCSIZE), clamp
        // maximized bounds to the monitor work area (WM_GETMINMAXINFO), and reinstate
        // edge/corner resize hit-testing (WM_NCHITTEST) that WS_THICKFRAME would normally
        // provide through the now-collapsed frame.
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Win32.WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                HandleNcCalcSize(ref m);
                return;
            }
            if (m.Msg == Win32.WM_GETMINMAXINFO)
            {
                HandleGetMinMaxInfo(ref m);
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == Win32.WM_NCHITTEST)
            {
                IntPtr ht = HandleNcHitTest(ref m);
                if (ht != IntPtr.Zero)
                {
                    m.Result = ht;
                    return;
                }
            }
            if (m.Msg == Win32.WM_DPICHANGED)
            {
                HandleDpiChanged(ref m);
                return;
            }
            base.WndProc(ref m);
        }

        // P2-4d fix: rescale MinimumSize and apply the OS-suggested physical bounds
        // when moving between monitors with different DPI scaling.
        private void HandleDpiChanged(ref Message m)
        {
            try
            {
                int newDpi = unchecked((int)m.WParam.ToInt64()) & 0xFFFF;
                Win32.RECT suggested = new Win32.RECT();
                bool hasSuggested = (m.LParam != IntPtr.Zero);
                if (hasSuggested)
                {
                    suggested = (Win32.RECT)Marshal.PtrToStructure(m.LParam, typeof(Win32.RECT));
                }
                if (newDpi >= 72)
                {
                    double scale = newDpi / 96.0;
                    int minW = (int)Math.Round(BaseMinWidth * scale);
                    int minH = (int)Math.Round(BaseMinHeight * scale);
                    Rectangle wa = hasSuggested
                        ? Screen.FromRectangle(new Rectangle(
                            suggested.left,
                            suggested.top,
                            Math.Max(1, suggested.right - suggested.left),
                            Math.Max(1, suggested.bottom - suggested.top))).WorkingArea
                        : Screen.FromHandle(Handle).WorkingArea;
                    if (wa.Width > 0 && wa.Height > 0)
                    {
                        int maxW = Math.Min(wa.Width, Math.Max(640, wa.Width - 24));
                        int maxH = Math.Min(wa.Height, Math.Max(480, wa.Height - 24));
                        if (minW > maxW) minW = maxW;
                        if (minH > maxH) minH = maxH;
                    }
                    MinimumSize = new Size(minW, minH);
                }
                if (hasSuggested)
                {
                    Win32.SetWindowPos(
                        Handle,
                        IntPtr.Zero,
                        suggested.left,
                        suggested.top,
                        suggested.right - suggested.left,
                        suggested.bottom - suggested.top,
                        Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
                }
            }
            catch (Exception)
            {
            }
            m.Result = IntPtr.Zero;
        }

        // Collapse the non-client frame to nothing so there is no native title bar or
        // thick border. When maximized, pin the client RECT to the monitor work area so
        // the window never clips behind the taskbar or spills onto another monitor.
        private void HandleNcCalcSize(ref Message m)
        {
            // Use the live WS_MAXIMIZE bit (IsZoomed), not WindowState, because the
            // maximize WM_NCCALCSIZE arrives before WindowState flips. Without this the
            // clamp is skipped mid-transition and DefWindowProc's inflated rect overhangs
            // the work area by (cxFrame + cxPaddedBorder) on every side (+16px/side,
            // +32px total at 200% DPI). Pinning rgrc0 to mi.rcWork gives 0px overhang.
            if (Win32.IsZoomed(Handle))
            {
                IntPtr monitor = Win32.MonitorFromWindow(Handle, Win32.MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    Win32.MONITORINFO mi = new Win32.MONITORINFO();
                    mi.cbSize = Marshal.SizeOf(typeof(Win32.MONITORINFO));
                    if (Win32.GetMonitorInfo(monitor, ref mi))
                    {
                        Win32.NCCALCSIZE_PARAMS p =
                            (Win32.NCCALCSIZE_PARAMS)Marshal.PtrToStructure(m.LParam, typeof(Win32.NCCALCSIZE_PARAMS));
                        p.rgrc0 = mi.rcWork;
                        Marshal.StructureToPtr(p, m.LParam, false);
                    }
                }
            }
            // Returning 0 keeps the proposed client rect (full window rect in normal
            // mode, work area when maximized) as the client area: no frame at all.
            m.Result = IntPtr.Zero;
        }

        // Clamp the maximized size and position to the monitor work area so a maximized
        // frameless window is taskbar-safe and DPI-correct instead of covering the whole
        // monitor. Also carry the MinimumSize through so WS_THICKFRAME resize respects it.
        private void HandleGetMinMaxInfo(ref Message m)
        {
            IntPtr monitor = Win32.MonitorFromWindow(Handle, Win32.MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero)
            {
                return;
            }
            Win32.MONITORINFO mi = new Win32.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Win32.MONITORINFO));
            if (!Win32.GetMonitorInfo(monitor, ref mi))
            {
                return;
            }
            Win32.MINMAXINFO mmi =
                (Win32.MINMAXINFO)Marshal.PtrToStructure(m.LParam, typeof(Win32.MINMAXINFO));
            mmi.ptMaxPosition.x = mi.rcWork.left - mi.rcMonitor.left;
            mmi.ptMaxPosition.y = mi.rcWork.top - mi.rcMonitor.top;
            mmi.ptMaxSize.x = mi.rcWork.right - mi.rcWork.left;
            mmi.ptMaxSize.y = mi.rcWork.bottom - mi.rcWork.top;
            mmi.ptMinTrackSize.x = MinimumSize.Width;
            mmi.ptMinTrackSize.y = MinimumSize.Height;
            Marshal.StructureToPtr(mmi, m.LParam, false);
        }

        // Reinstate the resize grips the collapsed frame removed. Returns IntPtr.Zero
        // when the point isn't on an edge so WndProc falls through to the default
        // client-area hit-test. No resize while maximized.
        private IntPtr HandleNcHitTest(ref Message m)
        {
            if (WindowState == FormWindowState.Maximized)
            {
                return IntPtr.Zero;
            }
            // P0-10 fix: on x64, negative screen Y packs into 0x00000000FFFFxxxx
            // (> Int32.MaxValue), so m.LParam.ToInt32() throws OverflowException.
            int lp = unchecked((int)m.LParam.ToInt64());
            int screenX = (short)(lp & 0xFFFF);
            int screenY = (short)((lp >> 16) & 0xFFFF);
            Point client = PointToClient(new Point(screenX, screenY));
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int b = ResizeBorder;

            bool left = client.X <= b;
            bool right = client.X >= w - b;
            bool top = client.Y <= b;
            bool bottom = client.Y >= h - b;

            if (top && left) { return new IntPtr(Win32.HTTOPLEFT); }
            if (top && right) { return new IntPtr(Win32.HTTOPRIGHT); }
            if (bottom && left) { return new IntPtr(Win32.HTBOTTOMLEFT); }
            if (bottom && right) { return new IntPtr(Win32.HTBOTTOMRIGHT); }
            if (left) { return new IntPtr(Win32.HTLEFT); }
            if (right) { return new IntPtr(Win32.HTRIGHT); }
            if (top) { return new IntPtr(Win32.HTTOP); }
            if (bottom) { return new IntPtr(Win32.HTBOTTOM); }
            return IntPtr.Zero;
        }

        // async void is valid in C# 5 (.NET 4.5+). Bootstraps the WebView2 environment
        // from a private user-data folder, applies native-feel settings, wires the
        // message bridge, and loads the HTML. Any failure shows a clean error label.
        private async void InitWebView()
        {
            try
            {
                string userDataFolder = Path.Combine(
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "MacMouseFix"),
                    "WebView2");
                if (!Directory.Exists(userDataFolder))
                {
                    Directory.CreateDirectory(userDataFolder);
                }

                // Force the Chromium renderer to build its full accessibility tree so
                // the WebView2 DOM (buttons, checkboxes, edit boxes) is exposed to UI
                // Automation. Without --force-renderer-accessibility the renderer only
                // builds the a11y tree lazily when a real AT attaches, so headless UIA
                // probing (and the SendInput E2E suite) sees an empty document and real
                // clicks have no named targets to aim at.
                // The shipped Microsoft.Web.WebView2.Core.dll 1.0.2903.40 exposes no
                // parameterless or single-string CoreWebView2EnvironmentOptions
                // constructor (only the 5- and 7-arg overloads whose first parameter
                // IS additionalBrowserArguments), so build it with the 5-arg form.
                // --force-renderer-accessibility is passed straight through to the
                // Chromium renderer, which forces the full accessibility tree so UIA
                // (and the SendInput E2E suite) can see the WebView2 DOM controls.
                CoreWebView2EnvironmentOptions envOpts = new CoreWebView2EnvironmentOptions(
                    "--force-renderer-accessibility", null, null, false, null);
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, envOpts);
                await _webView.EnsureCoreWebView2Async(env);

                CoreWebView2Settings settings = _webView.CoreWebView2.Settings;
                settings.AreDefaultContextMenusEnabled = false;
                settings.AreDevToolsEnabled = false;
                settings.IsZoomControlEnabled = false;
                settings.IsStatusBarEnabled = false;
                settings.AreBrowserAcceleratorKeysEnabled = false;

                _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;

                string htmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MmfSettingsApp.html");
                string html = File.ReadAllText(htmlPath, Encoding.UTF8);
                // NavigateToString avoids file:// CORS entirely.
                _webView.CoreWebView2.NavigateToString(html);

                _webViewReady = true;
            }
            catch (Exception ex)
            {
                // Surface the failure in bridge_live.log too; the WinForms error label
                // alone is invisible to headless/automated verification.
                Console.WriteLine(string.Format(
                    "[{0:HH:mm:ss.fff}] WebView2 init FAILED: {1}",
                    DateTime.Now, ex.Message));
                ShowInitError(ex.Message);
            }
        }

        private void ShowInitError(string message)
        {
            if (_webView != null)
            {
                _webView.Visible = false;
            }
            if (_errorLabel == null)
            {
                _errorLabel = new Label();
                _errorLabel.Dock = DockStyle.Fill;
                _errorLabel.TextAlign = ContentAlignment.MiddleCenter;
                _errorLabel.Font = new Font("Segoe UI", 10f);
                _errorLabel.ForeColor = _darkMode ? Color.FromArgb(0xE6, 0xE6, 0xEA) : Color.FromArgb(0x1A, 0x1A, 0x1E);
                _errorLabel.BackColor = _darkMode ? DarkBack : LightBack;
                _errorLabel.Padding = new Padding(32);
                Controls.Add(_errorLabel);
                _errorLabel.BringToFront();
            }
            _errorLabel.Text = "WebView2 failed to start.\r\n\r\n" + message
                + "\r\n\r\nInstall the Microsoft Edge WebView2 Runtime and restart.";
        }

        // ---- Web -> Host message bridge ----

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string raw;
            try
            {
                raw = e.TryGetWebMessageAsString();
            }
            catch (Exception)
            {
                raw = null;
            }
            if (string.IsNullOrEmpty(raw))
            {
                return;
            }

            Dictionary<string, object> msg;
            try
            {
                msg = _json.Deserialize<Dictionary<string, object>>(raw);
            }
            catch (Exception)
            {
                return;
            }
            if (msg == null || !msg.ContainsKey("type"))
            {
                return;
            }

            string type = Convert.ToString(msg["type"], CultureInfo.InvariantCulture);
            if (string.Equals(type, "ready", StringComparison.Ordinal))
            {
                PushState();
                RefreshDriverStatusAsync();
                if (!string.IsNullOrEmpty(_pendingSelectTab))
                {
                    string pendingTab = _pendingSelectTab;
                    string pendingScroll = _pendingScrollTo;
                    _pendingSelectTab = null;
                    _pendingScrollTo = null;
                    PostSelectTab(pendingTab, pendingScroll);
                }
            }
            else if (string.Equals(type, "updateConfig", StringComparison.Ordinal))
            {
                HandleUpdateConfig(msg);
            }
            else if (string.Equals(type, "setCapture", StringComparison.Ordinal))
            {
                HandleSetCapture(msg);
            }
            else if (string.Equals(type, "rescanLogitech", StringComparison.Ordinal))
            {
                HandleRescanLogitech();
            }
            else if (string.Equals(type, "restoreDefaults", StringComparison.Ordinal))
            {
                HandleRestoreDefaults();
            }
            else if (string.Equals(type, "hideToTray", StringComparison.Ordinal))
            {
                HideToTray();
            }
            else if (string.Equals(type, "openConfigFolder", StringComparison.Ordinal))
            {
                HandleOpenConfigFolder();
            }
            else if (string.Equals(type, "windowMinimize", StringComparison.Ordinal))
            {
                WindowState = FormWindowState.Minimized;
            }
            else if (string.Equals(type, "windowMaximize", StringComparison.Ordinal))
            {
                ToggleMaximize();
            }
            else if (string.Equals(type, "windowClose", StringComparison.Ordinal))
            {
                // Custom Close behaves exactly like the legacy hide-to-tray: the tray
                // app keeps running, capture is disarmed, the window just hides.
                HideToTray();
            }
            else if (string.Equals(type, "windowDrag", StringComparison.Ordinal))
            {
                StartNativeDrag();
            }
            else if (string.Equals(type, "setDebugStream", StringComparison.Ordinal))
            {
                SetDebugStreamEnabled(GetBool(msg, "enabled", false));
            }
            else if (string.Equals(type, "clearDebugStream", StringComparison.Ordinal))
            {
                InputDebugStream.Clear();
                PushDebugBatch(true);
            }
            else if (string.Equals(type, "reprobeLogitech", StringComparison.Ordinal))
            {
                if (_reprobeLogitechInPlace != null)
                {
                    _reprobeLogitechInPlace();
                }
                else
                {
                    HandleRescanLogitech();
                }
            }
            else if (string.Equals(type, "restoreDefaultModifiers", StringComparison.Ordinal))
            {
                _currentConfig.RestoreDefaultScrollModifiers();
                SaveAndBroadcast();
                PushState();
            }
            else if (string.Equals(type, "getRunningApps", StringComparison.Ordinal))
            {
                HandleGetRunningApps();
            }
            else if (string.Equals(type, "listProfiles", StringComparison.Ordinal))
            {
                PushProfilesList(true, "");
            }
            else if (string.Equals(type, "switchProfile", StringComparison.Ordinal))
            {
                HandleSwitchProfile(msg);
            }
            else if (string.Equals(type, "saveProfile", StringComparison.Ordinal))
            {
                HandleSaveProfile(msg);
            }
            else if (string.Equals(type, "duplicateProfile", StringComparison.Ordinal))
            {
                HandleDuplicateProfile(msg);
            }
            else if (string.Equals(type, "renameProfile", StringComparison.Ordinal))
            {
                HandleRenameProfile(msg);
            }
            else if (string.Equals(type, "deleteProfile", StringComparison.Ordinal))
            {
                HandleDeleteProfile(msg);
            }
            else if (string.Equals(type, "exportConfigJson", StringComparison.Ordinal))
            {
                HandleExportConfigJson(msg);
            }
            else if (string.Equals(type, "importConfigJson", StringComparison.Ordinal))
            {
                HandleImportConfigJson(msg);
            }
            else if (string.Equals(type, "checkForUpdates", StringComparison.Ordinal))
            {
                HandleCheckForUpdates();
            }
            else if (string.Equals(type, "downloadUpdate", StringComparison.Ordinal)
                || string.Equals(type, "installUpdate", StringComparison.Ordinal))
            {
                HandleDownloadOrInstallUpdate();
            }
            else if (string.Equals(type, "cancelUpdate", StringComparison.Ordinal))
            {
                HandleCancelUpdate();
            }
            else if (string.Equals(type, "setUpdateChannel", StringComparison.Ordinal))
            {
                HandleSetUpdateChannel(msg);
            }
            else if (string.Equals(type, "setAutoCheckUpdates", StringComparison.Ordinal))
            {
                HandleSetAutoCheckUpdates(msg);
            }
            else if (string.Equals(type, "setCustomAppcastUrl", StringComparison.Ordinal))
            {
                HandleSetCustomAppcastUrl(msg);
            }
            else if (string.Equals(type, "setTelemetryEnabled", StringComparison.Ordinal))
            {
                HandleSetTelemetryEnabled(msg);
            }
            else if (string.Equals(type, "setTelemetryEndpoint", StringComparison.Ordinal))
            {
                HandleSetTelemetryEndpoint(msg);
            }
            else if (string.Equals(type, "copyTelemetryUuid", StringComparison.Ordinal))
            {
                HandleCopyTelemetryUuid();
            }
            else if (string.Equals(type, "sendTestTelemetry", StringComparison.Ordinal))
            {
                HandleSendTestTelemetry();
            }
            else if (string.Equals(type, "exportDiagnostics", StringComparison.Ordinal))
            {
                HandleExportDiagnostics();
            }
            else if (string.Equals(type, "revealDiagnosticsZip", StringComparison.Ordinal))
            {
                HandleRevealDiagnosticsZip();
            }
            else if (string.Equals(type, "refreshDriverStatus", StringComparison.Ordinal))
            {
                RefreshDriverStatusAsync();
            }
            else if (string.Equals(type, "installDriverElevated", StringComparison.Ordinal))
            {
                HandleInstallDriverElevated();
            }
            else if (string.Equals(type, "installUsbipDriverElevated", StringComparison.Ordinal))
            {
                HandleInstallUsbipDriverElevated();
            }
            else if (string.Equals(type, "enableTestModeElevated", StringComparison.Ordinal))
            {
                HandleEnableTestModeElevated(msg);
            }
            else if (string.Equals(type, "forceReopenPtpBackend", StringComparison.Ordinal)
                || string.Equals(type, "switchPtpBackend", StringComparison.Ordinal))
            {
                HandleForceReopenPtpBackend(msg);
            }
        }

        private void HandleCheckForUpdates()
        {
            if (_shipping != null && _shipping.CheckForUpdates != null)
            {
                _shipping.CheckForUpdates(true);
            }
            else
            {
                PushUpdateStatusSnapshot();
            }
        }

        private void HandleDownloadOrInstallUpdate()
        {
            if (_shipping != null && _shipping.DownloadAndInstallUpdate != null)
            {
                _shipping.DownloadAndInstallUpdate();
            }
        }

        private void HandleCancelUpdate()
        {
            if (_shipping != null && _shipping.CancelUpdateDownload != null)
            {
                _shipping.CancelUpdateDownload();
            }
        }

        private void HandleSetUpdateChannel(Dictionary<string, object> msg)
        {
            string ch = MmfConfig.NormalizeUpdateChannel(GetString(msg, "channel", "stable"));
            _currentConfig.UpdateChannel = ch;
            if (_shipping != null && _shipping.ApplyUpdateConfig != null)
            {
                _shipping.ApplyUpdateConfig(_currentConfig, true);
            }
            SaveAndBroadcast();
            PushUpdateStatusSnapshot();
        }

        private void HandleSetAutoCheckUpdates(Dictionary<string, object> msg)
        {
            bool enabled = GetBool(msg, "enabled", true);
            _currentConfig.AutoCheckUpdates = enabled;
            if (_shipping != null && _shipping.ApplyUpdateConfig != null)
            {
                _shipping.ApplyUpdateConfig(_currentConfig, false);
            }
            SaveAndBroadcast();
            PushUpdateStatusSnapshot();
        }

        private void HandleSetCustomAppcastUrl(Dictionary<string, object> msg)
        {
            string url = GetString(msg, "url", "").Trim();
            if (!IsValidHttpsOrLoopbackUrl(url))
            {
                PushSimpleFeedback("updateFeedback", false, "Update feed URL must start with https:// (or http://127.0.0.1 for local tests).");
                return;
            }
            _currentConfig.CustomAppcastUrl = url;
            if (_shipping != null && _shipping.ApplyUpdateConfig != null)
            {
                _shipping.ApplyUpdateConfig(_currentConfig, false);
            }
            SaveAndBroadcast();
            PushUpdateStatusSnapshot();
            PushSimpleFeedback("updateFeedback", true,
                string.IsNullOrEmpty(url) ? "Custom update feed URL cleared." : "Custom update feed URL saved.");
        }

        private void HandleSetTelemetryEnabled(Dictionary<string, object> msg)
        {
            bool enabled = GetBool(msg, "enabled", true);
            _currentConfig.TelemetryEnabled = enabled;
            if (_shipping != null && _shipping.ApplyTelemetryConfig != null)
            {
                _shipping.ApplyTelemetryConfig(_currentConfig);
            }
            SaveAndBroadcast();
            PushTelemetryStatusSnapshot();
        }

        private void HandleSetTelemetryEndpoint(Dictionary<string, object> msg)
        {
            string url = GetString(msg, "url", "").Trim();
            if (!IsValidHttpsOrLoopbackUrl(url))
            {
                PushSimpleFeedback("telemetryFeedback", false, "Telemetry endpoint URL must start with https:// (or http://127.0.0.1 for local tests).");
                return;
            }
            _currentConfig.TelemetryEndpointUrl = url;
            if (_shipping != null && _shipping.ApplyTelemetryConfig != null)
            {
                _shipping.ApplyTelemetryConfig(_currentConfig);
            }
            SaveAndBroadcast();
            PushTelemetryStatusSnapshot();
            PushSimpleFeedback("telemetryFeedback", true,
                string.IsNullOrEmpty(url) ? "Telemetry endpoint cleared." : "Telemetry endpoint URL saved.");
        }

        private void HandleCopyTelemetryUuid()
        {
            Dictionary<string, object> tel = BuildTelemetryStatusDict();
            string uuid = GetString(tel, "uuid", "");
            if (string.IsNullOrEmpty(uuid))
            {
                PushSimpleFeedback("telemetryFeedback", false, "Telemetry is disabled; no Device ID is active.");
                return;
            }
            try
            {
                Clipboard.SetText(uuid);
                PushSimpleFeedback("telemetryFeedback", true, "Anonymous Device ID copied to clipboard.");
            }
            catch (Exception ex)
            {
                PushSimpleFeedback("telemetryFeedback", false, "Failed to copy Device ID: " + ex.Message);
            }
        }

        private void HandleSendTestTelemetry()
        {
            if (_shipping == null || _shipping.SendTestTelemetry == null)
            {
                PushSimpleFeedback("telemetryFeedback", false, "Telemetry service is unavailable.");
                return;
            }
            _shipping.SendTestTelemetry(delegate(bool ok, string detail)
            {
                BeginInvokeSafe(delegate
                {
                    PushTelemetryStatusSnapshot();
                    string message = !string.IsNullOrEmpty(detail)
                        ? detail
                        : (ok ? "Test telemetry event delivered." : "Test telemetry event failed.");
                    PushSimpleFeedback("telemetryFeedback", ok, message);
                });
            });
        }

        private void HandleExportDiagnostics()
        {
            string destPath = "";
            try
            {
                using (SaveFileDialog dlg = new SaveFileDialog())
                {
                    dlg.Title = "Export Redacted Diagnostics (.zip)";
                    dlg.Filter = "ZIP archive (*.zip)|*.zip|All files (*.*)|*.*";
                    string desktop = "";
                    try { desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }
                    catch (Exception) { desktop = ""; }
                    if (!string.IsNullOrEmpty(desktop) && Directory.Exists(desktop))
                    {
                        dlg.InitialDirectory = desktop;
                    }
                    dlg.FileName = "MacMouseFix-Diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip";
                    if (dlg.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(dlg.FileName))
                    {
                        return;
                    }
                    destPath = dlg.FileName;
                }
            }
            catch (Exception ex)
            {
                PushDiagnosticsResult(false, "", 0, "Could not open Save dialog: " + ex.Message);
                return;
            }

            string capturedPath = destPath;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = "";
                bool ok = false;
                long sizeBytes = 0;
                try
                {
                    if (_shipping != null && _shipping.ExportDiagnosticsZip != null)
                    {
                        ok = _shipping.ExportDiagnosticsZip(capturedPath, out err);
                    }
                    else
                    {
                        DriverSetupStatus drv = DriverSetupHelper.Probe(false, AppDomain.CurrentDomain.BaseDirectory);
                        ok = DiagnosticsExporter.ExportToZip(
                            capturedPath,
                            MmfConfig.AppVersion,
                            MmfConfig.ConfigPath,
                            _profileManager.ProfilesDirectory,
                            ScrollDebugLog.LogDir,
                            drv,
                            null,
                            _currentConfig.ActiveProfileName,
                            out err);
                    }
                    if (ok && File.Exists(capturedPath))
                    {
                        FileInfo fi = new FileInfo(capturedPath);
                        sizeBytes = fi.Length;
                    }
                }
                catch (Exception ex)
                {
                    ok = false;
                    err = ex.Message;
                }

                bool finalOk = ok;
                long finalSize = sizeBytes;
                string finalErr = err;
                BeginInvokeSafe(delegate
                {
                    if (finalOk)
                    {
                        _lastExportedDiagnosticsPath = capturedPath;
                        PushDiagnosticsResult(true, capturedPath, finalSize,
                            "Exported redacted diagnostics (" + FormatByteSize(finalSize) + ").");
                    }
                    else
                    {
                        PushDiagnosticsResult(false, "", 0,
                            string.IsNullOrEmpty(finalErr) ? "Diagnostics export failed." : finalErr);
                    }
                });
            });
        }

        private void HandleRevealDiagnosticsZip()
        {
            string path = _lastExportedDiagnosticsPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            catch (Exception)
            {
            }
        }

        private void MarkAutoReopenTried(string backend)
        {
            string norm = MmfConfig.NormalizePtpBackend(backend);
            lock (_autoReopenLock)
            {
                _autoReopenUsbipTried = string.Equals(norm, "usbip", StringComparison.OrdinalIgnoreCase);
                _autoReopenVhfTried = string.Equals(norm, "vhf", StringComparison.OrdinalIgnoreCase);
                _autoReopenAutoTried = string.Equals(norm, "auto", StringComparison.OrdinalIgnoreCase);
            }
        }

        private void InvokeForceReopenPtpBackendSync(string backend)
        {
            ShippingHostServices svc = _shipping;
            if (svc == null || svc.ForceReopenPtpBackend == null)
            {
                return;
            }
            string req = MmfConfig.NormalizePtpBackend(backend);
            try
            {
                svc.ForceReopenPtpBackend(req);
            }
            catch (Exception)
            {
            }
        }

        private void HandleForceReopenPtpBackend(Dictionary<string, object> msg)
        {
            string requested = MmfConfig.NormalizePtpBackend(GetString(msg, "backend", _currentConfig.PtpBackend));
            bool changed = !string.Equals(MmfConfig.NormalizePtpBackend(_currentConfig.PtpBackend), requested, StringComparison.OrdinalIgnoreCase);
            _currentConfig.PtpBackend = requested;
            if (_shipping != null && _shipping.ForceReopenPtpBackend != null)
            {
                MarkAutoReopenTried(requested);
                // Invoke synchronously BEFORE SaveAndBroadcast() (ForceReopenPtpBackend
                // only locks _ptpDesiredLock and queues DrainPtpBackendSwitches) so
                // SaveAndBroadcast() -> ConfigChanged -> RequestPtpBackendSwitchAsync(requested, false)
                // coalesces cleanly with zero duplicate teardown/reopen.
                InvokeForceReopenPtpBackendSync(requested);
                if (changed)
                {
                    SaveAndBroadcast();
                }
            }
            else
            {
                lock (_autoReopenLock)
                {
                    _autoReopenUsbipTried = false;
                    _autoReopenVhfTried = false;
                    _autoReopenAutoTried = false;
                }
                SaveAndBroadcast();
                RefreshDriverStatusAsync();
            }
        }

        private static string GetInstallerLogPath(string fileName)
        {
            try
            {
                return Path.Combine(Path.GetTempPath(), fileName);
            }
            catch (Exception)
            {
                return "%TEMP%\\" + fileName;
            }
        }

        private void WaitForElevatedInstallerOnWorker(
            System.Diagnostics.Process proc,
            bool ok,
            string launchError,
            string fallbackLaunchError,
            string inProgressMsg,
            string launchedNoProcMsg,
            string successMsg,
            string logFileName,
            string reopenBackendCheck,
            bool refreshAfterSuccess)
        {
            if (!ok)
            {
                string errMsg = string.IsNullOrEmpty(launchError) ? fallbackLaunchError : launchError;
                BeginInvokeSafe(delegate
                {
                    PushSimpleFeedback("driverActionResult", false, errMsg);
                });
                return;
            }

            if (proc == null)
            {
                BeginInvokeSafe(delegate
                {
                    PushSimpleFeedback("driverActionResult", true, launchedNoProcMsg);
                });
                if (refreshAfterSuccess)
                {
                    RefreshDriverStatusOnWorker();
                }
                return;
            }

            string logPath = GetInstallerLogPath(logFileName);
            using (proc)
            {
                BeginInvokeSafe(delegate
                {
                    PushSimpleFeedback("driverActionResult", true, inProgressMsg);
                });

                bool exited = false;
                int exitCode = -1;
                string waitError = null;
                try
                {
                    int waitedMs = 0;
                    const int MaxWaitMs = 90000;
                    const int PollSliceMs = 500;
                    while (!IsDisposed && waitedMs < MaxWaitMs)
                    {
                        if (proc.WaitForExit(PollSliceMs))
                        {
                            exited = true;
                            break;
                        }
                        waitedMs += PollSliceMs;
                    }
                    if (IsDisposed)
                    {
                        return;
                    }
                    if (exited)
                    {
                        exitCode = proc.ExitCode;
                    }
                }
                catch (Exception ex)
                {
                    waitError = ex.Message;
                }

                if (IsDisposed)
                {
                    return;
                }

                if (!string.IsNullOrEmpty(waitError))
                {
                    string msg = "Elevated setup error: " + waitError + ". Check log: " + logPath;
                    BeginInvokeSafe(delegate
                    {
                        PushSimpleFeedback("driverActionResult", false, msg);
                    });
                    RefreshDriverStatusOnWorker();
                    return;
                }

                if (!exited)
                {
                    string msg = "Elevated setup timed out after 90 seconds. Check log: " + logPath;
                    BeginInvokeSafe(delegate
                    {
                        PushSimpleFeedback("driverActionResult", false, msg);
                    });
                    RefreshDriverStatusOnWorker();
                    return;
                }

                if (exitCode != 0)
                {
                    string msg = "Elevated setup failed (exit code "
                        + exitCode.ToString(CultureInfo.InvariantCulture)
                        + "). Check log: " + logPath;
                    BeginInvokeSafe(delegate
                    {
                        PushSimpleFeedback("driverActionResult", false, msg);
                    });
                    RefreshDriverStatusOnWorker();
                    return;
                }

                if (!string.IsNullOrEmpty(reopenBackendCheck))
                {
                    string curBackend = MmfConfig.NormalizePtpBackend(_currentConfig.PtpBackend);
                    if (string.Equals(curBackend, reopenBackendCheck, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(curBackend, "auto", StringComparison.OrdinalIgnoreCase))
                    {
                        if (_shipping != null && _shipping.ForceReopenPtpBackend != null)
                        {
                            // Mark auto-reopen already triggered right BEFORE calling
                            // ForceReopenPtpBackend so the immediately following
                            // RefreshDriverStatusOnWorker() does not queue a duplicate reopen.
                            lock (_autoReopenLock)
                            {
                                if (string.Equals(reopenBackendCheck, "usbip", StringComparison.OrdinalIgnoreCase))
                                {
                                    _autoReopenUsbipTried = true;
                                }
                                else if (string.Equals(reopenBackendCheck, "vhf", StringComparison.OrdinalIgnoreCase))
                                {
                                    _autoReopenVhfTried = true;
                                }
                                if (string.Equals(curBackend, "auto", StringComparison.OrdinalIgnoreCase))
                                {
                                    _autoReopenAutoTried = true;
                                }
                            }
                            try { _shipping.ForceReopenPtpBackend(curBackend); }
                            catch (Exception) { }
                        }
                    }
                }

                BeginInvokeSafe(delegate
                {
                    PushSimpleFeedback("driverActionResult", true, successMsg);
                });
                if (refreshAfterSuccess)
                {
                    RefreshDriverStatusOnWorker();
                }
            }
        }

        private void HandleInstallDriverElevated()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = "";
                bool ok = false;
                System.Diagnostics.Process proc = null;
                try
                {
                    if (_shipping != null && _shipping.LaunchInstallDriverElevatedProc != null)
                    {
                        ok = _shipping.LaunchInstallDriverElevatedProc(out proc, out err);
                    }
                    else if (_shipping != null && _shipping.LaunchInstallDriverElevated != null)
                    {
                        ok = _shipping.LaunchInstallDriverElevated(out err);
                    }
                    else
                    {
                        ok = DriverSetupHelper.LaunchInstallDriverElevated(AppDomain.CurrentDomain.BaseDirectory, out proc, out err);
                    }
                }
                catch (Exception ex)
                {
                    ok = false;
                    err = ex.Message;
                    if (proc != null)
                    {
                        try { proc.Dispose(); } catch (Exception) { }
                        proc = null;
                    }
                }

                WaitForElevatedInstallerOnWorker(
                    proc,
                    ok,
                    err,
                    "Could not launch driver installer.",
                    "Installing driver (waiting for elevated setup to finish)...",
                    "Elevated driver installer launched. Complete the UAC prompt, then click Refresh Status.",
                    "KMDF trackpad driver installed successfully (exit code 0).",
                    "mmf_driver_install.log",
                    "vhf",
                    true);
            });
        }

        private void HandleInstallUsbipDriverElevated()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = "";
                bool ok = false;
                System.Diagnostics.Process proc = null;
                try
                {
                    if (_shipping != null && _shipping.LaunchInstallUsbipDriverElevatedProc != null)
                    {
                        ok = _shipping.LaunchInstallUsbipDriverElevatedProc(out proc, out err);
                    }
                    else if (_shipping != null && _shipping.LaunchInstallUsbipDriverElevated != null)
                    {
                        ok = _shipping.LaunchInstallUsbipDriverElevated(out err);
                    }
                    else
                    {
                        ok = DriverSetupHelper.LaunchInstallUsbipDriverElevated(AppDomain.CurrentDomain.BaseDirectory, out proc, out err);
                    }
                }
                catch (Exception ex)
                {
                    ok = false;
                    err = ex.Message;
                    if (proc != null)
                    {
                        try { proc.Dispose(); } catch (Exception) { }
                        proc = null;
                    }
                }

                WaitForElevatedInstallerOnWorker(
                    proc,
                    ok,
                    err,
                    "Could not launch USB/IP UDE installer.",
                    "Installing driver (waiting for elevated setup to finish)...",
                    "Elevated usbip2_ude installer launched. Complete the UAC prompt, then click Refresh Status.",
                    "Signed USB/IP driver installed successfully (exit code 0).",
                    "mmf_usbip_driver_install.log",
                    "usbip",
                    true);
            });
        }

        private void HandleEnableTestModeElevated(Dictionary<string, object> msg)
        {
            bool reboot = GetBool(msg, "reboot", false);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = "";
                bool ok = false;
                System.Diagnostics.Process proc = null;
                try
                {
                    if (_shipping != null && _shipping.LaunchEnableTestModeElevatedProc != null)
                    {
                        ok = _shipping.LaunchEnableTestModeElevatedProc(reboot, out proc, out err);
                    }
                    else if (_shipping != null && _shipping.LaunchEnableTestModeElevated != null)
                    {
                        ok = _shipping.LaunchEnableTestModeElevated(reboot, out err);
                    }
                    else
                    {
                        ok = DriverSetupHelper.LaunchEnableTestModeAndScheduleInstallElevated(
                            AppDomain.CurrentDomain.BaseDirectory, reboot, out proc, out err);
                    }
                }
                catch (Exception ex)
                {
                    ok = false;
                    err = ex.Message;
                    if (proc != null)
                    {
                        try { proc.Dispose(); } catch (Exception) { }
                        proc = null;
                    }
                }

                string inProgress = reboot
                    ? "Enabling Windows Test Mode and scheduling restart (waiting for elevated setup to finish)..."
                    : "Enabling Windows Test Mode (waiting for elevated setup to finish)...";
                string launchedNoProc = reboot
                    ? "Elevated Test Mode setup launched. Windows will restart to finish installing the 1:1 trackpad driver."
                    : "Elevated Test Mode setup launched. Restart Windows when ready to finish driver installation.";
                string successMsg = reboot
                    ? "Test Mode enabled (exit code 0). Windows will restart to finish installing the 1:1 trackpad driver."
                    : "Test Mode enabled (exit code 0). Restart Windows when ready to finish driver installation.";

                WaitForElevatedInstallerOnWorker(
                    proc,
                    ok,
                    err,
                    "Could not launch Test Mode setup.",
                    inProgress,
                    launchedNoProc,
                    successMsg,
                    "mmf_driver_install.log",
                    null,
                    !reboot);
            });
        }

        public void RefreshDriverStatusFromHost()
        {
            RefreshDriverStatusAsync();
        }

        private void RefreshDriverStatusAsync()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                RefreshDriverStatusOnWorker();
            });
        }

        private void RefreshDriverStatusOnWorker()
        {
            DriverSetupStatus st = null;
            try
            {
                if (_shipping != null && _shipping.ProbeDriverStatus != null)
                {
                    st = _shipping.ProbeDriverStatus();
                }
                else
                {
                    string raw = _statusProvider != null ? _statusProvider() : null;
                    bool connected = !string.IsNullOrEmpty(raw)
                        && raw.IndexOf("connected", StringComparison.OrdinalIgnoreCase) >= 0;
                    st = DriverSetupHelper.Probe(connected, AppDomain.CurrentDomain.BaseDirectory, CurrentActivePtpBackend());
                }
            }
            catch (Exception)
            {
                st = null;
            }
            if (st == null)
            {
                return;
            }
            _cachedDriverStatus = st;

            // Auto-reopen once per detected availability transition when currently
            // stuck on SmoothWheel despite the configured backend being available.
            bool isFallbackWheel = string.IsNullOrEmpty(st.ActiveBackend)
                || string.Equals(st.ActiveBackend, "SmoothWheel", StringComparison.OrdinalIgnoreCase);
            string reqBackend = MmfConfig.NormalizePtpBackend(_currentConfig.PtpBackend);
            bool anyAutoAvail = st.SyntheticSupported || st.UsbipDriverAvailable || st.PtpDevicePresent;
            bool shouldReopen = false;
            lock (_autoReopenLock)
            {
                if (!st.UsbipDriverAvailable) _autoReopenUsbipTried = false;
                if (!st.PtpDevicePresent) _autoReopenVhfTried = false;
                if (!anyAutoAvail) _autoReopenAutoTried = false;
                if (!isFallbackWheel)
                {
                    _autoReopenUsbipTried = false;
                    _autoReopenVhfTried = false;
                    _autoReopenAutoTried = false;
                }
                else if (_shipping != null && _shipping.ForceReopenPtpBackend != null)
                {
                    if (string.Equals(reqBackend, "usbip", StringComparison.OrdinalIgnoreCase) && st.UsbipDriverAvailable && !_autoReopenUsbipTried)
                    {
                        _autoReopenUsbipTried = true;
                        shouldReopen = true;
                    }
                    else if (string.Equals(reqBackend, "vhf", StringComparison.OrdinalIgnoreCase) && st.PtpDevicePresent && !_autoReopenVhfTried)
                    {
                        _autoReopenVhfTried = true;
                        shouldReopen = true;
                    }
                    else if (string.Equals(reqBackend, "auto", StringComparison.OrdinalIgnoreCase) && anyAutoAvail && !_autoReopenAutoTried)
                    {
                        _autoReopenAutoTried = true;
                        shouldReopen = true;
                    }
                }
            }
            if (shouldReopen && _shipping != null && _shipping.ForceReopenPtpBackend != null)
            {
                try { _shipping.ForceReopenPtpBackend(reqBackend); }
                catch (Exception) { }
            }

            DriverSetupStatus captured = st.Clone();
            BeginInvokeSafe(delegate
            {
                if (IsDisposed || !IsHandleCreated || !_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["type"] = "driverStatus";
                payload["driverStatus"] = captured.ToDictionary();
                payload["status"] = BuildStatusDict();
                PostJson(payload);
            });
        }

        private void PushUpdateStatusSnapshot()
        {
            BeginInvokeSafe(delegate
            {
                if (IsDisposed || !IsHandleCreated || !_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["type"] = "updateStatus";
                payload["updateStatus"] = BuildUpdateStatusDict();
                PostJson(payload);
            });
        }

        private void PushTelemetryStatusSnapshot()
        {
            BeginInvokeSafe(delegate
            {
                if (IsDisposed || !IsHandleCreated || !_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["type"] = "telemetryStatus";
                payload["telemetryStatus"] = BuildTelemetryStatusDict();
                PostJson(payload);
            });
        }

        private void PushSimpleFeedback(string msgType, bool ok, string message)
        {
            BeginInvokeSafe(delegate
            {
                if (IsDisposed || !IsHandleCreated || !_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["type"] = msgType;
                payload["ok"] = ok;
                payload["message"] = message == null ? "" : message;
                PostJson(payload);
            });
        }

        private void PushDiagnosticsResult(bool ok, string path, long sizeBytes, string message)
        {
            BeginInvokeSafe(delegate
            {
                if (IsDisposed || !IsHandleCreated || !_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["type"] = "diagnosticsResult";
                payload["ok"] = ok;
                payload["path"] = path == null ? "" : path;
                payload["sizeBytes"] = sizeBytes;
                payload["sizeText"] = ok ? FormatByteSize(sizeBytes) : "";
                payload["message"] = message == null ? "" : message;
                PostJson(payload);
            });
        }

        private static bool IsValidHttpsOrLoopbackUrl(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return true;
            }
            Uri uri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
            {
                return false;
            }
            if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && uri.IsLoopback)
            {
                return true;
            }
            return false;
        }

        private static string FormatByteSize(long bytes)
        {
            if (bytes < 0) return "0 B";
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            return (bytes / (1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " MB";
        }

        private void HandleGetRunningApps()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                string[] apps;
                try
                {
                    apps = RemapEngine.GetRunningAppProcessNames();
                }
                catch (Exception)
                {
                    apps = new string[0];
                }
                if (apps == null) apps = new string[0];
                string[] captured = apps;
                BeginInvokeSafe(delegate
                {
                    if (!_webViewReady || _webView == null || _webView.CoreWebView2 == null) return;
                    Dictionary<string, object> p = new Dictionary<string, object>();
                    p["type"] = "runningApps";
                    p["apps"] = captured;
                    PostJson(p);
                });
            });
        }

        private void PushProfilesList(bool ok, string message)
        {
            BeginInvokeSafe(delegate
            {
                if (!_webViewReady || _webView == null || _webView.CoreWebView2 == null) return;
                List<string> list = _profileManager.ListProfiles();
                Dictionary<string, object> p = new Dictionary<string, object>();
                p["type"] = "profilesList";
                p["profiles"] = list;
                p["activeProfile"] = string.IsNullOrEmpty(_currentConfig.ActiveProfileName)
                    ? ProfileManager.DefaultProfileName
                    : _currentConfig.ActiveProfileName;
                p["ok"] = ok;
                p["message"] = message == null ? "" : message;
                PostJson(p);
            });
        }

        private void HandleSwitchProfile(Dictionary<string, object> msg)
        {
            string name = GetString(msg, "name", "");
            if (string.IsNullOrEmpty(name))
            {
                PushProfilesList(false, "Profile name is required.");
                return;
            }
            MmfConfig loaded;
            if (!_profileManager.LoadProfile(name, out loaded) || loaded == null)
            {
                PushProfilesList(false, "Could not load profile '" + name + "'.");
                return;
            }
            bool prevStartup = _currentConfig.StartWithWindows;
            string prevChannel = _currentConfig.UpdateChannel;
            bool prevAutoCheck = _currentConfig.AutoCheckUpdates;
            string prevAppcast = _currentConfig.CustomAppcastUrl;
            bool prevTelEnabled = _currentConfig.TelemetryEnabled;
            string prevTelEndpoint = _currentConfig.TelemetryEndpointUrl;
            _currentConfig.CopyFrom(loaded);
            _currentConfig.UpdateChannel = prevChannel;
            _currentConfig.AutoCheckUpdates = prevAutoCheck;
            _currentConfig.CustomAppcastUrl = prevAppcast;
            _currentConfig.TelemetryEnabled = prevTelEnabled;
            _currentConfig.TelemetryEndpointUrl = prevTelEndpoint;
            _currentConfig.ActiveProfileName = loaded.ActiveProfileName;
            if (_currentConfig.StartWithWindows != prevStartup)
            {
                MmfConfig.SetStartWithWindows(_currentConfig.StartWithWindows, GetExePath());
            }
            _darkMode = _currentConfig.DarkMode;
            ApplyImmersiveChrome(_darkMode);
            if (_webView != null) _webView.DefaultBackgroundColor = _darkMode ? DarkBack : LightBack;
            BackColor = _darkMode ? DarkBack : LightBack;
            SaveAndBroadcast();
            if (_onProfileSwitched != null)
            {
                try { _onProfileSwitched(_currentConfig.ActiveProfileName); }
                catch (Exception) { }
            }
            PushState();
            PushProfilesList(true, "Switched to profile '" + _currentConfig.ActiveProfileName + "'.");
        }

        private void HandleSaveProfile(Dictionary<string, object> msg)
        {
            string name = GetString(msg, "name", "");
            if (string.IsNullOrEmpty(name))
            {
                name = string.IsNullOrEmpty(_currentConfig.ActiveProfileName)
                    ? ProfileManager.DefaultProfileName
                    : _currentConfig.ActiveProfileName;
            }
            string safe = ProfileManager.SanitizeProfileName(name);
            if (safe == null)
            {
                PushProfilesList(false, "Invalid profile name.");
                return;
            }
            bool ok = _profileManager.SaveProfile(safe, _currentConfig);
            if (!ok)
            {
                PushProfilesList(false, "Failed to save profile '" + safe + "'.");
                return;
            }
            _currentConfig.ActiveProfileName = safe;
            SaveAndBroadcast();
            PushState();
            PushProfilesList(true, "Saved profile '" + safe + "'.");
        }

        private void HandleDuplicateProfile(Dictionary<string, object> msg)
        {
            string src = GetString(msg, "src", "");
            string dst = GetString(msg, "dst", "");
            if (string.IsNullOrEmpty(src))
            {
                src = string.IsNullOrEmpty(_currentConfig.ActiveProfileName)
                    ? ProfileManager.DefaultProfileName
                    : _currentConfig.ActiveProfileName;
            }
            string safeDst = ProfileManager.SanitizeProfileName(dst);
            if (safeDst == null || ProfileManager.IsDefaultProfileName(safeDst))
            {
                PushProfilesList(false, "Enter a valid new profile name.");
                return;
            }
            bool ok = _profileManager.DuplicateProfile(src, safeDst);
            if (!ok)
            {
                // If duplicating current unsaved live config, save snapshot directly.
                if (string.Equals(src, _currentConfig.ActiveProfileName, StringComparison.OrdinalIgnoreCase)
                    && !_profileManager.ProfileExists(safeDst))
                {
                    ok = _profileManager.SaveProfile(safeDst, _currentConfig);
                }
            }
            if (!ok)
            {
                PushProfilesList(false, "Could not create profile '" + safeDst + "' (already exists or invalid).");
                return;
            }
            _currentConfig.ActiveProfileName = safeDst;
            SaveAndBroadcast();
            PushState();
            PushProfilesList(true, "Created profile '" + safeDst + "'.");
        }

        private void HandleRenameProfile(Dictionary<string, object> msg)
        {
            string oldName = GetString(msg, "oldName", "");
            string newName = GetString(msg, "newName", "");
            if (string.IsNullOrEmpty(oldName) || ProfileManager.IsDefaultProfileName(oldName))
            {
                PushProfilesList(false, "The Default profile cannot be renamed.");
                return;
            }
            string safeNew = ProfileManager.SanitizeProfileName(newName);
            if (safeNew == null || ProfileManager.IsDefaultProfileName(safeNew))
            {
                PushProfilesList(false, "Invalid new profile name.");
                return;
            }
            bool ok = _profileManager.RenameProfile(oldName, safeNew);
            if (!ok)
            {
                PushProfilesList(false, "Could not rename '" + oldName + "' to '" + safeNew + "'.");
                return;
            }
            if (string.Equals(_currentConfig.ActiveProfileName, oldName, StringComparison.OrdinalIgnoreCase))
            {
                _currentConfig.ActiveProfileName = safeNew;
                SaveAndBroadcast();
                PushState();
            }
            PushProfilesList(true, "Renamed profile to '" + safeNew + "'.");
        }

        private void HandleDeleteProfile(Dictionary<string, object> msg)
        {
            string name = GetString(msg, "name", "");
            if (string.IsNullOrEmpty(name) || ProfileManager.IsDefaultProfileName(name))
            {
                PushProfilesList(false, "The Default profile cannot be deleted.");
                return;
            }
            bool ok = _profileManager.DeleteProfile(name);
            if (!ok)
            {
                PushProfilesList(false, "Could not delete profile '" + name + "'.");
                return;
            }
            if (string.Equals(_currentConfig.ActiveProfileName, name, StringComparison.OrdinalIgnoreCase))
            {
                bool prevStartup = _currentConfig.StartWithWindows;
                string prevChannel = _currentConfig.UpdateChannel;
                bool prevAutoCheck = _currentConfig.AutoCheckUpdates;
                string prevAppcast = _currentConfig.CustomAppcastUrl;
                bool prevTelEnabled = _currentConfig.TelemetryEnabled;
                string prevTelEndpoint = _currentConfig.TelemetryEndpointUrl;
                MmfConfig defCfg;
                if (_profileManager.LoadProfile(ProfileManager.DefaultProfileName, out defCfg) && defCfg != null)
                {
                    _currentConfig.CopyFrom(defCfg);
                }
                _currentConfig.UpdateChannel = prevChannel;
                _currentConfig.AutoCheckUpdates = prevAutoCheck;
                _currentConfig.CustomAppcastUrl = prevAppcast;
                _currentConfig.TelemetryEnabled = prevTelEnabled;
                _currentConfig.TelemetryEndpointUrl = prevTelEndpoint;
                _currentConfig.ActiveProfileName = ProfileManager.DefaultProfileName;
                if (_currentConfig.StartWithWindows != prevStartup)
                {
                    MmfConfig.SetStartWithWindows(_currentConfig.StartWithWindows, GetExePath());
                }
                _darkMode = _currentConfig.DarkMode;
                ApplyImmersiveChrome(_darkMode);
                if (_webView != null) _webView.DefaultBackgroundColor = _darkMode ? DarkBack : LightBack;
                BackColor = _darkMode ? DarkBack : LightBack;
                SaveAndBroadcast();
                if (_onProfileSwitched != null)
                {
                    try { _onProfileSwitched(_currentConfig.ActiveProfileName); }
                    catch (Exception) { }
                }
                PushState();
            }
            PushProfilesList(true, "Deleted profile '" + name + "'.");
        }

        private void HandleExportConfigJson(Dictionary<string, object> msg)
        {
            bool inline = GetBool(msg, "inline", false);
            if (inline)
            {
                Dictionary<string, object> p = new Dictionary<string, object>();
                p["type"] = "exportedJson";
                p["json"] = _currentConfig.ExportToJson();
                PostJson(p);
                return;
            }
            try
            {
                using (SaveFileDialog dlg = new SaveFileDialog())
                {
                    dlg.Title = "Export Mac Mouse Fix Config (JSON)";
                    dlg.Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*";
                    string safe = ProfileManager.SanitizeProfileName(_currentConfig.ActiveProfileName);
                    if (string.IsNullOrEmpty(safe)) safe = "Default";
                    dlg.FileName = "MacMouseFix-" + safe + ".json";
                    if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(dlg.FileName))
                    {
                        bool ok = _profileManager.ExportProfileJson(_currentConfig, dlg.FileName);
                        PushProfilesList(ok, ok
                            ? ("Exported JSON to " + Path.GetFileName(dlg.FileName))
                            : "Failed to export JSON file.");
                    }
                }
            }
            catch (Exception ex)
            {
                PushProfilesList(false, "Export failed: " + ex.Message);
            }
        }

        private void HandleImportConfigJson(Dictionary<string, object> msg)
        {
            string inlineJson = GetString(msg, "json", "");
            MmfConfig imported = null;
            string error = null;
            if (!string.IsNullOrEmpty(inlineJson))
            {
                imported = MmfConfig.ImportFromJson(inlineJson, out error);
            }
            else
            {
                try
                {
                    using (OpenFileDialog dlg = new OpenFileDialog())
                    {
                        dlg.Title = "Import Mac Mouse Fix Config (JSON)";
                        dlg.Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*";
                        if (dlg.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(dlg.FileName))
                        {
                            return;
                        }
                        _profileManager.ImportProfileJson(dlg.FileName, out imported, out error);
                    }
                }
                catch (Exception ex)
                {
                    PushProfilesList(false, "Import failed: " + ex.Message);
                    return;
                }
            }

            if (imported == null)
            {
                PushProfilesList(false, string.IsNullOrEmpty(error) ? "Invalid JSON config file." : error);
                return;
            }
            bool prevStartup = _currentConfig.StartWithWindows;
            string prevChannel = _currentConfig.UpdateChannel;
            bool prevAutoCheck = _currentConfig.AutoCheckUpdates;
            string prevAppcast = _currentConfig.CustomAppcastUrl;
            bool prevTelEnabled = _currentConfig.TelemetryEnabled;
            string prevTelEndpoint = _currentConfig.TelemetryEndpointUrl;
            _currentConfig.CopyFrom(imported);
            _currentConfig.UpdateChannel = prevChannel;
            _currentConfig.AutoCheckUpdates = prevAutoCheck;
            _currentConfig.CustomAppcastUrl = prevAppcast;
            _currentConfig.TelemetryEnabled = prevTelEnabled;
            _currentConfig.TelemetryEndpointUrl = prevTelEndpoint;
            if (_currentConfig.StartWithWindows != prevStartup)
            {
                MmfConfig.SetStartWithWindows(_currentConfig.StartWithWindows, GetExePath());
            }
            _darkMode = _currentConfig.DarkMode;
            ApplyImmersiveChrome(_darkMode);
            if (_webView != null) _webView.DefaultBackgroundColor = _darkMode ? DarkBack : LightBack;
            BackColor = _darkMode ? DarkBack : LightBack;
            SaveAndBroadcast();
            PushState();
            PushProfilesList(true, "Imported configuration successfully.");
        }

        // Shared hide path used by both the legacy "hideToTray" message and the new
        // custom "windowClose" button. Disarms any in-flight button capture and turns
        // off Live Input Debug Mode so hiding Settings guarantees zero hook overhead.
        private void HideToTray()
        {
            StopDebugStream();
            if (_captureArmed && _cancelCaptureButton != null)
            {
                _captureArmed = false;
                _cancelCaptureButton();
            }
            Hide();
        }

        private void ToggleMaximize()
        {
            WindowState = (WindowState == FormWindowState.Maximized)
                ? FormWindowState.Normal
                : FormWindowState.Maximized;
            // Corner preference + maximized class flip happen in OnResize via PushWindowState.
        }

        // Hand the drag off to the OS so Windows 11 Aero Snap / edge-snap (and
        // dragging a maximized titlebar downward to restore, P2-4d) behave exactly
        // like a real native title bar. ReleaseCapture() frees WebView2 capture,
        // then WM_NCLBUTTONDOWN(HTCAPTION) starts the native move loop.
        private void StartNativeDrag()
        {
            try
            {
                Win32.ReleaseCapture();
                Win32.SendMessage(Handle, Win32.WM_NCLBUTTONDOWN, new IntPtr(Win32.HTCAPTION), IntPtr.Zero);
            }
            catch (Exception)
            {
            }
        }

        // Restore + raise this window to the foreground. Called when a second launch
        // of the app signals the primary instance to reopen Settings, so a minimized
        // or background window pops back to the front instead of starting a duplicate.
        public void BringToForegroundForced()
        {
            try
            {
                if (!Visible)
                {
                    Show();
                }
                if (WindowState == FormWindowState.Minimized)
                {
                    WindowState = FormWindowState.Normal;
                }
                IntPtr h = Handle;
                if (Win32.IsIconic(h))
                {
                    Win32.ShowWindow(h, Win32.SW_RESTORE);
                }
                else
                {
                    Win32.ShowWindow(h, Win32.SW_SHOW);
                }
                Activate();
                BringToFront();

                // Defeat the Windows foreground lock. A background (tray) process
                // calling SetForegroundWindow is normally refused, which leaves the
                // window visible but NOT foreground, so the hosted WebView2 never gains
                // keyboard/mouse focus and silently drops clicks. Temporarily attaching
                // our input queue to the current foreground window's thread lets
                // SetForegroundWindow succeed, as the OS then treats the calls as coming
                // from the active input context.
                IntPtr foreground = Win32.GetForegroundWindow();
                uint thisThread = Win32.GetCurrentThreadId();
                uint foreThread = 0;
                if (foreground != IntPtr.Zero)
                {
                    foreThread = Win32.GetWindowThreadProcessId(foreground, IntPtr.Zero);
                }
                bool attached = false;
                if (foreThread != 0 && foreThread != thisThread)
                {
                    attached = Win32.AttachThreadInput(thisThread, foreThread, true);
                }
                try
                {
                    Win32.SetForegroundWindow(h);
                    Win32.BringWindowToTop(h);
                }
                finally
                {
                    if (attached)
                    {
                        Win32.AttachThreadInput(thisThread, foreThread, false);
                    }
                }

                // Give the hosted WebView2 keyboard/mouse focus so the first click on
                // the page is handled by the content, not consumed as window activation.
                if (_webView != null)
                {
                    try { _webView.Focus(); }
                    catch (Exception) { }
                }
            }
            catch (Exception)
            {
            }
        }

        private void HandleUpdateConfig(Dictionary<string, object> msg)
        {
            if (!msg.ContainsKey("config"))
            {
                return;
            }
            Dictionary<string, object> cfgDict = msg["config"] as Dictionary<string, object>;
            if (cfgDict == null)
            {
                return;
            }

            bool previousStartup = _currentConfig.StartWithWindows;
            string previousBackend = MmfConfig.NormalizePtpBackend(_currentConfig.PtpBackend);
            bool forceReopen = GetBool(msg, "forceReopen", false);
            ApplyConfigDict(_currentConfig, cfgDict);
            string reqBackend = MmfConfig.NormalizePtpBackend(_currentConfig.PtpBackend);
            bool backendChanged = !string.Equals(previousBackend, reqBackend, StringComparison.OrdinalIgnoreCase);

            if (_currentConfig.StartWithWindows != previousStartup)
            {
                MmfConfig.SetStartWithWindows(_currentConfig.StartWithWindows, GetExePath());
            }

            _darkMode = _currentConfig.DarkMode;
            ApplyImmersiveChrome(_darkMode);
            if (_webView != null)
            {
                _webView.DefaultBackgroundColor = _darkMode ? DarkBack : LightBack;
            }
            BackColor = _darkMode ? DarkBack : LightBack;

            if (forceReopen || backendChanged)
            {
                MarkAutoReopenTried(reqBackend);
                // Invoke synchronously BEFORE SaveAndBroadcast() (ForceReopenPtpBackend
                // only locks _ptpDesiredLock and queues DrainPtpBackendSwitches) so
                // SaveAndBroadcast() -> ConfigChanged -> RequestPtpBackendSwitchAsync(reqBackend, false)
                // sees the already-desired backend / running worker and coalesces cleanly
                // with zero duplicate teardown/reopen.
                InvokeForceReopenPtpBackendSync(reqBackend);
            }
            SaveAndBroadcast();
            PushState();
        }

        private void HandleSetCapture(Dictionary<string, object> msg)
        {
            bool armed = GetBool(msg, "armed", false);
            _captureArmed = armed;
            if (armed)
            {
                if (_beginCaptureButton != null)
                {
                    _beginCaptureButton(OnButtonCapturedCallback);
                }
            }
            else
            {
                if (_cancelCaptureButton != null)
                {
                    _cancelCaptureButton();
                }
            }
        }

        // Capture callback fired on the hook thread. The config write + broadcast is
        // owned by MmfTrayApp.NotifyButtonCaptured, so here we only clear the armed flag.
        private void OnButtonCapturedCallback(int buttonId, ushort cid, string name)
        {
            _captureArmed = false;
        }

        private void HandleRescanLogitech()
        {
            if (_rescanLogitech == null)
            {
                PushScanResult(new DiscoveredCidButton[0], CurrentLogitechNote());
                return;
            }
            int seqBefore = _scanNotifySeqProvider != null ? _scanNotifySeqProvider() : 0;
            // Run the (blocking) HID++ scan off the UI thread. DevicesChanged ->
            // NotifyDiscoveredButtons is the single source of truth for merging &
            // pushing scanResult; only push directly here if the scan coalesced with
            // an in-progress scan and did not fire DevicesChanged.
            ThreadPool.QueueUserWorkItem(delegate
            {
                DiscoveredCidButton[] found;
                try
                {
                    found = _rescanLogitech();
                }
                catch (Exception)
                {
                    found = new DiscoveredCidButton[0];
                }
                if (found == null)
                {
                    found = new DiscoveredCidButton[0];
                }
                int seqAfter = _scanNotifySeqProvider != null ? _scanNotifySeqProvider() : seqBefore;
                if (seqAfter != seqBefore)
                {
                    return;
                }
                DiscoveredCidButton[] captured = found;
                BeginInvokeSafe(delegate
                {
                    bool changed = false;
                    for (int i = 0; i < captured.Length; i++)
                    {
                        DiscoveredCidButton b = captured[i];
                        if (b == null)
                        {
                            continue;
                        }
                        if (_currentConfig.TryMergeDiscoveredButton(b.ButtonId, b.Cid, b.DisplayName))
                        {
                            changed = true;
                        }
                    }
                    if (changed)
                    {
                        SaveAndBroadcast();
                    }
                    PushScanResult(captured, CurrentLogitechNote());
                });
            });
        }

        private void HandleRestoreDefaults()
        {
            MmfConfig defaults = MmfConfig.CreateDefault();
            _currentConfig.CopyFrom(defaults);
            // P1-10.4 fix: sync HKCU Run startup registry key when restoring defaults.
            MmfConfig.SetStartWithWindows(_currentConfig.StartWithWindows, GetExePath());

            _darkMode = _currentConfig.DarkMode;
            ApplyImmersiveChrome(_darkMode);
            if (_webView != null)
            {
                _webView.DefaultBackgroundColor = _darkMode ? DarkBack : LightBack;
            }
            BackColor = _darkMode ? DarkBack : LightBack;

            SaveAndBroadcast();
            PushState();
        }

        private void HandleOpenConfigFolder()
        {
            try
            {
                string folder = Path.GetDirectoryName(MmfConfig.ConfigPath);
                if (!string.IsNullOrEmpty(folder))
                {
                    System.Diagnostics.Process.Start("explorer.exe", folder);
                }
            }
            catch (Exception)
            {
            }
        }

        // ---- Host -> Web pushes ----

        public void PushState()
        {
            BeginInvokeSafe(delegate
            {
                if (!_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                PostJson(BuildStatePayload());
            });
        }

        // Push the current maximized state so the web UI can swap the Maximize/Restore
        // icon and drop its inner hairline + resize padding when maximized.
        private void PushWindowState()
        {
            BeginInvokeSafe(delegate
            {
                if (!_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["type"] = "windowState";
                payload["maximized"] = (WindowState == FormWindowState.Maximized);
                PostJson(payload);
            });
        }

        public void PushButtonCaptured(int buttonId, string displayName, ushort cid)
        {
            BeginInvokeSafe(delegate
            {
                _captureArmed = false;
                if (!_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["type"] = "buttonCaptured";
                payload["buttonId"] = buttonId;
                payload["cid"] = (int)cid;
                payload["displayName"] = displayName == null ? "" : displayName;
                payload["config"] = BuildConfigDict(_currentConfig);
                payload["curves"] = BuildCurvesDict();
                PostJson(payload);
            });
        }

        public void PushScanResult(DiscoveredCidButton[] buttons, string note)
        {
            BeginInvokeSafe(delegate
            {
                if (!_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                List<object> list = BuildDiscoveredList(buttons);
                string cleanNote = note == null ? "" : note;
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["type"] = "scanResult";
                payload["count"] = list.Count;
                payload["note"] = cleanNote;
                payload["logitechNote"] = cleanNote;
                payload["buttons"] = list;
                payload["config"] = BuildConfigDict(_currentConfig);
                PostJson(payload);
            });
        }

        public void PushLiveActivity(int buttonId, string label)
        {
            BeginInvokeSafe(delegate
            {
                if (!_webViewReady || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["type"] = "liveActivity";
                payload["buttonId"] = buttonId;
                payload["label"] = label == null ? "" : label;
                PostJson(payload);
            });
        }

        private void SetDebugStreamEnabled(bool enabled)
        {
            _debugStreamEnabled = enabled;
            InputDebugStream.SetEnabled(enabled);
            if (enabled)
            {
                if (_debugTimer == null)
                {
                    _debugTimer = new System.Windows.Forms.Timer();
                    _debugTimer.Interval = 60;
                    _debugTimer.Tick += OnDebugTimerTick;
                }
                if (!_debugTimer.Enabled)
                {
                    _debugTimer.Start();
                }
                PushDebugBatch(true);
            }
            else
            {
                if (_debugTimer != null && _debugTimer.Enabled)
                {
                    _debugTimer.Stop();
                }
            }
        }

        private void StopDebugStream()
        {
            bool wasEnabled = _debugStreamEnabled;
            _debugStreamEnabled = false;
            InputDebugStream.SetEnabled(false);
            if (_debugTimer != null)
            {
                try { _debugTimer.Stop(); } catch (Exception) { }
            }
            if (wasEnabled && !IsDisposed && _webViewReady && _webView != null && _webView.CoreWebView2 != null)
            {
                Dictionary<string, object> p = new Dictionary<string, object>();
                p["type"] = "debugPaused";
                PostJson(p);
            }
        }

        private void OnDebugTimerTick(object sender, EventArgs e)
        {
            if (!_debugStreamEnabled || !_webViewReady || IsDisposed || !Visible)
            {
                StopDebugStream();
                return;
            }
            PushDebugBatch(false);
        }

        private void PushDebugBatch(bool forceSnapshot)
        {
            if (!_webViewReady || _webView == null || _webView.CoreWebView2 == null)
            {
                return;
            }
            int dropped;
            long totalEvents;
            long modifiedEvents;
            long passThroughEvents;
            long totalDropped;
            int count = InputDebugStream.Drain(
                _debugDrainBuf,
                out dropped,
                out totalEvents,
                out modifiedEvents,
                out passThroughEvents,
                out totalDropped);

            int nowTick = Environment.TickCount;
            bool snapshotDue = forceSnapshot || unchecked(nowTick - _lastSnapshotPushTick) >= 400;
            if (count == 0 && dropped == 0 && !snapshotDue)
            {
                return;
            }
            _lastSnapshotPushTick = nowTick;

            List<object> evList = new List<object>(count);
            for (int i = 0; i < count; i++)
            {
                evList.Add(FormatDebugEntry(ref _debugDrainBuf[i]));
            }

            Dictionary<string, object> snapshot = null;
            if (_debugSnapshotProvider != null)
            {
                try { snapshot = _debugSnapshotProvider(); }
                catch (Exception) { snapshot = null; }
            }
            if (snapshot == null)
            {
                snapshot = new Dictionary<string, object>();
                snapshot["hidppState"] = "none";
                snapshot["hidppNote"] = CurrentLogitechNote();
                snapshot["divertedCids"] = new List<object>();
                snapshot["activeApp"] = "";
                snapshot["scrollMode"] = _currentConfig.DefaultScrollMode.ToString();
                snapshot["enabled"] = _currentConfig.Enabled;
                snapshot["ptpConnected"] = false;
            }
            else if (snapshot.ContainsKey("hidppNote"))
            {
                snapshot["hidppNote"] = MmfTrayApp.CleanLogitechNote(Convert.ToString(snapshot["hidppNote"], CultureInfo.InvariantCulture));
            }

            Dictionary<string, object> stats = new Dictionary<string, object>();
            stats["total"] = totalEvents;
            stats["modified"] = modifiedEvents;
            stats["passThrough"] = passThroughEvents;
            stats["dropped"] = totalDropped;

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["type"] = "debugBatch";
            payload["enabled"] = _debugStreamEnabled;
            payload["snapshot"] = snapshot;
            payload["events"] = evList;
            payload["dropped"] = dropped;
            payload["stats"] = stats;
            PostJson(payload);
        }

        private static Dictionary<string, object> FormatDebugEntry(ref InputDebugEntry e)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            DateTime wt = InputDebugStream.QpcToWallTime(e.QpcTicks);
            string tag = InputDebugStream.ResolveTag(e.AuxTag);
            string source = DebugSourceName(e.Source);
            string btnLabel = FormatDebugButton(e.ButtonId, e.Cid);
            string actLabel = FormatDebugAction(e.ActionId);
            bool isDiverted = (e.Flags & InputDebugStream.FlagDiverted) != 0;
            bool isHoriz = (e.Flags & InputDebugStream.FlagHorizontal) != 0;
            bool isInv = (e.Flags & InputDebugStream.FlagInverted) != 0;
            bool isPrecise = (e.Flags & InputDebugStream.FlagPrecise) != 0;
            bool isSwift = (e.Flags & InputDebugStream.FlagSwift) != 0;

            string category = "buttons";
            string badge = "SWALLOWED";
            string rawText = "";
            string modText = "";

            switch (e.Kind)
            {
                case InputDebugStream.KindWheelV:
                case InputDebugStream.KindWheelH:
                {
                    category = "scroll";
                    string axis = (e.Kind == InputDebugStream.KindWheelH || isHoriz) ? "HWheel" : "Wheel";
                    rawText = axis + " " + FormatSignedInt(e.RawA);
                    if (isPrecise) rawText += " [Precise]";
                    if (isSwift) rawText += " [Swift]";
                    if (e.Source == InputDebugStream.SourceOutputPtp)
                    {
                        badge = "PTP SCROLL";
                        if (e.RawB == 0)
                        {
                            modText = "Accumulated (sub-notch)";
                        }
                        else
                        {
                            modText = "PTP " + (isHoriz ? "dx=" : "dy=") + FormatSignedDouble(e.OutA) + " u (" + e.OutB.ToString("F1", CultureInfo.InvariantCulture) + " t/s)";
                            if (isInv) modText += " inv";
                        }
                    }
                    else
                    {
                        badge = "SMOOTH WHEEL";
                        modText = "SmoothWheel " + FormatSignedDouble(e.OutA) + " u (" + e.OutB.ToString("F2", CultureInfo.InvariantCulture) + "x)";
                        if (isInv) modText += " inv";
                    }
                    break;
                }
                case InputDebugStream.KindPtpSessionEnd:
                {
                    category = "scroll";
                    badge = "PTP SCROLL";
                    rawText = "Glide end (" + e.RawA.ToString(CultureInfo.InvariantCulture) + " in / " + e.RawB.ToString(CultureInfo.InvariantCulture) + " frames)";
                    modText = "out=" + e.OutA.ToString("F0", CultureInfo.InvariantCulture) + " u, exitVel=" + e.OutB.ToString("F0", CultureInfo.InvariantCulture) + " (" + (string.IsNullOrEmpty(tag) ? "settle" : tag) + ")";
                    break;
                }
                case InputDebugStream.KindBtnDown:
                {
                    category = isDiverted ? "hidpp" : "buttons";
                    badge = isDiverted ? "DIVERTED" : "SWALLOWED";
                    rawText = btnLabel + " DOWN (" + e.RawA.ToString(CultureInfo.InvariantCulture) + "," + e.RawB.ToString(CultureInfo.InvariantCulture) + ")";
                    modText = "Armed (" + actLabel + ")";
                    break;
                }
                case InputDebugStream.KindBtnUp:
                {
                    category = isDiverted ? "hidpp" : "buttons";
                    badge = isDiverted ? "DIVERTED" : "SWALLOWED";
                    rawText = btnLabel + " UP";
                    modText = "Released";
                    break;
                }
                case InputDebugStream.KindDragLock:
                {
                    category = "buttons";
                    badge = "CHORD / DRAG";
                    rawText = btnLabel + " Drag (" + FormatSignedInt(e.RawA) + "," + FormatSignedInt(e.RawB) + ")";
                    modText = actLabel + (string.IsNullOrEmpty(tag) ? "" : " [" + tag + "]");
                    break;
                }
                case InputDebugStream.KindDragEnd:
                {
                    category = "buttons";
                    badge = "CHORD / DRAG";
                    rawText = btnLabel + " Drag End";
                    modText = actLabel + " (prog=" + e.OutA.ToString("F2", CultureInfo.InvariantCulture) + ", vel=" + e.OutB.ToString("F1", CultureInfo.InvariantCulture) + ")";
                    break;
                }
                case InputDebugStream.KindScrollChord:
                {
                    category = "buttons";
                    badge = "CHORD / DRAG";
                    rawText = btnLabel + " + Wheel " + FormatSignedInt(e.RawA);
                    modText = actLabel;
                    break;
                }
                case InputDebugStream.KindClick:
                {
                    category = "buttons";
                    bool pt = (e.Flags & InputDebugStream.FlagPassThrough) != 0;
                    badge = pt ? "PASSTHROUGH" : (isDiverted ? "DIVERTED" : "CHORD / DRAG");
                    rawText = btnLabel.EndsWith("Click", StringComparison.OrdinalIgnoreCase) ? btnLabel : (btnLabel + " Click");
                    modText = pt ? ("Pass-through (" + (string.IsNullOrEmpty(tag) ? "Default" : tag) + ")") : actLabel;
                    break;
                }
                case InputDebugStream.KindPassThrough:
                {
                    category = (e.ButtonId == 0) ? "scroll" : (isDiverted ? "hidpp" : "buttons");
                    badge = "PASSTHROUGH";
                    if (e.ButtonId != 0)
                    {
                        rawText = btnLabel + " DOWN";
                    }
                    else
                    {
                        rawText = (isHoriz ? "HWheel " : "Wheel ") + FormatSignedInt(e.RawA);
                    }
                    modText = "Pass-through (" + (string.IsNullOrEmpty(tag) ? "Native" : tag) + ")";
                    break;
                }
                case InputDebugStream.KindSwallowed:
                {
                    category = isDiverted ? "hidpp" : "buttons";
                    badge = "SWALLOWED";
                    rawText = btnLabel + " DOWN";
                    modText = string.IsNullOrEmpty(tag) ? "Swallowed" : tag;
                    break;
                }
                case InputDebugStream.KindCidWake:
                {
                    category = "hidpp";
                    badge = "HID++ WAKE";
                    rawText = "PID 0x" + e.Cid.ToString("X4") + (e.RawA > 0 ? (" slot " + e.RawA.ToString(CultureInfo.InvariantCulture)) : "");
                    if (e.RawB > 0)
                    {
                        modText = "Diverted " + e.RawB.ToString(CultureInfo.InvariantCulture) + " CID(s) in " + e.OutA.ToString("F1", CultureInfo.InvariantCulture) + " ms";
                    }
                    else
                    {
                        modText = "Wake probe (" + (string.IsNullOrEmpty(tag) ? "0x41" : tag) + ")";
                    }
                    break;
                }
                case InputDebugStream.KindCidSleep:
                {
                    category = "hidpp";
                    badge = "HID++ SLEEP";
                    rawText = "PID 0x" + e.Cid.ToString("X4") + " slot " + e.RawA.ToString(CultureInfo.InvariantCulture);
                    modText = "Mouse asleep (auto-wake armed" + (e.RawB > 0 ? ", err=0x" + e.RawB.ToString("X2") : "") + ")";
                    break;
                }
                case InputDebugStream.KindUndivertedWarn:
                {
                    category = "hidpp";
                    badge = "UNDIVERTED";
                    rawText = "Logitech HID Keyboard (" + (string.IsNullOrEmpty(tag) ? "Ctrl+Alt+Tab" : tag) + ")";
                    modText = "Undiverted firmware shortcut detected -> auto-reprobing HID++";
                    break;
                }
                default:
                {
                    rawText = btnLabel;
                    modText = tag;
                    break;
                }
            }

            row["seq"] = e.Seq;
            row["time"] = wt.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
            row["source"] = source;
            row["category"] = category;
            row["raw"] = rawText;
            row["modified"] = modText;
            row["badge"] = badge;
            row["tag"] = tag;
            return row;
        }

        private static string DebugSourceName(byte source)
        {
            switch (source)
            {
                case InputDebugStream.SourceWin32Hook: return "Win32 Hook";
                case InputDebugStream.SourceRawInput: return "Raw Input";
                case InputDebugStream.SourceHidppCid: return "HID++ CID";
                case InputDebugStream.SourceHidppTransport: return "HID++";
                case InputDebugStream.SourceOutputPtp: return "PTP";
                case InputDebugStream.SourceOutputWheel: return "SmoothWheel";
                case InputDebugStream.SourceOutputAction: return "Action";
                default: return "Input";
            }
        }

        private static string FormatDebugButton(short buttonId, ushort cid)
        {
            string name = (cid != 0)
                ? LogitechHidpp.GetCidFriendlyName(cid, buttonId)
                : MmfConfig.DefaultDisplayNameForButton(buttonId, 0);
            if (cid != 0)
            {
                return name + " (0x" + cid.ToString("X4") + ")";
            }
            return name;
        }

        private static string FormatDebugAction(byte actionId)
        {
            if (Enum.IsDefined(typeof(RemapAction), (int)actionId))
            {
                return ((RemapAction)actionId).ToString();
            }
            return "Action#" + actionId.ToString(CultureInfo.InvariantCulture);
        }

        private static string FormatSignedInt(int v)
        {
            return (v > 0 ? "+" : "") + v.ToString(CultureInfo.InvariantCulture);
        }

        private static string FormatSignedDouble(double v)
        {
            return (v > 0.0 ? "+" : "") + v.ToString("F1", CultureInfo.InvariantCulture);
        }

        private void PostJson(Dictionary<string, object> payload)
        {
            try
            {
                string json = _json.Serialize(payload);
                _webView.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch (Exception)
            {
            }
        }

        // ---- State / payload builders ----

        private Dictionary<string, object> BuildStatePayload()
        {
            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["type"] = "state";
            payload["config"] = BuildConfigDict(_currentConfig);
            payload["curves"] = BuildCurvesDict();
            payload["actionOptions"] = BuildActionOptions();
            payload["slotActionOptions"] = BuildSlotActionOptions();
            payload["status"] = BuildStatusDict();
            payload["profiles"] = _profileManager.ListProfiles();
            payload["activeProfile"] = string.IsNullOrEmpty(_currentConfig.ActiveProfileName)
                ? ProfileManager.DefaultProfileName
                : _currentConfig.ActiveProfileName;
            payload["gamingModePaused"] = (_gamingModeProvider != null && _gamingModeProvider());
            // P1-10.2 fix: include live captureArmed state so PushState never
            // desyncs the web UI from C#'s armed capture callback.
            payload["captureArmed"] = _captureArmed;
            payload["maximized"] = (WindowState == FormWindowState.Maximized);
            payload["appVersion"] = MmfConfig.AppVersion;
            payload["updateStatus"] = BuildUpdateStatusDict();
            payload["driverStatus"] = BuildCachedDriverStatusDict();
            payload["telemetryStatus"] = BuildTelemetryStatusDict();
            return payload;
        }

        private Dictionary<string, object> BuildUpdateStatusDict()
        {
            UpdateStatusSnapshot snap = null;
            if (_shipping != null && _shipping.GetUpdateStatus != null)
            {
                try { snap = _shipping.GetUpdateStatus(); }
                catch (Exception) { snap = null; }
            }
            if (snap == null)
            {
                snap = new UpdateStatusSnapshot();
                snap.CurrentVersion = MmfConfig.AppVersion;
                snap.Channel = string.Equals(MmfConfig.NormalizeUpdateChannel(_currentConfig.UpdateChannel), "beta", StringComparison.OrdinalIgnoreCase)
                    ? UpdateChannel.Beta
                    : UpdateChannel.Stable;
                snap.AutoCheckEnabled = _currentConfig.AutoCheckUpdates;
                snap.FeedConfigured = !string.IsNullOrEmpty(_currentConfig.CustomAppcastUrl);
            }
            Dictionary<string, object> d = snap.ToDictionary();
            d["customAppcastUrl"] = _currentConfig.CustomAppcastUrl == null ? "" : _currentConfig.CustomAppcastUrl;
            return d;
        }

        private Dictionary<string, object> BuildCachedDriverStatusDict()
        {
            DriverSetupStatus st = _cachedDriverStatus;
            if (st != null)
            {
                return st.ToDictionary();
            }
            DriverSetupStatus fallback = new DriverSetupStatus();
            string raw = _statusProvider != null ? _statusProvider() : null;
            bool connected = !string.IsNullOrEmpty(raw)
                && raw.IndexOf("connected", StringComparison.OrdinalIgnoreCase) >= 0;
            fallback.PtpConnected = connected;
            fallback.PtpDevicePresent = connected;
            fallback.ActiveBackend = CurrentActivePtpBackend();
            fallback.Recommendation = connected
                ? DriverSetupRecommendation.Ready
                : DriverSetupRecommendation.DisableSecureBootGuide;
            fallback.SummaryText = connected ? "1:1 Trackpad Driver Ready" : "Checking driver status...";
            fallback.DetailText = connected
                ? "The Mac Mouse Fix Virtual Precision Touchpad driver (MmfVhfPtp) is active."
                : "Probing trackpad driver and Windows signing configuration...";
            return fallback.ToDictionary();
        }

        private Dictionary<string, object> BuildTelemetryStatusDict()
        {
            TelemetryStats stats = null;
            if (_shipping != null && _shipping.GetTelemetryStats != null)
            {
                try { stats = _shipping.GetTelemetryStats(); }
                catch (Exception) { stats = null; }
            }
            Dictionary<string, object> d;
            if (stats != null)
            {
                d = stats.ToDictionary();
            }
            else
            {
                d = new Dictionary<string, object>();
                d["enabled"] = _currentConfig.TelemetryEnabled;
                d["uuid"] = _currentConfig.TelemetryEnabled ? MmfConfig.LoadOrCreateTelemetryUuid() : "";
                d["endpointConfigured"] = !string.IsNullOrEmpty(_currentConfig.TelemetryEndpointUrl);
                d["queuedCount"] = 0;
                d["sentBatches"] = 0;
                d["sentEvents"] = 0;
                d["failedBatches"] = 0;
                d["lastSentUtc"] = "";
                d["lastError"] = "";
            }
            d["endpointUrl"] = _currentConfig.TelemetryEndpointUrl == null ? "" : _currentConfig.TelemetryEndpointUrl;
            return d;
        }

        private Dictionary<string, object> BuildCurvesDict()
        {
            Dictionary<string, object> curves = new Dictionary<string, object>();
            curves["acceleration"] = ScrollAnalyzer.SampleAccelerationCurve(_currentConfig, 48);
            curves["decay"] = PtpScrollSession.SampleDecayCurve(_currentConfig, 48);
            return curves;
        }

        private Dictionary<string, object> BuildStatusDict()
        {
            Dictionary<string, object> status = new Dictionary<string, object>();
            string raw = _statusProvider != null ? _statusProvider() : null;
            bool connected = !string.IsNullOrEmpty(raw)
                && raw.IndexOf("connected", StringComparison.OrdinalIgnoreCase) >= 0;
            status["summary"] = connected ? "Virtual Touchpad Ready" : "Smooth Wheel Fallback Active";
            status["connected"] = connected;
            status["activePtpBackend"] = CurrentActivePtpBackend();
            status["logitechNote"] = CurrentLogitechNote();
            status["enabled"] = _currentConfig.Enabled;
            return status;
        }

        private string CurrentActivePtpBackend()
        {
            if (_shipping != null && _shipping.GetActivePtpBackend != null)
            {
                try
                {
                    string b = _shipping.GetActivePtpBackend();
                    if (!string.IsNullOrEmpty(b))
                    {
                        return b;
                    }
                }
                catch (Exception) { }
            }
            return "";
        }

        private string CurrentLogitechNote()
        {
            if (_logitechNoteProvider != null)
            {
                string note = _logitechNoteProvider();
                if (!string.IsNullOrEmpty(note))
                {
                    return note;
                }
            }
            if (_logitechStatus != null)
            {
                return MmfTrayApp.CleanLogitechNote(_logitechStatus());
            }
            return "";
        }

        private Dictionary<string, object> BuildSlotActionOptions()
        {
            Dictionary<string, object> slots = new Dictionary<string, object>();

            // CLICK & DRAG: signature Mac Mouse Fix 4-Way Drag MUST remain index 1 right after None!
            List<object> drag = new List<object>();
            AddAction(drag, RemapAction.None, "None (Default)");
            AddAction(drag, RemapAction.FourWayGestures, "Mission Control & Desktops (4-Way)");
            AddAction(drag, RemapAction.VolumeBrightness, "Volume \u2195 & Brightness \u2194");
            AddAction(drag, RemapAction.BrightnessVolume, "Brightness \u2195 & Volume \u2194");
            AddAction(drag, RemapAction.RotateZoom, "Rotate & Zoom (Shift = 90\u00B0)");
            AddAction(drag, RemapAction.SmoothPanScroll, "Scroll & Navigate (Pan)");
            AddAction(drag, RemapAction.WindowMove, "Move Window");
            AddAction(drag, RemapAction.MiddleButtonDrag, "Middle-Button Drag");
            AddAction(drag, RemapAction.NotificationCenter, "Notification Center");
            AddAction(drag, RemapAction.MissionControl, "Mission Control (1:1 Vertical)");
            AddAction(drag, RemapAction.AppExpose, "App Expos\u00E9 (1:1 Vertical)");
            AddAction(drag, RemapAction.VirtualDesktopSwipe, "Virtual Desktops (1:1 Horizontal)");
            AddAction(drag, RemapAction.Volume, "Volume \u2195 (Drag)");
            AddAction(drag, RemapAction.VolumeHorizontal, "Volume \u2194 (Horizontal)");
            AddAction(drag, RemapAction.Brightness, "Brightness \u2195 (Drag)");
            AddAction(drag, RemapAction.BrightnessHorizontal, "Brightness \u2194 (Horizontal)");
            AddAction(drag, RemapAction.PinchZoom, "Pinch Zoom (1:1)");
            slots["drag"] = drag;

            // CLICK & SCROLL: clean scroll-chord actions only.
            List<object> scroll = new List<object>();
            AddAction(scroll, RemapAction.None, "None");
            AddAction(scroll, RemapAction.PinchZoom, "Pinch Zoom (1:1)");
            AddAction(scroll, RemapAction.Rotate, "Rotate (Shift = 90\u00B0)");
            AddAction(scroll, RemapAction.SmartZoom, "Smart Zoom");
            AddAction(scroll, RemapAction.HorizontalScroll, "Horizontal Scroll");
            AddAction(scroll, RemapAction.SwiftScroll, "Swift Scroll (Fast)");
            AddAction(scroll, RemapAction.PreciseScrollChord, "Precise Scroll (Fine)");
            AddAction(scroll, RemapAction.VirtualDesktopSwipe, "Virtual Desktops (Switch)");
            AddAction(scroll, RemapAction.DesktopAndStart, "Show Desktop / Start Menu");
            AddAction(scroll, RemapAction.AppSwitcher, "App Switcher (Alt+Tab)");
            AddAction(scroll, RemapAction.WindowCycle, "Cycle App Windows");
            AddAction(scroll, RemapAction.WindowResize, "Resize Window");
            AddAction(scroll, RemapAction.ArrowKeys, "Arrow Keys (Left / Right)");
            AddAction(scroll, RemapAction.ArrowKeysVertical, "Arrow Keys (Up / Down)");
            AddAction(scroll, RemapAction.Volume, "Volume");
            AddAction(scroll, RemapAction.Brightness, "Brightness");
            AddAction(scroll, RemapAction.AudioDeviceSwitch, "Switch Audio Output");
            AddAction(scroll, RemapAction.BrowserBack, "Browser Back / Forward");
            AddAction(scroll, RemapAction.TabNext, "Switch Tabs");
            slots["scroll"] = scroll;

            // CLICK / MULTI-CLICK / HOLD / MODTAP: real working discrete actions.
            List<object> click = new List<object>();
            AddAction(click, RemapAction.DefaultPassThrough, "None (Default)");
            AddAction(click, RemapAction.KeyboardShortcut, "Keyboard Shortcut\u2026");
            AddAction(click, RemapAction.ToggleMmf, "Toggle Mac Mouse Fix (Gaming Mode)");
            AddAction(click, RemapAction.MissionControl, "Mission Control (Expos\u00E9)");
            AddAction(click, RemapAction.AppExpose, "App Expos\u00E9");
            AddAction(click, RemapAction.TaskView, "Task View (Win+Tab)");
            AddAction(click, RemapAction.ShowDesktop, "Show Desktop");
            AddAction(click, RemapAction.NotificationCenter, "Notification Center (Win+N)");
            AddAction(click, RemapAction.StartMenu, "Start Menu");
            AddAction(click, RemapAction.WindowsSearch, "Windows Search (Win+S)");
            AddAction(click, RemapAction.QuickLookPeek, "Quick Look / Peek");
            AddAction(click, RemapAction.SmartZoom, "Smart Zoom");
            AddAction(click, RemapAction.WindowCycle, "Cycle App Windows");
            AddAction(click, RemapAction.AudioDeviceSwitch, "Switch Audio Output");
            AddAction(click, RemapAction.BrowserBack, "Browser Back");
            AddAction(click, RemapAction.BrowserForward, "Browser Forward");
            AddAction(click, RemapAction.DesktopLeft, "Switch Desktop Left");
            AddAction(click, RemapAction.DesktopRight, "Switch Desktop Right");
            AddAction(click, RemapAction.TabPrev, "Previous Tab");
            AddAction(click, RemapAction.TabNext, "Next Tab");
            AddAction(click, RemapAction.SnapLeft, "Snap Window Left");
            AddAction(click, RemapAction.SnapRight, "Snap Window Right");
            AddAction(click, RemapAction.PrimaryClick, "Primary Click (Left)");
            AddAction(click, RemapAction.SecondaryClick, "Secondary Click (Right)");
            AddAction(click, RemapAction.MiddleClick, "Middle Click");
            AddAction(click, RemapAction.DoubleClickAction, "Double Click");
            AddAction(click, RemapAction.PlayPause, "Play / Pause Media");
            AddAction(click, RemapAction.MediaPrev, "Previous Track");
            AddAction(click, RemapAction.MediaNext, "Next Track");
            AddAction(click, RemapAction.VolumeMute, "Mute / Unmute");
            AddAction(click, RemapAction.VolumeUp, "Volume Up");
            AddAction(click, RemapAction.VolumeDown, "Volume Down");
            AddAction(click, RemapAction.BrightnessUp, "Brightness Up");
            AddAction(click, RemapAction.BrightnessDown, "Brightness Down");
            AddAction(click, RemapAction.Copy, "Copy (Ctrl+C)");
            AddAction(click, RemapAction.Paste, "Paste (Ctrl+V)");
            AddAction(click, RemapAction.StopScroll, "Stop Scroll Momentum");
            slots["click"] = click;

            // Extra trigger slots (Double-Click / Triple-Click / Hold / ModTap) default to None.
            List<object> triggerClick = new List<object>();
            AddAction(triggerClick, RemapAction.None, "None");
            for (int i = 1; i < click.Count; i++)
            {
                triggerClick.Add(click[i]);
            }
            slots["extraClick"] = triggerClick;

            return slots;
        }

        private List<object> BuildActionOptions()
        {
            List<object> list = new List<object>();
            AddAction(list, RemapAction.None, "None (Default)");
            AddAction(list, RemapAction.DefaultPassThrough, "System Default");
            AddAction(list, RemapAction.FourWayGestures, "Mission Control & Desktops (4-Way)");
            AddAction(list, RemapAction.VolumeBrightness, "Volume \u2195 & Brightness \u2194");
            AddAction(list, RemapAction.BrightnessVolume, "Brightness \u2195 & Volume \u2194");
            AddAction(list, RemapAction.VolumeHorizontal, "Volume \u2194 (Horizontal)");
            AddAction(list, RemapAction.BrightnessHorizontal, "Brightness \u2194 (Horizontal)");
            AddAction(list, RemapAction.RotateZoom, "Rotate & Zoom (Shift = 90\u00B0)");
            AddAction(list, RemapAction.NotificationCenter, "Notification Center");
            AddAction(list, RemapAction.MiddleButtonDrag, "Middle-Button Drag");
            AddAction(list, RemapAction.Rotate, "Rotate (Shift = 90\u00B0)");
            AddAction(list, RemapAction.ArrowKeysVertical, "Arrow Keys (Up / Down)");
            AddAction(list, RemapAction.AudioDeviceSwitch, "Switch Audio Output");
            AddAction(list, RemapAction.WindowCycle, "Cycle App Windows");
            AddAction(list, RemapAction.SwiftScroll, "Swift Scroll (Fast)");
            AddAction(list, RemapAction.PreciseScrollChord, "Precise Scroll (Fine)");
            AddAction(list, RemapAction.DesktopAndStart, "Show Desktop / Start Menu");
            AddAction(list, RemapAction.ToggleMmf, "Toggle Mac Mouse Fix (Gaming Mode)");
            AddAction(list, RemapAction.KeyboardShortcut, "Keyboard Shortcut\u2026");
            AddAction(list, RemapAction.PrimaryClick, "Primary Click (Left)");
            AddAction(list, RemapAction.SecondaryClick, "Secondary Click (Right)");
            AddAction(list, RemapAction.MiddleClick, "Middle Click");
            AddAction(list, RemapAction.DoubleClickAction, "Double Click");
            AddAction(list, RemapAction.VolumeMute, "Mute / Unmute");
            AddAction(list, RemapAction.VolumeUp, "Volume Up");
            AddAction(list, RemapAction.VolumeDown, "Volume Down");
            AddAction(list, RemapAction.MediaPrev, "Previous Track");
            AddAction(list, RemapAction.MediaNext, "Next Track");
            AddAction(list, RemapAction.BrightnessUp, "Brightness Up");
            AddAction(list, RemapAction.BrightnessDown, "Brightness Down");
            AddAction(list, RemapAction.QuickLookPeek, "Quick Look / Peek");
            AddAction(list, RemapAction.StartMenu, "Start Menu");
            AddAction(list, RemapAction.WindowsSearch, "Windows Search (Win+S)");
            AddAction(list, RemapAction.MissionControl, "Mission Control (1:1 Expos\u00E9)");
            AddAction(list, RemapAction.AppExpose, "App Expos\u00E9 (1:1)");
            AddAction(list, RemapAction.VirtualDesktopSwipe, "Virtual Desktops (1:1 Swipe)");
            AddAction(list, RemapAction.SmoothPanScroll, "Scroll & Navigate (Pan)");
            AddAction(list, RemapAction.WindowMove, "Move Window");
            AddAction(list, RemapAction.WindowResize, "Resize Window");
            AddAction(list, RemapAction.AppSwitcher, "App Switcher (Alt+Tab)");
            AddAction(list, RemapAction.ArrowKeys, "Arrow Keys (Left / Right)");
            AddAction(list, RemapAction.StopScroll, "Stop Scroll Momentum");
            AddAction(list, RemapAction.PinchZoom, "Pinch Zoom (1:1)");
            AddAction(list, RemapAction.SmartZoom, "Smart Zoom");
            AddAction(list, RemapAction.HorizontalScroll, "Horizontal Scroll");
            AddAction(list, RemapAction.Brightness, "Brightness");
            AddAction(list, RemapAction.Volume, "Volume");
            AddAction(list, RemapAction.TaskView, "Task View");
            AddAction(list, RemapAction.ShowDesktop, "Show Desktop");
            AddAction(list, RemapAction.DesktopLeft, "Switch Desktop Left");
            AddAction(list, RemapAction.DesktopRight, "Switch Desktop Right");
            AddAction(list, RemapAction.BrowserBack, "Browser Back");
            AddAction(list, RemapAction.BrowserForward, "Browser Forward");
            AddAction(list, RemapAction.TabPrev, "Previous Tab");
            AddAction(list, RemapAction.TabNext, "Next Tab");
            AddAction(list, RemapAction.SnapLeft, "Snap Window Left");
            AddAction(list, RemapAction.SnapRight, "Snap Window Right");
            AddAction(list, RemapAction.PlayPause, "Play / Pause Media");
            AddAction(list, RemapAction.Copy, "Copy (Ctrl+C)");
            AddAction(list, RemapAction.Paste, "Paste (Ctrl+V)");
            return list;
        }

        private static Dictionary<string, object> BuildButtonRemapDict(ButtonRemap b)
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
            bd["clickShortcutVk"] = b.ClickShortcutVk;
            bd["clickShortcutMods"] = b.ClickShortcutMods;
            bd["clickShortcutLabel"] = ButtonRemap.FormatShortcutLabel(b.ClickShortcutVk, b.ClickShortcutMods);
            bd["doubleClickShortcutVk"] = b.DoubleClickShortcutVk;
            bd["doubleClickShortcutMods"] = b.DoubleClickShortcutMods;
            bd["doubleClickShortcutLabel"] = ButtonRemap.FormatShortcutLabel(b.DoubleClickShortcutVk, b.DoubleClickShortcutMods);
            bd["holdShortcutVk"] = b.HoldShortcutVk;
            bd["holdShortcutMods"] = b.HoldShortcutMods;
            bd["holdShortcutLabel"] = ButtonRemap.FormatShortcutLabel(b.HoldShortcutVk, b.HoldShortcutMods);
            bd["requiredKeyMods"] = b.RequiredKeyMods;
            return bd;
        }

        private static void ApplyExtendedButtonFields(ButtonRemap remap, Dictionary<string, object> bd)
        {
            remap.ClickAction = (RemapAction)GetEnumInt(bd, "clickAction", (int)remap.ClickAction, typeof(RemapAction), 0, MmfConfig.MaxRemapAction);
            remap.ScrollAction = (RemapAction)GetEnumInt(bd, "scrollAction", (int)remap.ScrollAction, typeof(RemapAction), 0, MmfConfig.MaxRemapAction);
            remap.DragAction = (RemapAction)GetEnumInt(bd, "dragAction", (int)remap.DragAction, typeof(RemapAction), 0, MmfConfig.MaxRemapAction);
            remap.DoubleClickAction = (RemapAction)GetEnumInt(bd, "doubleClickAction", (int)remap.DoubleClickAction, typeof(RemapAction), 0, MmfConfig.MaxRemapAction);
            remap.TripleClickAction = (RemapAction)GetEnumInt(bd, "tripleClickAction", (int)remap.TripleClickAction, typeof(RemapAction), 0, MmfConfig.MaxRemapAction);
            remap.HoldAction = (RemapAction)GetEnumInt(bd, "holdAction", (int)remap.HoldAction, typeof(RemapAction), 0, MmfConfig.MaxRemapAction);
            remap.ClickShortcutVk = GetInt(bd, "clickShortcutVk", remap.ClickShortcutVk, 0, 255);
            remap.ClickShortcutMods = GetInt(bd, "clickShortcutMods", remap.ClickShortcutMods, 0, MmfConfig.KeyModAllMask);
            remap.DoubleClickShortcutVk = GetInt(bd, "doubleClickShortcutVk", remap.DoubleClickShortcutVk, 0, 255);
            remap.DoubleClickShortcutMods = GetInt(bd, "doubleClickShortcutMods", remap.DoubleClickShortcutMods, 0, MmfConfig.KeyModAllMask);
            remap.HoldShortcutVk = GetInt(bd, "holdShortcutVk", remap.HoldShortcutVk, 0, 255);
            remap.HoldShortcutMods = GetInt(bd, "holdShortcutMods", remap.HoldShortcutMods, 0, MmfConfig.KeyModAllMask);
            remap.RequiredKeyMods = GetInt(bd, "requiredKeyMods", remap.RequiredKeyMods, 0, MmfConfig.KeyModAllMask);
        }

        private static void AddAction(List<object> list, RemapAction action, string label)
        {
            Dictionary<string, object> opt = new Dictionary<string, object>();
            opt["id"] = action.ToString();
            opt["value"] = (int)action;
            opt["label"] = label;
            list.Add(opt);
        }

        private Dictionary<string, object> BuildConfigDict(MmfConfig c)
        {
            // The HTML/JS settings app (MmfSettingsApp.html) reads and writes config
            // with camelCase keys and string enum names (e.g. smoothness="High",
            // mode="Ptp"), so the wire contract below matches that exactly. Scalars
            // keep their JSON types; enums are emitted as their .ToString() name.
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["enabled"] = c.Enabled;
            d["defaultScrollMode"] = c.DefaultScrollMode.ToString();
            d["ptpBackend"] = MmfConfig.NormalizePtpBackend(c.PtpBackend);
            d["invertScroll"] = c.InvertScroll;
            d["speedScale"] = c.SpeedScale;
            d["fastScrollBoost"] = c.FastScrollBoost;
            d["inertiaStrength"] = c.InertiaStrength;
            d["shiftWheelHorizontal"] = c.ShiftWheelHorizontal;
            d["startWithWindows"] = c.StartWithWindows;
            d["smoothness"] = c.Smoothness.ToString();
            d["speed"] = c.Speed.ToString();
            d["preciseScroll"] = c.PreciseScroll;
            d["trackpadSimulation"] = c.TrackpadSimulation;
            d["momentumArrest"] = c.MomentumArrest.ToString();
            d["fastScrollEnabled"] = c.FastScrollEnabled;
            d["ctrlWheelZoom"] = c.CtrlWheelZoom;
            d["altWheelPrecise"] = c.AltWheelPrecise;
            d["darkMode"] = c.DarkMode;
            d["invertDrag"] = c.InvertDrag;
            d["disablePointerAccel"] = c.DisablePointerAccel;

            // Extended macOS fork parity global fields
            d["enableScroll"] = c.EnableScroll;
            d["enableButtons"] = c.EnableButtons;
            d["lockPointerDuringDrag"] = c.LockPointerDuringDrag;
            d["swiftScrollEnabled"] = c.SwiftScrollEnabled;
            d["modHorizontalMask"] = c.ModHorizontalMask;
            d["modZoomMask"] = c.ModZoomMask;
            d["modPreciseMask"] = c.ModPreciseMask;
            d["modSwiftMask"] = c.ModSwiftMask;
            d["rightClickDragEnabled"] = c.RightClickDragEnabled;
            d["clickHoldMs"] = c.ClickHoldMs;
            d["doubleClickWindowMs"] = c.DoubleClickWindowMs;
            d["modTapEnabled"] = c.ModTapEnabled;
            d["modTapButtonId"] = c.ModTapButtonId;
            d["modTapThresholdMs"] = c.ModTapThresholdMs;
            d["modTapLeftClickAction"] = c.ModTapLeftClickAction.ToString();
            d["modTapRightClickAction"] = c.ModTapRightClickAction.ToString();
            d["activeProfileName"] = string.IsNullOrEmpty(c.ActiveProfileName) ? ProfileManager.DefaultProfileName : c.ActiveProfileName;
            d["updateChannel"] = MmfConfig.NormalizeUpdateChannel(c.UpdateChannel);
            d["autoCheckUpdates"] = c.AutoCheckUpdates;
            d["customAppcastUrl"] = c.CustomAppcastUrl == null ? "" : c.CustomAppcastUrl;
            d["telemetryEnabled"] = c.TelemetryEnabled;
            d["telemetryEndpointUrl"] = c.TelemetryEndpointUrl == null ? "" : c.TelemetryEndpointUrl;

            List<object> rules = new List<object>();
            if (c.AppRules != null)
            {
                for (int i = 0; i < c.AppRules.Count; i++)
                {
                    PerAppRule r = c.AppRules[i];
                    if (r == null)
                    {
                        continue;
                    }
                    Dictionary<string, object> rd = new Dictionary<string, object>();
                    rd["processName"] = r.ProcessName == null ? "" : r.ProcessName;
                    rd["mode"] = r.Mode.ToString();
                    rd["invertScroll"] = r.InvertScroll;
                    rd["scrollDirectionOverride"] = r.ScrollDirectionOverride;
                    rd["overrideSpeed"] = r.OverrideSpeed;
                    rd["speedScale"] = r.SpeedScale;
                    rd["disableAll"] = r.DisableAll;
                    List<object> ovs = new List<object>();
                    if (r.ButtonOverrides != null)
                    {
                        for (int j = 0; j < r.ButtonOverrides.Count; j++)
                        {
                            ButtonRemap ov = r.ButtonOverrides[j];
                            if (ov != null)
                            {
                                ovs.Add(BuildButtonRemapDict(ov));
                            }
                        }
                    }
                    rd["buttonOverrides"] = ovs;
                    rules.Add(rd);
                }
            }
            d["appRules"] = rules;

            List<object> buttons = new List<object>();
            if (c.Buttons != null)
            {
                for (int i = 0; i < c.Buttons.Count; i++)
                {
                    ButtonRemap b = c.Buttons[i];
                    if (b == null)
                    {
                        continue;
                    }
                    buttons.Add(BuildButtonRemapDict(b));
                }
            }
            d["buttons"] = buttons;
            return d;
        }

        private static List<object> BuildDiscoveredList(DiscoveredCidButton[] buttons)
        {
            List<object> list = new List<object>();
            if (buttons != null)
            {
                for (int i = 0; i < buttons.Length; i++)
                {
                    DiscoveredCidButton b = buttons[i];
                    if (b == null)
                    {
                        continue;
                    }
                    Dictionary<string, object> bd = new Dictionary<string, object>();
                    bd["buttonId"] = b.ButtonId;
                    bd["cid"] = (int)b.Cid;
                    bd["displayName"] = b.DisplayName == null ? "" : b.DisplayName;
                    list.Add(bd);
                }
            }
            return list;
        }

        // ---- Config apply (Web -> MmfConfig) ----

        private void ApplyConfigDict(MmfConfig c, Dictionary<string, object> d)
        {
            c.Enabled = GetBool(d, "enabled", c.Enabled);
            c.DefaultScrollMode = (ScrollMode)GetEnumInt(d, "defaultScrollMode", (int)c.DefaultScrollMode, typeof(ScrollMode), 0, 2);
            if (d.ContainsKey("ptpBackend"))
            {
                c.PtpBackend = MmfConfig.NormalizePtpBackend(GetString(d, "ptpBackend", c.PtpBackend));
            }
            c.InvertScroll = GetBool(d, "invertScroll", c.InvertScroll);
            c.SpeedScale = ClampD(GetDouble(d, "speedScale", c.SpeedScale), 0.25, 4.0);
            c.FastScrollBoost = ClampD(GetDouble(d, "fastScrollBoost", c.FastScrollBoost), 1.0, 4.0);
            c.InertiaStrength = ClampD(GetDouble(d, "inertiaStrength", c.InertiaStrength), 0.25, 2.5);
            c.ShiftWheelHorizontal = GetBool(d, "shiftWheelHorizontal", c.ShiftWheelHorizontal);
            c.StartWithWindows = GetBool(d, "startWithWindows", c.StartWithWindows);
            c.Smoothness = (SmoothnessPreset)GetEnumInt(d, "smoothness", (int)c.Smoothness, typeof(SmoothnessPreset), 0, 2);
            c.Speed = (SpeedPreset)GetEnumInt(d, "speed", (int)c.Speed, typeof(SpeedPreset), 0, 3);
            c.PreciseScroll = GetBool(d, "preciseScroll", c.PreciseScroll);
            c.TrackpadSimulation = GetBool(d, "trackpadSimulation", c.TrackpadSimulation);
            c.MomentumArrest = (MomentumArrestMode)GetEnumInt(d, "momentumArrest", (int)c.MomentumArrest, typeof(MomentumArrestMode), 0, 2);
            c.FastScrollEnabled = GetBool(d, "fastScrollEnabled", c.FastScrollEnabled);
            c.CtrlWheelZoom = GetBool(d, "ctrlWheelZoom", c.CtrlWheelZoom);
            c.AltWheelPrecise = GetBool(d, "altWheelPrecise", c.AltWheelPrecise);
            c.DarkMode = GetBool(d, "darkMode", c.DarkMode);
            c.InvertDrag = GetBool(d, "invertDrag", c.InvertDrag);
            c.DisablePointerAccel = GetBool(d, "disablePointerAccel", c.DisablePointerAccel);

            c.EnableScroll = GetBool(d, "enableScroll", c.EnableScroll);
            c.EnableButtons = GetBool(d, "enableButtons", c.EnableButtons);
            c.LockPointerDuringDrag = GetBool(d, "lockPointerDuringDrag", c.LockPointerDuringDrag);
            c.SwiftScrollEnabled = GetBool(d, "swiftScrollEnabled", c.SwiftScrollEnabled);
            c.ModHorizontalMask = GetInt(d, "modHorizontalMask", c.ModHorizontalMask, 0, MmfConfig.KeyModAllMask);
            c.ModZoomMask = GetInt(d, "modZoomMask", c.ModZoomMask, 0, MmfConfig.KeyModAllMask);
            c.ModPreciseMask = GetInt(d, "modPreciseMask", c.ModPreciseMask, 0, MmfConfig.KeyModAllMask);
            c.ModSwiftMask = GetInt(d, "modSwiftMask", c.ModSwiftMask, 0, MmfConfig.KeyModAllMask);
            c.RightClickDragEnabled = GetBool(d, "rightClickDragEnabled", c.RightClickDragEnabled);
            c.ClickHoldMs = GetInt(d, "clickHoldMs", c.ClickHoldMs, MmfConfig.ClickHoldMsMin, MmfConfig.ClickHoldMsMax);
            c.DoubleClickWindowMs = GetInt(d, "doubleClickWindowMs", c.DoubleClickWindowMs, MmfConfig.DoubleClickWindowMsMin, MmfConfig.DoubleClickWindowMsMax);
            c.ModTapEnabled = GetBool(d, "modTapEnabled", c.ModTapEnabled);
            c.ModTapButtonId = GetInt(d, "modTapButtonId", c.ModTapButtonId, MmfConfig.ButtonRight, int.MaxValue);
            c.ModTapThresholdMs = GetInt(d, "modTapThresholdMs", c.ModTapThresholdMs, MmfConfig.ModTapThresholdMsMin, MmfConfig.ModTapThresholdMsMax);
            c.ModTapLeftClickAction = (RemapAction)GetEnumInt(d, "modTapLeftClickAction", (int)c.ModTapLeftClickAction, typeof(RemapAction), 0, MmfConfig.MaxRemapAction);
            c.ModTapRightClickAction = (RemapAction)GetEnumInt(d, "modTapRightClickAction", (int)c.ModTapRightClickAction, typeof(RemapAction), 0, MmfConfig.MaxRemapAction);
            string activeProf = GetString(d, "activeProfileName", c.ActiveProfileName);
            if (!string.IsNullOrEmpty(activeProf))
            {
                c.ActiveProfileName = activeProf;
            }
            if (d.ContainsKey("updateChannel"))
            {
                c.UpdateChannel = MmfConfig.NormalizeUpdateChannel(GetString(d, "updateChannel", c.UpdateChannel));
            }
            if (d.ContainsKey("autoCheckUpdates"))
            {
                c.AutoCheckUpdates = GetBool(d, "autoCheckUpdates", c.AutoCheckUpdates);
            }
            if (d.ContainsKey("customAppcastUrl"))
            {
                string candidateAppcast = GetString(d, "customAppcastUrl", c.CustomAppcastUrl).Trim();
                if (IsValidHttpsOrLoopbackUrl(candidateAppcast))
                {
                    c.CustomAppcastUrl = candidateAppcast;
                }
            }
            if (d.ContainsKey("telemetryEnabled"))
            {
                c.TelemetryEnabled = GetBool(d, "telemetryEnabled", c.TelemetryEnabled);
            }
            if (d.ContainsKey("telemetryEndpointUrl"))
            {
                string candidateTelemetry = GetString(d, "telemetryEndpointUrl", c.TelemetryEndpointUrl).Trim();
                if (IsValidHttpsOrLoopbackUrl(candidateTelemetry))
                {
                    c.TelemetryEndpointUrl = candidateTelemetry;
                }
            }

            ApplyAppRules(c, d);
            ApplyButtons(c, d);
        }

        private void ApplyAppRules(MmfConfig c, Dictionary<string, object> d)
        {
            if (!d.ContainsKey("appRules"))
            {
                return;
            }
            object[] arr = CoerceToArray(d["appRules"]);
            if (arr == null)
            {
                return;
            }
            List<PerAppRule> rules = new List<PerAppRule>();
            for (int i = 0; i < arr.Length; i++)
            {
                Dictionary<string, object> rd = arr[i] as Dictionary<string, object>;
                if (rd == null)
                {
                    continue;
                }
                PerAppRule r = new PerAppRule();
                r.ProcessName = GetString(rd, "processName", "");
                r.Mode = (ScrollMode)GetEnumInt(rd, "mode", 0, typeof(ScrollMode), 0, 2);
                bool inv = GetBool(rd, "invertScroll", false);
                if (rd.ContainsKey("scrollDirectionOverride") && rd["scrollDirectionOverride"] != null)
                {
                    int dirOv = GetInt(rd, "scrollDirectionOverride", 0, MmfConfig.ScrollDirInherit, MmfConfig.ScrollDirForceInverted);
                    r.SetScrollDirectionOverride(dirOv);
                    if (dirOv == MmfConfig.ScrollDirInherit && inv)
                    {
                        r.InvertScroll = true;
                    }
                }
                else
                {
                    r.InvertScroll = inv;
                    r.ScrollDirectionOverride = inv ? MmfConfig.ScrollDirForceInverted : MmfConfig.ScrollDirInherit;
                }
                r.OverrideSpeed = GetBool(rd, "overrideSpeed", false);
                r.SpeedScale = ClampD(GetDouble(rd, "speedScale", 1.0), 0.25, 4.0);
                r.DisableAll = GetBool(rd, "disableAll", false);

                if (rd.ContainsKey("buttonOverrides"))
                {
                    object[] ovArr = CoerceToArray(rd["buttonOverrides"]);
                    if (ovArr != null)
                    {
                        Dictionary<int, bool> seenOv = new Dictionary<int, bool>();
                        for (int j = 0; j < ovArr.Length; j++)
                        {
                            Dictionary<string, object> obd = ovArr[j] as Dictionary<string, object>;
                            if (obd == null) continue;
                            int bid = GetInt(obd, "buttonId", 0, MmfConfig.ButtonRight, int.MaxValue);
                            if (bid < MmfConfig.ButtonRight || seenOv.ContainsKey(bid)) continue;
                            seenOv[bid] = true;
                            ButtonRemap ov = new ButtonRemap();
                            ov.ButtonId = bid;
                            ov.Cid = (ushort)GetInt(obd, "cid", 0, 0, 0xFFFF);
                            ov.DisplayName = MmfConfig.CleanButtonDisplayName(GetString(obd, "displayName", ""), ov.Cid, bid);
                            ov.ClickAction = RemapAction.DefaultPassThrough;
                            ov.ScrollAction = RemapAction.None;
                            ov.DragAction = RemapAction.None;
                            ApplyExtendedButtonFields(ov, obd);
                            r.ButtonOverrides.Add(ov);
                        }
                    }
                }

                if (!string.IsNullOrEmpty(r.ProcessName))
                {
                    rules.Add(r);
                }
            }
            c.AppRules = rules;
        }

        // JavaScriptSerializer may hand back either object[] or ArrayList (both
        // implement IList) depending on the payload shape, so coerce any IList to
        // object[] rather than assuming the concrete type.
        private static object[] CoerceToArray(object raw)
        {
            object[] arr = raw as object[];
            if (arr != null)
            {
                return arr;
            }
            System.Collections.IList ilist = raw as System.Collections.IList;
            if (ilist == null)
            {
                return null;
            }
            object[] tmp = new object[ilist.Count];
            ilist.CopyTo(tmp, 0);
            return tmp;
        }

        private void ApplyButtons(MmfConfig c, Dictionary<string, object> d)
        {
            if (!d.ContainsKey("buttons"))
            {
                return;
            }
            object[] arr = CoerceToArray(d["buttons"]);
            if (arr == null)
            {
                return;
            }

            // Reconcile c.Buttons against the incoming list so deleting an extra
            // button (buttonId >= 6 or opt-in buttonId == 2) actually removes it
            // instead of resurrecting it on PushState(). Standard buttons (3, 4, 5)
            // are always preserved, and kept buttons retain their Cid and clean DisplayName.
            Dictionary<int, ButtonRemap> existingById = new Dictionary<int, ButtonRemap>();
            if (c.Buttons != null)
            {
                for (int i = 0; i < c.Buttons.Count; i++)
                {
                    ButtonRemap eb = c.Buttons[i];
                    if (eb != null && !existingById.ContainsKey(eb.ButtonId))
                    {
                        existingById[eb.ButtonId] = eb;
                    }
                }
            }

            List<ButtonRemap> reconciled = new List<ButtonRemap>();
            Dictionary<int, bool> seenIds = new Dictionary<int, bool>();

            for (int i = 0; i < arr.Length; i++)
            {
                Dictionary<string, object> bd = arr[i] as Dictionary<string, object>;
                if (bd == null)
                {
                    continue;
                }
                int buttonId = GetInt(bd, "buttonId", 0, MmfConfig.ButtonRight, int.MaxValue);
                if (buttonId < MmfConfig.ButtonRight || seenIds.ContainsKey(buttonId))
                {
                    continue;
                }
                seenIds[buttonId] = true;

                int incomingCid = GetInt(bd, "cid", 0, 0, 0xFFFF);
                string incomingName = GetString(bd, "displayName", "");

                ButtonRemap remap;
                if (existingById.ContainsKey(buttonId))
                {
                    remap = existingById[buttonId];
                    if (incomingCid != 0)
                    {
                        remap.Cid = (ushort)incomingCid;
                    }
                    string nameCandidate = !string.IsNullOrEmpty(incomingName) ? incomingName : remap.DisplayName;
                    remap.DisplayName = MmfConfig.CleanButtonDisplayName(nameCandidate, remap.Cid, remap.ButtonId);
                }
                else
                {
                    remap = new ButtonRemap();
                    remap.ButtonId = buttonId;
                    remap.Cid = (ushort)incomingCid;
                    remap.DisplayName = MmfConfig.CleanButtonDisplayName(incomingName, remap.Cid, buttonId);
                    remap.ClickAction = RemapAction.DefaultPassThrough;
                    remap.ScrollAction = RemapAction.None;
                    remap.DragAction = MmfConfig.IsThumbGestureCid(remap.Cid) ? RemapAction.FourWayGestures : RemapAction.None;
                }

                ApplyExtendedButtonFields(remap, bd);
                reconciled.Add(remap);
            }

            // Guarantee standard buttons 3, 4, 5 always remain present.
            int[] stdIds = new int[] { MmfConfig.ButtonMiddle, MmfConfig.ButtonBack, MmfConfig.ButtonForward };
            for (int s = 0; s < stdIds.Length; s++)
            {
                int stdId = stdIds[s];
                if (!seenIds.ContainsKey(stdId))
                {
                    if (existingById.ContainsKey(stdId))
                    {
                        reconciled.Add(existingById[stdId]);
                    }
                    else
                    {
                        ButtonRemap added = new ButtonRemap();
                        added.ButtonId = stdId;
                        added.Cid = 0;
                        added.DisplayName = MmfConfig.DefaultDisplayNameForButton(stdId, 0);
                        added.ClickAction = RemapAction.DefaultPassThrough;
                        added.ScrollAction = RemapAction.None;
                        added.DragAction = RemapAction.None;
                        reconciled.Add(added);
                    }
                }
            }

            c.Buttons = reconciled;
        }

        private void SaveAndBroadcast()
        {
            try
            {
                _currentConfig.Save();
            }
            catch (Exception)
            {
            }
            MmfConfig.NotifyChanged(_currentConfig);
            if (_onConfigChanged != null)
            {
                _onConfigChanged();
            }
        }

        // ---- JSON read helpers (JavaScriptSerializer yields boxed values) ----

        private static bool GetBool(Dictionary<string, object> d, string key, bool fallback)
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
            try
            {
                return Convert.ToBoolean(v, CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static int GetInt(Dictionary<string, object> d, string key, int fallback, int min, int max)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            int result;
            try
            {
                result = Convert.ToInt32(d[key], CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return fallback;
            }
            if (result < min)
            {
                return min;
            }
            if (result > max)
            {
                return max;
            }
            return result;
        }

        private static double GetDouble(Dictionary<string, object> d, string key, double fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            try
            {
                return Convert.ToDouble(d[key], CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static string GetString(Dictionary<string, object> d, string key, string fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            return Convert.ToString(d[key], CultureInfo.InvariantCulture);
        }

        // Reads an enum value that the web UI sends as its name (e.g. "High", "Ptp").
        // Falls back to parsing a numeric value, then to the supplied default, so a
        // malformed or missing field never throws and never corrupts config.
        private static int GetEnumInt(Dictionary<string, object> d, string key, int fallback, Type enumType, int min, int max)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            object raw = d[key];
            string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(s))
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
                    // not a name; fall through to numeric parse
                }
            }
            return GetInt(d, key, fallback, min, max);
        }

        private static double ClampD(double value, double min, double max)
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

        private static string GetExePath()
        {
            try
            {
                Assembly asm = Assembly.GetEntryAssembly();
                if (asm == null)
                {
                    asm = Assembly.GetExecutingAssembly();
                }
                if (asm != null)
                {
                    return asm.Location;
                }
            }
            catch (Exception)
            {
            }
            return Application.ExecutablePath;
        }

        // P1-9 fix: marshal onto the UI thread when IsHandleCreated; NEVER execute
        // UI/WebView2 actions inline on a background thread when !IsHandleCreated.
        private void BeginInvokeSafe(MethodInvoker action)
        {
            if (action == null)
            {
                return;
            }
            try
            {
                if (IsDisposed || !IsHandleCreated)
                {
                    return;
                }
                if (InvokeRequired)
                {
                    BeginInvoke(action);
                }
                else
                {
                    action();
                }
            }
            catch (Exception)
            {
            }
        }

        // ---- Immersive dark-mode + rounded-corner chrome (dwmapi) ----

        private void ApplyImmersiveChrome(bool dark)
        {
            if (!IsHandleCreated)
            {
                return;
            }
            int useDark = dark ? 1 : 0;
            // Try the modern attribute (20) first, then the pre-20H1 fallback (19).
            int hr = Dwm.DwmSetWindowAttribute(Handle, Dwm.DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
            if (hr != 0)
            {
                Dwm.DwmSetWindowAttribute(Handle, Dwm.DWMWA_USE_IMMERSIVE_DARK_MODE_FALLBACK, ref useDark, sizeof(int));
            }

            // Round the corners only when the window is floating; a maximized window must
            // sit flush to the work-area edges with no rounding so no wallpaper peeks in.
            bool maximized = (WindowState == FormWindowState.Maximized);
            int corner = maximized ? Dwm.DWMWCP_DONOTROUND : Dwm.DWMWCP_ROUND;
            Dwm.DwmSetWindowAttribute(Handle, Dwm.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            // Kill the native DWM 1px border line so no stray white/gray hairline shows
            // against the frameless card. COLORREF is 0x00BBGGRR, but DWMWA_COLOR_NONE
            // (0xFFFFFFFE) tells DWM to draw no border color at all.
            int noBorder = unchecked((int)Dwm.DWMWA_COLOR_NONE);
            Dwm.DwmSetWindowAttribute(Handle, Dwm.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));

            // A 1px bottom frame extension keeps Windows 11's crisp drop shadow on the
            // frameless window without reintroducing a white top bar.
            try
            {
                Dwm.MARGINS m = new Dwm.MARGINS();
                m.cxLeftWidth = 0;
                m.cxRightWidth = 0;
                m.cyTopHeight = 0;
                m.cyBottomHeight = 1;
                Dwm.DwmExtendFrameIntoClientArea(Handle, ref m);
            }
            catch (Exception)
            {
            }
        }

        // Keep DWM corner preference and the web UI in sync whenever the window resizes
        // or toggles maximize/restore/minimize.
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (IsHandleCreated)
            {
                bool maximized = (WindowState == FormWindowState.Maximized);
                int corner = maximized ? Dwm.DWMWCP_DONOTROUND : Dwm.DWMWCP_ROUND;
                Dwm.DwmSetWindowAttribute(Handle, Dwm.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            }
            PushWindowState();
        }

        private static class Dwm
        {
            public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
            public const int DWMWA_USE_IMMERSIVE_DARK_MODE_FALLBACK = 19;
            public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
            public const int DWMWA_BORDER_COLOR = 34;
            public const int DWMWCP_DONOTROUND = 1;
            public const int DWMWCP_ROUND = 2;
            public const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

            [StructLayout(LayoutKind.Sequential)]
            public struct MARGINS
            {
                public int cxLeftWidth;
                public int cxRightWidth;
                public int cyTopHeight;
                public int cyBottomHeight;
            }

            [DllImport("dwmapi.dll", PreserveSig = true)]
            public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

            [DllImport("dwmapi.dll", PreserveSig = true)]
            public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);
        }

        // ---- Frameless window Win32 plumbing ----

        private static class Win32
        {
            public const int WM_NCCALCSIZE = 0x0083;
            public const int WM_NCHITTEST = 0x0084;
            public const int WM_GETMINMAXINFO = 0x0024;
            public const int WM_NCLBUTTONDOWN = 0x00A1;
            public const int WM_DPICHANGED = 0x02E0;
            public const uint SWP_NOZORDER = 0x0004;
            public const uint SWP_NOACTIVATE = 0x0010;

            public const int HTCAPTION = 2;
            public const int HTLEFT = 10;
            public const int HTRIGHT = 11;
            public const int HTTOP = 12;
            public const int HTTOPLEFT = 13;
            public const int HTTOPRIGHT = 14;
            public const int HTBOTTOM = 15;
            public const int HTBOTTOMLEFT = 16;
            public const int HTBOTTOMRIGHT = 17;

            public const int MONITOR_DEFAULTTONEAREST = 2;

            [StructLayout(LayoutKind.Sequential)]
            public struct RECT
            {
                public int left;
                public int top;
                public int right;
                public int bottom;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct POINT
            {
                public int x;
                public int y;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct MONITORINFO
            {
                public int cbSize;
                public RECT rcMonitor;
                public RECT rcWork;
                public int dwFlags;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct MINMAXINFO
            {
                public POINT ptReserved;
                public POINT ptMaxSize;
                public POINT ptMaxPosition;
                public POINT ptMinTrackSize;
                public POINT ptMaxTrackSize;
            }

            // Only the first rectangle (rgrc[0]) of NCCALCSIZE_PARAMS matters here; the
            // remaining two source rects and the window-pos pointer are carried through
            // untouched so the round-trip Marshal preserves them.
            [StructLayout(LayoutKind.Sequential)]
            public struct NCCALCSIZE_PARAMS
            {
                public RECT rgrc0;
                public RECT rgrc1;
                public RECT rgrc2;
                public IntPtr lppos;
            }

            [DllImport("user32.dll")]
            public static extern bool ReleaseCapture();

            [DllImport("user32.dll")]
            public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

            [DllImport("user32.dll")]
            public static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);

            [DllImport("user32.dll")]
            public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

            // Live WS_MAXIMIZE style bit. More reliable than Form.WindowState inside
            // WM_NCCALCSIZE: during the maximize transition WindowState has not flipped
            // yet, so the work-area clamp would be skipped and DefWindowProc's inflated
            // maximized rect (cxFrame + cxPaddedBorder per side) leaks through.
            [DllImport("user32.dll")]
            public static extern bool IsZoomed(IntPtr hwnd);

            public const int SW_RESTORE = 9;
            public const int SW_SHOW = 5;

            [DllImport("user32.dll")]
            public static extern bool SetForegroundWindow(IntPtr hWnd);

            [DllImport("user32.dll")]
            public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

            [DllImport("user32.dll")]
            public static extern bool IsIconic(IntPtr hWnd);

            // Foreground-lock defeat: AttachThreadInput ties our input queue to the
            // current foreground thread so SetForegroundWindow / BringWindowToTop from
            // the background tray process are honored instead of silently refused.
            [DllImport("user32.dll")]
            public static extern IntPtr GetForegroundWindow();

            [DllImport("user32.dll")]
            public static extern bool BringWindowToTop(IntPtr hWnd);

            [DllImport("user32.dll")]
            public static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);

            [DllImport("user32.dll")]
            public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

            [DllImport("kernel32.dll")]
            public static extern uint GetCurrentThreadId();

            // Real per-monitor DPI of the window (Windows 10 1607+), used to scale
            // the frameless card from its 96-DPI base to the monitor's true DPI.
            [DllImport("user32.dll")]
            public static extern uint GetDpiForWindow(IntPtr hWnd);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        }

        // ---- Close / lifecycle ----

        public void AllowRealClose()
        {
            _allowRealClose = true;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            StopDebugStream();
            if (!_allowRealClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (_captureArmed && _cancelCaptureButton != null)
                {
                    _captureArmed = false;
                    _cancelCaptureButton();
                }
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopDebugStream();
                if (_debugTimer != null)
                {
                    try { _debugTimer.Tick -= OnDebugTimerTick; } catch (Exception) { }
                    try { _debugTimer.Dispose(); } catch (Exception) { }
                    _debugTimer = null;
                }
                if (_webView != null)
                {
                    try
                    {
                        if (_webView.CoreWebView2 != null)
                        {
                            _webView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                        }
                    }
                    catch (Exception)
                    {
                    }
                    _webView.Dispose();
                    _webView = null;
                }
                if (_windowIcon != null)
                {
                    try { Icon = null; } catch (Exception) { }
                }
            }
            base.Dispose(disposing);
            if (disposing && _windowIcon != null)
            {
                try { _windowIcon.Dispose(); } catch (Exception) { }
                _windowIcon = null;
            }
        }
    }
}
