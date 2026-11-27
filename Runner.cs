using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CaffeineForWindowsApp
{
    internal enum PokeOutcome
    {
        Sent,
        Skipped,
        Failed
    }

    internal sealed class PokeResult
    {
        public PokeOutcome Outcome;
        public string Detail = string.Empty;
        public int Targets;

        public static PokeResult Sent(string detail, int targets)
        {
            return new PokeResult { Outcome = PokeOutcome.Sent, Detail = detail, Targets = targets };
        }

        public static PokeResult Skipped(string detail)
        {
            return new PokeResult { Outcome = PokeOutcome.Skipped, Detail = detail };
        }

        public static PokeResult Failed(string detail)
        {
            return new PokeResult { Outcome = PokeOutcome.Failed, Detail = detail };
        }

        public override string ToString()
        {
            return Outcome + ": " + Detail;
        }
    }

    internal static class Runner
    {
        public static PokeResult Poke(AppConfig cfg, string mode)
        {
            if (mode == Modes.Session)
            {
                return PokeSession(cfg);
            }

            return PokeClient(cfg);
        }

        private static PokeResult PokeSession(AppConfig cfg)
        {
            if (cfg.KeepDisplayAwake)
            {
                SessionKeeper.KeepDisplayAwake();
            }

            int idle = SessionKeeper.GetIdleSeconds();
            if (cfg.SkipWhenActiveSeconds > 0 && idle >= 0 && idle < cfg.SkipWhenActiveSeconds)
            {
                return PokeResult.Skipped(string.Format(
                    CultureInfo.InvariantCulture,
                    "session active, {0}s since last input", idle));
            }

            int error;
            bool ok = SessionKeeper.SendKey((ushort)cfg.KeyValue, out error);
            if (!ok)
            {
                return PokeResult.Failed("SendInput failed, win32 error " + error);
            }

            // Prove the injection moved the session's input clock. If it did not, the
            // host's idle policy will still fire even though SendInput returned success.
            int after = SessionKeeper.GetIdleSeconds();
            string idleText = idle < 0 ? "idle unknown" : string.Format(CultureInfo.InvariantCulture, "was idle {0}s", idle);
            string verify = after < 0
                ? "verification unavailable"
                : (after <= 3 ? "idle timer reset" : "idle timer still reads " + after + "s");

            if (after > 3)
            {
                Logger.Warn("SendInput accepted but the idle timer did not reset (reads " + after + "s)");
            }

            return PokeResult.Sent("input injected into this session (" + idleText + ", " + verify + ")", 1);
        }

        private static PokeResult PokeClient(AppConfig cfg)
        {
            var windows = ClientKeeper.FindSessionWindows();
            if (windows.Count == 0)
            {
                return PokeResult.Skipped("no Windows App or Remote Desktop session window on this desktop");
            }

            int posted = 0;
            bool sawShellContainer = false;
            foreach (RemoteWindow window in windows)
            {
                if (window.IsShellContainer)
                {
                    sawShellContainer = true;
                }

                if (ClientKeeper.PostKey(window.Handle, (ushort)cfg.KeyValue))
                {
                    posted++;
                }
            }

            if (posted > 0 && sawShellContainer)
            {
                return PokeResult.Sent("key posted to " + posted + " session window(s)", posted);
            }

            if (cfg.ClientFallbackToSendInput)
            {
                int idle = SessionKeeper.GetIdleSeconds();
                bool localIdle = idle < 0 || idle >= 60;
                if (localIdle)
                {
                    int error;
                    if (ClientKeeper.FocusAndSendKey(windows[0].Handle, (ushort)cfg.KeyValue, out error))
                    {
                        return PokeResult.Sent("SendInput fallback used, key sent to " + windows[0].Process, 1);
                    }

                    return PokeResult.Failed("SendInput fallback failed, win32 error " + error);
                }

                return PokeResult.Skipped(string.Format(
                    CultureInfo.InvariantCulture,
                    "posted to {0} window(s), no shell container, desktop active {1}s ago", posted, idle));
            }

            return posted > 0
                ? PokeResult.Sent("key posted to " + posted + " window(s)", posted)
                : PokeResult.Failed("PostMessage failed on every candidate window");
        }
    }
}
