using System;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>
    /// On a laptop whose integrated GPU is active next to a discrete one, Windows can run a game on the
    /// integrated GPU, the biggest graphics loss there is. The per-app choice from Settings, Display,
    /// Graphics fixes it. Windows reads it when the game starts, so it applies from the next launch. Like the
    /// start-up priority it is recorded in the game list and stays between boosts, until the user turns raising
    /// the game, or Smart Boost, off. It never touches the game itself, so it is safe with anti-cheat.
    /// (notes/smart-boost/research/gpu.md, section 2)
    /// </summary>
    internal static class GpuChoice
    {
        const string PreferencesKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
        const string Token = "GpuPreference", HighPerformance = "2";

        /// <summary>
        /// An integrated GPU is active next to a discrete one. A laptop switched to the discrete GPU only
        /// (a MUX switch) shows no integrated GPU at all, and a desktop with one card has nothing to choose.
        /// </summary>
        public static bool IsHybrid()
        {
            try
            {
                var e = new ENUMADAPTERS2();
                if (D3DKMTEnumAdapters2(ref e) != 0 || e.Count == 0) return false;
                int size = Marshal.SizeOf(typeof(ADAPTERINFO));
                e.Adapters = Marshal.AllocHGlobal(size * (int)e.Count);
                try
                {
                    if (D3DKMTEnumAdapters2(ref e) != 0) return false;
                    bool integrated = false, discrete = false;
                    for (int i = 0; i < e.Count; i++)
                    {
                        var info = (ADAPTERINFO)Marshal.PtrToStructure(e.Adapters + i * size, typeof(ADAPTERINFO));
                        uint type = AdapterType(info.Handle);
                        var close = new CLOSEADAPTER { Handle = info.Handle };
                        D3DKMTCloseAdapter(ref close);
                        if ((type & SoftwareDevice) != 0) continue;
                        integrated |= (type & HybridIntegrated) != 0;
                        discrete |= (type & HybridDiscrete) != 0;
                    }
                    return integrated && discrete;
                }
                finally { Marshal.FreeHGlobal(e.Adapters); }
            }
            catch { return false; }
        }

        /// <summary>
        /// Sets the game to start on the high-performance GPU, on hybrid laptops only. A choice already
        /// made (by the user in Settings, or by Windows) is left alone.
        /// </summary>
        public static void PreferFastGpu(GameRecord record, GameBook book, Action<string> log)
        {
            if (record.GpuPreferenceSet || string.IsNullOrEmpty(record.Exe) || !IsHybrid()) return;
            try
            {
                using (var user = UserHive.OpenWritable())
                using (var key = user.CreateSubKey(PreferencesKey))
                {
                    object raw = key.GetValue(record.Exe);
                    if (raw != null && !(raw is string)) return;
                    string old = (string)raw ?? "";
                    if (Value(old, Token) != null) return;

                    // Set only once the record that takes it away again is saved.
                    record.GpuPreferenceSet = true;
                    if (!book.Save())
                    {
                        record.GpuPreferenceSet = false;
                        return;
                    }
                    key.SetValue(record.Exe, Join(Tokens(old).Concat(new[] { Token + "=" + HighPerformance })), RegistryValueKind.String);
                }
                log(record.Title + " will run on the high-performance GPU from its next launch.");
            }
            catch (Exception ex) { log("Could not choose the high-performance GPU for " + record.Title + ": " + Format.Error(ex)); }
        }

        /// <summary>Takes the choice away again, if it is still the one Light Feather made; other settings in the entry stay.</summary>
        public static void Remove(GameRecord record, GameBook book, Action<string> log)
        {
            if (!record.GpuPreferenceSet) return;
            try
            {
                using (var user = UserHive.OpenWritable())
                using (var key = user.OpenSubKey(PreferencesKey, true))
                {
                    string current = key == null ? null : key.GetValue(record.Exe) as string;
                    if (current != null && Value(current, Token) == HighPerformance)
                    {
                        var rest = Tokens(current).Where(t => !Named(t, Token)).ToList();
                        if (rest.Count == 0) key.DeleteValue(record.Exe, false);
                        else key.SetValue(record.Exe, Join(rest), RegistryValueKind.String);
                    }
                }
                record.GpuPreferenceSet = false;
                book.Save();
                log(record.Title + " no longer has a GPU chosen by Light Feather.");
            }
            catch (Exception ex) { log("Could not remove the GPU choice for " + record.Title + ": " + Format.Error(ex)); }
        }

        // ------------------------------------------------------------ "name=value;" strings

        static string[] Tokens(string s)
        {
            return s.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t.Length > 0).ToArray();
        }

        static bool Named(string token, string name)
        {
            int eq = token.IndexOf('=');
            return string.Equals(eq < 0 ? token : token.Substring(0, eq), name, StringComparison.OrdinalIgnoreCase);
        }

        static string Value(string s, string name)
        {
            var token = Tokens(s).FirstOrDefault(t => Named(t, name));
            if (token == null) return null;
            int eq = token.IndexOf('=');
            return eq < 0 ? "" : token.Substring(eq + 1);
        }

        static string Join(System.Collections.Generic.IEnumerable<string> tokens) { return string.Concat(tokens.Select(t => t + ";")); }

        // ------------------------------------------------------------ D3DKMT (gdi32), read-only

        const uint KMTQAITYPE_ADAPTERTYPE = 15;
        const uint SoftwareDevice = 1 << 2, HybridDiscrete = 1 << 4, HybridIntegrated = 1 << 5;

        [StructLayout(LayoutKind.Sequential)]
        struct ADAPTERINFO { public uint Handle; public uint LuidLow; public int LuidHigh; public uint Sources; public int PreciseRegions; }

        [StructLayout(LayoutKind.Sequential)]
        struct ENUMADAPTERS2 { public uint Count; public IntPtr Adapters; }

        [StructLayout(LayoutKind.Sequential)]
        struct QUERYADAPTERINFO { public uint Handle; public uint Type; public IntPtr Data; public uint Size; }

        [StructLayout(LayoutKind.Sequential)]
        struct CLOSEADAPTER { public uint Handle; }

        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref ENUMADAPTERS2 enumerate);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO query);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CLOSEADAPTER close);

        static uint AdapterType(uint handle)
        {
            IntPtr data = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(data, 0);
                var query = new QUERYADAPTERINFO { Handle = handle, Type = KMTQAITYPE_ADAPTERTYPE, Data = data, Size = 4 };
                return D3DKMTQueryAdapterInfo(ref query) == 0 ? (uint)Marshal.ReadInt32(data) : 0;
            }
            finally { Marshal.FreeHGlobal(data); }
        }

        // ------------------------------------------------------------ optimizations for windowed games

        const string SwapToken = "SwapEffectUpgradeEnable", GlobalSettings = "DirectXUserGlobalSettings";
        const int ApiRead = 1 << 30;

        /// <summary>
        /// Turns on Windows' "optimizations for windowed games" for one DirectX 10 or 11 game: in a window or a
        /// borderless window it then presents with the flip model instead of an extra copy through the desktop
        /// compositor, which Microsoft says cuts latency and which lets it use variable refresh rate. Windows reads
        /// it when the game starts, so it applies from the next launch. A choice already made for this game, or for
        /// every game, is left alone (VALORANT, for one, comes opted out). (notes/smart-boost/research/gpu.md, section 6)
        /// </summary>
        public static void PreferWindowedOptimizations(GameRecord record, GameBook book, Action<string> log)
        {
            if (record.WindowedOptimizationSet || string.IsNullOrEmpty(record.Exe)) return;
            if (!WindowedOptimizationsApply(record, book)) return;
            try
            {
                using (var user = UserHive.OpenWritable())
                using (var key = user.CreateSubKey(PreferencesKey))
                {
                    if (Value(key.GetValue(GlobalSettings) as string ?? "", SwapToken) != null) return;   // chosen for every game
                    object raw = key.GetValue(record.Exe);
                    if (raw != null && !(raw is string)) return;
                    string old = (string)raw ?? "";
                    if (Value(old, SwapToken) != null) return;

                    // Set only once the record that takes it away again is saved.
                    record.WindowedOptimizationSet = true;
                    if (!book.Save())
                    {
                        record.WindowedOptimizationSet = false;
                        return;
                    }
                    key.SetValue(record.Exe, Join(Tokens(old).Concat(new[] { SwapToken + "=1" })), RegistryValueKind.String);
                }
                log(record.Title + " gets Windows' optimizations for windowed games from its next launch: "
                    + "played in a window or borderless, its frames reach the screen sooner.");
            }
            catch (Exception ex) { log("Could not turn on windowed-game optimizations for " + record.Title + ": " + Format.Error(ex)); }
        }

        /// <summary>Takes the setting away again, if it is still the one Light Feather made; other settings in the entry stay.</summary>
        public static void RemoveWindowedOptimizations(GameRecord record, GameBook book, Action<string> log)
        {
            if (!record.WindowedOptimizationSet) return;
            try
            {
                using (var user = UserHive.OpenWritable())
                using (var key = user.OpenSubKey(PreferencesKey, true))
                {
                    string current = key == null ? null : key.GetValue(record.Exe) as string;
                    if (current != null && Value(current, SwapToken) == "1")
                    {
                        var rest = Tokens(current).Where(t => !Named(t, SwapToken)).ToList();
                        if (rest.Count == 0) key.DeleteValue(record.Exe, false);
                        else key.SetValue(record.Exe, Join(rest), RegistryValueKind.String);
                    }
                }
                record.WindowedOptimizationSet = false;
                book.Save();
                log(record.Title + " no longer has windowed-game optimizations set by Light Feather.");
            }
            catch (Exception ex) { log("Could not remove the windowed-game setting for " + record.Title + ": " + Format.Error(ex)); }
        }

        /// <summary>One line for the dry run, read-only.</summary>
        public static string DescribeWindowed(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return "no game";
            var api = GraphicsApis.Guess(exe);
            string apis = GraphicsApis.Describe(api);
            if (!GraphicsApis.WindowedOptimizationsApply(api)) return apis + ": windowed-game optimizations do not apply";
            using (var user = UserHive.Open())
            using (var key = user.OpenSubKey(PreferencesKey))
            {
                string global = key == null ? null : Value(key.GetValue(GlobalSettings) as string ?? "", SwapToken);
                if (global != null) return apis + ": windowed-game optimizations " + (global == "1" ? "on" : "off") + " for every game (left alone)";
                string mine = key == null ? null : Value(key.GetValue(exe) as string ?? "", SwapToken);
                if (mine != null) return apis + ": windowed-game optimizations already " + (mine == "1" ? "on" : "off") + " for this game";
            }
            return apis + ": windowed-game optimizations would be turned on for its next launch";
        }

        /// <summary>The game's graphics API, read from its files once and kept in the game list.</summary>
        static bool WindowedOptimizationsApply(GameRecord record, GameBook book)
        {
            if ((record.ApiFlags & ApiRead) == 0)
            {
                record.ApiFlags = (int)GraphicsApis.Guess(record.Exe) | ApiRead;
                book.Save();
            }
            return GraphicsApis.WindowedOptimizationsApply((GraphicsApi)(record.ApiFlags & ~ApiRead));
        }
    }
}
