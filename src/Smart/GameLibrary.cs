using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Text;
using System.Xml;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>
    /// Read-only index of installed games (notes/smart-boost/research/detect.md, sections 1 and 4): each store's
    /// install records, and Windows' own game list (GameConfigStore, the recent-games list, KnownGameList.bin).
    /// <see cref="Load"/> reads everything once. The lookups touch no disk (except the first known-list lookup;
    /// SteamRunningAppId reads one registry value) and are safe from any thread. Nothing here writes the registry or
    /// files, and no process is opened.
    /// </summary>
    internal sealed class GameLibrary
    {
        // ------------------------------------------------------------ built-in knowledge

        const string SteamKey = @"Software\Valve\Steam";

        static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        /// <summary>Steam apps that are not games: redistributables, Wallpaper Engine, Wallpaper Alive, controller configs, Linux runtimes.</summary>
        static readonly HashSet<int> SteamNotGames = new HashSet<int> { 228980, 431960, 2003310, 241100, 1070560, 1391110, 1628350 };

        /// <summary>Steam apps kept while a game runs: SteamVR, Lossless Scaling.</summary>
        static readonly HashSet<int> SteamCompanions = new HashSet<int> { 250820, 993090 };

        /// <summary>The same apps by folder under steamapps\common, for folders without a manifest.</summary>
        static readonly HashSet<string> NotGameFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Steamworks Shared", "Steam Controller Configs", "wallpaper_engine", "Wallpaper Alive",
            "SteamLinuxRuntime", "SteamLinuxRuntime_soldier", "SteamLinuxRuntime_sniper",
        };

        static readonly HashSet<string> CompanionFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SteamVR", "Lossless Scaling" };

        /// <summary>Where Steam libraries usually sit on a drive. libraryfolders.vdf can miss one (this PC's D:\SteamLibrary).</summary>
        static readonly string[] SteamGuesses = { "SteamLibrary", "Steam", @"Games\Steam", @"Program Files (x86)\Steam", @"Program Files\Steam" };

        /// <summary>Launchers EA and Blizzard list among their installs.</summary>
        static readonly HashSet<string> Launchers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "EA app", "EA Desktop", "Origin", "Battle.net" };

        /// <summary>Folders that hold many apps. A record naming one as a game's folder is wrong, and would claim every exe below it.</summary>
        static readonly HashSet<string> Containers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Program Files", "Program Files (x86)", "ProgramData", "Users", "AppData", "Local", "Roaming", "WindowsApps",
            "Games", "steamapps", "common", "SteamLibrary", "Steam", "Epic Games", "GOG Games", "GOG Galaxy", "Riot Games",
            "Electronic Arts", "EA Games", "Origin Games", "Ubisoft", "Ubisoft Game Launcher", "Rockstar Games", "XboxGames",
        };

        /// <summary>Lower-case exe names too generic to trust alone in Windows' known-game list: names many games use, engines, runtimes, bootstrappers.</summary>
        static readonly HashSet<string> GenericNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "game.exe", "client.exe", "main.exe", "nw.exe", "java.exe", "javaw.exe", "launcher.exe", "start.exe", "play.exe",
            "app.exe", "win64.exe", "x64.exe", "shipping.exe", "launch.exe", "run.exe", "engine.exe", "project.exe",
            "default.exe", "application.exe", "setup.exe", "update.exe", "updater.exe", "game64.exe", "game_x64.exe",
            "client64.exe", "launcher64.exe", "win32.exe", "x86.exe", "start_protected_game.exe", "unrealgame.exe",
            "ue4game.exe", "ue4game-win64-shipping.exe", "love.exe", "rpg_rt.exe", "dosbox.exe", "scummvm.exe",
            "python.exe", "pythonw.exe", "electron.exe", "node.exe",
        };

        // ------------------------------------------------------------ state (filled once by the constructor)

        readonly List<LibraryEntry> entries = new List<LibraryEntry>();
        readonly IReadOnlyList<LibraryEntry> readOnlyEntries;
        readonly Dictionary<string, LibraryEntry> byRoot = new Dictionary<string, LibraryEntry>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int, LibraryEntry> steamApps = new Dictionary<int, LibraryEntry>();
        readonly Dictionary<string, WindowsGameEntry> windowsGames = new Dictionary<string, WindowsGameEntry>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> recentGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Letters of ready local drives. Paths elsewhere are ignored, so an offline network drive cannot stall a load.</summary>
        readonly HashSet<char> localDrives = new HashSet<char>();
        /// <summary>Fixed drive roots ("C:\"), searched for Steam and Xbox libraries.</summary>
        readonly List<string> fixedDrives = new List<string>();
        readonly object knownGate = new object();
        RegistryKey hiveRoot;   // Registry.Users or Registry.CurrentUser: predefined keys, never closed
        string hivePath;        // the SID under HKEY_USERS, "" for HKEY_CURRENT_USER
        string steamPath;
        string knownGameFile;
        string knownGameText;   // the decoded KnownGameList.bin: "" when unusable, null until first needed

        GameLibrary(RegistryKey user)
        {
            Try(() => KeepHive(user));
            Try(FindDrives);
            Try(() => ReadSteam(user));
            Try(() => ReadEpic(user));
            Try(ReadGog);
            Try(ReadUbisoft);
            Try(ReadUninstallKeys);
            Try(ReadRiot);
            Try(ReadRockstar);
            Try(ReadXbox);
            Try(() => ReadWindowsGames(user));
            Try(() => ReadUserFiles(user));
            foreach (var e in entries)
            {
                int id;
                if (e.Platform == "Steam" && int.TryParse(e.Id, out id) && !steamApps.ContainsKey(id)) steamApps.Add(id, e);
            }
            readOnlyEntries = entries.AsReadOnly();
        }

        // ------------------------------------------------------------ public API

        /// <summary>
        /// Reads every store's install records and Windows' own game list. Best-effort, never throws, writes nothing.
        /// <paramref name="user"/> is the signed-in user's hive (<see cref="UserHive.Open"/>); the caller disposes it.
        /// Cost (estimated, not measured): 30 to 100 ms the first time, JIT and JSON serializer setup included, then
        /// about 20 ms: some 400 uninstall keys, a few small files, one folder listing per library. A sleeping disk adds
        /// its spin-up time.
        /// </summary>
        public static GameLibrary Load(RegistryKey user)
        {
            return new GameLibrary(user ?? Registry.CurrentUser);
        }

        /// <summary>Every install found, one per folder: games, and apps that are not (<see cref="LibraryEntry.NotAGame"/>).</summary>
        public IReadOnlyList<LibraryEntry> Entries { get { return readOnlyEntries; } }

        /// <summary>Steam's install folder (holds steam.exe), or null.</summary>
        public string SteamPath { get { return steamPath; } }

        /// <summary>
        /// The entry whose Root contains exePath: the deepest Root, matched on whole folder names, ignoring case; or null.
        /// Cost: one dictionary lookup per folder level, a few microseconds, no disk access.
        /// </summary>
        public LibraryEntry Find(string exePath)
        {
            string path = Clean(exePath);
            if (path == null) return null;
            LibraryEntry entry;
            for (int cut = path.LastIndexOf('\\'); cut > 2; cut = path.LastIndexOf('\\', cut - 1))
                if (byRoot.TryGetValue(path.Substring(0, cut), out entry)) return entry;
            return null;
        }

        /// <summary>Windows' own record for exactly this exe (GameConfigStore\Children MatchedExeFullPath, ignoring case), or null. Cost: one dictionary lookup.</summary>
        public WindowsGameEntry FindWindowsGame(string exePath)
        {
            string path = Clean(exePath);
            WindowsGameEntry game;
            return path != null && windowsGames.TryGetValue(path, out game) ? game : null;
        }

        /// <summary>True when Windows' recent-games list (GameMRU\LocalMruGameList.json, read at load) has this exe. Cost: one set lookup.</summary>
        public bool InRecentGames(string exePath)
        {
            string path = Clean(exePath);
            return path != null && recentGames.Contains(path);
        }

        /// <summary>
        /// True when Windows' KnownGameList.bin lists this exe file name (a full path is accepted too). The file holds
        /// lower-case UTF-16 names, each preceded by one code unit equal to its length in bytes (detect.md 1.2).
        /// <paramref name="generic"/>: the name is too generic to trust alone, from a fixed list (game.exe,
        /// launcher.exe...) or because three or more of the list's records share it. A missing or unreadable file
        /// means false. Cost: the first call reads and decodes the 1.8 MB file (about 12 ms on .NET Framework here) and
        /// keeps it; each call then scans it, about 0.6 ms.
        /// </summary>
        public bool InKnownGameList(string exeFileName, out bool generic)
        {
            generic = false;
            string name = Clean(exeFileName);
            if (name == null) return false;
            name = name.Substring(name.LastIndexOf('\\') + 1).ToLowerInvariant();
            if (name.Length == 0 || name.Length > 260) return false;
            generic = GenericNames.Contains(name);

            string text = KnownGameText(), needle = (char)(2 * name.Length) + name;
            int first = text.IndexOf(needle, StringComparison.Ordinal);
            if (first < 0) return false;
            // A name three or more records share is generic too: on this PC game.exe is in 77 of them, nw.exe in 31.
            int second = text.IndexOf(needle, first + needle.Length, StringComparison.Ordinal);
            if (second >= 0 && text.IndexOf(needle, second + needle.Length, StringComparison.Ordinal) >= 0) generic = true;
            return true;
        }

        /// <summary>Steam's RunningAppID, read live from the hive this library was loaded with: 0 when none. Cost: one registry open and read, tens of microseconds.</summary>
        public int SteamRunningAppId()
        {
            if (hiveRoot == null) return 0;
            object value = RegValue(hiveRoot, hivePath.Length == 0 ? SteamKey : hivePath + "\\" + SteamKey, "RunningAppID");
            return value is int ? (int)value : 0;
        }

        /// <summary>The Steam library entry for an app ID, or null. Cost: one dictionary lookup.</summary>
        public LibraryEntry SteamApp(int appId)
        {
            LibraryEntry entry;
            return steamApps.TryGetValue(appId, out entry) ? entry : null;
        }

        // ------------------------------------------------------------ the user's hive and drives

        /// <summary>Remembers where the user's hive is, so Steam's running app can be read after the caller disposed the key.</summary>
        void KeepHive(RegistryKey user)
        {
            string name = user.Name;                    // "HKEY_USERS\S-1-5-21-...", or "HKEY_CURRENT_USER" with or without "\"
            int slash = name.IndexOf('\\');
            string root = slash < 0 ? name : name.Substring(0, slash);
            hivePath = slash < 0 ? "" : name.Substring(slash + 1).Trim('\\');
            if (root.Equals("HKEY_USERS", StringComparison.OrdinalIgnoreCase)) hiveRoot = Registry.Users;
            else if (root.Equals("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase)) hiveRoot = Registry.CurrentUser;
        }

        void FindDrives()
        {
            foreach (var drive in DriveInfo.GetDrives())
                Try(() =>
                {
                    if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) return;
                    if (!drive.IsReady) return;
                    localDrives.Add(char.ToUpperInvariant(drive.Name[0]));
                    if (drive.DriveType == DriveType.Fixed) fixedDrives.Add(drive.Name);
                });
        }

        // ------------------------------------------------------------ Steam

        void ReadSteam(RegistryKey user)
        {
            string steam = SteamFolder(user);
            var libraries = new List<string>();
            Action<string> addLibrary = path =>
            {
                string folder = LocalFolder(path);
                if (folder != null && !libraries.Exists(l => l.Equals(folder, StringComparison.OrdinalIgnoreCase))) libraries.Add(folder);
            };

            if (steam != null)
            {
                Try(() =>
                {
                    string file = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
                    var folders = File.Exists(file) ? Vdf.Child(Vdf.Parse(File.ReadAllText(file)), "libraryfolders") : null;
                    if (folders == null) return;
                    foreach (var item in folders)
                    {
                        int index;
                        if (!int.TryParse(item.Key, out index)) continue;   // older files also hold stats keys
                        var block = item.Value as Dictionary<string, object>;
                        addLibrary(block != null ? Vdf.Str(block, "path") : item.Value as string);   // older files: "1" "D:\\SteamLibrary"
                    }
                });
                addLibrary(steam);
                // The vdf keeps Windows' casing of Steam's folder; the registry keeps it in lower case.
                steamPath = libraries.Find(l => l.Equals(steam, StringComparison.OrdinalIgnoreCase)) ?? steam;
            }

            foreach (var drive in fixedDrives)
                foreach (var guess in SteamGuesses)
                    if (Directory.Exists(Path.Combine(drive, guess, "steamapps"))) addLibrary(Path.Combine(drive, guess));

            foreach (var library in libraries)
            {
                string apps = Path.Combine(library, "steamapps"), common = Path.Combine(apps, "common");
                if (!Directory.Exists(apps)) continue;
                Try(() =>
                {
                    foreach (var file in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                        Try(() => ReadSteamManifest(common, file));
                });
                // Folders without a manifest: games Steam lost track of, or copied in by hand. A manifest's entry wins (Add).
                Try(() =>
                {
                    if (!Directory.Exists(common)) return;
                    foreach (var dir in Directory.EnumerateDirectories(common))
                    {
                        string name = Path.GetFileName(dir);
                        bool companion = CompanionFolders.Contains(name);
                        Add(new LibraryEntry
                        {
                            Platform = "Steam", Name = name, Root = InstallFolder(dir),
                            Companion = companion, NotAGame = companion || NotGameFolders.Contains(name),
                        });
                    }
                });
            }
        }

        void ReadSteamManifest(string common, string file)
        {
            if (!file.EndsWith(".acf", StringComparison.OrdinalIgnoreCase)) return;   // "*.acf" also matches longer extensions
            var app = Vdf.Child(Vdf.Parse(File.ReadAllText(file)), "AppState");
            string folder = Vdf.Str(app, "installdir");
            if (string.IsNullOrWhiteSpace(folder)) return;
            folder = folder.Trim();
            int id;
            int.TryParse(Vdf.Str(app, "appid"), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
            bool companion = SteamCompanions.Contains(id) || CompanionFolders.Contains(folder);
            Add(new LibraryEntry
            {
                Platform = "Steam",
                Id = id > 0 ? id.ToString(CultureInfo.InvariantCulture) : null,
                Name = Vdf.Str(app, "name"),
                Root = InstallFolder(Path.Combine(common, folder)),
                Companion = companion,
                NotAGame = companion || SteamNotGames.Contains(id) || NotGameFolders.Contains(folder),
            });
        }

        /// <summary>Steam's folder: the user's SteamPath (written with forward slashes), else the machine-wide install path.</summary>
        string SteamFolder(RegistryKey user)
        {
            foreach (var path in new[]
            {
                RegValue(user, SteamKey, "SteamPath") as string,
                RegValue(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath") as string,
                RegValue(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath") as string,
            })
            {
                string folder = LocalFolder(path);
                if (folder != null && File.Exists(Path.Combine(folder, "steam.exe"))) return folder;
            }
            return null;
        }

        // ------------------------------------------------------------ other stores

        void ReadEpic(RegistryKey user)
        {
            var folders = new List<string>();
            foreach (var path in new[]
            {
                RegValue(user, @"Software\Epic Games\EOS", "ModSdkMetadataDir") as string,
                Path.Combine(ProgramData, @"Epic\EpicGamesLauncher\Data\Manifests"),
            })
            {
                string folder = LocalFolder(path);
                if (folder != null && !folders.Exists(f => f.Equals(folder, StringComparison.OrdinalIgnoreCase))) folders.Add(folder);
            }
            foreach (var folder in folders)
                Try(() =>
                {
                    foreach (var file in Directory.EnumerateFiles(folder, "*.item"))
                        Try(() => ReadEpicItem(file));
                });
        }

        void ReadEpicItem(string file)
        {
            var item = ReadJson<EpicItem>(file);
            if (item == null) return;
            // An add-on has its own item, pointing at its game's folder: the game's item covers it.
            if (!string.IsNullOrEmpty(item.MainGameAppName) && !item.MainGameAppName.Equals(item.AppName, StringComparison.OrdinalIgnoreCase)) return;
            string root = InstallFolder(item.InstallLocation);
            if (root == null) return;
            var categories = item.AppCategories;
            bool game = categories == null || categories.Count == 0 || categories.Exists(c => c != null
                && (c.Equals("games", StringComparison.OrdinalIgnoreCase) || c.StartsWith("games/", StringComparison.OrdinalIgnoreCase)));
            Add(new LibraryEntry
            {
                Platform = "Epic", Id = item.AppName, Name = item.DisplayName, Root = root,
                Exe = ExeIn(root, item.LaunchExecutable), NotAGame = !game,
            });
        }

        void ReadGog()
        {
            using (var games = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games"))
            {
                if (games == null) return;
                foreach (var id in games.GetSubKeyNames())
                    Try(() =>
                    {
                        using (var key = games.OpenSubKey(id))
                        {
                            // A DLC names its game in dependsOn and shares its folder: the game's own key covers it.
                            if (key == null || !string.IsNullOrEmpty(key.GetValue("dependsOn") as string)) return;
                            string root = InstallFolder(key.GetValue("path") as string);
                            if (root == null) return;
                            Add(new LibraryEntry
                            {
                                Platform = "GOG", Id = id, Name = key.GetValue("gameName") as string, Root = root,
                                Exe = ExeIn(root, key.GetValue("exe") as string),
                            });
                        }
                    });
            }
        }

        void ReadUbisoft()
        {
            using (var installs = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs"))
            {
                if (installs == null) return;
                foreach (var id in installs.GetSubKeyNames())
                    Try(() =>
                    {
                        using (var key = installs.OpenSubKey(id))
                        {
                            // InstallDir uses forward slashes; the folder is named after the game.
                            string root = InstallFolder(key == null ? null : key.GetValue("InstallDir") as string);
                            if (root != null) Add(new LibraryEntry { Platform = "Ubisoft", Id = id, Name = Path.GetFileName(root), Root = root });
                        }
                    });
            }
        }

        /// <summary>
        /// EA and Battle.net games, from the uninstall keys (64- and 32-bit views; about 400 keys here): their stores' own
        /// indexes are encrypted or binary.
        /// </summary>
        void ReadUninstallKeys()
        {
            foreach (var path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                Try(() =>
                {
                    using (var list = Registry.LocalMachine.OpenSubKey(path))
                    {
                        if (list == null) return;
                        foreach (var name in list.GetSubKeyNames())
                            if (!name.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase))   // Steam's games, already read
                                Try(() => ReadUninstallKey(list, name));
                    }
                });
        }

        void ReadUninstallKey(RegistryKey list, string name)
        {
            using (var key = list.OpenSubKey(name))
            {
                if (key == null) return;
                string publisher = (key.GetValue("Publisher") as string ?? "").Trim();
                string platform = publisher.StartsWith("Electronic Arts", StringComparison.OrdinalIgnoreCase) ? "EA"
                    : publisher.StartsWith("Blizzard Entertainment", StringComparison.OrdinalIgnoreCase)
                        || BattleNetUninstaller(key.GetValue("UninstallString") as string) ? "Battle.net"
                    : null;
                if (platform == null || (key.GetValue("SystemComponent") as int?) == 1) return;
                string display = key.GetValue("DisplayName") as string, root = InstallFolder(key.GetValue("InstallLocation") as string);
                if (root == null || IsLauncher(display) || IsLauncher(Path.GetFileName(root))) return;
                Add(new LibraryEntry { Platform = platform, Name = display, Root = root });
            }
        }

        /// <summary>
        /// Battle.net's own uninstaller ("C:\ProgramData\Battle.net\Agent\Blizzard Uninstaller.exe" --uid=... ): it also
        /// installs Activision's games (Call of Duty), whose publisher is not Blizzard.
        /// </summary>
        static bool BattleNetUninstaller(string command)
        {
            return command != null && command.IndexOf(@"\Battle.net\", StringComparison.OrdinalIgnoreCase) >= 0
                && command.IndexOf("--uid=", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>The EA app, Origin, Battle.net, or an anti-cheat: listed among EA's and Blizzard's installs, but not games.</summary>
        static bool IsLauncher(string name)
        {
            if (name == null) return false;
            name = name.Trim();
            return Launchers.Contains(name) || name.IndexOf("anticheat", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("anti-cheat", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void ReadRiot()
        {
            string riot = Path.Combine(ProgramData, "Riot Games"), metadata = Path.Combine(riot, "Metadata");
            Try(() =>
            {
                if (!Directory.Exists(metadata)) return;
                foreach (var product in Directory.EnumerateDirectories(metadata))
                    Try(() =>
                    {
                        foreach (var file in Directory.EnumerateFiles(product, "*.product_settings.yaml"))
                            Try(() => ReadRiotProduct(file));
                    });
            });
            // associated_client maps each game folder to its client: a second index, without anti-cheat details.
            Try(() =>
            {
                string file = Path.Combine(riot, "RiotClientInstalls.json");
                var installs = File.Exists(file) ? ReadJson<RiotInstalls>(file) : null;
                if (installs == null || installs.Clients == null) return;
                foreach (var folder in installs.Clients.Keys)
                {
                    string root = InstallFolder(folder);
                    if (root != null) Add(new LibraryEntry { Platform = "Riot", Name = RiotName(root), Root = root });
                }
            });
        }

        /// <summary>
        /// One Riot product (Metadata\valorant.live\valorant.live.product_settings.yaml). Only two things are read, line by
        /// line: the top-level product_install_full_path, and a "vanguard: true" line under dependencies.
        /// </summary>
        void ReadRiotProduct(string file)
        {
            string install = null;
            bool dependencies = false, vanguard = false;
            foreach (var line in File.ReadLines(file))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string key = line.Substring(0, colon).Trim(), value = line.Substring(colon + 1).Trim().Trim('"', '\'');
                if (!char.IsWhiteSpace(line[0]))                // a top-level key
                {
                    dependencies = key == "dependencies";
                    if (key == "product_install_full_path") install = value;
                }
                else if (dependencies && key == "vanguard" && value.Equals("true", StringComparison.OrdinalIgnoreCase)) vanguard = true;
            }
            string root = InstallFolder(install);
            if (root == null) return;
            string name = Path.GetFileName(file);
            var e = new LibraryEntry
            {
                Platform = "Riot", Id = name.Substring(0, name.Length - ".product_settings.yaml".Length),
                Name = RiotName(root), Root = root,
            };
            if (vanguard) e.AntiCheats.Add("Vanguard");
            Add(e);
        }

        /// <summary>A Riot game's name from its folder: "VALORANT" for ...\VALORANT\live, "Teamfight Tactics (PBE)" for ...\Teamfight Tactics\PBE.</summary>
        static string RiotName(string root)
        {
            string name = Path.GetFileName(root), parent = Path.GetFileName(Path.GetDirectoryName(root));
            if (name.Equals("live", StringComparison.OrdinalIgnoreCase)) return parent;
            if (name.Equals("pbe", StringComparison.OrdinalIgnoreCase)) return parent + " (PBE)";
            return name;
        }

        void ReadRockstar()
        {
            using (var titles = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Rockstar Games"))
            {
                if (titles == null) return;
                foreach (var title in titles.GetSubKeyNames())
                    Try(() =>
                    {
                        using (var key = titles.OpenSubKey(title))
                        {
                            string root = InstallFolder(key == null ? null : key.GetValue("InstallFolder") as string);
                            if (root == null || IsRockstarTool(title) || IsRockstarTool(Path.GetFileName(root))) return;
                            Add(new LibraryEntry { Platform = "Rockstar", Name = title, Root = root });
                        }
                    });
            }
        }

        /// <summary>The Rockstar Games Launcher and Social Club record their folders next to the games.</summary>
        static bool IsRockstarTool(string name)
        {
            return name.IndexOf("Launcher", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Social Club", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Xbox app (Game Pass) games: each fixed drive's .GamingRoot names its library folders; XboxGames is the default.</summary>
        void ReadXbox()
        {
            foreach (var drive in fixedDrives)
                Try(() =>
                {
                    var names = new List<string> { "XboxGames" };
                    string marker = Path.Combine(drive, ".GamingRoot");
                    if (File.Exists(marker)) names.AddRange(GamingRootFolders(File.ReadAllBytes(marker)));
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var name in names)
                    {
                        string library = LocalFolder(Path.Combine(drive, name.TrimStart('\\')));
                        if (library == null || !seen.Add(library)) continue;
                        foreach (var game in Directory.EnumerateDirectories(library))
                            Try(() => ReadXboxGame(game));
                    }
                });
        }

        /// <summary>
        /// The library folders a .GamingRoot file names: "RGBX", a 4-byte field (1 in practice: a count or a version),
        /// then NUL-terminated UTF-16 paths relative to the drive. Every name after the header is read.
        /// </summary>
        static List<string> GamingRootFolders(byte[] data)
        {
            var names = new List<string>();
            if (data.Length < 8 || BitConverter.ToUInt32(data, 0) != 0x58424752) return names;   // "RGBX"
            foreach (var part in Encoding.Unicode.GetString(data, 8, (data.Length - 8) & ~1).Split('\0'))
                if (part.Trim().Length > 0 && names.Count < 16) names.Add(part.Trim());
            return names;
        }

        /// <summary>One Xbox game folder: Content\MicrosoftGame.config gives the exe, appxmanifest.xml the display name.</summary>
        void ReadXboxGame(string folder)
        {
            string root = InstallFolder(folder);
            if (root == null) return;
            string content = Path.Combine(root, "Content");
            string config = Path.Combine(content, "MicrosoftGame.config"), manifest = Path.Combine(content, "appxmanifest.xml");
            if (!File.Exists(manifest)) manifest = Path.Combine(root, "appxmanifest.xml");
            bool hasConfig = File.Exists(config), hasManifest = File.Exists(manifest);
            if (!hasConfig && !hasManifest) return;               // not a game (the Xbox app's GameSave folder)

            var e = new LibraryEntry { Platform = "Xbox", Root = root };
            if (hasManifest)
                Try(() =>
                {
                    var doc = LoadXml(manifest);
                    e.Id = Attr(doc.SelectSingleNode("//*[local-name()='Identity']"), "Name");
                    var display = doc.SelectSingleNode("//*[local-name()='Properties']/*[local-name()='DisplayName']");
                    e.Name = Readable(display == null ? null : display.InnerText);
                });
            if (hasConfig)
                Try(() =>
                {
                    var doc = LoadXml(config);
                    if (e.Id == null) e.Id = Attr(doc.SelectSingleNode("//*[local-name()='Identity']"), "Name");
                    if (e.Name == null) e.Name = Readable(Attr(doc.SelectSingleNode("//*[local-name()='ShellVisuals']"), "DefaultDisplayName"));
                    foreach (XmlNode node in doc.SelectNodes("//*[local-name()='ExecutableList']/*[local-name()='Executable']"))
                    {
                        string family = Attr(node, "TargetDeviceFamily");
                        if (family != null && !family.Equals("PC", StringComparison.OrdinalIgnoreCase)) continue;
                        e.Exe = ExeIn(content, Attr(node, "Name"));
                        if (e.Exe != null) break;
                    }
                });
            if (e.Name == null) e.Name = Path.GetFileName(root);
            Add(e);
        }

        // ------------------------------------------------------------ Windows' own game list

        /// <summary>GameConfigStore\Children: only entries with MatchedExeFullPath (exes that ran here) are kept.</summary>
        void ReadWindowsGames(RegistryKey user)
        {
            using (var children = user.OpenSubKey(@"System\GameConfigStore\Children"))
            {
                if (children == null) return;
                foreach (var name in children.GetSubKeyNames())
                    Try(() =>
                    {
                        using (var key = children.OpenSubKey(name))
                        {
                            string exe = Clean(key == null ? null : key.GetValue("MatchedExeFullPath") as string);
                            if (exe == null) return;
                            var game = new WindowsGameEntry { ExePath = exe };
                            object title = key.GetValue("TitleId"), last = key.GetValue("LastAccessed");
                            if (title != null) game.TitleId = Convert.ToString(title, CultureInfo.InvariantCulture);
                            if (last is long) game.LastAccessed = (long)last;
                            var dependencies = key.GetValue("ProcessDependencies") as string[];   // "battle.net.exe|8"
                            if (dependencies != null)
                                foreach (var item in dependencies)
                                {
                                    string process = item.Split('|')[0].Trim().ToLowerInvariant();
                                    if (process.Length > 0 && !game.Dependencies.Contains(process)) game.Dependencies.Add(process);
                                }
                            AddWindowsGame(game);
                        }
                    });
            }
        }

        /// <summary>One exe matched by two entries: keep the latest launch, with the related processes of both.</summary>
        void AddWindowsGame(WindowsGameEntry game)
        {
            WindowsGameEntry old;
            if (windowsGames.TryGetValue(game.ExePath, out old))
            {
                WindowsGameEntry keep = game.LastAccessed > old.LastAccessed ? game : old, other = keep == game ? old : game;
                foreach (var process in other.Dependencies)
                    if (!keep.Dependencies.Contains(process)) keep.Dependencies.Add(process);
                game = keep;
            }
            windowsGames[game.ExePath] = game;
        }

        /// <summary>Notes where KnownGameList.bin is (read on first use) and reads the recent-games list.</summary>
        void ReadUserFiles(RegistryKey user)
        {
            string local = LocalAppData(user);
            if (local == null) return;
            string folder = Path.Combine(local, @"Microsoft\GameDVR");
            knownGameFile = Path.Combine(folder, "KnownGameList.bin");
            string file = Path.Combine(folder, @"GameMRU\LocalMruGameList.json");
            var list = File.Exists(file) ? ReadJson<GameMru>(file) : null;
            if (list == null || list.Titles == null) return;
            foreach (var title in list.Titles)
            {
                string exe = title == null ? null : Clean(title.ExePath);
                if (exe != null) recentGames.Add(exe);
            }
        }

        /// <summary>
        /// The signed-in user's %LOCALAPPDATA%. Light Feather may be elevated with another account, whose environment
        /// points at the wrong profile; the user's hive records the right one.
        /// </summary>
        string LocalAppData(RegistryKey user)
        {
            return LocalFolder(RegValue(user, "Volatile Environment", "LOCALAPPDATA") as string)
                ?? LocalFolder(RegValue(user, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders", "Local AppData") as string)
                ?? LocalFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }

        /// <summary>The decoded KnownGameList.bin, read on first use and kept: "" when missing or not in the expected form.</summary>
        string KnownGameText()
        {
            lock (knownGate)
            {
                if (knownGameText != null) return knownGameText;
                knownGameText = "";
                try
                {
                    var info = new FileInfo(knownGameFile);
                    if (info.Exists && info.Length >= 1024 && info.Length <= 64 << 20)
                    {
                        string text = Encoding.Unicode.GetString(File.ReadAllBytes(info.FullName));
                        if (text.IndexOf(".exe", StringComparison.Ordinal) >= 0) knownGameText = text;
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is SecurityException
                    || e is ArgumentException || e is NotSupportedException) { }
                return knownGameText;
            }
        }

        // ------------------------------------------------------------ helpers

        /// <summary>Runs one reader. A source that cannot be read (missing, locked, malformed) is skipped, the others still run.</summary>
        static void Try(Action read)
        {
            try { read(); }
            catch (Exception) { }
        }

        /// <summary>
        /// Adds an entry whose Root is already normalised (null: skipped). Two records for one folder become one: a store
        /// record (with an ID) beats a bare folder, a named one an unnamed one; anti-cheat lists merge.
        /// </summary>
        void Add(LibraryEntry e)
        {
            if (e.Root == null) return;
            if (string.IsNullOrWhiteSpace(e.Id)) e.Id = null;
            if (string.IsNullOrWhiteSpace(e.Name)) e.Name = null;
            LibraryEntry old;
            if (!byRoot.TryGetValue(e.Root, out old))
            {
                byRoot.Add(e.Root, e);
                entries.Add(e);
                return;
            }
            LibraryEntry keep = Rank(e) > Rank(old) ? e : old, other = keep == e ? old : e;
            foreach (var product in other.AntiCheats)
                if (!keep.AntiCheats.Contains(product)) keep.AntiCheats.Add(product);
            if (keep.Name == null) keep.Name = other.Name;
            if (keep.Exe == null) keep.Exe = other.Exe;
            if (keep == old) return;
            byRoot[e.Root] = e;
            entries[entries.IndexOf(old)] = e;
        }

        static int Rank(LibraryEntry e)
        {
            return (e.Id != null ? 2 : 0) + (e.Name != null ? 1 : 0);
        }

        /// <summary>A folder as a full path on a ready local drive, existing, without a trailing backslash; else null.</summary>
        string LocalFolder(string path)
        {
            string full = Full(path);
            if (full == null || full.Length < 4) return null;                                    // a drive root
            if (localDrives.Count > 0 && !localDrives.Contains(char.ToUpperInvariant(full[0]))) return null;
            return Directory.Exists(full) ? full : null;
        }

        /// <summary>Like <see cref="LocalFolder"/>, but also refuses folders that hold many apps and so cannot be one game's.</summary>
        string InstallFolder(string path)
        {
            string folder = LocalFolder(path);
            return folder == null || IsContainer(folder) ? null : folder;
        }

        static bool IsContainer(string folder)
        {
            if ((folder + "\\").StartsWith(ProcessScanner.WinDir, StringComparison.OrdinalIgnoreCase)) return true;   // Windows itself
            string parent = Path.GetDirectoryName(folder);
            return Containers.Contains(Path.GetFileName(folder))
                || (parent != null && Path.GetFileName(parent).Equals("Users", StringComparison.OrdinalIgnoreCase));   // a user's profile
        }

        /// <summary>
        /// The full form of a drive path (forward slashes and a \\?\ prefix allowed) without a trailing backslash; null for
        /// anything else: relative, UNC, invalid. Touches the disk only to expand 8.3 short names.
        /// </summary>
        static string Full(string path)
        {
            path = Clean(path);
            if (path == null || path.Length < 3 || path[1] != ':' || path[2] != '\\' || !char.IsLetter(path[0])) return null;
            try { return Path.GetFullPath(path).TrimEnd('\\'); }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is IOException || e is SecurityException) { return null; }
        }

        /// <summary>Tidies a path for comparing: trims spaces and quotes, turns / into \, drops a \\?\ prefix. No disk access; null when empty.</summary>
        static string Clean(string path)
        {
            if (path == null) return null;
            path = path.Trim().Trim('"');
            if (path.IndexOf('/') >= 0) path = path.Replace('/', '\\');
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
            return path.Length > 0 ? path : null;
        }

        /// <summary>The full path of an exe a store records, relative to the install folder or absolute; null when unusable.</summary>
        static string ExeIn(string folder, string exe)
        {
            exe = Clean(exe);
            if (exe == null) return null;
            try { return Full(Path.Combine(folder, exe.TrimStart('\\'))); }
            catch (ArgumentException) { return null; }
        }

        /// <summary>One registry value, or null when the key or value is missing or cannot be read.</summary>
        static object RegValue(RegistryKey root, string path, string name)
        {
            try
            {
                using (var key = root.OpenSubKey(path))
                    return key == null ? null : key.GetValue(name);
            }
            catch (Exception e) when (e is SecurityException || e is IOException || e is UnauthorizedAccessException
                || e is ObjectDisposedException || e is ArgumentException) { return null; }
        }

        /// <summary>A small JSON file read into a [DataContract] class; unknown members are ignored, objects map to dictionaries.</summary>
        static T ReadJson<T>(string file) where T : class
        {
            // ReadAllText drops the byte-order mark Windows writes (the serializer rejects one) and reads UTF-16 too.
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(file))))
                return new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true })
                    .ReadObject(stream) as T;
        }

        /// <summary>An XML file, read without DTD processing or external resolution.</summary>
        static XmlDocument LoadXml(string file)
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using (var stream = File.OpenRead(file))
            using (var reader = XmlReader.Create(stream, settings))
            {
                var doc = new XmlDocument { XmlResolver = null };
                doc.Load(reader);
                return doc;
            }
        }

        static string Attr(XmlNode node, string name)
        {
            var attribute = node == null || node.Attributes == null ? null : node.Attributes[name];
            return attribute == null || attribute.Value.Length == 0 ? null : attribute.Value;
        }

        /// <summary>A display name a person can read, or null: an "ms-resource:" name is a key into a string table.</summary>
        static string Readable(string name)
        {
            name = name == null ? null : name.Trim();
            return string.IsNullOrEmpty(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? null : name;
        }

        // ------------------------------------------------------------ file formats (properties: only the serializer sets them)

        /// <summary>The fields used from an Epic Games Launcher manifest (Manifests\*.item).</summary>
        [DataContract]
        internal sealed class EpicItem
        {
            [DataMember] public string DisplayName { get; set; }
            [DataMember] public string InstallLocation { get; set; }
            [DataMember] public string LaunchExecutable { get; set; }
            [DataMember] public string AppName { get; set; }
            [DataMember] public string MainGameAppName { get; set; }
            [DataMember] public List<string> AppCategories { get; set; }
        }

        /// <summary>Riot's RiotClientInstalls.json: associated_client maps each game folder to its client exe.</summary>
        [DataContract]
        internal sealed class RiotInstalls
        {
            [DataMember(Name = "associated_client")] public Dictionary<string, string> Clients { get; set; }
        }

        /// <summary>Windows' GameMRU\LocalMruGameList.json: {"titles":[{"ExePath":...}, ...]}.</summary>
        [DataContract]
        internal sealed class GameMru
        {
            [DataMember(Name = "titles")] public List<GameMruTitle> Titles { get; set; }
        }

        [DataContract]
        internal sealed class GameMruTitle
        {
            [DataMember] public string ExePath { get; set; }
        }

        /// <summary>
        /// Valve's text KeyValues format (libraryfolders.vdf, appmanifest_*.acf): quoted or bare tokens, nested braces,
        /// backslash escapes, // comments and [$WIN32] conditions (skipped). A block becomes a dictionary of strings and
        /// blocks, its keys compared ignoring case as Steam does.
        /// </summary>
        static class Vdf
        {
            public static Dictionary<string, object> Parse(string text)
            {
                int i = 0;
                return ReadBlock(text, ref i, 0);
            }

            public static Dictionary<string, object> Child(Dictionary<string, object> block, string key)
            {
                object value;
                return block != null && block.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
            }

            public static string Str(Dictionary<string, object> block, string key)
            {
                object value;
                return block != null && block.TryGetValue(key, out value) ? value as string : null;
            }

            static Dictionary<string, object> ReadBlock(string s, ref int i, int depth)
            {
                var block = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                string key = null, token;
                bool quoted;
                while ((token = ReadToken(s, ref i, out quoted)) != null)
                {
                    if (!quoted && token == "}") break;
                    if (!quoted && token == "{")
                    {
                        if (depth >= 32) break;                       // nesting this deep is not a Steam file
                        var child = ReadBlock(s, ref i, depth + 1);
                        if (key != null) block[key] = child;
                        key = null;
                    }
                    else if (quoted || !token.StartsWith("[", StringComparison.Ordinal))
                    {
                        if (key == null) key = token;
                        else
                        {
                            block[key] = token;
                            key = null;
                        }
                    }
                }
                return block;
            }

            /// <summary>The next token: "{", "}", or a string (quoted reports whether it was in quotes); null at the end.</summary>
            static string ReadToken(string s, ref int i, out bool quoted)
            {
                quoted = false;
                while (i < s.Length)
                {
                    char c = s[i];
                    if (char.IsWhiteSpace(c)) { i++; continue; }
                    if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
                    {
                        while (i < s.Length && s[i] != '\n') i++;
                        continue;
                    }
                    i++;
                    if (c == '{') return "{";
                    if (c == '}') return "}";
                    var token = new StringBuilder();
                    if (c != '"')
                    {
                        token.Append(c);
                        while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '"' && s[i] != '{' && s[i] != '}') token.Append(s[i++]);
                        return token.ToString();
                    }
                    quoted = true;
                    for (; i < s.Length && s[i] != '"'; i++)
                    {
                        char ch = s[i];
                        if (ch == '\\' && i + 1 < s.Length)
                        {
                            char next = s[++i];
                            if (next == 'n') ch = '\n';
                            else if (next == 't') ch = '\t';
                            else if (next == '\\' || next == '"') ch = next;
                            else
                            {
                                token.Append('\\');
                                ch = next;
                            }
                        }
                        token.Append(ch);
                    }
                    i++;                                              // the closing quote
                    return token.ToString();
                }
                return null;
            }
        }
    }
}
