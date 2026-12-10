using System;
using System.Linq;
using System.Management;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>
    /// The laptop maker's own performance mode, the biggest lever a gaming laptop has: Dell G-series G-Mode (the key
    /// with the G, F9 on a G15) raises the CPU's and GPU's power limits and runs the fans at full speed, so the laptop
    /// holds its clocks instead of throttling when it heats up. Light Feather turns it on for the boost and puts the
    /// mode from before back afterwards, unless the user changed it meanwhile. It goes through the same BIOS interface
    /// as Dell's Alienware Command Center (AWCC WMI), the one Linux's alienware-wmi driver documents. Dell G-series only
    /// for now: Alienware models use other profile numbers. Needs administrator rights, as the boost does.
    /// (notes/smart-boost/research/laptop.md)
    /// </summary>
    internal static class LaptopMode
    {
        const string Namespace = @"\\.\root\WMI";
        const string Class = "AWCCWmiMethodFunction";
        const uint GetCurrentProfile = 0x0B, ActivateProfile = 0x01, GetGameShift = 0x02, ToggleGameShift = 0x01;
        /// <summary>The thermal profile number of G-Mode.</summary>
        public const int GMode = 0xAB;
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        static bool? series;

        /// <summary>A Dell G-series laptop (G15, G16 and their kin), where G-Mode exists. Read from the BIOS's own strings.</summary>
        public static bool DellGSeries
        {
            get
            {
                if (series.HasValue) return series.Value;
                try
                {
                    using (var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                    {
                        string maker = bios == null ? "" : bios.GetValue("SystemManufacturer") as string ?? "";
                        string model = bios == null ? "" : bios.GetValue("SystemProductName") as string ?? "";
                        series = maker.StartsWith("Dell", StringComparison.OrdinalIgnoreCase)
                            && model.StartsWith("Dell G", StringComparison.OrdinalIgnoreCase);
                    }
                }
                catch { series = false; }
                return series.Value;
            }
        }

        /// <summary>The model, as the BIOS names it.</summary>
        public static string Model
        {
            get
            {
                try
                {
                    using (var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                        return bios == null ? "" : bios.GetValue("SystemProductName") as string ?? "";
                }
                catch { return ""; }
            }
        }

        static ManagementObject Awcc()
        {
            var scope = new ManagementScope(Namespace, new ConnectionOptions { Timeout = Timeout });
            scope.Connect();
            using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM " + Class),
                new EnumerationOptions { Timeout = Timeout }))
                return searcher.Get().Cast<ManagementObject>().FirstOrDefault();
        }

        /// <summary>
        /// One call: the operation in the low byte, its argument in the next. False when the BIOS refuses it (it answers
        /// 0xFFFFFFFF or 0xFFFFFFFE).
        /// </summary>
        static bool Call(ManagementObject awcc, string method, uint operation, uint argument, out uint result)
        {
            result = 0;
            using (var input = awcc.GetMethodParameters(method))
            {
                input["arg2"] = operation | (argument << 8);
                using (var output = awcc.InvokeMethod(method, input, new InvokeMethodOptions(null, Timeout)))
                {
                    if (output == null || output["argr"] == null) return false;
                    result = Convert.ToUInt32(output["argr"]);
                }
            }
            return result != 0xFFFFFFFF && result != 0xFFFFFFFE;
        }

        /// <summary>The thermal profile and whether G-Mode's switch is on; false when the BIOS does not say.</summary>
        public static bool Read(out int profile, out int gameShift)
        {
            profile = -1;
            gameShift = -1;
            using (var awcc = Awcc())
            {
                if (awcc == null) return false;
                uint value;
                if (!Call(awcc, "Thermal_Information", GetCurrentProfile, 0, out value)) return false;
                profile = (int)(value & 0xFF);
                if (Call(awcc, "GameShiftStatus", GetGameShift, 0, out value)) gameShift = (int)(value & 1);
                return true;
            }
        }

        /// <summary>Turns G-Mode on. What it was before is journaled first.</summary>
        public static void Apply(Snapshot snap, Action<string> log)
        {
            if (!DellGSeries) return;
            if (!Program.Elevated)
            {
                log("G-Mode needs administrator rights; it is left as it is.");
                return;
            }
            int profile, gameShift;
            if (!Read(out profile, out gameShift))
            {
                log("This laptop did not report its thermal mode; G-Mode is left as it is.");
                return;
            }
            if (profile == GMode && gameShift != 0)
            {
                log("G-Mode is already on.");
                return;
            }
            snap.ThermalProfile = profile;
            snap.GameShift = gameShift;
            snap.ThermalChanged = true;
            snap.Save();

            using (var awcc = Awcc())
            {
                uint result;
                if (gameShift == 0) Call(awcc, "GameShiftStatus", ToggleGameShift, 0, out result);
                Call(awcc, "Thermal_Control", ActivateProfile, GMode, out result);
            }
            int now, shift;
            bool read = Read(out now, out shift);
            if (read && now == GMode)
                log("G-Mode on: the CPU and GPU get their highest power limits and the fans run at full speed, so clocks hold when the laptop heats up.");
            else
            {
                log(read ? "G-Mode could not be turned on (the laptop reports mode 0x" + now.ToString("X2") + ")."
                    : "G-Mode could not be confirmed: the laptop did not report its mode.");
                Restore(snap, log, true);
            }
        }

        /// <summary>
        /// Puts the mode from before the boost back, if G-Mode is still on: a mode the user chose meanwhile (with the key,
        /// or in Alienware Command Center) stays.
        /// </summary>
        public static void Restore(Snapshot snap, Action<string> log) { Restore(snap, log, false); }

        static void Restore(Snapshot snap, Action<string> log, bool quiet)
        {
            if (!snap.ThermalChanged) return;
            if (!Program.Elevated)
            {
                log("G-Mode stays on: putting the earlier mode back needs administrator rights. The G key turns it off.");
                snap.ThermalChanged = false;
                return;
            }
            int now, shift;
            if (!Read(out now, out shift))
            {
                log("Could not read the laptop's thermal mode; G-Mode is left as it is.");
                return;
            }
            if (now == GMode || quiet)
            {
                // The order of Linux's alienware-wmi driver: the G-Mode switch first, then the profile.
                using (var awcc = Awcc())
                {
                    uint result;
                    if (snap.GameShift == 0 && shift == 1) Call(awcc, "GameShiftStatus", ToggleGameShift, 0, out result);
                    if (snap.ThermalProfile >= 0 && snap.ThermalProfile != GMode)
                        Call(awcc, "Thermal_Control", ActivateProfile, (uint)snap.ThermalProfile, out result);
                }
                int back;
                bool read = Read(out back, out shift);
                if (read && back == snap.ThermalProfile) { if (!quiet) log("G-Mode off: the laptop's thermal mode is back to how it was."); }
                else log("! The laptop's thermal mode " + (read ? "is 0x" + back.ToString("X2") + ", not 0x" + snap.ThermalProfile.ToString("X2")
                    + " as before the boost" : "could not be read back") + ": choose it again with the G key or in Alienware Command Center.");
            }
            else log("The laptop's thermal mode was changed during the boost; it is left as it is.");
            snap.ThermalChanged = false;
        }

        /// <summary>One line for the dry run, read-only.</summary>
        public static string Describe()
        {
            if (!DellGSeries) return "not a Dell G-series laptop: no maker's mode to switch";
            if (!Program.Elevated) return "Dell G-series: G-Mode would be turned on for the boost (reading it needs administrator rights)";
            int profile, gameShift;
            if (!Read(out profile, out gameShift)) return "Dell G-series, but the thermal mode could not be read";
            return "Dell G-series, thermal mode 0x" + profile.ToString("X2") + (profile == GMode ? " (G-Mode)" : "")
                + ", G-Mode switch " + (gameShift == 1 ? "on" : gameShift == 0 ? "off" : "unknown") + ": G-Mode would be on for the boost";
        }
    }
}
