using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>Switches Windows to its highest-performance power settings and back.</summary>
    internal static class PowerTweak
    {
        static readonly Guid HighPerformance = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        static readonly Guid UltimateTemplate = new Guid("e9a42b02-d5df-448d-aa00-03f14749eb61");
        /// <summary>Our own copy of Ultimate Performance, created once and reused.</summary>
        static readonly Guid FeatherScheme = new Guid("4c696768-7446-6561-7468-657247616d65");
        /// <summary>The "Best performance" position of the Windows power-mode slider.</summary>
        static readonly Guid BestPerformanceOverlay = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

        [DllImport("powrprof.dll")]
        static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

        [DllImport("powrprof.dll")]
        static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);

        [DllImport("powrprof.dll")]
        static extern uint PowerDuplicateScheme(IntPtr root, ref Guid source, ref IntPtr destination);

        [DllImport("powrprof.dll")]
        static extern uint PowerWriteFriendlyName(IntPtr root, ref Guid scheme, IntPtr subGroup, IntPtr setting, byte[] name, uint size);

        [DllImport("powrprof.dll")]
        static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr subGroup, IntPtr setting, byte[] buffer, ref uint size);

        [DllImport("powrprof.dll")]
        static extern uint PowerDeleteScheme(IntPtr root, ref Guid scheme);

        // Undocumented but stable since Windows 10 1709; guarded with try/catch below.
        [DllImport("powrprof.dll")]
        static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);

        /// <summary>The position chosen for the current power source; the effective one can differ (battery saver).</summary>
        [DllImport("powrprof.dll")]
        static extern uint PowerGetActualOverlayScheme(out Guid overlay);

        /// <summary>Sets the position for the current power source only: Windows keeps one for plugged in, one for battery.</summary>
        [DllImport("powrprof.dll")]
        static extern uint PowerSetActiveOverlayScheme(ref Guid overlay);

        public static bool TryGetActive(out Guid scheme)
        {
            scheme = Guid.Empty;
            IntPtr pointer;
            if (PowerGetActiveScheme(IntPtr.Zero, out pointer) != 0 || pointer == IntPtr.Zero) return false;
            scheme = (Guid)Marshal.PtrToStructure(pointer, typeof(Guid));
            Native.LocalFree(pointer);
            return true;
        }

        static bool SetActive(Guid scheme) { return PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0; }

        static bool CreateFeatherScheme()
        {
            IntPtr memory = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Guid)));
            try
            {
                Marshal.StructureToPtr(FeatherScheme, memory, false);
                Guid source = UltimateTemplate;
                IntPtr destination = memory;
                if (PowerDuplicateScheme(IntPtr.Zero, ref source, ref destination) != 0) return false;

                Guid scheme = FeatherScheme;
                byte[] name = Encoding.Unicode.GetBytes("Light Feather Gaming\0");
                PowerWriteFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, name, (uint)name.Length);
                return true;
            }
            finally { Marshal.FreeHGlobal(memory); }
        }

        static readonly Guid Balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");

        /// <summary>
        /// For uninstalling: removes Light Feather's own power plan, which the first boost on a desktop makes and later boosts
        /// reuse. If it is the plan in use, which a boost that ended normally does not leave, Balanced takes over first.
        /// </summary>
        public static bool RemoveFeatherScheme(Action<string> log)
        {
            Guid scheme = FeatherScheme;
            uint size = 0;
            if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size) != 0) return true;   // never made here
            Guid active;
            if (TryGetActive(out active) && active == FeatherScheme)
            {
                if (!SetActive(Balanced))
                {
                    log("! The Light Feather Gaming power plan is in use and Balanced could not take over, so that plan stays.");
                    return false;
                }
                log("Power plan set to Balanced: the Light Feather Gaming plan was in use.");
            }
            uint result = PowerDeleteScheme(IntPtr.Zero, ref scheme);
            if (result == 0)
            {
                log("Removed the Light Feather Gaming power plan.");
                return true;
            }
            log("! Could not remove the Light Feather Gaming power plan (error " + result + ").");
            return false;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

        /// <summary>True on a PC with a battery (BatteryFlag 128 means none, 255 unknown).</summary>
        public static bool HasBattery()
        {
            SYSTEM_POWER_STATUS status;
            return GetSystemPowerStatus(out status) && status.BatteryFlag != 128 && status.BatteryFlag != 255;
        }

        /// <summary>
        /// AMD Ryzen with two core dies (7950X3D, 9950X and the like): Windows parks the second die for
        /// games only on the Balanced plan with Game Mode on, which keeps the game on the faster cache.
        /// Only the fastest class of cores is compared, so the low-power E-cores of Intel laptop chips,
        /// which have a cache of their own, do not count as a second die.
        /// </summary>
        public static bool SeveralCoreDies()
        {
            try
            {
                var sets = Throttle.CpuSets().Where(c => c.Group == 0).ToList();
                if (sets.Count == 0) return false;
                int top = sets.Max(c => c.EfficiencyClass);
                return sets.Where(c => c.EfficiencyClass == top).Select(c => c.Cache).Distinct().Count() > 1;
            }
            catch { return false; }
        }

        /// <summary>
        /// Chooses the power settings for the CPU and the kind of PC (notes/smart-boost/research/cpu.md):
        /// - two core dies: Balanced, untouched slider, so Windows can park the second die for the game;
        /// - laptops: Balanced with the power-mode slider at Best performance. CPU and GPU share one power
        ///   budget there, and the GPU gets more of it when the CPU is not pinned at full speed;
        /// - desktops: Light Feather's copy of Ultimate Performance, as before.
        /// </summary>
        public static void Apply(Snapshot snap, Action<string> log)
        {
            Guid current;
            if (!TryGetActive(out current)) { log("Could not read the current power plan."); return; }
            snap.PowerScheme = current.ToString();

            if (SeveralCoreDies())
            {
                SwitchTo(Balanced, "Balanced, so Windows can keep the game on the faster core die", snap, current, log);
                return;
            }

            if (HasBattery())
            {
                SwitchTo(Balanced, "Balanced, so the graphics chip gets more of the laptop's power", snap, current, log);
                SetBestOverlay(snap, log);
                if (snap.OverlayChanged) log("Power mode set to Best performance.");
                return;
            }

            SetBestOverlay(snap, log);
            if (current == FeatherScheme || current == HighPerformance)
            {
                log("Power plan is already high performance.");
                return;
            }

            if (SetActive(FeatherScheme) || (CreateFeatherScheme() && SetActive(FeatherScheme)))
            {
                snap.PowerChanged = true;
                log("Power plan set to Ultimate Performance.");
            }
            else if (SetActive(HighPerformance))
            {
                snap.PowerChanged = true;
                log("Power plan set to High performance.");
            }
            else
            {
                log(snap.OverlayChanged
                    ? "This PC only offers the Balanced plan; set its power mode to Best performance."
                    : "No high-performance power plan is available on this PC.");
            }
        }

        static void SwitchTo(Guid scheme, string description, Snapshot snap, Guid current, Action<string> log)
        {
            if (current == scheme) { log("Power plan: " + description + "."); return; }
            if (SetActive(scheme))
            {
                snap.PowerChanged = true;
                log("Power plan set to " + description + ".");
            }
            else log("Could not switch the power plan to Balanced.");
        }

        /// <summary>
        /// The "Best performance" position of the power-mode slider (a Balanced-plan feature). Only the current
        /// power source's position changes, so the journal keeps which source that was: PowerOverlay holds the
        /// old position, a space, then AC or DC.
        /// </summary>
        static void SetBestOverlay(Snapshot snap, Action<string> log)
        {
            try
            {
                lock (Gate)
                {
                    // A position still owed from an earlier boost goes back first, or it would be taken for the user's.
                    ApplyPending(log);
                    Guid overlay;
                    if (!ReadOverlay(out overlay)) return;
                    snap.PowerOverlay = overlay + " " + Source();
                    Guid best = BestPerformanceOverlay;
                    if (overlay != best && PowerSetActiveOverlayScheme(ref best) == 0) snap.OverlayChanged = true;
                }
            }
            catch (EntryPointNotFoundException) { }
        }

        public static void Restore(Snapshot snap, Action<string> log)
        {
            Guid scheme;
            if (snap.PowerChanged && Guid.TryParse(snap.PowerScheme, out scheme))
                log(SetActive(scheme) ? "Power plan restored." : "Could not restore the previous power plan.");

            Guid overlay;
            string source;
            if (!snap.OverlayChanged || !ParseOverlay(snap.PowerOverlay, out overlay, out source)) return;
            try
            {
                lock (Gate)
                {
                    // Writing now would change the other source's position. Until the PC is back on the source the
                    // boost changed, the old position waits in a file of its own: the journal is deleted on exit.
                    if (source == null || source == Source())
                    {
                        PowerSetActiveOverlayScheme(ref overlay);
                        return;
                    }
                    var pending = Store.Load<PendingOverlay>(PendingFile, true) ?? new PendingOverlay();
                    if (source == "DC") pending.Dc = overlay.ToString();
                    else pending.Ac = overlay.ToString();
                    SavePending(pending);
                    Watch(log);
                }
                log(source == "DC"
                    ? "The power mode for battery is put back when the PC runs on battery again."
                    : "The power mode for plugged in is put back when the PC is plugged in again.");
            }
            catch (EntryPointNotFoundException) { }
        }

        /// <summary>
        /// At start-up: puts back a power-mode position an earlier boost still owes, now if the PC is on that
        /// power source, else as soon as it switches to it.
        /// </summary>
        public static void ResumePending(Action<string> log)
        {
            lock (Gate)
            {
                ApplyPending(log);
                if (File.Exists(PendingFile)) Watch(log);
            }
        }

        // ------------------------------------------------------------ the power source a position belongs to

        /// <summary>Power-mode positions owed to a power source the PC was not on when its boost ended (GUIDs, or null).</summary>
        [DataContract]
        internal sealed class PendingOverlay
        {
            [DataMember] public string Ac, Dc;
        }

        static string PendingFile { get { return Path.Combine(Store.Dir, "overlay-pending.json"); } }

        /// <summary>The overlay journal, the pending file and the watch are used from the boost and the power events.</summary>
        static readonly object Gate = new object();
        static bool watching;
        static Action<string> watchLog;

        /// <summary>"DC" on battery, otherwise "AC": the source whose position Windows uses and sets now.</summary>
        static string Source()
        {
            SYSTEM_POWER_STATUS status;
            return GetSystemPowerStatus(out status) && status.ACLineStatus == 0 ? "DC" : "AC";
        }

        /// <summary>The position chosen for the current power source.</summary>
        static bool ReadOverlay(out Guid overlay)
        {
            try { if (PowerGetActualOverlayScheme(out overlay) == 0) return true; }
            catch (EntryPointNotFoundException) { }
            return PowerGetEffectiveOverlayScheme(out overlay) == 0;
        }

        /// <summary>Reads PowerOverlay. A journal from 0.1.0 holds only the position: its source is null.</summary>
        static bool ParseOverlay(string saved, out Guid overlay, out string source)
        {
            overlay = Guid.Empty;
            source = null;
            if (string.IsNullOrEmpty(saved)) return false;
            string[] parts = saved.Split(' ');
            if (parts.Length > 1) source = parts[1];
            return Guid.TryParse(parts[0], out overlay);
        }

        /// <summary>
        /// Puts back the position owed to the current power source, but only while that source's slider still
        /// reads Best performance: anything else was chosen since. Call with Gate held.
        /// </summary>
        static void ApplyPending(Action<string> log)
        {
            try
            {
                var pending = Store.Load<PendingOverlay>(PendingFile, true);
                if (pending == null) return;
                bool battery = Source() == "DC";
                string owed = battery ? pending.Dc : pending.Ac;
                Guid overlay, now;
                if (owed == null || !ReadOverlay(out now)) return;
                if (now == BestPerformanceOverlay && Guid.TryParse(owed, out overlay) && PowerSetActiveOverlayScheme(ref overlay) == 0)
                    log("The power mode for " + (battery ? "battery" : "plugged in") + " is back to how it was before the boost.");
                if (battery) pending.Dc = null;
                else pending.Ac = null;
                SavePending(pending);
            }
            catch (Exception ex) { log("Could not put the power mode back: " + Format.Error(ex)); }
        }

        static void SavePending(PendingOverlay pending)
        {
            if (pending.Ac != null || pending.Dc != null) Store.Save(PendingFile, pending);
            else File.Delete(PendingFile);
        }

        /// <summary>Waits for the PC to change power source. Call with Gate held.</summary>
        static void Watch(Action<string> log)
        {
            watchLog = log;
            if (watching) return;
            try
            {
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                watching = true;
            }
            catch (Exception) { }   // no system events here: the next start or boost puts the position back
        }

        static void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend) return;
            lock (Gate)
            {
                ApplyPending(watchLog);
                if (File.Exists(PendingFile)) return;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                watching = false;
            }
        }

        public static string Describe()
        {
            Guid current;
            if (!TryGetActive(out current)) return "unknown";
            if (current == HighPerformance) return "High performance";
            if (current == FeatherScheme) return "Light Feather Gaming";
            if (current == new Guid("381b4222-f694-41f0-9685-ff5bb260df2e")) return "Balanced";
            if (current == new Guid("a1841308-3541-4fab-bc81-f71556f20b4a")) return "Power saver";
            return current.ToString();
        }
    }
}
