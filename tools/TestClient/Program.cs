using System;
using System.IO;
using System.Windows.Forms;

namespace TestClient
{
    /// <summary>
    /// Stand-in for the Windows App session window. Builds as msrdc.exe, opens a window
    /// titled "Windows App", and records every key message it receives so the keepalive's
    /// client path can be tested on a machine without AVD.
    ///
    /// msrdc.exe <log path> [seconds]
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
