using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MmfWinBridge
{
    /// <summary>
    /// Port of Logitech HID++ 2.0 constants and CID->button table from Helper/Core/Buttons/LogitechCIDActivator.m.
    /// Ready to pair with Win32 SetupDi/HidD_GetAttributes enumeration for Logitech Unifying/Bolt/BLE mice.
    /// </summary>
    public static class LogitechHidpp
    {
        public const ushort LogitechVendorId = 0x046D;
        public const byte ReportLong = 0x11;
        public const byte ReportShort = 0x10;
        public const byte DeviceIndexBle = 0xFF;
        public const ushort FeatureReprogV4 = 0x1B04;
        public const byte DivertFlags = 0x03;

        public static readonly ushort[] ReceiverPids = new ushort[] { 0xC52B, 0xC534, 0xC548, 0xC547 };
        public static readonly ushort[] NativeTids = new ushort[] { 0x0038, 0x0039, 0x003A, 0x003C, 0x003E };

        public static readonly Dictionary<ushort, int> CidToButton = new Dictionary<ushort, int>
        {
            { 0x0052, 3 },  // Middle_Button
            { 0x0053, 4 },  // Back_Button
            { 0x0056, 5 },  // Forward_Button
            { 0x005B, 6 },  // Left_Tilt / M720 thumb-left
            { 0x005D, 7 },  // Right_Tilt / M720 thumb-right
            { 0x00D0, 8 },  // Virtual_Gesture_Button / M720 thumb
            { 0x00C3, 9 },  // Mouse_Gesture_Button (MX Master thumb)
            { 0x00C4, 10 }, // Smart_Shift (MX Master top)
            { 0x00D7, 11 }, // Virtual_Gesture_Button alt
            { 0x00ED, 12 }, // DPI_Change
            { 0x0059, 13 }, // Button_6
            { 0x005A, 14 }, // Left_Scroll / Button_7
            { 0x005C, 15 }, // Right_Scroll / Button_8
            { 0x005E, 16 }, // Button_9
            { 0x005F, 17 }, // Button_10
        };

        public static bool IsReceiverPid(ushort pid)
        {
            for (int i = 0; i < ReceiverPids.Length; i++)
                if (ReceiverPids[i] == pid) return true;
            return false;
        }

        public static bool IsNativeTid(ushort tid)
        {
            for (int i = 0; i < NativeTids.Length; i++)
                if (NativeTids[i] == tid) return true;
            return false;
        }

        public static byte[] BuildGetFeaturePacket(byte devIdx, ushort featureId)
        {
            byte[] pkt = new byte[20];
            pkt[0] = ReportLong;
            pkt[1] = devIdx;
            pkt[2] = 0x00;
            pkt[3] = 0x0E;
            pkt[4] = (byte)((featureId >> 8) & 0xFF);
            pkt[5] = (byte)(featureId & 0xFF);
            return pkt;
        }

        public static byte[] BuildGetCountPacket(byte devIdx, byte featureIndex)
        {
            byte[] pkt = new byte[20];
            pkt[0] = ReportLong;
            pkt[1] = devIdx;
            pkt[2] = featureIndex;
            pkt[3] = 0x0E;
            return pkt;
        }

        public static byte[] BuildGetCidInfoPacket(byte devIdx, byte featureIndex, byte index)
        {
            byte[] pkt = new byte[20];
            pkt[0] = ReportLong;
            pkt[1] = devIdx;
            pkt[2] = featureIndex;
            pkt[3] = 0x1E;
            pkt[4] = index;
            return pkt;
        }

        public static byte[] BuildSetCidReportingPacket(byte devIdx, byte featureIndex, ushort cid, byte flags)
        {
            byte[] pkt = new byte[20];
            pkt[0] = ReportLong;
            pkt[1] = devIdx;
            pkt[2] = featureIndex;
            pkt[3] = 0x3E;
            pkt[4] = (byte)((cid >> 8) & 0xFF);
            pkt[5] = (byte)(cid & 0xFF);
            pkt[6] = flags;
            return pkt;
        }

        // HID++ 1.0 receiver short-report register commands (7 bytes, devIdx = 0xFF).
        public static byte[] BuildGetRegisterPacket(byte regAddr)
        {
            byte[] pkt = new byte[7];
            pkt[0] = ReportShort;
            pkt[1] = DeviceIndexBle; // 0xFF = receiver
            pkt[2] = 0x81;           // GET_REGISTER
            pkt[3] = regAddr;
            return pkt;
        }

        public static byte[] BuildSetRegisterPacket(byte regAddr, byte p0, byte p1, byte p2)
        {
            byte[] pkt = new byte[7];
            pkt[0] = ReportShort;
            pkt[1] = DeviceIndexBle; // 0xFF = receiver
            pkt[2] = 0x80;           // SET_REGISTER
            pkt[3] = regAddr;
            pkt[4] = p0;
            pkt[5] = p1;
            pkt[6] = p2;
            return pkt;
        }

        // swId embedded in the low nibble of the function byte (0x0E, 0x1E, 0x3E -> swId 0x0E).
        public const byte SoftwareId = 0x0E;

        /// <summary>
        /// Looks up the stable button number for a CID in CidToButton, else returns 0x10000 + cid
        /// so unknown CIDs get a deterministic, collision-free button id across sessions.
        /// </summary>
        public static int GetButtonIdForCid(ushort cid)
        {
            int btn;
            if (CidToButton.TryGetValue(cid, out btn)) return btn;
            return 0x10000 + cid;
        }

        /// <summary>
        /// Canonical human-friendly label for a CID, matching MmfConfig.cs clean
        /// names so rescans never overwrite them with "(CID 0x....)" suffixes.
        /// Unknown CIDs include the hex CID so users can identify them.
        /// </summary>
        public static string GetCidFriendlyName(ushort cid, int buttonId)
        {
            switch (cid)
            {
                case 0x0050: return "Left Click";
                case 0x0051: return "Right Click";
                case 0x0052: return "Middle Click";
                case 0x0053: return "Back Button";
                case 0x0056: return "Forward Button";
                case 0x0059: return "Button 6";
                case 0x005A: return "Scroll Left Button";
                case 0x005B: return "Tilt Wheel Left";
                case 0x005C: return "Scroll Right Button";
                case 0x005D: return "Tilt Wheel Right";
                case 0x005E: return "Button 9";
                case 0x005F: return "Button 10";
                case 0x00C3: return "Thumb / Gesture Button";
                case 0x00C4: return "SmartShift / Mode Button";
                case 0x00D0: return "Thumb / Gesture Button";
                case 0x00D7: return "Thumb / Gesture Button (alt)";
                case 0x00ED: return "DPI Change Button";
                case 0x00FD: return "DPI Switch Button";
                default: return "Button (CID 0x" + cid.ToString("X4") + ")";
            }
        }
    }

    public sealed class DiscoveredCidButton
    {
        public int ButtonId;
        public ushort Cid;
        public ushort Tid;
        public byte Flags;
        public string DisplayName;
        public byte DeviceIndex;
        public ushort ProductId;
    }

    /// <summary>
    /// Win32 HID++ 2.0 runtime: enumerates Logitech (VID_046D) vendor HID collections via
    /// setupapi + hid.dll, probes receiver slots / BLE device index, diverts reprogrammable
    /// controls (feature 0x1B04) and raises events as diverted CIDs go down/up. Keeps diversion
    /// alive with a 25s timer and re-diverts on power resume.
    /// </summary>
    public sealed class LogitechHidppRuntime : IDisposable
    {
        // MARK: - Win32 interop

        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        private const uint WAIT_OBJECT_0 = 0x00000000;
        private const uint WAIT_TIMEOUT = 0x00000102;
        private const int ERROR_IO_PENDING = 997;
        private const int ERROR_NOT_FOUND = 1168;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDD_ATTRIBUTES
        {
            public int Size;
            public ushort VendorID;
            public ushort ProductID;
            public ushort VersionNumber;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            public ushort Reserved0;
            public ushort Reserved1;
            public ushort Reserved2;
            public ushort Reserved3;
            public ushort Reserved4;
            public ushort Reserved5;
            public ushort Reserved6;
            public ushort Reserved7;
            public ushort Reserved8;
            public ushort Reserved9;
            public ushort Reserved10;
            public ushort Reserved11;
            public ushort Reserved12;
            public ushort Reserved13;
            public ushort Reserved14;
            public ushort Reserved15;
            public ushort Reserved16;
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps;
            public ushort NumberInputValueCaps;
            public ushort NumberInputDataIndices;
            public ushort NumberOutputButtonCaps;
            public ushort NumberOutputValueCaps;
            public ushort NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps;
            public ushort NumberFeatureValueCaps;
            public ushort NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OVERLAPPED
        {
            public IntPtr Internal;
            public IntPtr InternalHigh;
            public uint Offset;
            public uint OffsetHigh;
            public IntPtr hEvent;
        }

        [DllImport("hid.dll")]
        private static extern void HidD_GetHidGuid(out Guid hidGuid);
        [DllImport("hid.dll")]
        private static extern bool HidD_GetAttributes(IntPtr hidDeviceObject, ref HIDD_ATTRIBUTES attributes);
        [DllImport("hid.dll")]
        private static extern bool HidD_GetPreparsedData(IntPtr hidDeviceObject, out IntPtr preparsedData);
        [DllImport("hid.dll")]
        private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);
        [DllImport("hid.dll")]
        private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);
        // SET_REPORT control transfer. Logitech Unifying/Bolt receivers answer HID++
        // register writes sent as SET_REPORT (what macOS IOHIDDeviceSetReport does),
        // not interrupt-OUT WriteFile — so WriteFile transmits but never gets a reply.
        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_SetOutputReport(IntPtr hidDeviceObject, IntPtr reportBuffer, uint reportBufferLength);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, int deviceInterfaceDetailDataSize, ref int requiredSize, IntPtr deviceInfoData);
        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
        // IntPtr overloads: the OVERLAPPED struct and the data buffer are both
        // unmanaged (Marshal.AllocHGlobal). The GC can never move them, so they
        // stay valid across ERROR_IO_PENDING while WaitForSingleObject blocks.
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(IntPtr handle, IntPtr buffer, uint numberOfBytesToRead, out uint numberOfBytesRead, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetOverlappedResult(IntPtr handle, IntPtr overlapped, out uint numberOfBytesTransferred, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(IntPtr handle, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateEvent(IntPtr eventAttributes, bool manualReset, bool initialState, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ResetEvent(IntPtr handle);

        private static readonly IntPtr InvalidHandle = new IntPtr(-1);
        private static readonly int OverlappedSize = Marshal.SizeOf(typeof(OVERLAPPED));
        private static readonly int OverlappedEventOffset = Marshal.OffsetOf(typeof(OVERLAPPED), "hEvent").ToInt32();

        // Allocate a zeroed, unmovable OVERLAPPED in unmanaged memory with hEvent set.
        // Free with Marshal.FreeHGlobal. The returned pointer stays valid (never moves)
        // for the whole ERROR_IO_PENDING window, unlike a managed `ref OVERLAPPED` local.
        private static IntPtr AllocOverlapped(IntPtr hEvent)
        {
            IntPtr ov = Marshal.AllocHGlobal(OverlappedSize);
            for (int i = 0; i < OverlappedSize; i++) Marshal.WriteByte(ov, i, 0);
            Marshal.WriteIntPtr(ov, OverlappedEventOffset, hEvent);
            return ov;
        }

        // Hex-dump the first `len` bytes of an unmanaged buffer for wire-level diagnostics.
        private static string HexDump(IntPtr buf, int len)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder(len * 3);
            for (int i = 0; i < len; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(Marshal.ReadByte(buf, i).ToString("X2"));
            }
            return sb.ToString();
        }

        private static string HexDump(byte[] buf, int len)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder(len * 3);
            for (int i = 0; i < len && i < buf.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(buf[i].ToString("X2"));
            }
            return sb.ToString();
        }

        // MARK: - Per-handle state

        private sealed class PendingWaiter
        {
            public byte DevIdx;
            public byte FeatureIdx;
            public byte SwId;
            // True for HID++ 1.0 register commands (0x80/0x81): match exact buf[3] == SwId
            // (including 0x00 for register 0x00) instead of matching the low nibble swId.
            public bool MatchExactFnByte;
            public byte[] Response;
            public ManualResetEvent Signal;
        }

        private sealed class SlotState
        {
            public byte DeviceIndex;
            public byte FeatureIndex;
            public List<ushort> DivertedCids;
            public List<ushort> PressedCids;
            public List<DiscoveredCidButton> Buttons;
            public readonly object PressedLock = new object();
            public int ConsecutiveKeepAliveFails;
            public bool IsSleeping;

            public SlotState()
            {
                DivertedCids = new List<ushort>();
                PressedCids = new List<ushort>();
                Buttons = new List<DiscoveredCidButton>();
            }
        }

        private sealed class HidHandle
        {
            public IntPtr Handle;
            public string Path;
            public ushort ProductId;
            public bool IsReceiver;
            public ushort OutputLength;
            public ushort InputLength;
            // True only when both report lengths are exactly 20, i.e. this is the
            // HID++ 2.0 long-report collection. 0x11 20-byte probes must ONLY go here;
            // sending them to a 7-byte short collection fails with ERROR_INVALID_PARAMETER.
            public bool SupportsLong;
            public bool WirelessNotifEnabled;
            public int PairedCount;
            public Thread Reader;
            public volatile bool Stop;
            public Dictionary<byte, SlotState> Slots; // keyed by device index
            public object WaiterLock;
            public PendingWaiter Waiter; // only one in-flight request per handle (serialized)

            public HidHandle()
            {
                Slots = new Dictionary<byte, SlotState>();
                WaiterLock = new object();
            }
        }

        // MARK: - Instance fields

        private readonly Action<string> _logger;
        private readonly object _lock = new object();
        private readonly List<HidHandle> _handles = new List<HidHandle>();
        private readonly List<DiscoveredCidButton> _discovered = new List<DiscoveredCidButton>();
        private Timer _keepAlive;
        private Timer _arrivalDebounceTimer;
        private readonly ManualResetEvent _disposeEvent = new ManualResetEvent(false);
        private volatile bool _disposed;
        private bool _started;
        private int _rescanInProgress;
        private int _keepAliveTickCount;
        private int _emptyBackoffTicks = 12; // 12 * 5s = 60s initial backoff when no slots/handles found
        private int _emptyTicksElapsed;
        private bool _arrivalIsHidInterface;
        private long _lastBroadcastCheckTicks;
        private int _consecutiveKeepAliveFails;
        private int _wakeGeneration;
        private bool _lastSendTransportFailed;

        // Instant wake-on-activity & live diagnostics state (lock-free hot path).
        private volatile bool _needsActivityWake;
        private volatile bool _hasOpenHandles;
        private volatile int _activeDivertedCount;
        private volatile bool _hasSleepingSlot;
        private volatile int _receiverPairedCount;
        private volatile bool _everDivertedAny;
        private long _lastActivityProbeQpc;
        private int _consecGenericActivityMisses;
        private static readonly long ActivityCooldownFastQpc = Stopwatch.Frequency * 2L;
        private static readonly long ActivityCooldownSlowQpc = Stopwatch.Frequency * 5L;

        // Per-scan accounting for LastScanSummary, reset at the start of every Rescan.
        // _scanErrorSlots counts slots that replied with a HID++ error; _scanProbedSlots
        // counts slots we actually probed; _scanLastErrCode holds the most recent HID++
        // error code (0x09 == ERR_RESOURCE_ERROR, what an empty/virtual Unifying receiver
        // returns on every slot); _scanSawReceiver is true if any opened collection was a
        // receiver PID (e.g. PID_C52B).
        private int _scanErrorSlots;
        private int _scanResourceErrSlots;
        private int _scanProbedSlots;
        private byte _scanLastErrCode;
        private bool _scanSawC52b;
        private bool _scanSawReceiver;

        // HID++ ERR_RESOURCE_ERROR: an empty / virtual Unifying receiver slot (or asleep wireless mouse).
        private const byte ErrResourceError = 0x09;
        // The classic Unifying receiver PID; a Parallels virtual facade presents this.
        private const ushort UnifyingReceiverPid = 0xC52B;

        // Runtime-wide verbose flag: while a probe is in flight AND verbose diagnostics are
        // enabled, EVERY reader logs raw TX/RX hex. Lets us see whether a receiver reply
        // lands on a sibling collection (e.g. the 7-byte short collection) instead of the
        // 20-byte long one it was sent on. Off by default so --run/--gui stay clean; only
        // --cid-probe turns it on via VerboseProbe.
        private volatile bool _probingVerbose;

        // When true, Rescan logs raw TX/RX wire hex. Set by the --cid-probe path only.
        public bool VerboseProbe;

        // Human-readable summary of the most recent scan, shown in the Settings UI.
        // Distinguishes a real device with diverted CID buttons from an asleep paired
        // mouse, an empty / virtual Unifying receiver, and no Logitech HID++ device.
        public string LastScanSummary { get; private set; }

        public bool NeedsActivityWake { get { return _needsActivityWake; } }
        public int ActiveDivertedCount { get { return _activeDivertedCount; } }
        public bool HasOpenHandles { get { return _hasOpenHandles; } }

        public string DebugHidppState
        {
            get
            {
                if (_activeDivertedCount > 0) return "active";
                if (_hasOpenHandles && (_hasSleepingSlot || _receiverPairedCount > 0 || _everDivertedAny)) return "asleep";
                if (_hasOpenHandles) return "receiver_empty";
                return "none";
            }
        }

        public ushort[] GetActiveDivertedCids()
        {
            lock (_lock)
            {
                List<ushort> cids = new List<ushort>();
                for (int i = 0; i < _discovered.Count; i++)
                {
                    DiscoveredCidButton b = _discovered[i];
                    if (b != null && b.Cid != 0 && !cids.Contains(b.Cid))
                    {
                        cids.Add(b.Cid);
                    }
                }
                return cids.ToArray();
            }
        }

        public event Action<int, ushort, string, bool> CidButtonStateChanged;
        public event Action<DiscoveredCidButton[]> DevicesChanged;

        public LogitechHidppRuntime(Action<string> logger)
        {
            _logger = logger;
            LastScanSummary = "No Logitech HID++ scan run yet.";
        }

        private void Log(string msg)
        {
            if (_logger != null)
            {
                try { _logger(msg); }
                catch { }
            }
        }

        // MARK: - Public API

        public void Start()
        {
            lock (_lock)
            {
                if (_started) return;
                _started = true;
            }
            try { Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged; }
            catch (Exception e) { Log("PowerModeChanged subscribe failed: " + e.Message); }

            // Non-blocking initial scan.
            Thread t = new Thread(new ThreadStart(InitialScan));
            t.IsBackground = true;
            t.Name = "hidpp-initial-scan";
            t.Start();

            _keepAlive = new Timer(new TimerCallback(KeepAliveTick), null, 5000, 5000);
        }

        /// <summary>
        /// Super-fast (~2 ns, zero-allocation, lock-free) wake hook safe to call
        /// directly from WH_MOUSE_LL on real mouse motion/wheel/click activity.
        /// When open receiver handles exist with 0 diverted CIDs or any sleeping slot,
        /// triggers a debounced ThreadPool in-place re-divert (< 50 ms) without tearing
        /// down any handles.
        /// </summary>
        public void NotifyUserMouseActivity()
        {
            if (_disposed || !_needsActivityWake) return;
            TryScheduleActivityProbe(false);
        }

        /// <summary>
        /// High-priority wake hook called from RawInputListener when a mouse packet
        /// arrives specifically from a Logitech VID_046D device. Always uses the fast
        /// 2000 ms debounce ceiling and immediately resets generic miss backoff.
        /// </summary>
        public void NotifyLogitechMouseActivity()
        {
            if (_disposed || !_needsActivityWake) return;
            Interlocked.Exchange(ref _consecGenericActivityMisses, 0);
            TryScheduleActivityProbe(true);
        }

        private void TryScheduleActivityProbe(bool fromLogitechDevice)
        {
            long now = Stopwatch.GetTimestamp();
            long last = Interlocked.Read(ref _lastActivityProbeQpc);
            long cooldown = (fromLogitechDevice || _consecGenericActivityMisses < 3)
                ? ActivityCooldownFastQpc
                : ActivityCooldownSlowQpc;
            if (last != 0 && (now - last) < cooldown) return;
            if (Interlocked.CompareExchange(ref _lastActivityProbeQpc, now, last) != last) return;

            string reason = "activity-wake";
            bool isLogi = fromLogitechDevice;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (_disposed) return;
                    bool foundAny = RunInPlaceReprobeAsync(reason, 0, false);
                    if (foundAny)
                    {
                        Interlocked.Exchange(ref _consecGenericActivityMisses, 0);
                    }
                    else if (!isLogi)
                    {
                        Interlocked.Increment(ref _consecGenericActivityMisses);
                    }
                }
                catch (Exception e)
                {
                    Log("Activity wake probe failed: " + e.Message);
                }
            });
        }

        /// <summary>
        /// Immediately queues an in-place re-probe of open receiver/direct handles on the
        /// ThreadPool (bypassing the activity debounce). Used when the user edits a CID
        /// button in Settings, clicks Re-Probe Logitech Now, or triggers an undiverted
        /// shortcut observation.
        /// </summary>
        public void TriggerImmediateInPlaceProbe(string reason)
        {
            if (_disposed) return;
            string tag = string.IsNullOrEmpty(reason) ? "manual-reprobe" : reason;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (_disposed) return;
                    if (!_hasOpenHandles)
                    {
                        RescanInternal(true, false);
                        return;
                    }
                    RunInPlaceReprobeAsync(tag, 0, true);
                }
                catch (Exception e)
                {
                    Log("TriggerImmediateInPlaceProbe(" + tag + ") failed: " + e.Message);
                }
            });
        }

        /// <summary>
        /// Debounced (~500 ms) async hot-plug / reconnect recovery hook for
        /// WM_DEVICECHANGE and DJ_PAIRING notifications. Safe to call repeatedly.
        /// </summary>
        public void NotifyDeviceArrival()
        {
            NotifyDeviceArrival(true);
        }

        /// <summary>
        /// Distinguishes genuine HID interface arrival/removal or DJ_PAIRING events
        /// (isHidInterfaceEvent=true) from generic OS-wide DBT_DEVNODES_CHANGED
        /// broadcasts (isHidInterfaceEvent=false) so unrelated Windows/VM device
        /// broadcasts never tear down open HID handles or spam logs.
        /// </summary>
        public void NotifyDeviceArrival(bool isHidInterfaceEvent)
        {
            lock (_lock)
            {
                if (_disposed) return;
                if (!isHidInterfaceEvent)
                {
                    // Generic DBT_DEVNODES_CHANGED broadcast: if we already have open
                    // HID++ handles listening for DJ_PAIRING & HID interface events,
                    // ignore unrelated OS broadcasts completely.
                    if (_handles.Count > 0) return;
                    long now = Environment.TickCount;
                    if (_lastBroadcastCheckTicks != 0 && (now - _lastBroadcastCheckTicks) >= 0 && (now - _lastBroadcastCheckTicks) < 15000)
                        return;
                    _lastBroadcastCheckTicks = now;
                }
                else
                {
                    _arrivalIsHidInterface = true;
                }
                // Reset idle backoff so hot-plugged / woken devices are picked up promptly.
                _emptyBackoffTicks = 12;
                _emptyTicksElapsed = 0;
                if (_arrivalDebounceTimer == null)
                {
                    _arrivalDebounceTimer = new Timer(new TimerCallback(ArrivalDebounceTick), null, 500, Timeout.Infinite);
                }
                else
                {
                    try { _arrivalDebounceTimer.Change(500, Timeout.Infinite); }
                    catch (ObjectDisposedException) { }
                }
            }
        }

        private void ArrivalDebounceTick(object state)
        {
            try
            {
                bool quiet;
                lock (_lock)
                {
                    if (_disposed) return;
                    bool hidEvent = _arrivalIsHidInterface;
                    _arrivalIsHidInterface = false;
                    quiet = !hidEvent || _discovered.Count == 0;
                }
                RescanInternal(false, quiet);
            }
            catch (Exception e)
            {
                Log("ArrivalDebounceTick failed: " + e.Message);
            }
        }

        private void InitialScan()
        {
            try { Rescan(); }
            catch (Exception e) { Log("InitialScan failed: " + e.Message); }
        }

        public DiscoveredCidButton[] GetDiscoveredButtons()
        {
            lock (_lock)
            {
                return _discovered.ToArray();
            }
        }

        public string StatusSummary()
        {
            lock (_lock)
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                sb.Append("HID++ runtime: ");
                sb.Append(_handles.Count.ToString());
                sb.Append(" VID_046D collection(s) open; ");
                sb.Append(_discovered.Count.ToString());
                sb.Append(" diverted CID(s).");
                for (int i = 0; i < _handles.Count; i++)
                {
                    HidHandle h = _handles[i];
                    sb.Append("\n  PID 0x");
                    sb.Append(h.ProductId.ToString("X4"));
                    sb.Append(h.IsReceiver ? " [receiver]" : " [direct]");
                    sb.Append(" slots=");
                    sb.Append(h.Slots.Count.ToString());
                }
                return sb.ToString();
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                _wakeGeneration++;
            }
            try { _disposeEvent.Set(); } catch { }
            try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged; }
            catch { }
            if (_keepAlive != null)
            {
                _keepAlive.Dispose();
                _keepAlive = null;
            }
            Timer arrivalTimer;
            lock (_lock)
            {
                arrivalTimer = _arrivalDebounceTimer;
                _arrivalDebounceTimer = null;
            }
            if (arrivalTimer != null)
            {
                arrivalTimer.Dispose();
            }
            CloseAllHandles();
            try { _disposeEvent.Close(); } catch { }
        }

        // MARK: - Rescan

        public DiscoveredCidButton[] Rescan()
        {
            return RescanInternal(true, false);
        }

        private DiscoveredCidButton[] RescanInternal(bool alwaysNotify, bool quietIfEmpty)
        {
            if (Interlocked.CompareExchange(ref _rescanInProgress, 1, 0) != 0)
            {
                return GetDiscoveredButtons();
            }
            try
            {
                return RescanCore(alwaysNotify, quietIfEmpty);
            }
            finally
            {
                Interlocked.Exchange(ref _rescanInProgress, 0);
            }
        }

        // Caller MUST hold _rescanInProgress == 1.
        private DiscoveredCidButton[] RescanCore(bool alwaysNotify, bool quietIfEmpty)
        {
            DiscoveredCidButton[] prevButtons;
            lock (_lock)
            {
                if (_disposed) return new DiscoveredCidButton[0];
                prevButtons = _discovered.ToArray();
            }

            // Tear down existing handles/readers first so nothing leaks.
            CloseAllHandles();

            bool quiet = quietIfEmpty && prevButtons.Length == 0;
            List<HidHandle> opened = EnumerateHidppCollections(quiet);

            lock (_lock)
            {
                _handles.Clear();
                _handles.AddRange(opened);
                _hasOpenHandles = (_handles.Count > 0);
            }

            // Reset per-scan accounting so LastScanSummary reflects only this pass.
            _scanErrorSlots = 0;
            _scanResourceErrSlots = 0;
            _scanProbedSlots = 0;
            _scanLastErrCode = 0;
            _scanSawC52b = false;
            _scanSawReceiver = false;
            _receiverPairedCount = 0;
            for (int i = 0; i < opened.Count; i++)
            {
                HidHandle oh = opened[i];
                if (oh.IsReceiver) _scanSawReceiver = true;
                if (oh.ProductId == UnifyingReceiverPid) _scanSawC52b = true;
            }

            // Start readers BEFORE issuing any request so there is zero write/read race.
            for (int i = 0; i < opened.Count; i++)
            {
                StartReader(opened[i], quiet);
            }
            // Give every reader a moment to post its first overlapped ReadFile before we
            // write, so a fast reply can't arrive before anyone is listening.
            if (opened.Count > 0) Thread.Sleep(50);
            // Raw wire logging only when explicitly probing (--cid-probe); --run/--gui stay quiet.
            _probingVerbose = VerboseProbe;

            // Enable HID++ 1.0 Unifying/Bolt receiver wireless notifications (REG 0x00, bit 0x01)
            // and query paired device count (REG 0x02) on any 7-byte short receiver collection so
            // the receiver pushes 0x41 DEVICE_CONNECTION events immediately on Easy-Switch or wake.
            int totalPaired = 0;
            for (int i = 0; i < opened.Count; i++)
            {
                HidHandle sh = opened[i];
                if (sh.IsReceiver && sh.OutputLength == 7 && sh.InputLength == 7)
                {
                    EnableReceiverWirelessNotifications(sh, quiet);
                    totalPaired += sh.PairedCount;
                }
            }
            _receiverPairedCount = totalPaired;

            List<DiscoveredCidButton> all = new List<DiscoveredCidButton>();
            for (int i = 0; i < opened.Count; i++)
            {
                HidHandle h = opened[i];
                // HID++ 2.0 0x11 long reports (20 bytes) must ONLY be written to a 20/20
                // collection. Skip the 7-byte short collection entirely for probing;
                // writing a 20-byte 0x11 report there fails with ERROR_INVALID_PARAMETER.
                if (!h.SupportsLong)
                {
                    if (!quiet)
                    {
                        Log("Skipping HID++ 2.0 probe on PID 0x" + h.ProductId.ToString("X4") + " (out=" + h.OutputLength.ToString() + " in=" + h.InputLength.ToString() + " is not a 20/20 long collection).");
                    }
                    continue;
                }
                byte[] slotsToProbe = SlotsForHandle(h);
                for (int j = 0; j < slotsToProbe.Length; j++)
                {
                    byte devIdx = slotsToProbe[j];
                    List<DiscoveredCidButton> found = ActivateSlot(h, devIdx);
                    if (found != null) all.AddRange(found);
                }
            }
            _probingVerbose = false;

            lock (_lock)
            {
                _discovered.Clear();
                _discovered.AddRange(all);
                _keepAliveTickCount = 0;
                _consecutiveKeepAliveFails = 0;
                if (all.Count > 0)
                {
                    _everDivertedAny = true;
                    _emptyBackoffTicks = 12;
                    _emptyTicksElapsed = 0;
                }
                else if (_receiverPairedCount > 0 || _everDivertedAny)
                {
                    _emptyBackoffTicks = 6; // 30s fallback when a real paired mouse is asleep
                    _emptyTicksElapsed = 0;
                }
            }
            RefreshWakeFlags();

            DiscoveredCidButton[] arr = all.ToArray();
            bool changed = !ButtonSetsEqual(prevButtons, arr);
            LastScanSummary = BuildScanSummary(arr.Length);
            if (!quietIfEmpty || changed || arr.Length > 0 || prevButtons.Length > 0)
            {
                Log("ScanSummary: " + LastScanSummary);
                Log("Rescan complete: " + arr.Length.ToString() + " diverted CID(s) across " + opened.Count.ToString() + " collection(s).");
            }
            if (alwaysNotify || changed)
            {
                Action<DiscoveredCidButton[]> dc = DevicesChanged;
                if (dc != null)
                {
                    try { dc(arr); }
                    catch (Exception e) { Log("DevicesChanged handler threw: " + e.Message); }
                }
            }
            return arr;
        }

        private static bool ButtonSetsEqual(DiscoveredCidButton[] a, DiscoveredCidButton[] b)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null) return false;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                DiscoveredCidButton x = a[i];
                DiscoveredCidButton y = b[i];
                if (x == null || y == null)
                {
                    if (x != y) return false;
                    continue;
                }
                if (x.ButtonId != y.ButtonId
                    || x.Cid != y.Cid
                    || x.ProductId != y.ProductId
                    || x.DeviceIndex != y.DeviceIndex
                    || !string.Equals(x.DisplayName, y.DisplayName, StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        private byte[] SlotsForHandle(HidHandle h)
        {
            if (h.IsReceiver)
                return new byte[] { 1, 2, 3, 4, 5, 6 };
            return new byte[] { LogitechHidpp.DeviceIndexBle, 0x01 };
        }

        // Compose the human-readable scan summary shown in the Settings UI from
        // the per-scan counters and receiver pairing/sleep state.
        private string BuildScanSummary(int divertedCount)
        {
            // Real CID buttons were diverted on a live device.
            if (divertedCount > 0)
            {
                return "Connected: Logitech HID++ (" + divertedCount.ToString() + " extra button(s) active)";
            }
            // A real receiver is open with paired device(s) or a previously active slot
            // that is currently asleep / switched to another Easy-Switch channel.
            if (_hasOpenHandles && (_hasSleepingSlot || _receiverPairedCount > 0 || _everDivertedAny))
            {
                return "Logitech receiver ready \u2014 mouse asleep (auto-activates on move/click)";
            }
            // Only a virtual/empty Unifying receiver (PID_C52B) answered with
            // ERR_RESOURCE_ERROR on every probed slot and 0 paired devices.
            if (_scanSawC52b && _scanProbedSlots > 0 && _scanResourceErrSlots == _scanProbedSlots)
            {
                return "Virtual/empty Logitech Unifying receiver \u2014 if your mouse is on macOS Bluetooth via Parallels, standard buttons & tilt wheel work; for Logitech CID buttons pass a USB receiver directly to the VM or run natively on Windows.";
            }
            // A Logitech HID++ receiver collection was opened but no diverted CID
            // buttons and no virtual-receiver signature came back.
            if (_scanSawReceiver)
            {
                return "Logitech HID++ receiver present but no extra CID buttons found (standard buttons, X1/X2, Tilt & Raw Input active).";
            }
            // No Logitech HID++ receiver / BLE mouse found at all.
            return "No Logitech HID++ receiver/Bluetooth mouse detected (standard buttons, X1/X2, Tilt & Raw Input active).";
        }

        // Recompute lock-free wake flags without ever nesting _lock and h.WaiterLock.
        private void RefreshWakeFlags()
        {
            List<HidHandle> snap;
            int divertedCount;
            lock (_lock)
            {
                snap = new List<HidHandle>(_handles);
                divertedCount = _discovered.Count;
            }
            bool anySleeping = false;
            for (int i = 0; i < snap.Count; i++)
            {
                HidHandle hh = snap[i];
                lock (hh.WaiterLock)
                {
                    foreach (SlotState st in hh.Slots.Values)
                    {
                        if (st.IsSleeping)
                        {
                            anySleeping = true;
                            break;
                        }
                    }
                }
                if (anySleeping) break;
            }
            bool open = (snap.Count > 0);
            _hasOpenHandles = open;
            _activeDivertedCount = divertedCount;
            _hasSleepingSlot = anySleeping;
            _needsActivityWake = open && (divertedCount == 0 || anySleeping);
        }

        // Read-modify-write HID++ 1.0 receiver register 0x00 (ENABLE_REPORTS) setting
        // p1 |= 0x01 (Wireless Notifications -> 0x41 DEVICE_CONNECTION), and read
        // register 0x02 (CONNECTION_STATE) to detect paired device count even when asleep.
        private void EnableReceiverWirelessNotifications(HidHandle shortHandle, bool quiet)
        {
            byte p0 = 0x00;
            byte p1 = 0x00;
            byte p2 = 0x00;
            byte[] getReg0 = LogitechHidpp.BuildGetRegisterPacket(0x00);
            byte[] resp0 = SendShortAndWait(shortHandle, getReg0, LogitechHidpp.DeviceIndexBle, 0x81, 0x00);
            if (resp0 != null)
            {
                p0 = resp0[4];
                p1 = resp0[5];
                p2 = resp0[6];
            }
            byte newP1 = (byte)(p1 | 0x01); // Wireless notifications (Solaar NOTIFICATION_FLAG.wireless = 0x000100)
            byte[] setReg0 = LogitechHidpp.BuildSetRegisterPacket(0x00, p0, newP1, p2);
            byte[] setResp = SendShortAndWait(shortHandle, setReg0, LogitechHidpp.DeviceIndexBle, 0x80, 0x00);
            shortHandle.WirelessNotifEnabled = (setResp != null);

            byte[] getReg2 = LogitechHidpp.BuildGetRegisterPacket(0x02);
            byte[] resp2 = SendShortAndWait(shortHandle, getReg2, LogitechHidpp.DeviceIndexBle, 0x81, 0x02);
            if (resp2 != null)
            {
                shortHandle.PairedCount = resp2[5];
            }
            if (!quiet)
            {
                Log("Receiver PID 0x" + shortHandle.ProductId.ToString("X4")
                    + ": wireless notifications " + (shortHandle.WirelessNotifEnabled ? "enabled" : "unavailable")
                    + " (reg0=" + p0.ToString("X2") + " " + newP1.ToString("X2") + " " + p2.ToString("X2")
                    + "), paired=" + shortHandle.PairedCount.ToString());
            }
        }

        // MARK: - Enumeration

        private List<HidHandle> EnumerateHidppCollections(bool quietIfEmpty)
        {
            List<HidHandle> result = new List<HidHandle>();
            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);

            IntPtr devInfo = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (devInfo == InvalidHandle)
            {
                Log("SetupDiGetClassDevs failed: " + Marshal.GetLastWin32Error().ToString());
                return result;
            }

            try
            {
                uint index = 0;
                while (true)
                {
                    SP_DEVICE_INTERFACE_DATA ifaceData = new SP_DEVICE_INTERFACE_DATA();
                    ifaceData.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, index, ref ifaceData))
                        break;
                    index++;

                    int requiredSize = 0;
                    SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, IntPtr.Zero, 0, ref requiredSize, IntPtr.Zero);
                    if (requiredSize <= 0) continue;

                    IntPtr detail = Marshal.AllocHGlobal(requiredSize);
                    try
                    {
                        // cbSize: 8 on 64-bit, 6 on 32-bit (NOT the allocated size).
                        int cbSize = (IntPtr.Size == 8) ? 8 : 6;
                        Marshal.WriteInt32(detail, cbSize);
                        int reqAgain = 0;
                        if (!SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, detail, requiredSize, ref reqAgain, IntPtr.Zero))
                            continue;

                        // DevicePath string starts after the 4-byte cbSize field.
                        IntPtr pathPtr = new IntPtr(detail.ToInt64() + 4);
                        string path = Marshal.PtrToStringUni(pathPtr);
                        if (path == null || path.Length == 0) continue;

                        HidHandle opened = TryOpenHidppPath(path, quietIfEmpty);
                        if (opened != null) result.Add(opened);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detail);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(devInfo);
            }

            if (!quietIfEmpty || result.Count > 0)
            {
                Log("Enumeration found " + result.Count.ToString() + " Logitech HID++ collection(s).");
            }
            return result;
        }

        // True when the HID device interface path carries the Logitech vendor id,
        // covering both the USB/HID spelling (VID_046D) and the Bluetooth spelling
        // (VID&0002046D), case-insensitively. Used as a fallback when
        // HidD_GetAttributes does not report the VID on some BT stacks.
        private static bool PathHasLogitechVid(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string p = path.ToUpperInvariant();
            return p.IndexOf("VID_046D", StringComparison.Ordinal) >= 0
                || p.IndexOf("VID&0002046D", StringComparison.Ordinal) >= 0;
        }

        private HidHandle TryOpenHidppPath(string path, bool quiet)
        {
            // Probe attributes/caps using a non-overlapped read handle (cheap, closed right after).
            IntPtr probe = CreateFile(path, GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (probe == InvalidHandle) return null;

            ushort pid = 0;
            ushort outLen = 0;
            ushort inLen = 0;
            bool match = false;
            try
            {
                HIDD_ATTRIBUTES attrs = new HIDD_ATTRIBUTES();
                attrs.Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
                if (!HidD_GetAttributes(probe, ref attrs)) { CloseHandle(probe); return null; }
                // Accept both USB (HID++ receiver / direct) and native Windows
                // Bluetooth LE / HOGP Logitech mice (M720, MX Master 3S, etc.).
                // HidD_GetAttributes reports VID 0x046D for both transports, but a
                // few BT stacks leave VendorID blank while the device path still
                // carries the Logitech VID (e.g. ...VID&0002046D... under
                // BTHLEDEVICE / BTHENUM). Fall back to a path-string VID check so
                // those BLE mice still match and run HID++ 2.0 via devIdx = 0xFF.
                bool vidMatch = (attrs.VendorID == LogitechHidpp.LogitechVendorId);
                if (!vidMatch && PathHasLogitechVid(path)) vidMatch = true;
                if (!vidMatch) { CloseHandle(probe); return null; }
                pid = attrs.ProductID;

                IntPtr preparsed;
                if (!HidD_GetPreparsedData(probe, out preparsed)) { CloseHandle(probe); return null; }
                try
                {
                    HIDP_CAPS caps;
                    HidP_GetCaps(preparsed, out caps);
                    outLen = caps.OutputReportByteLength;
                    inLen = caps.InputReportByteLength;
                    // Diagnostic: log every VID_046D collection found so we can see the live
                    // Bolt wire layout (PID, UsagePage, Usage, InLen, OutLen, path suffix).
                    if (!quiet)
                    {
                        string suffix = path;
                        int amp = path.LastIndexOf('&');
                        if (amp >= 0 && amp + 1 < path.Length) suffix = path.Substring(amp);
                        Log("VID_046D collection: PID=0x" + pid.ToString("X4")
                            + " UsagePage=0x" + caps.UsagePage.ToString("X4")
                            + " Usage=0x" + caps.Usage.ToString("X4")
                            + " InLen=" + inLen.ToString()
                            + " OutLen=" + outLen.ToString()
                            + " Path=" + suffix);
                    }
                    bool vendorPage = (caps.UsagePage == 0xFF00 || caps.UsagePage == 0xFF43);
                    // HID++ 2.0 long reports require EXACTLY 20/20. Only these collections
                    // may receive 0x11 20-byte probes.
                    bool longColl = (caps.OutputReportByteLength == 20 && caps.InputReportByteLength == 20);
                    bool shortColl = (caps.OutputReportByteLength == 7 && caps.InputReportByteLength == 7);
                    if (vendorPage && (longColl || shortColl)) match = true;
                }
                finally
                {
                    HidD_FreePreparsedData(preparsed);
                }
            }
            catch (Exception e)
            {
                if (!quiet) Log("Probe failed for " + path + ": " + e.Message);
                CloseHandle(probe);
                return null;
            }
            CloseHandle(probe);
            if (!match) return null;

            // Open the real overlapped handle used for reading + writing.
            IntPtr handle = CreateFile(path, GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (handle == InvalidHandle)
            {
                if (!quiet) Log("CreateFile (overlapped) failed for " + path + ": " + Marshal.GetLastWin32Error().ToString());
                return null;
            }

            HidHandle hh = new HidHandle();
            hh.Handle = handle;
            hh.Path = path;
            hh.ProductId = pid;
            hh.IsReceiver = LogitechHidpp.IsReceiverPid(pid);
            hh.OutputLength = outLen;
            hh.InputLength = inLen;
            hh.SupportsLong = (outLen == 20 && inLen == 20);
            if (!quiet)
            {
                Log("Opened HID++ collection PID 0x" + pid.ToString("X4") + (hh.IsReceiver ? " [receiver]" : " [direct]") + " out=" + outLen.ToString() + " in=" + inLen.ToString() + " supportsLong=" + (hh.SupportsLong ? "1" : "0"));
            }
            return hh;
        }

        // MARK: - Reader thread

        private sealed class ReaderStartArgs
        {
            public HidHandle Handle;
            public bool Quiet;
        }

        private void StartReader(HidHandle h, bool quiet)
        {
            h.Stop = false;
            Thread t = new Thread(new ParameterizedThreadStart(ReaderLoop));
            t.IsBackground = true;
            t.Name = "hidpp-reader";
            h.Reader = t;
            ReaderStartArgs args = new ReaderStartArgs();
            args.Handle = h;
            args.Quiet = quiet;
            t.Start(args);
        }

        private void ReaderLoop(object state)
        {
            ReaderStartArgs args = (ReaderStartArgs)state;
            HidHandle h = args.Handle;
            uint readLen = (h.InputLength >= 7) ? (uint)h.InputLength : 20;
            if (!args.Quiet)
            {
                Log("Reader started PID 0x" + h.ProductId.ToString("X4") + " readLen=" + readLen.ToString() + " (in=" + h.InputLength.ToString() + ")");
            }
            IntPtr evt = CreateEvent(IntPtr.Zero, true, false, null);
            // Unmanaged read buffer + OVERLAPPED. Both live in the native heap for the
            // entire ERROR_IO_PENDING window, so GC compaction during WaitForSingleObject
            // can never move or corrupt them.
            IntPtr buf = Marshal.AllocHGlobal((int)readLen);
            IntPtr ov = AllocOverlapped(evt);
            byte[] managed = new byte[readLen];
            try
            {
                while (!h.Stop)
                {
                    ResetEvent(evt);
                    for (int oi = 0; oi < OverlappedSize; oi++) Marshal.WriteByte(ov, oi, 0);
                    Marshal.WriteIntPtr(ov, OverlappedEventOffset, evt);
                    uint got;
                    bool ok = ReadFile(h.Handle, buf, readLen, out got, ov);
                    if (!ok)
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err != ERROR_IO_PENDING)
                        {
                            if (h.Stop) break;
                            Thread.Sleep(50);
                            continue;
                        }
                        // Wait for the pending read (or cancellation on Stop).
                        bool ioCompleted = false;
                        while (!h.Stop)
                        {
                            uint w = WaitForSingleObject(evt, 200);
                            if (w == WAIT_OBJECT_0)
                            {
                                ioCompleted = true;
                                break;
                            }
                        }
                        if (!ioCompleted)
                        {
                            // P0-1 fix: NEVER free ov/buf while kernel ReadFile IRP is still in flight.
                            // Explicitly cancel this overlapped IRP and wait for completion before exiting.
                            bool cancelled = CancelIoEx(h.Handle, ov);
                            int cancelErr = cancelled ? 0 : Marshal.GetLastWin32Error();
                            uint cancelGot;
                            if (cancelled || cancelErr == ERROR_NOT_FOUND)
                            {
                                GetOverlappedResult(h.Handle, ov, out cancelGot, true);
                            }
                            else
                            {
                                WaitForSingleObject(evt, 1000);
                            }
                            break;
                        }
                        if (h.Stop)
                        {
                            // Event already signaled (either completed or aborted by CloseAllHandles' CancelIoEx).
                            uint stopGot;
                            GetOverlappedResult(h.Handle, ov, out stopGot, false);
                            break;
                        }
                        if (!GetOverlappedResult(h.Handle, ov, out got, false))
                        {
                            if (h.Stop) break;
                            continue;
                        }
                    }
                    if (_probingVerbose && got > 0 && got < 4)
                    {
                        Log("RX(short) PID 0x" + h.ProductId.ToString("X4") + " got=" + got.ToString() + ": " + HexDump(buf, (int)got));
                    }
                    if (got >= 4)
                    {
                        int copy = (got < readLen) ? (int)got : (int)readLen;
                        Marshal.Copy(buf, managed, 0, copy);
                        DispatchReport(h, managed, copy);
                    }
                }
            }
            catch (Exception e)
            {
                if (!h.Stop) Log("ReaderLoop error: " + e.Message);
            }
            finally
            {
                if (ov != IntPtr.Zero) Marshal.FreeHGlobal(ov);
                Marshal.FreeHGlobal(buf);
                if (evt != IntPtr.Zero) CloseHandle(evt);
            }
        }

        private void DispatchReport(HidHandle h, byte[] buf, int len)
        {
            // Verbatim wire logging during probing so we can read the live Bolt traffic.
            if (_probingVerbose)
            {
                Log("RX PID 0x" + h.ProductId.ToString("X4") + " usage/in=" + h.InputLength.ToString() + " len=" + len.ToString() + ": " + HexDump(buf, len));
            }
            byte reportId = buf[0];
            if (reportId != LogitechHidpp.ReportLong && reportId != LogitechHidpp.ReportShort) return;

            byte devIdx = buf[1];
            byte featureIdx = buf[2];
            byte fnByte = buf[3];

            // HID++ error replies MUST be matched to the waiter FIRST, before the
            // normal response / button-event routing below. Two shapes exist:
            //   HID++ 1.0 error:  10 <devIdx> 8F <subId> <addr> <errCode> 00  (featureIdx==0x8F)
            //   HID++ 2.0 error:  (10|11) <devIdx> FF <fnByte> <featureIdx> <errCode> ...
            // Both carry featureIdx (buf[2]) == 0x8F or 0xFF. Previously the 0x8F
            // form was misread as featureIdx=0x8F / fn=0x00 (a button event) and
            // dropped, so the pending waiter for this devIdx never woke and
            // SendAndWait stalled the full ~300ms timeout on EVERY empty slot
            // (300ms x 6 receiver slots). Wake the matching waiter immediately
            // with the raw error reply so SendAndWait fast-fails in ~2ms.
            if (len >= 6 && (featureIdx == 0x8F || featureIdx == 0xFF))
            {
                if (WakeWaiterForError(h, devIdx, buf, len)) return;
                List<HidHandle> errSiblings;
                lock (_lock) { errSiblings = new List<HidHandle>(_handles); }
                for (int ei = 0; ei < errSiblings.Count; ei++)
                {
                    HidHandle eh = errSiblings[ei];
                    if (object.ReferenceEquals(eh, h)) continue;
                    if (WakeWaiterForError(eh, devIdx, buf, len)) return;
                }
                return;
            }

            // HID++ 1.0 receiver register replies (10 FF 80|81|82|83 <regAddr> <p0> <p1> <p2>).
            // Note that regAddr (buf[3]) can legitimately be 0x00 (e.g. REG 0x00 ENABLE_REPORTS),
            // so match these BEFORE the fnByte != 0x00 check below.
            if (reportId == LogitechHidpp.ReportShort && devIdx == LogitechHidpp.DeviceIndexBle
                && (featureIdx == 0x80 || featureIdx == 0x81 || featureIdx == 0x82 || featureIdx == 0x83))
            {
                if (TryMatchResponse(h, devIdx, featureIdx, fnByte, buf, len)) return;
                List<HidHandle> regSiblings;
                lock (_lock) { regSiblings = new List<HidHandle>(_handles); }
                for (int ri = 0; ri < regSiblings.Count; ri++)
                {
                    HidHandle rh = regSiblings[ri];
                    if (object.ReferenceEquals(rh, h)) continue;
                    if (TryMatchResponse(rh, devIdx, featureIdx, fnByte, buf, len)) return;
                }
                return;
            }

            // Logitech DJ_PAIRING / Device Connection notification (0x10 <devIdx> 41 <proto> <flags> ...).
            // Unifying/Bolt mice reset volatile RAM 0x1B04 divert flags when waking from sleep or
            // switching Easy-Switch channels. In HID++ 1.0 DJ_PAIRING, buf[3] is the protocol byte
            // (> 0) and buf[4] bit 6 (0x40) == 0 means link established (connected), while bit 6 == 1
            // means link lost (disconnected / asleep / switched channel).
            if (reportId == LogitechHidpp.ReportShort && featureIdx == 0x41 && len >= 5 && fnByte > 0x00)
            {
                bool matchedWaiter = TryMatchResponse(h, devIdx, featureIdx, fnByte, buf, len);
                if (!matchedWaiter)
                {
                    List<HidHandle> pairSiblings;
                    lock (_lock) { pairSiblings = new List<HidHandle>(_handles); }
                    for (int pi = 0; pi < pairSiblings.Count; pi++)
                    {
                        HidHandle ph = pairSiblings[pi];
                        if (object.ReferenceEquals(ph, h)) continue;
                        if (TryMatchResponse(ph, devIdx, featureIdx, fnByte, buf, len))
                        {
                            matchedWaiter = true;
                            break;
                        }
                    }
                }
                if (!matchedWaiter)
                {
                    byte flags = (byte)(buf[4] & 0xF0);
                    bool linkEstablished = (flags & 0x40) == 0;
                    byte capturedDevIdx = devIdx;
                    ushort capturedPid = h.ProductId;
                    if (linkEstablished)
                    {
                        Log("DJ_PAIRING connect event on PID 0x" + capturedPid.ToString("X4") + " devIdx " + capturedDevIdx.ToString() + " -> scheduling instant in-place re-divert");
                        if (InputDebugStream.Enabled)
                        {
                            InputDebugStream.Record(InputDebugStream.SourceHidppTransport, InputDebugStream.KindCidWake,
                                0, capturedPid, capturedDevIdx, 0, 0.0, 0.0, 0, 0, InputDebugStream.FlagDiverted, "0x41 connect");
                        }
                        Interlocked.Exchange(ref _consecGenericActivityMisses, 0);
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            try
                            {
                                if (_disposed) return;
                                bool ok = RunInPlaceReprobeAsync("0x41 connect", capturedDevIdx, true);
                                if (!ok && !_disposed)
                                {
                                    // Mouse radio can emit 0x41 a few ms before HID++ 2.0 responds; retry once cleanly.
                                    Thread.Sleep(120);
                                    if (!_disposed) RunInPlaceReprobeAsync("0x41 connect", capturedDevIdx, true);
                                }
                            }
                            catch (Exception ex)
                            {
                                Log("0x41 in-place re-divert failed: " + ex.Message);
                            }
                        });
                    }
                    else
                    {
                        Log("DJ_PAIRING disconnect event on PID 0x" + capturedPid.ToString("X4") + " devIdx " + capturedDevIdx.ToString() + " -> marking slot asleep (keeping receiver open)");
                        if (InputDebugStream.Enabled)
                        {
                            InputDebugStream.Record(InputDebugStream.SourceHidppTransport, InputDebugStream.KindCidSleep,
                                0, capturedPid, capturedDevIdx, 0, 0.0, 0.0, 0, 0, 0, "0x41 disconnect");
                        }
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            try
                            {
                                if (!_disposed) MarkSlotAsleep(capturedPid, capturedDevIdx);
                            }
                            catch (Exception ex)
                            {
                                Log("0x41 disconnect handling failed: " + ex.Message);
                            }
                        });
                    }
                }
                return;
            }

            // Command response: function byte non-zero (any real request uses swId nibble 0x0E).
            // A Logitech receiver can deliver the reply to a request on a SIBLING collection
            // (e.g. the 7-byte short collection answers a request we sent on the 20-byte long
            // one), so match the waiter across every open handle of this runtime, not just `h`.
            if (fnByte != 0x00)
            {
                if (TryMatchResponse(h, devIdx, featureIdx, fnByte, buf, len)) return;
                List<HidHandle> siblings;
                lock (_lock) { siblings = new List<HidHandle>(_handles); }
                for (int si = 0; si < siblings.Count; si++)
                {
                    HidHandle sh = siblings[si];
                    if (object.ReferenceEquals(sh, h)) continue;
                    if (TryMatchResponse(sh, devIdx, featureIdx, fnByte, buf, len)) return;
                }
                return;
            }

            // Function 0 on a known diverted feature index: divertedButtonsEvent.
            // The slot was registered on whichever handle probed it; the live event may
            // arrive on a sibling collection, so search all handles for a matching slot.
            SlotState slot = FindSlot(h, devIdx, featureIdx);
            if (slot == null) return;
            ParseDivertedButtons(h, slot, buf);
        }

        // Wake any in-flight waiter on handle `t` for `devIdx` with a HID++ error
        // reply. Error reports (0x8F / 0xFF) do not reliably echo the request's
        // swId nibble, so match on devIdx alone and hand the raw error bytes to
        // the waiter. SendAndWait inspects resp[2] (0x8F/0xFF) and returns null,
        // so a diverted-feature lookup on an empty slot fast-fails instead of
        // waiting out the full timeout.
        private bool WakeWaiterForError(HidHandle t, byte devIdx, byte[] buf, int len)
        {
            lock (t.WaiterLock)
            {
                PendingWaiter w = t.Waiter;
                if (w != null && w.DevIdx == devIdx)
                {
                    Array.Copy(buf, w.Response, (len < 20) ? len : 20);
                    t.Waiter = null;
                    w.Signal.Set();
                    return true;
                }
            }
            return false;
        }

        // Try to satisfy an in-flight waiter on handle `t` with this response. Returns true
        // when matched and signalled.
        private bool TryMatchResponse(HidHandle t, byte devIdx, byte featureIdx, byte fnByte, byte[] buf, int len)
        {
            lock (t.WaiterLock)
            {
                PendingWaiter w = t.Waiter;
                if (w != null && w.DevIdx == devIdx &&
                    (w.FeatureIdx == 0xFF || w.FeatureIdx == featureIdx) &&
                    (w.MatchExactFnByte ? (fnByte == w.SwId) : ((fnByte & 0x0F) == w.SwId)))
                {
                    Array.Copy(buf, w.Response, (len < 20) ? len : 20);
                    t.Waiter = null;
                    w.Signal.Set();
                    return true;
                }
            }
            return false;
        }

        // Find a registered slot for (devIdx, featureIdx) across all open handles.
        private SlotState FindSlot(HidHandle h, byte devIdx, byte featureIdx)
        {
            SlotState slot;
            lock (h.WaiterLock)
            {
                if (h.Slots.TryGetValue(devIdx, out slot) && slot.FeatureIndex == featureIdx) return slot;
            }
            List<HidHandle> siblings;
            lock (_lock) { siblings = new List<HidHandle>(_handles); }
            for (int si = 0; si < siblings.Count; si++)
            {
                HidHandle sh = siblings[si];
                if (object.ReferenceEquals(sh, h)) continue;
                lock (sh.WaiterLock)
                {
                    if (sh.Slots.TryGetValue(devIdx, out slot) && slot.FeatureIndex == featureIdx) return slot;
                }
            }
            return null;
        }

        private void ParseDivertedButtons(HidHandle h, SlotState slot, byte[] buf)
        {
            List<ushort> current = new List<ushort>();
            int[] offs = new int[] { 4, 6, 8, 10 };
            for (int i = 0; i < offs.Length; i++)
            {
                int o = offs[i];
                if (o + 1 >= buf.Length) break;
                ushort cid = (ushort)(((ushort)buf[o] << 8) | buf[o + 1]);
                if (cid == 0x0000) break;
                current.Add(cid);
            }

            List<ushort> pressedNow = new List<ushort>();
            List<ushort> releasedNow = new List<ushort>();

            lock (slot.PressedLock)
            {
                // Newly pressed.
                for (int i = 0; i < current.Count; i++)
                {
                    ushort cid = current[i];
                    if (!slot.PressedCids.Contains(cid))
                    {
                        slot.PressedCids.Add(cid);
                        pressedNow.Add(cid);
                    }
                }
                // Released.
                for (int i = slot.PressedCids.Count - 1; i >= 0; i--)
                {
                    ushort cid = slot.PressedCids[i];
                    if (!current.Contains(cid))
                    {
                        slot.PressedCids.RemoveAt(i);
                        releasedNow.Add(cid);
                    }
                }
            }

            for (int i = 0; i < pressedNow.Count; i++) FireButton(pressedNow[i], true);
            for (int i = 0; i < releasedNow.Count; i++) FireButton(releasedNow[i], false);
        }

        private void FireButton(ushort cid, bool isDown)
        {
            int buttonId = LogitechHidpp.GetButtonIdForCid(cid);
            string name = LogitechHidpp.GetCidFriendlyName(cid, buttonId);
            Action<int, ushort, string, bool> cb = CidButtonStateChanged;
            if (cb != null)
            {
                try { cb(buttonId, cid, name, isDown); }
                catch (Exception e) { Log("CidButtonStateChanged handler threw: " + e.Message); }
            }
        }

        // MARK: - Request/response

        // Send a 7-byte HID++ 1.0 short report to a receiver short collection (out=7, in=7)
        // and wait for the exact matching register reply.
        private byte[] SendShortAndWait(HidHandle h, byte[] pkt, byte devIdx, byte subId, byte regAddr)
        {
            return SendAndWaitCore(h, pkt, devIdx, subId, regAddr, true);
        }

        // Returns a 20-byte response, or null on timeout / HID++ error (slot empty / unsupported).
        private byte[] SendAndWait(HidHandle h, byte[] pkt, byte devIdx, byte featureIdx)
        {
            byte swId = (byte)(pkt[3] & 0x0F);
            return SendAndWaitCore(h, pkt, devIdx, featureIdx, swId, false);
        }

        private byte[] SendAndWaitCore(HidHandle h, byte[] pkt, byte devIdx, byte featureIdx, byte matchByte, bool matchExactFnByte)
        {
            _lastSendTransportFailed = false;
            PendingWaiter waiter = new PendingWaiter();
            waiter.DevIdx = devIdx;
            waiter.FeatureIdx = featureIdx;
            waiter.SwId = matchByte;
            waiter.MatchExactFnByte = matchExactFnByte;
            waiter.Response = new byte[20];
            waiter.Signal = new ManualResetEvent(false);

            try
            {
                lock (h.WaiterLock)
                {
                    h.Waiter = waiter;
                }
                bool verbose = _probingVerbose;

                // Match the handle's exact output report length (7 for HID++ 1.0 short,
                // 20 for HID++ 2.0 long).
                uint outLen = matchExactFnByte
                    ? ((h.OutputLength >= 7) ? (uint)h.OutputLength : 7u)
                    : ((h.OutputLength >= 20) ? (uint)h.OutputLength : 20u);
                int copy = (pkt.Length < (int)outLen) ? pkt.Length : (int)outLen;

                // Send as a SET_REPORT control transfer (HidD_SetOutputReport), mirroring
                // macOS IOHIDDeviceSetReport. Logitech receivers only reply to register
                // writes delivered this way; WriteFile (interrupt-OUT) transmits but the
                // receiver stays silent, so every response times out. The buffer is
                // unmanaged (unmovable) for the duration of the synchronous call.
                IntPtr outBuf = Marshal.AllocHGlobal((int)outLen);
                try
                {
                    for (int i = 0; i < (int)outLen; i++) Marshal.WriteByte(outBuf, i, 0);
                    Marshal.Copy(pkt, 0, outBuf, copy);
                    if (verbose) Log("TX PID 0x" + h.ProductId.ToString("X4") + " out=" + outLen.ToString() + ": " + HexDump(outBuf, (int)outLen));
                    bool ok = HidD_SetOutputReport(h.Handle, outBuf, outLen);
                    if (!ok)
                    {
                        _lastSendTransportFailed = true;
                        int err = Marshal.GetLastWin32Error();
                        if (verbose) Log("HidD_SetOutputReport error on PID 0x" + h.ProductId.ToString("X4") + " devIdx " + devIdx.ToString() + ": Win32=" + err.ToString() + " pkt=" + HexDump(outBuf, (int)outLen));
                        return null;
                    }
                }
                catch (Exception e)
                {
                    _lastSendTransportFailed = true;
                    Log("HidD_SetOutputReport failed: " + e.Message);
                    return null;
                }
                finally
                {
                    Marshal.FreeHGlobal(outBuf);
                }

                // Wait up to ~300ms for the reader thread to match the response.
                bool signalled = waiter.Signal.WaitOne(300);
                if (!signalled)
                {
                    if (verbose) Log("SendAndWait timeout on PID 0x" + h.ProductId.ToString("X4") + " devIdx " + devIdx.ToString() + " fn=0x" + pkt[3].ToString("X2"));
                    return null;
                }

                byte[] resp = waiter.Response;
                // HID++ error responses: 0xFF (2.0 error feature) or 0x8F (1.0 error).
                // The error code sits at byte 5 in both shapes; record it for the
                // scan summary (0x09 == ERR_RESOURCE_ERROR from an empty/virtual/asleep slot).
                if (resp[2] == 0xFF || resp[2] == 0x8F)
                {
                    _scanLastErrCode = resp[5];
                    return null;
                }
                return resp;
            }
            finally
            {
                // Always detach waiter under h.WaiterLock BEFORE closing waiter.Signal so
                // reader threads can never race on a disposed ManualResetEvent and zero
                // event handles leak on HidD_SetOutputReport error or exception.
                ClearWaiter(h, waiter);
                waiter.Signal.Close();
            }
        }

        private void ClearWaiter(HidHandle h, PendingWaiter waiter)
        {
            lock (h.WaiterLock)
            {
                if (object.ReferenceEquals(h.Waiter, waiter)) h.Waiter = null;
            }
        }

        // MARK: - Activate a single device index

        private List<DiscoveredCidButton> ActivateSlot(HidHandle h, byte devIdx)
        {
            _scanProbedSlots++;
            // 1. Feature lookup for 0x1B04. _scanLastErrCode is cleared so we can
            // tell whether THIS slot's failure was a HID++ error reply (e.g. 0x09)
            // rather than a timeout (which leaves it at 0).
            _scanLastErrCode = 0;
            byte[] gf = LogitechHidpp.BuildGetFeaturePacket(devIdx, LogitechHidpp.FeatureReprogV4);
            byte[] gfResp = SendAndWait(h, gf, devIdx, 0x00);
            if (gfResp == null || gfResp[4] == 0)
            {
                if (_scanLastErrCode != 0)
                {
                    _scanErrorSlots++;
                    if (_scanLastErrCode == ErrResourceError) _scanResourceErrSlots++;
                }
                return null;
            }
            byte featureIdx = gfResp[4];

            // 2. GetCount.
            byte[] gc = LogitechHidpp.BuildGetCountPacket(devIdx, featureIdx);
            byte[] gcResp = SendAndWait(h, gc, devIdx, featureIdx);
            if (gcResp == null) return null;
            int count = gcResp[4];
            if (count <= 0 || count > 64) return null;

            // Register slot state so the reader starts parsing diverted events for this feature index.
            SlotState slot = new SlotState();
            slot.DeviceIndex = devIdx;
            slot.FeatureIndex = featureIdx;
            lock (h.WaiterLock)
            {
                h.Slots[devIdx] = slot;
            }

            // 3. GetCidInfo: collect divertable, non-native CIDs.
            List<DiscoveredCidButton> found = new List<DiscoveredCidButton>();
            for (int i = 0; i < count; i++)
            {
                byte[] ci = LogitechHidpp.BuildGetCidInfoPacket(devIdx, featureIdx, (byte)i);
                byte[] ciResp = SendAndWait(h, ci, devIdx, featureIdx);
                if (ciResp == null) continue;
                ushort cid = (ushort)(((ushort)ciResp[4] << 8) | ciResp[5]);
                ushort tid = (ushort)(((ushort)ciResp[6] << 8) | ciResp[7]);
                byte flags = ciResp[8];
                bool divertable = (flags & (1 << 4)) != 0;
                if (!divertable) continue;
                if (LogitechHidpp.IsNativeTid(tid)) continue;

                DiscoveredCidButton b = new DiscoveredCidButton();
                b.Cid = cid;
                b.Tid = tid;
                b.Flags = flags;
                b.DeviceIndex = devIdx;
                b.ProductId = h.ProductId;
                b.ButtonId = LogitechHidpp.GetButtonIdForCid(cid);
                b.DisplayName = LogitechHidpp.GetCidFriendlyName(cid, b.ButtonId);
                found.Add(b);
            }

            if (found.Count == 0)
            {
                lock (h.WaiterLock) { h.Slots.Remove(devIdx); }
                return null;
            }

            // 4. SetCidReporting: divert each.
            slot.DivertedCids.Clear();
            slot.Buttons.Clear();
            int diverted = 0;
            for (int i = 0; i < found.Count; i++)
            {
                ushort cid = found[i].Cid;
                byte[] sr = LogitechHidpp.BuildSetCidReportingPacket(devIdx, featureIdx, cid, LogitechHidpp.DivertFlags);
                byte[] srResp = SendAndWait(h, sr, devIdx, featureIdx);
                if (srResp != null)
                {
                    slot.DivertedCids.Add(cid);
                    slot.Buttons.Add(found[i]);
                    diverted++;
                }
            }

            if (diverted == 0)
            {
                lock (h.WaiterLock) { h.Slots.Remove(devIdx); }
                return null;
            }

            slot.IsSleeping = false;
            slot.ConsecutiveKeepAliveFails = 0;
            Log("Diverted " + diverted.ToString() + " CID(s) on PID 0x" + h.ProductId.ToString("X4") + " devIdx " + devIdx.ToString());
            return slot.Buttons;
        }

        // MARK: - Keep-alive / power

        private void KeepAliveTick(object state)
        {
            if (Interlocked.CompareExchange(ref _rescanInProgress, 1, 0) != 0) return;
            try
            {
                List<HidHandle> snapshot;
                lock (_lock)
                {
                    if (_disposed) return;
                    snapshot = new List<HidHandle>(_handles);
                }

                if (snapshot.Count == 0)
                {
                    // Exponential backoff when no Logitech HID++ collections exist
                    // (60s -> 120s -> 240s -> 300s max). WM_DEVICECHANGE still wakes
                    // NotifyDeviceArrival() immediately on USB/BT plug-in.
                    bool due;
                    lock (_lock)
                    {
                        _emptyTicksElapsed++;
                        due = (_emptyTicksElapsed >= _emptyBackoffTicks);
                        if (due)
                        {
                            _emptyTicksElapsed = 0;
                            _emptyBackoffTicks = Math.Min(60, _emptyBackoffTicks * 2); // cap at 300s (5 min)
                        }
                    }
                    if (due) RescanCore(false, true);
                    return;
                }

                // Count active (non-sleeping) diverted slots across open handles BEFORE keep-alive.
                int activeSlotCount = 0;
                for (int i = 0; i < snapshot.Count; i++)
                {
                    lock (snapshot[i].WaiterLock)
                    {
                        foreach (SlotState st in snapshot[i].Slots.Values)
                        {
                            if (!st.IsSleeping) activeSlotCount++;
                        }
                    }
                }

                if (activeSlotCount == 0)
                {
                    // Handles are ALREADY open and listening for 0x41 DEVICE_CONNECTION,
                    // instant wake-on-activity, and WM_DEVICECHANGE. NEVER tear down handles.
                    // Cap idle fallback timer at 30s (6 ticks) when a paired/known mouse is asleep,
                    // or 300s (60 ticks) on an empty receiver.
                    int maxBackoff = (_receiverPairedCount > 0 || _everDivertedAny || _hasSleepingSlot) ? 6 : 60;
                    bool due;
                    lock (_lock)
                    {
                        if (_emptyBackoffTicks > maxBackoff) _emptyBackoffTicks = maxBackoff;
                        _emptyTicksElapsed++;
                        due = (_emptyTicksElapsed >= _emptyBackoffTicks);
                        if (due)
                        {
                            _emptyTicksElapsed = 0;
                            _emptyBackoffTicks = Math.Min(maxBackoff, _emptyBackoffTicks * 2);
                        }
                    }
                    if (due)
                    {
                        ReprobeOpenHandlesInPlace(snapshot, "idle-keepalive", 0, false);
                    }
                    return;
                }

                // When healthy with active diverted slots, re-divert every 5th tick (5 * 5s = 25s).
                int tickCount;
                lock (_lock)
                {
                    _keepAliveTickCount++;
                    tickCount = _keepAliveTickCount;
                    if (tickCount < 5) return;
                    _keepAliveTickCount = 0;
                }

                int totalSlots = 0;
                int failedSlots = 0;
                bool needFullRescan = false;
                bool anyWentAsleep = false;
                List<ushort> releasedCids = new List<ushort>();

                // Re-divert known active CIDs to stay ahead of firmware resets.
                for (int i = 0; i < snapshot.Count; i++)
                {
                    HidHandle h = snapshot[i];
                    List<SlotState> slots;
                    lock (h.WaiterLock) { slots = new List<SlotState>(h.Slots.Values); }
                    for (int j = 0; j < slots.Count; j++)
                    {
                        SlotState slot = slots[j];
                        if (slot.IsSleeping) continue;
                        totalSlots++;
                        List<ushort> cids = new List<ushort>(slot.DivertedCids);
                        bool slotFailed = false;
                        bool slotTransportFail = false;
                        byte slotLastErr = 0;
                        for (int k = 0; k < cids.Count; k++)
                        {
                            _scanLastErrCode = 0;
                            byte[] sr = LogitechHidpp.BuildSetCidReportingPacket(slot.DeviceIndex, slot.FeatureIndex, cids[k], LogitechHidpp.DivertFlags);
                            byte[] resp = SendAndWait(h, sr, slot.DeviceIndex, slot.FeatureIndex);
                            if (resp == null)
                            {
                                slotFailed = true;
                                if (_lastSendTransportFailed) slotTransportFail = true;
                                if (_scanLastErrCode != 0) slotLastErr = _scanLastErrCode;
                            }
                        }
                        if (slotFailed)
                        {
                            failedSlots++;
                            slot.ConsecutiveKeepAliveFails++;
                            // Require 2 consecutive missed keep-alives (50s) before acting —
                            // NEVER tear down a single-mouse setup on the first missed tick.
                            if (slot.ConsecutiveKeepAliveFails >= 2)
                            {
                                if (slotTransportFail)
                                {
                                    needFullRescan = true;
                                }
                                else
                                {
                                    // Wireless sleep / Easy-Switch away (e.g. 0x09 ERR_RESOURCE_ERROR):
                                    // mark slot asleep cleanly and keep receiver handles open for instant auto-wake!
                                    slot.IsSleeping = true;
                                    anyWentAsleep = true;
                                    lock (slot.PressedLock)
                                    {
                                        for (int p = 0; p < slot.PressedCids.Count; p++)
                                        {
                                            releasedCids.Add(slot.PressedCids[p]);
                                        }
                                        slot.PressedCids.Clear();
                                    }
                                    Log("KeepAliveTick: PID 0x" + h.ProductId.ToString("X4") + " devIdx " + slot.DeviceIndex.ToString()
                                        + " asleep (err=0x" + slotLastErr.ToString("X2") + ", consec=" + slot.ConsecutiveKeepAliveFails.ToString()
                                        + ") -> keeping receiver open for instant auto-wake");
                                    if (InputDebugStream.Enabled)
                                    {
                                        InputDebugStream.Record(InputDebugStream.SourceHidppTransport, InputDebugStream.KindCidSleep,
                                            0, h.ProductId, slot.DeviceIndex, slotLastErr, 0.0, 0.0, 0, 0, 0, "keepalive-sleep");
                                    }
                                }
                            }
                        }
                        else
                        {
                            slot.ConsecutiveKeepAliveFails = 0;
                        }
                    }
                }

                for (int r = 0; r < releasedCids.Count; r++)
                {
                    FireButton(releasedCids[r], false);
                }

                if (totalSlots == 0)
                {
                    return;
                }

                if (failedSlots > 0)
                {
                    _consecutiveKeepAliveFails++;
                }
                else
                {
                    _consecutiveKeepAliveFails = 0;
                }

                if (needFullRescan)
                {
                    Log("KeepAliveTick: transport error on " + failedSlots.ToString() + "/" + totalSlots.ToString() + " slot(s) (consec=" + _consecutiveKeepAliveFails.ToString() + ") -> triggering Rescan");
                    RescanCore(false, false);
                }
                else if (anyWentAsleep)
                {
                    PublishActiveButtonsAfterTransition(snapshot, true);
                }
            }
            catch (Exception e)
            {
                Log("KeepAliveTick error: " + e.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _rescanInProgress, 0);
            }
        }

        private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            {
                int gen;
                lock (_lock)
                {
                    if (_disposed) return;
                    _wakeGeneration++;
                    gen = _wakeGeneration;
                }
                Log("PowerModeChanged: Resume -> starting staggered retry ladder (2s, 5s, 10s)");
                Thread t = new Thread(new ParameterizedThreadStart(ResumeRescan));
                t.IsBackground = true;
                t.Name = "hidpp-resume";
                t.Start(gen);
            }
        }

        private void ResumeRescan(object state)
        {
            int myGen = (int)state;
            int[] targetDelaysMs = new int[] { 2000, 5000, 10000 };
            int elapsedMs = 0;
            for (int i = 0; i < targetDelaysMs.Length; i++)
            {
                int waitMs = targetDelaysMs[i] - elapsedMs;
                elapsedMs = targetDelaysMs[i];
                if (waitMs > 0)
                {
                    try
                    {
                        if (_disposeEvent.WaitOne(waitMs)) return;
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                }
                lock (_lock)
                {
                    if (_disposed || _wakeGeneration != myGen) return;
                }
                try
                {
                    Log("ResumeRescan attempt " + (i + 1).ToString() + "/" + targetDelaysMs.Length.ToString() + " (t=" + (targetDelaysMs[i] / 1000).ToString() + "s)");
                    DiscoveredCidButton[] res = RescanInternal(false, false);
                    if (res != null && res.Length > 0)
                    {
                        Log("ResumeRescan succeeded: " + res.Length.ToString() + " diverted CID(s).");
                        return;
                    }
                }
                catch (Exception e)
                {
                    Log("ResumeRescan attempt " + (i + 1).ToString() + " failed: " + e.Message);
                }
            }
        }

        // Mark a single slot asleep cleanly (e.g. on 0x41 disconnect) without tearing down handles.
        private void MarkSlotAsleep(ushort productId, byte devIdx)
        {
            List<HidHandle> snapshot;
            lock (_lock)
            {
                if (_disposed) return;
                snapshot = new List<HidHandle>(_handles);
            }
            List<ushort> releasedCids = new List<ushort>();
            bool changed = false;
            for (int i = 0; i < snapshot.Count; i++)
            {
                HidHandle h = snapshot[i];
                if (h.ProductId != productId) continue;
                SlotState slot;
                lock (h.WaiterLock)
                {
                    if (!h.Slots.TryGetValue(devIdx, out slot)) continue;
                    if (!slot.IsSleeping)
                    {
                        slot.IsSleeping = true;
                        changed = true;
                    }
                }
                lock (slot.PressedLock)
                {
                    for (int p = 0; p < slot.PressedCids.Count; p++)
                    {
                        releasedCids.Add(slot.PressedCids[p]);
                    }
                    slot.PressedCids.Clear();
                }
            }
            for (int r = 0; r < releasedCids.Count; r++)
            {
                FireButton(releasedCids[r], false);
            }
            if (changed)
            {
                PublishActiveButtonsAfterTransition(snapshot, true);
            }
            else
            {
                RefreshWakeFlags();
            }
        }

        // Rebuild _discovered from all non-sleeping slots across open handles and notify UI on transition.
        private void PublishActiveButtonsAfterTransition(List<HidHandle> snapshot, bool notifyUi)
        {
            List<DiscoveredCidButton> active = new List<DiscoveredCidButton>();
            for (int i = 0; i < snapshot.Count; i++)
            {
                HidHandle h = snapshot[i];
                lock (h.WaiterLock)
                {
                    foreach (SlotState st in h.Slots.Values)
                    {
                        if (!st.IsSleeping && st.Buttons != null)
                        {
                            active.AddRange(st.Buttons);
                        }
                    }
                }
            }
            DiscoveredCidButton[] arr = active.ToArray();
            lock (_lock)
            {
                _discovered.Clear();
                _discovered.AddRange(active);
                if (active.Count == 0 && (_receiverPairedCount > 0 || _everDivertedAny))
                {
                    _emptyBackoffTicks = 6;
                    _emptyTicksElapsed = 0;
                }
            }
            RefreshWakeFlags();
            LastScanSummary = BuildScanSummary(arr.Length);
            Log("ScanSummary: " + LastScanSummary);
            if (notifyUi)
            {
                Action<DiscoveredCidButton[]> dc = DevicesChanged;
                if (dc != null)
                {
                    try { dc(arr); }
                    catch (Exception e) { Log("DevicesChanged handler threw: " + e.Message); }
                }
            }
        }

        // Serialized ThreadPool entry point for instant in-place wake (0x41, mouse activity, config save, manual re-probe).
        private bool RunInPlaceReprobeAsync(string reason, byte targetDevIdx, bool alwaysNotifyOnManual)
        {
            if (Interlocked.CompareExchange(ref _rescanInProgress, 1, 0) != 0) return false;
            try
            {
                List<HidHandle> snapshot;
                lock (_lock)
                {
                    if (_disposed) return false;
                    snapshot = new List<HidHandle>(_handles);
                }
                if (snapshot.Count == 0) return false;
                return ReprobeOpenHandlesInPlace(snapshot, reason, targetDevIdx, alwaysNotifyOnManual);
            }
            finally
            {
                Interlocked.Exchange(ref _rescanInProgress, 0);
            }
        }

        // Quietly re-probe already-open long collections in-place without tearing down
        // handles or spawning reader threads. Only updates state/logs/callbacks when
        // devices wake/appear (or manual re-probe) or when all handles fail transport I/O.
        private bool ReprobeOpenHandlesInPlace(List<HidHandle> snapshot, string reason, byte targetDevIdx, bool alwaysNotify)
        {
            long startQpc = Stopwatch.GetTimestamp();
            int prevActiveCount = _activeDivertedCount;
            int longHandlesProbed = 0;
            int transportFailures = 0;
            int probesSent = 0;
            int newlyActivatedCount = 0;
            ushort wokePid = 0;
            byte wokeDevIdx = targetDevIdx;

            for (int i = 0; i < snapshot.Count; i++)
            {
                HidHandle h = snapshot[i];
                if (!h.SupportsLong || h.Stop) continue;
                longHandlesProbed++;
                if (wokePid == 0) wokePid = h.ProductId;

                byte[] slotsToProbe;
                if (targetDevIdx > 0)
                {
                    slotsToProbe = new byte[] { targetDevIdx };
                }
                else
                {
                    slotsToProbe = SlotsForHandle(h);
                }

                for (int j = 0; j < slotsToProbe.Length; j++)
                {
                    byte devIdx = slotsToProbe[j];
                    // Skip already-active non-sleeping slots unless this slot was explicitly targeted.
                    if (targetDevIdx == 0)
                    {
                        bool alreadyActive = false;
                        lock (h.WaiterLock)
                        {
                            SlotState existing;
                            if (h.Slots.TryGetValue(devIdx, out existing) && !existing.IsSleeping)
                            {
                                alreadyActive = true;
                            }
                        }
                        if (alreadyActive) continue;
                    }

                    probesSent++;
                    List<DiscoveredCidButton> found = ActivateSlot(h, devIdx);
                    if (_lastSendTransportFailed) transportFailures++;
                    if (found != null && found.Count > 0)
                    {
                        newlyActivatedCount += found.Count;
                        wokePid = h.ProductId;
                        wokeDevIdx = devIdx;
                    }
                }
            }

            double elapsedMs = ((double)(Stopwatch.GetTimestamp() - startQpc) * 1000.0) / (double)Stopwatch.Frequency;

            if (newlyActivatedCount > 0)
            {
                // Collect ALL active non-sleeping slots across open handles.
                List<DiscoveredCidButton> all = new List<DiscoveredCidButton>();
                for (int i = 0; i < snapshot.Count; i++)
                {
                    HidHandle h = snapshot[i];
                    lock (h.WaiterLock)
                    {
                        foreach (SlotState st in h.Slots.Values)
                        {
                            if (!st.IsSleeping && st.Buttons != null)
                            {
                                all.AddRange(st.Buttons);
                            }
                        }
                    }
                }
                DiscoveredCidButton[] arr = all.ToArray();
                lock (_lock)
                {
                    _discovered.Clear();
                    _discovered.AddRange(all);
                    _everDivertedAny = true;
                    _keepAliveTickCount = 0;
                    _consecutiveKeepAliveFails = 0;
                    _emptyBackoffTicks = 12;
                    _emptyTicksElapsed = 0;
                }
                RefreshWakeFlags();
                LastScanSummary = BuildScanSummary(arr.Length);
                Log("ScanSummary: " + LastScanSummary);
                Log("In-place auto-wake (" + reason + ") diverted " + arr.Length.ToString() + " CID(s) in " + elapsedMs.ToString("F1") + " ms.");
                if (InputDebugStream.Enabled)
                {
                    InputDebugStream.Record(InputDebugStream.SourceHidppTransport, InputDebugStream.KindCidWake,
                        0, wokePid, wokeDevIdx, arr.Length, elapsedMs, 0.0, 0, 0, InputDebugStream.FlagDiverted, reason);
                }
                Action<DiscoveredCidButton[]> dc = DevicesChanged;
                if (dc != null)
                {
                    try { dc(arr); }
                    catch (Exception e) { Log("DevicesChanged handler threw: " + e.Message); }
                }
                return true;
            }
            else if (longHandlesProbed > 0 && probesSent > 0 && transportFailures == probesSent)
            {
                // Underlying USB/BT receiver handle appears disconnected; clean up dead handles.
                CloseAllHandles();
                lock (_lock) { _discovered.Clear(); }
                _activeDivertedCount = 0;
                LastScanSummary = BuildScanSummary(0);
                return false;
            }
            else if (alwaysNotify)
            {
                RefreshWakeFlags();
                LastScanSummary = BuildScanSummary(_activeDivertedCount);
                if (InputDebugStream.Enabled)
                {
                    InputDebugStream.Record(InputDebugStream.SourceHidppTransport, InputDebugStream.KindCidWake,
                        0, wokePid, targetDevIdx, _activeDivertedCount, elapsedMs, 0.0, 0, 0, 0, reason);
                }
                if (_activeDivertedCount != prevActiveCount || string.Equals(reason, "manual-reprobe", StringComparison.Ordinal))
                {
                    DiscoveredCidButton[] cur = GetDiscoveredButtons();
                    Action<DiscoveredCidButton[]> dc = DevicesChanged;
                    if (dc != null)
                    {
                        try { dc(cur); }
                        catch (Exception e) { Log("DevicesChanged handler threw: " + e.Message); }
                    }
                }
            }
            return false;
        }

        // MARK: - Cleanup

        private void CloseAllHandles()
        {
            List<HidHandle> toClose;
            lock (_lock)
            {
                toClose = new List<HidHandle>(_handles);
                _handles.Clear();
            }
            _hasOpenHandles = false;
            _needsActivityWake = false;
            _hasSleepingSlot = false;
            List<ushort> releasedCids = new List<ushort>();
            for (int i = 0; i < toClose.Count; i++)
            {
                HidHandle h = toClose[i];
                h.Stop = true;
                if (h.Handle != IntPtr.Zero && h.Handle != InvalidHandle)
                {
                    try { CancelIoEx(h.Handle, IntPtr.Zero); } catch { }
                }
                if (h.Reader != null)
                {
                    try { h.Reader.Join(1500); } catch { }
                }
                // Release any still-held diverted CID buttons so closing handles never
                // strands a chord/button down.
                lock (h.WaiterLock)
                {
                    foreach (SlotState slot in h.Slots.Values)
                    {
                        lock (slot.PressedLock)
                        {
                            for (int p = 0; p < slot.PressedCids.Count; p++)
                            {
                                releasedCids.Add(slot.PressedCids[p]);
                            }
                            slot.PressedCids.Clear();
                        }
                    }
                    h.Slots.Clear();
                }
                if (h.Handle != IntPtr.Zero && h.Handle != InvalidHandle)
                {
                    try { CloseHandle(h.Handle); } catch { }
                    h.Handle = InvalidHandle;
                }
            }
            for (int i = 0; i < releasedCids.Count; i++)
            {
                FireButton(releasedCids[i], false);
            }
        }
    }
}
