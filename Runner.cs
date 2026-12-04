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
            var topSessions = windows.FindAll(delegate(RemoteWindow w)
            {
                return w.IsTopLevel && w.ClassName != "#32770";
            });

            if (topSessions.Count == 0)
            {
                return PokeResult.Skipped("no Windows App or Remote Desktop session window on this desktop");
            }

            IntPtr foreground = NativeMethods.GetForegroundWindow();
            int silentSessions = 0;
            int silentInputs = 0;
            int frontCount = 0;
            int bgCount = 0;
            int minCount = 0;
            int fallbackPosted = 0;
            var pokedTitles = new List<string>();
            var nonSessionTops = new List<RemoteWindow>();
            var failedTops = new List<RemoteWindow>();

            foreach (RemoteWindow top in topSessions)
            {
                var ihChildren = windows.FindAll(delegate(RemoteWindow w)
                {
                    return w.TopHandle == top.Handle && w.IsInputHost;
                });

                if (ihChildren.Count > 0)
                {
                    bool topInFront = foreground == top.Handle && !top.IsMinimized;
                    int okHere = 0;
                    foreach (RemoteWindow ih in ihChildren)
                    {
                        bool ihForeground = topInFront && ih.IsVisible;
                        if (ClientKeeper.PostSilentKey(ih.Handle, top.Handle, (ushort)cfg.KeyValue, ihForeground))
                        {
                            okHere++;
                            silentInputs++;
                        }
                    }

                    if (okHere > 0)
                    {
                        silentSessions++;
                        if (top.IsMinimized)
                        {
                            minCount++;
                        }
                        else if (topInFront)
                        {
                            frontCount++;
                        }
                        else
                        {
                            bgCount++;
                        }

                        pokedTitles.Add("\"" + ShortTitle(top.Title) + "\"");
                    }
                    else
                    {
                        failedTops.Add(top);
                    }

                    continue;
                }

                // No IHWindowClass child under this top-level window. Check for a
                // container/ActiveX host child (e.g. an older or custom RDP shell).
                RemoteWindow containerTarget = windows.Find(delegate(RemoteWindow w)
                {
                    return w.TopHandle == top.Handle
                           && (w.IsShellContainer || string.Equals(w.ClassName, ClientKeeper.AxHostClass, StringComparison.OrdinalIgnoreCase));
                });

                if (containerTarget != null)
                {
                    if (ClientKeeper.PostKey(containerTarget.Handle, (ushort)cfg.KeyValue))
                    {
                        fallbackPosted++;
                        pokedTitles.Add("\"" + ShortTitle(top.Title) + "\"");
                    }
                    else
                    {
                        failedTops.Add(top);
                    }
                }
                else
                {
                    // Typically the Windows App hub/launcher window with no active
                    // RDP session inside. Keep track of it in case no real sessions exist.
                    nonSessionTops.Add(top);
                }
            }

            int totalDelivered = silentInputs + fallbackPosted;

            if (silentSessions > 0)
            {
                var stateParts = new List<string>();
                if (frontCount > 0) { stateParts.Add(frontCount + " front"); }
                if (bgCount > 0) { stateParts.Add(bgCount + " background"); }
                if (minCount > 0) { stateParts.Add(minCount + " minimized"); }

                string inputNote = silentInputs != silentSessions
                    ? " (" + silentInputs + " input hosts)"
                    : string.Empty;
                string states = stateParts.Count > 0 ? " [" + string.Join(", ", stateParts.ToArray()) + "]" : string.Empty;

                detail.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "silent keepalive to {0}/{1} session(s){2}{3}: {4}",
                    silentSessions,
                    silentSessions + failedTops.Count,
                    inputNote,
                    states,
                    string.Join(", ", pokedTitles.ToArray())));
            }

            if (fallbackPosted > 0)
            {
                detail.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "posted to {0} container window(s) (no IHWindowClass)",
                    fallbackPosted));
            }

            if (totalDelivered == 0 && nonSessionTops.Count > 0)
            {
                // No active RDP IHWindowClass or shell container was found. Only a
                // client launcher/hub window (or an unrecognized future layout) is open.
                return PokeResult.Skipped(string.Format(
                    CultureInfo.InvariantCulture,
                    "no active RDP session input window (saw {0} client window(s) without IHWindowClass)",
                    nonSessionTops.Count));
            }

            // Optional legacy focus-based SendInput fallback: disabled by default in v1.8+.
            // Only runs when explicitly enabled via ClientLegacyFocusFallback=1.
            bool sentInput = false;
            if (cfg.ClientLegacyFocusFallback && cfg.ClientFallbackToSendInput)
            {
                sentInput = RunLegacyFocusFallback(cfg, windows, detail);
            }

            PruneFed(windows);
            ClientKeeper.PruneLearnedWindows(windows);

            if (totalDelivered == 0 && !sentInput)
            {
                return PokeResult.Failed(detail.Count > 0
                    ? string.Join("; ", detail.ToArray())
                    : "failed to deliver keepalive to any session window");
            }

            return PokeResult.Sent(string.Join("; ", detail.ToArray()), totalDelivered > 0 ? totalDelivered : 1);
        }

        private static bool RunLegacyFocusFallback(AppConfig cfg, List<RemoteWindow> windows, List<string> detail)
        {
            bool sentInput = false;
            var sendTargets = windows.FindAll(delegate(RemoteWindow w)
            {
                return w.IsTopLevel && !w.IsMinimized && w.ClassName != "#32770";
            });
            var restoreTargets = windows.FindAll(delegate(RemoteWindow w)
            {
                return w.IsTopLevel && w.IsMinimized && w.ClassName != "#32770";
            });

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
                detail.Add("legacy SendInput delivered to " + fed.Count + "/" + sendTargets.Count + " window(s): "
                           + string.Join(", ", fed.ToArray()) + gapNote + pathNote
                           + (pulledBack > 0 ? "; foreground pulled back at " + pulledBack + " window(s)" : string.Empty));
            }
            else if (sendTargets.Count == 0)
            {
                detail.Add("legacy SendInput skipped, every session window is minimized");
            }
            else if (anyAttempted)
            {
                detail.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "legacy background injection failed everywhere, dance held while the desktop was active {0}s ago; the {1}s gap forces the dance",
                    idle, cfg.ClientMaxInputGapSeconds));
            }
            else
            {
                detail.Add("legacy SendInput held, every session window fed inside the gap");
            }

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

            return sentInput;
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
