using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace CaffeineForWindowsApp
{
    /// <summary>
    /// Append-only log under %LOCALAPPDATA%. Rotates at 1 MB and keeps one previous file.
    /// </summary>
    internal static class Logger
    {
        private static readonly object Sync = new object();
        private static bool _debug;

        public static void Init(bool debug)
        {
            _debug = debug;
            try
            {
                AppPaths.EnsureDataDir();
                Rotate();
            }
            catch (Exception)
            {
                // Logging must never take the app down.
            }
        }

        public static void Debug(string message)
        {
            if (_debug)
            {
                Write("DEBUG", message);
            }
        }

        public static void Info(string message)
        {
            Write("INFO", message);
        }

        public static void Warn(string message)
        {
            Write("WARN", message);
        }

        public static void Error(string message)
        {
            Write("ERROR", message);
        }

        private static void Write(string level, string message)
        {
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(AppPaths.LogDir);
                    string line = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}{3}",
                        DateTime.Now, level, message, Environment.NewLine);
                    File.AppendAllText(AppPaths.LogFile, line, Encoding.UTF8);
                }
            }
            catch (Exception)
            {
            }
        }

        private static void Rotate()
        {
            var file = new FileInfo(AppPaths.LogFile);
            if (!file.Exists || file.Length < 1024 * 1024)
            {
                return;
            }

            string previous = AppPaths.LogFile + ".1";
            if (File.Exists(previous))
            {
                File.Delete(previous);
            }

            File.Move(AppPaths.LogFile, previous);
        }
    }
}
