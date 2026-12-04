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
            var restoreTargets = windows.FindAll(delegate(RemoteWindow w) { return w.IsTopLevel && w.IsMinimized; });

            if (!cfg.ClientFallbackToSendInput)
            {
                detail.Add("SendInput disabled in config");
            }
            else
            {
                // The idle gate keeps focus changes away from an active desktop, but a
                // background session whose host counts only real input still dies on a
                // short disconnect time. ClientMaxInputGapSeconds overrides the gate once
                // a window has gone that long without real input, from us or from the
                // user working in it.
                IntPtr foreground = NativeMethods.GetForegroundWindow();
                int idle = SessionKeeper.GetIdleSeconds();
                bool idleEnough = idle < 0 || idle >= cfg.ClientFallbackIdleSeconds;
                DateTime now = DateTime.UtcNow;

                var fed = new List<string>();
                int gapFed = 0;
                int danced = 0;
                foreach (RemoteWindow target in sendTargets)
                {
                    bool alreadyFocused = foreground == target.TopHandle;
                    bool gap = GapExceeded(target.TopHandle.ToInt64(), now, cfg.ClientMaxInputGapSeconds);
                    if (!alreadyFocused && !idleEnough && !gap)
                    {
                        continue;
                    }

                    int error;
                    bool sent = ClientKeeper.SendKeyInBackground(target, (ushort)cfg.KeyValue, out error);
                    if (!sent && error == -3)
                    {
                        sent = ClientKeeper.FocusAndSendKey(target.TopHandle, (ushort)cfg.KeyValue, out error);
                        if (sent)
                        {
                            danced++;
                        }
                    }

                    if (sent)
                    {
                        sentInput = true;
                        MarkFed(target.TopHandle.ToInt64(), now);
                        fed.Add("\"" + ShortTitle(target.Title) + "\"");
                        if (gap && !alreadyFocused)
                        {
                            gapFed++;
                        }
                    }
                    else
                    {
                        detail.Add(error == -2
                            ? "focus not taken at \"" + ShortTitle(target.Title) + "\", the client kept the foreground"
                            : "SendInput failed at \"" + ShortTitle(target.Title) + "\", error " + error);
                    }
                }

                if (fed.Count > 0)
                {
                    string gapNote = gapFed > 0 ? " (" + gapFed + " gap-fed)" : string.Empty;
                    detail.Add("SendInput delivered to " + fed.Count + "/" + sendTargets.Count + " window(s): "
                               + string.Join(", ", fed.ToArray()) + gapNote
                               + (danced > 0 ? "; activation dance at " + danced + " window(s)" : string.Empty));
                }
                else if (sendTargets.Count == 0)
                {
                    detail.Add("SendInput skipped, every session window is minimized");
                }
                else
                {
                    detail.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "SendInput held, desktop active {0}s ago, background windows feed on the {1}s gap",
                        idle, cfg.ClientMaxInputGapSeconds));
                }

                // A minimized window cannot take a focus change. Restore it, send, put
                // it back, and only when its gap ran out.
                if (cfg.ClientRestoreMinimized && cfg.ClientMaxInputGapSeconds > 0)
                {
                    var restored = new List<string>();
                    foreach (RemoteWindow target in restoreTargets)
                    {
                        if (!GapExceeded(target.TopHandle.ToInt64(), now, cfg.ClientMaxInputGapSeconds))
                        {
                            continue;
                        }

                        int error;
                        if (ClientKeeper.RestoreAndSendKey(target.TopHandle, (ushort)cfg.KeyValue, out error))
                        {
                            sentInput = true;
                            MarkFed(target.TopHandle.ToInt64(), now);
                            restored.Add("\"" + ShortTitle(target.Title) + "\"");
                        }
                        else
                        {
                            detail.Add(error == -2
                                ? "focus not taken at minimized \"" + ShortTitle(target.Title) + "\", the client kept the foreground"
                                : "SendInput failed at minimized \"" + ShortTitle(target.Title) + "\", error " + error);
                        }
                    }

                    if (restored.Count > 0)
                    {
                        detail.Add("restored " + restored.Count + " minimized window(s): " + string.Join(", ", restored.ToArray()));
                    }
                }
            }

            PruneFed(windows);

            if (posted == 0 && !sentInput)
            {
                return PokeResult.Failed(string.Join("; ", detail.ToArray()));
            }

            return PokeResult.Sent(string.Join("; ", detail.ToArray()), posted);
        }

        // Last real input per top-level window handle. Drives ClientMaxInputGapSeconds:
        // a background window must not outlive its host's disconnect time without input.
        private static readonly Dictionary<long, DateTime> LastRealInput = new Dictionary<long, DateTime>();

        private static bool GapExceeded(long handle, DateTime now, int maxGapSeconds)
        {
            if (maxGapSeconds <= 0)
            {
                return false;
            }

            DateTime last;
            if (!LastRealInput.TryGetValue(handle, out last))
            {
                return true;
            }

            return (now - last).TotalSeconds >= maxGapSeconds;
        }

        private static void MarkFed(long handle, DateTime now)
        {
            LastRealInput[handle] = now;
        }

        private static void PruneFed(List<RemoteWindow> windows)
        {
            var current = new HashSet<long>();
            foreach (RemoteWindow window in windows)
            {
                current.Add(window.TopHandle.ToInt64());
            }

            var stale = new List<long>();
            foreach (KeyValuePair<long, DateTime> entry in LastRealInput)
            {
                if (!current.Contains(entry.Key))
                {
                    stale.Add(entry.Key);
                }
            }

            foreach (long handle in stale)
            {
                LastRealInput.Remove(handle);
            }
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
