using System;
using System.Collections.Generic;

namespace CaffeineForWindowsApp
{
    internal sealed class Options
    {
        public bool Help;
        public bool SelfTest;
        public bool Status;
        public bool Once;
        public string ModeOverride;
        public string ConfigPath;
        public string ReportPath;

        public const string Usage =
            "Caffeine for Windows App\r\n" +
            "Keeps Azure Virtual Desktop and Windows 365 sessions from hitting the idle timeout.\r\n" +
            "\r\n" +
            "Usage:\r\n" +
            "  CaffeineForWindowsApp.exe                  run in the notification area\r\n" +
            "  CaffeineForWindowsApp.exe --once           send one keepalive and exit\r\n" +
            "  CaffeineForWindowsApp.exe --selftest       run diagnostics and write selftest.txt\r\n" +
            "  CaffeineForWindowsApp.exe --status         print mode, session and config\r\n" +
            "  CaffeineForWindowsApp.exe --mode session   force session mode\r\n" +
            "  CaffeineForWindowsApp.exe --mode client    force client mode\r\n" +
            "  CaffeineForWindowsApp.exe --config <path>  use a specific ini file\r\n" +
            "  CaffeineForWindowsApp.exe --report <path>  selftest report location\r\n" +
            "  CaffeineForWindowsApp.exe --help\r\n";

        public static Options Parse(string[] args)
        {
            var options = new Options();
            var list = new List<string>(args ?? new string[0]);

            for (int i = 0; i < list.Count; i++)
            {
                string arg = (list[i] ?? string.Empty).Trim();
                string key = arg;
                string value = null;

                int eq = arg.IndexOf('=');
                if (eq > 0)
                {
                    key = arg.Substring(0, eq);
                    value = arg.Substring(eq + 1);
                }

                switch (key.ToLowerInvariant())
                {
                    case "--help":
                    case "-h":
                    case "-?":
                    case "/?":
                        options.Help = true;
                        break;
                    case "--selftest":
                    case "-t":
                        options.SelfTest = true;
                        break;
                    case "--status":
                        options.Status = true;
                        break;
                    case "--once":
                        options.Once = true;
                        break;
                    case "--mode":
                        options.ModeOverride = value ?? Next(list, ref i, "--mode");
                        break;
                    case "--config":
                        options.ConfigPath = value ?? Next(list, ref i, "--config");
                        break;
                    case "--report":
                        options.ReportPath = value ?? Next(list, ref i, "--report");
                        break;
                    default:
                        throw new ArgumentException("Unknown argument: " + arg);
                }
            }

            if (!string.IsNullOrEmpty(options.ModeOverride))
            {
                string mode = options.ModeOverride.Trim().ToLowerInvariant();
                if (mode != Modes.Auto && mode != Modes.Session && mode != Modes.Client)
                {
                    throw new ArgumentException("--mode must be auto, session or client");
                }

                options.ModeOverride = mode;
            }

            return options;
        }

        private static string Next(List<string> args, ref int index, string name)
        {
            if (index + 1 >= args.Count)
            {
                throw new ArgumentException(name + " needs a value");
            }

            index++;
            return args[index];
        }
    }
}
