using System;
using System.Threading;

namespace MmfWinBridge
{
    /// <summary>
    /// Shared transport abstraction for Precision Touchpad injection backends:
    ///   - MmfVhfPtp          (KMDF+VHF driver, \\.\MmfVhfPtp)
    ///   - SyntheticTouchpad  (Win11 24H2+/25H2+ CreateSyntheticPointerDevice2, zero driver)
    ///   - usbip-win2         (Local USB/IP HID PTP server attached via usbip2_ude.sys)
    /// Pure C# 5.0 compatible.
    /// </summary>
    public interface IPtpTransport : IDisposable
    {
        string BackendName { get; }
        bool IsConnected { get; }
        object SessionLock { get; }
        bool TryOpen(out int lastError);
        bool TryGetState(out MmfPtpDriverState state, out int lastError);
        void BeginGesture();
        void BeginGestureFixed();
        void AdvanceScanTime(long units100us);
        void AdvanceScanTimeExact(long units100us);
        bool SubmitFrame(MmfPtpContact[] contacts, int count, byte buttons, out int lastError);
        bool StopInertia();
    }

    /// <summary>
    /// Shared diagnostic and synthetic gesture helpers operating over any IPtpTransport.
    /// Mirrors VhfPtpClient's original gesture routines so every backend behaves identically.
    /// </summary>
    public static class PtpTransportHelper
    {
        // Two-finger vertical pan. Windows' PTP pan recognizer needs: both
        // contacts present and stationary for a few frames (touchdown baseline),
        // THEN sustained parallel motion with a constant inter-finger distance,
        // THEN a clean tip-up. Fingers are spaced ~20mm apart on X (2000 himetric
        // -> 320 HID counts @ 16 counts/mm, well above the 10mm min-separation
        // aliasing threshold) and both move together on Y so the recognizer
        // classifies pan (not zoom).
        public static bool DoTwoFingerScroll(IPtpTransport ptp, int steps, int dyPerStep, int delayMs)
        {
            return DoTwoFingerPanEx(ptp, 0, dyPerStep, steps, delayMs,
                VhfPtpClient.CenterX, VhfPtpClient.CenterY, 2000, 4, true);
        }

        // Two-finger horizontal pan -> WM_MOUSEHWHEEL.
        public static bool DoTwoFingerHScroll(IPtpTransport ptp, int steps, int dxPerStep, int delayMs)
        {
            return DoTwoFingerPanEx(ptp, dxPerStep, 0, steps, delayMs,
                VhfPtpClient.CenterX, VhfPtpClient.CenterY, 2000, 4, true);
        }

        // Parameterized pan so a sweep can vary the geometry/timing that the
        // Windows PTP pan recognizer is sensitive to.
        //   sep        : inter-finger separation on the axis perpendicular to motion (himetric)
        //   baseline   : number of stationary touchdown frames before motion
        //   endFrame   : whether to emit a trailing empty (ContactCount=0) frame
        public static bool DoTwoFingerPanEx(IPtpTransport ptp, int dxPerStep, int dyPerStep, int steps, int delayMs,
                                            int startX, int startY, int sep, int baseline, bool endFrame)
        {
            if (ptp == null) return false;
            int cx = startX, cy = startY;
            int err;
            MmfPtpContact[] contacts = new MmfPtpContact[2];
            // Separate on the axis perpendicular to travel: for vertical pan the
            // fingers sit side-by-side on X; for horizontal pan they stack on Y.
            bool vertical = dyPerStep != 0;
            ptp.BeginGesture();

            for (int i = 0; i < baseline; i++)
            {
                FillPair(contacts, cx, cy, sep, vertical, true);
                if (!ptp.SubmitFrame(contacts, 2, 0, out err)) return false;
                Thread.Sleep(delayMs);
            }
            for (int i = 0; i < steps; i++)
            {
                cx += dxPerStep;
                cy += dyPerStep;
                FillPair(contacts, cx, cy, sep, vertical, true);
                if (!ptp.SubmitFrame(contacts, 2, 0, out err)) return false;
                Thread.Sleep(delayMs);
            }
            FillPair(contacts, cx, cy, sep, vertical, false);
            if (!ptp.SubmitFrame(contacts, 2, 0, out err)) return false;
            if (endFrame) return ptp.SubmitFrame(contacts, 0, 0, out err);
            return true;
        }

        private static void FillPair(MmfPtpContact[] contacts, int cx, int cy, int sep, bool vertical, bool tip)
        {
            if (vertical)
            {
                int sepX = (int)Math.Round(sep * VhfPtpClient.LogicalXPerHimetric);
                if (sepX < 200) sepX = 200;
                contacts[0] = VhfPtpClient.MakeContact(0, tip, cx - sepX / 2, cy);
                contacts[1] = VhfPtpClient.MakeContact(1, tip, cx + sepX / 2, cy);
            }
            else
            {
                int sepY = (int)Math.Round(sep * VhfPtpClient.LogicalYPerHimetric);
                if (sepY < 200) sepY = 200;
                contacts[0] = VhfPtpClient.MakeContact(0, tip, cx, cy - sepY / 2);
                contacts[1] = VhfPtpClient.MakeContact(1, tip, cx, cy + sepY / 2);
            }
        }

        public static bool DoPinchZoom(IPtpTransport ptp, int steps, int halfStepPx, int delayMs)
        {
            if (ptp == null) return false;
            // Keep physical millimeter separation identical (800 himetric = 8 mm half-sep
            // -> 16 mm total; halfStepPx is in 0.01 mm himetric units).
            double cxPhys = VhfPtpClient.PhysMaxX * 0.5;
            double cyPhys = VhfPtpClient.PhysMaxY * 0.5;
            double halfPhys = 800.0;
            int cy = VhfPtpClient.ToHidY(cyPhys);
            int err;
            MmfPtpContact[] contacts = new MmfPtpContact[2];
            ptp.BeginGesture();
            // Stationary baseline.
            for (int i = 0; i < 3; i++)
            {
                contacts[0] = VhfPtpClient.MakeContact(0, true, VhfPtpClient.ToHidX(cxPhys - halfPhys), cy);
                contacts[1] = VhfPtpClient.MakeContact(1, true, VhfPtpClient.ToHidX(cxPhys + halfPhys), cy);
                if (!ptp.SubmitFrame(contacts, 2, 0, out err)) return false;
                Thread.Sleep(delayMs);
            }
            for (int i = 0; i < steps; i++)
            {
                halfPhys += halfStepPx;
                if (halfPhys < 500.0) halfPhys = 500.0;
                if (halfPhys > cxPhys - 2500.0) halfPhys = cxPhys - 2500.0;
                contacts[0] = VhfPtpClient.MakeContact(0, true, VhfPtpClient.ToHidX(cxPhys - halfPhys), cy);
                contacts[1] = VhfPtpClient.MakeContact(1, true, VhfPtpClient.ToHidX(cxPhys + halfPhys), cy);
                if (!ptp.SubmitFrame(contacts, 2, 0, out err)) return false;
                Thread.Sleep(delayMs);
            }
            contacts[0] = VhfPtpClient.MakeContact(0, false, VhfPtpClient.ToHidX(cxPhys - halfPhys), cy);
            contacts[1] = VhfPtpClient.MakeContact(1, false, VhfPtpClient.ToHidX(cxPhys + halfPhys), cy);
            if (!ptp.SubmitFrame(contacts, 2, 0, out err)) return false;
            return ptp.SubmitFrame(contacts, 0, 0, out err);
        }

        public static bool DoThreeFingerSwipe(IPtpTransport ptp, int steps, int dxPerStep, int dyPerStep, int delayMs)
        {
            if (ptp == null) return false;
            // 12 mm physical inter-finger separation (1200 himetric -> 192 HID counts @ 16 counts/mm).
            int cx = VhfPtpClient.CenterX;
            int cy = VhfPtpClient.CenterY;
            int sep = (int)VhfPtpClient.ToHidX(1200.0);
            int err;
            MmfPtpContact[] contacts = new MmfPtpContact[3];
            ptp.BeginGesture();
            for (int i = 0; i < 3; i++)
            {
                contacts[0] = VhfPtpClient.MakeContact(0, true, cx - sep, cy);
                contacts[1] = VhfPtpClient.MakeContact(1, true, cx, cy);
                contacts[2] = VhfPtpClient.MakeContact(2, true, cx + sep, cy);
                if (!ptp.SubmitFrame(contacts, 3, 0, out err)) return false;
                Thread.Sleep(delayMs);
            }
            for (int i = 0; i < steps; i++)
            {
                cx += dxPerStep;
                cy += dyPerStep;
                contacts[0] = VhfPtpClient.MakeContact(0, true, cx - sep, cy);
                contacts[1] = VhfPtpClient.MakeContact(1, true, cx, cy);
                contacts[2] = VhfPtpClient.MakeContact(2, true, cx + sep, cy);
                if (!ptp.SubmitFrame(contacts, 3, 0, out err)) return false;
                Thread.Sleep(delayMs);
            }
            contacts[0] = VhfPtpClient.MakeContact(0, false, cx - sep, cy);
            contacts[1] = VhfPtpClient.MakeContact(1, false, cx, cy);
            contacts[2] = VhfPtpClient.MakeContact(2, false, cx + sep, cy);
            if (!ptp.SubmitFrame(contacts, 3, 0, out err)) return false;
            return ptp.SubmitFrame(contacts, 0, 0, out err);
        }
    }
}
