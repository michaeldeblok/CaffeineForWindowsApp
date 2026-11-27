using System;
using System.Runtime.InteropServices;

namespace CaffeineForWindowsApp
{
    /// <summary>
    /// Injects a keystroke into the local session's input queue. On a session host that
    /// resets the input-idle timer that MaxIdleTime and the AVD/Cloud PC idle policies read,
    /// which is the same lever CaffeineV2 pulls through the Citrix CCM API.
    /// </summary>
    internal static class SessionKeeper
    {
        public static int GetIdleSeconds()
        {
            var info = new NativeMethods.LASTINPUTINFO();
            info.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.LASTINPUTINFO));
            bool ok;
            try
            {
                ok = NativeMethods.GetLastInputInfo(ref info);
            }
            catch (EntryPointNotFoundException)
            {
                return -1;
            }
            catch (DllNotFoundException)
            {
                return -1;
            }

            if (!ok)
            {
                return -1;
            }

            uint now = unchecked((uint)Environment.TickCount);
            uint delta = unchecked(now - info.dwTime);
            if (delta > int.MaxValue)
            {
                return -1;
            }

            return (int)(delta / 1000u);
        }

        public static bool KeepDisplayAwake()
        {
            uint flags = NativeMethods.ES_CONTINUOUS
                         | NativeMethods.ES_SYSTEM_REQUIRED
                         | NativeMethods.ES_DISPLAY_REQUIRED;
            try
            {
                return NativeMethods.SetThreadExecutionState(flags) != 0;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
        }

        public static bool ReleaseDisplayAwake()
        {
            try
            {
                return NativeMethods.SetThreadExecutionState(NativeMethods.ES_CONTINUOUS) != 0;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
        }

        public static bool SendKey(ushort virtualKey, out int win32Error)
        {
            win32Error = 0;
            try
            {
                ushort scan = (ushort)NativeMethods.MapVirtualKey(virtualKey, NativeMethods.MAPVK_VK_TO_VSC);

                var inputs = new NativeMethods.INPUT[2];
                inputs[0].type = NativeMethods.INPUT_KEYBOARD;
                inputs[0].u.ki.wVk = virtualKey;
                inputs[0].u.ki.wScan = scan;
                inputs[0].u.ki.dwFlags = 0;
                inputs[0].u.ki.time = 0;
                inputs[0].u.ki.dwExtraInfo = IntPtr.Zero;

                inputs[1].type = NativeMethods.INPUT_KEYBOARD;
                inputs[1].u.ki.wVk = virtualKey;
                inputs[1].u.ki.wScan = scan;
                inputs[1].u.ki.dwFlags = NativeMethods.KEYEVENTF_KEYUP;
                inputs[1].u.ki.time = 0;
                inputs[1].u.ki.dwExtraInfo = IntPtr.Zero;

                int size = Marshal.SizeOf(typeof(NativeMethods.INPUT));
                uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, size);
                if (sent == inputs.Length)
                {
                    return true;
                }

                win32Error = Marshal.GetLastWin32Error();
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                win32Error = -1;
                return false;
            }
            catch (DllNotFoundException)
            {
                win32Error = -1;
                return false;
            }
        }

        public static string DescribeKey(int keyValue)
        {
            string name;
            try
            {
                name = ((System.Windows.Forms.Keys)keyValue).ToString();
            }
            catch (Exception)
            {
                name = "0x" + keyValue.ToString("X2");
            }

            return keyValue + " (" + name + ")";
        }
    }
}
