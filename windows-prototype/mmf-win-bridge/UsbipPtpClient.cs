using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace MmfWinBridge
{
    /// <summary>
    /// Pure C# 5.0 local USB/IP HID Precision Touchpad server attached directly
    /// to usbip2_ude.sys via UsbipVhciClient (zero usbip.exe shelling).
    /// Embeds the exact 616-byte HID report descriptor from vhf-ptp/HidDescriptor.h
    /// and the exact 256-byte MS THQA cert blob from vhf-ptp/Driver.c.
    /// </summary>
    public sealed class UsbipPtpClient : IPtpTransport
    {
        public string BackendName { get { return "usbip-win2"; } }

        public const string ExportedBusId = "1-1";
        private const string ExportedPath = "/sys/devices/pci0000:00/mmf-ptp";
        private const ushort UsbipVersion = 0x0111;
        private const ushort OpReqImport = 0x8003;
        private const ushort OpRepImport = 0x0003;
        private const ushort OpReqDevList = 0x8005;
        private const ushort OpRepDevList = 0x0005;

        private const uint StOk = 0;
        private const uint StNa = 1;
        private const uint StNoDev = 4;

        private const uint CmdSubmit = 1;
        private const uint CmdUnlink = 2;
        private const uint RetSubmit = 3;
        private const uint RetUnlink = 4;

        private const int ErrPipe = -32;
        private const int ErrConnReset = -104;

        private const ushort VendorId = 0x1209;
        private const ushort ProductId = 0x4D4D;
        private const ushort BcdDevice = 0x0100;
        private const uint UsbSpeedFull = 2;

        private const int InputReportSize = 35;
        private const int MaxQueuedFrames = 64;
        private const int MaxHardQueuedFrames = 256;
        private const int AttachReadyTimeoutMs = 4000;

        // Exact 616-byte g_MmfPtpHidReportDescriptor from windows-prototype/vhf-ptp/HidDescriptor.h
        public static readonly byte[] ReportDescriptor = new byte[]
        {
            0x05, 0x0D, 0x09, 0x05, 0xA1, 0x01, 0x85, 0x01, 0x05, 0x0D, 0x09, 0x22, 0xA1, 0x02, 0x09, 0x47,
            0x09, 0x42, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x02, 0x81, 0x02, 0x95, 0x06, 0x81, 0x03,
            0x09, 0x51, 0x15, 0x00, 0x25, 0x0F, 0x75, 0x08, 0x95, 0x01, 0x81, 0x02, 0x05, 0x01, 0x09, 0x30,
            0x15, 0x00, 0x26, 0x00, 0x7D, 0x35, 0x00, 0x46, 0x20, 0x4E, 0x55, 0x0E, 0x65, 0x11, 0x75, 0x10,
            0x95, 0x01, 0x81, 0x02, 0x09, 0x31, 0x15, 0x00, 0x26, 0x00, 0x7D, 0x35, 0x00, 0x46, 0x20, 0x4E,
            0x55, 0x0E, 0x65, 0x11, 0x75, 0x10, 0x95, 0x01, 0x81, 0x02, 0x35, 0x00, 0x45, 0x00, 0x55, 0x00,
            0x65, 0x00, 0xC0, 0x05, 0x0D, 0x09, 0x22, 0xA1, 0x02, 0x09, 0x47, 0x09, 0x42, 0x15, 0x00, 0x25,
            0x01, 0x75, 0x01, 0x95, 0x02, 0x81, 0x02, 0x95, 0x06, 0x81, 0x03, 0x09, 0x51, 0x15, 0x00, 0x25,
            0x0F, 0x75, 0x08, 0x95, 0x01, 0x81, 0x02, 0x05, 0x01, 0x09, 0x30, 0x15, 0x00, 0x26, 0x00, 0x7D,
            0x35, 0x00, 0x46, 0x20, 0x4E, 0x55, 0x0E, 0x65, 0x11, 0x75, 0x10, 0x95, 0x01, 0x81, 0x02, 0x09,
            0x31, 0x15, 0x00, 0x26, 0x00, 0x7D, 0x35, 0x00, 0x46, 0x20, 0x4E, 0x55, 0x0E, 0x65, 0x11, 0x75,
            0x10, 0x95, 0x01, 0x81, 0x02, 0x35, 0x00, 0x45, 0x00, 0x55, 0x00, 0x65, 0x00, 0xC0, 0x05, 0x0D,
            0x09, 0x22, 0xA1, 0x02, 0x09, 0x47, 0x09, 0x42, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x02,
            0x81, 0x02, 0x95, 0x06, 0x81, 0x03, 0x09, 0x51, 0x15, 0x00, 0x25, 0x0F, 0x75, 0x08, 0x95, 0x01,
            0x81, 0x02, 0x05, 0x01, 0x09, 0x30, 0x15, 0x00, 0x26, 0x00, 0x7D, 0x35, 0x00, 0x46, 0x20, 0x4E,
            0x55, 0x0E, 0x65, 0x11, 0x75, 0x10, 0x95, 0x01, 0x81, 0x02, 0x09, 0x31, 0x15, 0x00, 0x26, 0x00,
            0x7D, 0x35, 0x00, 0x46, 0x20, 0x4E, 0x55, 0x0E, 0x65, 0x11, 0x75, 0x10, 0x95, 0x01, 0x81, 0x02,
            0x35, 0x00, 0x45, 0x00, 0x55, 0x00, 0x65, 0x00, 0xC0, 0x05, 0x0D, 0x09, 0x22, 0xA1, 0x02, 0x09,
            0x47, 0x09, 0x42, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x02, 0x81, 0x02, 0x95, 0x06, 0x81,
            0x03, 0x09, 0x51, 0x15, 0x00, 0x25, 0x0F, 0x75, 0x08, 0x95, 0x01, 0x81, 0x02, 0x05, 0x01, 0x09,
            0x30, 0x15, 0x00, 0x26, 0x00, 0x7D, 0x35, 0x00, 0x46, 0x20, 0x4E, 0x55, 0x0E, 0x65, 0x11, 0x75,
            0x10, 0x95, 0x01, 0x81, 0x02, 0x09, 0x31, 0x15, 0x00, 0x26, 0x00, 0x7D, 0x35, 0x00, 0x46, 0x20,
            0x4E, 0x55, 0x0E, 0x65, 0x11, 0x75, 0x10, 0x95, 0x01, 0x81, 0x02, 0x35, 0x00, 0x45, 0x00, 0x55,
            0x00, 0x65, 0x00, 0xC0, 0x05, 0x0D, 0x09, 0x22, 0xA1, 0x02, 0x09, 0x47, 0x09, 0x42, 0x15, 0x00,
            0x25, 0x01, 0x75, 0x01, 0x95, 0x02, 0x81, 0x02, 0x95, 0x06, 0x81, 0x03, 0x09, 0x51, 0x15, 0x00,
            0x25, 0x0F, 0x75, 0x08, 0x95, 0x01, 0x81, 0x02, 0x05, 0x01, 0x09, 0x30, 0x15, 0x00, 0x26, 0x00,
            0x7D, 0x35, 0x00, 0x46, 0x20, 0x4E, 0x55, 0x0E, 0x65, 0x11, 0x75, 0x10, 0x95, 0x01, 0x81, 0x02,
            0x09, 0x31, 0x15, 0x00, 0x26, 0x00, 0x7D, 0x35, 0x00, 0x46, 0x20, 0x4E, 0x55, 0x0E, 0x65, 0x11,
            0x75, 0x10, 0x95, 0x01, 0x81, 0x02, 0x35, 0x00, 0x45, 0x00, 0x55, 0x00, 0x65, 0x00, 0xC0, 0x05,
            0x0D, 0x09, 0x56, 0x55, 0x0C, 0x66, 0x01, 0x10, 0x15, 0x00, 0x27, 0xFF, 0xFF, 0x00, 0x00, 0x35,
            0x00, 0x47, 0xFF, 0xFF, 0x00, 0x00, 0x75, 0x10, 0x95, 0x01, 0x81, 0x02, 0x55, 0x00, 0x65, 0x00,
            0x35, 0x00, 0x45, 0x00, 0x09, 0x54, 0x15, 0x00, 0x25, 0x05, 0x75, 0x08, 0x95, 0x01, 0x81, 0x02,
            0x05, 0x09, 0x09, 0x01, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x01, 0x81, 0x02, 0x95, 0x07,
            0x81, 0x03, 0x85, 0x02, 0x05, 0x0D, 0x09, 0x55, 0x15, 0x00, 0x25, 0x05, 0x75, 0x04, 0x95, 0x01,
            0xB1, 0x02, 0x09, 0x59, 0x15, 0x00, 0x25, 0x01, 0x75, 0x04, 0x95, 0x01, 0xB1, 0x02, 0x85, 0x03,
            0x05, 0x0D, 0x09, 0x52, 0x15, 0x00, 0x25, 0x03, 0x75, 0x08, 0x95, 0x01, 0xB1, 0x02, 0x85, 0x04,
            0x05, 0x0D, 0x09, 0x57, 0x09, 0x58, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x02, 0xB1, 0x02,
            0x95, 0x06, 0xB1, 0x03, 0x85, 0x05, 0x06, 0x00, 0xFF, 0x09, 0xC5, 0x15, 0x00, 0x26, 0xFF, 0x00,
            0x75, 0x08, 0x96, 0x00, 0x01, 0xB1, 0x02, 0xC0
        };

        // Exact 256-byte g_MmfPtpCertBlob from windows-prototype/vhf-ptp/Driver.c
        public static readonly byte[] CertBlob = new byte[]
        {
            0xFC, 0x28, 0xFE, 0x84, 0x40, 0xCB, 0x9A, 0x87, 0x0D, 0xBE, 0x57, 0x3C, 0xB6, 0x70, 0x09, 0x88,
            0x07, 0x97, 0x2D, 0x2B, 0xE3, 0x38, 0x34, 0xB6, 0x6C, 0xED, 0xB0, 0xF7, 0xE5, 0x9C, 0xF6, 0xC2,
            0x2E, 0x84, 0x1B, 0xE8, 0xB4, 0x51, 0x78, 0x43, 0x1F, 0x28, 0x4B, 0x7C, 0x2D, 0x53, 0xAF, 0xFC,
            0x47, 0x70, 0x1B, 0x59, 0x6F, 0x74, 0x43, 0xC4, 0xF3, 0x47, 0x18, 0x53, 0x1A, 0xA2, 0xA1, 0x71,
            0xC7, 0x95, 0x0E, 0x31, 0x55, 0x21, 0xD3, 0xB5, 0x1E, 0xE9, 0x0C, 0xBA, 0xEC, 0xB8, 0x89, 0x19,
            0x3E, 0xB3, 0xAF, 0x75, 0x81, 0x9D, 0x53, 0xB9, 0x41, 0x57, 0xF4, 0x6D, 0x39, 0x25, 0x29, 0x7C,
            0x87, 0xD9, 0xB4, 0x98, 0x45, 0x7D, 0xA7, 0x26, 0x9C, 0x65, 0x3B, 0x85, 0x68, 0x89, 0xD7, 0x3B,
            0xBD, 0xFF, 0x14, 0x67, 0xF2, 0x2B, 0xF0, 0x2A, 0x41, 0x54, 0xF0, 0xFD, 0x2C, 0x66, 0x7C, 0xF8,
            0xC0, 0x8F, 0x33, 0x13, 0x03, 0xF1, 0xD3, 0xC1, 0x0B, 0x89, 0xD9, 0x1B, 0x62, 0xCD, 0x51, 0xB7,
            0x80, 0xB8, 0xAF, 0x3A, 0x10, 0xC1, 0x8A, 0x5B, 0xE8, 0x8A, 0x56, 0xF0, 0x8C, 0xAA, 0xFA, 0x35,
            0xE9, 0x42, 0xC4, 0xD8, 0x55, 0xC3, 0x38, 0xCC, 0x2B, 0x53, 0x5C, 0x69, 0x52, 0xD5, 0xC8, 0x73,
            0x02, 0x38, 0x7C, 0x73, 0xB6, 0x41, 0xE7, 0xFF, 0x05, 0xD8, 0x2B, 0x79, 0x9A, 0xE2, 0x34, 0x60,
            0x8F, 0xA3, 0x32, 0x1F, 0x09, 0x78, 0x62, 0xBC, 0x80, 0xE3, 0x0F, 0xBD, 0x65, 0x20, 0x08, 0x13,
            0xC1, 0xE2, 0xEE, 0x53, 0x2D, 0x86, 0x7E, 0xA7, 0x5A, 0xC5, 0xD3, 0x7D, 0x98, 0xBE, 0x31, 0x48,
            0x1F, 0xFB, 0xDA, 0xAF, 0xA2, 0xA8, 0x6A, 0x89, 0xD6, 0xBF, 0xF2, 0xD3, 0x32, 0x2A, 0x9A, 0xE4,
            0xCF, 0x17, 0xB7, 0xB8, 0xF4, 0xE1, 0x33, 0x08, 0x24, 0x8B, 0xC4, 0x43, 0xA5, 0xE5, 0x24, 0xC2
        };

        // 18-byte USB 2.0 Device Descriptor
        private static readonly byte[] DeviceDescriptor = new byte[]
        {
            18, 0x01,             // bLength=18, bDescriptorType=DEVICE
            0x00, 0x02,           // bcdUSB=2.00
            0x00, 0x00, 0x00,     // Class/SubClass/Protocol on interface
            64,                   // bMaxPacketSize0=64
            0x09, 0x12,           // idVendor=0x1209
            0x4D, 0x4D,           // idProduct=0x4D4D
            0x00, 0x01,           // bcdDevice=0x0100
            1, 2, 3,              // iManufacturer, iProduct, iSerialNumber
            1                     // bNumConfigurations=1
        };

        // 34-byte Config (9) + Interface (9) + HID (9) + Endpoint (7) Descriptor
        private static readonly byte[] ConfigDescriptor = new byte[]
        {
            // Configuration Descriptor
            9, 0x02, 34, 0x00, 1, 1, 0, 0xA0, 50,
            // Interface Descriptor (HID)
            9, 0x04, 0, 0, 1, 0x03, 0x00, 0x00, 0,
            // HID Descriptor (wDescriptorLength = 0x0268 = 616)
            9, 0x21, 0x11, 0x01, 0x00, 1, 0x22, 0x68, 0x02,
            // Endpoint Descriptor (EP 0x81 Interrupt IN, 64B, bInterval=1ms)
            7, 0x05, 0x81, 0x03, 64, 0x00, 1
        };

        private static readonly byte[] HidDescriptor = new byte[]
        {
            9, 0x21, 0x11, 0x01, 0x00, 1, 0x22, 0x68, 0x02
        };

        private static readonly byte[] LangIdDescriptor = new byte[] { 4, 0x03, 0x09, 0x04 };
        private static readonly byte[] StringMfg = BuildStringDescriptor("Mac Mouse Fix");
        private static readonly byte[] StringProd = BuildStringDescriptor("MMF Virtual Precision Touchpad");
        private static readonly byte[] StringSerial = BuildStringDescriptor("MMFPTP0001");

        private static byte[] BuildStringDescriptor(string value)
        {
            byte[] utf16 = Encoding.Unicode.GetBytes(value);
            byte[] desc = new byte[2 + utf16.Length];
            desc[0] = (byte)desc.Length;
            desc[1] = 0x03;
            Buffer.BlockCopy(utf16, 0, desc, 2, utf16.Length);
            return desc;
        }

        private sealed class PendingUrb
        {
            public readonly uint SeqNum;
            public readonly int MaxLength;

            public PendingUrb(uint seqNum, int maxLength)
            {
                SeqNum = seqNum;
                MaxLength = maxLength;
            }
        }

        private sealed class QueuedFrame
        {
            public readonly byte[] Data;
            public readonly bool Critical;

            public QueuedFrame(byte[] data, bool critical)
            {
                Data = data;
                Critical = critical;
            }
        }

        // Lock discipline: never hold _ioLock across blocking stream writes (only _sendLock
        // is held during Write). Never acquire _ioLock while holding _sendLock.
        private readonly object _sessionLock = new object();
        private readonly object _ioLock = new object();
        private readonly object _sendLock = new object();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly ManualResetEvent _readyEvent = new ManualResetEvent(false);
        private readonly EventHandler _processExitHandler;

        private readonly Queue<PendingUrb> _pendingUrbs = new Queue<PendingUrb>(8);
        private readonly List<QueuedFrame> _frameQueue = new List<QueuedFrame>(MaxQueuedFrames);

        private UsbipVhciClient _vhci;
        private TcpListener _listener;
        private Socket _clientSocket;
        private NetworkStream _stream;
        private Thread _serverThread;
        private int _tcpPort;
        private int _vhciPort;
        private volatile bool _disposed;
        private volatile bool _stopping;
        private bool _connected;
        private bool _ep1Seen;
        private bool _processExitRegistered;

        private byte _configValue;
        private byte _idleRate;
        private byte _inputMode = 0x03;
        private byte _selectiveReporting = 0x03;
        private byte _lastActiveMask;

        private long _gestureBaseTicks;
        private long _fixedScanTime = -1;
        private long _submittedReports;
        private long _failedReports;

        public object SessionLock { get { return _sessionLock; } }

        public int TcpPort { get { return _tcpPort; } }
        public int VhciPort { get { return _vhciPort; } }

        public bool IsConnected
        {
            get
            {
                lock (_ioLock)
                {
                    return _connected && !_disposed && !_stopping && _stream != null;
                }
            }
        }

        public UsbipPtpClient()
        {
            _processExitHandler = new EventHandler(OnProcessExit);
        }

        private void OnProcessExit(object sender, EventArgs e)
        {
            Cleanup(true);
        }

        private static TcpListener StartLoopbackListener(out int port)
        {
            int[] rangesStart = new int[] { 19509, 29509 };
            int[] rangesEnd = new int[] { 19524, 29524 };

            for (int r = 0; r < rangesStart.Length; r++)
            {
                for (int p = rangesStart[r]; p <= rangesEnd[r]; p++)
                {
                    TcpListener l = null;
                    try
                    {
                        l = new TcpListener(IPAddress.Loopback, p);
                        l.Start(4);
                        port = p;
                        return l;
                    }
                    catch (SocketException)
                    {
                        try { if (l != null) l.Stop(); } catch (Exception) { }
                    }
                }
            }

            TcpListener fallback = new TcpListener(IPAddress.Loopback, 0);
            fallback.Start(4);
            port = ((IPEndPoint)fallback.LocalEndpoint).Port;
            return fallback;
        }

        public bool TryOpen(out int lastError)
        {
            lock (_ioLock)
            {
                if (_disposed)
                {
                    lastError = 6; // ERROR_INVALID_HANDLE
                    return false;
                }
                if (_connected && !_stopping)
                {
                    lastError = 0;
                    return true;
                }
                _stopping = false;
                _ep1Seen = false;
                _inputMode = 0x03;
                _selectiveReporting = 0x03;
                _configValue = 0;
                _idleRate = 0;
                _lastActiveMask = 0;
                _pendingUrbs.Clear();
                _frameQueue.Clear();
                _readyEvent.Reset();
            }

            UsbipVhciClient vhci = UsbipVhciClient.TryOpen(out lastError);
            if (vhci == null) return false;

            // Bounded stale-import cleanup: usbip2_ude.sys v0.9.8.1 can block inside
            // plugout_hardware if a prior process was hard-killed while WSK events
            // were active. Never allow startup to wedge indefinitely.
            Exception staleEx = null;
            int cleanupState = 0; // 0 = running, 1 = done, 2 = timed out/abandoned
            Thread cleanupThread = new Thread(delegate()
            {
                try
                {
                    vhci.DetachStaleOnPortRange(19509, 19524);
                    vhci.DetachStaleOnPortRange(29509, 29524);
                }
                catch (Exception ex)
                {
                    staleEx = ex;
                }
                finally
                {
                    if (Interlocked.CompareExchange(ref cleanupState, 1, 0) == 2)
                    {
                        try { vhci.Dispose(); } catch (Exception) { }
                    }
                }
            });
            cleanupThread.IsBackground = true;
            cleanupThread.Name = "MmfUsbipStaleCleanup";
            cleanupThread.Start();
            if (!cleanupThread.Join(2500))
            {
                // Do not call vhci.Dispose() synchronously while cleanupThread may be
                // blocked inside a kernel IOCTL; let cleanupThread dispose it if it unblocks.
                if (Interlocked.CompareExchange(ref cleanupState, 2, 0) == 1)
                {
                    try { vhci.Dispose(); } catch (Exception) { }
                }
                lastError = 1460; // ERROR_TIMEOUT (stale usbip2_ude port wedged)
                return false;
            }
            if (staleEx != null)
            {
                // Non-fatal cleanup error; proceed to bind a fresh port.
            }

            int tcpPort;
            TcpListener listener;
            try
            {
                listener = StartLoopbackListener(out tcpPort);
            }
            catch (SocketException ex)
            {
                lastError = ex.ErrorCode;
                vhci.Dispose();
                return false;
            }
            catch (Exception)
            {
                lastError = -1;
                vhci.Dispose();
                return false;
            }

            lock (_ioLock)
            {
                _vhci = vhci;
                _listener = listener;
                _tcpPort = tcpPort;
                _vhciPort = 0;
                if (!_processExitRegistered)
                {
                    AppDomain.CurrentDomain.ProcessExit += _processExitHandler;
                    _processExitRegistered = true;
                }
            }

            Thread t = new Thread(ServerLoop);
            t.IsBackground = true;
            t.Name = "MmfUsbipPtpServer";
            _serverThread = t;
            t.Start();

            int vhciPort;
            if (!vhci.AttachOnce("127.0.0.1", tcpPort, ExportedBusId, true, out vhciPort, out lastError))
            {
                Cleanup(false);
                return false;
            }

            lock (_ioLock)
            {
                _vhciPort = vhciPort;
            }

            bool ready = _readyEvent.WaitOne(AttachReadyTimeoutMs);
            if (!ready)
            {
                lastError = 1460; // ERROR_TIMEOUT
                Cleanup(false);
                return false;
            }

            lock (_ioLock)
            {
                if (!_connected || _stopping || _disposed)
                {
                    lastError = 1167; // ERROR_DEVICE_NOT_CONNECTED
                    Cleanup(false);
                    return false;
                }
            }

            lastError = 0;
            return true;
        }

        private void ServerLoop()
        {
            while (!_stopping && !_disposed)
            {
                TcpListener listener;
                lock (_ioLock) { listener = _listener; }
                if (listener == null) break;

                Socket sock = null;
                try
                {
                    sock = listener.AcceptSocket();
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (sock == null) continue;
                try
                {
                    sock.NoDelay = true;
                    sock.SendTimeout = 1000;
                    bool enteredUrb = HandleConnection(sock);
                    if (enteredUrb)
                    {
                        break;
                    }
                }
                catch (Exception)
                {
                }
                finally
                {
                    try { sock.Close(); } catch (Exception) { }
                }
            }

            lock (_ioLock)
            {
                _connected = false;
                _stream = null;
                _clientSocket = null;
                _pendingUrbs.Clear();
            }
            SignalReadySafe();
        }

        private void SignalReadySafe()
        {
            try
            {
                _readyEvent.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private bool HandleConnection(Socket sock)
        {
            NetworkStream stream = new NetworkStream(sock, false);
            byte[] header = new byte[8];
            if (!ReadExact(stream, header, 0, 8)) return false;

            ushort version = ReadU16BE(header, 0);
            ushort command = ReadU16BE(header, 2);
            if (version != UsbipVersion) return false;

            if (!UsbipVhciClient.IsPeerSystemProcess(sock))
            {
                if (command == OpReqDevList)
                {
                    SendOpCommon(stream, OpRepDevList, StNa);
                }
                else if (command == OpReqImport)
                {
                    SendOpCommon(stream, OpRepImport, StNa);
                }
                return false;
            }

            if (command == OpReqDevList)
            {
                SendDevListReply(stream);
                return false;
            }

            if (command == OpReqImport)
            {
                byte[] busidBuf = new byte[32];
                if (!ReadExact(stream, busidBuf, 0, 32)) return false;
                string reqBusId = ReadAsciiZ(busidBuf, 0, 32);
                if (!string.Equals(reqBusId, ExportedBusId, StringComparison.Ordinal))
                {
                    SendOpCommon(stream, OpRepImport, StNoDev);
                    UsbipVhciClient v;
                    int port;
                    lock (_ioLock)
                    {
                        v = _vhci;
                        port = _tcpPort;
                    }
                    if (v != null && port > 0)
                    {
                        try { v.StopAttachAttempts("127.0.0.1", port, reqBusId); } catch (Exception) { }
                    }
                    return false;
                }

                SendImportReply(stream);
                lock (_ioLock)
                {
                    if (_stopping || _disposed) return false;
                    _clientSocket = sock;
                    _stream = stream;
                    _connected = true;
                }

                RunUrbLoop(stream);
                return true;
            }

            return false;
        }

        private void RunUrbLoop(NetworkStream stream)
        {
            byte[] hdr = new byte[48];
            while (!_stopping && !_disposed)
            {
                if (!ReadExact(stream, hdr, 0, 48)) break;

                uint command = ReadU32BE(hdr, 0);
                uint seqnum = ReadU32BE(hdr, 4);
                uint direction = ReadU32BE(hdr, 12);
                uint ep = ReadU32BE(hdr, 16);

                if (command == CmdSubmit)
                {
                    int transferLen = ReadI32BE(hdr, 24);
                    if (transferLen < 0) transferLen = 0;

                    byte[] outPayload = null;
                    if (direction == 0 && transferLen > 0)
                    {
                        outPayload = new byte[transferLen];
                        if (!ReadExact(stream, outPayload, 0, transferLen)) break;
                    }

                    if (ep == 0)
                    {
                        byte[] setup = new byte[8];
                        Buffer.BlockCopy(hdr, 40, setup, 0, 8);
                        HandleControlTransfer(stream, seqnum, direction != 0, transferLen, setup, outPayload);
                    }
                    else if (ep == 1 && direction == 1)
                    {
                        HandleInterruptInUrb(stream, seqnum, transferLen);
                    }
                    else
                    {
                        if (!SendRetSubmit(stream, seqnum, ErrPipe, null, 0))
                        {
                            MarkDisconnectedAndCloseSocket();
                        }
                    }
                }
                else if (command == CmdUnlink)
                {
                    uint unlinkSeq = ReadU32BE(hdr, 20);
                    HandleUnlink(stream, seqnum, unlinkSeq);
                }
                else
                {
                    break;
                }
            }
        }

        private void HandleControlTransfer(NetworkStream stream, uint seqnum, bool isIn,
                                           int transferLen, byte[] setup, byte[] outPayload)
        {
            byte bmReqType = setup[0];
            byte bRequest = setup[1];
            ushort wValue = ReadU16LE(setup, 2);
            ushort wLength = ReadU16LE(setup, 6);
            int reqType = bmReqType & 0x60;

            int status = ErrPipe;
            byte[] replyData = null;
            int actualLen = 0;

            if (reqType == 0x00)
            {
                // Standard USB device/interface/endpoint requests
                switch (bRequest)
                {
                    case 0x00: // GET_STATUS
                        replyData = new byte[] { 0x00, 0x00 };
                        status = 0;
                        break;

                    case 0x01: // CLEAR_FEATURE
                    case 0x03: // SET_FEATURE
                    case 0x05: // SET_ADDRESS
                    case 0x0B: // SET_INTERFACE
                        status = 0;
                        break;

                    case 0x06: // GET_DESCRIPTOR
                    {
                        int descType = (wValue >> 8) & 0xFF;
                        int descIndex = wValue & 0xFF;
                        if (descType == 0x01)
                        {
                            replyData = DeviceDescriptor;
                            status = 0;
                        }
                        else if (descType == 0x02)
                        {
                            replyData = ConfigDescriptor;
                            status = 0;
                        }
                        else if (descType == 0x03)
                        {
                            if (descIndex == 0) { replyData = LangIdDescriptor; status = 0; }
                            else if (descIndex == 1) { replyData = StringMfg; status = 0; }
                            else if (descIndex == 2) { replyData = StringProd; status = 0; }
                            else if (descIndex == 3) { replyData = StringSerial; status = 0; }
                        }
                        else if (descType == 0x21)
                        {
                            replyData = HidDescriptor;
                            status = 0;
                        }
                        else if (descType == 0x22)
                        {
                            replyData = ReportDescriptor;
                            status = 0;
                        }
                        break;
                    }

                    case 0x08: // GET_CONFIGURATION
                        lock (_ioLock)
                        {
                            replyData = new byte[] { _configValue };
                        }
                        status = 0;
                        break;

                    case 0x09: // SET_CONFIGURATION
                        lock (_ioLock)
                        {
                            _configValue = (byte)(wValue & 0xFF);
                        }
                        status = 0;
                        break;

                    case 0x0A: // GET_INTERFACE
                        replyData = new byte[] { 0x00 };
                        status = 0;
                        break;
                }
            }
            else if (reqType == 0x20)
            {
                // Class requests (HID + optional hub PORT_RESET)
                if (bmReqType == 0x23 && bRequest == 0x03 && wValue == 4)
                {
                    // PORT_RESET
                    status = 0;
                }
                else
                {
                    switch (bRequest)
                    {
                        case 0x01: // HID GET_REPORT
                        {
                            int reportType = (wValue >> 8) & 0xFF;
                            int reportId = wValue & 0xFF;
                            if (reportType == 0x03) // Feature
                            {
                                if (reportId == 0x02)
                                {
                                    replyData = new byte[] { 0x02, 0x05 };
                                    status = 0;
                                }
                                else if (reportId == 0x03)
                                {
                                    lock (_ioLock) { replyData = new byte[] { 0x03, _inputMode }; }
                                    status = 0;
                                }
                                else if (reportId == 0x04)
                                {
                                    lock (_ioLock) { replyData = new byte[] { 0x04, _selectiveReporting }; }
                                    status = 0;
                                }
                                else if (reportId == 0x05)
                                {
                                    byte[] certReply = new byte[1 + CertBlob.Length];
                                    certReply[0] = 0x05;
                                    Buffer.BlockCopy(CertBlob, 0, certReply, 1, CertBlob.Length);
                                    replyData = certReply;
                                    status = 0;
                                }
                            }
                            else if (reportType == 0x01 && reportId == 0x01) // Input
                            {
                                byte[] empty = new byte[InputReportSize];
                                empty[0] = 0x01;
                                replyData = empty;
                                status = 0;
                            }
                            break;
                        }

                        case 0x02: // HID GET_IDLE
                            lock (_ioLock) { replyData = new byte[] { _idleRate }; }
                            status = 0;
                            break;

                        case 0x03: // HID GET_PROTOCOL
                            replyData = new byte[] { 0x01 };
                            status = 0;
                            break;

                        case 0x09: // HID SET_REPORT
                        {
                            int reportType = (wValue >> 8) & 0xFF;
                            int reportId = wValue & 0xFF;
                            if (reportType == 0x03 && outPayload != null && outPayload.Length > 0)
                            {
                                byte val = (outPayload.Length >= 2) ? outPayload[1] : outPayload[0];
                                if (reportId == 0x03)
                                {
                                    bool signalReady = false;
                                    lock (_ioLock)
                                    {
                                        _inputMode = val;
                                        if (_inputMode == 0x03) signalReady = true;
                                    }
                                    if (signalReady) SignalReadySafe();
                                    status = 0;
                                }
                                else if (reportId == 0x04)
                                {
                                    lock (_ioLock)
                                    {
                                        _selectiveReporting = (byte)(val & 0x03);
                                    }
                                    status = 0;
                                }
                            }
                            break;
                        }

                        case 0x0A: // HID SET_IDLE
                            lock (_ioLock) { _idleRate = (byte)((wValue >> 8) & 0xFF); }
                            status = 0;
                            break;

                        case 0x0B: // HID SET_PROTOCOL
                            status = 0;
                            break;
                    }
                }
            }

            if (status == 0)
            {
                if (isIn && replyData != null)
                {
                    actualLen = Math.Min(replyData.Length, Math.Min((int)wLength, transferLen));
                }
                else if (!isIn && outPayload != null)
                {
                    actualLen = outPayload.Length;
                }
            }

            if (!SendRetSubmit(stream, seqnum, status, isIn ? replyData : null, actualLen))
            {
                MarkDisconnectedAndCloseSocket();
            }
        }

        private void HandleInterruptInUrb(NetworkStream stream, uint seqnum, int transferLen)
        {
            QueuedFrame frameToSend = null;
            bool signalReady = false;
            lock (_ioLock)
            {
                if (!_ep1Seen)
                {
                    _ep1Seen = true;
                    signalReady = true;
                }

                if (_frameQueue.Count > 0)
                {
                    frameToSend = _frameQueue[0];
                    _frameQueue.RemoveAt(0);
                }
                else
                {
                    _pendingUrbs.Enqueue(new PendingUrb(seqnum, transferLen));
                }
            }
            if (signalReady) SignalReadySafe();
            if (frameToSend != null)
            {
                int sendLen = Math.Min(frameToSend.Data.Length, transferLen > 0 ? transferLen : frameToSend.Data.Length);
                bool ok = SendRetSubmit(stream, seqnum, 0, frameToSend.Data, sendLen);
                if (ok)
                {
                    Interlocked.Increment(ref _submittedReports);
                }
                else
                {
                    Interlocked.Increment(ref _failedReports);
                    MarkDisconnectedAndCloseSocket();
                }
            }
        }

        private void HandleUnlink(NetworkStream stream, uint seqnum, uint unlinkSeq)
        {
            bool removed = false;
            lock (_ioLock)
            {
                int count = _pendingUrbs.Count;
                for (int i = 0; i < count; i++)
                {
                    PendingUrb u = _pendingUrbs.Dequeue();
                    if (!removed && u.SeqNum == unlinkSeq)
                    {
                        removed = true;
                    }
                    else
                    {
                        _pendingUrbs.Enqueue(u);
                    }
                }
            }
            if (!SendRetUnlink(stream, seqnum, removed ? ErrConnReset : 0))
            {
                MarkDisconnectedAndCloseSocket();
            }
        }

        private void MarkDisconnectedAndCloseSocket()
        {
            Socket sock;
            lock (_ioLock)
            {
                _connected = false;
                sock = _clientSocket;
                _clientSocket = null;
            }
            if (sock != null)
            {
                try { sock.Close(); } catch (Exception) { }
            }
        }

        private void SendOpCommon(NetworkStream stream, ushort command, uint status)
        {
            byte[] buf = new byte[8];
            WriteU16BE(buf, 0, UsbipVersion);
            WriteU16BE(buf, 2, command);
            WriteU32BE(buf, 4, status);
            WriteLocked(stream, buf, buf.Length);
        }

        private void WriteUsbDevice(byte[] buf, int offset)
        {
            WriteAsciiZ(buf, offset, 256, ExportedPath);
            WriteAsciiZ(buf, offset + 256, 32, ExportedBusId);
            WriteU32BE(buf, offset + 288, 1);          // busnum
            WriteU32BE(buf, offset + 292, 1);          // devnum
            WriteU32BE(buf, offset + 296, UsbSpeedFull);
            WriteU16BE(buf, offset + 300, VendorId);
            WriteU16BE(buf, offset + 302, ProductId);
            WriteU16BE(buf, offset + 304, BcdDevice);
            buf[offset + 306] = 0x00;                  // bDeviceClass
            buf[offset + 307] = 0x00;                  // bDeviceSubClass
            buf[offset + 308] = 0x00;                  // bDeviceProtocol
            buf[offset + 309] = 1;                     // bConfigurationValue
            buf[offset + 310] = 1;                     // bNumConfigurations
            buf[offset + 311] = 1;                     // bNumInterfaces
        }

        private void SendDevListReply(NetworkStream stream)
        {
            byte[] buf = new byte[8 + 4 + 312 + 4];
            WriteU16BE(buf, 0, UsbipVersion);
            WriteU16BE(buf, 2, OpRepDevList);
            WriteU32BE(buf, 4, StOk);
            WriteU32BE(buf, 8, 1);                     // num exported devices
            WriteUsbDevice(buf, 12);
            buf[324] = 0x03;                           // bInterfaceClass = HID
            buf[325] = 0x00;
            buf[326] = 0x00;
            buf[327] = 0x00;
            WriteLocked(stream, buf, buf.Length);
        }

        private void SendImportReply(NetworkStream stream)
        {
            byte[] buf = new byte[8 + 312];
            WriteU16BE(buf, 0, UsbipVersion);
            WriteU16BE(buf, 2, OpRepImport);
            WriteU32BE(buf, 4, StOk);
            WriteUsbDevice(buf, 8);
            WriteLocked(stream, buf, buf.Length);
        }

        private bool SendRetSubmit(NetworkStream stream, uint seqnum, int status, byte[] payload, int actualLen)
        {
            int payloadLen = (payload != null && actualLen > 0) ? Math.Min(actualLen, payload.Length) : 0;
            byte[] pkt = new byte[48 + payloadLen];
            WriteU32BE(pkt, 0, RetSubmit);
            WriteU32BE(pkt, 4, seqnum);
            WriteI32BE(pkt, 20, status);
            WriteI32BE(pkt, 24, actualLen);
            WriteI32BE(pkt, 32, -1); // number_of_packets = -1 (non-isochronous)
            if (payloadLen > 0)
            {
                Buffer.BlockCopy(payload, 0, pkt, 48, payloadLen);
            }
            return WriteLocked(stream, pkt, pkt.Length);
        }

        private bool SendRetUnlink(NetworkStream stream, uint seqnum, int status)
        {
            byte[] pkt = new byte[48];
            WriteU32BE(pkt, 0, RetUnlink);
            WriteU32BE(pkt, 4, seqnum);
            WriteI32BE(pkt, 20, status);
            return WriteLocked(stream, pkt, pkt.Length);
        }

        private bool WriteLocked(NetworkStream stream, byte[] buf, int len)
        {
            lock (_sendLock)
            {
                if (stream == null) return false;
                try
                {
                    stream.Write(buf, 0, len);
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        private static bool ReadExact(NetworkStream stream, byte[] buf, int offset, int count)
        {
            int readTotal = 0;
            while (readTotal < count)
            {
                int n;
                try
                {
                    n = stream.Read(buf, offset + readTotal, count - readTotal);
                }
                catch (Exception)
                {
                    return false;
                }
                if (n <= 0) return false;
                readTotal += n;
            }
            return true;
        }

        private static ushort ReadU16BE(byte[] b, int o)
        {
            return (ushort)((b[o] << 8) | b[o + 1]);
        }

        private static uint ReadU32BE(byte[] b, int o)
        {
            return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];
        }

        private static int ReadI32BE(byte[] b, int o)
        {
            return unchecked((int)ReadU32BE(b, o));
        }

        private static ushort ReadU16LE(byte[] b, int o)
        {
            return (ushort)(b[o] | (b[o + 1] << 8));
        }

        private static void WriteU16BE(byte[] b, int o, ushort v)
        {
            b[o] = (byte)((v >> 8) & 0xFF);
            b[o + 1] = (byte)(v & 0xFF);
        }

        private static void WriteU32BE(byte[] b, int o, uint v)
        {
            b[o] = (byte)((v >> 24) & 0xFF);
            b[o + 1] = (byte)((v >> 16) & 0xFF);
            b[o + 2] = (byte)((v >> 8) & 0xFF);
            b[o + 3] = (byte)(v & 0xFF);
        }

        private static void WriteI32BE(byte[] b, int o, int v)
        {
            WriteU32BE(b, o, unchecked((uint)v));
        }

        private static void WriteU16LE(byte[] b, int o, ushort v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
        }

        private static void WriteAsciiZ(byte[] b, int o, int maxLen, string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            byte[] bytes = Encoding.ASCII.GetBytes(s);
            int n = Math.Min(bytes.Length, maxLen - 1);
            if (n > 0) Buffer.BlockCopy(bytes, 0, b, o, n);
        }

        private static string ReadAsciiZ(byte[] b, int o, int maxLen)
        {
            int n = 0;
            while (n < maxLen && b[o + n] != 0) n++;
            if (n == 0) return string.Empty;
            return Encoding.ASCII.GetString(b, o, n);
        }

        public void BeginGesture()
        {
            lock (_ioLock)
            {
                _gestureBaseTicks = _clock.ElapsedTicks;
                _fixedScanTime = -1;
            }
        }

        public void BeginGestureFixed()
        {
            lock (_ioLock)
            {
                _gestureBaseTicks = _clock.ElapsedTicks;
                _fixedScanTime = 0;
            }
        }

        public void AdvanceScanTime(long units100us)
        {
            lock (_ioLock)
            {
                if (_fixedScanTime >= 0) _fixedScanTime += units100us;
            }
        }

        public void AdvanceScanTimeExact(long units100us)
        {
            lock (_ioLock)
            {
                if (_fixedScanTime < 0) _fixedScanTime = 0;
                if (units100us < 1) units100us = 1;
                _fixedScanTime += units100us;
            }
        }

        private ushort GestureScanTimeLocked()
        {
            long units;
            if (_fixedScanTime >= 0)
            {
                units = _fixedScanTime;
            }
            else
            {
                long deltaTicks = _clock.ElapsedTicks - _gestureBaseTicks;
                units = deltaTicks * 10000L / Stopwatch.Frequency;
            }
            return unchecked((ushort)units);
        }

        public bool TryGetState(out MmfPtpDriverState state, out int lastError)
        {
            lock (_ioLock)
            {
                state = new MmfPtpDriverState();
                if (!_connected || _disposed || _stopping)
                {
                    lastError = 6;
                    return false;
                }
                state.InputMode = _inputMode;
                state.SelectiveReporting = _selectiveReporting;
                state.SubmittedReports = (uint)Interlocked.Read(ref _submittedReports);
                state.FailedReports = (uint)Interlocked.Read(ref _failedReports);
                lastError = 0;
                return true;
            }
        }

        public bool SubmitFrame(MmfPtpContact[] contacts, int count, byte buttons, out int lastError)
        {
            int clampedCount = Math.Min(Math.Max(count, 0), 5);
            if (contacts == null) clampedCount = 0;
            else if (clampedCount > contacts.Length) clampedCount = contacts.Length;

            byte[] report = new byte[InputReportSize];
            report[0] = VhfPtpClient.ReportIdInput;

            byte activeMask = 0;
            bool isCritical = (clampedCount == 0);
            for (int i = 0; i < clampedCount; i++)
            {
                MmfPtpContact c = contacts[i];
                int off = 1 + i * 6;
                report[off] = c.Flags;
                report[off + 1] = c.ContactId;
                WriteU16LE(report, off + 2, c.X);
                WriteU16LE(report, off + 4, c.Y);
                if ((c.Flags & VhfPtpClient.FlagConfidence) == 0)
                {
                    isCritical = true;
                }
                if ((c.Flags & VhfPtpClient.FlagTipSwitch) != 0)
                {
                    if (c.ContactId < 5)
                    {
                        activeMask |= (byte)(1 << c.ContactId);
                    }
                }
                else
                {
                    isCritical = true;
                }
            }

            report[33] = (byte)clampedCount;
            report[34] = buttons;

            PendingUrb urbToComplete = null;
            NetworkStream streamToSend = null;
            lock (_ioLock)
            {
                if (!_connected || _disposed || _stopping || _stream == null)
                {
                    Interlocked.Increment(ref _failedReports);
                    lastError = 6;
                    return false;
                }

                if (activeMask != _lastActiveMask)
                {
                    isCritical = true;
                    _lastActiveMask = activeMask;
                }

                ushort scanTime = GestureScanTimeLocked();
                WriteU16LE(report, 31, scanTime);

                if (_pendingUrbs.Count > 0)
                {
                    urbToComplete = _pendingUrbs.Dequeue();
                    streamToSend = _stream;
                }
                else
                {
                    // No pending EP 0x81 URB: queue with lift/down-safe bounded eviction.
                    if (_frameQueue.Count >= MaxQueuedFrames)
                    {
                        int dropIndex = -1;
                        for (int i = 0; i < _frameQueue.Count; i++)
                        {
                            if (!_frameQueue[i].Critical)
                            {
                                dropIndex = i;
                                break;
                            }
                        }
                        if (dropIndex >= 0)
                        {
                            _frameQueue.RemoveAt(dropIndex);
                        }
                        else if (_frameQueue.Count >= MaxHardQueuedFrames)
                        {
                            _frameQueue.RemoveAt(0);
                        }
                    }
                    _frameQueue.Add(new QueuedFrame(report, isCritical));
                    lastError = 0;
                    return true;
                }
            }

            int sendLen = Math.Min(report.Length, urbToComplete.MaxLength > 0 ? urbToComplete.MaxLength : report.Length);
            bool ok = SendRetSubmit(streamToSend, urbToComplete.SeqNum, 0, report, sendLen);
            if (ok)
            {
                Interlocked.Increment(ref _submittedReports);
                lastError = 0;
                return true;
            }
            Interlocked.Increment(ref _failedReports);
            MarkDisconnectedAndCloseSocket();
            lastError = 10054; // WSAECONNRESET
            return false;
        }

        public bool StopInertia()
        {
            return VhfPtpClient.SendHidInertiaCatchTap(this);
        }

        public bool DoTwoFingerScroll(int steps, int dyPerStep, int delayMs)
        {
            return PtpTransportHelper.DoTwoFingerScroll(this, steps, dyPerStep, delayMs);
        }

        public bool DoTwoFingerHScroll(int steps, int dxPerStep, int delayMs)
        {
            return PtpTransportHelper.DoTwoFingerHScroll(this, steps, dxPerStep, delayMs);
        }

        public bool DoTwoFingerPanEx(int dxPerStep, int dyPerStep, int steps, int delayMs,
                                     int startX, int startY, int sep, int baseline, bool endFrame)
        {
            return PtpTransportHelper.DoTwoFingerPanEx(
                this, dxPerStep, dyPerStep, steps, delayMs, startX, startY, sep, baseline, endFrame);
        }

        public bool DoPinchZoom(int steps, int halfStepPx, int delayMs)
        {
            return PtpTransportHelper.DoPinchZoom(this, steps, halfStepPx, delayMs);
        }

        public bool DoThreeFingerSwipe(int steps, int dxPerStep, int dyPerStep, int delayMs)
        {
            return PtpTransportHelper.DoThreeFingerSwipe(this, steps, dxPerStep, dyPerStep, delayMs);
        }

        private void Cleanup(bool fromProcessExit)
        {
            UsbipVhciClient vhci;
            TcpListener listener;
            Socket sock;
            NetworkStream stream;
            Thread serverThread;
            int vhciPort;
            int tcpPort;
            bool unregisterExit = false;

            lock (_ioLock)
            {
                if (_stopping) return;
                _stopping = true;
                _connected = false;
                vhci = _vhci;
                listener = _listener;
                sock = _clientSocket;
                stream = _stream;
                serverThread = _serverThread;
                vhciPort = _vhciPort;
                tcpPort = _tcpPort;
                _vhci = null;
                _listener = null;
                _clientSocket = null;
                _stream = null;
                _serverThread = null;
                _vhciPort = 0;
                _lastActiveMask = 0;
                _pendingUrbs.Clear();
                _frameQueue.Clear();
                if (_processExitRegistered && !fromProcessExit)
                {
                    _processExitRegistered = false;
                    unregisterExit = true;
                }
            }

            if (unregisterExit)
            {
                try { AppDomain.CurrentDomain.ProcessExit -= _processExitHandler; } catch (Exception) { }
            }

            if (vhci != null)
            {
                try
                {
                    if (tcpPort > 0) vhci.StopAttachAttempts("127.0.0.1", tcpPort, ExportedBusId);
                }
                catch (Exception) { }
                try
                {
                    if (vhciPort > 0)
                    {
                        int derr;
                        vhci.Detach(vhciPort, out derr);
                    }
                }
                catch (Exception) { }
            }

            try { if (stream != null) stream.Dispose(); } catch (Exception) { }
            try { if (sock != null) sock.Close(); } catch (Exception) { }
            try { if (listener != null) listener.Stop(); } catch (Exception) { }
            try { if (vhci != null) vhci.Dispose(); } catch (Exception) { }

            if (!fromProcessExit && serverThread != null && serverThread != Thread.CurrentThread)
            {
                try { serverThread.Join(250); } catch (Exception) { }
            }

            SignalReadySafe();
        }

        public void Dispose()
        {
            _disposed = true;
            Cleanup(false);
            try { _readyEvent.Dispose(); } catch (Exception) { }
        }
    }
}
