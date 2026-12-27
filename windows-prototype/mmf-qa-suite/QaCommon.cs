// QaCommon.cs -- Shared helpers for MmfQaRunner (pure C# 5.0, .NET 4.8, /platform:x64).
// Provides Win32 P/Invokes, Core Audio volume backup/restore, Magnification SmartZoom probe,
// config.ini read/write/backup/SHA256 verification, MmfWinBridge process & log manager,
// scroll_debug.log invariant parser, MmfQaTarget HTTP client, and JSON report builder.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace MmfQaSuite
{
    public static class QaWin32
    {
        public const int INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_UNICODE = 0x0004;

        public const ushort VK_TAB = 0x09;
        public const ushort VK_RETURN = 0x0D;
        public const ushort VK_SHIFT = 0x10;
        public const ushort VK_CONTROL = 0x11;
        public const ushort VK_MENU = 0x12;
        public const ushort VK_ESCAPE = 0x1B;
        public const ushort VK_HOME = 0x24;
        public const ushort VK_LEFT = 0x25;
        public const ushort VK_UP = 0x26;
        public const ushort VK_RIGHT = 0x27;
        public const ushort VK_DOWN = 0x28;
        public const ushort VK_LWIN = 0x5B;

        public const uint SPI_GETMOUSE = 0x0003;
        public const uint SPI_SETMOUSE = 0x0004;
        public const uint SPIF_SENDCHANGE = 0x0002;

        public const int SW_RESTORE = 9;
        public const int SW_SHOW = 5;
        public const uint MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public int type;
            public INPUTUNION u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO
        {
            public int cbSize;
            public uint flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        public const uint GUI_INMENUMODE = 0x00000004;
        public const uint GUI_SYSTEMMENUMODE = 0x00000008;

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        public static bool IsKeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        public static void SendKey(ushort vk, bool keyUp, bool extended)
        {
            INPUT[] arr = new INPUT[1];
            arr[0].type = INPUT_KEYBOARD;
            arr[0].u.ki.wVk = vk;
            arr[0].u.ki.wScan = 0;
            arr[0].u.ki.dwFlags = (keyUp ? KEYEVENTF_KEYUP : 0u) | (extended ? KEYEVENTF_EXTENDEDKEY : 0u);
            arr[0].u.ki.time = 0;
            arr[0].u.ki.dwExtraInfo = UIntPtr.Zero;
            SendInput(1, arr, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void TapKey(ushort vk, bool extended)
        {
            SendKey(vk, false, extended);
            Thread.Sleep(25);
            SendKey(vk, true, extended);
            Thread.Sleep(35);
        }

        public static void TypeUnicodeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                INPUT[] arr = new INPUT[2];
                arr[0].type = INPUT_KEYBOARD;
                arr[0].u.ki.wVk = 0;
                arr[0].u.ki.wScan = (ushort)ch;
                arr[0].u.ki.dwFlags = KEYEVENTF_UNICODE;

                arr[1].type = INPUT_KEYBOARD;
                arr[1].u.ki.wVk = 0;
                arr[1].u.ki.wScan = (ushort)ch;
                arr[1].u.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;

                SendInput(2, arr, Marshal.SizeOf(typeof(INPUT)));
                Thread.Sleep(12);
            }
        }

        public static void ReleaseAllModifiers()
        {
            ushort[] mods = new ushort[] { VK_MENU, VK_SHIFT, VK_CONTROL, VK_LWIN };
            for (int i = 0; i < mods.Length; i++)
            {
                if (IsKeyDown(mods[i]))
                {
                    SendKey(mods[i], true, mods[i] == VK_LWIN);
                    Thread.Sleep(15);
                }
            }
        }

        public static int[] GetMouseAccelParams()
        {
            int[] p = new int[3];
            SystemParametersInfo(SPI_GETMOUSE, 0, p, 0);
            return p;
        }

        public static bool SetMouseAccelParams(int[] p)
        {
            if (p == null || p.Length < 3) return false;
            return SystemParametersInfo(SPI_SETMOUSE, 0, p, SPIF_SENDCHANGE);
        }

        public static bool GetMonitorWorkArea(IntPtr hWnd, out RECT rcWork)
        {
            rcWork = new RECT();
            IntPtr mon = MonitorFromWindow(hWnd, MONITOR_DEFAULTTONEAREST);
            if (mon == IntPtr.Zero) return false;
            MONITORINFO mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (!GetMonitorInfo(mon, ref mi)) return false;
            rcWork = mi.rcWork;
            return true;
        }

        public static bool GetClientScreenRect(IntPtr hWnd, out RECT rcScreen)
        {
            rcScreen = new RECT();
            RECT cr;
            if (!GetClientRect(hWnd, out cr)) return false;
            POINT tl = new POINT();
            tl.X = cr.Left;
            tl.Y = cr.Top;
            POINT br = new POINT();
            br.X = cr.Right;
            br.Y = cr.Bottom;
            if (!ClientToScreen(hWnd, ref tl) || !ClientToScreen(hWnd, ref br)) return false;
            rcScreen.Left = tl.X;
            rcScreen.Top = tl.Y;
            rcScreen.Right = br.X;
            rcScreen.Bottom = br.Y;
            return true;
        }

        public static bool GetDwmExtendedFrameBounds(IntPtr hWnd, out RECT rcFrame)
        {
            rcFrame = new RECT();
            try
            {
                return DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rcFrame, Marshal.SizeOf(typeof(RECT))) == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static double GetWindowDpiScale(IntPtr hWnd)
        {
            try
            {
                uint dpi = GetDpiForWindow(hWnd);
                if (dpi >= 72) return dpi / 96.0;
            }
            catch (Exception)
            {
            }
            return 1.0;
        }

        public static bool IsWindowInMenuMode(IntPtr hWnd, out uint gtiFlags)
        {
            gtiFlags = 0;
            if (hWnd == IntPtr.Zero) return false;
            uint pid;
            uint tid = GetWindowThreadProcessId(hWnd, out pid);
            if (tid == 0) return false;
            GUITHREADINFO gti = new GUITHREADINFO();
            gti.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
            if (!GetGUIThreadInfo(tid, ref gti)) return false;
            gtiFlags = gti.flags;
            return (gti.flags & (GUI_INMENUMODE | GUI_SYSTEMMENUMODE)) != 0;
        }
    }

    public sealed class SmartZoomProbe : IDisposable
    {
        [DllImport("Magnification.dll")]
        private static extern bool MagInitialize();

        [DllImport("Magnification.dll")]
        private static extern bool MagUninitialize();

        [DllImport("Magnification.dll")]
        private static extern bool MagGetFullscreenTransform(out float pMagLevel, out int pxOffset, out int pyOffset);

        [DllImport("Magnification.dll")]
        private static extern bool MagSetFullscreenTransform(float magLevel, int xOffset, int yOffset);

        private bool _initialized;

        public SmartZoomProbe()
        {
            try
            {
                _initialized = MagInitialize();
            }
            catch (Exception)
            {
                _initialized = false;
            }
        }

        public bool IsAvailable { get { return _initialized; } }

        public bool TryGetLevel(out float magLevel, out int xOff, out int yOff)
        {
            magLevel = 1.0f;
            xOff = 0;
            yOff = 0;
            if (!_initialized) return false;
            try
            {
                return MagGetFullscreenTransform(out magLevel, out xOff, out yOff);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void ResetToNormal()
        {
            if (!_initialized) return;
            try
            {
                MagSetFullscreenTransform(1.0f, 0, 0);
            }
            catch (Exception)
            {
            }
        }

        public void Dispose()
        {
            if (_initialized)
            {
                try { MagUninitialize(); }
                catch (Exception) { }
                _initialized = false;
            }
        }
    }

    public sealed class AudioVolumeHelper : IDisposable
    {
        private const int EDataFlowRender = 0;
        private const int ERoleMultimedia = 1;
        private const int ClsCtxAll = 23;
        private static readonly Guid ClsidMMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IidIAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            [PreserveSig] int OpenPropertyStore(int stgmAccess, out IntPtr ppProperties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            [PreserveSig] int GetState(out uint pdwState);
        }

        [ComImport]
        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int GetChannelCount(out uint pnChannelCount);
            [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, IntPtr pguidEventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, IntPtr pguidEventContext);
            [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
            [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, IntPtr pguidEventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, IntPtr pguidEventContext);
            [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, IntPtr pguidEventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        private IMMDeviceEnumerator _enumerator;
        private IAudioEndpointVolume _endpoint;

        private IAudioEndpointVolume EnsureEndpoint()
        {
            if (_endpoint != null) return _endpoint;
            IMMDevice dev = null;
            try
            {
                if (_enumerator == null)
                {
                    Type t = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator, false);
                    if (t == null) return null;
                    _enumerator = Activator.CreateInstance(t) as IMMDeviceEnumerator;
                    if (_enumerator == null) return null;
                }
                if (_enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleMultimedia, out dev) != 0 || dev == null)
                {
                    return null;
                }
                Guid iid = IidIAudioEndpointVolume;
                object raw;
                if (dev.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out raw) == 0)
                {
                    _endpoint = raw as IAudioEndpointVolume;
                }
                return _endpoint;
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                if (dev != null)
                {
                    try { Marshal.ReleaseComObject(dev); } catch (Exception) { }
                }
            }
        }

        public bool TryGetVolume(out float scalar, out bool muted)
        {
            scalar = 0f;
            muted = false;
            IAudioEndpointVolume ep = EnsureEndpoint();
            if (ep == null) return false;
            try
            {
                return ep.GetMasterVolumeLevelScalar(out scalar) == 0 && ep.GetMute(out muted) == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool TrySetVolume(float scalar, bool muted)
        {
            IAudioEndpointVolume ep = EnsureEndpoint();
            if (ep == null) return false;
            if (scalar < 0f) scalar = 0f;
            if (scalar > 1f) scalar = 1f;
            try
            {
                bool ok1 = ep.SetMasterVolumeLevelScalar(scalar, IntPtr.Zero) == 0;
                bool ok2 = ep.SetMute(muted, IntPtr.Zero) == 0;
                return ok1 && ok2;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (_endpoint != null)
            {
                try { Marshal.ReleaseComObject(_endpoint); } catch (Exception) { }
                _endpoint = null;
            }
            if (_enumerator != null)
            {
                try { Marshal.ReleaseComObject(_enumerator); } catch (Exception) { }
                _enumerator = null;
            }
        }
    }

    public sealed class ConfigSnapshot
    {
        public string ConfigPath;
        public string BackupPath;
        public bool Existed;
        public string Sha256;
        public bool HasVolume;
        public float OrigVolume;
        public bool OrigMuted;
        public int[] OrigMouseAccel;
        public bool HadStartupReg;
        public string OrigStartupRegValue;
    }

    public static class ConfigIniHelper
    {
        public const string StartupRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string StartupValueName = "MacMouseFix";

        public static string DefaultConfigPath
        {
            get
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(Path.Combine(appData, "MacMouseFix"), "config.ini");
            }
        }

        public static string ComputeSha256(string filePath)
        {
            if (!File.Exists(filePath)) return "";
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
        }

        public static string ReadStartupRegValue()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(StartupRegPath, false))
            {
                if (k == null) return null;
                object v = k.GetValue(StartupValueName);
                return v == null ? null : v.ToString();
            }
        }

        public static void RestoreStartupRegValue(bool hadValue, string value)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(StartupRegPath, true))
                {
                    if (k == null) return;
                    if (hadValue && value != null)
                    {
                        k.SetValue(StartupValueName, value, RegistryValueKind.String);
                    }
                    else if (k.GetValue(StartupValueName) != null)
                    {
                        k.DeleteValue(StartupValueName, false);
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        public static string ReadRaw()
        {
            string p = DefaultConfigPath;
            if (!File.Exists(p)) return "";
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    using (FileStream fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        return sr.ReadToEnd();
                    }
                }
                catch (Exception)
                {
                    Thread.Sleep(40);
                }
            }
            return "";
        }

        public static string ReadGlobalValue(string key)
        {
            string raw = ReadRaw();
            string[] lines = raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            bool inGlobal = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (ln.Length == 0 || ln[0] == ';' || ln[0] == '#') continue;
                if (ln[0] == '[')
                {
                    inGlobal = string.Equals(ln, "[global]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inGlobal) continue;
                int eq = ln.IndexOf('=');
                if (eq > 0)
                {
                    string k = ln.Substring(0, eq).Trim();
                    if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                    {
                        return ln.Substring(eq + 1).Trim();
                    }
                }
            }
            return null;
        }

        public static Dictionary<string, string> ReadButtonSection(int buttonId)
        {
            string raw = ReadRaw();
            string[] lines = raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Dictionary<string, string> current = null;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (ln.Length == 0 || ln[0] == ';') continue;
                if (ln[0] == '[')
                {
                    if (current != null && MatchesKeyInt(current, "ButtonId", buttonId)) return current;
                    current = ln.StartsWith("[button", StringComparison.OrdinalIgnoreCase)
                        ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        : null;
                    continue;
                }
                if (current != null)
                {
                    int eq = ln.IndexOf('=');
                    if (eq > 0)
                    {
                        current[ln.Substring(0, eq).Trim()] = ln.Substring(eq + 1).Trim();
                    }
                }
            }
            if (current != null && MatchesKeyInt(current, "ButtonId", buttonId)) return current;
            return null;
        }

        public static Dictionary<string, string> ReadAppRule(string processName)
        {
            string raw = ReadRaw();
            string[] lines = raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Dictionary<string, string> current = null;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (ln.Length == 0 || ln[0] == ';') continue;
                if (ln[0] == '[')
                {
                    if (current != null && MatchesKeyStr(current, "ProcessName", processName)) return current;
                    current = ln.StartsWith("[app", StringComparison.OrdinalIgnoreCase)
                        ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        : null;
                    continue;
                }
                if (current != null)
                {
                    int eq = ln.IndexOf('=');
                    if (eq > 0)
                    {
                        current[ln.Substring(0, eq).Trim()] = ln.Substring(eq + 1).Trim();
                    }
                }
            }
            if (current != null && MatchesKeyStr(current, "ProcessName", processName)) return current;
            return null;
        }

        public static int CountAppRules()
        {
            string raw = ReadRaw();
            string[] lines = raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int count = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (ln.StartsWith("[app:", StringComparison.OrdinalIgnoreCase)) count++;
            }
            return count;
        }

        private static bool MatchesKeyInt(Dictionary<string, string> d, string key, int expected)
        {
            string s;
            int v;
            return d.TryGetValue(key, out s)
                && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)
                && v == expected;
        }

        private static bool MatchesKeyStr(Dictionary<string, string> d, string key, string expected)
        {
            string s;
            return d.TryGetValue(key, out s)
                && string.Equals(s, expected, StringComparison.OrdinalIgnoreCase);
        }

        public static bool WaitForCondition(Func<bool> cond, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (cond()) return true;
                Thread.Sleep(120);
            }
            return cond();
        }

        public static void WriteScenarioConfig(QaScenarioConfig cfg)
        {
            string path = DefaultConfigPath;
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("; Auto-generated by MmfQaRunner");
            sb.AppendLine("[global]");
            sb.AppendLine("Enabled=" + (cfg.Enabled ? "true" : "false"));
            sb.AppendLine("DefaultScrollMode=" + cfg.DefaultScrollMode.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("InvertScroll=" + (cfg.InvertScroll ? "true" : "false"));
            sb.AppendLine("SpeedScale=" + cfg.SpeedScale.ToString("0.####", CultureInfo.InvariantCulture));
            sb.AppendLine("FastScrollBoost=" + cfg.FastScrollBoost.ToString("0.####", CultureInfo.InvariantCulture));
            sb.AppendLine("InertiaStrength=" + cfg.InertiaStrength.ToString("0.####", CultureInfo.InvariantCulture));
            sb.AppendLine("ShiftWheelHorizontal=" + (cfg.ShiftWheelHorizontal ? "true" : "false"));
            sb.AppendLine("StartWithWindows=false");
            sb.AppendLine("Smoothness=" + cfg.Smoothness.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("Speed=" + cfg.Speed.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("PreciseScroll=" + (cfg.PreciseScroll ? "true" : "false"));
            sb.AppendLine("TrackpadSimulation=" + (cfg.TrackpadSimulation ? "true" : "false"));
            sb.AppendLine("MomentumArrest=" + cfg.MomentumArrest.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("FastScrollEnabled=" + (cfg.FastScrollEnabled ? "true" : "false"));
            sb.AppendLine("CtrlWheelZoom=" + (cfg.CtrlWheelZoom ? "true" : "false"));
            sb.AppendLine("AltWheelPrecise=" + (cfg.AltWheelPrecise ? "true" : "false"));
            sb.AppendLine("DarkMode=true");
            sb.AppendLine("InvertDrag=" + (cfg.InvertDrag ? "true" : "false"));
            sb.AppendLine("DisablePointerAccel=false");
            sb.AppendLine("EnableScroll=" + (cfg.EnableScroll ? "true" : "false"));
            sb.AppendLine("EnableButtons=" + (cfg.EnableButtons ? "true" : "false"));
            sb.AppendLine("LockPointerDuringDrag=" + (cfg.LockPointerDuringDrag ? "true" : "false"));
            sb.AppendLine("SwiftScrollEnabled=" + (cfg.SwiftScrollEnabled ? "true" : "false"));
            sb.AppendLine("ModHorizontalMask=" + cfg.ModHorizontalMask.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ModZoomMask=" + cfg.ModZoomMask.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ModPreciseMask=" + cfg.ModPreciseMask.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ModSwiftMask=" + cfg.ModSwiftMask.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("RightClickDragEnabled=" + (cfg.RightClickDragEnabled ? "true" : "false"));
            sb.AppendLine("ClickHoldMs=" + cfg.ClickHoldMs.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("DoubleClickWindowMs=" + cfg.DoubleClickWindowMs.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ModTapEnabled=" + (cfg.ModTapEnabled ? "true" : "false"));
            sb.AppendLine("ModTapButtonId=" + cfg.ModTapButtonId.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ModTapThresholdMs=" + cfg.ModTapThresholdMs.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ModTapLeftClickAction=" + cfg.ModTapLeftClickAction.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ModTapRightClickAction=" + cfg.ModTapRightClickAction.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ActiveProfileName=" + (string.IsNullOrEmpty(cfg.ActiveProfileName) ? "Default" : cfg.ActiveProfileName));
            if (!string.IsNullOrEmpty(BridgeProcessManager.PtpBackendOverride))
            {
                sb.AppendLine("PtpBackend=" + BridgeProcessManager.PtpBackendOverride);
            }
            sb.AppendLine();

            for (int i = 0; i < cfg.AppRules.Count; i++)
            {
                QaAppRuleSpec r = cfg.AppRules[i];
                sb.AppendLine("[app:" + i.ToString(CultureInfo.InvariantCulture) + "]");
                sb.AppendLine("ProcessName=" + r.ProcessName);
                sb.AppendLine("Mode=" + r.Mode.ToString(CultureInfo.InvariantCulture));
                if (r.ScrollDirectionOverride >= 0)
                {
                    sb.AppendLine("InvertScroll=" + (r.ScrollDirectionOverride == 2 ? "true" : "false"));
                    sb.AppendLine("ScrollDirectionOverride=" + r.ScrollDirectionOverride.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.AppendLine("InvertScroll=" + (r.InvertScroll ? "true" : "false"));
                }
                sb.AppendLine("OverrideSpeed=" + (r.OverrideSpeed ? "true" : "false"));
                sb.AppendLine("SpeedScale=" + r.SpeedScale.ToString("0.####", CultureInfo.InvariantCulture));
                sb.AppendLine("DisableAll=" + (r.DisableAll ? "true" : "false"));
                sb.AppendLine();

                if (r.ButtonOverrides != null)
                {
                    for (int j = 0; j < r.ButtonOverrides.Count; j++)
                    {
                        QaButtonSpec ov = r.ButtonOverrides[j];
                        sb.AppendLine("[app:" + i.ToString(CultureInfo.InvariantCulture) + ":button:" + j.ToString(CultureInfo.InvariantCulture) + "]");
                        AppendButtonSpecLines(sb, ov);
                        sb.AppendLine();
                    }
                }
            }

            for (int i = 0; i < cfg.Buttons.Count; i++)
            {
                QaButtonSpec b = cfg.Buttons[i];
                sb.AppendLine("[button:" + i.ToString(CultureInfo.InvariantCulture) + "]");
                AppendButtonSpecLines(sb, b);
                sb.AppendLine();
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private static void AppendButtonSpecLines(StringBuilder sb, QaButtonSpec b)
        {
            sb.AppendLine("ButtonId=" + b.ButtonId.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("Cid=0");
            sb.AppendLine("DisplayName=" + (b.DisplayName ?? ""));
            sb.AppendLine("ClickAction=" + b.ClickAction.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ScrollAction=" + b.ScrollAction.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("DragAction=" + b.DragAction.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("DoubleClickAction=" + b.DoubleClickAction.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("TripleClickAction=" + b.TripleClickAction.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("HoldAction=" + b.HoldAction.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ClickShortcutVk=" + b.ClickShortcutVk.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ClickShortcutMods=" + b.ClickShortcutMods.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("DoubleClickShortcutVk=" + b.DoubleClickShortcutVk.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("DoubleClickShortcutMods=" + b.DoubleClickShortcutMods.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("HoldShortcutVk=" + b.HoldShortcutVk.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("HoldShortcutMods=" + b.HoldShortcutMods.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("RequiredKeyMods=" + b.RequiredKeyMods.ToString(CultureInfo.InvariantCulture));
        }
    }

    public sealed class QaAppRuleSpec
    {
        public string ProcessName;
        public int Mode; // 0=Ptp, 1=SmoothWheel, 2=Native
        public bool InvertScroll;
        public int ScrollDirectionOverride = -1; // -1=use InvertScroll, 0=Inherit, 1=ForceNormal, 2=ForceInverted
        public bool OverrideSpeed;
        public double SpeedScale = 1.0;
        public bool DisableAll;
        public List<QaButtonSpec> ButtonOverrides = new List<QaButtonSpec>();
    }

    public sealed class QaButtonSpec
    {
        public int ButtonId;
        public string DisplayName;
        public int ClickAction;
        public int ScrollAction;
        public int DragAction;
        public int DoubleClickAction;
        public int TripleClickAction;
        public int HoldAction;
        public int ClickShortcutVk;
        public int ClickShortcutMods;
        public int DoubleClickShortcutVk;
        public int DoubleClickShortcutMods;
        public int HoldShortcutVk;
        public int HoldShortcutMods;
        public int RequiredKeyMods;
    }

    public sealed class QaScenarioConfig
    {
        public bool Enabled = true;
        public int DefaultScrollMode = 0; // 0=Ptp, 1=SmoothWheel, 2=Native
        public bool InvertScroll = false;
        public bool InvertDrag = false;
        public double SpeedScale = 1.0;
        public double FastScrollBoost = 2.0;
        public double InertiaStrength = 1.0;
        public bool ShiftWheelHorizontal = true;
        public int Smoothness = 2;        // 0=Off, 1=Regular, 2=High
        public int Speed = 2;             // 0=System, 1=Low, 2=Medium, 3=High
        public bool PreciseScroll = false;
        public bool TrackpadSimulation = true;
        public int MomentumArrest = 0;    // 0=Off, 1=DirectionChange, 2=Deceleration
        public bool FastScrollEnabled = false;
        public bool CtrlWheelZoom = true;
        public bool AltWheelPrecise = true;
        public bool EnableScroll = true;
        public bool EnableButtons = true;
        public bool LockPointerDuringDrag = true;
        public bool SwiftScrollEnabled = true;
        public int ModHorizontalMask = 1;
        public int ModZoomMask = 2;
        public int ModPreciseMask = 4;
        public int ModSwiftMask = 3;
        public bool RightClickDragEnabled = false;
        public int ClickHoldMs = 250;
        public int DoubleClickWindowMs = 280;
        public bool ModTapEnabled = false;
        public int ModTapButtonId = 8;
        public int ModTapThresholdMs = 180;
        public int ModTapLeftClickAction = 0;
        public int ModTapRightClickAction = 0;
        public string ActiveProfileName = "Default";
        public List<QaAppRuleSpec> AppRules = new List<QaAppRuleSpec>();
        public List<QaButtonSpec> Buttons = new List<QaButtonSpec>();

        public static QaScenarioConfig CreateBaseline()
        {
            QaScenarioConfig c = new QaScenarioConfig();
            c.AddButton(3, "Middle Click", 1, 0, 0);
            c.AddButton(4, "Back Button", 1, 0, 0);
            c.AddButton(5, "Forward Button", 1, 0, 0);
            return c;
        }

        public QaButtonSpec AddButton(int id, string name, int clickAct, int scrollAct, int dragAct)
        {
            for (int i = 0; i < Buttons.Count; i++)
            {
                if (Buttons[i].ButtonId == id)
                {
                    Buttons[i].DisplayName = name;
                    Buttons[i].ClickAction = clickAct;
                    Buttons[i].ScrollAction = scrollAct;
                    Buttons[i].DragAction = dragAct;
                    return Buttons[i];
                }
            }
            QaButtonSpec b = new QaButtonSpec();
            b.ButtonId = id;
            b.DisplayName = name;
            b.ClickAction = clickAct;
            b.ScrollAction = scrollAct;
            b.DragAction = dragAct;
            Buttons.Add(b);
            return b;
        }
    }

    public sealed class ScrollLogMetrics
    {
        public int RawLineCount;
        public int InCount;
        public int InjectedInCount;
        public int EmittedInCount;
        public int HorizontalInCount;
        public int EmittedHorizontalInCount;
        public int StuckWarnCount;
        public int ZeroInEventSessionCount;
        public int TotalIoctlFail;
        public int TotalVelReversals;
        public int SessionCount;
        public int TotalMotionFrames;
        public int TotalOutFrames;
        public double TotalOutUnits;
        public double TotalDroppedUnits;
        public double MaxDroppedUnits;
        public int MinRawSeen = int.MaxValue;
        public int MaxRawSeen = int.MinValue;
        public int NanOrInfCount;
        public int DirFlipArrestedCount;
        public int ClutchCount;
        public int BrakeHardCount;
        public int BallisticCount;
        public double MaxAbsExitVel;
        public double LastExitVel;
        public string LastReleaseMode = "";
        public double MaxSpeedup;
        public double MinEff = double.MaxValue;
        public double MaxEff;
        public List<string> Routes = new List<string>();
        public List<string> SmoothnessSeen = new List<string>();
        public List<string> ReleaseModes = new List<string>();
        public List<string> StuckLines = new List<string>();

        public bool PassesGlobalInvariants(bool requireZeroVelRev, out string reason)
        {
            List<string> errs = new List<string>();
            if (StuckWarnCount > 0) errs.Add("STUCK_WARN=" + StuckWarnCount);
            if (ZeroInEventSessionCount > 0) errs.Add("inEvents=0_sessions=" + ZeroInEventSessionCount);
            if (TotalIoctlFail > 0) errs.Add("ioctlFail=" + TotalIoctlFail);
            if (InjectedInCount > 0) errs.Add("inj=1_count=" + InjectedInCount);
            if (NanOrInfCount > 0) errs.Add("nanOrInf=" + NanOrInfCount);
            if (requireZeroVelRev && TotalVelReversals > 0) errs.Add("velReversals=" + TotalVelReversals);
            reason = errs.Count == 0 ? "OK" : string.Join("; ", errs.ToArray());
            return errs.Count == 0;
        }
    }

    public static class ScrollLogReader
    {
        public const string ScrollLogPath = @"C:\mmf-win-proto\scroll_debug.log";
        public const string ScrollOldLogPath = @"C:\mmf-win-proto\scroll_debug.log.old";

        public static long MarkOffset()
        {
            try
            {
                if (!File.Exists(ScrollLogPath)) return 0;
                return new FileInfo(ScrollLogPath).Length;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        public static ScrollLogMetrics ReadSince(long startOffset)
        {
            ScrollLogMetrics m = new ScrollLogMetrics();
            if (!File.Exists(ScrollLogPath)) return m;

            StringBuilder sb = new StringBuilder();
            try
            {
                using (FileStream fs = new FileStream(ScrollLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (startOffset > fs.Length)
                    {
                        // Log rotated mid-test: stitch pre-rotation tail from scroll_debug.log.old first.
                        if (File.Exists(ScrollOldLogPath))
                        {
                            try
                            {
                                using (FileStream oldFs = new FileStream(ScrollOldLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                                {
                                    if (startOffset <= oldFs.Length)
                                    {
                                        oldFs.Seek(startOffset, SeekOrigin.Begin);
                                        using (StreamReader oldSr = new StreamReader(oldFs, Encoding.UTF8))
                                        {
                                            sb.Append(oldSr.ReadToEnd());
                                            sb.Append('\n');
                                        }
                                    }
                                }
                            }
                            catch (Exception)
                            {
                            }
                        }
                        startOffset = 0;
                    }
                    fs.Seek(startOffset, SeekOrigin.Begin);
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        sb.Append(sr.ReadToEnd());
                    }
                }
            }
            catch (Exception)
            {
                return m;
            }

            string text = sb.ToString();

            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            m.RawLineCount = lines.Length;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i];
                if (ln.IndexOf("NaN", StringComparison.Ordinal) >= 0 ||
                    ln.IndexOf("Infinity", StringComparison.Ordinal) >= 0)
                {
                    m.NanOrInfCount++;
                }
                if (ln.IndexOf("[STUCK_WARN]", StringComparison.Ordinal) >= 0)
                {
                    m.StuckWarnCount++;
                    m.StuckLines.Add(ln);
                }
                else if (ln.IndexOf("[IN] ", StringComparison.Ordinal) >= 0)
                {
                    m.InCount++;
                    int raw = ReadTokenInt(ln, "raw=", 0);
                    if (raw < m.MinRawSeen) m.MinRawSeen = raw;
                    if (raw > m.MaxRawSeen) m.MaxRawSeen = raw;
                    if (ReadTokenInt(ln, "inj=", 0) != 0) m.InjectedInCount++;
                    bool emitted = ReadTokenInt(ln, "emit=", 0) != 0;
                    if (emitted) m.EmittedInCount++;
                    if (string.Equals(ReadTokenStr(ln, "msg="), "H", StringComparison.Ordinal))
                    {
                        m.HorizontalInCount++;
                        if (emitted) m.EmittedHorizontalInCount++;
                    }
                    double su = ReadTokenDouble(ln, "su=", 1.0);
                    if (su > m.MaxSpeedup) m.MaxSpeedup = su;
                    double eff = ReadTokenDouble(ln, "eff=", 0.0);
                    if (eff > 0.0)
                    {
                        if (eff < m.MinEff) m.MinEff = eff;
                        if (eff > m.MaxEff) m.MaxEff = eff;
                    }
                    string rt = ReadTokenStr(ln, "route=");
                    if (!string.IsNullOrEmpty(rt) && !m.Routes.Contains(rt)) m.Routes.Add(rt);
                }
                else if (ln.IndexOf("[SESSION_START]", StringComparison.Ordinal) >= 0)
                {
                    string sm = ReadTokenStr(ln, "smooth=");
                    if (!string.IsNullOrEmpty(sm) && !m.SmoothnessSeen.Contains(sm)) m.SmoothnessSeen.Add(sm);
                }
                else if (ln.IndexOf("[DIR_FLIP]", StringComparison.Ordinal) >= 0)
                {
                    if (ReadTokenInt(ln, "arrested=", 0) != 0) m.DirFlipArrestedCount++;
                }
                else if (ln.IndexOf("[CLUTCH]", StringComparison.Ordinal) >= 0)
                {
                    m.ClutchCount++;
                }
                else if (ln.IndexOf("[SESSION_END]", StringComparison.Ordinal) >= 0)
                {
                    m.SessionCount++;
                    int inEv = ReadTokenInt(ln, "inEvents=", -1);
                    if (inEv == 0) m.ZeroInEventSessionCount++;
                    m.TotalIoctlFail += ReadTokenInt(ln, "ioctlFail=", 0);
                    m.TotalVelReversals += ReadTokenInt(ln, "velReversals=", 0);
                    m.TotalMotionFrames += ReadTokenInt(ln, "motionFrames=", 0);
                    m.TotalOutFrames += ReadTokenInt(ln, "outFrames=", 0);
                    m.TotalOutUnits += ReadTokenDouble(ln, "outUnits=", 0.0);
                    double dropU = ReadTokenDouble(ln, "droppedUnits=", 0.0);
                    m.TotalDroppedUnits += dropU;
                    if (dropU > m.MaxDroppedUnits) m.MaxDroppedUnits = dropU;
                    string rmode = ReadTokenStr(ln, "releaseMode=");
                    if (!string.IsNullOrEmpty(rmode))
                    {
                        m.LastReleaseMode = rmode;
                        m.ReleaseModes.Add(rmode);
                        if (string.Equals(rmode, "brakeHard", StringComparison.OrdinalIgnoreCase)) m.BrakeHardCount++;
                        if (string.Equals(rmode, "ballistic", StringComparison.OrdinalIgnoreCase)) m.BallisticCount++;
                    }
                    double evel = ReadTokenDouble(ln, "exitVel=", 0.0);
                    m.LastExitVel = evel;
                    if (Math.Abs(evel) > m.MaxAbsExitVel) m.MaxAbsExitVel = Math.Abs(evel);
                }
            }
            if (m.MinEff == double.MaxValue) m.MinEff = 0.0;
            if (m.MinRawSeen == int.MaxValue) m.MinRawSeen = 0;
            if (m.MaxRawSeen == int.MinValue) m.MaxRawSeen = 0;
            return m;
        }

        private static string ReadTokenStr(string line, string prefix)
        {
            int idx = line.IndexOf(prefix, StringComparison.Ordinal);
            if (idx < 0) return "";
            int start = idx + prefix.Length;
            int end = line.IndexOf(' ', start);
            return end < 0 ? line.Substring(start).Trim() : line.Substring(start, end - start).Trim();
        }

        private static int ReadTokenInt(string line, string prefix, int fallback)
        {
            string s = ReadTokenStr(line, prefix);
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        private static double ReadTokenDouble(string line, string prefix, double fallback)
        {
            string s = ReadTokenStr(line, prefix);
            double v;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
    }

    public sealed class BridgeProcessManager : IDisposable
    {
        public const string BridgeLiveLogPath = @"C:\mmf-win-proto\bridge_live.log";

        private readonly string _bridgeExePath;
        private readonly object _logLock = new object();
        private readonly List<string> _logLines = new List<string>();
        private Process _proc;

        public volatile string ActivePtpBackend = "";
        public volatile bool HasFinalPtpState;
        public volatile string FinalPtpBackend = "";
        public byte FinalPtpInputMode;
        public uint FinalPtpSubmitted;
        public uint FinalPtpFailed;

        public BridgeProcessManager(string bridgeDir)
        {
            _bridgeExePath = Path.Combine(bridgeDir, "MmfWinBridge.exe");
        }

        public string ExePath { get { return _bridgeExePath; } }

        public int CurrentPid
        {
            get
            {
                try
                {
                    if (_proc != null && !_proc.HasExited) return _proc.Id;
                }
                catch (Exception)
                {
                }
                Process[] ps = Process.GetProcessesByName("MmfWinBridge");
                return ps.Length > 0 ? ps[0].Id : 0;
            }
        }

        public int LogMark()
        {
            lock (_logLock) { return _logLines.Count; }
        }

        public List<string> ReadLogSince(int mark)
        {
            lock (_logLock)
            {
                List<string> res = new List<string>();
                if (mark < 0) mark = 0;
                for (int i = mark; i < _logLines.Count; i++)
                {
                    res.Add(_logLines[i]);
                }
                return res;
            }
        }

        public bool WaitForLogContains(int sinceMark, string substring, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                List<string> slice = ReadLogSince(sinceMark);
                for (int i = 0; i < slice.Count; i++)
                {
                    if (slice[i].IndexOf(substring, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
                Thread.Sleep(50);
            }
            return false;
        }

        public void StopAllInstances()
        {
            // Ask running bridge instance(s) to exit gracefully first so USB/IP
            // transports can call IOCTL_PLUGOUT_HARDWARE before closing sockets.
            try
            {
                EventWaitHandle ev;
                if (EventWaitHandle.TryOpenExisting("Local\\MacMouseFix_Shutdown", out ev))
                {
                    try { ev.Set(); }
                    finally { ev.Close(); }
                }
            }
            catch (Exception)
            {
            }

            if (_proc != null)
            {
                try
                {
                    if (!_proc.HasExited)
                    {
                        if (!_proc.WaitForExit(3000))
                        {
                            _proc.Kill();
                            _proc.WaitForExit(3000);
                        }
                    }
                    // Ensure async OutputDataReceived flushes trailing [PTP] FinalState line.
                    _proc.WaitForExit();
                }
                catch (Exception)
                {
                }
                try { _proc.Dispose(); } catch (Exception) { }
                _proc = null;
            }

            Process[] existing = Process.GetProcessesByName("MmfWinBridge");
            for (int i = 0; i < existing.Length; i++)
            {
                try
                {
                    if (!existing[i].HasExited)
                    {
                        if (!existing[i].WaitForExit(2000))
                        {
                            existing[i].Kill();
                            existing[i].WaitForExit(3000);
                        }
                    }
                }
                catch (Exception)
                {
                }
                try { existing[i].Dispose(); } catch (Exception) { }
            }
            Thread.Sleep(250);
        }

        public static string PtpBackendOverride = Environment.GetEnvironmentVariable("MMF_QA_PTP_BACKEND");

        public void Restart(bool openSettings)
        {
            StopAllInstances();
            if (!File.Exists(_bridgeExePath))
            {
                throw new FileNotFoundException("MmfWinBridge.exe not found at " + _bridgeExePath);
            }

            int mark = LogMark();
            ActivePtpBackend = "";
            HasFinalPtpState = false;
            FinalPtpBackend = "";
            FinalPtpInputMode = 0;
            FinalPtpSubmitted = 0;
            FinalPtpFailed = 0;
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = _bridgeExePath;
            psi.WorkingDirectory = Path.GetDirectoryName(_bridgeExePath);
            string baseArgs = openSettings ? "--open-settings" : "--run";
            if (!string.IsNullOrEmpty(PtpBackendOverride))
            {
                baseArgs += " --ptp-backend=" + PtpBackendOverride.Trim();
            }
            psi.Arguments = baseArgs;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;

            _proc = new Process();
            _proc.StartInfo = psi;
            _proc.OutputDataReceived += new DataReceivedEventHandler(OnProcessLine);
            _proc.ErrorDataReceived += new DataReceivedEventHandler(OnProcessLine);
            _proc.Start();
            _proc.BeginOutputReadLine();
            _proc.BeginErrorReadLine();

            if (!WaitForLogContains(mark, "WH_MOUSE_LL installed", 10000))
            {
                throw new TimeoutException("MmfWinBridge failed to install WH_MOUSE_LL within 10s.");
            }
            Thread.Sleep(openSettings ? 1200 : 300);
        }

        public void LaunchDetachedRun()
        {
            StopAllInstances();
            if (!File.Exists(_bridgeExePath)) return;
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = _bridgeExePath;
            psi.WorkingDirectory = Path.GetDirectoryName(_bridgeExePath);
            psi.Arguments = "--run";
            psi.UseShellExecute = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(psi);
        }

        public void TriggerSingleInstanceReopen()
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = _bridgeExePath;
            psi.WorkingDirectory = Path.GetDirectoryName(_bridgeExePath);
            psi.Arguments = ""; // No-args launch -> signals running primary instance to reopen Settings
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            Process p = Process.Start(psi);
            if (p != null)
            {
                p.WaitForExit(5000);
                p.Dispose();
            }
        }

        private void OnProcessLine(object sender, DataReceivedEventArgs e)
        {
            if (e.Data == null) return;
            string line = e.Data;
            int activeIdx = line.IndexOf("[PTP] Active backend: ", StringComparison.Ordinal);
            if (activeIdx >= 0)
            {
                string rest = line.Substring(activeIdx + "[PTP] Active backend: ".Length).Trim();
                int sp = rest.IndexOf(' ');
                ActivePtpBackend = sp > 0 ? rest.Substring(0, sp).Trim() : rest;
            }
            int finalIdx = line.IndexOf("[PTP] FinalState: ", StringComparison.Ordinal);
            if (finalIdx >= 0)
            {
                string rest = line.Substring(finalIdx + "[PTP] FinalState: ".Length).Trim();
                string[] parts = rest.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                string fb = "";
                byte fim = 0;
                uint fsub = 0;
                uint ffail = 0;
                for (int i = 0; i < parts.Length; i++)
                {
                    string p = parts[i];
                    if (p.StartsWith("Backend=", StringComparison.OrdinalIgnoreCase))
                        fb = p.Substring("Backend=".Length);
                    else if (p.StartsWith("InputMode=0x", StringComparison.OrdinalIgnoreCase))
                        byte.TryParse(p.Substring("InputMode=0x".Length), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out fim);
                    else if (p.StartsWith("Submitted=", StringComparison.OrdinalIgnoreCase))
                        uint.TryParse(p.Substring("Submitted=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out fsub);
                    else if (p.StartsWith("Failed=", StringComparison.OrdinalIgnoreCase))
                        uint.TryParse(p.Substring("Failed=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out ffail);
                }
                lock (_logLock)
                {
                    FinalPtpBackend = fb;
                    FinalPtpInputMode = fim;
                    FinalPtpSubmitted = fsub;
                    FinalPtpFailed = ffail;
                    HasFinalPtpState = true;
                }
            }
            lock (_logLock)
            {
                _logLines.Add(line);
                if (_logLines.Count > 16000)
                {
                    _logLines.RemoveRange(0, 4000);
                }
            }
            try
            {
                string dir = Path.GetDirectoryName(BridgeLiveLogPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                using (FileStream fs = new FileStream(BridgeLiveLogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                using (StreamWriter sw = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    sw.WriteLine(e.Data);
                }
            }
            catch (Exception)
            {
            }
        }

        public void Dispose()
        {
            // Do not kill on dispose; MmfQaRunner controls teardown explicitly.
        }
    }

    public sealed class QaTargetSnapshot
    {
        public bool Ready;
        public bool WebViewReady;
        public string ActiveMode;
        public long Hwnd;
        public bool IsVisible;
        public bool IsIconic;
        public bool IsZoomed;
        public int RectLeft, RectTop, RectRight, RectBottom, RectWidth, RectHeight;
        public int SurfaceCenterX, SurfaceCenterY;
        public double ScrollTop;
        public double ScrollLeft;
        public double MinScrollTop;
        public double MaxScrollTop;
        public double MinScrollLeft;
        public double MaxScrollLeft;
        public double ZoomScale;
        public double VisualScale;
        public double HostZoomFactor;
        public int WebViewWheelCount;
        public int WebViewCtrlWheelCount;

        public int W32WheelCount;
        public long W32WheelDeltaSum;
        public int W32LastWheelDelta;
        public int W32LastWheelKeys;
        public int W32CtrlWheelCount;
        public int W32ShiftWheelCount;
        public List<int> W32WheelDeltas = new List<int>();
        public int W32HWheelCount;
        public long W32HWheelDeltaSum;
        public int W32RButtonDown, W32RButtonUp;
        public int W32MButtonDown, W32MButtonUp;
        public int W32X1Down, W32X1Up;
        public int W32X2Down, W32X2Up;
        public int W32KeyLeft, W32KeyRight;
        public int W32KeyUp, W32KeyDown;
        public int W32AltLeft, W32AltRight;
        public int W32CtrlTab, W32CtrlShiftTab;
        public int W32CtrlC, W32CtrlV, W32CtrlK;
    }

    public sealed class QaTargetClient : IDisposable
    {
        private readonly string _exePath;
        private readonly int _port;
        private readonly string _title;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private Process _proc;

        public QaTargetClient(string exePath, int port, string title)
        {
            _exePath = exePath;
            _port = port;
            _title = title;
        }

        public void Start(string mode, int x, int y, int w, int h)
        {
            Stop();
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = _exePath;
            psi.WorkingDirectory = Path.GetDirectoryName(_exePath);
            psi.Arguments = string.Format(
                CultureInfo.InvariantCulture,
                "--port {0} --title \"{1}\" --mode {2} --x {3} --y {4} --w {5} --h {6}",
                _port, _title, mode, x, y, w, h);
            psi.UseShellExecute = false;
            _proc = Process.Start(psi);

            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 12000)
            {
                try
                {
                    QaTargetSnapshot st = GetState();
                    if (st != null && st.Ready && (string.Equals(mode, "native", StringComparison.OrdinalIgnoreCase) || st.WebViewReady || sw.ElapsedMilliseconds > 5000))
                    {
                        Thread.Sleep(250);
                        return;
                    }
                }
                catch (Exception)
                {
                }
                Thread.Sleep(150);
            }
            throw new TimeoutException("MmfQaTarget failed to become ready on port " + _port);
        }

        public void Stop()
        {
            try { HttpGet("/quit"); } catch (Exception) { }
            if (_proc != null)
            {
                try
                {
                    if (!_proc.HasExited)
                    {
                        _proc.WaitForExit(1500);
                        if (!_proc.HasExited) _proc.Kill();
                    }
                }
                catch (Exception)
                {
                }
                try { _proc.Dispose(); } catch (Exception) { }
                _proc = null;
            }
        }

        public void Reset(int x, int y)
        {
            HttpGet(string.Format(CultureInfo.InvariantCulture, "/reset?x={0}&y={1}", x, y));
            Thread.Sleep(120);
        }

        public void ScrollTo(int x, int y)
        {
            HttpGet(string.Format(CultureInfo.InvariantCulture, "/scrollto?x={0}&y={1}", x, y));
            Thread.Sleep(100);
        }

        public void SetMode(string mode)
        {
            HttpGet("/mode?m=" + Uri.EscapeDataString(mode));
            Thread.Sleep(150);
        }

        public void SetBounds(int x, int y, int w, int h)
        {
            HttpGet(string.Format(CultureInfo.InvariantCulture, "/bounds?x={0}&y={1}&w={2}&h={3}", x, y, w, h));
            Thread.Sleep(120);
        }

        public QaTargetSnapshot Focus()
        {
            string body = HttpGet("/focus");
            Thread.Sleep(150);
            return ParseSnapshot(body);
        }

        public QaTargetSnapshot GetState()
        {
            return ParseSnapshot(HttpGet("/state"));
        }

        private string HttpGet(string pathAndQuery)
        {
            using (TcpClient client = new TcpClient())
            {
                client.ReceiveTimeout = 8000;
                client.SendTimeout = 8000;
                client.Connect("127.0.0.1", _port);
                using (NetworkStream ns = client.GetStream())
                {
                    string req = "GET " + pathAndQuery + " HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n";
                    byte[] reqBytes = Encoding.ASCII.GetBytes(req);
                    ns.Write(reqBytes, 0, reqBytes.Length);
                    ns.Flush();

                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[4096];
                        int n;
                        while ((n = ns.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, n);
                        }
                        string full = Encoding.UTF8.GetString(ms.ToArray());
                        int sep = full.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        return sep >= 0 ? full.Substring(sep + 4) : full;
                    }
                }
            }
        }

        private QaTargetSnapshot ParseSnapshot(string json)
        {
            Dictionary<string, object> d = _json.Deserialize<Dictionary<string, object>>(json);
            QaTargetSnapshot s = new QaTargetSnapshot();
            if (d == null) return s;

            s.Ready = GetBool(d, "ready");
            s.WebViewReady = GetBool(d, "webviewReady");
            s.ActiveMode = GetStr(d, "activeMode");
            s.Hwnd = GetLong(d, "hwnd");
            s.IsVisible = GetBool(d, "isVisible");
            s.IsIconic = GetBool(d, "isIconic");
            s.IsZoomed = GetBool(d, "isZoomed");
            s.ScrollTop = GetDouble(d, "scrollTop");
            s.ScrollLeft = GetDouble(d, "scrollLeft");
            s.MinScrollTop = GetDouble(d, "minScrollTop");
            s.MaxScrollTop = GetDouble(d, "maxScrollTop");
            s.MinScrollLeft = GetDouble(d, "minScrollLeft");
            s.MaxScrollLeft = GetDouble(d, "maxScrollLeft");
            s.ZoomScale = GetDouble(d, "zoomScale");
            s.VisualScale = GetDouble(d, "visualScale");
            s.HostZoomFactor = GetDouble(d, "hostZoomFactor");
            s.WebViewWheelCount = GetInt(d, "webviewWheelCount");
            s.WebViewCtrlWheelCount = GetInt(d, "webviewCtrlWheelCount");

            Dictionary<string, object> rect = GetDict(d, "rect");
            if (rect != null)
            {
                s.RectLeft = GetInt(rect, "left");
                s.RectTop = GetInt(rect, "top");
                s.RectRight = GetInt(rect, "right");
                s.RectBottom = GetInt(rect, "bottom");
                s.RectWidth = GetInt(rect, "width");
                s.RectHeight = GetInt(rect, "height");
            }
            Dictionary<string, object> surf = GetDict(d, "surfaceRect");
            if (surf != null)
            {
                s.SurfaceCenterX = GetInt(surf, "centerX");
                s.SurfaceCenterY = GetInt(surf, "centerY");
            }
            Dictionary<string, object> w = GetDict(d, "win32");
            if (w != null)
            {
                s.W32WheelCount = GetInt(w, "wheelCount");
                s.W32WheelDeltaSum = GetLong(w, "wheelDeltaSum");
                s.W32LastWheelDelta = GetInt(w, "lastWheelDelta");
                s.W32LastWheelKeys = GetInt(w, "lastWheelKeys");
                s.W32CtrlWheelCount = GetInt(w, "ctrlWheelCount");
                s.W32ShiftWheelCount = GetInt(w, "shiftWheelCount");
                s.W32HWheelCount = GetInt(w, "hwheelCount");
                s.W32HWheelDeltaSum = GetLong(w, "hwheelDeltaSum");
                s.W32RButtonDown = GetInt(w, "rbuttonDown");
                s.W32RButtonUp = GetInt(w, "rbuttonUp");
                s.W32MButtonDown = GetInt(w, "mbuttonDown");
                s.W32MButtonUp = GetInt(w, "mbuttonUp");
                s.W32X1Down = GetInt(w, "x1Down");
                s.W32X1Up = GetInt(w, "x1Up");
                s.W32X2Down = GetInt(w, "x2Down");
                s.W32X2Up = GetInt(w, "x2Up");
                s.W32KeyLeft = GetInt(w, "keyLeft");
                s.W32KeyRight = GetInt(w, "keyRight");
                s.W32KeyUp = GetInt(w, "keyUp");
                s.W32KeyDown = GetInt(w, "keyDown");
                s.W32AltLeft = GetInt(w, "altLeft");
                s.W32AltRight = GetInt(w, "altRight");
                s.W32CtrlTab = GetInt(w, "ctrlTab");
                s.W32CtrlShiftTab = GetInt(w, "ctrlShiftTab");
                s.W32CtrlC = GetInt(w, "ctrlC");
                s.W32CtrlV = GetInt(w, "ctrlV");
                s.W32CtrlK = GetInt(w, "ctrlK");

                object deltasObj;
                if (w.TryGetValue("wheelDeltas", out deltasObj) && deltasObj is System.Collections.ArrayList)
                {
                    System.Collections.ArrayList arr = (System.Collections.ArrayList)deltasObj;
                    for (int i = 0; i < arr.Count; i++)
                    {
                        s.W32WheelDeltas.Add(Convert.ToInt32(arr[i], CultureInfo.InvariantCulture));
                    }
                }
            }
            return s;
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) ? (v as Dictionary<string, object>) : null;
        }

        private static bool GetBool(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null && Convert.ToBoolean(v, CultureInfo.InvariantCulture);
        }

        private static string GetStr(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? v.ToString() : "";
        }

        private static int GetInt(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? Convert.ToInt32(v, CultureInfo.InvariantCulture) : 0;
        }

        private static long GetLong(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : 0L;
        }

        private static double GetDouble(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : 0.0;
        }

        public void Dispose()
        {
            Stop();
        }
    }

    public sealed class QaTestResult
    {
        public string Suite;
        public string Id;
        public string Name;
        public string Status; // PASS, FAIL, SKIP
        public long DurationMs;
        public string Details;
        public Dictionary<string, object> Metrics = new Dictionary<string, object>();
    }

    public sealed class QaReport
    {
        public string StartedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        public string FinishedUtc;
        public bool ConfigBackupVerified;
        public List<QaTestResult> Results = new List<QaTestResult>();

        public void RunTest(string suite, string id, string name, Func<QaTestResult, string> body)
        {
            QaTestResult r = new QaTestResult();
            r.Suite = suite;
            r.Id = id;
            r.Name = name;
            Stopwatch sw = Stopwatch.StartNew();
            Console.WriteLine(string.Format("[RUN ] {0} {1}: {2}", suite, id, name));
            try
            {
                string detail = body(r);
                if (string.IsNullOrEmpty(r.Status)) r.Status = "PASS";
                r.Details = detail ?? "";
            }
            catch (Exception ex)
            {
                r.Status = "FAIL";
                r.Details = ex.Message;
                r.Metrics["exception"] = ex.ToString();
            }
            sw.Stop();
            r.DurationMs = sw.ElapsedMilliseconds;
            Results.Add(r);
            Console.WriteLine(string.Format("[{0}] {1} {2} ({3}ms) -- {4}",
                r.Status.PadRight(4), suite, id, r.DurationMs, r.Details));
        }

        public int PassCount { get { return CountStatus("PASS"); } }
        public int FailCount { get { return CountStatus("FAIL"); } }
        public int SkipCount { get { return CountStatus("SKIP"); } }

        private int CountStatus(string st)
        {
            int c = 0;
            for (int i = 0; i < Results.Count; i++)
            {
                if (string.Equals(Results[i].Status, st, StringComparison.OrdinalIgnoreCase)) c++;
            }
            return c;
        }

        public void SaveJson(string path)
        {
            FinishedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["startedUtc"] = StartedUtc;
            root["finishedUtc"] = FinishedUtc;
            root["configBackupVerified"] = ConfigBackupVerified;
            root["passed"] = PassCount;
            root["failed"] = FailCount;
            root["skipped"] = SkipCount;
            root["total"] = Results.Count;

            List<object> list = new List<object>();
            for (int i = 0; i < Results.Count; i++)
            {
                QaTestResult r = Results[i];
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["suite"] = r.Suite;
                item["id"] = r.Id;
                item["name"] = r.Name;
                item["status"] = r.Status;
                item["durationMs"] = r.DurationMs;
                item["details"] = r.Details;
                item["metrics"] = r.Metrics;
                list.Add(item);
            }
            root["tests"] = list;

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 16 * 1024 * 1024;
            File.WriteAllText(path, ser.Serialize(root), new UTF8Encoding(false));
        }
    }
}
