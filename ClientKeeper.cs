using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace CaffeineForWindowsApp
{
    internal sealed class RemoteWindow
    {
        public IntPtr Handle;
        public IntPtr TopHandle;
        public string Process = string.Empty;
        public string ClassName = string.Empty;
        public string Title = string.Empty;
        public bool IsShellContainer;
        public bool IsInputHost;
        public bool IsTopLevel;
        public bool IsMinimized;
        public bool IsVisible = true;
    }

    /// <summary>
    /// Client mode: find the Windows App / Remote Desktop session windows on the local
    /// desktop and post a key message into them. The RDP client turns that message into a
    /// keyboard event on the session host, so the host's idle timer resets without a
    /// focus change and without anything running inside the session.
    ///
    /// Discovery is process-based rather than class-based. The Windows App ships as an
    /// MSIX package that hosts the RDP ActiveX (rdclientax.dll) inside its own window
    /// tree, and the container class is not guaranteed across builds, so every visible
    /// window of a known client process is a candidate, children included.
    /// </summary>
    internal static class ClientKeeper
    {
        internal const string AxHostClass = "TscShellAxHostClass";
        internal const string InputHostClass = "IHWindowClass";

        private static readonly Dictionary<long, IntPtr> LearnedInputWindows = new Dictionary<long, IntPtr>();

        private static readonly HashSet<string> ClientProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "msrdc",
            "mstsc",
            "windowsapp",
            "windows app",
            "rdclient",
            "remote desktop",
            "msrdc_canary",
            "avdclient"
        };

        public static List<RemoteWindow> FindSessionWindows()
        {
            var found = new List<RemoteWindow>();
            var seen = new HashSet<long>();
            var tops = new List<RemoteWindow>();

            try
            {
                NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    RemoteWindow window;
                    if (TryDescribe(hWnd, IntPtr.Zero, out window) && seen.Add(window.Handle.ToInt64()))
                    {
                        tops.Add(window);
                    }

                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Logger.Warn("EnumWindows failed: " + ex.Message);
            }

            found.AddRange(tops);

            foreach (RemoteWindow top in tops)
            {
                try
                {
                    NativeMethods.EnumChildWindows(top.Handle, delegate(IntPtr hWnd, IntPtr lParam)
                    {
                        RemoteWindow child;
                        if (TryDescribe(hWnd, top.Handle, out child) && seen.Add(child.Handle.ToInt64()))
                        {
                            found.Add(child);
                        }

                        return true;
                    }, IntPtr.Zero);
                }
                catch (Exception ex)
                {
                    Logger.Warn("EnumChildWindows failed for 0x" + top.Handle.ToInt64().ToString("X") + ": " + ex.Message);
                }
            }

            found.Sort(delegate(RemoteWindow a, RemoteWindow b)
            {
                if (a.IsInputHost != b.IsInputHost)
                {
                    return a.IsInputHost ? -1 : 1;
                }

                if (a.IsShellContainer != b.IsShellContainer)
                {
                    return a.IsShellContainer ? -1 : 1;
                }

                if (a.IsTopLevel != b.IsTopLevel)
                {
                    return a.IsTopLevel ? -1 : 1;
                }

                return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            });

            return found;
        }

        private static bool TryDescribe(IntPtr hWnd, IntPtr topHandle, out RemoteWindow window)
        {
            window = null;

            string className = GetClassName(hWnd);
            bool isShellContainer = string.Equals(className, "TscShellContainerClass", StringComparison.OrdinalIgnoreCase);
            bool isInputHost = string.Equals(className, InputHostClass, StringComparison.OrdinalIgnoreCase);
            bool isTopLevel = topHandle == IntPtr.Zero;
            IntPtr top = isTopLevel ? hWnd : topHandle;
            bool iconic = NativeMethods.IsIconic(top);
            bool visible = NativeMethods.IsWindowVisible(hWnd);

            // A top-level session window must be visible. Children may be hidden: a
            // tabbed client keeps one RDP control per session and shows only the active
            // one, and a posted key still reaches a hidden IHWindowClass or container.
            if (!visible && (isTopLevel || (!isShellContainer && !isInputHost)))
            {
                return false;
            }

            // GetWindowRect on a minimized window reports the off-screen -32000
            // placement, so the size gate only applies to windows that are visible and
            // not minimized. Dropping this check lost every minimized session window.
            if (visible && !iconic)
            {
                NativeMethods.RECT rect;
                if (NativeMethods.GetWindowRect(hWnd, out rect))
                {
                    int width = rect.Right - rect.Left;
                    int height = rect.Bottom - rect.Top;
                    int minimum = (isShellContainer || isInputHost) ? 50 : 120;
                    if (width < minimum || height < minimum)
                    {
                        return false;
                    }
                }
                else if (!isShellContainer && !isInputHost)
                {
                    return false;
                }
            }

            uint pid;
            NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
            if (pid == 0)
            {
                return false;
            }

            string processName;
            try
            {
                processName = Process.GetProcessById((int)pid).ProcessName;
            }
            catch (Exception)
            {
                return false;
            }

            if (!isShellContainer && !ClientProcesses.Contains(processName))
            {
                return false;
            }

            window = new RemoteWindow
            {
                Handle = hWnd,
                TopHandle = top,
                Process = processName,
                ClassName = className,
                Title = GetWindowText(top),
                IsShellContainer = isShellContainer,
                IsInputHost = isInputHost,
                IsTopLevel = isTopLevel,
                IsMinimized = iconic,
                IsVisible = visible
            };
            return true;
        }

        internal static uint GetScanCode(ushort virtualKey)
        {
            uint scan = NativeMethods.MapVirtualKey(virtualKey, NativeMethods.MAPVK_VK_TO_VSC);
            if (scan == 0 && virtualKey >= 0x7C && virtualKey <= 0x87)
            {
                // Standard AT/PS2 scan codes for F13..F24 (0x64..0x6F; F15 = 0x66).
                // Some keyboard layouts return 0 from MapVirtualKey for F13-F24.
                scan = (uint)(0x64 + (virtualKey - 0x7C));
            }

            return scan;
        }

        private static IntPtr BuildKeyLParam(uint scan, bool keyUp)
        {
            uint value = 0x00000001u | ((scan & 0xFFu) << 16);
            if (keyUp)
            {
                value |= 0xC0000000u;
            }

            return IntPtr.Size == 4
                ? (IntPtr)unchecked((int)value)
                : (IntPtr)(long)value;
        }

        public static bool PostKey(IntPtr hWnd, ushort virtualKey)
        {
            uint scan = GetScanCode(virtualKey);
            IntPtr down = BuildKeyLParam(scan, false);
            IntPtr up = BuildKeyLParam(scan, true);

            bool okDown = NativeMethods.PostMessage(hWnd, NativeMethods.WM_KEYDOWN, (IntPtr)virtualKey, down);
            bool okUp = NativeMethods.PostMessage(hWnd, NativeMethods.WM_KEYUP, (IntPtr)virtualKey, up);
            return okDown && okUp;
        }

        /// <summary>
        /// Silent keepalive for an RDP input window (IHWindowClass).
        ///
        /// Both rdclientax.dll (Windows App / msrdc.exe) and mstscax.dll (mstsc.exe)
        /// suspend their internal input manager (CIM) on WM_KILLFOCUS unless
        /// "Allow Background Input" is enabled in the registry. Posting WM_KEYDOWN
        /// directly while CIM is suspended drops the key (no RDP input PDU is sent)
        /// and triggers FlashWindow + MessageBeep.
        ///
        /// Posting WM_SETFOCUS directly to IHWindowClass resumes CIM inside the
        /// window procedure without calling Win32 SetFocus, SetForegroundWindow, or
        /// ShowWindow: no window activates, no focus moves, no minimized window
        /// restores, and the client's foreground-gated hooks (keybd_event sync,
        /// Raw Input, LL keyboard hook) see GetForegroundWindow() != topLevel and
        /// do nothing. WM_KEYDOWN/WM_KEYUP then enqueue the key into the active CIM
        /// batch, and WM_KILLFOCUS flushes that batch over the RDP wire before
        /// suspending CIM back to its resting state.
        ///
        /// When the session window is already in front, CIM is already active, so
        /// only WM_KEYDOWN/WM_KEYUP are posted.
        /// </summary>
        public static bool PostSilentKey(IntPtr inputHwnd, IntPtr topHandle, ushort virtualKey, bool isForeground)
        {
            uint scan = GetScanCode(virtualKey);
            IntPtr down = BuildKeyLParam(scan, false);
            IntPtr up = BuildKeyLParam(scan, true);

            if (isForeground)
            {
                bool okDownFg = NativeMethods.PostMessage(inputHwnd, NativeMethods.WM_KEYDOWN, (IntPtr)virtualKey, down);
                bool okUpFg = NativeMethods.PostMessage(inputHwnd, NativeMethods.WM_KEYUP, (IntPtr)virtualKey, up);
                return okDownFg && okUpFg;
            }

            bool okFocus = NativeMethods.PostMessage(inputHwnd, NativeMethods.WM_SETFOCUS, IntPtr.Zero, IntPtr.Zero);
            bool okDown = NativeMethods.PostMessage(inputHwnd, NativeMethods.WM_KEYDOWN, (IntPtr)virtualKey, down);
            bool okUp = NativeMethods.PostMessage(inputHwnd, NativeMethods.WM_KEYUP, (IntPtr)virtualKey, up);

            // Re-check foreground right before WM_KILLFOCUS so we never disturb focus
            // if the user clicked into this session during the microsecond above.
            if (NativeMethods.GetForegroundWindow() != topHandle)
            {
                NativeMethods.PostMessage(inputHwnd, NativeMethods.WM_KILLFOCUS, IntPtr.Zero, IntPtr.Zero);
            }

            return okFocus && okDown && okUp;
        }

        /// <summary>
        /// Reads a DWORD from HKCU/HKLM Software\Microsoft\Terminal Server Client
        /// for diagnostics (e.g., "Allow Background Input" and
        /// "RemoteDesktop_SuppressWhenMinimized"). Never writes to the registry.
        /// </summary>
        public static int? ReadRdpClientSetting(string valueName, out string source)
        {
            source = "not set";
            const string subKey = @"Software\Microsoft\Terminal Server Client";
            try
            {
                using (RegistryKey hkcu = Registry.CurrentUser.OpenSubKey(subKey, false))
                {
                    object val = hkcu == null ? null : hkcu.GetValue(valueName);
                    if (val is int)
                    {
                        source = "HKCU";
                        return (int)val;
                    }
                }
            }
            catch (Exception)
            {
            }

            try
            {
                using (RegistryKey hklm = Registry.LocalMachine.OpenSubKey(subKey, false))
                {
                    object val = hklm == null ? null : hklm.GetValue(valueName);
                    if (val is int)
                    {
                        source = "HKLM";
                        return (int)val;
                    }
                }
            }
            catch (Exception)
            {
            }

            return null;
        }

        /// <summary>
        /// Background injection: attaches the input queues of this thread, the
        /// foreground thread and every candidate's thread, then moves keyboard
        /// focus onto the session's input window without activating it and
        /// sends the key. No window comes to the front, flashes in the taskbar,
        /// or gets restored afterwards.
        /// Candidates go best-first: the window learned while the session was
        /// in front (where the dance's own keys land), the input host child,
        /// the ActiveX host child, the remembered focus window, the top-level.
        /// The ActiveX container is not focusable on some builds and the
        /// remembered focus window can sit in the XAML shell, so the first
        /// candidate that takes the focus gets the key. inputSurface reports
        /// whether that candidate is a session input window, which is the only
        /// delivery that counts as real input. Returns false with win32Error
        /// -3 when no candidate takes focus, so the caller can fall back to
        /// the activation dance.
        /// </summary>
        public static bool SendKeyInBackground(RemoteWindow window, IntPtr preferred, IntPtr axHostChild, ushort virtualKey, out int win32Error, out bool inputSurface, out bool foregroundRestored)
        {
            win32Error = 0;
            inputSurface = false;
            foregroundRestored = false;
            IntPtr topLevel = window.TopHandle;
            uint targetPid;
            uint targetThread = NativeMethods.GetWindowThreadProcessId(topLevel, out targetPid);
            uint currentThread = NativeMethods.GetCurrentThreadId();
            IntPtr foreground = NativeMethods.GetForegroundWindow();
            uint foregroundPid;
            uint foregroundThread = foreground == IntPtr.Zero
                ? 0
                : NativeMethods.GetWindowThreadProcessId(foreground, out foregroundPid);

            var candidates = new List<IntPtr>();
            AddCandidate(candidates, preferred);
            AddCandidate(candidates, axHostChild);
            IntPtr remembered = IntPtr.Zero;
            try
            {
                var info = new NativeMethods.GUITHREADINFO();
                info.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(NativeMethods.GUITHREADINFO));
                if (NativeMethods.GetGUIThreadInfo(targetThread, ref info))
                {
                    remembered = info.hwndFocus;
                }
            }
            catch (Exception)
            {
            }

            AddCandidate(candidates, remembered);
            AddCandidate(candidates, topLevel);

            // SetFocus only reaches a window whose thread's queue is attached
            // to the caller, and a window tree can span several threads, so
            // attach to every thread involved.
            var attached = new List<uint>();
            var threads = new List<uint> { foregroundThread, targetThread };
            foreach (IntPtr candidate in candidates)
            {
                uint pid;
                threads.Add(NativeMethods.GetWindowThreadProcessId(candidate, out pid));
            }

            foreach (uint thread in threads)
            {
                if (thread != 0
                    && thread != currentThread
                    && !attached.Contains(thread)
                    && NativeMethods.AttachThreadInput(currentThread, thread, true))
                {
                    attached.Add(thread);
                }
            }

            try
            {
                IntPtr previousFocus = NativeMethods.GetFocus();
                IntPtr focusWindow = IntPtr.Zero;
                foreach (IntPtr candidate in candidates)
                {
                    NativeMethods.SetFocus(candidate);
                    if (NativeMethods.GetFocus() == candidate)
                    {
                        focusWindow = candidate;
                        break;
                    }
                }

                if (focusWindow == IntPtr.Zero)
                {
                    win32Error = -3;
                    if (previousFocus != IntPtr.Zero)
                    {
                        NativeMethods.SetFocus(previousFocus);
                    }

                    return false;
                }

                bool sent = SessionKeeper.SendKey(virtualKey, out win32Error);
                if (previousFocus != IntPtr.Zero && previousFocus != focusWindow)
                {
                    NativeMethods.SetFocus(previousFocus);
                }

                if (sent)
                {
                    // A client that just received a key holds the last input
                    // event, so Windows lets it pull itself to the foreground -
                    // and it does, a beat after the key lands, which reads as
                    // the tool stealing focus. Wait out that reaction and put
                    // the foreground back where it was.
                    Thread.Sleep(120);
                    if (foreground != IntPtr.Zero && NativeMethods.GetForegroundWindow() != foreground)
                    {
                        NativeMethods.SetForegroundWindow(foreground);
                        foregroundRestored = true;
                    }
                }

                inputSurface = sent && (focusWindow == preferred || focusWindow == axHostChild);
                return sent;
            }
            finally
            {
                foreach (uint thread in attached)
                {
                    NativeMethods.AttachThreadInput(currentThread, thread, false);
                }
            }
        }

        /// <summary>
        /// Reports whether a window takes keyboard focus while its session sits
        /// in the background, restoring the previous focus afterwards. Diagnostic
        /// only: no key is sent.
        /// </summary>
        public static bool TryFocusWindow(IntPtr hWnd)
        {
            try
            {
                uint pid;
                uint targetThread = NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                uint currentThread = NativeMethods.GetCurrentThreadId();
                IntPtr foreground = NativeMethods.GetForegroundWindow();
                uint foregroundPid;
                uint foregroundThread = foreground == IntPtr.Zero
                    ? 0
                    : NativeMethods.GetWindowThreadProcessId(foreground, out foregroundPid);

                var attached = new List<uint>();
                foreach (uint thread in new[] { foregroundThread, targetThread })
                {
                    if (thread != 0
                        && thread != currentThread
                        && !attached.Contains(thread)
                        && NativeMethods.AttachThreadInput(currentThread, thread, true))
                    {
                        attached.Add(thread);
                    }
                }

                try
                {
                    IntPtr previousFocus = NativeMethods.GetFocus();
                    NativeMethods.SetFocus(hWnd);
                    bool focused = NativeMethods.GetFocus() == hWnd;
                    if (previousFocus != IntPtr.Zero && previousFocus != hWnd)
                    {
                        NativeMethods.SetFocus(previousFocus);
                    }

                    return focused;
                }
                finally
                {
                    foreach (uint thread in attached)
                    {
                        NativeMethods.AttachThreadInput(currentThread, thread, false);
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void AddCandidate(List<IntPtr> candidates, IntPtr handle)
        {
            if (handle != IntPtr.Zero && !candidates.Contains(handle))
            {
                candidates.Add(handle);
            }
        }

        /// <summary>
        /// Remembers which window of a session holds keyboard focus. That window
        /// is where a key lands when the session is in front, so background
        /// injection targets it later: the session cannot tell the difference
        /// between our key and a typed one arriving on the same window.
        /// Call it right after the session was in front or was fed through the
        /// activation dance, while its focus is where the app itself put it.
        /// </summary>
        public static void LearnInputWindow(IntPtr topLevel)
        {
            try
            {
                uint pid;
                uint thread = NativeMethods.GetWindowThreadProcessId(topLevel, out pid);
                if (thread == 0)
                {
                    return;
                }

                var info = new NativeMethods.GUITHREADINFO();
                info.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(NativeMethods.GUITHREADINFO));
                if (NativeMethods.GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero)
                {
                    LearnedInputWindows[topLevel.ToInt64()] = info.hwndFocus;
                }
            }
            catch (Exception)
            {
            }
        }

        public static IntPtr GetLearnedInputWindow(IntPtr topLevel)
        {
            IntPtr learned;
            return LearnedInputWindows.TryGetValue(topLevel.ToInt64(), out learned) ? learned : IntPtr.Zero;
        }

        public static void PruneLearnedWindows(List<RemoteWindow> windows)
        {
            var live = new HashSet<long>();
            foreach (RemoteWindow window in windows)
            {
                if (window.IsTopLevel)
                {
                    live.Add(window.TopHandle.ToInt64());
                }
            }

            var dead = new List<long>();
            foreach (KeyValuePair<long, IntPtr> entry in LearnedInputWindows)
            {
                if (!live.Contains(entry.Key))
                {
                    dead.Add(entry.Key);
                }
            }

            foreach (long handle in dead)
            {
                LearnedInputWindows.Remove(handle);
            }
        }

        /// <summary>
        /// Focus-based path for clients whose window procedure ignores posted key
        /// messages. SendInput reaches whatever window is actually in front, so the
        /// focus change is verified before injecting: a silent SetForegroundWindow
        /// failure would send the key into the wrong window and still report success.
        /// </summary>
        public static bool FocusAndSendKey(IntPtr topLevelWindow, ushort virtualKey, out int win32Error)
        {
            win32Error = 0;
            IntPtr previous = NativeMethods.GetForegroundWindow();
            uint previousPid;
            uint previousThread = previous == IntPtr.Zero ? 0 : NativeMethods.GetWindowThreadProcessId(previous, out previousPid);
            uint targetPid;
            uint targetThread = NativeMethods.GetWindowThreadProcessId(topLevelWindow, out targetPid);
            uint currentThread = NativeMethods.GetCurrentThreadId();

            bool attachedPrevious = previousThread != 0
                                    && previousThread != currentThread
                                    && NativeMethods.AttachThreadInput(currentThread, previousThread, true);
            bool attachedTarget = targetThread != 0
                                  && targetThread != currentThread
                                  && targetThread != previousThread
                                  && NativeMethods.AttachThreadInput(currentThread, targetThread, true);

            try
            {
                bool focused = NativeMethods.GetForegroundWindow() == topLevelWindow;
                for (int attempt = 0; attempt < 6 && !focused; attempt++)
                {
                    NativeMethods.SetForegroundWindow(topLevelWindow);
                    Thread.Sleep(50);
                    focused = NativeMethods.GetForegroundWindow() == topLevelWindow;
                }

                if (!focused)
                {
                    win32Error = -2;
                    if (previous != IntPtr.Zero && previous != topLevelWindow)
                    {
                        NativeMethods.SetForegroundWindow(previous);
                    }

                    return false;
                }

                bool sent = SessionKeeper.SendKey(virtualKey, out win32Error);
                if (previous != IntPtr.Zero && previous != topLevelWindow)
                {
                    NativeMethods.SetForegroundWindow(previous);
                }

                return sent;
            }
            finally
            {
                if (attachedTarget)
                {
                    NativeMethods.AttachThreadInput(currentThread, targetThread, false);
                }

                if (attachedPrevious)
                {
                    NativeMethods.AttachThreadInput(currentThread, previousThread, false);
                }
            }
        }

        /// <summary>
        /// A minimized window cannot take a focus change, so restore it, send the key,
        /// and put it back. Only worth the flash when the window's real-input gap has
        /// run out; a posted key alone does not reach every host.
        /// </summary>
        public static bool RestoreAndSendKey(IntPtr topLevelWindow, ushort virtualKey, out int win32Error)
        {
            NativeMethods.ShowWindow(topLevelWindow, NativeMethods.SW_RESTORE);
            Thread.Sleep(150);
            try
            {
                return FocusAndSendKey(topLevelWindow, virtualKey, out win32Error);
            }
            finally
            {
                NativeMethods.ShowWindow(topLevelWindow, NativeMethods.SW_MINIMIZE);
            }
        }

        private static string GetClassName(IntPtr hWnd)
        {
            var buffer = new StringBuilder(256);
            int length = NativeMethods.GetClassName(hWnd, buffer, buffer.Capacity);
            return length > 0 ? buffer.ToString(0, length) : string.Empty;
        }

        private static string GetWindowText(IntPtr hWnd)
        {
            var buffer = new StringBuilder(512);
            int length = NativeMethods.GetWindowText(hWnd, buffer, buffer.Capacity);
            return length > 0 ? buffer.ToString(0, length) : string.Empty;
        }

        public static string Describe(RemoteWindow window)
        {
            return string.Format(
                "{0} | {1} | class={2} | 0x{3:X}{4}{5} | {6}{7}{8}",
                window.Process,
                window.IsTopLevel ? "top" : "child",
                string.IsNullOrEmpty(window.ClassName) ? "(none)" : window.ClassName,
                window.Handle.ToInt64(),
                window.IsInputHost ? " | input host" : string.Empty,
                window.IsShellContainer ? " | shell container" : string.Empty,
                string.IsNullOrEmpty(window.Title) ? "(untitled)" : window.Title,
                window.IsMinimized ? " [minimized]" : string.Empty,
                window.IsVisible ? string.Empty : " [hidden]");
        }
    }
}
