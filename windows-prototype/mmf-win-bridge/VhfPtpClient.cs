using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MmfWinBridge
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MmfPtpContact
    {
        public byte Flags;     // bit 0: Confidence, bit 1: TipSwitch
        public byte ContactId; // 0..4
        public ushort X;       // 0..32000 (2000 mm @ 16 counts/mm, signed-16-bit safe)
        public ushort Y;       // 0..32000 (2000 mm @ 16 counts/mm, signed-16-bit safe)
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MmfPtpInputReport
    {
        public byte ReportId;
        public MmfPtpContact C0;
        public MmfPtpContact C1;
        public MmfPtpContact C2;
        public MmfPtpContact C3;
        public MmfPtpContact C4;
        public ushort ScanTime;
        public byte ContactCount;
        public byte Buttons;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MmfPtpDriverState
    {
        public byte InputMode;
        public byte SelectiveReporting;
        public uint SubmittedReports;
        public uint FailedReports;
    }

    /// <summary>
    /// User-mode client for the MmfVhfPtp KMDF+VHF Precision Touchpad driver (\\.\MmfVhfPtp).
    /// Matches windows-prototype/vhf-ptp/Ioctl.h byte-for-byte.
    /// </summary>
    public sealed class VhfPtpClient : IPtpTransport
    {
        public string BackendName { get { return "MmfVhfPtp"; } }

        public const string DevicePath = @"\\.\MmfVhfPtp";
        // Symmetric signed-16-bit-safe physical touchpad dimensions (matches vhf-ptp/HidDescriptor.h):
        //   X: 0..32000 logical across 2000 mm (16 counts/mm = 406.4 DPI, 0.16 logical/himetric)
        //   Y: 0..32000 logical across 2000 mm (16 counts/mm = 406.4 DPI, 0.16 logical/himetric)
        public const ushort MaxX = 32000;
        public const ushort MaxY = 32000;
        public const int CenterX = 16000;
        public const int CenterY = 16000;
        public const int PhysMaxX = 200000;
        public const int PhysMaxY = 200000;
        public const double LogicalXPerHimetric = 0.16;
        public const double LogicalYPerHimetric = 0.16;
        public const byte ReportIdInput = 0x01;
        public const byte FlagConfidence = 0x01;
        public const byte FlagTipSwitch = 0x02;

        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_DEVICE_MMF_PTP = 0x8042;
        private const uint METHOD_BUFFERED = 0;
        private const uint FILE_READ_ACCESS = 1;
        private const uint FILE_WRITE_ACCESS = 2;

        private static readonly uint IOCTL_SUBMIT_REPORT = CtlCode(FILE_DEVICE_MMF_PTP, 0x800, METHOD_BUFFERED, FILE_WRITE_ACCESS);
        private static readonly uint IOCTL_GET_STATE = CtlCode(FILE_DEVICE_MMF_PTP, 0x801, METHOD_BUFFERED, FILE_READ_ACCESS);

        private static uint CtlCode(uint deviceType, uint function, uint method, uint access)
        {
            return (deviceType << 16) | (access << 14) | (function << 2) | method;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            ref MmfPtpInputReport lpInBuffer,
            int nInBufferSize,
            IntPtr lpOutBuffer,
            int nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            int nInBufferSize,
            out MmfPtpDriverState lpOutBuffer,
            int nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        private SafeFileHandle _handle;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        // Serializes low-level ScanTime + DeviceIoControl operations on the shared handle.
        private readonly object _ioLock = new object();
        // Exclusive gesture-level arbitrator shared by PtpScrollSession and PtpGestureSession
        // so 2-finger pan and 4-finger/pinch gestures never interleave frames or reset each
        // other's ScanTime mid-stroke (P0-2).
        private readonly object _sessionLock = new object();

        public object SessionLock { get { return _sessionLock; } }

        // Scan Time must be the delta (in 100us units) from the FIRST frame of a
        // gesture "after a period of inactivity" (per the Windows PTP spec). We
        // snapshot the clock at the start of each gesture and report ticks
        // relative to that, so the host sees a clean base time of ~0 and small
        // monotonic deltas (~80 ticks for an 8ms frame). Reporting absolute
        // since-open time instead can look like one giant jump after inactivity,
        // which the pan/scroll recognizer rejects (zoom is more tolerant).
        private long _gestureBaseTicks;

        // When >= 0, SubmitFrame uses this fixed ScanTime (100us units) instead
        // of the wall clock. A streaming pan sets a steady +80 (=8ms @ 120Hz)
        // increment per frame so DirectManipulation sees a PERFECTLY UNIFORM
        // frame cadence and produces smooth velocity/inertia. Reading the wall
        // clock here instead makes ScanTime deltas jitter with OS scheduling,
        // which DManip turns into jittery scroll/overscroll.
        private long _fixedScanTime = -1;

        public void BeginGesture()
        {
            lock (_ioLock)
            {
                _gestureBaseTicks = _clock.ElapsedTicks;
                _fixedScanTime = -1;
            }
        }

        // Begin a gesture whose ScanTime advances by a fixed step per frame.
        public void BeginGestureFixed()
        {
            lock (_ioLock)
            {
                _gestureBaseTicks = _clock.ElapsedTicks;
                _fixedScanTime = 0;
            }
        }

        // Advance the fixed ScanTime by one frame (100us units). Call once per
        // streamed frame before SubmitFrame.
        public void AdvanceScanTime(long units100us)
        {
            lock (_ioLock)
            {
                if (_fixedScanTime >= 0) _fixedScanTime += units100us;
            }
        }

        // Advance ScanTime by the ACTUAL measured frame interval (100us units).
        // The QPC-paced pump measures real dt each frame and advances ScanTime by
        // exactly that, so the host sees Dpos/DScanTime equal to the true finger
        // velocity even when a frame lands late under VM scheduling jitter. This
        // keeps velocity honest (vs a constant increment that would understate a
        // late frame's velocity).
        public void AdvanceScanTimeExact(long units100us)
        {
            lock (_ioLock)
            {
                if (_fixedScanTime < 0) _fixedScanTime = 0;
                // Clamp to at least 1 tick so DScanTime is never 0: a zero ScanTime
                // delta makes DirectManipulation compute Dpos/0 and either divide by
                // zero or ignore the release velocity entirely. Negative deltas are
                // never valid, so floor the increment at 1 (= 100 us).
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

        public bool IsConnected
        {
            get
            {
                SafeFileHandle h = _handle;
                return h != null && !h.IsInvalid && !h.IsClosed;
            }
        }

        public bool TryOpen(out int lastError)
        {
            lock (_ioLock)
            {
                _handle = CreateFile(DevicePath, GENERIC_READ | GENERIC_WRITE, 0, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                lastError = IsConnected ? 0 : Marshal.GetLastWin32Error();
                return IsConnected;
            }
        }

        public bool TryGetState(out MmfPtpDriverState state, out int lastError)
        {
            lock (_ioLock)
            {
                state = new MmfPtpDriverState();
                if (!IsConnected)
                {
                    lastError = 6; // ERROR_INVALID_HANDLE
                    return false;
                }
                uint returned;
                bool ok = DeviceIoControl(_handle, IOCTL_GET_STATE, IntPtr.Zero, 0, out state, Marshal.SizeOf(typeof(MmfPtpDriverState)), out returned, IntPtr.Zero);
                lastError = ok ? 0 : Marshal.GetLastWin32Error();
                return ok;
            }
        }

        public bool SubmitFrame(MmfPtpContact[] contacts, int count, byte buttons, out int lastError)
        {
            lock (_ioLock)
            {
                if (!IsConnected)
                {
                    lastError = 6;
                    return false;
                }

                MmfPtpInputReport report = new MmfPtpInputReport();
                report.ReportId = ReportIdInput;
                if (count > 0 && contacts != null && contacts.Length > 0) report.C0 = contacts[0];
                if (count > 1 && contacts != null && contacts.Length > 1) report.C1 = contacts[1];
                if (count > 2 && contacts != null && contacts.Length > 2) report.C2 = contacts[2];
                if (count > 3 && contacts != null && contacts.Length > 3) report.C3 = contacts[3];
                if (count > 4 && contacts != null && contacts.Length > 4) report.C4 = contacts[4];
                report.ScanTime = GestureScanTimeLocked();
                report.ContactCount = (byte)Math.Min(Math.Max(count, 0), 5);
                report.Buttons = buttons;

                uint returned;
                bool ok = DeviceIoControl(_handle, IOCTL_SUBMIT_REPORT, ref report, Marshal.SizeOf(typeof(MmfPtpInputReport)), IntPtr.Zero, 0, out returned, IntPtr.Zero);
                lastError = ok ? 0 : Marshal.GetLastWin32Error();
                return ok;
            }
        }

        public static ushort ToHidX(double xHimetric)
        {
            if (double.IsNaN(xHimetric)) return (ushort)CenterX;
            if (xHimetric <= 0.0) return 0;
            double scaled = xHimetric * LogicalXPerHimetric;
            if (scaled >= (double)MaxX) return MaxX;
            int lx = (int)Math.Round(scaled);
            if (lx < 0) return 0;
            if (lx > (int)MaxX) return MaxX;
            return (ushort)lx;
        }

        public static int ToHidY(double yHimetric)
        {
            if (double.IsNaN(yHimetric)) return CenterY;
            if (yHimetric <= 0.0) return 0;
            double scaled = yHimetric * LogicalYPerHimetric;
            if (scaled >= (double)MaxY) return (int)MaxY;
            int ly = (int)Math.Round(scaled);
            if (ly < 0) return 0;
            if (ly > (int)MaxY) return (int)MaxY;
            return ly;
        }

        public static MmfPtpContact MakeContact(byte id, bool tipDown, int x, int y)
        {
            MmfPtpContact c = new MmfPtpContact();
            c.Flags = (byte)(FlagConfidence | (tipDown ? FlagTipSwitch : 0));
            c.ContactId = id;
            c.X = (ushort)Math.Max(0, Math.Min((int)MaxX, x));
            c.Y = (ushort)Math.Max(0, Math.Min((int)MaxY, y));
            return c;
        }

        // Safe HID PTP inertia-arrest catch-tap shared by HID-report backends
        // (MmfVhfPtp and usbip-win2). Transitions Confidence 1->0 before lift to
        // cancel tap / two-finger right-click recognition per Windows PTP spec.
        internal static bool SendHidInertiaCatchTap(IPtpTransport ptp)
        {
            if (ptp == null || !ptp.IsConnected) return false;
            lock (ptp.SessionLock)
            {
                if (!ptp.IsConnected) return false;
                int err;
                int x0 = CenterX - 600;
                int x1 = CenterX + 600;
                int y = CenterY;

                MmfPtpContact[] contacts = new MmfPtpContact[2];
                contacts[0] = MakeContact(0, true, x0, y);
                contacts[1] = MakeContact(1, true, x1, y);

                ptp.BeginGestureFixed();

                // 3 stationary frames (Tip=1, Confidence=1) halt OS DirectManipulation inertia.
                for (int i = 0; i < 3; i++)
                {
                    if (i > 0)
                    {
                        Thread.Sleep(8);
                        ptp.AdvanceScanTimeExact(83);
                    }
                    if (!ptp.SubmitFrame(contacts, 2, 0, out err)) return false;
                }

                // 1 palm-cancel frame (Tip=1, Confidence=0) cancels tap / right-click.
                Thread.Sleep(8);
                ptp.AdvanceScanTimeExact(83);
                contacts[0].Flags = FlagTipSwitch;
                contacts[1].Flags = FlagTipSwitch;
                if (!ptp.SubmitFrame(contacts, 2, 0, out err)) return false;

                // 1 lift frame (Tip=0, Confidence=0).
                Thread.Sleep(8);
                ptp.AdvanceScanTimeExact(83);
                contacts[0].Flags = 0;
                contacts[1].Flags = 0;
                if (!ptp.SubmitFrame(contacts, 2, 0, out err)) return false;

                // 1 trailing empty frame (count=0, buttons=0).
                Thread.Sleep(8);
                ptp.AdvanceScanTimeExact(83);
                return ptp.SubmitFrame(contacts, 0, 0, out err);
            }
        }

        public bool StopInertia()
        {
            return SendHidInertiaCatchTap(this);
        }

        // Two-finger vertical pan. Windows' PTP pan recognizer needs: both
        // contacts present and stationary for a few frames (touchdown baseline),
        // THEN sustained parallel motion with a constant inter-finger distance,
        // THEN a clean tip-up. Fingers are spaced ~20mm apart on X (2000 himetric
        // -> 320 HID counts @ 16 counts/mm, well above the 10mm min-separation
        // aliasing threshold) and both move together on Y so the recognizer
        // classifies pan (not zoom).
        public bool DoTwoFingerScroll(int steps, int dyPerStep, int delayMs)
        {
            return PtpTransportHelper.DoTwoFingerScroll(this, steps, dyPerStep, delayMs);
        }

        // Two-finger horizontal pan -> WM_MOUSEHWHEEL.
        public bool DoTwoFingerHScroll(int steps, int dxPerStep, int delayMs)
        {
            return PtpTransportHelper.DoTwoFingerHScroll(this, steps, dxPerStep, delayMs);
        }

        // Parameterized pan so a sweep can vary the geometry/timing that the
        // Windows PTP pan recognizer is sensitive to.
        //   sep        : inter-finger separation on the axis perpendicular to motion (logical units)
        //   baseline   : number of stationary touchdown frames before motion
        //   endFrame   : whether to emit a trailing empty (ContactCount=0) frame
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

        public void Dispose()
        {
            lock (_ioLock)
            {
                if (_handle != null && !_handle.IsClosed)
                {
                    _handle.Dispose();
                    _handle = null;
                }
            }
        }
    }
}
