using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace LightFeather
{
    /// <summary>Where settings, the active-mode snapshot and the log live.</summary>
    internal static class Store
    {
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LightFeather");

        public static string ConfigFile { get { return Path.Combine(Dir, "config.json"); } }
        public static string ActiveFile { get { return Path.Combine(Dir, "active.json"); } }
        public static string LogFile { get { return Path.Combine(Dir, "log.txt"); } }

        public static T Load<T>(string file) where T : class
        {
            try
            {
                if (!File.Exists(file)) return null;
                using (var stream = File.OpenRead(file))
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
            }
            catch { return null; }
        }

        public static void Save<T>(string file, T value)
        {
            Directory.CreateDirectory(Dir);
            string temp = file + ".tmp";
            using (var stream = File.Create(temp))
            using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, true, true, "  "))
                new DataContractJsonSerializer(typeof(T)).WriteObject(writer, value);
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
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

        public Profile() { SetDefaults(); FixNulls(); }

        void SetDefaults()
        {
            BlockNew = true;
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

        public Config() { Gaming = new Profile(); StartMenuShortcut = true; }

        [OnDeserializing] void BeforeLoad(StreamingContext context) { StartMenuShortcut = true; }
        [OnDeserialized] void AfterLoad(StreamingContext context) { if (Gaming == null) Gaming = new Profile(); }

        public static Config Load() { return Store.Load<Config>(Store.ConfigFile) ?? new Config(); }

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

        public Snapshot() { FixNulls(); }

        void FixNulls()
        {
            if (Effects == null) Effects = new List<SavedEffect>();
            if (Registry == null) Registry = new List<SavedRegistry>();
            if (StoppedServices == null) StoppedServices = new List<string>();
            if (ClosedApps == null) ClosedApps = new List<ClosedApp>();
        }

        [OnDeserializing] void BeforeLoad(StreamingContext context) { MinAnimate = -1; }
        [OnDeserialized] void AfterLoad(StreamingContext context) { FixNulls(); }

        public void Save() { Store.Save(Store.ActiveFile, this); }
    }
}
