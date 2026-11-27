using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CaffeineForWindowsApp
{
    internal sealed class RemoteWindow
    {
        public IntPtr Handle;
        public string Process = string.Empty;
        public string ClassName = string.Empty;
        public string Title = string.Empty;
        public bool IsShellContainer;
        public bool IsMinimized;
    }

    /// <summary>
    /// Client mode: find the Windows App / Remote Desktop session window on the local desktop
    /// and post a key message into it. The RDP client turns that message into a keyboard
    /// event on the session host, so the host's idle timer resets without a focus change.
    /// </summary>
    internal static class ClientKeeper
    {
        private static readonly HashSet<string> ClientProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "msrdc",
            "mstsc",
            "windowsapp",
            "windows app",
            "rdclient",
            "remote desktop",
            "msrdc_canary"
        };

        public static List<RemoteWindow> FindSessionWindows()
        {
            var found = new List<RemoteWindow>();

            try
            {
                NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    RemoteWindow window;
                    if (TryDescribe(hWnd, out window))
                    {
                        found.Add(window);
                    }

                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Logger.Warn("EnumWindows failed: " + ex.Message);
            }

            found.Sort(delegate(RemoteWindow a, RemoteWindow b)
            {
                if (a.IsShellContainer != b.IsShellContainer)
                {
                    return a.IsShellContainer ? -1 : 1;
                }

                return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            });

            return found;
        }

        private static bool TryDescribe(IntPtr hWnd, out RemoteWindow window)
        {
            window = null;

            if (!NativeMethods.IsWindowVisible(hWnd))
            {
                return false;
            }

            NativeMethods.RECT rect;
            if (!NativeMethods.GetWindowRect(hWnd, out rect))
            {
                return false;
            }

            if (rect.Right - rect.Left < 200 || rect.Bottom - rect.Top < 150)
            {
                return false;
            }

            string className = GetClassName(hWnd);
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

            bool isShellContainer = string.Equals(className, "TscShellContainerClass", StringComparison.OrdinalIgnoreCase);
            if (!isShellContainer && !ClientProcesses.Contains(processName))
            {
                return false;
            }

            window = new RemoteWindow
            {
                Handle = hWnd,
                Process = processName,
                ClassName = className,
                Title = GetWindowText(hWnd),
                IsShellContainer = isShellContainer,
                IsMinimized = NativeMethods.IsIconic(hWnd)
            };
            return true;
        }

        public static bool PostKey(IntPtr hWnd, ushort virtualKey)
        {
            uint scan = NativeMethods.MapVirtualKey(virtualKey, NativeMethods.MAPVK_VK_TO_VSC);
            long down = 0x00000001L | ((long)scan << 16);
            long up = 0xC0000001L | ((long)scan << 16);

            bool okDown = NativeMethods.PostMessage(hWnd, NativeMethods.WM_KEYDOWN, (IntPtr)virtualKey, (IntPtr)down);
            bool okUp = NativeMethods.PostMessage(hWnd, NativeMethods.WM_KEYUP, (IntPtr)virtualKey, (IntPtr)up);
            return okDown && okUp;
        }

        /// <summary>
        /// Focus-based fallback for clients whose window procedure ignores posted key
        /// messages. Only worth calling when the local desktop is idle, because the window
        /// has to come to the foreground for SendInput to reach it.
        /// </summary>
        public static bool FocusAndSendKey(IntPtr hWnd, ushort virtualKey, out int win32Error)
        {
            win32Error = 0;
            IntPtr previous = NativeMethods.GetForegroundWindow();
            uint previousPid;
            uint previousThread = previous == IntPtr.Zero ? 0 : NativeMethods.GetWindowThreadProcessId(previous, out previousPid);
            uint currentThread = NativeMethods.GetCurrentThreadId();
            bool attached = previousThread != 0
                            && previousThread != currentThread
                            && NativeMethods.AttachThreadInput(currentThread, previousThread, true);

            try
            {
                NativeMethods.SetForegroundWindow(hWnd);
                Thread.Sleep(80);
                bool sent = SessionKeeper.SendKey(virtualKey, out win32Error);
                if (previous != IntPtr.Zero && previous != hWnd)
                {
                    NativeMethods.SetForegroundWindow(previous);
                }

                return sent;
            }
            finally
            {
                if (attached)
                {
                    NativeMethods.AttachThreadInput(currentThread, previousThread, false);
                }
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
                "{0} | class={1} | pid-window=0x{2:X} | {3}{4}",
                window.Process,
                string.IsNullOrEmpty(window.ClassName) ? "(none)" : window.ClassName,
                window.Handle.ToInt64(),
                string.IsNullOrEmpty(window.Title) ? "(untitled)" : window.Title,
                window.IsMinimized ? " [minimized]" : string.Empty);
        }
    }
}
