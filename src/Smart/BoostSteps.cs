using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.ServiceProcess;
using Microsoft.Win32;

namespace LightFeather
{
    // ---------------------------------------------------------------- games Light Feather has seen

    /// <summary>A game Smart Boost has boosted, and what it set up for the game's next launch.</summary>
    [DataContract]
    internal sealed class GameRecord
    {
        [DataMember] public string Exe;
        [DataMember] public string Title;
        [DataMember] public string LastPlayedUtc;
        [DataMember] public int Sessions;
        /// <summary>Anti-cheat was found, so the running game is never opened for changes.</summary>
        [DataMember] public bool Protected;
        /// <summary>
        /// Anti-cheat that protects whatever game runs while its driver does was running (only a guess). For an exe name
        /// too common for a launch setting, this alone keeps the game from being opened: a later launch may be checked
        /// before the driver loads.
        /// </summary>
        [DataMember] public bool Guessed;
        /// <summary>Light Feather set the game to start at above-normal priority; how to undo it follows.</summary>
        [DataMember] public bool LaunchPriority;
        [DataMember] public bool KeyCreated, PerfCreated;
        [DataMember] public int OldPriority = -1;
        /// <summary>Light Feather chose the high-performance GPU for the game (hybrid laptops).</summary>
        [DataMember] public bool GpuPreferenceSet;
        /// <summary>Light Feather turned on Windows' optimizations for windowed games for it.</summary>
        [DataMember] public bool WindowedOptimizationSet;
        /// <summary>The frame rate cap Light Feather set in the game's NVIDIA profile while sharpening is on, 0 for none (FrameCap).</summary>
        [DataMember] public int FrameCap;
        /// <summary>When that cap was set, as a UTC FILETIME: a game started later runs with it.</summary>
        [DataMember] public long FrameCapSet;
        /// <summary>The NVIDIA profile Light Feather made for the game to hold that cap; null when the game had one.</summary>
        [DataMember] public string FrameCapProfile;
        /// <summary>GraphicsApi flags read from the game's files, with bit 30 set once read; 0 = not read yet.</summary>
        [DataMember] public int ApiFlags;
        /// <summary>Frame statistics of the latest boosted sessions, oldest first.</summary>
        [DataMember] public List<FrameSummary> FrameHistory;

        [OnDeserializing] void BeforeLoad(StreamingContext context) { OldPriority = -1; }
    }

    [DataContract]
    internal sealed class GameBook
    {
        [DataMember] public List<GameRecord> Games;

        public GameBook() { Games = new List<GameRecord>(); }

        [OnDeserialized] void AfterLoad(StreamingContext context) { if (Games == null) Games = new List<GameRecord>(); }

        static string filePath;
        /// <summary>The game list. Development tests point it elsewhere, so they never change the real one.</summary>
        public static string FilePath
        {
            get { return filePath ?? Path.Combine(Store.Dir, "games.json"); }
            set { filePath = value; }
        }

        /// <summary>
        /// The list exists but could not be read: this book is empty and is never saved, so the records that undo
        /// earlier launch settings are not written over. Not stored.
        /// </summary>
        public bool Unreadable { get; private set; }

        /// <summary>A new book when there is no list yet. A damaged list is kept as games.json.bad; one in use is left.</summary>
        public static GameBook Load()
        {
            LoadProblem problem;
            var book = Store.Load<GameBook>(FilePath, true, out problem);
            if (book != null) return book;
            if (problem == LoadProblem.None) return new GameBook();
            string kept = problem == LoadProblem.Damaged ? Store.SetAside(FilePath) : null;
            Log.Write(kept != null
                ? "The game list was damaged and was kept as " + kept + ". Launch settings it recorded stay in place; a new list starts with the next boost."
                : "Could not read the game list; it is left as it is.");
            return new GameBook { Unreadable = true };
        }

        /// <summary>False when the list was not saved: then nothing it would record may be changed.</summary>
        public bool Save()
        {
            if (Unreadable) return false;
            try
            {
                Store.Save(FilePath, this);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("Could not save the game list: " + ex.Message);
                return false;
            }
        }

        public GameRecord Find(string exe)
        {
            return exe == null ? null : Games.FirstOrDefault(g => string.Equals(g.Exe, exe, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Records a boosted session of the game and returns its record.</summary>
        public GameRecord Played(GameSession game)
        {
            var record = Find(game.ExePath);
            if (record == null) Games.Add(record = new GameRecord { Exe = game.ExePath });
            record.Title = game.Title;
            record.LastPlayedUtc = DateTime.UtcNow.ToString("o");
            record.Sessions++;
            // A guess still protects later launches, which may be checked before the driver loads. For an exe name too
            // common for a launch setting it is kept as a guess only, so the record does not claim the anti-cheat was found.
            record.Protected |= game.Protected && !(game.GuessedProtection && !GameLaunch.CanSet(game.ExePath));
            record.Guessed |= game.GuessedProtection;
            return record;
        }
    }

    /// <summary>
    /// Raises a game's priority without opening the game: Windows applies Image File Execution Options
    /// PerfOptions when it creates the process. Process Lasso relies on the same mechanism and it is not
    /// known to trouble anti-cheat. It takes effect from the game's next launch and stays between boosts,
    /// until the user turns raising the game, or Smart Boost, off.
    /// </summary>
    internal static class GameLaunch
    {
        const string Ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
        const int AboveNormal = 6;

        /// <summary>Names too common to tie a setting to: the option applies to every exe with the name.</summary>
        static readonly HashSet<string> Generic = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "game.exe", "client.exe", "main.exe", "launcher.exe", "start.exe", "play.exe", "app.exe", "run.exe",
            "win64.exe", "win32.exe", "x64.exe", "x86.exe", "shipping.exe", "java.exe", "javaw.exe", "nw.exe",
            "electron.exe", "python.exe", "pythonw.exe", "node.exe", "unity.exe", "godot.exe", "love.exe", "game_x64.exe",
            "bin.exe", "engine.exe", "application.exe", "setup.exe", "update.exe", "updater.exe",
        };

        public static bool CanSet(string exePath)
        {
            if (string.IsNullOrEmpty(exePath) || exePath.StartsWith(ProcessScanner.WinDir, StringComparison.OrdinalIgnoreCase)) return false;
            string name = Path.GetFileName(exePath);
            return name.Length > 4 && !Generic.Contains(name) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }

        static RegistryKey Root(bool write)
        {
            var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            try { return hklm.OpenSubKey(Ifeo, write); }
            finally { hklm.Dispose(); }
        }

        /// <summary>The CpuPriorityClass set for an exe name, or -1.</summary>
        public static int Current(string exePath)
        {
            try
            {
                using (var root = Root(false))
                using (var perf = root == null ? null : root.OpenSubKey(Path.GetFileName(exePath) + @"\PerfOptions"))
                {
                    object value = perf == null ? null : perf.GetValue("CpuPriorityClass");
                    return value is int ? (int)value : -1;
                }
            }
            catch { return -1; }
        }

        /// <summary>
        /// Sets the game to start at above-normal priority. The record is saved before the registry is
        /// touched, so the change can always be undone. A priority someone else set is left alone.
        /// </summary>
        public static bool Set(GameRecord record, GameBook book, Action<string> log)
        {
            if (record.LaunchPriority || !Program.Elevated || !CanSet(record.Exe)) return false;
            string name = Path.GetFileName(record.Exe);
            try
            {
                using (var root = Root(true))
                {
                    if (root == null) return false;
                    var exeKey = root.OpenSubKey(name, true);
                    var perf = exeKey == null ? null : exeKey.OpenSubKey("PerfOptions", true);
                    object old = perf == null ? null : perf.GetValue("CpuPriorityClass");
                    if (old != null)
                    {
                        if (perf != null) perf.Dispose();
                        if (exeKey != null) exeKey.Dispose();
                        if (!(old is int) || (int)old != AboveNormal)
                            log(record.Title + " already has a start-up priority set by other software; left as it is.");
                        return false;
                    }

                    record.KeyCreated = exeKey == null;
                    record.PerfCreated = perf == null;
                    record.OldPriority = -1;
                    record.LaunchPriority = true;

                    try
                    {
                        if (!book.Save())
                        {
                            record.LaunchPriority = false;
                            return false;
                        }
                        if (exeKey == null) exeKey = root.CreateSubKey(name);
                        if (perf == null) perf = exeKey.CreateSubKey("PerfOptions");
                        perf.SetValue("CpuPriorityClass", AboveNormal, RegistryValueKind.DWord);
                    }
                    finally
                    {
                        if (perf != null) perf.Dispose();
                        if (exeKey != null) exeKey.Dispose();
                    }
                }
                log(record.Title + " will start at above-normal priority from its next launch.");
                return true;
            }
            catch (Exception ex)
            {
                log("Could not set " + record.Title + "'s start-up priority: " + Format.Error(ex));
                return false;
            }
        }

        /// <summary>Takes the start-up priority away again, deleting only the keys Light Feather created.</summary>
        public static bool Remove(GameRecord record, GameBook book, Action<string> log)
        {
            if (!record.LaunchPriority) return true;
            string name = Path.GetFileName(record.Exe);
            try
            {
                using (var root = Root(true))
                {
                    if (root == null) return false;
                    using (var exeKey = root.OpenSubKey(name, true))
                    {
                        if (exeKey != null)
                        {
                            using (var perf = exeKey.OpenSubKey("PerfOptions", true))
                            {
                                if (perf != null)
                                {
                                    object value = perf.GetValue("CpuPriorityClass");
                                    if (value is int && (int)value == AboveNormal)
                                    {
                                        if (record.OldPriority >= 0) perf.SetValue("CpuPriorityClass", record.OldPriority, RegistryValueKind.DWord);
                                        else perf.DeleteValue("CpuPriorityClass", false);
                                    }
                                }
                            }
                            if (record.PerfCreated) DeleteIfEmpty(exeKey, "PerfOptions");
                        }
                    }
                    if (record.KeyCreated) DeleteIfEmpty(root, name);
                }
                record.LaunchPriority = false;
                book.Save();
                log(record.Title + " starts at normal priority again.");
                return true;
            }
            catch (Exception ex)
            {
                log("Could not remove " + record.Title + "'s start-up priority: " + Format.Error(ex));
                return false;
            }
        }

        static void DeleteIfEmpty(RegistryKey parent, string name)
        {
            using (var key = parent.OpenSubKey(name))
            {
                if (key == null || key.ValueCount > 0 || key.SubKeyCount > 0) return;
            }
            parent.DeleteSubKey(name, false);
        }
    }

    // ---------------------------------------------------------------- live wallpaper

    /// <summary>Wallpaper Engine draws all the time; its own command stops it and starts it again.</summary>
    internal static class LiveWallpaper
    {
        public static void Pause(Proc engine, Snapshot snap, Action<string> log)
        {
            if (engine.Path == null || !File.Exists(engine.Path)) return;
            snap.LiveWallpaper = engine.Path;
            snap.Save();
            if (Deelevate.Launch("\"" + engine.Path + "\" -control stop", Path.GetDirectoryName(engine.Path), log))
                log("Wallpaper Engine paused.");
        }

        public static void Resume(Snapshot snap, Action<string> log)
        {
            string path = snap.LiveWallpaper;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            if (!string.Equals(Path.GetFileName(path), "wallpaper64.exe", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(Path.GetFileName(path), "wallpaper32.exe", StringComparison.OrdinalIgnoreCase)) return;
            if (Deelevate.Launch("\"" + path + "\" -control play", Path.GetDirectoryName(path), log)) log("Wallpaper Engine playing again.");
        }
    }

    // ---------------------------------------------------------------- screen stays on

    /// <summary>
    /// Keeps the screen and the PC awake while a game runs, so playing with a controller does not let the
    /// display time out. Windows drops the request by itself if Light Feather exits.
    /// </summary>
    internal static class DisplayRequest
    {
        const int PowerRequestDisplayRequired = 0, PowerRequestSystemRequired = 1;
        const uint POWER_REQUEST_CONTEXT_VERSION = 0, POWER_REQUEST_CONTEXT_SIMPLE_STRING = 0x1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct REASON_CONTEXT
        {
            public uint Version;
            public uint Flags;
            public string SimpleReasonString;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr PowerCreateRequest(ref REASON_CONTEXT context);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool PowerSetRequest(IntPtr request, int type);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool PowerClearRequest(IntPtr request, int type);

        static readonly object Gate = new object();
        static IntPtr request = IntPtr.Zero;

        public static void On()
        {
            lock (Gate)
            {
                if (request != IntPtr.Zero) return;
                var reason = new REASON_CONTEXT
                {
                    Version = POWER_REQUEST_CONTEXT_VERSION,
                    Flags = POWER_REQUEST_CONTEXT_SIMPLE_STRING,
                    SimpleReasonString = "Light Feather: a game is running",
                };
                IntPtr handle = PowerCreateRequest(ref reason);
                if (handle == IntPtr.Zero || handle == Native.Invalid) return;
                PowerSetRequest(handle, PowerRequestDisplayRequired);
                PowerSetRequest(handle, PowerRequestSystemRequired);
                request = handle;
            }
        }

        public static void Off()
        {
            lock (Gate)
            {
                if (request == IntPtr.Zero) return;
                PowerClearRequest(request, PowerRequestDisplayRequired);
                PowerClearRequest(request, PowerRequestSystemRequired);
                Native.CloseHandle(request);
                request = IntPtr.Zero;
            }
        }
    }

    // ---------------------------------------------------------------- services left running

    internal static class ServiceRules
    {
        static readonly string[] UpdateServices = { "wuauserv", "UsoSvc", "BITS", "DoSvc" };

        /// <summary>Signs that Windows or an installer is installing something right now.</summary>
        static readonly HashSet<string> Installing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "tiworker.exe", "trustedinstaller.exe", "msiexec.exe", "setuphost.exe", "setupprep.exe", "windows10upgraderapp.exe",
        };

        /// <summary>
        /// Services that stay running even if they are ticked: what the game needs, anti-cheat, the update
        /// services while an update or installer is busy (stopping them mid-install can break it), the
        /// print spooler while documents wait to print, and the services of a virtual machine that runs
        /// (<see cref="VmHosts"/>).
        /// </summary>
        public static HashSet<string> Exceptions(Needs needs, List<Proc> procs, Action<string> log)
        {
            return Exceptions(needs, procs, null, log);
        }

        /// <summary>
        /// As above, and while a VPN is connected (inUse.VpnUp) also every running service of a VPN client, found by
        /// its program's path: many are not named after their program (MullvadVPN runs mullvad-daemon.exe). Each
        /// argument but log may be null.
        /// </summary>
        public static HashSet<string> Exceptions(Needs needs, List<Proc> procs, InUseReport inUse, Action<string> log)
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (needs != null) keep.UnionWith(needs.Services);

            var vpn = new List<string>();
            RegistryKey services = null;
            if (inUse != null && inUse.VpnUp)
                try { services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"); } catch { }
            try
            {
                foreach (var sc in ServiceController.GetServices())
                {
                    using (sc)
                    {
                        if (GameKnowledge.IsAntiCheatService(sc.ServiceName)) keep.Add(sc.ServiceName);
                        else if (services != null && IsVpnService(services, sc) && keep.Add(sc.ServiceName)) vpn.Add(sc.ServiceName);
                    }
                }
            }
            catch { }
            finally { if (services != null) services.Dispose(); }
            if (vpn.Count > 0) log("A VPN is connected, so its services stay on: " + string.Join(", ", vpn) + ".");
            // A fresh list: at boost start procs was read before apps were closed, and a VM may have booted since.
            keep.UnionWith(VmHosts.Keep(null, log));

            string busy = procs == null ? null : procs.Where(p => Installing.Contains(p.Name)).Select(p => p.Name).FirstOrDefault();
            if (busy != null)
            {
                keep.UnionWith(UpdateServices);
                log("Windows or an installer is installing something (" + busy + "), so update services stay on.");
            }

            if (PrintJobsWaiting())
            {
                keep.Add("Spooler");
                log("Documents are waiting to print, so the print spooler stays on.");
            }
            return keep;
        }

        /// <summary>A running service whose program's path is a VPN client's (GameKnowledge.VpnPaths).</summary>
        static bool IsVpnService(RegistryKey services, ServiceController sc)
        {
            try
            {
                if (sc.Status == ServiceControllerStatus.Stopped) return false;
                using (var key = services.OpenSubKey(sc.ServiceName))
                {
                    string image = key == null ? null : key.GetValue("ImagePath") as string;
                    return image != null && GameKnowledge.IsVpnClient(image.ToLowerInvariant());
                }
            }
            catch { return false; }
        }

        static bool PrintJobsWaiting()
        {
            try
            {
                string spool = Path.Combine(ProcessScanner.WinDir, @"System32\spool\PRINTERS");
                return Directory.Exists(spool) && Directory.EnumerateFiles(spool, "*.SPL").Any();
            }
            catch { return false; }
        }
    }
}
