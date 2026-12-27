// MediaControl.cs - Continuous Volume (Core Audio COM), background-threaded
// Brightness (WMI + dxva2.dll DDC/CI + sub-zero GDI gamma dimming), Audio Output
// Device Switcher (Core Audio + IPolicyConfig COM), and Smart Zoom (Magnification.dll).
//
// DDC/CI monitor enumeration and WMI internal-panel brightness handling are
// inspired by gadgetcue/MacDock (MIT License, https://github.com/gadgetcue/MacDock,
// MonitorBrightness.cs & AppVolume.cs).
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet). Requires /r:System.Management.dll.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace MmfWinBridge
{
    #region AudioController

    /// <summary>
    /// Continuous system volume control via Windows Core Audio COM APIs
    /// (IMMDeviceEnumerator / IMMDevice / IAudioEndpointVolume).
    /// All vtable slots match mmdeviceapi.h and endpointvolume.h exactly.
    /// </summary>
    public sealed class AudioController : IDisposable
    {
        private const int EDataFlowRender = 0;
        private const int ERoleMultimedia = 1;
        private const int ClsCtxAll = 23;
        private const long EndpointCacheTtlMs = 1500;

        private static readonly Guid ClsidMMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IidIAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");

        // mmdeviceapi.h: IMMDeviceEnumerator (slots 3..7 after IUnknown 0..2)
        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);

            [PreserveSig]
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);

            [PreserveSig]
            int RegisterEndpointNotificationCallback(IntPtr pClient);

            [PreserveSig]
            int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        // mmdeviceapi.h: IMMDevice (slots 3..6 after IUnknown 0..2)
        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(
                ref Guid iid,
                int dwClsCtx,
                IntPtr pActivationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

            [PreserveSig]
            int OpenPropertyStore(int stgmAccess, out IntPtr ppProperties);

            [PreserveSig]
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

            [PreserveSig]
            int GetState(out uint pdwState);
        }

        // endpointvolume.h: IAudioEndpointVolume (slots 3..20 after IUnknown 0..2)
        [ComImport]
        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig]
            int RegisterControlChangeNotify(IntPtr pNotify); // slot 3

            [PreserveSig]
            int UnregisterControlChangeNotify(IntPtr pNotify); // slot 4

            [PreserveSig]
            int GetChannelCount(out uint pnChannelCount); // slot 5

            [PreserveSig]
            int SetMasterVolumeLevel(float fLevelDB, IntPtr pguidEventContext); // slot 6

            [PreserveSig]
            int SetMasterVolumeLevelScalar(float fLevel, IntPtr pguidEventContext); // slot 7

            [PreserveSig]
            int GetMasterVolumeLevel(out float pfLevelDB); // slot 8

            [PreserveSig]
            int GetMasterVolumeLevelScalar(out float pfLevel); // slot 9

            [PreserveSig]
            int SetChannelVolumeLevel(uint nChannel, float fLevelDB, IntPtr pguidEventContext); // slot 10

            [PreserveSig]
            int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, IntPtr pguidEventContext); // slot 11

            [PreserveSig]
            int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB); // slot 12

            [PreserveSig]
            int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel); // slot 13

            [PreserveSig]
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, IntPtr pguidEventContext); // slot 14

            [PreserveSig]
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute); // slot 15

            [PreserveSig]
            int GetVolumeStepInfo(out uint pnStep, out uint pnStepCount); // slot 16

            [PreserveSig]
            int VolumeStepUp(IntPtr pguidEventContext); // slot 17

            [PreserveSig]
            int VolumeStepDown(IntPtr pguidEventContext); // slot 18

            [PreserveSig]
            int QueryHardwareSupport(out uint pdwHardwareSupportMask); // slot 19

            [PreserveSig]
            int GetVolumeRange(out float pfLevelMinDB, out float pfLevelMaxDB, out float pfLevelIncrementDB); // slot 20
        }

        private readonly object _gate = new object();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private IMMDeviceEnumerator _enumerator;
        private IAudioEndpointVolume _endpoint;
        private long _endpointCheckedMs = -10000;
        private bool _disposed;

        /// <summary>
        /// True if a default render audio endpoint is currently reachable.
        /// </summary>
        public bool HasAudioDevice
        {
            get
            {
                lock (_gate)
                {
                    if (_disposed) return false;
                    return GetEndpointLocked(false) != null;
                }
            }
        }

        /// <summary>
        /// Gets the current master volume scalar in [0.0, 1.0]. Returns 0.0f if unavailable.
        /// </summary>
        public float GetVolume()
        {
            lock (_gate)
            {
                if (_disposed) return 0.0f;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    IAudioEndpointVolume ep = GetEndpointLocked(attempt > 0);
                    if (ep == null) return 0.0f;
                    try
                    {
                        float level;
                        int hr = ep.GetMasterVolumeLevelScalar(out level);
                        if (hr == 0)
                        {
                            return Clamp01(level);
                        }
                        ReleaseEndpointLocked();
                    }
                    catch
                    {
                        ReleaseEndpointLocked();
                    }
                }
                return 0.0f;
            }
        }

        /// <summary>
        /// Adjusts master volume by delta (e.g. +0.05f / -0.05f), clamped to [0.0, 1.0].
        /// Automatically unmutes when raising volume from mute. Returns new level [0.0, 1.0].
        /// </summary>
        public float AdjustVolume(float delta)
        {
            lock (_gate)
            {
                if (_disposed) return 0.0f;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    IAudioEndpointVolume ep = GetEndpointLocked(attempt > 0);
                    if (ep == null) return 0.0f;
                    try
                    {
                        float current;
                        if (ep.GetMasterVolumeLevelScalar(out current) != 0)
                        {
                            ReleaseEndpointLocked();
                            continue;
                        }

                        float target = Clamp01(current + delta);
                        bool muted;
                        if (ep.GetMute(out muted) == 0 && muted && delta > 0.0f)
                        {
                            ep.SetMute(false, IntPtr.Zero);
                        }

                        if (ep.SetMasterVolumeLevelScalar(target, IntPtr.Zero) == 0)
                        {
                            return target;
                        }
                        ReleaseEndpointLocked();
                    }
                    catch
                    {
                        ReleaseEndpointLocked();
                    }
                }
                return 0.0f;
            }
        }

        /// <summary>
        /// Toggles master mute state and returns the new muted state.
        /// </summary>
        public bool ToggleMute()
        {
            lock (_gate)
            {
                if (_disposed) return false;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    IAudioEndpointVolume ep = GetEndpointLocked(attempt > 0);
                    if (ep == null) return false;
                    try
                    {
                        bool muted;
                        if (ep.GetMute(out muted) != 0)
                        {
                            ReleaseEndpointLocked();
                            continue;
                        }
                        bool next = !muted;
                        if (ep.SetMute(next, IntPtr.Zero) == 0)
                        {
                            return next;
                        }
                        ReleaseEndpointLocked();
                    }
                    catch
                    {
                        ReleaseEndpointLocked();
                    }
                }
                return false;
            }
        }

        /// <summary>
        /// Returns true if the default playback endpoint is currently muted.
        /// </summary>
        public bool IsMuted()
        {
            lock (_gate)
            {
                if (_disposed) return false;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    IAudioEndpointVolume ep = GetEndpointLocked(attempt > 0);
                    if (ep == null) return false;
                    try
                    {
                        bool muted;
                        if (ep.GetMute(out muted) == 0)
                        {
                            return muted;
                        }
                        ReleaseEndpointLocked();
                    }
                    catch
                    {
                        ReleaseEndpointLocked();
                    }
                }
                return false;
            }
        }

        public void Dispose()
        {
            IAudioEndpointVolume epToRelease;
            IMMDeviceEnumerator enumToRelease;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                epToRelease = _endpoint;
                _endpoint = null;
                enumToRelease = _enumerator;
                _enumerator = null;
            }
            if (epToRelease == null && enumToRelease == null) return;
            // P2-2c fix: Core Audio COM RCWs are typically instantiated on MTA
            // ThreadPool threads; release them from an MTA worker when Dispose()
            // is called from the STA main thread to avoid cross-apartment issues.
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                using (ManualResetEvent done = new ManualResetEvent(false))
                {
                    ThreadPool.QueueUserWorkItem(delegate(object state)
                    {
                        try
                        {
                            SafeReleaseCom(epToRelease);
                            SafeReleaseCom(enumToRelease);
                        }
                        finally
                        {
                            try { done.Set(); } catch (ObjectDisposedException) { }
                        }
                    });
                    done.WaitOne(150);
                }
            }
            else
            {
                SafeReleaseCom(epToRelease);
                SafeReleaseCom(enumToRelease);
            }
        }

        private IAudioEndpointVolume GetEndpointLocked(bool forceRefresh)
        {
            long nowMs = _clock.ElapsedMilliseconds;
            if (!forceRefresh && _endpoint != null && (nowMs - _endpointCheckedMs) < EndpointCacheTtlMs)
            {
                return _endpoint;
            }

            ReleaseEndpointLocked();
            _endpointCheckedMs = nowMs;

            IMMDevice device = null;
            try
            {
                if (_enumerator == null)
                {
                    Type comType = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator, false);
                    if (comType == null) return null;
                    _enumerator = Activator.CreateInstance(comType) as IMMDeviceEnumerator;
                    if (_enumerator == null) return null;
                }

                int hr = _enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleMultimedia, out device);
                if (hr != 0 || device == null)
                {
                    return null;
                }

                Guid iid = IidIAudioEndpointVolume;
                object raw;
                hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out raw);
                if (hr != 0 || raw == null)
                {
                    return null;
                }

                _endpoint = raw as IAudioEndpointVolume;
                return _endpoint;
            }
            catch
            {
                if (_enumerator != null)
                {
                    SafeReleaseCom(_enumerator);
                    _enumerator = null;
                }
                return null;
            }
            finally
            {
                if (device != null)
                {
                    SafeReleaseCom(device);
                }
            }
        }

        private void ReleaseEndpointLocked()
        {
            if (_endpoint != null)
            {
                SafeReleaseCom(_endpoint);
                _endpoint = null;
            }
        }

        private static void SafeReleaseCom(object obj)
        {
            try
            {
                if (obj != null && Marshal.IsComObject(obj))
                {
                    Marshal.ReleaseComObject(obj);
                }
            }
            catch
            {
            }
        }

        private static float Clamp01(float v)
        {
            if (v < 0.0f) return 0.0f;
            if (v > 1.0f) return 1.0f;
            return v;
        }
    }

    #endregion

    #region BrightnessController

    /// <summary>
    /// Continuous 0-100% monitor brightness controller supporting internal laptop
    /// panels (root\WMI), external monitors (dxva2.dll DDC/CI), and safe sub-zero
    /// software dimming via gdi32.dll SetDeviceGammaRamp (clamped to a >= 25% floor
    /// with guaranteed restoration of saved original gamma ramps on reset/exit).
    /// A single dedicated background thread owns all DDC/CI handles and coalesces
    /// rapid scroll/drag updates so I2C latency never stalls the mouse hook.
    /// Gracefully returns -1 on virtual/VM displays when software fallback is off.
    /// </summary>
    public sealed class BrightnessController : IDisposable
    {
        public const double MinSoftwareDimScale = 0.25;
        private const double MinSubZeroLogical = -(1.0 - MinSoftwareDimScale); // -0.75
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const uint MC_CAPS_BRIGHTNESS = 0x00000002;
        private const int DdcWriteGapMs = 35;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szPhysicalMonitorDescription;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public int rcLeft;
            public int rcTop;
            public int rcRight;
            public int rcBottom;
            public int rcWorkLeft;
            public int rcWorkTop;
            public int rcWorkRight;
            public int rcWorkBottom;
            public int dwFlags;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;

            public int StateFlags;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateDC(string lpszDriver, string lpszDevice, string lpszOutput, IntPtr lpInitData);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetDeviceGammaRamp(IntPtr hDC, [Out] ushort[] lpRamp);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetDeviceGammaRamp(IntPtr hDC, [In] ushort[] lpRamp);

        [DllImport("dxva2.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

        [DllImport("dxva2.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [DllImport("dxva2.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyPhysicalMonitor(IntPtr hMonitor);

        [DllImport("dxva2.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorCapabilities(IntPtr hMonitor, out uint pdwMonitorCapabilities, out uint pdwSupportedColorTemperatures);

        [DllImport("dxva2.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

        [DllImport("dxva2.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

        private sealed class MonitorEntry
        {
            public string Key;
            public IntPtr HMonitor;
            public string DeviceName;
            public string FriendlyName;
            public bool HasHardwareControl;
            public bool IsInternal;
            public int Percent;
            public double LogicalLevel;
            public double SoftwareScale;
        }

        private sealed class PendingBrightnessUpdate
        {
            public bool HasHardwareControl;
            public int HardwarePercent;
            public string DeviceName;
            public double SoftwareScale;
        }

        private sealed class DdcHandle
        {
            public IntPtr Handle;
            public uint Min;
            public uint Max;
        }

        private readonly object _gate = new object();
        private readonly object _gammaGate = new object();
        private readonly List<MonitorEntry> _monitors = new List<MonitorEntry>();
        private readonly Dictionary<string, PendingBrightnessUpdate> _pending = new Dictionary<string, PendingBrightnessUpdate>();
        // Owned exclusively by the background worker thread.
        private readonly Dictionary<string, DdcHandle> _ddcHandles = new Dictionary<string, DdcHandle>();
        // Guarded by _gammaGate: original display gamma ramps captured before any software dim.
        private readonly Dictionary<string, ushort[]> _savedGammaRamps = new Dictionary<string, ushort[]>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dimmedDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private readonly Thread _worker;
        private string _activeMonitorName = "";
        private bool _softwareDimFallbackEnabled;
        private bool _rescanRequested = true;
        private volatile bool _stop;
        private bool _disposed;

        public BrightnessController()
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            _worker = new Thread(WorkerLoop);
            _worker.IsBackground = true;
            _worker.Name = "mmf-brightness";
            _worker.Start();
        }

        /// <summary>
        /// Friendly name of the most recently targeted monitor (for HUD display).
        /// </summary>
        public string ActiveMonitorName
        {
            get
            {
                lock (_gate)
                {
                    return _activeMonitorName != null ? _activeMonitorName : "";
                }
            }
        }

        /// <summary>
        /// When true, monitors without WMI or DDC/CI support (e.g. virtual displays)
        /// fall back to safe GDI gamma-ramp dimming inside [25%..100%]. Defaults to
        /// false so legacy GetBrightness/AdjustBrightness calls still return -1 on
        /// non-hardware displays unless explicitly opted in.
        /// </summary>
        public bool SoftwareDimFallbackEnabled
        {
            get
            {
                lock (_gate) { return _softwareDimFallbackEnabled; }
            }
            set
            {
                lock (_gate) { _softwareDimFallbackEnabled = value; }
            }
        }

        /// <summary>
        /// Schedules a background rescan of internal, DDC/CI, and software-fallback monitors.
        /// </summary>
        public void Refresh()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _rescanRequested = true;
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>
        /// Returns the friendly name of the monitor under (cursorX, cursorY), or "".
        /// </summary>
        public string GetMonitorName(int cursorX, int cursorY)
        {
            IntPtr hMon = GetMonitorAt(cursorX, cursorY);
            lock (_gate)
            {
                MonitorEntry entry = FindTargetLocked(hMon, true);
                if (entry != null && !string.IsNullOrEmpty(entry.FriendlyName))
                {
                    _activeMonitorName = entry.FriendlyName;
                    return entry.FriendlyName;
                }
                return _activeMonitorName != null ? _activeMonitorName : "";
            }
        }

        /// <summary>
        /// Returns the current software dimming scale [0.25..1.0] for the monitor
        /// under (cursorX, cursorY). 1.0 means no software dimming is active.
        /// </summary>
        public double GetSoftwareDimScale(int cursorX, int cursorY)
        {
            IntPtr hMon = GetMonitorAt(cursorX, cursorY);
            lock (_gate)
            {
                MonitorEntry entry = FindTargetLocked(hMon, true);
                return entry != null ? entry.SoftwareScale : 1.0;
            }
        }

        /// <summary>
        /// Returns the cached brightness (0..100) for the monitor under the cursor,
        /// or -1 if no controllable display is present.
        /// </summary>
        public int GetBrightness(int cursorX, int cursorY)
        {
            IntPtr hMon = GetMonitorAt(cursorX, cursorY);
            lock (_gate)
            {
                MonitorEntry entry = FindTargetLocked(hMon, _softwareDimFallbackEnabled);
                if (entry == null) return -1;
                if (!string.IsNullOrEmpty(entry.FriendlyName)) _activeMonitorName = entry.FriendlyName;
                return entry.Percent;
            }
        }

        /// <summary>
        /// Returns the continuous logical brightness for the monitor under the cursor:
        /// [0.0..1.0] = hardware 0%..100% (or software-only [0.25..1.0]),
        /// [-0.75..0.0) = hardware 0% + sub-zero software dim (scale = 1.0 + value),
        /// or -1.0f if unavailable.
        /// </summary>
        public float GetBrightnessFloat(int cursorX, int cursorY)
        {
            IntPtr hMon = GetMonitorAt(cursorX, cursorY);
            lock (_gate)
            {
                MonitorEntry entry = FindTargetLocked(hMon, _softwareDimFallbackEnabled);
                if (entry == null) return -1.0f;
                if (!string.IsNullOrEmpty(entry.FriendlyName)) _activeMonitorName = entry.FriendlyName;
                return (float)entry.LogicalLevel;
            }
        }

        /// <summary>
        /// Adjusts brightness of the monitor under the cursor by deltaPercent.
        /// Supports sub-zero software dimming down to a 25% gamma floor when dragging
        /// below 0% on hardware displays (restoring the saved original ramp as soon
        /// as brightness rises above 0%). Returns the optimistic hardware/effective
        /// target (0..100) immediately for instant HUD feedback, or -1 if no
        /// controllable monitor exists.
        /// </summary>
        public int AdjustBrightness(int deltaPercent, int cursorX, int cursorY)
        {
            IntPtr hMon = GetMonitorAt(cursorX, cursorY);
            lock (_gate)
            {
                if (_disposed) return -1;
                MonitorEntry entry = FindTargetLocked(hMon, _softwareDimFallbackEnabled);
                if (entry == null)
                {
                    return -1;
                }

                if (!string.IsNullOrEmpty(entry.FriendlyName))
                {
                    _activeMonitorName = entry.FriendlyName;
                }

                if (deltaPercent != 0)
                {
                    ApplyDeltaLocked(entry, deltaPercent / 100.0);
                    QueuePendingLocked(entry);
                }
                return entry.Percent;
            }
        }

        /// <summary>
        /// Continuously adjusts brightness by a fractional delta (e.g. from a 120 Hz
        /// drag flywheel). Uses SoftwareDimFallbackEnabled for non-DDC displays.
        /// Returns [0.0..1.0] for hardware 0..100%, [-0.75..0.0) for sub-zero software
        /// dimming (gamma scale = 1.0 + return value), or -1.0f if unavailable.
        /// </summary>
        public float AdjustBrightnessFloat(float delta, int cursorX, int cursorY)
        {
            bool allowFallback;
            lock (_gate) { allowFallback = _softwareDimFallbackEnabled; }
            return AdjustBrightnessFloat(delta, cursorX, cursorY, allowFallback);
        }

        /// <summary>
        /// Continuously adjusts brightness by a fractional delta with explicit control
        /// over software-only dimming fallback on virtual/non-DDC displays.
        /// </summary>
        public float AdjustBrightnessFloat(float delta, int cursorX, int cursorY, bool allowSoftwareFallback)
        {
            double hw01;
            double swScale;
            string monName;
            if (!TryAdjustBrightness(delta, cursorX, cursorY, allowSoftwareFallback, out hw01, out swScale, out monName))
            {
                return -1.0f;
            }
            if (hw01 <= 0.0001 && swScale < 0.999)
            {
                double neg = swScale - 1.0;
                if (neg < MinSubZeroLogical) neg = MinSubZeroLogical;
                return (float)neg;
            }
            return (float)(hw01 > 0.0 ? hw01 : swScale);
        }

        /// <summary>
        /// Continuous brightness adjustment returning explicit hardware [0..1],
        /// software dim scale [0.25..1.0], and monitor friendly name for HUDs.
        /// </summary>
        public bool TryAdjustBrightness(
            float delta,
            int cursorX,
            int cursorY,
            bool allowSoftwareFallback,
            out double hardware01,
            out double softwareDimScale,
            out string monitorName)
        {
            hardware01 = 0.0;
            softwareDimScale = 1.0;
            monitorName = "";

            if (float.IsNaN(delta) || float.IsInfinity(delta)) delta = 0.0f;

            IntPtr hMon = GetMonitorAt(cursorX, cursorY);
            lock (_gate)
            {
                if (_disposed) return false;
                MonitorEntry entry = FindTargetLocked(hMon, allowSoftwareFallback);
                if (entry == null) return false;

                if (!string.IsNullOrEmpty(entry.FriendlyName))
                {
                    _activeMonitorName = entry.FriendlyName;
                }
                monitorName = entry.FriendlyName != null ? entry.FriendlyName : "";

                if (Math.Abs(delta) > 1e-6f)
                {
                    ApplyDeltaLocked(entry, (double)delta);
                    QueuePendingLocked(entry);
                }

                if (entry.HasHardwareControl)
                {
                    hardware01 = entry.LogicalLevel > 0.0 ? entry.LogicalLevel : 0.0;
                    if (hardware01 > 1.0) hardware01 = 1.0;
                }
                else
                {
                    hardware01 = 0.0;
                }
                softwareDimScale = entry.SoftwareScale;
                return true;
            }
        }

        /// <summary>
        /// Immediately restores original saved gamma ramps on all displays that were
        /// software-dimmed and resets software dimming scales back to 1.0.
        /// </summary>
        public void ResetSoftwareDimming()
        {
            lock (_gate)
            {
                for (int i = 0; i < _monitors.Count; i++)
                {
                    MonitorEntry m = _monitors[i];
                    m.SoftwareScale = 1.0;
                    if (m.HasHardwareControl)
                    {
                        if (m.LogicalLevel < 0.0) m.LogicalLevel = 0.0;
                        m.Percent = ClampPercent((int)Math.Round(m.LogicalLevel * 100.0));
                    }
                    else
                    {
                        m.LogicalLevel = 1.0;
                        m.Percent = 100;
                    }
                }
                foreach (PendingBrightnessUpdate u in _pending.Values)
                {
                    if (u != null) u.SoftwareScale = 1.0;
                }
            }
            RestoreAllGammaRamps();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _stop = true;
                Monitor.PulseAll(_gate);
            }

            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;

            try
            {
                if (_worker != null && _worker.IsAlive && Thread.CurrentThread != _worker)
                {
                    _worker.Join(300);
                }
            }
            finally
            {
                RestoreAllGammaRamps();
            }
        }

        private static void ApplyDeltaLocked(MonitorEntry entry, double delta)
        {
            if (entry.HasHardwareControl)
            {
                double next = entry.LogicalLevel + delta;
                if (next < MinSubZeroLogical) next = MinSubZeroLogical;
                else if (next > 1.0) next = 1.0;
                entry.LogicalLevel = next;

                if (next >= 0.0)
                {
                    entry.Percent = ClampPercent((int)Math.Round(next * 100.0));
                    entry.SoftwareScale = 1.0;
                }
                else
                {
                    entry.Percent = 0;
                    double scale = 1.0 + next;
                    if (scale < MinSoftwareDimScale) scale = MinSoftwareDimScale;
                    else if (scale > 1.0) scale = 1.0;
                    entry.SoftwareScale = scale;
                }
            }
            else
            {
                double scale = entry.SoftwareScale + delta;
                if (scale < MinSoftwareDimScale) scale = MinSoftwareDimScale;
                else if (scale > 1.0) scale = 1.0;
                entry.SoftwareScale = scale;
                entry.LogicalLevel = scale;
                entry.Percent = ClampPercent((int)Math.Round(scale * 100.0));
            }
        }

        private void QueuePendingLocked(MonitorEntry entry)
        {
            PendingBrightnessUpdate upd = new PendingBrightnessUpdate();
            upd.HasHardwareControl = entry.HasHardwareControl;
            upd.HardwarePercent = entry.Percent;
            upd.DeviceName = entry.DeviceName;
            upd.SoftwareScale = entry.SoftwareScale;
            _pending[entry.Key] = upd;
            Monitor.PulseAll(_gate);
        }

        private static int ClampPercent(int v)
        {
            if (v < 0) return 0;
            if (v > 100) return 100;
            return v;
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            Refresh();
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                Refresh();
            }
        }

        private static IntPtr GetMonitorAt(int x, int y)
        {
            try
            {
                POINT pt;
                pt.X = x;
                pt.Y = y;
                return MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private MonitorEntry FindTargetLocked(IntPtr hMon, bool allowSoftwareOnly)
        {
            if (_monitors.Count == 0) return null;

            if (hMon != IntPtr.Zero)
            {
                for (int i = 0; i < _monitors.Count; i++)
                {
                    MonitorEntry m = _monitors[i];
                    if (m.HMonitor == hMon && (m.HasHardwareControl || allowSoftwareOnly))
                    {
                        return m;
                    }
                }
            }

            // Fallback: built-in panel if present, otherwise first hardware-controllable monitor.
            for (int i = 0; i < _monitors.Count; i++)
            {
                if (_monitors[i].IsInternal) return _monitors[i];
            }
            for (int i = 0; i < _monitors.Count; i++)
            {
                if (_monitors[i].HasHardwareControl) return _monitors[i];
            }
            if (allowSoftwareOnly)
            {
                return _monitors[0];
            }
            return null;
        }

        private void WorkerLoop()
        {
            try
            {
                while (true)
                {
                    bool doScan = false;
                    string targetKey = null;
                    PendingBrightnessUpdate targetUpdate = null;

                    lock (_gate)
                    {
                        while (!_stop && !_rescanRequested && _pending.Count == 0)
                        {
                            Monitor.Wait(_gate);
                        }
                        if (_stop) break;

                        if (_rescanRequested)
                        {
                            _rescanRequested = false;
                            doScan = true;
                        }
                        else
                        {
                            foreach (KeyValuePair<string, PendingBrightnessUpdate> kv in _pending)
                            {
                                targetKey = kv.Key;
                                targetUpdate = kv.Value;
                                break;
                            }
                            if (targetKey != null)
                            {
                                _pending.Remove(targetKey);
                            }
                        }
                    }

                    if (doScan)
                    {
                        ScanMonitors();
                    }
                    else if (targetKey != null && targetUpdate != null)
                    {
                        ApplyBrightnessUpdate(targetKey, targetUpdate);
                    }
                }
            }
            finally
            {
                ReleaseDdcHandles();
                RestoreAllGammaRamps();
            }
        }

        private void ApplyBrightnessUpdate(string key, PendingBrightnessUpdate upd)
        {
            if (upd.HasHardwareControl)
            {
                ApplyHardwareBrightness(key, upd.HardwarePercent);
            }
            if (!string.IsNullOrEmpty(upd.DeviceName))
            {
                ApplySoftwareGamma(upd.DeviceName, upd.SoftwareScale);
            }
        }

        private void ApplyHardwareBrightness(string key, int percent)
        {
            if (key == "internal")
            {
                WriteWmiBrightness(percent);
                return;
            }

            DdcHandle ddc;
            if (_ddcHandles.TryGetValue(key, out ddc) && ddc != null)
            {
                try
                {
                    uint val = ddc.Min + (uint)Math.Round((ddc.Max - ddc.Min) * (Math.Max(0, Math.Min(100, percent)) / 100.0));
                    SetMonitorBrightness(ddc.Handle, val);
                }
                catch
                {
                }
                Thread.Sleep(DdcWriteGapMs);
            }
        }

        private void ApplySoftwareGamma(string deviceName, double scale)
        {
            if (string.IsNullOrEmpty(deviceName)) return;
            if (double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1.0;
            if (scale < MinSoftwareDimScale) scale = MinSoftwareDimScale;
            else if (scale > 1.0) scale = 1.0;

            lock (_gammaGate)
            {
                if (scale >= 0.999)
                {
                    if (!_dimmedDevices.Contains(deviceName)) return;
                    RestoreDeviceGammaLocked(deviceName);
                    return;
                }

                IntPtr hdc = IntPtr.Zero;
                try
                {
                    hdc = CreateDC(null, deviceName, null, IntPtr.Zero);
                    if (hdc == IntPtr.Zero) return;

                    ushort[] orig;
                    if (!_savedGammaRamps.TryGetValue(deviceName, out orig) || orig == null || orig.Length != 768)
                    {
                        ushort[] captured = new ushort[768];
                        bool got = GetDeviceGammaRamp(hdc, captured) && IsValidGammaRamp(captured);
                        orig = got ? captured : BuildIdentityGammaRamp();
                        _savedGammaRamps[deviceName] = orig;
                    }

                    ushort[] dimmed = new ushort[768];
                    for (int i = 0; i < 768; i++)
                    {
                        int v = (int)Math.Round(orig[i] * scale);
                        if (v < 0) v = 0;
                        else if (v > 65535) v = 65535;
                        dimmed[i] = (ushort)v;
                    }

                    if (SetDeviceGammaRamp(hdc, dimmed))
                    {
                        _dimmedDevices.Add(deviceName);
                    }
                }
                catch
                {
                }
                finally
                {
                    if (hdc != IntPtr.Zero) DeleteDC(hdc);
                }
            }
        }

        private void RestoreDeviceGammaLocked(string deviceName)
        {
            if (string.IsNullOrEmpty(deviceName)) return;
            IntPtr hdc = IntPtr.Zero;
            try
            {
                hdc = CreateDC(null, deviceName, null, IntPtr.Zero);
                if (hdc == IntPtr.Zero) return;

                ushort[] orig;
                if (!_savedGammaRamps.TryGetValue(deviceName, out orig) || orig == null || orig.Length != 768)
                {
                    orig = BuildIdentityGammaRamp();
                }
                SetDeviceGammaRamp(hdc, orig);
            }
            catch
            {
            }
            finally
            {
                if (hdc != IntPtr.Zero) DeleteDC(hdc);
                _dimmedDevices.Remove(deviceName);
            }
        }

        private void RestoreAllGammaRamps()
        {
            lock (_gammaGate)
            {
                if (_dimmedDevices.Count == 0) return;
                List<string> devices = new List<string>(_dimmedDevices);
                for (int i = 0; i < devices.Count; i++)
                {
                    RestoreDeviceGammaLocked(devices[i]);
                }
                _dimmedDevices.Clear();
            }
        }

        private static bool IsValidGammaRamp(ushort[] ramp)
        {
            if (ramp == null || ramp.Length != 768) return false;
            // Ensure the captured ramp is not all-zeros (which would black out on restore).
            return ramp[255] > 0 || ramp[511] > 0 || ramp[767] > 0;
        }

        private static ushort[] BuildIdentityGammaRamp()
        {
            ushort[] ramp = new ushort[768];
            for (int i = 0; i < 256; i++)
            {
                ushort val = (ushort)(i * 257);
                ramp[i] = val;
                ramp[256 + i] = val;
                ramp[512 + i] = val;
            }
            return ramp;
        }

        private static void WriteWmiBrightness(int percent)
        {
            byte level = (byte)Math.Max(0, Math.Min(100, percent));
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            obj.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, level });
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private void ReleaseDdcHandles()
        {
            foreach (DdcHandle d in _ddcHandles.Values)
            {
                try
                {
                    if (d != null && d.Handle != IntPtr.Zero)
                    {
                        DestroyPhysicalMonitor(d.Handle);
                    }
                }
                catch
                {
                }
            }
            _ddcHandles.Clear();
        }

        private void ScanMonitors()
        {
            ReleaseDdcHandles();

            Dictionary<string, double> priorScales = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            lock (_gate)
            {
                for (int i = 0; i < _monitors.Count; i++)
                {
                    MonitorEntry prev = _monitors[i];
                    if (!string.IsNullOrEmpty(prev.DeviceName) && prev.SoftwareScale < 0.999)
                    {
                        priorScales[prev.DeviceName] = prev.SoftwareScale;
                    }
                }
            }

            List<MonitorEntry> found = new List<MonitorEntry>();
            List<string> internalCodes = new List<string>();

            // 1. Check for built-in laptop panel via root\WMI.
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            string inst = Convert.ToString(obj["InstanceName"]);
                            if (!string.IsNullOrEmpty(inst))
                            {
                                string[] parts = inst.Split('\\');
                                if (parts.Length > 1)
                                {
                                    internalCodes.Add(parts[1].ToUpperInvariant());
                                }
                            }
                            if (found.Count == 0)
                            {
                                int cur = Math.Max(0, Math.Min(100, Convert.ToInt32(obj["CurrentBrightness"])));
                                MonitorEntry entry = new MonitorEntry();
                                entry.Key = "internal";
                                entry.HMonitor = IntPtr.Zero;
                                entry.DeviceName = "";
                                entry.FriendlyName = "Built-in Display";
                                entry.HasHardwareControl = true;
                                entry.IsInternal = true;
                                entry.Percent = cur;
                                entry.LogicalLevel = cur / 100.0;
                                entry.SoftwareScale = 1.0;
                                found.Add(entry);
                            }
                        }
                    }
                }
            }
            catch
            {
                // Desktop or VM without WMI backlight interface.
            }

            // 2. Enumerate display monitors for DDC/CI external monitors and software-dim targets.
            List<IntPtr> hMonitors = new List<IntPtr>();
            try
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr hMon, IntPtr hdc, IntPtr rc, IntPtr data)
                {
                    hMonitors.Add(hMon);
                    return true;
                }, IntPtr.Zero);
            }
            catch
            {
            }

            for (int m = 0; m < hMonitors.Count; m++)
            {
                IntPtr hMon = hMonitors[m];
                try
                {
                    MONITORINFOEX mi = new MONITORINFOEX();
                    mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
                    if (!GetMonitorInfo(hMon, ref mi)) continue;

                    string devName = mi.szDevice != null ? mi.szDevice : "";
                    DISPLAY_DEVICE dd = new DISPLAY_DEVICE();
                    dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                    string code = "";
                    string ddFriendly = "";
                    if (EnumDisplayDevices(devName, 0, ref dd, 1))
                    {
                        if (!string.IsNullOrEmpty(dd.DeviceString))
                        {
                            ddFriendly = dd.DeviceString.Trim();
                        }
                        if (!string.IsNullOrEmpty(dd.DeviceID))
                        {
                            string[] pathParts = dd.DeviceID.Split('#');
                            if (pathParts.Length > 2)
                            {
                                code = pathParts[1].ToUpperInvariant();
                            }
                        }
                    }

                    // Bind the HMONITOR + device name to the internal panel entry when matched.
                    if (code.Length > 0 && internalCodes.Contains(code))
                    {
                        for (int k = 0; k < found.Count; k++)
                        {
                            if (found[k].IsInternal && found[k].HMonitor == IntPtr.Zero)
                            {
                                found[k].HMonitor = hMon;
                                found[k].DeviceName = devName;
                                found[k].FriendlyName = PickMonitorName(ddFriendly, null, true, m + 1);
                                double savedScale;
                                if (priorScales.TryGetValue(devName, out savedScale))
                                {
                                    found[k].SoftwareScale = savedScale;
                                    if (found[k].Percent == 0 && savedScale < 0.999)
                                    {
                                        found[k].LogicalLevel = savedScale - 1.0;
                                    }
                                }
                            }
                        }
                        continue;
                    }

                    bool addedDdc = false;
                    string fallbackPhysName = "";
                    uint count;
                    if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out count) && count > 0)
                    {
                        PHYSICAL_MONITOR[] phys = new PHYSICAL_MONITOR[count];
                        if (GetPhysicalMonitorsFromHMONITOR(hMon, count, phys))
                        {
                            for (int i = 0; i < phys.Length; i++)
                            {
                                IntPtr handle = phys[i].hPhysicalMonitor;
                                string physDesc = phys[i].szPhysicalMonitorDescription != null
                                    ? phys[i].szPhysicalMonitorDescription.Trim()
                                    : "";
                                if (string.IsNullOrEmpty(fallbackPhysName) && !string.IsNullOrEmpty(physDesc))
                                {
                                    fallbackPhysName = physDesc;
                                }

                                int percent;
                                DdcHandle ddc = ProbeDdc(handle, out percent);
                                if (ddc != null)
                                {
                                    string key = "ddc-" + hMon.ToInt64().ToString() + "-" + i.ToString();
                                    _ddcHandles[key] = ddc;

                                    MonitorEntry entry = new MonitorEntry();
                                    entry.Key = key;
                                    entry.HMonitor = hMon;
                                    entry.DeviceName = devName;
                                    entry.FriendlyName = PickMonitorName(ddFriendly, physDesc, false, m + 1);
                                    entry.HasHardwareControl = true;
                                    entry.IsInternal = false;
                                    entry.Percent = percent;
                                    entry.LogicalLevel = percent / 100.0;
                                    entry.SoftwareScale = 1.0;

                                    double savedScale;
                                    if (priorScales.TryGetValue(devName, out savedScale))
                                    {
                                        entry.SoftwareScale = savedScale;
                                        if (percent == 0 && savedScale < 0.999)
                                        {
                                            entry.LogicalLevel = savedScale - 1.0;
                                        }
                                    }

                                    found.Add(entry);
                                    addedDdc = true;
                                }
                                else if (handle != IntPtr.Zero)
                                {
                                    DestroyPhysicalMonitor(handle);
                                }
                            }
                        }
                    }

                    if (!addedDdc)
                    {
                        // Register a software-dimming-capable entry for displays without WMI/DDC.
                        MonitorEntry swEntry = new MonitorEntry();
                        swEntry.Key = "sw-" + hMon.ToInt64().ToString();
                        swEntry.HMonitor = hMon;
                        swEntry.DeviceName = devName;
                        swEntry.FriendlyName = PickMonitorName(ddFriendly, fallbackPhysName, false, m + 1);
                        swEntry.HasHardwareControl = false;
                        swEntry.IsInternal = false;
                        double savedScale;
                        if (priorScales.TryGetValue(devName, out savedScale))
                        {
                            swEntry.SoftwareScale = savedScale;
                        }
                        else
                        {
                            swEntry.SoftwareScale = 1.0;
                        }
                        swEntry.LogicalLevel = swEntry.SoftwareScale;
                        swEntry.Percent = ClampPercent((int)Math.Round(swEntry.SoftwareScale * 100.0));
                        found.Add(swEntry);
                    }
                }
                catch
                {
                }
            }

            lock (_gate)
            {
                _monitors.Clear();
                for (int i = 0; i < found.Count; i++)
                {
                    _monitors.Add(found[i]);
                }
                if (string.IsNullOrEmpty(_activeMonitorName) && _monitors.Count > 0)
                {
                    _activeMonitorName = _monitors[0].FriendlyName != null ? _monitors[0].FriendlyName : "";
                }
            }
        }

        private static string PickMonitorName(string ddFriendly, string physDesc, bool isInternal, int indexOneBased)
        {
            if (isInternal)
            {
                if (!string.IsNullOrEmpty(ddFriendly) && !IsGenericMonitorName(ddFriendly))
                {
                    return ddFriendly;
                }
                return "Built-in Display";
            }
            if (!string.IsNullOrEmpty(physDesc) && !IsGenericMonitorName(physDesc))
            {
                return physDesc;
            }
            if (!string.IsNullOrEmpty(ddFriendly) && !IsGenericMonitorName(ddFriendly))
            {
                return ddFriendly;
            }
            if (!string.IsNullOrEmpty(physDesc)) return physDesc;
            if (!string.IsNullOrEmpty(ddFriendly)) return ddFriendly;
            return "Display " + indexOneBased.ToString();
        }

        private static bool IsGenericMonitorName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string lower = name.Trim().ToLowerInvariant();
            return lower == "generic pnp monitor"
                || lower == "generic non-pnp monitor"
                || lower == "generic monitor"
                || lower == "default monitor";
        }

        private static DdcHandle ProbeDdc(IntPtr handle, out int percent)
        {
            percent = -1;
            if (handle == IntPtr.Zero) return null;

            uint min, cur, max;
            bool ok = GetMonitorBrightness(handle, out min, out cur, out max);
            if (!ok)
            {
                uint caps, temps;
                if (!GetMonitorCapabilities(handle, out caps, out temps) || (caps & MC_CAPS_BRIGHTNESS) == 0)
                {
                    return null;
                }
                Thread.Sleep(60);
                ok = GetMonitorBrightness(handle, out min, out cur, out max);
            }

            if (!ok || max <= min) return null;

            uint clampedCur = cur < min ? min : (cur > max ? max : cur);
            percent = (int)Math.Round((clampedCur - min) * 100.0 / (max - min));

            DdcHandle d = new DdcHandle();
            d.Handle = handle;
            d.Min = min;
            d.Max = max;
            return d;
        }
    }

    #endregion

    #region SmartZoomController

    /// <summary>
    /// System-wide smooth Smart Zoom powered by Magnification.dll
    /// (MagSetFullscreenTransform) with a 120 Hz critically-damped spring on a
    /// dedicated background thread anchored to the cursor position.
    /// </summary>
    public sealed class SmartZoomController : IDisposable
    {
        private const float MinZoom = 1.0f;
        private const float MaxZoom = 4.0f;
        private const float DefaultToggleZoom = 2.0f;
        private const double SpringOmega = 22.0; // critically damped, crisp & zero overshoot
        private const double FrameIntervalMs = 8.333; // ~120 Hz
        private const double SettleEps = 0.002;

        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagInitialize();

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagUninitialize();

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagSetFullscreenTransform(float magLevel, int xOffset, int yOffset);

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagGetFullscreenTransform(out float pMagLevel, out int pxOffset, out int pyOffset);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint ms);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint ms);

        private readonly object _gate = new object();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private Thread _worker;
        private bool _started;
        private bool _stop;
        private bool _disposed;

        private float _targetMag = MinZoom;
        private float _currentMag = MinZoom;
        private float _lastNonUnityZoom = DefaultToggleZoom;
        private int _anchorX;
        private int _anchorY;

        private bool _magInitialized;
        private bool _magUnavailable;

        /// <summary>
        /// Current live magnification level in [1.0, 4.0].
        /// </summary>
        public float CurrentZoom
        {
            get
            {
                lock (_gate) { return _currentMag; }
            }
        }

        /// <summary>
        /// True when target magnification is above 1.0x.
        /// </summary>
        public bool IsZoomed
        {
            get
            {
                lock (_gate) { return _targetMag > 1.01f; }
            }
        }

        /// <summary>
        /// Smoothly toggles system-wide zoom between 1.0x and 2.0x (or last zoom factor)
        /// anchored around (cursorX, cursorY). Returns the new target magnification.
        /// </summary>
        public float ToggleSmartZoom(int cursorX, int cursorY)
        {
            float target;
            lock (_gate)
            {
                if (_disposed || _magUnavailable) return MinZoom;

                _anchorX = cursorX;
                _anchorY = cursorY;

                if (_targetMag > 1.05f)
                {
                    _lastNonUnityZoom = ClampZoom(_targetMag);
                    _targetMag = MinZoom;
                }
                else
                {
                    _targetMag = ClampZoom(_lastNonUnityZoom > 1.05f ? _lastNonUnityZoom : DefaultToggleZoom);
                }

                target = _targetMag;
                Monitor.PulseAll(_gate);
            }

            EnsureWorker();
            return target;
        }

        /// <summary>
        /// Continuously adjusts target magnification by deltaFactor, clamped to [1.0, 4.0],
        /// anchored around (cursorX, cursorY). Returns the new target magnification.
        /// </summary>
        public float AdjustZoom(float deltaFactor, int cursorX, int cursorY)
        {
            float target;
            lock (_gate)
            {
                if (_disposed || _magUnavailable) return MinZoom;

                _anchorX = cursorX;
                _anchorY = cursorY;

                float next = ClampZoom(_targetMag + deltaFactor);
                _targetMag = next;
                if (next > 1.05f)
                {
                    _lastNonUnityZoom = next;
                }
                target = next;
                Monitor.PulseAll(_gate);
            }

            EnsureWorker();
            return target;
        }

        /// <summary>
        /// Smoothly updates the focal cursor coordinate while zoomed.
        /// </summary>
        public void UpdateCursor(int cursorX, int cursorY)
        {
            lock (_gate)
            {
                if (_disposed || _magUnavailable || _targetMag <= 1.01f) return;
                if (_anchorX == cursorX && _anchorY == cursorY) return;
                _anchorX = cursorX;
                _anchorY = cursorY;
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>
        /// Smoothly resets magnification back to 1.0x.
        /// </summary>
        public void Reset()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _targetMag = MinZoom;
                Monitor.PulseAll(_gate);
            }
        }

        public void Dispose()
        {
            Thread t;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _stop = true;
                _targetMag = MinZoom;
                t = _worker;
                Monitor.PulseAll(_gate);
            }

            if (t != null && t.IsAlive && Thread.CurrentThread != t)
            {
                t.Join(400);
            }
        }

        private void EnsureWorker()
        {
            lock (_gate)
            {
                if (_started || _disposed || _magUnavailable) return;
                _started = true;
                _worker = new Thread(WorkerLoop);
                _worker.IsBackground = true;
                _worker.Name = "mmf-smart-zoom";
                _worker.Start();
            }
        }

        private void WorkerLoop()
        {
            double mag = MinZoom;
            double magVel = 0.0;
            double focusX = 0.0;
            double focusY = 0.0;
            bool focusInitialized = false;
            bool animating = false;
            double lastSec = _clock.Elapsed.TotalSeconds;

            try
            {
                while (true)
                {
                    float targetMag;
                    int anchorX, anchorY;
                    bool stop;

                    lock (_gate)
                    {
                        while (!_stop)
                        {
                            double diffMag = Math.Abs(_targetMag - mag);
                            double diffX = focusInitialized ? Math.Abs(_anchorX - focusX) : 0.0;
                            double diffY = focusInitialized ? Math.Abs(_anchorY - focusY) : 0.0;

                            if (diffMag > SettleEps || Math.Abs(magVel) > 0.005 || (_targetMag > 1.01f && (diffX > 0.75 || diffY > 0.75)))
                            {
                                break;
                            }

                            if (animating)
                            {
                                animating = false;
                                timeEndPeriod(1);
                            }
                            Monitor.Wait(_gate);
                        }

                        stop = _stop;
                        targetMag = _targetMag;
                        anchorX = _anchorX;
                        anchorY = _anchorY;
                    }

                    if (stop) break;

                    if (!EnsureMagInitialized())
                    {
                        lock (_gate)
                        {
                            _magUnavailable = true;
                            _targetMag = MinZoom;
                            _currentMag = MinZoom;
                        }
                        break;
                    }

                    if (!focusInitialized)
                    {
                        focusX = anchorX;
                        focusY = anchorY;
                        focusInitialized = true;
                    }

                    if (!animating)
                    {
                        animating = true;
                        timeBeginPeriod(1);
                        lastSec = _clock.Elapsed.TotalSeconds - (FrameIntervalMs / 1000.0);
                    }

                    double nowSec = _clock.Elapsed.TotalSeconds;
                    double dt = nowSec - lastSec;
                    if (dt < 0.002) dt = 0.002;
                    else if (dt > 0.025) dt = 0.025;
                    lastSec = nowSec;

                    // Critically-damped spring for magnification.
                    double acc = SpringOmega * SpringOmega * (targetMag - mag) - 2.0 * SpringOmega * magVel;
                    magVel += acc * dt;
                    mag += magVel * dt;
                    if (mag < MinZoom) { mag = MinZoom; magVel = 0.0; }
                    else if (mag > MaxZoom) { mag = MaxZoom; magVel = 0.0; }

                    // Smooth cursor anchor tracking.
                    double follow = 1.0 - Math.Exp(-24.0 * dt);
                    focusX += (anchorX - focusX) * follow;
                    focusY += (anchorY - focusY) * follow;

                    // Snap cleanly when settled to avoid shimmering sub-pixel transforms.
                    if (Math.Abs(targetMag - mag) <= SettleEps && Math.Abs(magVel) <= 0.01)
                    {
                        mag = targetMag;
                        magVel = 0.0;
                    }

                    ApplyTransform((float)mag, focusX, focusY);

                    lock (_gate)
                    {
                        _currentMag = (float)mag;
                    }

                    Thread.Sleep(8);
                }
            }
            catch
            {
            }
            finally
            {
                if (animating)
                {
                    timeEndPeriod(1);
                }
                CleanupMag();
            }
        }

        private bool EnsureMagInitialized()
        {
            if (_magInitialized) return true;
            try
            {
                if (MagInitialize())
                {
                    _magInitialized = true;
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private void ApplyTransform(float mag, double cursorX, double cursorY)
        {
            if (mag <= 1.001f)
            {
                MagSetFullscreenTransform(1.0f, 0, 0);
                return;
            }

            int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (vw <= 0) vw = 1920;
            if (vh <= 0) vh = 1080;

            double scale = 1.0 - (1.0 / mag);
            double xOff = cursorX * scale;
            double yOff = cursorY * scale;

            double minX = vx * scale;
            double maxX = (vx + vw) * scale;
            double minY = vy * scale;
            double maxY = (vy + vh) * scale;

            if (xOff < minX) xOff = minX;
            else if (xOff > maxX) xOff = maxX;
            if (yOff < minY) yOff = minY;
            else if (yOff > maxY) yOff = maxY;

            MagSetFullscreenTransform(mag, (int)Math.Round(xOff), (int)Math.Round(yOff));
        }

        private void CleanupMag()
        {
            if (!_magInitialized) return;
            try
            {
                MagSetFullscreenTransform(1.0f, 0, 0);
            }
            catch
            {
            }
            try
            {
                MagUninitialize();
            }
            catch
            {
            }
            _magInitialized = false;
            lock (_gate)
            {
                _currentMag = MinZoom;
            }
        }

        private static float ClampZoom(float v)
        {
            if (v < MinZoom) return MinZoom;
            if (v > MaxZoom) return MaxZoom;
            return v;
        }
    }

    #endregion

    #region AudioDeviceSwitcher

    /// <summary>
    /// Describes an active Windows Core Audio render (playback) endpoint.
    /// </summary>
    public sealed class AudioOutputDevice
    {
        public string Id;
        public string Name;
        public bool IsDefault;
    }

    /// <summary>
    /// Pure-COM Windows audio output device enumerator and default-playback switcher
    /// (zero NuGet). Uses IMMDeviceEnumerator + IMMDeviceCollection + IPropertyStore
    /// (PKEY_Device_FriendlyName) and Windows' IPolicyConfig COM interface
    /// (CLSID {870AF99C-171D-4F9E-AF0D-E63DF40C2BC9}, IID {F8679F50-850A-41CF-9C72-430F290290C8}).
    /// </summary>
    public sealed class AudioDeviceSwitcher : IDisposable
    {
        private const int EDataFlowRender = 0;
        private const uint DeviceStateActive = 0x00000001;
        private const uint StgmRead = 0x00000000;
        private const int ERoleConsole = 0;
        private const int ERoleMultimedia = 1;
        private const int ERoleCommunications = 2;
        private const ushort VtLpwstr = 31;

        private static readonly Guid ClsidMMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid ClsidCPolicyConfigClient = new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
        private static readonly Guid FmtIdDeviceFriendlyName = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0");
        private const uint PidDeviceFriendlyName = 14;

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        // Exact 24-byte x64 PROPVARIANT layout (vt + 3 reserved ushorts + 16-byte union).
        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public IntPtr p;
            public IntPtr p2;
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig]
            int GetCount(out uint cProps);

            [PreserveSig]
            int GetAt(uint iProp, out PROPERTYKEY pkey);

            [PreserveSig]
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);

            [PreserveSig]
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);

            [PreserveSig]
            int Commit();
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(
                ref Guid iid,
                int dwClsCtx,
                IntPtr pActivationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

            [PreserveSig]
            int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);

            [PreserveSig]
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

            [PreserveSig]
            int GetState(out uint pdwState);
        }

        [ComImport]
        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out uint pcDevices);

            [PreserveSig]
            int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);

            [PreserveSig]
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);

            [PreserveSig]
            int RegisterEndpointNotificationCallback(IntPtr pClient);

            [PreserveSig]
            int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        // Windows 7/8/10/11 IPolicyConfig (vtable slots 3..14 after IUnknown 0..2).
        [ComImport]
        [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            [PreserveSig]
            int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr ppFormat); // slot 3

            [PreserveSig]
            int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, [MarshalAs(UnmanagedType.Bool)] bool bDefault, out IntPtr ppFormat); // slot 4

            [PreserveSig]
            int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName); // slot 5

            [PreserveSig]
            int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr pMixFormat); // slot 6

            [PreserveSig]
            int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, [MarshalAs(UnmanagedType.Bool)] bool bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod); // slot 7

            [PreserveSig]
            int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod); // slot 8

            [PreserveSig]
            int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr pMode); // slot 9

            [PreserveSig]
            int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode); // slot 10

            [PreserveSig]
            int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, [MarshalAs(UnmanagedType.Bool)] bool bFxStore, ref PROPERTYKEY key, out PROPVARIANT pv); // slot 11

            [PreserveSig]
            int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, [MarshalAs(UnmanagedType.Bool)] bool bFxStore, ref PROPERTYKEY key, ref PROPVARIANT pv); // slot 12

            [PreserveSig]
            int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role); // slot 13

            [PreserveSig]
            int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, [MarshalAs(UnmanagedType.Bool)] bool bVisible); // slot 14
        }

        private readonly object _gate = new object();

        /// <summary>
        /// Enumerates all active audio playback (render) endpoints sorted stably
        /// by friendly name, marking the current default endpoint.
        /// </summary>
        public List<AudioOutputDevice> GetActiveOutputDevices()
        {
            List<AudioOutputDevice> list = new List<AudioOutputDevice>();
            lock (_gate)
            {
                IMMDeviceEnumerator enumerator = null;
                IMMDeviceCollection collection = null;
                IMMDevice defaultDevice = null;
                try
                {
                    Type enumType = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator, false);
                    if (enumType == null) return list;
                    enumerator = Activator.CreateInstance(enumType) as IMMDeviceEnumerator;
                    if (enumerator == null) return list;

                    string defaultId = "";
                    if (enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleMultimedia, out defaultDevice) == 0 && defaultDevice != null)
                    {
                        string id;
                        if (defaultDevice.GetId(out id) == 0 && !string.IsNullOrEmpty(id))
                        {
                            defaultId = id;
                        }
                    }
                    else if (enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleConsole, out defaultDevice) == 0 && defaultDevice != null)
                    {
                        string id;
                        if (defaultDevice.GetId(out id) == 0 && !string.IsNullOrEmpty(id))
                        {
                            defaultId = id;
                        }
                    }

                    if (enumerator.EnumAudioEndpoints(EDataFlowRender, DeviceStateActive, out collection) != 0 || collection == null)
                    {
                        return list;
                    }

                    uint count;
                    if (collection.GetCount(out count) != 0 || count == 0)
                    {
                        return list;
                    }

                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice dev = null;
                        try
                        {
                            if (collection.Item(i, out dev) != 0 || dev == null) continue;
                            string id;
                            if (dev.GetId(out id) != 0 || string.IsNullOrEmpty(id)) continue;

                            string friendly = ReadDeviceFriendlyName(dev);
                            if (string.IsNullOrEmpty(friendly))
                            {
                                friendly = "Audio Output " + (i + 1).ToString();
                            }

                            AudioOutputDevice item = new AudioOutputDevice();
                            item.Id = id;
                            item.Name = friendly;
                            item.IsDefault = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                            list.Add(item);
                        }
                        finally
                        {
                            SafeReleaseCom(dev);
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    SafeReleaseCom(defaultDevice);
                    SafeReleaseCom(collection);
                    SafeReleaseCom(enumerator);
                }
            }

            list.Sort(delegate(AudioOutputDevice a, AudioOutputDevice b)
            {
                int cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
                if (cmp != 0) return cmp;
                return StringComparer.OrdinalIgnoreCase.Compare(a.Id, b.Id);
            });
            return list;
        }

        /// <summary>
        /// Returns the friendly name of the current default audio output device, or "".
        /// </summary>
        public string GetDefaultDeviceName()
        {
            List<AudioOutputDevice> devices = GetActiveOutputDevices();
            for (int i = 0; i < devices.Count; i++)
            {
                if (devices[i].IsDefault) return devices[i].Name;
            }
            return devices.Count > 0 ? devices[0].Name : "";
        }

        /// <summary>
        /// Switches the system default audio playback endpoint (Console, Multimedia,
        /// and Communications roles) to the given IMMDevice endpoint ID string.
        /// </summary>
        public bool SetDefaultDevice(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return false;

            lock (_gate)
            {
                IPolicyConfig policy = null;
                try
                {
                    Type policyType = Type.GetTypeFromCLSID(ClsidCPolicyConfigClient, false);
                    if (policyType == null) return false;
                    policy = Activator.CreateInstance(policyType) as IPolicyConfig;
                    if (policy == null) return false;

                    int hrConsole = policy.SetDefaultEndpoint(deviceId, ERoleConsole);
                    int hrMulti = policy.SetDefaultEndpoint(deviceId, ERoleMultimedia);
                    policy.SetDefaultEndpoint(deviceId, ERoleCommunications);
                    return hrConsole == 0 || hrMulti == 0;
                }
                catch
                {
                    return false;
                }
                finally
                {
                    SafeReleaseCom(policy);
                }
            }
        }

        /// <summary>
        /// Cycles the default audio playback device forward (direction &gt;= 0) or
        /// backward (direction &lt; 0) across all active render endpoints.
        /// Returns the friendly name of the newly selected device for HUD feedback,
        /// or "Only 1 audio output" / "No audio outputs" when cycling is not possible.
        /// </summary>
        public string CycleDevice(int direction)
        {
            List<AudioOutputDevice> devices = GetActiveOutputDevices();
            if (devices.Count == 0)
            {
                return "No audio outputs";
            }
            if (devices.Count == 1)
            {
                return "Only 1 audio output";
            }

            int currentIndex = -1;
            for (int i = 0; i < devices.Count; i++)
            {
                if (devices[i].IsDefault)
                {
                    currentIndex = i;
                    break;
                }
            }
            if (currentIndex < 0) currentIndex = 0;

            int step = direction < 0 ? -1 : 1;
            int nextIndex = ((currentIndex + step) % devices.Count + devices.Count) % devices.Count;
            AudioOutputDevice target = devices[nextIndex];

            if (SetDefaultDevice(target.Id))
            {
                return target.Name;
            }
            return target.Name;
        }

        public void Dispose()
        {
            // All COM objects are deterministically released per call so cross-apartment
            // RCWs are never retained across thread lifetimes.
        }

        private static string ReadDeviceFriendlyName(IMMDevice device)
        {
            IPropertyStore store = null;
            PROPVARIANT pv = new PROPVARIANT();
            bool hasPv = false;
            try
            {
                if (device.OpenPropertyStore(StgmRead, out store) != 0 || store == null)
                {
                    return "";
                }

                PROPERTYKEY key;
                key.fmtid = FmtIdDeviceFriendlyName;
                key.pid = PidDeviceFriendlyName;

                if (store.GetValue(ref key, out pv) != 0)
                {
                    return "";
                }
                hasPv = true;

                if (pv.vt == VtLpwstr && pv.p != IntPtr.Zero)
                {
                    string name = Marshal.PtrToStringUni(pv.p);
                    return name != null ? name.Trim() : "";
                }
                return "";
            }
            catch
            {
                return "";
            }
            finally
            {
                if (hasPv)
                {
                    try { PropVariantClear(ref pv); }
                    catch { }
                }
                SafeReleaseCom(store);
            }
        }

        private static void SafeReleaseCom(object obj)
        {
            try
            {
                if (obj != null && Marshal.IsComObject(obj))
                {
                    Marshal.ReleaseComObject(obj);
                }
            }
            catch
            {
            }
        }
    }

    #endregion
}
