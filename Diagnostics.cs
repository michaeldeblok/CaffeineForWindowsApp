using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;

namespace CaffeineForWindowsApp
{
    /// <summary>
    /// --selftest and --status. Both exist so a failed deployment on a Cloud PC can be
    /// diagnosed from a log file instead of guesswork.
    /// </summary>
    internal static class Diagnostics
    {
        public static int RunSelfTest(AppConfig cfg, string mode, string reportPath)
        {
            NativeMethods.TryAttachConsole();

            var sb = new StringBuilder();
            int failures = 0;

            sb.AppendLine("Caffeine for Windows App " + Version + " - self test");
            sb.AppendLine("Run at: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("Assembly: " + Assembly.GetExecutingAssembly().Location);
            sb.AppendLine("OS: " + Environment.OSVersion.VersionString + " (" + (Environment.Is64BitProcess ? "64-bit" : "32-bit") + " process)");
            sb.AppendLine("User: " + Environment.UserDomainName + "\\" + Environment.UserName);
            sb.AppendLine("Session name: " + Modes.SessionName);
            sb.AppendLine("Remote session: " + (Modes.IsRemoteSession() ? "yes" : "no"));
            sb.AppendLine("Mode: " + mode + " (" + Modes.Describe(mode) + ")");
            sb.AppendLine();
            sb.AppendLine("Config: " + cfg.Path);
            sb.AppendLine("  " + cfg.Describe());
            sb.AppendLine();
            sb.AppendLine("Checks:");

            try
            {
                AppPaths.EnsureDataDir();
                File.AppendAllText(Path.Combine(AppPaths.LogDir, ".probe"), "1");
                sb.AppendLine("  [ok]   data directory writable: " + AppPaths.DataDir);
            }
            catch (Exception ex)
            {
                failures++;
                sb.AppendLine("  [FAIL] data directory not writable: " + ex.Message);
            }

            if (cfg.KeepDisplayAwake)
            {
                if (SessionKeeper.KeepDisplayAwake())
                {
                    sb.AppendLine("  [ok]   SetThreadExecutionState accepted ES_DISPLAY_REQUIRED");
                }
                else
                {
                    failures++;
                    sb.AppendLine("  [FAIL] SetThreadExecutionState returned 0, error " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                }
            }

            int idle = SessionKeeper.GetIdleSeconds();
            sb.AppendLine(idle >= 0
                ? "  [ok]   GetLastInputInfo: " + idle + "s since last input"
                : "  [warn] GetLastInputInfo unavailable, idle-based skipping disabled");

            if (mode == Modes.Session || cfg.ClientLegacyFocusFallback)
            {
                int error;
                if (SessionKeeper.SendKey((ushort)cfg.KeyValue, out error))
                {
                    sb.AppendLine("  [ok]   SendInput: F15 down/up accepted");
                }
                else
                {
                    failures++;
                    sb.AppendLine("  [FAIL] SendInput error " + error);
                }
            }
            else
            {
                sb.AppendLine("  [info] SendInput probe skipped (silent IHWindowClass client mode does not use SendInput)");
            }

            bool mutexFree;
            using (var mutex = new Mutex(true, Program.MutexName, out mutexFree))
            {
                sb.AppendLine(mutexFree
                    ? "  [ok]   single-instance mutex is free"
                    : "  [info] another instance is already running");
            }

            if (mode == Modes.Client)
            {
                if (cfg.LegacyFocusConfigIgnored)
                {
                    sb.AppendLine("  [info] legacy ClientFallbackToSendInput=1 in config ignored (v1.8+ uses silent IHWindowClass delivery; set ClientLegacyFocusFallback=1 to re-enable)");
                }

                AppendRdpRegistryInfo(sb);

                var windows = ClientKeeper.FindSessionWindows();
                if (windows.Count == 0)
                {
                    sb.AppendLine("  [warn] no Windows App or Remote Desktop window found");
                    sb.AppendLine("         Connect to the Cloud PC, keep the client window open, then run this again.");
                }
                else
                {
                    IntPtr foregroundBefore = NativeMethods.GetForegroundWindow();
                    int silentOk = 0;
                    int silentTargets = 0;
                    int minimizedTargets = 0;

                    foreach (RemoteWindow window in windows)
                    {
                        if (window.IsInputHost)
                        {
                            silentTargets++;
                            if (window.IsMinimized)
                            {
                                minimizedTargets++;
                            }

                            bool isFg = foregroundBefore == window.TopHandle && !window.IsMinimized && window.IsVisible;
                            bool ok = ClientKeeper.PostSilentKey(window.Handle, window.TopHandle, (ushort)cfg.KeyValue, isFg);
                            if (ok)
                            {
                                silentOk++;
                            }

                            sb.AppendLine("  [" + (ok ? "ok]  " : "warn]") + " target: " + ClientKeeper.Describe(window));
                        }
                        else
                        {
                            sb.AppendLine("  [info] window: " + ClientKeeper.Describe(window));
                        }
                    }

                    IntPtr foregroundAfter = NativeMethods.GetForegroundWindow();
                    bool fgUnchanged = foregroundBefore == foregroundAfter;

                    if (silentTargets > 0)
                    {
                        sb.AppendLine(string.Format(
                            CultureInfo.InvariantCulture,
                            "  [{0} silent IHWindowClass keepalive: {1}/{2} target(s) accepted ({3} minimized, foreground {4})",
                            silentOk > 0 ? "ok]  " : "warn]",
                            silentOk,
                            silentTargets,
                            minimizedTargets,
                            fgUnchanged ? "unchanged" : "changed"));
                    }
                    else
                    {
                        sb.AppendLine("  [warn] no IHWindowClass input host found under any client window (connect to a Cloud PC / RDP session first)");
                    }

                    AppendWindowSummary(sb, windows);
                }
            }
            else
            {
                sb.AppendLine("  [info] session mode: no client window lookup needed");
            }

            sb.AppendLine();
            sb.AppendLine(failures == 0 ? "Result: READY" : "Result: " + failures + " check(s) failed");

            string path = string.IsNullOrEmpty(reportPath)
                ? Path.Combine(AppPaths.DataDir, "selftest.txt")
                : Path.GetFullPath(reportPath);

            try
            {
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(path, sb.ToString());
                sb.AppendLine("Report: " + path);
            }
            catch (Exception ex)
            {
                sb.AppendLine("Report not written: " + ex.Message);
            }

            Console.WriteLine(sb.ToString());
            return failures == 0 ? 0 : 1;
        }

        public static int RunStatus(AppConfig cfg, string mode)
        {
            NativeMethods.TryAttachConsole();

            int idle = SessionKeeper.GetIdleSeconds();
            var sb = new StringBuilder();
            sb.AppendLine("Caffeine for Windows App " + Version);
            sb.AppendLine("Mode: " + mode + " (" + Modes.Describe(mode) + ")");
            sb.AppendLine("Session: " + Modes.SessionName + " | remote=" + (Modes.IsRemoteSession() ? "yes" : "no"));
            sb.AppendLine("Idle: " + (idle < 0 ? "unknown" : idle + "s"));
            sb.AppendLine("Config: " + cfg.Path);
            sb.AppendLine("  " + cfg.Describe());
            sb.AppendLine("Log: " + AppPaths.LogFile);

            if (mode == Modes.Client)
            {
                AppendRdpRegistryInfo(sb);
                var windows = ClientKeeper.FindSessionWindows();
                sb.AppendLine("Client windows: " + windows.Count);
                foreach (RemoteWindow window in windows)
                {
                    sb.AppendLine("  " + ClientKeeper.Describe(window));
                }

                AppendWindowSummary(sb, windows);
            }

            Console.WriteLine(sb.ToString());
            return 0;
        }

        private static void AppendRdpRegistryInfo(StringBuilder sb)
        {
            string bgSource;
            int? bgVal = ClientKeeper.ReadRdpClientSetting("Allow Background Input", out bgSource);
            string minSource;
            int? minVal = ClientKeeper.ReadRdpClientSetting("RemoteDesktop_SuppressWhenMinimized", out minSource);

            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "  [info] RDP registry: Allow Background Input={0} ({1}), RemoteDesktop_SuppressWhenMinimized={2} ({3})",
                bgVal.HasValue ? bgVal.Value.ToString(CultureInfo.InvariantCulture) : "default(0)",
                bgSource,
                minVal.HasValue ? minVal.Value.ToString(CultureInfo.InvariantCulture) : "default(0)",
                minSource));
        }

        private static void AppendWindowSummary(StringBuilder sb, List<RemoteWindow> windows)
        {
            int top = 0;
            int inputHosts = 0;
            int minimized = 0;
            int hidden = 0;
            foreach (RemoteWindow window in windows)
            {
                if (window.IsTopLevel)
                {
                    top++;
                }

                if (window.IsInputHost)
                {
                    inputHosts++;
                }

                if (window.IsMinimized && window.IsTopLevel)
                {
                    minimized++;
                }

                if (!window.IsVisible)
                {
                    hidden++;
                }
            }

            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "  [info] {0} window(s): {1} top-level, {2} input host(s) (IHWindowClass), {3} minimized, {4} hidden",
                windows.Count, top, inputHosts, minimized, hidden));

            if (top == 1 && inputHosts > 1)
            {
                sb.AppendLine("  [info] tabbed client window detected: all " + inputHosts + " IHWindowClass input hosts are targeted silently.");
            }
            else if (top == 1 && inputHosts <= 1)
            {
                sb.AppendLine("  [info] one top-level client window: when several sessions share it as tabs and only one");
                sb.AppendLine("         IHWindowClass exists, open each session in its own window if the client offers it.");
            }
        }

        private static string Version
        {
            get
            {
                try
                {
                    return Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
                }
                catch (Exception)
                {
                    return "1.0.0";
                }
            }
        }
    }
}
