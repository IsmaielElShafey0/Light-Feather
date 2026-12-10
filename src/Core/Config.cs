using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace LightFeather
{
    /// <summary>Why <see cref="Store.Load{T}(string, bool, out LoadProblem)"/> returned nothing for a file that exists.</summary>
    internal enum LoadProblem
    {
        None,
        /// <summary>Another program has it open: it may be fine, so it is left as it is.</summary>
        InUse,
        /// <summary>It opened but is not a valid record, for example cut short by a crash.</summary>
        Damaged,
    }

    /// <summary>Where settings, the active-mode snapshot and the log live.</summary>
    internal static class Store
    {
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LightFeather");

        public static string ConfigFile { get { return Path.Combine(Dir, "config.json"); } }
        static string activeFile;
        /// <summary>The boost's journal. Development tests point it elsewhere, so they never look like a boost.</summary>
        public static string ActiveFile
        {
            get { return activeFile ?? Path.Combine(Dir, "active.json"); }
            set { activeFile = value; }
        }
        public static string LogFile { get { return Path.Combine(Dir, "log.txt"); } }

        /// <summary>The guard saves the journal while the boost's worker reads it: one at a time, or one side fails.</summary>
        static readonly object Gate = new object();

        /// <param name="trustedOnly">
        /// For files the elevated app acts on (the boost's journal, the game list): one that a program
        /// without admin rights could have planted is set aside instead of read.
        /// </param>
        public static T Load<T>(string file, bool trustedOnly = false) where T : class
        {
            LoadProblem problem;
            return Load<T>(file, trustedOnly, out problem);
        }

        /// <param name="problem">
        /// Why nothing came back although the file exists. A missing file, and one set aside as untrusted, give None.
        /// </param>
        public static T Load<T>(string file, bool trustedOnly, out LoadProblem problem) where T : class
        {
            problem = LoadProblem.None;
            lock (Gate)
            {
                try
                {
                    if (!File.Exists(file)) return null;
                    if (trustedOnly && !SafetyNet.Trusted(file))
                    {
                        SetAsideUntrusted(file);
                        return null;
                    }
                    Stream stream;
                    try { stream = File.OpenRead(file); }
                    catch
                    {
                        problem = File.Exists(file) ? LoadProblem.InUse : LoadProblem.None;
                        return null;
                    }
                    using (stream)
                    {
                        try { return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream); }
                        catch
                        {
                            problem = LoadProblem.Damaged;
                            return null;
                        }
                    }
                }
                catch
                {
                    if (File.Exists(file)) problem = LoadProblem.InUse;
                    return null;
                }
            }
        }

        public static void Save<T>(string file, T value)
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                string temp = file + ".tmp";
                // Never reuse a temp file: one left behind, or planted, keeps access rules that let others edit it.
                if (File.Exists(temp)) File.Delete(temp);
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, false, true, "  "))
                    {
                        new DataContractJsonSerializer(typeof(T)).WriteObject(writer, value);
                        writer.Flush();
                    }
                    // On disk before the rename, so a crash right after leaves the old file or the new one, never an empty one.
                    stream.Flush(true);
                }
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
                SafetyNet.Own(file);
            }
        }

        /// <summary>
        /// Moves a file that a program without admin rights could have planted or changed to name.untrusted, so it is
        /// never read, and logs it.
        /// </summary>
        public static void SetAsideUntrusted(string file)
        {
            lock (Gate)
            {
                try
                {
                    string aside = file + ".untrusted";
                    if (File.Exists(aside)) File.Delete(aside);
                    File.Move(file, aside);
                    Log.Write("Ignored " + Path.GetFileName(file) + ": it was not written by Light Feather with admin rights.");
                }
                catch { }
            }
        }

        /// <summary>
        /// Moves a file that cannot be read to name.bad (or a dated name next to an earlier one), so it is kept for a
        /// person to look at and nothing writes over it. Returns the new path, or null when it could not be moved.
        /// </summary>
        public static string SetAside(string file)
        {
            lock (Gate)
            {
                try
                {
                    string aside = file + ".bad";
                    if (File.Exists(aside))
                        aside = file + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".bad";
                    File.Move(file, aside);
                    return aside;
                }
                catch { return null; }
            }
        }
    }

    internal static class Log
    {
        static readonly object Gate = new object();
        public static event Action<string> Line;

        public static void Write(string message)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + message;
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(Store.Dir);
                    File.AppendAllText(Store.LogFile, line + Environment.NewLine);
                }
                catch { }
            }
            var handler = Line;
            if (handler != null) handler(line);
        }

        public static void TrimFile()
        {
            try
            {
                var info = new FileInfo(Store.LogFile);
                if (info.Exists && info.Length > 256 * 1024) info.Delete();
            }
            catch { }
        }
    }

    /// <summary>Everything the user can choose for one mode.</summary>
    [DataContract]
    internal sealed class Profile
    {
        /// <summary>Exe names the user wants left running.</summary>
        [DataMember] public List<string> Keep;
        /// <summary>Exe names the user wants closed even though a built-in rule would keep them.</summary>
        [DataMember] public List<string> Close;
        /// <summary>Anything running from these folders is left running.</summary>
        [DataMember] public List<string> KeepFolders;
        /// <summary>Extra (non-built-in) services the user chose to stop.</summary>
        [DataMember] public List<string> ServiceStop;
        /// <summary>Built-in services the user chose to leave running.</summary>
        [DataMember] public List<string> ServiceSkip;

        [DataMember] public bool CloseApps;
        [DataMember] public bool StopServices;
        [DataMember] public bool HighPerformancePower;
        [DataMember] public bool HideWallpaper;
        [DataMember] public bool DisableEffects;
        [DataMember] public bool GameTweaks;
        [DataMember] public bool FreeMemory;
        [DataMember] public bool CloseShell;
        [DataMember] public bool ForceClose;
        [DataMember] public bool ReopenOnExit;
        [DataMember] public bool ConfirmEnter;
        /// <summary>While the mode is on, end apps that start by themselves and re-stop services that come back.</summary>
        [DataMember] public bool BlockNew;
        /// <summary>Hold back what stays open (efficiency mode on the background cores, low memory and disk priority).</summary>
        [DataMember] public bool LimitBackground;
        /// <summary>
        /// Raise the game: above-normal CPU priority (for games with anti-cheat from their next launch), and from its
        /// next launch the high-performance GPU and Windows' optimizations for windowed games. These launch settings
        /// stay between boosts; turning this off takes them away.
        /// </summary>
        [DataMember] public bool BoostGame;
        /// <summary>
        /// Crisp picture: while the game is in front, sharper detail, more colour (NVIDIA digital vibrance) and contrast on
        /// its screen. Colour and contrast come from the display hardware; sharpening is a GPU filter over the game's
        /// picture. Off by default: it changes how games look.
        /// </summary>
        [DataMember] public bool CrispPicture;
        /// <summary>How strong the crisp picture is: 1 light, 2 medium, 3 strong.</summary>
        [DataMember] public int CrispStrength;
        /// <summary>
        /// The crisp picture's sharpening (AMD FidelityFX CAS over a full-screen or borderless game). It runs only while it
        /// costs the game no frames (SharpenGuard): while the game runs at up to 1.5 times the screen's refresh rate and
        /// the graphics card has room. On NVIDIA graphics a faster game is held at that rate from its next launch
        /// (FrameCap). It shows each frame one refresh later, so it can be turned off on its own, for competitive shooters.
        /// </summary>
        [DataMember] public bool CrispSharpen;
        /// <summary>Mark the game's network traffic as real-time (DSCP 46) while it is boosted, and cap the uploads of apps held back.</summary>
        [DataMember] public bool NetworkPriority;
        /// <summary>The laptop maker's performance mode (Dell G-Mode) during the boost.</summary>
        [DataMember] public bool LaptopPerformance;

        public Profile() { SetDefaults(); FixNulls(); }

        void SetDefaults()
        {
            BlockNew = true;
            LimitBackground = true;
            BoostGame = true;
            CrispPicture = false;
            CrispStrength = 2;   // medium
            CrispSharpen = true;
            NetworkPriority = true;
            LaptopPerformance = true;
            CloseApps = true;
            StopServices = true;
            HighPerformancePower = true;
            HideWallpaper = true;
            DisableEffects = true;
            GameTweaks = true;
            FreeMemory = true;
            CloseShell = false;
            ForceClose = false;
            ReopenOnExit = true;
            ConfirmEnter = true;
        }

        void FixNulls()
        {
            if (Keep == null) Keep = new List<string>();
            if (Close == null) Close = new List<string>();
            if (KeepFolders == null) KeepFolders = new List<string>();
            if (ServiceStop == null) ServiceStop = new List<string>();
            if (ServiceSkip == null) ServiceSkip = new List<string>();
        }

        // Settings missing from an older file keep their defaults.
        [OnDeserializing] void BeforeLoad(StreamingContext context) { SetDefaults(); }
        [OnDeserialized] void AfterLoad(StreamingContext context) { FixNulls(); }
    }

    [DataContract]
    internal sealed class Config
    {
        [DataMember] public Profile Gaming;
        /// <summary>Keep a Start menu shortcut so Windows Search finds the app.</summary>
        [DataMember] public bool StartMenuShortcut;
        /// <summary>Smart Boost is on: every game that starts is boosted, and the PC is restored when it ends.</summary>
        [DataMember] public bool SmartBoost;
        /// <summary>Exe paths the user marked as games, and as not games.</summary>
        [DataMember] public List<string> PinnedGames;
        [DataMember] public List<string> NotGames;

        public Config() { Gaming = new Profile(); StartMenuShortcut = true; FixNulls(); }

        void FixNulls()
        {
            if (Gaming == null) Gaming = new Profile();
            if (PinnedGames == null) PinnedGames = new List<string>();
            if (NotGames == null) NotGames = new List<string>();
        }

        [OnDeserializing] void BeforeLoad(StreamingContext context) { StartMenuShortcut = true; }
        [OnDeserialized] void AfterLoad(StreamingContext context) { FixNulls(); }

        /// <summary>When elevated, settings a program without admin rights could have written are not acted on.</summary>
        public static Config Load() { return Store.Load<Config>(Store.ConfigFile, true) ?? new Config(); }

        public void Save()
        {
            try { Store.Save(Store.ConfigFile, this); }
            catch (Exception ex) { Log.Write("Could not save settings: " + ex.Message); }
        }
    }

    /// <summary>An immutable copy of the lists in a profile, safe to read from a worker thread.</summary>
    internal sealed class Rules
    {
        public HashSet<string> Keep, Close, ServiceStop, ServiceSkip;
        public string[] Folders;

        public static Rules From(Profile p)
        {
            var r = new Rules
            {
                Keep = new HashSet<string>(p.Keep, StringComparer.OrdinalIgnoreCase),
                Close = new HashSet<string>(p.Close, StringComparer.OrdinalIgnoreCase),
                ServiceStop = new HashSet<string>(p.ServiceStop, StringComparer.OrdinalIgnoreCase),
                ServiceSkip = new HashSet<string>(p.ServiceSkip, StringComparer.OrdinalIgnoreCase),
            };
            var folders = new List<string>();
            foreach (var f in p.KeepFolders)
                if (!string.IsNullOrWhiteSpace(f)) folders.Add(f.TrimEnd('\\') + "\\");
            r.Folders = folders.ToArray();
            return r;
        }
    }

    // ---------- what gaming mode changed, so it can be put back ----------

    [DataContract]
    internal sealed class ClosedApp
    {
        [DataMember] public string Path;
        [DataMember] public string CommandLine;
    }

    [DataContract]
    internal sealed class SavedEffect
    {
        [DataMember] public string Name;
        [DataMember] public uint SetAction;
        [DataMember] public int Value;
    }

    [DataContract]
    internal sealed class SavedRegistry
    {
        [DataMember] public string Key;
        [DataMember] public string Name;
        [DataMember] public bool Existed;
        [DataMember] public int Value;
    }

    [DataContract]
    internal sealed class Snapshot
    {
        [DataMember] public string EnteredUtc;
        [DataMember] public long SessionStamp;
        [DataMember] public long AvailBefore;
        [DataMember] public long AvailAfter;

        [DataMember] public string PowerScheme;
        [DataMember] public bool PowerChanged;
        /// <summary>
        /// The power-mode position before the boost, a space, then AC or DC: the power source it belongs to. A record
        /// from 0.1.0 holds only the position.
        /// </summary>
        [DataMember] public string PowerOverlay;
        [DataMember] public bool OverlayChanged;

        [DataMember] public bool WallpaperHidden;
        [DataMember] public string WallpaperMethod;
        [DataMember] public string WallpaperPath;

        [DataMember] public List<SavedEffect> Effects;
        [DataMember] public int MinAnimate = -1;
        [DataMember] public List<SavedRegistry> Registry;

        [DataMember] public List<string> StoppedServices;
        [DataMember] public List<ClosedApp> ClosedApps;
        [DataMember] public int ClosedCount;
        [DataMember] public int LeftOpen;
        /// <summary>Background starts ended while the mode was on.</summary>
        [DataMember] public int Blocked;
        [DataMember] public bool ShellClosed;

        /// <summary>The game the boost is for (Smart Boost), or null for a boost without a game.</summary>
        [DataMember] public string GameTitle;
        [DataMember] public string GamePath;
        [DataMember] public uint GamePid;
        [DataMember] public long GameCreated;
        /// <summary>Started because a game was detected: it ends when the game ends.</summary>
        [DataMember] public bool Auto;
        /// <summary>
        /// Made with everything --settings-only turns off already off (no app closed, no service stopped): a window
        /// started later keeps the boost that way.
        /// </summary>
        [DataMember] public bool SettingsOnly;
        /// <summary>Processes held back or raised. Each is written before the change and again after it.</summary>
        [DataMember] public List<TreatedProcess> Treated;
        /// <summary>Wallpaper Engine's exe when its wallpaper was stopped, so it can be played again.</summary>
        [DataMember] public string LiveWallpaper;
        /// <summary>Lines for the window: what the game needs and why it was kept.</summary>
        [DataMember] public List<string> Kept;
        /// <summary>SID of the signed-in user whose settings the boost changed, or null when it was not known.</summary>
        [DataMember] public string UserSid;
        /// <summary>The QoS policy that marks the game's traffic (network priority), and the exe it marks; null when none.</summary>
        [DataMember] public string QosPolicy;
        [DataMember] public string QosPath;
        /// <summary>
        /// The laptop's thermal mode and its G-Mode switch before the boost turned G-Mode on (-1: not known), and whether
        /// it did.
        /// </summary>
        [DataMember] public int ThermalProfile = -1;
        [DataMember] public int GameShift = -1;
        [DataMember] public bool ThermalChanged;
        /// <summary>The upload caps on apps held back during the boost (network priority): their policy names.</summary>
        [DataMember] public List<string> QosCaps;

        public Snapshot() { FixNulls(); }

        void FixNulls()
        {
            if (Effects == null) Effects = new List<SavedEffect>();
            if (Registry == null) Registry = new List<SavedRegistry>();
            if (StoppedServices == null) StoppedServices = new List<string>();
            if (ClosedApps == null) ClosedApps = new List<ClosedApp>();
            if (Treated == null) Treated = new List<TreatedProcess>();
            if (Kept == null) Kept = new List<string>();
            if (QosCaps == null) QosCaps = new List<string>();
        }

        [OnDeserializing] void BeforeLoad(StreamingContext context) { MinAnimate = -1; ThermalProfile = -1; GameShift = -1; }
        [OnDeserialized] void AfterLoad(StreamingContext context) { FixNulls(); }

        public void Save() { Store.Save(Store.ActiveFile, this); }
    }
}
