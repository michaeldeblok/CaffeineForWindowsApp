using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TestClient
{
    /// <summary>
    /// Stand-in for the Windows App session window. Builds as msrdc.exe, opens a window
    /// titled "Windows App", and records every key message it receives so the keepalive's
    /// client path can be tested on a machine without AVD.
    ///
    /// msrdc.exe <log path> [seconds] [minimize-after-seconds]
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            string logPath = args.Length > 0 ? args[0] : "keys.log";
            int seconds = 20;
            if (args.Length > 1)
            {
                int.TryParse(args[1], out seconds);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var form = new ProbeForm(logPath);
            var timer = new Timer();
            timer.Interval = Math.Max(1, seconds) * 1000;
            timer.Tick += delegate
            {
                timer.Stop();
                Application.Exit();
            };
            timer.Start();

            // Optional third argument: minimize after N seconds, to exercise the
            // minimized-window path. GetWindowRect on a minimized window reports the
            // -32000 placement on Windows, so the state is logged with the rect.
            if (args.Length > 2)
            {
                int minimizeAfter;
                if (int.TryParse(args[2], out minimizeAfter) && minimizeAfter > 0)
                {
                    var minimizeTimer = new Timer();
                    minimizeTimer.Interval = minimizeAfter * 1000;
                    minimizeTimer.Tick += delegate
                    {
                        minimizeTimer.Stop();
                        form.WindowState = FormWindowState.Minimized;
                        form.LogState("minimized");
                    };
                    minimizeTimer.Start();
                }
            }

            Application.Run(form);
        }
    }

    /// <summary>
    /// The RDP ActiveX host child the real client exposes as TscShellAxHostClass.
    /// The keepalive targets it for background injection, so the stand-in carries
    /// one too, with the same class name and the same key logging.
    /// </summary>
    internal static class AxHostWindow
    {
        private const uint WM_SETFOCUS = 0x0007;
        private const uint WM_KILLFOCUS = 0x0008;
        private const uint WM_KEYDOWN = 0x0100;
        private const uint WM_KEYUP = 0x0101;
        private const int WS_CHILD = 0x40000000;
        private const int WS_VISIBLE = 0x10000000;

        private static string _logPath;
        private static AxHostDelegate _wndProc;

        private delegate IntPtr AxHostDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASS
        {
            public int style;
            public AxHostDelegate lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClass(ref WNDCLASS lpWndClass);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(int dwExStyle, string lpClassName, string lpWindowName,
            int dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu,
            IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static IntPtr LogKeys(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_SETFOCUS)
            {
                File.AppendAllText(_logPath, "SETFOCUS\r\n");
            }
            else if (msg == WM_KILLFOCUS)
            {
                File.AppendAllText(_logPath, "KILLFOCUS\r\n");
            }
            else if (msg == WM_KEYDOWN || msg == WM_KEYUP)
            {
                File.AppendAllText(
                    _logPath,
                    (msg == WM_KEYDOWN ? "KEYDOWN" : "KEYUP") + " vk=" + wParam.ToInt32() +
                    " lParam=0x" + lParam.ToInt64().ToString("X8") + "\r\n");
            }

            return DefWindowProc(hWnd, msg, wParam, lParam);
        }

        public static void Create(IntPtr parent, string logPath, string className, int x)
        {
            _logPath = logPath;
            _wndProc = LogKeys;
            var wc = new WNDCLASS();
            wc.lpfnWndProc = _wndProc;
            wc.hInstance = Marshal.GetHINSTANCE(typeof(Program).Module);
            wc.hbrBackground = IntPtr.Zero;
            wc.lpszClassName = className;
            RegisterClass(ref wc);
            CreateWindowEx(0, className, "", WS_CHILD | WS_VISIBLE,
                x, 10, 430, 580, parent, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        }
    }

    internal sealed class ProbeForm : Form
    {
        private readonly string _logPath;

        public ProbeForm(string logPath)
        {
            _logPath = logPath;
            Text = "Windows App";
            Width = 900;
            Height = 600;
            StartPosition = FormStartPosition.CenterScreen;
            File.WriteAllText(_logPath, "ready pid=" + System.Diagnostics.Process.GetCurrentProcess().Id + "\r\n");
            // The real client exposes an input host child and an ActiveX host
            // child; the keepalive prefers the input host for focus. Carry both,
            // with the same class names, so the harness exercises that choice.
            AxHostWindow.Create(Handle, logPath, "IHWindowClass", 10);
            AxHostWindow.Create(Handle, logPath, "TscShellAxHostClass", 460);
        }

        public void LogState(string state)
        {
            File.AppendAllText(
                _logPath,
                state + " location=" + Location.X + "," + Location.Y + " size=" + Size.Width + "x" + Size.Height + "\r\n");
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LogState("state=" + WindowState);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0100 || m.Msg == 0x0101)
            {
                File.AppendAllText(
                    _logPath,
                    (m.Msg == 0x0100 ? "KEYDOWN" : "KEYUP") +
                    " vk=" + m.WParam.ToInt32() +
                    " lParam=0x" + m.LParam.ToInt64().ToString("X8") + "\r\n");
            }

            base.WndProc(ref m);
        }
    }
}
