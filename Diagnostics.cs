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

            bool mutexFree;
            using (var mutex = new Mutex(true, Program.MutexName, out mutexFree))
            {
                sb.AppendLine(mutexFree
                    ? "  [ok]   single-instance mutex is free"
                    : "  [info] another instance is already running");
            }

            if (mode == Modes.Client)
            {
                var windows = ClientKeeper.FindSessionWindows();
                if (windows.Count == 0)
                {
                    sb.AppendLine("  [warn] no Windows App or Remote Desktop window found");
                    sb.AppendLine("         Connect to the Cloud PC, keep the client window open, then run this again.");
                }
                else
                {
                    int posted = 0;
                    foreach (RemoteWindow window in windows)
                    {
                        bool ok = ClientKeeper.PostKey(window.Handle, (ushort)cfg.KeyValue);
                        if (ok)
                        {
                            posted++;
                        }

                        sb.AppendLine("  [" + (ok ? "ok" : "warn") + "] window: " + ClientKeeper.Describe(window));
                    }

                    sb.AppendLine(posted > 0
                        ? "  [ok]   PostMessage accepted by " + posted + " of " + windows.Count + " window(s)"
                        : "  [warn] PostMessage refused by every window, SendInput fallback is the only path");

                    RemoteWindow probe = windows.Find(delegate(RemoteWindow w) { return w.IsTopLevel && !w.IsMinimized && w.ClassName != "#32770"; });
                    if (probe != null)
                    {
                        RemoteWindow axChild = windows.Find(delegate(RemoteWindow w)
                        {
                            return w.TopHandle == probe.TopHandle && w.ClassName == ClientKeeper.AxHostClass;
                        });
                        RemoteWindow ihChild = windows.Find(delegate(RemoteWindow w)
                        {
                            return w.TopHandle == probe.TopHandle && w.ClassName == ClientKeeper.InputHostClass;
                        });
                        IntPtr learned = ClientKeeper.GetLearnedInputWindow(probe.TopHandle);
                        IntPtr preferred = learned != IntPtr.Zero
                            ? learned
                            : (ihChild == null ? IntPtr.Zero : ihChild.Handle);
                        int focusError;
                        bool inputSurface;
                        bool foregroundRestored;
                        bool ok = ClientKeeper.SendKeyInBackground(
                            probe,
                            preferred,
                            axChild == null ? IntPtr.Zero : axChild.Handle,
                            (ushort)cfg.KeyValue,
                            out focusError,
                            out inputSurface,
                            out foregroundRestored);
                        sb.AppendLine(ok && inputSurface
                            ? "  [ok]   background probe: key delivered into the session's input window, no activation"
                            : (ok
                                ? "  [warn] background probe: key delivered to the remembered focus window, not a session input window"
                                : (focusError == -3
                                    ? "  [warn] background probe: no candidate window takes focus, the activation dance remains"
                                    : "  [warn] background probe failed, error " + focusError)));
                        if (ok && foregroundRestored)
                        {
                            sb.AppendLine("  [warn] background probe: the client pulled itself to the foreground and the tool put it back");
                        }

                        AppendFocusSweep(sb, windows, probe);
                    }
                    else
                    {
                        sb.AppendLine("  [info] no visible session window available for a background probe");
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

        /// <summary>
        /// Reports which windows of a session accept keyboard focus while the
        /// session sits in the background. The one that does is where a key
        /// has to land for the session to count it, so this line names the
        /// target when the automatic choice goes wrong.
        /// </summary>
        private static void AppendFocusSweep(StringBuilder sb, List<RemoteWindow> windows, RemoteWindow session)
        {
            string[] classes = { ClientKeeper.InputHostClass, ClientKeeper.AxHostClass, "UIMainClass" };
            var parts = new List<string>();
            parts.Add(ClientKeeper.TryFocusWindow(session.TopHandle) ? "top ok" : "top refused");
            foreach (string className in classes)
            {
                RemoteWindow child = windows.Find(delegate(RemoteWindow w)
                {
                    return w.TopHandle == session.TopHandle && w.ClassName == className;
                });
                if (child == null)
                {
                    continue;
                }

                parts.Add(ClientKeeper.TryFocusWindow(child.Handle)
                    ? className + " ok"
                    : className + " refused");
            }

            sb.AppendLine("  [info] focus sweep \"" + session.Title + "\": " + string.Join(", ", parts.ToArray()));
        }

        private static void AppendWindowSummary(StringBuilder sb, List<RemoteWindow> windows)
        {
            int top = 0;
            int minimized = 0;
            int hidden = 0;
            foreach (RemoteWindow window in windows)
            {
                if (window.IsTopLevel)
                {
                    top++;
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
                "  [info] {0} window(s): {1} top-level, {2} child, {3} minimized, {4} hidden",
                windows.Count, top, windows.Count - top, minimized, hidden));

            if (top == 1)
            {
                sb.AppendLine("  [info] one top-level client window: when several sessions share it, only the");
                sb.AppendLine("         active tab receives input. Open each session in its own window when the");
                sb.AppendLine("         client offers that setting.");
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
