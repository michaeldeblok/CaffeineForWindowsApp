using System;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;

namespace CaffeineForWindowsApp
{
    /// <summary>
    /// Notification-area host. Mirrors CaffeineV2's tray behaviour: one instance, a menu,
    /// and Exit. Runs the keepalive on a WinForms timer so it lives on the UI thread and
    /// survives user switches.
    /// </summary>
    internal sealed class TrayContext : ApplicationContext
    {
        private readonly AppConfig _cfg;
        private readonly string _mode;
        private readonly NotifyIcon _notify;
        private readonly System.Windows.Forms.Timer _timer;
        private ToolStripMenuItem _statusItem;
        private ToolStripMenuItem _pauseItem;

        private bool _paused;
        private int _sentCount;
        private int _failureCount;
        private DateTime _lastRun = DateTime.MinValue;
        private DateTime _lastSent = DateTime.MinValue;
        private string _lastDetail = "not run yet";
        private PokeOutcome? _lastOutcome;

        public TrayContext(AppConfig cfg, string mode)
        {
            _cfg = cfg;
            _mode = mode;

            Logger.Init(cfg.DebugLog);
            Logger.Info("start: mode=" + mode + " " + cfg.Describe() + " config=" + cfg.Path);
            if (cfg.LegacyFocusConfigIgnored)
            {
                Logger.Info("legacy ClientFallbackToSendInput=1 ignored: v1.8+ uses silent IHWindowClass keepalive (set ClientLegacyFocusFallback=1 to re-enable)");
            }

            _notify = new NotifyIcon();
            _notify.Icon = LoadIcon();
            _notify.Visible = true;
            _notify.Text = "Caffeine for Windows App";
            _notify.ContextMenuStrip = BuildMenu();
            _notify.DoubleClick += delegate { ShowStatus(); };

            if (_mode == Modes.Session && _cfg.KeepDisplayAwake)
            {
                SessionKeeper.KeepDisplayAwake();
            }

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 3000;
            _timer.Tick += OnTick;
            _timer.Start();

            _notify.ShowBalloonTip(
                4000,
                "Caffeine is running",
                Modes.Describe(_mode) + ". Keepalive every " + _cfg.TimerIntervalSeconds + " seconds.",
                ToolTipIcon.Info);

            UpdateUi();
        }

        private ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip();

            var header = new ToolStripMenuItem("Caffeine for Windows App");
            header.Font = new Font(header.Font, FontStyle.Bold);
            header.Enabled = false;

            _statusItem = new ToolStripMenuItem("starting");
            _statusItem.Enabled = false;

            _pauseItem = new ToolStripMenuItem("Pause keepalive");
            _pauseItem.CheckOnClick = true;
            _pauseItem.CheckedChanged += delegate
            {
                _paused = _pauseItem.Checked;
                Logger.Info(_paused ? "paused" : "resumed");
                UpdateUi();
            };

            var now = new ToolStripMenuItem("Send keepalive now");
            now.Click += delegate
            {
                RunOnce(true);
                UpdateUi();
            };

            var logs = new ToolStripMenuItem("Open log folder");
            logs.Click += delegate
            {
                try
                {
                    AppPaths.EnsureDataDir();
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + AppPaths.LogDir + "\"");
                }
                catch (Exception ex)
                {
                    Logger.Warn("Could not open log folder: " + ex.Message);
                }
            };

            var about = new ToolStripMenuItem("About");
            about.Click += delegate { ShowAbout(); };

            var exit = new ToolStripMenuItem("Exit");
            exit.Click += delegate { ExitThread(); };

            menu.Items.Add(header);
            menu.Items.Add(_statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_pauseItem);
            menu.Items.Add(now);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(logs);
            menu.Items.Add(about);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exit);
            return menu;
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (_timer.Interval != _cfg.TimerIntervalSeconds * 1000)
            {
                _timer.Interval = _cfg.TimerIntervalSeconds * 1000;
            }

            if (!_paused)
            {
                RunOnce(false);
            }

            UpdateUi();
        }

        private void RunOnce(bool manual)
        {
            try
            {
                PokeResult result = Runner.Poke(_cfg, _mode);
                _lastRun = DateTime.Now;
                _lastOutcome = result.Outcome;
                _lastDetail = result.Detail;

                switch (result.Outcome)
                {
                    case PokeOutcome.Sent:
                        _sentCount++;
                        _lastSent = _lastRun;
                        _failureCount = 0;
                        Logger.Info("keepalive sent: " + result.Detail + (manual ? " (manual)" : string.Empty));
                        break;
                    case PokeOutcome.Skipped:
                        Logger.Debug("keepalive skipped: " + result.Detail);
                        break;
                    default:
                        _failureCount++;
                        Logger.Warn("keepalive failed: " + result.Detail);
                        break;
                }
            }
            catch (Exception ex)
            {
                _failureCount++;
                _lastOutcome = PokeOutcome.Failed;
                _lastDetail = ex.Message;
                Logger.Error("keepalive threw: " + ex);
            }
        }

        private void UpdateUi()
        {
            string state = _paused ? "paused" : _mode + " mode";
            string status = string.Format(
                CultureInfo.InvariantCulture,
                "{0} | sent {1} | last {2:HH:mm}",
                state, _sentCount, _lastSent == DateTime.MinValue ? _lastRun : _lastSent);

            _statusItem.Text = status;
            _notify.Text = Truncate("Caffeine: " + status, 63);

            if (_lastOutcome == PokeOutcome.Failed && _failureCount > 0)
            {
                _notify.Text = Truncate("Caffeine: last keepalive failed, see log", 63);
            }
        }

        private void ShowStatus()
        {
            string text = string.Format(
                CultureInfo.InvariantCulture,
                "Mode: {0}\r\nSession: {1}\r\nRemote session: {2}\r\n\r\n" +
                "Keepalives sent: {3}\r\nLast run: {4}\r\nLast result: {5}\r\n{6}\r\n\r\n" +
                "Interval: {7}s\r\nKey: {8}\r\nConfig: {9}\r\nLog: {10}",
                Modes.Describe(_mode),
                Modes.SessionName,
                Modes.IsRemoteSession() ? "yes" : "no",
                _sentCount,
                _lastRun == DateTime.MinValue ? "(never)" : _lastRun.ToString("yyyy-MM-dd HH:mm:ss"),
                _lastOutcome.HasValue ? _lastOutcome.Value.ToString() : "(none)",
                _lastDetail,
                _cfg.TimerIntervalSeconds,
                SessionKeeper.DescribeKey(_cfg.KeyValue),
                _cfg.Path,
                AppPaths.LogFile);

            MessageBox.Show(text, "Caffeine for Windows App", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ShowAbout()
        {
            string version = Assembly.GetExecutingAssembly().GetName().Version.ToString();
            MessageBox.Show(
                "Caffeine for Windows App " + version + "\r\n\r\n" +
                "Sends a keepalive keystroke so Azure Virtual Desktop and Windows 365 sessions " +
                "do not hit the idle timeout. Session mode injects the key inside the remote " +
                "session; client mode posts it into the Windows App window.\r\n\r\n" +
                "Config: " + _cfg.Path + "\r\n" +
                "Log: " + AppPaths.LogFile,
                "About Caffeine for Windows App",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private static Icon LoadIcon()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                foreach (string name in asm.GetManifestResourceNames())
                {
                    if (name.EndsWith("caffeine.ico", StringComparison.OrdinalIgnoreCase))
                    {
                        using (System.IO.Stream stream = asm.GetManifestResourceStream(name))
                        {
                            if (stream != null)
                            {
                                return new Icon(stream);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not load tray icon: " + ex.Message);
            }

            return SystemIcons.Application;
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= max)
            {
                return value;
            }

            return value.Substring(0, max);
        }

        protected override void ExitThreadCore()
        {
            try
            {
                _timer.Stop();
                SessionKeeper.ReleaseDisplayAwake();
                _notify.Visible = false;
                _notify.Dispose();
                Logger.Info("exit");
            }
            catch (Exception)
            {
            }

            base.ExitThreadCore();
        }
    }
}
