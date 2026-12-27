// MmfVhfMouseSmoke.cs -- Standalone Day-0 verification harness for MmfVhfMouse.sys.
// Pure C# 5.0 (.NET Framework 4.8, zero NuGet, /platform:x64).
//
// Verifies:
//   1. \\.\MmfVhfMouse opens cleanly and IOCTL_MMF_MOUSE_GET_STATE reports ResMultV==1, ResMultH==1, FailedReports==0.
//   2. Vertical hi-res wheel deltas (-2, -8, -120) arrive in WH_MOUSE_LL with LLMHF_INJECTED==0 and exact 1:1 values.
//   3. Horizontal AC Pan deltas (-120, +120) arrive as WM_MOUSEHWHEEL with LLMHF_INJECTED==0 and exact 1:1 values.
//   4. Middle / X1 / X2 button down+up arrive in WH_MOUSE_LL (LLMHF_INJECTED==0) AND WM_INPUT (RIM_TYPEMOUSE, hDevice != 0).
//   5. Relative X/Y movement delivers WM_MOUSEMOVE with LLMHF_INJECTED==0 and moves cursor.
//   6. IOCTL_MMF_MOUSE_RESET cleanly releases a held button (ActiveButtons==0, WM_MBUTTONUP received).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MmfQaSuite
{
    internal static class MmfVhfMouseSmoke
    {
        private const int WH_MOUSE_LL = 14;
        private const int WM_INPUT = 0x00FF;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;
        private const int WM_MOUSEHWHEEL = 0x020E;

        private const uint LLMHF_INJECTED = 0x00000001;
        private const uint LLMHF_LOWER_IL_INJECTED = 0x00000002;

        private const uint RID_INPUT = 0x10000003;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RIM_TYPEMOUSE = 0;

        private const ushort RI_MOUSE_MIDDLE_BUTTON_DOWN = 0x0010;
        private const ushort RI_MOUSE_MIDDLE_BUTTON_UP = 0x0020;
        private const ushort RI_MOUSE_BUTTON_4_DOWN = 0x0040;
        private const ushort RI_MOUSE_BUTTON_4_UP = 0x0080;
        private const ushort RI_MOUSE_BUTTON_5_DOWN = 0x0100;
        private const ushort RI_MOUSE_BUTTON_5_UP = 0x0200;

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        // Exact x64 RAWMOUSE layout (explicit offsets match winuser.h on 64-bit).
        [StructLayout(LayoutKind.Explicit)]
        private struct RAWMOUSE
        {
            [FieldOffset(0)] public ushort usFlags;
            [FieldOffset(4)] public uint ulButtons;
            [FieldOffset(4)] public ushort usButtonFlags;
            [FieldOffset(6)] public ushort usButtonData;
            [FieldOffset(8)] public uint ulRawButtons;
            [FieldOffset(12)] public int lLastX;
            [FieldOffset(16)] public int lLastY;
            [FieldOffset(20)] public uint ulExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUT_MOUSE
        {
            public RAWINPUTHEADER header;
            public RAWMOUSE mouse;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        private sealed class HookEvent
        {
            public int Msg;
            public short DeltaOrXBtn;
            public uint Flags;
            public int X;
            public int Y;
            public ulong ExtraInfo;
            public long TickMs;
        }

        private sealed class RawEvent
        {
            public IntPtr DeviceHandle;
            public ushort ButtonFlags;
            public short ButtonData;
            public int LastX;
            public int LastY;
            public long TickMs;
        }

        private sealed class CaptureMonitor : IDisposable
        {
            private readonly object _lock = new object();
            private readonly List<HookEvent> _hookEvents = new List<HookEvent>();
            private readonly List<RawEvent> _rawEvents = new List<RawEvent>();
            private readonly Stopwatch _sw = Stopwatch.StartNew();
            private readonly ManualResetEvent _ready = new ManualResetEvent(false);

            private Thread _thread;
            private MonitorForm _form;
            private ApplicationContext _appCtx;
            private IntPtr _hookHandle;
            private LowLevelMouseProc _hookProc;
            private bool _rawRegistered;
            private Exception _initError;

            public bool RawInputRegistered
            {
                get { return _rawRegistered; }
            }

            public bool HookInstalled
            {
                get { return _hookHandle != IntPtr.Zero; }
            }

            public void Start()
            {
                _thread = new Thread(RunPump);
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.IsBackground = true;
                _thread.Start();
                if (!_ready.WaitOne(5000))
                {
                    throw new TimeoutException("Smoke monitor thread failed to initialize.");
                }
                if (_initError != null)
                {
                    throw new InvalidOperationException("Smoke monitor init failed: " + _initError.Message, _initError);
                }
            }

            public void Clear()
            {
                lock (_lock)
                {
                    _hookEvents.Clear();
                    _rawEvents.Clear();
                }
            }

            public List<HookEvent> SnapshotHookEvents()
            {
                lock (_lock)
                {
                    return new List<HookEvent>(_hookEvents);
                }
            }

            public List<RawEvent> SnapshotRawEvents()
            {
                lock (_lock)
                {
                    return new List<RawEvent>(_rawEvents);
                }
            }

            private void RunPump()
            {
                try
                {
                    _form = new MonitorForm(this);
                    IntPtr unusedHandle = _form.Handle; // force HWND creation
                    _appCtx = new ApplicationContext();

                    RAWINPUTDEVICE[] rid = new RAWINPUTDEVICE[1];
                    rid[0].usUsagePage = 0x01;
                    rid[0].usUsage = 0x02;
                    rid[0].dwFlags = RIDEV_INPUTSINK;
                    rid[0].hwndTarget = unusedHandle;
                    _rawRegistered = RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));

                    _hookProc = new LowLevelMouseProc(HookCallback);
                    _hookHandle = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandle(null), 0);
                }
                catch (Exception ex)
                {
                    _initError = ex;
                }
                finally
                {
                    _ready.Set();
                }

                if (_initError == null)
                {
                    Application.Run(_appCtx);
                }

                if (_hookHandle != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_hookHandle);
                    _hookHandle = IntPtr.Zero;
                }
                if (_form != null && !_form.IsDisposed)
                {
                    _form.Dispose();
                }
            }

            private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
            {
                if (nCode >= 0)
                {
                    MSLLHOOKSTRUCT info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    HookEvent ev = new HookEvent();
                    ev.Msg = wParam.ToInt32();
                    ev.DeltaOrXBtn = unchecked((short)((info.mouseData >> 16) & 0xFFFF));
                    ev.Flags = info.flags;
                    ev.X = info.pt.x;
                    ev.Y = info.pt.y;
                    ev.ExtraInfo = info.dwExtraInfo.ToUInt64();
                    ev.TickMs = _sw.ElapsedMilliseconds;
                    lock (_lock)
                    {
                        _hookEvents.Add(ev);
                    }
                }
                return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }

            internal void HandleWmInput(IntPtr lParam)
            {
                uint size = 0;
                uint hdrSize = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
                GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, hdrSize);
                if (size == 0 || size > 4096) return;

                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (GetRawInputData(lParam, RID_INPUT, buf, ref size, hdrSize) != size) return;
                    RAWINPUTHEADER hdr = (RAWINPUTHEADER)Marshal.PtrToStructure(buf, typeof(RAWINPUTHEADER));
                    if (hdr.dwType != RIM_TYPEMOUSE) return;
                    if (size < (uint)Marshal.SizeOf(typeof(RAWINPUT_MOUSE))) return;

                    RAWINPUT_MOUSE rim = (RAWINPUT_MOUSE)Marshal.PtrToStructure(buf, typeof(RAWINPUT_MOUSE));
                    RawEvent ev = new RawEvent();
                    ev.DeviceHandle = rim.header.hDevice;
                    ev.ButtonFlags = rim.mouse.usButtonFlags;
                    ev.ButtonData = unchecked((short)rim.mouse.usButtonData);
                    ev.LastX = rim.mouse.lLastX;
                    ev.LastY = rim.mouse.lLastY;
                    ev.TickMs = _sw.ElapsedMilliseconds;
                    lock (_lock)
                    {
                        _rawEvents.Add(ev);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }

            public void Dispose()
            {
                if (_form != null && _form.IsHandleCreated && !_form.IsDisposed)
                {
                    try
                    {
                        _form.BeginInvoke(new MethodInvoker(delegate
                        {
                            if (_appCtx != null) _appCtx.ExitThread();
                        }));
                    }
                    catch (Exception)
                    {
                    }
                }
                if (_thread != null && _thread.IsAlive)
                {
                    _thread.Join(2000);
                }
                _ready.Close();
            }

            private sealed class MonitorForm : Form
            {
                private readonly CaptureMonitor _owner;

                public MonitorForm(CaptureMonitor owner)
                {
                    _owner = owner;
                    ShowInTaskbar = false;
                    FormBorderStyle = FormBorderStyle.None;
                    Opacity = 0.0;
                    Size = new System.Drawing.Size(1, 1);
                    StartPosition = FormStartPosition.Manual;
                    Location = new System.Drawing.Point(-32000, -32000);
                }

                protected override void SetVisibleCore(bool value)
                {
                    // Keep invisible while still running an active message loop.
                    base.SetVisibleCore(false);
                }

                protected override void WndProc(ref Message m)
                {
                    if (m.Msg == WM_INPUT)
                    {
                        _owner.HandleWmInput(m.LParam);
                    }
                    base.WndProc(ref m);
                }
            }
        }

        private static bool IsUninjected(uint flags)
        {
            return (flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) == 0;
        }

        private static bool WaitForCondition(Func<bool> predicate, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (predicate()) return true;
                Thread.Sleep(15);
            }
            return predicate();
        }

        private static int RunAllChecks()
        {
            int failures = 0;
            Console.WriteLine("=== MmfVhfMouse Day-0 Driver Smoke Test ===");

            using (VhfMouseClient mouse = new VhfMouseClient())
            {
                int openErr;
                if (!mouse.TryOpen(out openErr))
                {
                    Console.WriteLine(string.Format("[FAIL] Open {0}: Win32 error {1}", VhfMouseClient.DevicePath, openErr));
                    return 1;
                }
                Console.WriteLine(string.Format("[PASS] Opened {0}", VhfMouseClient.DevicePath));

                // 1. Verify driver state & Windows hi-res activation
                MmfMouseDriverState st0 = mouse.GetState();
                Console.WriteLine(string.Format("DriverState(init): ResMultV={0} ResMultH={1} RawByte=0x{2:X2} ActiveButtons=0x{3:X2} Submitted={4} Failed={5} Resets={6}",
                    st0.ResMultV, st0.ResMultH, st0.ResMultRawByte, st0.ActiveButtons,
                    st0.SubmittedReports, st0.FailedReports, st0.ResetCount));

                if (st0.ResMultV == 1 && st0.ResMultH == 1 && st0.FailedReports == 0)
                {
                    Console.WriteLine("[PASS] Check 1: Windows mouhid.sys activated Hi-Res Resolution Multiplier (ResMultV=1, ResMultH=1)");
                }
                else
                {
                    Console.WriteLine(string.Format("[FAIL] Check 1: Expected ResMultV=1, ResMultH=1, FailedReports=0; got V={0} H={1} Failed={2}",
                        st0.ResMultV, st0.ResMultH, st0.FailedReports));
                    failures++;
                }

                using (CaptureMonitor mon = new CaptureMonitor())
                {
                    mon.Start();
                    Console.WriteLine(string.Format("Monitor ready: WH_MOUSE_LL={0} WM_INPUT(RIDEV_INPUTSINK)={1}",
                        mon.HookInstalled, mon.RawInputRegistered));
                    if (!mon.HookInstalled || !mon.RawInputRegistered)
                    {
                        Console.WriteLine("[FAIL] Failed to install WH_MOUSE_LL or RegisterRawInputDevices.");
                        return 1;
                    }

                    // 2. Vertical hi-res wheel exact deltas (-2, -8, -120)
                    short[] expectedV = new short[] { -2, -8, -120 };
                    mon.Clear();
                    for (int i = 0; i < expectedV.Length; i++)
                    {
                        mouse.WheelTick(expectedV[i]);
                        Thread.Sleep(45);
                    }
                    WaitForCondition(delegate
                    {
                        List<HookEvent> evs = mon.SnapshotHookEvents();
                        int count = 0;
                        for (int k = 0; k < evs.Count; k++)
                        {
                            if (evs[k].Msg == WM_MOUSEWHEEL && IsUninjected(evs[k].Flags)) count++;
                        }
                        return count >= expectedV.Length;
                    }, 1200);

                    List<HookEvent> vEvents = mon.SnapshotHookEvents();
                    List<short> gotV = new List<short>();
                    int injectedV = 0;
                    for (int i = 0; i < vEvents.Count; i++)
                    {
                        if (vEvents[i].Msg == WM_MOUSEWHEEL)
                        {
                            if (IsUninjected(vEvents[i].Flags))
                            {
                                gotV.Add(vEvents[i].DeltaOrXBtn);
                            }
                            else
                            {
                                injectedV++;
                            }
                        }
                    }

                    bool vOk = (gotV.Count >= expectedV.Length);
                    if (vOk)
                    {
                        for (int i = 0; i < expectedV.Length; i++)
                        {
                            if (gotV[i] != expectedV[i]) { vOk = false; break; }
                        }
                    }
                    Console.WriteLine(string.Format("[{0}] Check 2 (Vertical Hi-Res Wheel): expected=[-2,-8,-120] got=[{1}] injectedSeen={2}",
                        vOk ? "PASS" : "FAIL", JoinShorts(gotV), injectedV));
                    if (!vOk) failures++;

                    // 3. Horizontal AC Pan exact deltas (-120, +120)
                    short[] expectedH = new short[] { -120, 120 };
                    mon.Clear();
                    for (int i = 0; i < expectedH.Length; i++)
                    {
                        mouse.Tilt(expectedH[i]);
                        Thread.Sleep(55);
                    }
                    WaitForCondition(delegate
                    {
                        List<HookEvent> evs = mon.SnapshotHookEvents();
                        int count = 0;
                        for (int k = 0; k < evs.Count; k++)
                        {
                            if (evs[k].Msg == WM_MOUSEHWHEEL && IsUninjected(evs[k].Flags)) count++;
                        }
                        return count >= expectedH.Length;
                    }, 1200);

                    List<HookEvent> hEvents = mon.SnapshotHookEvents();
                    List<short> gotH = new List<short>();
                    for (int i = 0; i < hEvents.Count; i++)
                    {
                        if (hEvents[i].Msg == WM_MOUSEHWHEEL && IsUninjected(hEvents[i].Flags))
                        {
                            gotH.Add(hEvents[i].DeltaOrXBtn);
                        }
                    }
                    bool hOk = (gotH.Count >= expectedH.Length && gotH[0] == -120 && gotH[1] == 120);
                    Console.WriteLine(string.Format("[{0}] Check 3 (Horizontal AC Pan / Tilt): expected=[-120,120] got=[{1}]",
                        hOk ? "PASS" : "FAIL", JoinShorts(gotH)));
                    if (!hOk) failures++;

                    // 4. Buttons: Middle (0x04), X1 (0x08), X2 (0x10) -- WH_MOUSE_LL (inj=0) + WM_INPUT (hDevice != 0)
                    mon.Clear();
                    mouse.ClickButton(VhfMouseClient.BtnMiddle, 40, 50);
                    mouse.ClickButton(VhfMouseClient.BtnX1, 40, 50);
                    mouse.ClickButton(VhfMouseClient.BtnX2, 40, 50);
                    Thread.Sleep(150);

                    List<HookEvent> bHook = mon.SnapshotHookEvents();
                    List<RawEvent> bRaw = mon.SnapshotRawEvents();

                    bool hmDown = false, hmUp = false, hx1Down = false, hx1Up = false, hx2Down = false, hx2Up = false;
                    for (int i = 0; i < bHook.Count; i++)
                    {
                        HookEvent e = bHook[i];
                        if (!IsUninjected(e.Flags)) continue;
                        if (e.Msg == WM_MBUTTONDOWN) hmDown = true;
                        else if (e.Msg == WM_MBUTTONUP) hmUp = true;
                        else if (e.Msg == WM_XBUTTONDOWN && e.DeltaOrXBtn == 1) hx1Down = true;
                        else if (e.Msg == WM_XBUTTONUP && e.DeltaOrXBtn == 1) hx1Up = true;
                        else if (e.Msg == WM_XBUTTONDOWN && e.DeltaOrXBtn == 2) hx2Down = true;
                        else if (e.Msg == WM_XBUTTONUP && e.DeltaOrXBtn == 2) hx2Up = true;
                    }

                    bool rmDown = false, rmUp = false, rx1Down = false, rx1Up = false, rx2Down = false, rx2Up = false;
                    bool allRawHasDevice = false;
                    for (int i = 0; i < bRaw.Count; i++)
                    {
                        RawEvent r = bRaw[i];
                        if (r.DeviceHandle == IntPtr.Zero) continue;
                        allRawHasDevice = true;
                        if ((r.ButtonFlags & RI_MOUSE_MIDDLE_BUTTON_DOWN) != 0) rmDown = true;
                        if ((r.ButtonFlags & RI_MOUSE_MIDDLE_BUTTON_UP) != 0) rmUp = true;
                        if ((r.ButtonFlags & RI_MOUSE_BUTTON_4_DOWN) != 0) rx1Down = true;
                        if ((r.ButtonFlags & RI_MOUSE_BUTTON_4_UP) != 0) rx1Up = true;
                        if ((r.ButtonFlags & RI_MOUSE_BUTTON_5_DOWN) != 0) rx2Down = true;
                        if ((r.ButtonFlags & RI_MOUSE_BUTTON_5_UP) != 0) rx2Up = true;
                    }

                    bool btnOk = hmDown && hmUp && hx1Down && hx1Up && hx2Down && hx2Up
                        && allRawHasDevice && rmDown && rmUp && rx1Down && rx1Up && rx2Down && rx2Up;
                    Console.WriteLine(string.Format("[{0}] Check 4 (Buttons M/X1/X2): LL=(M:{1}/{2} X1:{3}/{4} X2:{5}/{6}) RawInput(hDev!=0)=(M:{7}/{8} X1:{9}/{10} X2:{11}/{12})",
                        btnOk ? "PASS" : "FAIL",
                        hmDown, hmUp, hx1Down, hx1Up, hx2Down, hx2Up,
                        rmDown, rmUp, rx1Down, rx1Up, rx2Down, rx2Up));
                    if (!btnOk) failures++;

                    // 5. Relative X/Y movement + cursor delta + LLMHF_INJECTED == 0
                    mon.Clear();
                    VhfMouseClient.POINT p0 = VhfMouseClient.GetCursorPosition();
                    mouse.MoveRelative(36, 24, 6, 8);
                    Thread.Sleep(80);
                    VhfMouseClient.POINT p1 = VhfMouseClient.GetCursorPosition();
                    mouse.MoveRelative(-36, -24, 6, 8);
                    Thread.Sleep(80);

                    List<HookEvent> mHook = mon.SnapshotHookEvents();
                    List<RawEvent> mRaw = mon.SnapshotRawEvents();
                    int uninjMoves = 0;
                    for (int i = 0; i < mHook.Count; i++)
                    {
                        if (mHook[i].Msg == WM_MOUSEMOVE && IsUninjected(mHook[i].Flags)) uninjMoves++;
                    }
                    int rawMoves = 0;
                    for (int i = 0; i < mRaw.Count; i++)
                    {
                        if (mRaw[i].DeviceHandle != IntPtr.Zero && (mRaw[i].LastX != 0 || mRaw[i].LastY != 0)) rawMoves++;
                    }
                    bool moved = (p1.X != p0.X || p1.Y != p0.Y) && uninjMoves > 0 && rawMoves > 0;
                    Console.WriteLine(string.Format("[{0}] Check 5 (Relative Movement): ({1},{2})->({3},{4}) uninjMoves={5} rawMoves(hDev!=0)={6}",
                        moved ? "PASS" : "FAIL", p0.X, p0.Y, p1.X, p1.Y, uninjMoves, rawMoves));
                    if (!moved) failures++;

                    // 6. IOCTL_MMF_MOUSE_RESET neutral release safety check
                    mon.Clear();
                    mouse.ButtonDown(VhfMouseClient.BtnMiddle);
                    Thread.Sleep(40);
                    mouse.Reset();
                    Thread.Sleep(80);
                    MmfMouseDriverState st1 = mouse.GetState();
                    List<HookEvent> rHook = mon.SnapshotHookEvents();
                    bool resetSawUp = false;
                    for (int i = 0; i < rHook.Count; i++)
                    {
                        if (rHook[i].Msg == WM_MBUTTONUP && IsUninjected(rHook[i].Flags))
                        {
                            resetSawUp = true;
                            break;
                        }
                    }
                    bool resetOk = resetSawUp && st1.ActiveButtons == 0 && st1.ResetCount > st0.ResetCount && st1.FailedReports == 0;
                    Console.WriteLine(string.Format("[{0}] Check 6 (IOCTL_MMF_MOUSE_RESET): sawUp={1} activeButtons=0x{2:X2} resets={3}->{4} failed={5}",
                        resetOk ? "PASS" : "FAIL", resetSawUp, st1.ActiveButtons, st0.ResetCount, st1.ResetCount, st1.FailedReports));
                    if (!resetOk) failures++;
                }
            }

            Console.WriteLine(failures == 0
                ? "=== SMOKE TEST PASSED (6/6) ==="
                : string.Format("=== SMOKE TEST FAILED ({0} failure(s)) ===", failures));
            return failures == 0 ? 0 : 1;
        }

        private static string JoinShorts(List<short> values)
        {
            string[] parts = new string[values.Count];
            for (int i = 0; i < values.Count; i++)
            {
                parts[i] = values[i].ToString();
            }
            return string.Join(",", parts);
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                return RunAllChecks();
            }
            catch (Exception ex)
            {
                Console.WriteLine("FATAL: " + ex.ToString());
                return 2;
            }
        }
    }
}
