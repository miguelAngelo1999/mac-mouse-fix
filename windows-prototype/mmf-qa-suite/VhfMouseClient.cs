// VhfMouseClient.cs -- Pure C# 5.0 client for the MmfVhfMouse KMDF+VHF virtual mouse driver.
// Binary layout matches windows-prototype/vhf-mouse/Ioctl.h byte-for-byte.
// Zero NuGet, zero C# 6+ syntax, /platform:x64.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MmfQaSuite
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MmfMouseInputReport
    {
        public byte ReportId; // 0x01
        public byte Buttons;  // bit0=L, bit1=R, bit2=M, bit3=X1, bit4=X2
        public short RelX;    // -32767..32767
        public short RelY;    // -32767..32767
        public short Wheel;   // vertical wheel (1:1 raw WM_MOUSEWHEEL when ResMultV==1)
        public short HWheel;  // horizontal AC Pan (1:1 raw WM_MOUSEHWHEEL when ResMultH==1)
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MmfMouseDriverState
    {
        public byte ResMultV;
        public byte ResMultH;
        public byte ActiveButtons;
        public byte ResMultRawByte;
        public uint SubmittedReports;
        public uint FailedReports;
        public uint ResetCount;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MmfPtpStateSnapshot
    {
        public byte InputMode;
        public byte SelectiveReporting;
        public uint SubmittedReports;
        public uint FailedReports;
    }

    /// <summary>
    /// Reusable user-mode controller for \\.\MmfVhfMouse.
    /// Produces 100% genuine hardware-grade HID mouse events with LLMHF_INJECTED == 0
    /// and real WM_INPUT (RIM_TYPEMOUSE, hDevice != 0).
    /// Always sends a neutral release report via IOCTL_MMF_MOUSE_RESET in Dispose().
    /// </summary>
    public sealed class VhfMouseClient : IDisposable
    {
        public const string DevicePath = @"\\.\MmfVhfMouse";
        public const string PtpDevicePath = @"\\.\MmfVhfPtp";

        public const byte ReportIdInput = 0x01;

        public const byte BtnNone = 0x00;
        public const byte BtnLeft = 0x01;
        public const byte BtnRight = 0x02;
        public const byte BtnMiddle = 0x04;
        public const byte BtnX1 = 0x08;
        public const byte BtnX2 = 0x10;
        public const byte BtnMask = 0x1F;

        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;

        private const uint FILE_DEVICE_MMF_MOUSE = 0x8043;
        private const uint FILE_DEVICE_MMF_PTP = 0x8042;
        private const uint METHOD_BUFFERED = 0;
        private const uint FILE_READ_ACCESS = 1;
        private const uint FILE_WRITE_ACCESS = 2;

        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;

        private static readonly uint IOCTL_SUBMIT_REPORT = CtlCode(FILE_DEVICE_MMF_MOUSE, 0x800, METHOD_BUFFERED, FILE_WRITE_ACCESS);
        private static readonly uint IOCTL_GET_STATE = CtlCode(FILE_DEVICE_MMF_MOUSE, 0x801, METHOD_BUFFERED, FILE_READ_ACCESS);
        private static readonly uint IOCTL_RESET = CtlCode(FILE_DEVICE_MMF_MOUSE, 0x802, METHOD_BUFFERED, FILE_WRITE_ACCESS);
        private static readonly uint IOCTL_PTP_GET_STATE = CtlCode(FILE_DEVICE_MMF_PTP, 0x801, METHOD_BUFFERED, FILE_READ_ACCESS);

        private static uint CtlCode(uint deviceType, uint function, uint method, uint access)
        {
            return (deviceType << 16) | (access << 14) | (function << 2) | method;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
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
            ref MmfMouseInputReport lpInBuffer,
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
            out MmfMouseDriverState lpOutBuffer,
            int nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            int nInBufferSize,
            out MmfPtpStateSnapshot lpOutBuffer,
            int nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            int nInBufferSize,
            IntPtr lpOutBuffer,
            int nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        private SafeFileHandle _handle;
        private byte _heldButtons;
        private bool _timerPeriodSet;
        private bool _disposed;

        public bool IsConnected
        {
            get { return _handle != null && !_handle.IsInvalid && !_handle.IsClosed; }
        }

        public byte HeldButtons
        {
            get { return _heldButtons; }
        }

        public bool TryOpen(out int lastError)
        {
            CloseHandleOnly();
            _handle = CreateFile(
                DevicePath,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);
            lastError = IsConnected ? 0 : Marshal.GetLastWin32Error();
            if (IsConnected && !_timerPeriodSet)
            {
                try
                {
                    if (timeBeginPeriod(1) == 0)
                    {
                        _timerPeriodSet = true;
                    }
                }
                catch (Exception)
                {
                }
            }
            return IsConnected;
        }

        public void Open()
        {
            int err;
            if (!TryOpen(out err))
            {
                throw new InvalidOperationException(
                    string.Format("Failed to open {0} (Win32 error {1}). Is MmfVhfMouse.sys installed?", DevicePath, err));
            }
        }

        public bool TryGetState(out MmfMouseDriverState state, out int lastError)
        {
            state = new MmfMouseDriverState();
            if (!IsConnected)
            {
                lastError = 6;
                return false;
            }
            uint returned;
            bool ok = DeviceIoControl(
                _handle,
                IOCTL_GET_STATE,
                IntPtr.Zero,
                0,
                out state,
                Marshal.SizeOf(typeof(MmfMouseDriverState)),
                out returned,
                IntPtr.Zero);
            lastError = ok ? 0 : Marshal.GetLastWin32Error();
            return ok;
        }

        public MmfMouseDriverState GetState()
        {
            MmfMouseDriverState st;
            int err;
            if (!TryGetState(out st, out err))
            {
                throw new InvalidOperationException(
                    string.Format("IOCTL_MMF_MOUSE_GET_STATE failed (Win32 error {0}).", err));
            }
            return st;
        }

        public bool TryReset(out int lastError)
        {
            _heldButtons = BtnNone;
            if (!IsConnected)
            {
                lastError = 6;
                return false;
            }
            uint returned;
            bool ok = DeviceIoControl(
                _handle,
                IOCTL_RESET,
                IntPtr.Zero,
                0,
                IntPtr.Zero,
                0,
                out returned,
                IntPtr.Zero);
            lastError = ok ? 0 : Marshal.GetLastWin32Error();
            return ok;
        }

        public void Reset()
        {
            int err;
            if (!TryReset(out err))
            {
                throw new InvalidOperationException(
                    string.Format("IOCTL_MMF_MOUSE_RESET failed (Win32 error {0}).", err));
            }
        }

        public bool TrySendReport(byte buttons, short dx, short dy, short wheel, short hwheel, out int lastError)
        {
            if (!IsConnected)
            {
                lastError = 6;
                return false;
            }
            byte masked = (byte)(buttons & BtnMask);
            MmfMouseInputReport report = new MmfMouseInputReport();
            report.ReportId = ReportIdInput;
            report.Buttons = masked;
            report.RelX = dx;
            report.RelY = dy;
            report.Wheel = wheel;
            report.HWheel = hwheel;

            uint returned;
            bool ok = DeviceIoControl(
                _handle,
                IOCTL_SUBMIT_REPORT,
                ref report,
                Marshal.SizeOf(typeof(MmfMouseInputReport)),
                IntPtr.Zero,
                0,
                out returned,
                IntPtr.Zero);
            if (ok)
            {
                _heldButtons = masked;
                lastError = 0;
            }
            else
            {
                lastError = Marshal.GetLastWin32Error();
            }
            return ok;
        }

        public void SendReport(byte buttons, short dx, short dy, short wheel, short hwheel)
        {
            int err;
            if (!TrySendReport(buttons, dx, dy, wheel, hwheel, out err))
            {
                throw new InvalidOperationException(
                    string.Format("IOCTL_MMF_MOUSE_SUBMIT_REPORT failed (Win32 error {0}).", err));
            }
        }

        public static POINT GetCursorPosition()
        {
            POINT p;
            GetCursorPos(out p);
            return p;
        }

        public static short ClampShort(int v)
        {
            if (v > 32767) return 32767;
            if (v < -32767) return -32767;
            return (short)v;
        }

        public void MoveRelative(int dx, int dy, int steps, int stepMs)
        {
            if (steps < 1) steps = 1;
            int sentX = 0;
            int sentY = 0;
            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 1; i <= steps; i++)
            {
                int targetX = (int)Math.Round((double)dx * i / steps);
                int targetY = (int)Math.Round((double)dy * i / steps);
                int stepX = targetX - sentX;
                int stepY = targetY - sentY;
                sentX += stepX;
                sentY += stepY;

                SendReport(_heldButtons, ClampShort(stepX), ClampShort(stepY), 0, 0);
                if (i < steps && stepMs > 0)
                {
                    SleepPrecise(sw, (long)i * stepMs);
                }
            }
        }

        /// <summary>
        /// Closed-loop relative HID cursor positioning to exact physical screen coordinates.
        /// Uses GetCursorPos feedback so Windows pointer acceleration / DPI scaling never causes drift,
        /// while producing 100% genuine kernel HID mouse movement (LLMHF_INJECTED == 0).
        /// </summary>
        public bool MoveToScreenPoint(int targetX, int targetY)
        {
            return MoveToScreenPoint(targetX, targetY, 2, 160);
        }

        public bool MoveToScreenPoint(int targetX, int targetY, int tolerancePx, int maxIterations)
        {
            if (tolerancePx < 0) tolerancePx = 0;
            if (maxIterations < 10) maxIterations = 10;

            int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (vw > 0 && vh > 0)
            {
                if (targetX < vx) targetX = vx;
                if (targetX > vx + vw - 1) targetX = vx + vw - 1;
                if (targetY < vy) targetY = vy;
                if (targetY > vy + vh - 1) targetY = vy + vh - 1;
            }

            double gainX = 1.0;
            double gainY = 1.0;

            for (int iter = 0; iter < maxIterations; iter++)
            {
                POINT cur = GetCursorPosition();
                int errX = targetX - cur.X;
                int errY = targetY - cur.Y;
                if (Math.Abs(errX) <= tolerancePx && Math.Abs(errY) <= tolerancePx)
                {
                    return true;
                }

                int stepX = ComputeClosedLoopStep(errX, gainX);
                int stepY = ComputeClosedLoopStep(errY, gainY);

                SendReport(_heldButtons, ClampShort(stepX), ClampShort(stepY), 0, 0);
                Thread.Sleep(6);

                POINT after = GetCursorPosition();
                int movedX = after.X - cur.X;
                int movedY = after.Y - cur.Y;

                // Adapt gain estimate when step was large enough to observe pointer accel/scaling.
                if (Math.Abs(stepX) >= 4 && movedX != 0 && (Math.Sign(movedX) == Math.Sign(stepX)))
                {
                    double observed = (double)movedX / (double)stepX;
                    if (observed < 0.35) observed = 0.35;
                    if (observed > 3.5) observed = 3.5;
                    gainX = gainX * 0.6 + observed * 0.4;
                }
                if (Math.Abs(stepY) >= 4 && movedY != 0 && (Math.Sign(movedY) == Math.Sign(stepY)))
                {
                    double observed = (double)movedY / (double)stepY;
                    if (observed < 0.35) observed = 0.35;
                    if (observed > 3.5) observed = 3.5;
                    gainY = gainY * 0.6 + observed * 0.4;
                }
            }

            POINT finalPt = GetCursorPosition();
            return Math.Abs(targetX - finalPt.X) <= Math.Max(tolerancePx, 3)
                && Math.Abs(targetY - finalPt.Y) <= Math.Max(tolerancePx, 3);
        }

        private static int ComputeClosedLoopStep(int err, double gain)
        {
            if (err == 0) return 0;
            int absErr = Math.Abs(err);
            int sign = err > 0 ? 1 : -1;
            if (absErr <= 2) return sign;
            if (absErr <= 6) return sign * Math.Max(1, absErr / 2);

            double desired = (double)err / (gain > 0.2 ? gain : 1.0);
            // Damped proportional move prevents overshoot under Windows Enhance Pointer Precision.
            double damped = desired * 0.65;
            if (damped > 48.0) damped = 48.0;
            if (damped < -48.0) damped = -48.0;
            int step = (int)Math.Round(damped);
            if (step == 0) step = sign;
            return step;
        }

        public void ButtonDown(byte mask)
        {
            byte next = (byte)((_heldButtons | (mask & BtnMask)) & BtnMask);
            SendReport(next, 0, 0, 0, 0);
        }

        public void ButtonUp(byte mask)
        {
            byte next = (byte)((_heldButtons & ~(mask & BtnMask)) & BtnMask);
            SendReport(next, 0, 0, 0, 0);
        }

        public void ClickButton(byte mask)
        {
            ClickButton(mask, 45, 70);
        }

        public void ClickButton(byte mask, int holdMs, int settleMs)
        {
            ButtonDown(mask);
            if (holdMs > 0) Thread.Sleep(holdMs);
            ButtonUp(mask);
            if (settleMs > 0) Thread.Sleep(settleMs);
        }

        public void ClickAt(int screenX, int screenY, byte mask, int holdMs, int settleMs)
        {
            MoveToScreenPoint(screenX, screenY);
            Thread.Sleep(30);
            ClickButton(mask, holdMs, settleMs);
        }

        public void Drag(byte mask, int dx, int dy, int steps, int stepMs)
        {
            Drag(mask, dx, dy, steps, stepMs, 30, 25);
        }

        public void Drag(byte mask, int dx, int dy, int steps, int stepMs, int preMoveMs, int holdBeforeUpMs)
        {
            ButtonDown(mask);
            try
            {
                if (preMoveMs > 0) Thread.Sleep(preMoveMs);
                MoveRelative(dx, dy, steps, stepMs);
                if (holdBeforeUpMs > 0) Thread.Sleep(holdBeforeUpMs);
            }
            finally
            {
                ButtonUp(mask);
            }
        }

        public void WheelTick(short delta)
        {
            SendReport(_heldButtons, 0, 0, delta, 0);
        }

        public void WheelStream(short delta, int count, int intervalMs)
        {
            if (count <= 0) return;
            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < count; i++)
            {
                SendReport(_heldButtons, 0, 0, delta, 0);
                if (i + 1 < count && intervalMs > 0)
                {
                    SleepPrecise(sw, (long)(i + 1) * intervalMs);
                }
            }
        }

        public void Tilt(short delta)
        {
            SendReport(_heldButtons, 0, 0, 0, delta);
        }

        public void TiltStream(short delta, int count, int intervalMs)
        {
            if (count <= 0) return;
            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < count; i++)
            {
                SendReport(_heldButtons, 0, 0, 0, delta);
                if (i + 1 < count && intervalMs > 0)
                {
                    SleepPrecise(sw, (long)(i + 1) * intervalMs);
                }
            }
        }

        /// <summary>
        /// Replays an exact recorded (dtMs, rawDelta, isHWheel) scroll trace through
        /// \\.\MmfVhfMouse with high-resolution Stopwatch + SleepPrecise cadence.
        /// Clamps rawDelta into HidDescriptor Logical Min/Max (-32767..32767) so even
        /// int16 saturation anomalies (-32768/+32767) traverse mouhid.sys faithfully
        /// without HID out-of-range drop and arrive at WH_MOUSE_LL with LLMHF_INJECTED == 0.
        /// </summary>
        public void ReplayScrollTrace(int[] dtMs, int[] rawDelta, bool[] isHWheel)
        {
            ReplayScrollTrace(dtMs, rawDelta, isHWheel, null);
        }

        public void ReplayScrollTrace(int[] dtMs, int[] rawDelta, bool[] isHWheel, Action<int> beforeEventCallback)
        {
            if (rawDelta == null || rawDelta.Length == 0) return;
            Stopwatch sw = Stopwatch.StartNew();
            long targetMs = 0;
            for (int i = 0; i < rawDelta.Length; i++)
            {
                int dt = (dtMs != null && i < dtMs.Length) ? dtMs[i] : 0;
                if (dt > 0)
                {
                    targetMs += dt;
                    SleepPrecise(sw, targetMs);
                }
                if (beforeEventCallback != null)
                {
                    beforeEventCallback(i);
                }
                short d = ClampShort(rawDelta[i]);
                if (d == 0) continue;
                bool hw = (isHWheel != null && i < isHWheel.Length) ? isHWheel[i] : false;
                if (hw)
                {
                    SendReport(_heldButtons, 0, 0, 0, d);
                }
                else
                {
                    SendReport(_heldButtons, 0, 0, d, 0);
                }
            }
        }

        /// <summary>
        /// Physically simulates a Logitech M720 free-spinning flywheel decelerating under
        /// viscous + Coulomb friction (d(omega)/dt = -b*omega - c*sign(omega)) at real
        /// BLE/Unifying HID cadence (e.g. 11.25ms +/- jitterMs), quantized into hi-res
        /// sub-ticks (120 / subStepsPerNotch, e.g. 15 raw units for 8x M720).
        /// Supports optional optical slit micro-rebound on rest and human finger-catch braking.
        /// </summary>
        public void SpinM720Flywheel(
            int direction,
            double initialNotchesPerSec,
            double viscousB,
            double coulombC,
            int subStepsPerNotch,
            double nominalIntervalMs,
            double jitterMs,
            int maxDurationMs,
            bool endOpticalBounce,
            int fingerCatchAfterMs,
            int fingerCatchDurationMs,
            int seed)
        {
            SpinM720Flywheel(
                direction,
                initialNotchesPerSec,
                viscousB,
                coulombC,
                subStepsPerNotch,
                nominalIntervalMs,
                jitterMs,
                maxDurationMs,
                endOpticalBounce,
                fingerCatchAfterMs,
                fingerCatchDurationMs,
                seed,
                null);
        }

        public void SpinM720Flywheel(
            int direction,
            double initialNotchesPerSec,
            double viscousB,
            double coulombC,
            int subStepsPerNotch,
            double nominalIntervalMs,
            double jitterMs,
            int maxDurationMs,
            bool endOpticalBounce,
            int fingerCatchAfterMs,
            int fingerCatchDurationMs,
            int seed,
            Action beforeOpticalBounceCallback)
        {
            int dir = direction >= 0 ? 1 : -1;
            if (subStepsPerNotch < 1) subStepsPerNotch = 8;
            int rawPerSubStep = (int)Math.Round(120.0 / (double)subStepsPerNotch);
            if (rawPerSubStep < 1) rawPerSubStep = 1;
            if (nominalIntervalMs < 2.0) nominalIntervalMs = 11.25;
            if (maxDurationMs < 20) maxDurationMs = 20;
            if (viscousB < 0.0) viscousB = 0.0;
            if (coulombC < 0.0) coulombC = 0.0;

            Random rng = new Random(seed);
            double omega = Math.Abs(initialNotchesPerSec);
            double subStepAccum = 0.0;
            double simTimeMs = 0.0;
            double catchStartOmega = -1.0;

            Stopwatch sw = Stopwatch.StartNew();

            while (simTimeMs < maxDurationMs && omega > 1e-4)
            {
                double jitter = (jitterMs > 0.0) ? ((rng.NextDouble() * 2.0 - 1.0) * jitterMs) : 0.0;
                double stepMs = nominalIntervalMs + jitter;
                if (stepMs < 2.0) stepMs = 2.0;
                if (simTimeMs + stepMs > maxDurationMs)
                {
                    stepMs = maxDurationMs - simTimeMs;
                    if (stepMs <= 0.1) break;
                }
                double dtSec = stepMs / 1000.0;

                if (fingerCatchAfterMs > 0 && simTimeMs >= fingerCatchAfterMs)
                {
                    if (catchStartOmega < 0.0) catchStartOmega = omega;
                    int catchDur = fingerCatchDurationMs > 0 ? fingerCatchDurationMs : 35;
                    double nextTimeMs = simTimeMs + stepMs;
                    double elapsedAfter = nextTimeMs - fingerCatchAfterMs;
                    double frac = 1.0 - (elapsedAfter / (double)catchDur);
                    if (frac < 0.0) frac = 0.0;
                    double omegaNext = catchStartOmega * frac;
                    if (omegaNext > omega) omegaNext = omega;
                    subStepAccum += 0.5 * (omega + omegaNext) * dtSec * (double)subStepsPerNotch;
                    omega = omegaNext;
                    simTimeMs = nextTimeMs;
                }
                else
                {
                    double decel1 = viscousB * omega + coulombC;
                    double omegaMid = omega - 0.5 * decel1 * dtSec;
                    if (omegaMid < 0.0) omegaMid = 0.0;
                    double decel2 = viscousB * omegaMid + coulombC;
                    double omegaNext = omega - decel2 * dtSec;
                    if (omegaNext <= 0.0)
                    {
                        double tStop = (decel1 > 1e-6) ? (omega / decel1) : 0.0;
                        if (tStop > dtSec) tStop = dtSec;
                        subStepAccum += 0.5 * omega * tStop * (double)subStepsPerNotch;
                        omega = 0.0;
                        simTimeMs += tStop * 1000.0;
                    }
                    else
                    {
                        subStepAccum += 0.5 * (omega + omegaNext) * dtSec * (double)subStepsPerNotch;
                        omega = omegaNext;
                        simTimeMs += stepMs;
                    }
                }

                SleepPrecise(sw, (long)Math.Round(simTimeMs));

                int emitSubSteps = (int)Math.Floor(subStepAccum);
                if (emitSubSteps > 0)
                {
                    subStepAccum -= emitSubSteps;
                    int raw = dir * emitSubSteps * rawPerSubStep;
                    SendReport(_heldButtons, 0, 0, ClampShort(raw), 0);
                }
            }

            if (endOpticalBounce)
            {
                if (beforeOpticalBounceCallback != null)
                {
                    beforeOpticalBounceCallback();
                }
                long bounceTargetMs = (long)Math.Round(simTimeMs) + 45L;
                if (sw.ElapsedMilliseconds < bounceTargetMs)
                {
                    SleepPrecise(sw, bounceTargetMs);
                }
                else
                {
                    Thread.Sleep(45);
                }
                SendReport(_heldButtons, 0, 0, ClampShort(-dir * rawPerSubStep), 0);
            }
        }

        /// <summary>
        /// Human-realistic drag using Flash &amp; Hogan (1985) minimum-jerk progress
        /// s(u) = 10u^3 - 15u^4 + 6u^5 along a perpendicularly bowed quadratic Bezier curve,
        /// superposed with physiological hand tremor (tremorHz / tremorPx), timing jitter
        /// (+/-1.5 ms), and a Trewin et al. (2006) button-release micro-slip immediately
        /// before ButtonUp.
        /// </summary>
        public void DragHuman(
            byte buttonMask,
            int totalDx,
            int totalDy,
            int durationMs,
            double bowFraction,
            double tremorPx,
            double tremorHz,
            int releaseSlipDx,
            int releaseSlipDy,
            int releaseSlipMs,
            int seed)
        {
            if (durationMs < 20) durationMs = 20;
            Random rng = new Random(seed);

            ButtonDown(buttonMask);
            try
            {
                Thread.Sleep(25);
                MoveMinimumJerkBezier(totalDx, totalDy, durationMs, bowFraction, tremorPx, tremorHz, rng);

                if ((releaseSlipDx != 0 || releaseSlipDy != 0) && releaseSlipMs > 0)
                {
                    int slipSteps = (int)Math.Round(releaseSlipMs / 8.0);
                    if (slipSteps < 1) slipSteps = 1;
                    int sentSlipX = 0;
                    int sentSlipY = 0;
                    Stopwatch slipSw = Stopwatch.StartNew();
                    for (int i = 1; i <= slipSteps; i++)
                    {
                        int tx = (int)Math.Round((double)releaseSlipDx * i / slipSteps);
                        int ty = (int)Math.Round((double)releaseSlipDy * i / slipSteps);
                        int dx = tx - sentSlipX;
                        int dy = ty - sentSlipY;
                        sentSlipX += dx;
                        sentSlipY += dy;
                        if (dx != 0 || dy != 0)
                        {
                            SendReport(_heldButtons, ClampShort(dx), ClampShort(dy), 0, 0);
                        }
                        if (i < slipSteps)
                        {
                            long targetSlipMs = (long)Math.Round((double)releaseSlipMs * i / slipSteps);
                            SleepPrecise(slipSw, targetSlipMs);
                        }
                    }
                }
            }
            finally
            {
                ButtonUp(buttonMask);
            }
        }

        /// <summary>
        /// Fitts' Law primary minimum-jerk ballistic move overshooting by overshootFraction,
        /// followed by a brief corrective minimum-jerk sub-movement back to target before release.
        /// </summary>
        public void DragFittsOvershoot(
            byte buttonMask,
            int totalDx,
            int totalDy,
            int primaryMs,
            double overshootFraction,
            int correctMs,
            int seed)
        {
            if (primaryMs < 20) primaryMs = 20;
            if (correctMs < 20) correctMs = 20;
            Random rng = new Random(seed);

            int overDx = (int)Math.Round((double)totalDx * (1.0 + overshootFraction));
            int overDy = (int)Math.Round((double)totalDy * (1.0 + overshootFraction));
            int corrDx = totalDx - overDx;
            int corrDy = totalDy - overDy;

            ButtonDown(buttonMask);
            try
            {
                Thread.Sleep(25);
                MoveMinimumJerkBezier(overDx, overDy, primaryMs, 0.04, 0.8, 10.0, rng);
                Thread.Sleep(24);
                MoveMinimumJerkBezier(corrDx, corrDy, correctMs, 0.02, 0.4, 10.0, rng);
                Thread.Sleep(20);
            }
            finally
            {
                ButtonUp(buttonMask);
            }
        }

        /// <summary>
        /// Replays a recorded macOS nc_drag.log horizontal deltaX profile through \\.\MmfVhfMouse
        /// while holding buttonMask, preserving fractional rounding remainders across frames.
        /// </summary>
        public void ReplayHorizontalDragProfile(byte buttonMask, double[] deltaX, double scalePx, int intervalMs)
        {
            if (deltaX == null || deltaX.Length == 0) return;
            if (intervalMs < 2) intervalMs = 8;

            ButtonDown(buttonMask);
            try
            {
                Thread.Sleep(25);
                double fracAccum = 0.0;
                Stopwatch sw = Stopwatch.StartNew();
                for (int i = 0; i < deltaX.Length; i++)
                {
                    fracAccum += deltaX[i] * scalePx;
                    int step = (int)Math.Round(fracAccum);
                    fracAccum -= step;
                    if (step != 0)
                    {
                        SendReport(_heldButtons, ClampShort(step), 0, 0, 0);
                    }
                    if (i + 1 < deltaX.Length)
                    {
                        SleepPrecise(sw, (long)(i + 1) * intervalMs);
                    }
                }
            }
            finally
            {
                ButtonUp(buttonMask);
            }
        }

        private void MoveMinimumJerkBezier(
            int totalDx,
            int totalDy,
            int durationMs,
            double bowFraction,
            double tremorPx,
            double tremorHz,
            Random rng)
        {
            double dist = Math.Sqrt((double)totalDx * totalDx + (double)totalDy * totalDy);
            double perpX = 0.0;
            double perpY = 0.0;
            if (dist > 1e-6 && Math.Abs(bowFraction) > 1e-6)
            {
                perpX = (-totalDy / dist) * (dist * bowFraction);
                perpY = (totalDx / dist) * (dist * bowFraction);
            }
            double p1x = 0.5 * totalDx + perpX;
            double p1y = 0.5 * totalDy + perpY;

            double phaseX = rng.NextDouble() * 2.0 * Math.PI;
            double phaseY = rng.NextDouble() * 2.0 * Math.PI;

            int sentX = 0;
            int sentY = 0;
            double simMs = 0.0;
            Stopwatch sw = Stopwatch.StartNew();

            while (simMs < durationMs)
            {
                double jitter = (rng.NextDouble() * 2.0 - 1.0) * 1.5;
                double stepMs = 8.0 + jitter;
                if (stepMs < 3.0) stepMs = 3.0;
                simMs += stepMs;
                if (simMs > durationMs) simMs = durationMs;

                SleepPrecise(sw, (long)Math.Round(simMs));

                double u = simMs / (double)durationMs;
                if (u > 1.0) u = 1.0;
                double u2 = u * u;
                double u3 = u2 * u;
                double s = u3 * (10.0 - 15.0 * u + 6.0 * u2);
                double omt = 1.0 - s;

                double bx = 2.0 * omt * s * p1x + s * s * totalDx;
                double by = 2.0 * omt * s * p1y + s * s * totalDy;

                double tx = 0.0;
                double ty = 0.0;
                if (tremorPx > 0.0 && tremorHz > 0.0 && u < 1.0)
                {
                    double env = Math.Sin(Math.PI * u);
                    double tSec = simMs / 1000.0;
                    tx = tremorPx * env * Math.Sin(2.0 * Math.PI * tremorHz * tSec + phaseX);
                    ty = tremorPx * env * Math.Sin(2.0 * Math.PI * (tremorHz * 1.07) * tSec + phaseY);
                }

                int targetX = (u >= 1.0) ? totalDx : (int)Math.Round(bx + tx);
                int targetY = (u >= 1.0) ? totalDy : (int)Math.Round(by + ty);
                int dx = targetX - sentX;
                int dy = targetY - sentY;
                if (dx != 0 || dy != 0)
                {
                    sentX += dx;
                    sentY += dy;
                    SendReport(_heldButtons, ClampShort(dx), ClampShort(dy), 0, 0);
                }
            }

            // Guarantee exact endpoint with zero residual rounding drift.
            int remX = totalDx - sentX;
            int remY = totalDy - sentY;
            if (remX != 0 || remY != 0)
            {
                SendReport(_heldButtons, ClampShort(remX), ClampShort(remY), 0, 0);
            }
        }

        /// <summary>
        /// Best-effort read-only query of \\.\MmfVhfPtp state.
        /// Note: MmfWinBridge opens \\.\MmfVhfPtp exclusively (dwShareMode=0), so this may
        /// return false with ERROR_SHARING_VIOLATION (32) while the bridge is running; callers
        /// must treat that gracefully and cross-check scroll_debug.log / bridge_live.log.
        /// </summary>
        public static bool TryReadPtpState(out MmfPtpStateSnapshot state, out int lastError)
        {
            state = new MmfPtpStateSnapshot();
            SafeFileHandle h = CreateFile(
                PtpDevicePath,
                GENERIC_READ,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);
            if (h == null || h.IsInvalid)
            {
                lastError = Marshal.GetLastWin32Error();
                if (h != null) h.Dispose();
                return false;
            }
            try
            {
                uint returned;
                bool ok = DeviceIoControl(
                    h,
                    IOCTL_PTP_GET_STATE,
                    IntPtr.Zero,
                    0,
                    out state,
                    Marshal.SizeOf(typeof(MmfPtpStateSnapshot)),
                    out returned,
                    IntPtr.Zero);
                lastError = ok ? 0 : Marshal.GetLastWin32Error();
                return ok;
            }
            finally
            {
                h.Dispose();
            }
        }

        private static void SleepPrecise(Stopwatch sw, long targetMs)
        {
            long rem = targetMs - sw.ElapsedMilliseconds;
            if (rem > 2)
            {
                Thread.Sleep((int)(rem - 1));
            }
            while (sw.ElapsedMilliseconds < targetMs)
            {
                Thread.SpinWait(64);
            }
        }

        private void CloseHandleOnly()
        {
            if (_handle != null)
            {
                try
                {
                    if (!_handle.IsClosed) _handle.Dispose();
                }
                catch (Exception)
                {
                }
                _handle = null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (IsConnected)
                {
                    int ignoreErr;
                    TryReset(out ignoreErr);
                }
            }
            catch (Exception)
            {
            }
            CloseHandleOnly();
            if (_timerPeriodSet)
            {
                try
                {
                    timeEndPeriod(1);
                }
                catch (Exception)
                {
                }
                _timerPeriodSet = false;
            }
        }
    }
}
