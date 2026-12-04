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
                    // Count minimized sessions, not their off-screen children.
                    if (window.IsTopLevel)
                    {
                        minimizedCount++;
                    }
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

            // Second path for clients that ignore posted keys. Background
            // injection lands the key in the session's RDP input window without
            // activating anything, so it runs on every tick. The activation
            // dance stays behind the idle and gap gates: it is visible, and a
            // lock policy can beat a held dance. Dialogs the client opens
            // (#32770) are neither fed nor restored.
            bool sentInput = false;
            var sendTargets = windows.FindAll(delegate(RemoteWindow w)
            {
                return w.IsTopLevel && !w.IsMinimized && w.ClassName != "#32770";
            });
            var restoreTargets = windows.FindAll(delegate(RemoteWindow w)
            {
                return w.IsTopLevel && w.IsMinimized && w.ClassName != "#32770";
            });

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
                int inputWindowFed = 0;
                int frontFed = 0;
                int viaFocusWindow = 0;
                int pulledBack = 0;
                bool anyAttempted = false;

                // One burst per gap period: when any background window goes
                // due, every background window is injected on the same tick,
                // so the flash lands once per period instead of dribbling one
                // window at a time across neighboring ticks.
                bool anyGapDue = false;
                foreach (RemoteWindow t in sendTargets)
                {
                    if (GapExceeded(t.TopHandle.ToInt64(), now, cfg.ClientMaxInputGapSeconds))
                    {
                        anyGapDue = true;
                        break;
                    }
                }
                foreach (RemoteWindow target in sendTargets)
                {
                    bool alreadyFocused = foreground == target.TopHandle;
                    bool gap = GapExceeded(target.TopHandle.ToInt64(), now, cfg.ClientMaxInputGapSeconds);

                    // The session's RDP input surface: the child window the
                    // client translates keyboard input into session input with.
                    // A key focused anywhere else in the client's window tree
                    // can be eaten by the XAML shell, so only an ax-host
                    // delivery counts as real input and resets the gap clock.
                    RemoteWindow axChild = windows.Find(delegate(RemoteWindow w)
                    {
                        return w.TopHandle == target.TopHandle && w.ClassName == ClientKeeper.AxHostClass;
                    });

                    int error = 0;
                    bool sent = false;
                    bool realInput = false;
                    bool attempted = false;

                    if (alreadyFocused)
                    {
                        // The session in front takes a direct key. No window
                        // changes focus, so no attach and no dance are needed.
                        if (SessionKeeper.SendKey((ushort)cfg.KeyValue, out error))
                        {
                            sent = true;
                            realInput = true;
                            frontFed++;
                            ClientKeeper.LearnInputWindow(target.TopHandle);
                        }
                    }
                    else if (cfg.ClientBackgroundInjection && (gap || anyGapDue))
                    {
                        // One burst per gap period, not one injection per tick:
                        // a background client reacts to a key with a taskbar
                        // flash, and the host only needs input inside the
                        // disconnect policy. The gap clock is the cadence, and
                        // 0 silences background injection entirely.
                        // Preferred focus target: the window the session itself
                        // uses for typing when it is in front, then the input
                        // host child. Either is a session input surface; the
                        // ActiveX container is a further fallback, and the
                        // remembered focus window can sit in the XAML shell.
                        IntPtr learned = ClientKeeper.GetLearnedInputWindow(target.TopHandle);
                        RemoteWindow ihChild = windows.Find(delegate(RemoteWindow w)
                        {
                            return w.TopHandle == target.TopHandle && w.ClassName == ClientKeeper.InputHostClass;
                        });
                        IntPtr preferred = learned != IntPtr.Zero
                            ? learned
                            : (ihChild == null ? IntPtr.Zero : ihChild.Handle);

                        bool inputSurface;
                        bool foregroundRestored;
                        attempted = true;
                        anyAttempted = true;
                        sent = ClientKeeper.SendKeyInBackground(
                            target,
                            preferred,
                            axChild == null ? IntPtr.Zero : axChild.Handle,
                            (ushort)cfg.KeyValue,
                            out error,
                            out inputSurface,
                            out foregroundRestored);
                        if (foregroundRestored)
                        {
                            pulledBack++;
                        }

                        if (sent && inputSurface)
                        {
                            realInput = true;
                            inputWindowFed++;
                        }
                        else if (sent)
                        {
                            viaFocusWindow++;
                        }
                    }

                    if (!sent && !alreadyFocused && (idleEnough || gap))
                    {
                        attempted = true;
                        anyAttempted = true;
                        sent = ClientKeeper.FocusAndSendKey(target.TopHandle, (ushort)cfg.KeyValue, out error);
                        if (sent)
                        {
                            realInput = true;
                            danced++;
                            // The activation just put the session's own input
                            // window in focus: remember it so the next tick
                            // can background-inject there without a dance.
                            ClientKeeper.LearnInputWindow(target.TopHandle);
                        }
                    }

                    if (sent)
                    {
                        sentInput = true;
                        fed.Add("\"" + ShortTitle(target.Title) + "\"");
                        if (gap && !alreadyFocused)
                        {
                            gapFed++;
                        }

                        if (realInput)
                        {
                            MarkFed(target.TopHandle.ToInt64(), now);
                        }
                    }
                    else if (attempted)
                    {
                        detail.Add(error == -2
                            ? "focus not taken at \"" + ShortTitle(target.Title) + "\", the client kept the foreground"
                            : "SendInput failed at \"" + ShortTitle(target.Title) + "\", error " + error);
                    }
                }

                if (fed.Count > 0)
                {
                    string gapNote = gapFed > 0 ? " (" + gapFed + " gap-fed)" : string.Empty;
                    string pathNote = frontFed > 0 || inputWindowFed > 0 || viaFocusWindow > 0 || danced > 0
                        ? " [" + frontFed + " front"
                          + (inputWindowFed > 0 ? ", " + inputWindowFed + " input-window" : string.Empty)
                          + (viaFocusWindow > 0 ? ", " + viaFocusWindow + " focus-window" : string.Empty)
                          + (danced > 0 ? ", " + danced + " dance" : string.Empty)
                          + "]"
                        : string.Empty;
                    detail.Add("SendInput delivered to " + fed.Count + "/" + sendTargets.Count + " window(s): "
                               + string.Join(", ", fed.ToArray()) + gapNote + pathNote
                               + (pulledBack > 0 ? "; foreground pulled back at " + pulledBack + " window(s)" : string.Empty));
                }
                else if (sendTargets.Count == 0)
                {
                    detail.Add("SendInput skipped, every session window is minimized");
                }
                else if (anyAttempted)
                {
                    detail.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "background injection failed everywhere, dance held while the desktop was active {0}s ago; the {1}s gap forces the dance",
                        idle, cfg.ClientMaxInputGapSeconds));
                }
                else
                {
                    detail.Add("real input held, every session window fed inside the gap");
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
                            ClientKeeper.LearnInputWindow(target.TopHandle);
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
            ClientKeeper.PruneLearnedWindows(windows);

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
