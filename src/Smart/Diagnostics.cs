using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>
    /// Settings that cost games performance and that Light Feather reports instead of changing:
    /// they are the user's choice, or changing them needs a restart. Each tip is a plain sentence
    /// with what to do. Read-only; a few milliseconds.
    /// (notes/smart-boost/research/gpu.md sections 4 and 9, market.md)
    /// </summary>
    internal static class Diagnostics
    {
        /// <summary>Other boosters change priorities, power plans and services too, and the two undo each other.</summary>
        static readonly Dictionary<string, string> OtherBoosters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "RazerCortex.exe", "Razer Cortex" }, { "CortexLauncher.exe", "Razer Cortex" }, { "FPSRunner.exe", "Razer Cortex" },
            { "WiseGameBooster.exe", "Wise Game Booster" },
            { "ProcessLasso.exe", "Process Lasso" }, { "ProcessGovernor.exe", "Process Lasso" },
        };

        static readonly HashSet<string> shown = new HashSet<string>();

        /// <summary>Logs each tip once per Light Feather run.</summary>
        public static void LogTips(Action<string> log)
        {
            foreach (var tip in Check())
            {
                lock (shown) if (!shown.Add(tip)) continue;
                log("Tip: " + tip);
            }
        }

        /// <summary>Every tip that applies now.</summary>
        public static List<string> Check()
        {
            var tips = new List<string>();
            Try(tips, OnBattery);
            Try(tips, SlowDisplays);
            Try(tips, OverlaysOff);
            Try(tips, Boosters);
            Try(tips, NetPriority.SlowLinkTip);
            return tips;
        }

        static void Try(List<string> tips, Func<string> check)
        {
            try
            {
                string tip = check();
                if (!string.IsNullOrEmpty(tip)) tips.Add(tip);
            }
            catch { }
        }

        static string OnBattery()
        {
            SYSTEM_POWER_STATUS status;
            if (!GetSystemPowerStatus(out status) || status.ACLineStatus != 0 || (status.BatteryFlag & 128) != 0) return null;
            return "the laptop is running on battery, so the processor and graphics chip slow down to save power. Plug it in for full speed.";
        }

        /// <summary>Displays running below the highest refresh rate they offer at their current resolution.</summary>
        static string SlowDisplays()
        {
            var slow = new List<string>();
            var device = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
            for (uint i = 0; EnumDisplayDevices(null, i, ref device, 0); i++, device.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)))
            {
                if ((device.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0) continue;
                var current = NewMode();
                if (!EnumDisplaySettingsEx(device.DeviceName, ENUM_CURRENT_SETTINGS, ref current, 0) || current.dmDisplayFrequency <= 1) continue;
                int best = current.dmDisplayFrequency;
                var mode = NewMode();
                for (int m = 0; m < 2000 && EnumDisplaySettingsEx(device.DeviceName, m, ref mode, 0); m++, mode = NewMode())
                {
                    if (mode.dmPelsWidth != current.dmPelsWidth || mode.dmPelsHeight != current.dmPelsHeight
                        || mode.dmBitsPerPel != current.dmBitsPerPel) continue;
                    if ((mode.dmDisplayFlags & DM_INTERLACED) != 0) continue;
                    best = Math.Max(best, mode.dmDisplayFrequency);
                }
                if (best - current.dmDisplayFrequency >= 10)
                    slow.Add((slow.Count == 0 ? "" : "; ") + DisplayName(device.DeviceName) + " runs at " + current.dmDisplayFrequency
                        + " Hz but can run at " + best + " Hz");
            }
            if (slow.Count == 0) return null;
            return string.Concat(slow) + ". A higher refresh rate shows each frame sooner: Settings > System > Display > Advanced display.";
        }

        static string DisplayName(string device)
        {
            int at = device.IndexOf("DISPLAY", StringComparison.OrdinalIgnoreCase);
            return at >= 0 ? "display " + device.Substring(at + 7) : device;
        }

        /// <summary>
        /// OverlayTestMode=5 turns off multiplane overlay. Guides spread it as a cure for flicker, and NVIDIA's KB 5157 still
        /// ships it as a workaround, but the same article says overlays let the GPU compose layers itself, which can improve
        /// performance and reduce power use. Advice only: some people set it on purpose, and undoing it needs a restart.
        /// </summary>
        static string OverlaysOff()
        {
            using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Windows\Dwm"))
            {
                object value = key == null ? null : key.GetValue("OverlayTestMode");
                if (!(value is int) || (int)value != 5) return null;
            }
            return "multiplane overlay is turned off (OverlayTestMode = 5 under HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm), a common fix for flicker. "
                + "Overlays let the graphics chip combine screen layers on its own, which NVIDIA says can improve performance. "
                + "If you did not set it to stop flicker, deleting the value and restarting brings Windows' default back.";
        }

        /// <summary>Reads the live process list, so a booster the boost has just closed is not reported.</summary>
        static string Boosters()
        {
            var names = new List<string>();
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    string name;
                    if (OtherBoosters.TryGetValue(p.ProcessName + ".exe", out name) && !names.Contains(name)) names.Add(name);
                }
            if (names.Count == 0) return null;
            return string.Join(" and ", names) + (names.Count == 1 ? " is" : " are")
                + " running too. Two boosters change the same priorities and settings and undo each other's work: use one at a time.";
        }

        // ------------------------------------------------------------ declarations

        const int ENUM_CURRENT_SETTINGS = -1, DM_INTERLACED = 0x2, DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x1;

        static DEVMODE NewMode() { return new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) }; }

        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        /// <summary>DEVMODEW, 220 bytes, with the display half of its unions.</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields;
            public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE info, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplaySettingsEx(string device, int mode, ref DEVMODE info, uint flags);
    }
}
