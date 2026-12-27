using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace MmfWinProto
{
    // Catches wheel/pointer/gesture messages BEFORE any child control (e.g. a
    // TextBox) can consume them. Plain WM_MOUSEWHEEL from 2-finger pan is routed
    // to the HWND under the cursor; a read-only multiline TextBox eats it to
    // scroll its own text, so the parent form's WndProc never sees it. A
    // process-wide IMessageFilter runs first and lets us observe every scroll.
    public class WheelFilter : IMessageFilter
    {
        private readonly ProbeForm _owner;
        public WheelFilter(ProbeForm owner) { _owner = owner; }
        public bool PreFilterMessage(ref Message m)
        {
            _owner.Observe(ref m);
            return false; // never swallow; let normal routing proceed
        }
    }

    public class ProbeForm : Form
    {
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_MOUSEHWHEEL = 0x020E;
        private const int WM_GESTURE = 0x0119;
        private const int WM_POINTERDOWN = 0x0246;
        private const int WM_POINTERUPDATE = 0x0245;
        private const int WM_POINTERUP = 0x0247;
        private const int WM_POINTERWHEEL = 0x024E;
        private const int WM_POINTERHWHEEL = 0x024F;
        private const int WM_KEYDOWN = 0x0100;

        private readonly TextBox _box;
        private readonly string _logPath;
        private long _totalVScroll = 0;
        private long _totalHScroll = 0;
        private int _vCount = 0;
        private int _hCount = 0;
        private int _ptrCount = 0;
        private int _gestCount = 0;

        public ProbeForm(string logPath, int autoCloseSec)
        {
            _logPath = logPath;
            Text = "MMF Win Proto Probe";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(700, 500);
            TopMost = true;

            _box = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 10f)
            };
            Controls.Add(_box);

            if (autoCloseSec > 0)
            {
                var t = new Timer { Interval = autoCloseSec * 1000 };
                t.Tick += (s, e) => { t.Stop(); LogEvent("AUTO_CLOSE"); Close(); };
                t.Start();
            }

            Shown += (s, e) =>
            {
                Point c = PointToScreen(new Point(ClientSize.Width / 2, ClientSize.Height / 2));
                LogEvent(string.Format("READY hwnd=0x{0:X} center=({1},{2})", Handle.ToInt64(), c.X, c.Y));
            };
        }

        private void LogEvent(string text)
        {
            string line = string.Format("[{0:HH:mm:ss.fff}] {1}", DateTime.Now, text);
            try { File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8); } catch { }
            if (_box.IsHandleCreated)
            {
                _box.AppendText(line + Environment.NewLine);
            }
        }

        private static int HighWordSigned(IntPtr v)
        {
            return unchecked((short)((v.ToInt64() >> 16) & 0xFFFF));
        }

        // Single logging path, driven by the process-wide message filter so it
        // sees wheel events even when they target the child TextBox.
        public void Observe(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_MOUSEWHEEL:
                    int dy = HighWordSigned(m.WParam);
                    int keys = (int)(m.WParam.ToInt64() & 0xFFFF);
                    _totalVScroll += dy;
                    _vCount++;
                    LogEvent(string.Format("WM_MOUSEWHEEL delta={0} keys=0x{1:X} count={2} totalV={3} target=0x{4:X}", dy, keys, _vCount, _totalVScroll, m.HWnd.ToInt64()));
                    break;
                case WM_MOUSEHWHEEL:
                    int dx = HighWordSigned(m.WParam);
                    int hkeys = (int)(m.WParam.ToInt64() & 0xFFFF);
                    _totalHScroll += dx;
                    _hCount++;
                    LogEvent(string.Format("WM_MOUSEHWHEEL delta={0} keys=0x{1:X} count={2} totalH={3} target=0x{4:X}", dx, hkeys, _hCount, _totalHScroll, m.HWnd.ToInt64()));
                    break;
                case WM_GESTURE:
                    _gestCount++;
                    LogEvent(string.Format("WM_GESTURE wParam=0x{0:X} count={1}", m.WParam.ToInt64(), _gestCount));
                    break;
                case WM_POINTERDOWN:
                case WM_POINTERUPDATE:
                case WM_POINTERUP:
                case WM_POINTERWHEEL:
                case WM_POINTERHWHEEL:
                    _ptrCount++;
                    if (_ptrCount <= 20 || _ptrCount % 10 == 0)
                    {
                        LogEvent(string.Format("WM_POINTER_0x{0:X} wParam=0x{1:X} count={2}", m.Msg, m.WParam.ToInt64(), _ptrCount));
                    }
                    break;
                case WM_KEYDOWN:
                    LogEvent(string.Format("WM_KEYDOWN vk=0x{0:X}", m.WParam.ToInt64()));
                    break;
            }
        }

        [STAThread]
        public static void Main(string[] args)
        {
            string logPath = @"C:\mmf-win-proto\probe.log";
            int sec = 25;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--log" && i + 1 < args.Length) logPath = args[++i];
                else if (args[i] == "--duration" && i + 1 < args.Length) sec = int.Parse(args[++i]);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(logPath));
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ProbeForm form = new ProbeForm(logPath, sec);
            Application.AddMessageFilter(new WheelFilter(form));
            Application.Run(form);
        }
    }
}
