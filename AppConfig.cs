using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CaffeineForWindowsApp
{
    /// <summary>
    /// Flat ini-style config kept next to the exe, the same shape as CaffeineV2's
    /// .exe.config: a key code and an interval. Extra keys are documented in the README.
    /// </summary>
    internal sealed class AppConfig
    {
        public const int DefaultKeyValue = 126;          // VK_F15, the invisible key CaffeineV2 uses
        public const int DefaultIntervalSeconds = 120;
        public const string DefaultMode = "auto";

        public int KeyValue = DefaultKeyValue;
        public int TimerIntervalSeconds = DefaultIntervalSeconds;
        public string Mode = DefaultMode;
        public int SkipWhenActiveSeconds;
        public bool KeepDisplayAwake = true;
        public bool ClientFallbackToSendInput = true;
        public int ClientFallbackIdleSeconds = 60;
        public int ClientMaxInputGapSeconds = 180;
        public bool ClientRestoreMinimized = true;
        public bool ClientBackgroundInjection = true;
        public bool DebugLog;

        public string Path { get; private set; }

        public static string ResolvePath(string explicitPath)
        {
            if (!string.IsNullOrEmpty(explicitPath))
            {
                return System.IO.Path.GetFullPath(explicitPath);
            }

            string besideExe = System.IO.Path.Combine(AppPaths.InstallDir, "CaffeineForWindowsApp.ini");
            if (File.Exists(besideExe))
            {
                return besideExe;
            }

            string inData = System.IO.Path.Combine(AppPaths.DataDir, "CaffeineForWindowsApp.ini");
            if (File.Exists(inData))
            {
                return inData;
            }

            return AppPaths.CanWrite(AppPaths.InstallDir) ? besideExe : inData;
        }

        public static AppConfig Load(string explicitPath)
        {
            var cfg = new AppConfig();
            cfg.Path = ResolvePath(explicitPath);

            if (!File.Exists(cfg.Path))
            {
                cfg.Save();
                return cfg;
            }

            foreach (string rawLine in File.ReadAllLines(cfg.Path))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";") || line.StartsWith("["))
                {
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();

                switch (key.ToLowerInvariant())
                {
                    case "keyvalue":
                        cfg.KeyValue = ParseInt(value, cfg.KeyValue);
                        break;
                    case "timerintervalseconds":
                        cfg.TimerIntervalSeconds = ParseInt(value, cfg.TimerIntervalSeconds);
                        break;
                    case "mode":
                        cfg.Mode = value.ToLowerInvariant();
                        break;
                    case "skipwhenactiveseconds":
                        cfg.SkipWhenActiveSeconds = ParseInt(value, cfg.SkipWhenActiveSeconds);
                        break;
                    case "keepdisplayawake":
                        cfg.KeepDisplayAwake = ParseBool(value, cfg.KeepDisplayAwake);
                        break;
                    case "clientfallbacktosendinput":
                        cfg.ClientFallbackToSendInput = ParseBool(value, cfg.ClientFallbackToSendInput);
                        break;
                    case "clientfallbackidleseconds":
                        cfg.ClientFallbackIdleSeconds = ParseInt(value, cfg.ClientFallbackIdleSeconds);
                        break;
                    case "clientmaxinputgapseconds":
                        cfg.ClientMaxInputGapSeconds = ParseInt(value, cfg.ClientMaxInputGapSeconds);
                        break;
                    case "clientrestoreminimized":
                        cfg.ClientRestoreMinimized = ParseBool(value, cfg.ClientRestoreMinimized);
                        break;
                    case "clientbackgroundinjection":
                        cfg.ClientBackgroundInjection = ParseBool(value, cfg.ClientBackgroundInjection);
                        break;
                    case "debuglog":
                        cfg.DebugLog = ParseBool(value, cfg.DebugLog);
                        break;
                }
            }

            cfg.Normalize();
            return cfg;
        }

        public void Normalize()
        {
            if (KeyValue < 1 || KeyValue > 254)
            {
                KeyValue = DefaultKeyValue;
            }

            if (TimerIntervalSeconds < 15)
            {
                TimerIntervalSeconds = 15;
            }

            if (SkipWhenActiveSeconds < 0)
            {
                SkipWhenActiveSeconds = 0;
            }

            if (ClientFallbackIdleSeconds < 0)
            {
                ClientFallbackIdleSeconds = 0;
            }

            if (ClientMaxInputGapSeconds < 0)
            {
                ClientMaxInputGapSeconds = 0;
            }

            string mode = (Mode ?? string.Empty).Trim().ToLowerInvariant();
            if (mode != Modes.Session && mode != Modes.Client && mode != Modes.Auto)
            {
                mode = DefaultMode;
            }

            Mode = mode;
        }

        public void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Caffeine for Windows App");
            sb.AppendLine("# Applies on the next start. Key codes are Windows virtual-key codes: 126 = F15.");
            sb.AppendLine();
            sb.AppendLine("# Virtual-key code injected into the session.");
            sb.AppendLine("KeyValue=" + KeyValue.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("# Seconds between keepalives.");
            sb.AppendLine("TimerIntervalSeconds=" + TimerIntervalSeconds.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("# auto: session mode inside an RDP/AVD/Cloud PC session, client mode on a local desktop.");
            sb.AppendLine("# session: inject input inside the remote session (recommended, works regardless of client).");
            sb.AppendLine("# client: post the key into the Windows App window from the local desktop.");
            sb.AppendLine("Mode=" + Mode);
            sb.AppendLine();
            sb.AppendLine("# Skip a keepalive when the user produced input more recently than this many seconds.");
            sb.AppendLine("# 0 keeps the original CaffeineV2 behaviour and pokes on every interval.");
            sb.AppendLine("SkipWhenActiveSeconds=" + SkipWhenActiveSeconds.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("# Keep the session display awake with SetThreadExecutionState. 1 or 0.");
            sb.AppendLine("KeepDisplayAwake=" + (KeepDisplayAwake ? "1" : "0"));
            sb.AppendLine();
            sb.AppendLine("# Client mode only: fall back to SendInput (brief focus change) when posting the");
            sb.AppendLine("# key to the Windows App window is not enough. 1 or 0.");
            sb.AppendLine("ClientFallbackToSendInput=" + (ClientFallbackToSendInput ? "1" : "0"));
            sb.AppendLine();
            sb.AppendLine("# Seconds the local desktop must be idle before the SendInput fallback may take");
            sb.AppendLine("# focus. 0 takes focus on every tick. The fallback never runs while the session");
            sb.AppendLine("# window is minimized or already in front.");
            sb.AppendLine("ClientFallbackIdleSeconds=" + ClientFallbackIdleSeconds.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("# Seconds between real-input injections into a background session window,");
            sb.AppendLine("# rounded up to the tick. Hosts with a short disconnect time need this");
            sb.AppendLine("# below their policy. 0 silences background injection entirely,");
            sb.AppendLine("# leaving posted keys only.");
            sb.AppendLine("ClientMaxInputGapSeconds=" + ClientMaxInputGapSeconds.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("# Restore a minimized session window briefly when its gap runs out, then");
            sb.AppendLine("# minimize it again. 1 or 0.");
            sb.AppendLine("ClientRestoreMinimized=" + (ClientRestoreMinimized ? "1" : "0"));
            sb.AppendLine();
            sb.AppendLine("# Inject the key into the session's input window without activating it,");
            sb.AppendLine("# once per gap period. 0 falls back to the visible activation dance. 1 or 0.");
            sb.AppendLine("ClientBackgroundInjection=" + (ClientBackgroundInjection ? "1" : "0"));
            sb.AppendLine();
            sb.AppendLine("# Verbose per-tick logging. 1 or 0.");
            sb.AppendLine("DebugLog=" + (DebugLog ? "1" : "0"));

            try
            {
                File.WriteAllText(Path, sb.ToString());
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not write config to " + Path + ": " + ex.Message);
            }
        }

        public string Describe()
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "KeyValue={0} Interval={1}s Mode={2} SkipWhenActive={3}s KeepDisplayAwake={4} ClientFallback={5} ClientFallbackIdle={6}s Gap={7}s RestoreMin={8} BgInj={9}",
                KeyValue, TimerIntervalSeconds, Mode, SkipWhenActiveSeconds,
                KeepDisplayAwake ? 1 : 0, ClientFallbackToSendInput ? 1 : 0, ClientFallbackIdleSeconds,
                ClientMaxInputGapSeconds, ClientRestoreMinimized ? 1 : 0, ClientBackgroundInjection ? 1 : 0);
        }

        private static int ParseInt(string value, int fallback)
        {
            int parsed;
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? parsed : fallback;
        }

        private static bool ParseBool(string value, bool fallback)
        {
            string v = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (v == "1" || v == "true" || v == "yes" || v == "on")
            {
                return true;
            }

            if (v == "0" || v == "false" || v == "no" || v == "off")
            {
                return false;
            }

            return fallback;
        }
    }

    internal static class AppPaths
    {
        public static string InstallDir
        {
            get { return System.IO.Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath); }
        }

        public static string DataDir
        {
            get
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return System.IO.Path.Combine(root, "CaffeineForWindowsApp");
            }
        }

        public static string LogDir
        {
            get { return System.IO.Path.Combine(DataDir, "logs"); }
        }

        public static string LogFile
        {
            get { return System.IO.Path.Combine(LogDir, "caffeine.log"); }
        }

        public static bool CanWrite(string dir)
        {
            try
            {
                string probe = System.IO.Path.Combine(dir, ".caffeine-write-probe");
                File.WriteAllText(probe, "1");
                File.Delete(probe);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void EnsureDataDir()
        {
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(LogDir);
        }
    }
}
