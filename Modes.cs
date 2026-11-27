using System;

namespace CaffeineForWindowsApp
{
    /// <summary>
    /// Session mode injects input inside the remote session. Client mode posts a key into
    /// the Windows App window on the local desktop. Auto picks session when the process
    /// itself runs inside an RDP/AVD/Cloud PC session.
    /// </summary>
    internal static class Modes
    {
        public const string Auto = "auto";
        public const string Session = "session";
        public const string Client = "client";

        public static string Resolve(string requested)
        {
            string mode = (requested ?? string.Empty).Trim().ToLowerInvariant();
            if (mode == Session || mode == Client)
            {
                return mode;
            }

            return IsRemoteSession() ? Session : Client;
        }

        public static bool IsRemoteSession()
        {
            try
            {
                if (NativeMethods.GetSystemMetrics(NativeMethods.SM_REMOTESESSION) != 0)
                {
                    return true;
                }
            }
            catch (Exception)
            {
            }

            string sessionName = SessionName;
            return sessionName.StartsWith("RDP-", StringComparison.OrdinalIgnoreCase);
        }

        public static string SessionName
        {
            get
            {
                string value = Environment.GetEnvironmentVariable("SESSIONNAME");
                return string.IsNullOrEmpty(value) ? "(none)" : value;
            }
        }

        public static string Describe(string mode)
        {
            if (mode == Session)
            {
                return "session mode (input injected inside this session)";
            }

            if (mode == Client)
            {
                return "client mode (key posted into the Windows App window)";
            }

            return mode;
        }
    }
}
