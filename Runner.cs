using System;
using System.Collections.Generic;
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

            var detail = new List<string>();

            // Posted messages need no focus, survive a locked local desktop, and reach a
            // minimized window. Always send them first, to every window.
            int posted = 0;
            int minimizedCount = 0;
            bool sawShellContainer = false;
            foreach (RemoteWindow window in windows)
            {
                if (window.IsShellContainer)
                {
                    sawShellContainer = true;
                }

                if (window.IsMinimized)
                {
                    minimizedCount++;
                }

                if (ClientKeeper.PostKey(window.Handle, (ushort)cfg.KeyValue))
                {
                    posted++;
                }
            }

            detail.Add(string.Format(
                CultureInfo.InvariantCulture,
                "posted to {0}/{1} window(s){2}{3}",
                posted, windows.Count,
                minimizedCount > 0 ? ", " + minimizedCount + " minimized" : string.Empty,
                sawShellContainer ? ", shell container present" : ", no shell container"));

            // Second path for clients that ignore posted keys. Every non-minimized
            // window gets real input on every tick: the window in front needs no focus
            // change, the others take a brief dance that the idle gate keeps away from an
            // active desktop. Visiting one window per tick diluted the cadence to
            // interval x window count and let short lock policies fire (the 1.2.0
            // regression).
            bool sentInput = false;
            var sendTargets = windows.FindAll(delegate(RemoteWindow w) { return w.IsTopLevel && !w.IsMinimized; });

            if (!cfg.ClientFallbackToSendInput)
            {
                detail.Add("SendInput disabled in config");
            }
            else if (sendTargets.Count == 0)
            {
                detail.Add("SendInput skipped, every session window is minimized");
            }
            else
            {
                IntPtr foreground = NativeMethods.GetForegroundWindow();
                int idle = SessionKeeper.GetIdleSeconds();
                bool idleEnough = idle < 0 || idle >= cfg.ClientFallbackIdleSeconds;

                var fed = new List<string>();
                foreach (RemoteWindow target in sendTargets)
                {
                    bool alreadyFocused = foreground == target.TopHandle;
                    if (!alreadyFocused && !idleEnough)
                    {
                        continue;
                    }

                    int error;
                    if (ClientKeeper.FocusAndSendKey(target.TopHandle, (ushort)cfg.KeyValue, out error))
                    {
                        sentInput = true;
                        fed.Add("\"" + ShortTitle(target.Title) + "\"");
                    }
                    else
                    {
                        detail.Add("SendInput failed at \"" + ShortTitle(target.Title) + "\", error " + error);
                    }
                }

                if (fed.Count > 0)
                {
                    detail.Add("SendInput delivered to " + fed.Count + "/" + sendTargets.Count + " window(s): " + string.Join(", ", fed.ToArray()));
                }
                else
                {
                    detail.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "SendInput held, desktop active {0}s ago, only the window in front gets real input", idle));
                }
            }

            if (posted == 0 && !sentInput)
            {
                return PokeResult.Failed(string.Join("; ", detail.ToArray()));
            }

            return PokeResult.Sent(string.Join("; ", detail.ToArray()), posted);
        }

        private static string ShortTitle(string title)
        {
            if (string.IsNullOrEmpty(title))
            {
                return "(untitled)";
            }

            return title.Length <= 36 ? title : title.Substring(0, 36) + "...";
        }
    }
}
