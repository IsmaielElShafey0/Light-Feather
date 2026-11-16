using System;
using System.Runtime.InteropServices;
using System.Text;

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

        // Undocumented but stable since Windows 10 1709; guarded with try/catch below.
        [DllImport("powrprof.dll")]
        static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);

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

        public static void Apply(Snapshot snap, Action<string> log)
        {
            // Power-mode slider (matters on laptops that only offer the Balanced plan).
            try
            {
                Guid overlay;
                if (PowerGetEffectiveOverlayScheme(out overlay) == 0)
                {
                    snap.PowerOverlay = overlay.ToString();
                    Guid best = BestPerformanceOverlay;
                    if (overlay != best && PowerSetActiveOverlayScheme(ref best) == 0) snap.OverlayChanged = true;
                }
            }
            catch (EntryPointNotFoundException) { }

            Guid current;
            if (!TryGetActive(out current)) { log("Could not read the current power plan."); return; }
            snap.PowerScheme = current.ToString();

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

        public static void Restore(Snapshot snap, Action<string> log)
        {
            Guid scheme;
            if (snap.PowerChanged && Guid.TryParse(snap.PowerScheme, out scheme))
                log(SetActive(scheme) ? "Power plan restored." : "Could not restore the previous power plan.");

            Guid overlay;
            if (snap.OverlayChanged && Guid.TryParse(snap.PowerOverlay, out overlay))
            {
                try { PowerSetActiveOverlayScheme(ref overlay); }
                catch (EntryPointNotFoundException) { }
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
