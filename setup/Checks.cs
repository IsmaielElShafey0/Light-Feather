using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Text;
using Microsoft.Win32;

namespace LightFeatherSetup
{
    /// <summary>How far one capability works on this PC.</summary>
    internal enum Support { Yes, Partly, NotNeeded, Missing, Blocks }

    internal sealed class Check
    {
        public string Name;
        public Support State;
        /// <summary>What this PC has, and what it means.</summary>
        public string Detail;

        public string Mark
        {
            get
            {
                switch (State)
                {
                    case Support.Yes: return "✓";
                    case Support.Partly: return "!";
                    case Support.NotNeeded: return "–";
                    default: return "✕";
                }
            }
        }
    }

    /// <summary>
    /// What Light Feather needs, and which of its capabilities this PC supports. Everything it uses is part of Windows or
    /// of the graphics driver already installed: Light Feather installs no drivers or runtimes of its own. Only an old
    /// Windows, a 32-bit Windows or a missing .NET Framework 4.8 stop the setup.
    /// </summary>
    internal static class Checks
    {
        public const int MinBuild = 18362;          // Windows 10 1903, the first with .NET Framework 4.8 built in
        const int CaptureRateBuild = 26100;         // Windows 11 24H2: window capture above 60 frames a second
        const int Net48 = 528040, Net481 = 533320;

        public static List<Check> Run()
        {
            var list = new List<Check>();
            int build = WindowsBuild();
            bool win64 = Environment.Is64BitOperatingSystem;
            string windows = (build >= 22000 ? "Windows 11" : "Windows 10") + Tag(DisplayVersion()) + ", build " + build + (win64 ? ", 64-bit" : ", 32-bit");
            list.Add(new Check
            {
                Name = "Windows",
                State = build >= MinBuild && win64 ? Support.Yes : Support.Blocks,
                Detail = build >= MinBuild && win64 ? windows
                    : windows + ". Light Feather needs 64-bit Windows 10 version 1903 or later, or Windows 11.",
            });

            int release = NetRelease();
            list.Add(new Check
            {
                Name = ".NET Framework",
                State = release >= Net48 ? Support.Yes : Support.Blocks,
                Detail = release >= Net48 ? (release >= Net481 ? "4.8.1" : "4.8") + ", part of Windows: nothing to install"
                    : "4.8 is missing. Install .NET Framework 4.8 from Microsoft (dotnet.microsoft.com/download/dotnet-framework/net48), then run setup again.",
            });

            list.Add(new Check
            {
                Name = "Smart Boost",
                State = Support.Yes,
                Detail = "Closing and holding back apps, pausing services and updates, power plan, game priority: all built into Windows",
            });

            var gpus = Gpus();
            bool nvidia = gpus.Any(g => g.Nvidia);
            bool nvapi = File.Exists(Path.Combine(Environment.SystemDirectory, "nvapi64.dll"));
            bool basic = gpus.Any(g => g.Basic);
            list.Add(new Check
            {
                Name = "Graphics driver",
                State = gpus.Count == 0 ? Support.Partly : basic ? Support.Missing : Support.Yes,
                Detail = gpus.Count == 0 ? "No graphics card could be read"
                    : string.Join("; ", gpus.Select(g => g.Describe()))
                      + (basic ? ". A card runs on Windows' basic driver: install its maker's driver (NVIDIA, AMD or Intel) for the crisp picture."
                               : ". Light Feather uses this driver; it installs none of its own."),
            });

            list.Add(new Check
            {
                Name = "Crisp picture: colour and contrast",
                State = nvidia && nvapi ? Support.Yes : Support.Partly,
                Detail = nvidia && nvapi ? "NVIDIA digital vibrance and a contrast curve, applied by the display after each frame: no frames lost"
                    : nvidia ? "Contrast curve only: the NVIDIA driver's NVAPI is missing, so install the NVIDIA driver for vibrance"
                    : "Contrast curve only: richer colour (vibrance) needs NVIDIA graphics",
            });

            int hz = gpus.Select(g => g.Hz).DefaultIfEmpty(0).Max();
            bool fastScreen = hz > 60;
            list.Add(new Check
            {
                Name = "Crisp picture: sharpening",
                State = build >= MinBuild && (!fastScreen || build >= CaptureRateBuild) ? Support.Yes : Support.Partly,
                Detail = build >= CaptureRateBuild ? "Direct3D 11 and Windows' window capture" + (hz > 0 ? ", at your screen's " + hz + " Hz" : "")
                    : fastScreen ? "Your screen runs at " + hz + " Hz, and this Windows captures a window at 60 frames a second at most: sharpening needs Windows 11 24H2 for that screen"
                    : "Direct3D 11 and Windows' window capture",
            });

            list.Add(new Check
            {
                Name = "Sharpening at no frame cost",
                State = nvidia && nvapi ? Support.Yes : Support.Partly,
                Detail = nvidia && nvapi ? "A game faster than 1.5 times the screen's refresh rate is held there by NVIDIA's own frame rate limiter"
                    : "Without NVIDIA graphics, give a fast game a frame rate cap of its own (1.5 times the screen's refresh rate) to sharpen it",
            });

            list.Add(new Check
            {
                Name = "Network priority",
                State = QosAvailable() ? Support.Yes : Support.Missing,
                Detail = QosAvailable() ? "Windows QoS policies: the game's traffic marked as real-time, upload caps for the apps held back"
                    : "Windows' QoS policies could not be reached: network priority will not work",
            });

            bool wifi = WifiAdapter();
            list.Add(new Check
            {
                Name = "Wi-Fi",
                State = wifi ? Support.Yes : Support.NotNeeded,
                Detail = wifi ? "Background network scans pause during games, so the ping stays steady" : "No Wi-Fi adapter: not needed",
            });

            bool dell = DellGSeries();
            list.Add(new Check
            {
                Name = "G-Mode",
                State = dell ? Support.Yes : Support.NotNeeded,
                Detail = dell ? "Dell G-series: G-Mode turns on during games, through the BIOS's own interface"
                    : "Dell G-series laptops only: not needed on this PC",
            });

            list.Add(new Check
            {
                Name = "Frame rate measurement",
                State = Support.Yes,
                Detail = "Windows' event tracing, for each game's frame rate history and the sharpening's guard",
            });
            return list;
        }

        /// <summary>Something stops the setup.</summary>
        public static bool Blocked(IEnumerable<Check> checks) { return checks.Any(c => c.State == Support.Blocks); }

        public static string Report(IEnumerable<Check> checks)
        {
            var text = new StringBuilder();
            foreach (var c in checks) text.AppendLine(c.Mark + " " + c.Name + ": " + c.Detail);
            return text.ToString();
        }

        static string Tag(string version) { return string.IsNullOrEmpty(version) ? "" : " " + version; }

        public static int WindowsBuild()
        {
            var info = new Native.OSVERSIONINFOW { Size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.OSVERSIONINFOW)) };
            return Native.RtlGetVersion(ref info) == 0 ? info.Build : Environment.OSVersion.Version.Build;
        }

        static string DisplayVersion()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    return key == null ? null : key.GetValue("DisplayVersion") as string;
            }
            catch { return null; }
        }

        static int NetRelease()
        {
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                    return key == null ? 0 : Convert.ToInt32(key.GetValue("Release") ?? 0);
            }
            catch { return 0; }
        }

        sealed class Gpu
        {
            public string Name, Maker, Driver;
            public int Hz;
            public bool Nvidia { get { return Contains(Maker, "NVIDIA") || Contains(Name, "NVIDIA"); } }
            public bool Basic { get { return Contains(Name, "Basic Display") || Contains(Name, "Basic Render"); } }

            public string Describe()
            {
                string driver = Driver;
                // NVIDIA's own driver number is the last five digits of Windows' version: 32.0.16.2124 is 621.24.
                if (Nvidia && Driver != null)
                {
                    string digits = new string(Driver.Where(char.IsDigit).ToArray());
                    if (digits.Length >= 5) driver = digits.Substring(digits.Length - 5, 3) + "." + digits.Substring(digits.Length - 2);
                }
                return Name + (string.IsNullOrEmpty(driver) ? "" : ", driver " + driver);
            }
        }

        static bool Contains(string text, string part)
        {
            return text != null && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static List<Gpu> Gpus()
        {
            var list = new List<Gpu>();
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name, AdapterCompatibility, DriverVersion, CurrentRefreshRate FROM Win32_VideoController"))
                    foreach (ManagementObject o in searcher.Get())
                        using (o)
                        {
                            string name = (o["Name"] as string ?? "").Trim();
                            if (name.Length == 0 || Contains(name, "Remote Display") || Contains(name, "Virtual")) continue;
                            int hz = 0;
                            try { hz = Convert.ToInt32(o["CurrentRefreshRate"] ?? 0); } catch { }
                            list.Add(new Gpu { Name = name, Maker = o["AdapterCompatibility"] as string, Driver = o["DriverVersion"] as string, Hz = hz });
                        }
            }
            catch { }
            return list;
        }

        static bool? qos;

        static bool QosAvailable()
        {
            if (qos.HasValue) return qos.Value;
            try
            {
                using (var cls = new ManagementClass(@"\\.\root\StandardCimv2", "MSFT_NetQosPolicySettingData", null))
                {
                    cls.Get();
                    qos = true;
                }
            }
            catch { qos = false; }
            return qos.Value;
        }

        static bool WifiAdapter()
        {
            try { return NetworkInterface.GetAllNetworkInterfaces().Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211); }
            catch { return false; }
        }

        /// <summary>As Light Feather decides it: the BIOS names a Dell G-series model.</summary>
        static bool DellGSeries()
        {
            try
            {
                using (var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                {
                    string maker = bios == null ? "" : bios.GetValue("SystemManufacturer") as string ?? "";
                    string model = bios == null ? "" : bios.GetValue("SystemProductName") as string ?? "";
                    return maker.StartsWith("Dell", StringComparison.OrdinalIgnoreCase) && model.StartsWith("Dell G", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }
    }
}
