using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Security;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>
    /// What Light Feather knows about launchers, anti-cheats, overlays and the apps games lean on, kept as
    /// data (notes/smart-boost/research/detect.md 6 to 8.3) so it can be updated without touching logic.
    /// Entries marked "unverified" come from the research's [Unverified] items: check them on a machine
    /// that has the software.
    /// </summary>
    internal static class GameKnowledge
    {
        /// <summary>A store or launcher, and what its games need from it (detect.md 7.2).</summary>
        internal sealed class Platform
        {
            /// <summary>The name stores and sessions use: "Steam", "Epic", "Battle.net"...</summary>
            public string Name;
            /// <summary>What the user sees: "Epic Games Launcher".</summary>
            public string Display;
            /// <summary>Exe names that start games. An entry with a backslash is a lower-case path fragment instead.</summary>
            public string[] Launchers;
            /// <summary>
            /// Its processes, matched the same way. Names are kept wherever they run, so helpers with generic
            /// names (Battle.net's Agent.exe, Rockstar's Launcher.exe) are listed by folder.
            /// </summary>
            public string[] Processes;
            public string[] Services;
            /// <summary>Its client is kept whenever it runs, because its overlay may be inside the game.</summary>
            public bool Overlay;
        }

        /// <summary>An anti-cheat product: how to tell that a game uses it, and its parts (detect.md 7.3). None of it may be touched.</summary>
        internal sealed class AntiCheat
        {
            /// <summary>"Easy Anti-Cheat", "BattlEye", "Vanguard"...</summary>
            public string Name;
            /// <summary>Its processes: exe names ("*" allowed) and lower-case install-path fragments (entries with a backslash).</summary>
            public string[] Processes;
            public string[] Services;
            /// <summary>Names of its driver services ("*" allowed).</summary>
            public string[] Drivers;
            /// <summary>Files, or folders ending in a backslash, in the game's folders that show the game uses it ("*" allowed).</summary>
            public string[] Markers;
            /// <summary>
            /// Games it protects without leaving a marker in them: lower-case path fragments (entries with a backslash)
            /// or exe names.
            /// </summary>
            public string[] Games;
            /// <summary>
            /// Its games cannot be told apart, so while its driver runs every game counts as protected. A wrong guess
            /// only means the game is raised from its next launch instead of while it runs.
            /// </summary>
            public bool AnyGame;
        }

        internal enum AppKind { Overlay, Voice, Recording, Companion }

        /// <summary>An app a game may depend on while it runs: overlay owner, voice chat, recorder or companion (detect.md 5, 7.4, 8.3).</summary>
        internal sealed class App
        {
            public string Name;
            public AppKind Kind;
            /// <summary>Kept whenever it runs. The other voice apps are kept only while in use.</summary>
            public bool Always;
            /// <summary>What it does for the game, for the UI: "overlay", "voice chat".</summary>
            public string Why;
            /// <summary>Exe names and lower-case path fragments (entries with a backslash).</summary>
            public string[] Processes;
        }

        // ------------------------------------------------------------ platforms (detect.md 6, 7.2)

        public static readonly Platform[] Platforms =
        {
            new Platform
            {
                Name = "Steam", Display = "Steam", Launchers = new[] { "steam.exe" },
                Processes = new[] { "steam.exe", "steamwebhelper.exe", "gameoverlayui.exe", "gameoverlayui64.exe", "steamservice.exe",
                    "steamerrorreporter.exe", "steamerrorreporter64.exe" },
                Services = new[] { "Steam Client Service" },
            },
            new Platform
            {
                Name = "Epic", Display = "Epic Games Launcher", Launchers = new[] { "EpicGamesLauncher.exe" },
                Processes = new[] { "EpicGamesLauncher.exe", "EpicWebHelper.exe", "EOSOverlayRenderer-Win64-Shipping.exe",
                    "EpicOnlineServicesHost.exe", @"\epic games\launcher\", @"\epic games\epic online services\" },
                Services = new[] { "EpicOnlineServices" },
            },
            new Platform
            {
                Name = "GOG", Display = "GOG Galaxy", Launchers = new[] { "GalaxyClient.exe" },
                Processes = new[] { "GalaxyClient.exe", "GalaxyClient Helper.exe", "GalaxyClientService.exe", "GalaxyCommunication.exe" },
                Services = new[] { "GalaxyClientService", "GalaxyCommunication" },                          // unverified
                Overlay = true,
            },
            new Platform
            {
                Name = "EA", Display = "EA app", Launchers = new[] { "EADesktop.exe", "Origin.exe" },
                Processes = new[] { "EADesktop.exe", "Origin.exe",
                    "EABackgroundService.exe", "EALocalHostSvc.exe", @"\electronic arts\ea desktop\" },     // unverified
                Services = new[] { "EABackgroundService", "EAAntiCheatService" },                           // unverified
                Overlay = true,
            },
            new Platform
            {
                Name = "Ubisoft", Display = "Ubisoft Connect",
                Launchers = new[] { "upc.exe", "UbisoftConnect.exe", "UbisoftGameLauncher.exe", "UbisoftGameLauncher64.exe" },
                Processes = new[] { "upc.exe", "UplayWebCore.exe", "UbisoftConnect.exe", "UbisoftGameLauncher.exe", "UbisoftGameLauncher64.exe" },
                Overlay = true,
            },
            new Platform
            {
                Name = "Battle.net", Display = "Battle.net", Launchers = new[] { "Battle.net.exe" },
                Processes = new[] { "Battle.net.exe", "Battle.net Helper.exe", @"\battle.net\" },   // the folder covers Agent.exe
            },
            new Platform
            {
                Name = "Riot", Display = "Riot Client", Launchers = new[] { "RiotClientServices.exe" },
                Processes = new[] { "RiotClientServices.exe", "Riot Client.exe", "RiotClientUx.exe", "RiotClientUxRender.exe",
                    "RiotClientCrashHandler.exe", @"\riot games\riot client\" },
                Services = new[] { "vgc", "vgk" },
            },
            new Platform
            {
                Name = "Rockstar", Display = "Rockstar Games Launcher", Launchers = new[] { @"\rockstar games\launcher\launcher.exe" },
                Processes = new[] { "RockstarService.exe", "SocialClubHelper.exe", "LauncherPatcher.exe",
                    @"\rockstar games\launcher\", @"\rockstar games\social club\" },
                Services = new[] { "Rockstar Service" },                                                    // unverified
            },
            new Platform
            {
                Name = "Xbox", Display = "Xbox app", Launchers = new[] { "XboxPcApp.exe" },
                Processes = new[] { "XboxPcApp.exe", "gamingservices.exe", "gamingservicesnet.exe" },
                Services = new[] { "GamingServices", "GamingServicesNet", "XblAuthManager", "XblGameSave", "XboxNetApiSvc",
                    "XboxGipSvc", "GameInputSvc" },
            },
            new Platform { Name = "itch", Display = "itch", Launchers = new[] { "itch.exe" }, Processes = new[] { "itch.exe", "butler.exe" } },
            new Platform
            {
                Name = "Amazon", Display = "Amazon Games",
                Launchers = new[] { "Amazon Games.exe" }, Processes = new[] { "Amazon Games.exe" },     // unverified
            },
            new Platform
            {
                Name = "Playnite", Display = "Playnite",
                Launchers = new[] { "Playnite.DesktopApp.exe", "Playnite.FullscreenApp.exe" },
                Processes = new[] { "Playnite.DesktopApp.exe", "Playnite.FullscreenApp.exe" },
            },
            new Platform
            {
                Name = "Heroic", Display = "Heroic",
                Launchers = new[] { "Heroic.exe", "legendary.exe", "gogdl.exe" },
                Processes = new[] { "Heroic.exe", "legendary.exe", "gogdl.exe" },
            },
            // These two start games with anti-cheat, which are never opened: held back, a launcher would hand them idle
            // priority. HoYoPlay installs its games below its own folder, so it is matched by name only.
            new Platform { Name = "HoYoPlay", Display = "HoYoPlay", Launchers = new[] { "HYP.exe" }, Processes = new[] { "HYP.exe" } },
            new Platform
            {
                Name = "Battlestate Games", Display = "BSG Launcher", Launchers = new[] { "BsgLauncher.exe" },
                Processes = new[] { "BsgLauncher.exe", @"\battlestate games\bsglauncher\" },
            },
        };

        // ------------------------------------------------------------ anti-cheat (detect.md 7.3, safety.md 2)

        public static readonly AntiCheat[] AntiCheats =
        {
            new AntiCheat
            {
                Name = "Vanguard",
                Processes = new[] { "vgc.exe", "vgtray.exe", @"\riot vanguard\" },
                Services = new[] { "vgc", "vgk" },
                Drivers = new[] { "vgk" },
                Games = new[] { @"\riot games\" },   // VALORANT and League carry no marker; vgk is always loaded
            },
            new AntiCheat
            {
                Name = "Easy Anti-Cheat",
                Processes = new[] { "EasyAntiCheat*.exe", "start_protected_game.exe", @"\easyanticheat" },
                Services = new[] { "EasyAntiCheat_EOS", "EasyAntiCheat" },   // legacy EasyAntiCheat unverified
                Drivers = new[] { "EasyAntiCheat*" },                        // EasyAntiCheat_EOSSys; can stay loaded after its game exits
                // Settings.json counts only when its "executable" names the game's exe.
                Markers = new[] { @"EasyAntiCheat\Settings.json", @"EasyAntiCheat\EasyAntiCheat_EOS_Setup.exe",
                    @"EasyAntiCheat\EasyAntiCheat_Setup.exe", "start_protected_game.exe" },
            },
            new AntiCheat
            {
                Name = "BattlEye",
                Processes = new[] { "BEService*.exe", "BELauncher.exe", "*_BE.exe", "*battleye*.exe", @"\battleye\" },
                Services = new[] { "BEService" },
                Drivers = new[] { "BEDaisy*" },
                Markers = new[] { @"BattlEye\", "*_BE.exe", "BELauncher.exe" },
            },
            new AntiCheat
            {
                Name = "FACEIT",
                Processes = new[] { "FACEIT*.exe", @"\faceit ac\" },
                Services = new[] { "FACEIT" },                                       // unverified
                Drivers = new[] { "FACEIT*" },
                Games = new[] { @"\counter-strike" },                                // unverified: FACEIT matches are played in CS2
            },
            new AntiCheat
            {
                Name = "EA Javelin",
                Processes = new[] { "EAAntiCheat*.exe", @"\ea\ac\" },
                Services = new[] { "EAAntiCheatService" },                           // unverified
                Drivers = new[] { "EAAntiCheat*" },
                Markers = new[] { "EAAntiCheat.GameServiceLauncher.exe" },           // unverified
            },
            new AntiCheat
            {
                Name = "Ricochet",
                Drivers = new[] { "*randgrid*" },
                Games = new[] { @"\call of duty" },                                  // unverified
            },
            new AntiCheat
            {
                Name = "Anti-Cheat Expert",
                Processes = new[] { "SGuard*.exe", @"\anticheatexpert\" },           // process names unverified
                Services = new[] { "AntiCheatExpert Service" },                      // unverified
                Drivers = new[] { "ACE-*" },
                Markers = new[] { @"AntiCheatExpert\" },                             // Delta Force: Binaries\Win64\AntiCheatExpert
                AnyGame = true,                                                      // its driver lives in Program Files
            },
            new AntiCheat
            {
                Name = "GameGuard",
                Processes = new[] { "GameMon*.des", @"\gameguard\" },                // unverified
                Drivers = new[] { "dump_wmimmc", "npptNT*" },
                Markers = new[] { @"GameGuard\" },                                   // unverified
            },
            new AntiCheat
            {
                Name = "XIGNCODE3",
                Processes = new[] { @"\xigncode" },                                  // unverified
                Drivers = new[] { "xhunter*" },
                Markers = new[] { @"XIGNCODE\" },                                    // unverified
            },
            new AntiCheat
            {
                Name = "HoYoverse anti-cheat",
                Drivers = new[] { "mhyprot*", "HoYoKProtect*" },
                // No marker in their folders: known by exe name, so a check of any exe finds them while the driver runs.
                Games = new[] { "GenshinImpact.exe", "YuanShen.exe", "StarRail.exe", "ZenlessZoneZero.exe", "BH3.exe" },   // all but Genshin's unverified
                AnyGame = true,
            },
            new AntiCheat
            {
                Name = "PunkBuster",
                Processes = new[] { "PnkBstr*.exe" },                                // unverified
                Services = new[] { "PnkBstrA", "PnkBstrB" },                         // unverified
                Drivers = new[] { "PnkBstrK*" },
                Markers = new[] { @"pb\" },                                          // unverified
            },
            new AntiCheat { Name = "EQU8", Drivers = new[] { "EQU8*" }, Markers = new[] { @"equ8\" } },   // folder unverified
            new AntiCheat
            {
                Name = "NetEase Anti-Cheat",
                Processes = new[] { "NeacClient.exe" },                              // unverified
                Drivers = new[] { "*NeacSafe*", "Neac*" },
                AnyGame = true,
            },
            new AntiCheat
            {
                Name = "Denuvo Anti-Cheat",
                Services = new[] { "denuvo-anti-cheat" },                            // unverified
                Drivers = new[] { "denuvo-anti-cheat*" },
                AnyGame = true,
            },
            // Roblox's anti-cheat is built into the player itself: no driver, no service, no process of its own.
            new AntiCheat { Name = "Hyperion", Markers = new[] { "RobloxPlayerBeta.exe" } },
        };

        /// <summary>Stands for a process or service that only says "anti-cheat" in its name or folder.</summary>
        public static readonly AntiCheat UnknownAntiCheat = new AntiCheat { Name = "anti-cheat" };

        static readonly string[] AntiCheatWords = { "anticheat", "anti-cheat", "anti cheat" };

        // ------------------------------------------------------------ overlays, voice, recording, companions (detect.md 5, 7.4, 8.3)

        public static readonly App[] Apps =
        {
            // Overlay owners: their DLLs sit inside the game, which can crash when the owner closes.
            new App { Name = "Steam overlay", Kind = AppKind.Overlay, Always = true, Why = "overlay",
                Processes = new[] { "gameoverlayui.exe", "gameoverlayui64.exe" } },
            new App { Name = "Discord", Kind = AppKind.Voice, Always = true, Why = "voice chat and overlay",
                Processes = new[] { "Discord.exe", "DiscordCanary.exe", "DiscordPTB.exe" } },
            new App { Name = "RivaTuner and Afterburner", Kind = AppKind.Overlay, Always = true, Why = "on-screen display",
                Processes = new[] { "RTSS.exe", "RTSSHooksLoader.exe", "RTSSHooksLoader64.exe", "EncoderServer.exe", "EncoderServer64.exe",
                    "MSIAfterburner.exe" } },
            new App { Name = "NVIDIA overlay", Kind = AppKind.Overlay, Always = true, Why = "overlay and capture",
                Processes = new[] { "NVIDIA Overlay.exe", "nvcontainer.exe",
                    "NVIDIA Share.exe" } },                                          // NVIDIA Share (GeForce Experience) unverified
            new App { Name = "AMD Software", Kind = AppKind.Overlay, Always = true, Why = "overlay and capture",
                Processes = new[] { "RadeonSoftware.exe", "AMDRSServ.exe" } },        // unverified
            new App { Name = "Overwolf", Kind = AppKind.Overlay, Always = true, Why = "overlay",
                Processes = new[] { "Overwolf.exe", "OverwolfBrowser.exe", @"\overwolf\" } },   // all but Overwolf.exe unverified
            new App { Name = "Epic overlay", Kind = AppKind.Overlay, Always = true, Why = "overlay",
                Processes = new[] { "EOSOverlayRenderer-Win64-Shipping.exe" } },
            new App { Name = "Xbox Game Bar", Kind = AppKind.Overlay, Always = true, Why = "overlay",
                Processes = new[] { "GameBar.exe", "GameBarFTServer.exe", "EdgeGameAssist.exe" } },

            // Recording and streaming: Light Feather cannot tell cheaply whether they are live, so a running one stays.
            new App { Name = "OBS Studio", Kind = AppKind.Recording, Always = true, Why = "recording or streaming",
                Processes = new[] { "obs64.exe", "obs32.exe", "obs-ffmpeg-mux.exe", "obs-browser-page.exe", @"\obs-studio\",
                    "inject-helper64.exe", "get-graphics-offsets64.exe" } },          // the last two unverified
            new App { Name = "Streamlabs", Kind = AppKind.Recording, Always = true, Why = "recording or streaming",
                Processes = new[] { "Streamlabs OBS.exe", @"\streamlabs" } },         // folder unverified
            new App { Name = "XSplit", Kind = AppKind.Recording, Always = true, Why = "recording or streaming",
                Processes = new[] { "XSplit.Core.exe", @"\xsplit" } },                // unverified
            new App { Name = "Medal", Kind = AppKind.Recording, Always = true, Why = "recording",
                Processes = new[] { "Medal.exe", "MedalEncoder.exe", @"\medal\" } },  // unverified

            // Voice: the gamers' voice apps may start a call mid-game; the rest are kept only during a call.
            new App { Name = "TeamSpeak", Kind = AppKind.Voice, Always = true, Why = "voice chat",
                Processes = new[] { "ts3client_win64.exe", "ts3client_win32.exe", "TeamSpeak.exe" } },
            new App { Name = "Mumble", Kind = AppKind.Voice, Always = true, Why = "voice chat", Processes = new[] { "mumble.exe" } },
            new App { Name = "Steam", Kind = AppKind.Voice, Why = "voice chat", Processes = new[] { "steam.exe" } },
            new App { Name = "Guilded", Kind = AppKind.Voice, Why = "voice chat", Processes = new[] { "Guilded.exe" } },
            new App { Name = "Zoom", Kind = AppKind.Voice, Why = "voice chat", Processes = new[] { "Zoom.exe" } },
            new App { Name = "Microsoft Teams", Kind = AppKind.Voice, Why = "voice chat", Processes = new[] { "ms-teams.exe", "Teams.exe" } },
            new App { Name = "Slack", Kind = AppKind.Voice, Why = "voice chat", Processes = new[] { "slack.exe" } },
            new App { Name = "WhatsApp", Kind = AppKind.Voice, Why = "voice chat", Processes = new[] { "WhatsApp.exe" } },   // unverified
            new App { Name = "Telegram", Kind = AppKind.Voice, Why = "voice chat", Processes = new[] { "Telegram.exe" } },

            // Companions: not games, but kept while a game runs if they were running.
            new App { Name = "Lossless Scaling", Kind = AppKind.Companion, Always = true, Why = "scales the game",
                Processes = new[] { "LosslessScaling.exe" } },
            new App { Name = "Magpie", Kind = AppKind.Companion, Always = true, Why = "scales the game",
                Processes = new[] { "Magpie.exe" } },
            new App { Name = "SteamVR", Kind = AppKind.Companion, Always = true, Why = "VR runtime",
                Processes = new[] { "vrserver.exe", "vrcompositor.exe", "vrmonitor.exe", "vrdashboard.exe", "vrwebhelper.exe", "vrstartup.exe",
                    @"\steamapps\common\steamvr\" } },
        };

        /// <summary>
        /// Lower-case path fragments of VPN clients, kept while a tunnel is up. Most carry "vpn" in a folder or
        /// exe name (OpenVPN Connect, PlanetVPN, VPNLY on the dev machine); the rest are listed by folder.
        /// </summary>
        public static readonly string[] VpnPaths =
        {
            "vpn", @"\windscribe\",
            @"\wireguard\", @"\tailscale\", @"\zerotier\", @"\cloudflare warp\", @"\surfshark\", @"\private internet access\",   // unverified
            @"\cyberghost", @"\hotspot shield\", @"\tunnelbear\", @"\ipvanish\", @"\hamachi\", @"\globalprotect\",               // unverified
            @"\forticlient\", @"\cisco secure client\", @"\cisco anyconnect", @"\exitlag\", @"\wtfast\",                         // unverified
            @"\zscaler\", @"\checkpoint\", @"\pulse secure\", @"\juniper networks\",                                             // unverified
        };

        // ------------------------------------------------------------ folders

        /// <summary>Lower-case fragments of game library folders (detect.md 2, path_pattern).</summary>
        public static readonly string[] LibraryPaths =
        {
            @"\steamapps\common\", @"\epic games\", @"\gog games\", @"\gog galaxy\games\", @"\xboxgames\", @"\riot games\",
            @"\ubisoft game launcher\games\", @"\ea games\", @"\origin games\", @"\rockstar games\",
        };

        /// <summary>Lower-case folders that hold one folder per app: an app's install folder is the one right below the deepest of these.</summary>
        public static readonly string[] AppContainers =
        {
            @"\program files\", @"\program files (x86)\", @"\programdata\", @"\appdata\local\", @"\appdata\local\programs\",
            @"\appdata\roaming\", @"\windowsapps\", @"\steamapps\common\", @"\epic games\", @"\gog games\", @"\gog galaxy\games\",
            @"\xboxgames\", @"\riot games\", @"\games\",
        };

        /// <summary>Folder names too broad to keep whole: libraries and system folders, never one game's install folder.</summary>
        public static readonly HashSet<string> NotGameFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "common", "steamapps", "SteamLibrary", "Steam", "Epic Games", "GOG Games", "GOG Galaxy", "XboxGames", "Riot Games", "Games",
            "Program Files", "Program Files (x86)", "ProgramData", "WindowsApps", "Users", "AppData", "Local", "Roaming", "Programs",
            "Desktop", "Downloads", "Documents",
        };

        /// <summary>
        /// OneDrive's own folder ("OneDrive", "OneDrive - Contoso"). It holds the user's desktop and documents, named in
        /// the user's language (OneDrive\Escritorio), so neither it nor a folder right inside it is one game's folder.
        /// </summary>
        internal static bool OneDrive(string folderName)
        {
            return folderName != null && folderName.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------ questions

        /// <summary>
        /// Anti-cheat products protecting the game installed at root, e.g. "Easy Anti-Cheat", "BattlEye", "Vanguard".
        /// Looks for markers in the exe's folder and its parents up to root (EasyAntiCheat\Settings.json naming this
        /// exe or the EAC setup exe, start_protected_game.exe, a BattlEye folder or &lt;Game&gt;_BE.exe, equ8, pb,
        /// GameGuard, XIGNCODE, AntiCheatExpert, RobloxPlayerBeta.exe), then adds products whose driver service runs
        /// and relates to this game: its driver file lives in the game's folders, or the game is one it protects without
        /// a marker (Vanguard: Riot's games).
        /// Cost: a few File.Exists/Directory.Exists calls and at most one small file read (Settings.json). The running
        /// drivers come from the registry's service names (about 3 ms) plus a status query per matching name, and are
        /// reused for 30 s, so repeated calls are nearly free. Call it when a session starts, not in a loop.
        /// </summary>
        public static List<string> AntiCheatsFor(string root, string exePath)
        {
            return AntiCheatsFor(root, exePath, false);
        }

        /// <summary>
        /// As above. anyGame: exePath is the game being boosted, so products whose games cannot be told apart
        /// (<see cref="AntiCheat.AnyGame"/>: ACE, HoYoverse, NetEase, Denuvo) count for it while their driver runs.
        /// Leave it false to judge an exe that may not be a game, or every exe would look protected.
        /// </summary>
        public static List<string> AntiCheatsFor(string root, string exePath, bool anyGame)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(exePath)) return found;
            var folders = GameFolders(root, exePath);
            string exeName = FileName(exePath);
            foreach (var ac in AntiCheats)
                if (HasMarker(ac, folders, exeName)) found.Add(ac.Name);

            string lowerExe = exePath.ToLowerInvariant();
            foreach (var driver in RunningDrivers())
            {
                if (found.Contains(driver.Product.Name)) continue;
                if ((anyGame && driver.Product.AnyGame) || ByPath(driver.Product.Games, lowerExe) || ByName(driver.Product.Games, exeName)
                    || InFolders(driver.Image, folders))
                    found.Add(driver.Product.Name);
            }
            return found;
        }

        /// <summary>
        /// True for processes of anti-cheat products (vgc.exe, vgtray.exe, EasyAntiCheat*.exe, BEService*.exe, FACEIT*.exe,
        /// EAAntiCheat*.exe, SGuard*.exe, GameMon*.des...), by exe name or install path, and for anything whose name or
        /// folder says "anti-cheat". Nothing may close, limit or reprioritise these. String checks only.
        /// </summary>
        public static bool IsAntiCheat(string exeName, string path)
        {
            bool byName;
            return AntiCheatOf(exeName, path == null ? null : path.ToLowerInvariant(), out byName) != null;
        }

        /// <summary>
        /// The anti-cheat a process belongs to, <see cref="UnknownAntiCheat"/> when only the words "anti-cheat" match,
        /// or null. byName: the exe name matched, so the name alone can identify new instances. String checks only.
        /// </summary>
        internal static AntiCheat AntiCheatOf(string exeName, string lowerPath, out bool byName)
        {
            byName = true;
            foreach (var ac in AntiCheats)
                if (ByName(ac.Processes, exeName)) return ac;
            if (HasWord(exeName)) return UnknownAntiCheat;
            byName = false;
            foreach (var ac in AntiCheats)
                if (ByPath(ac.Processes, lowerPath)) return ac;
            return HasWord(lowerPath) ? UnknownAntiCheat : null;
        }

        /// <summary>Services and drivers of anti-cheat products (vgc, vgk, EasyAntiCheat_EOS, BEService, BEDaisy, FACEIT, ...): never stopped. String checks only.</summary>
        public static bool IsAntiCheatService(string serviceName)
        {
            if (string.IsNullOrEmpty(serviceName)) return false;
            foreach (var ac in AntiCheats)
                if (ByName(ac.Services, serviceName) || ByName(ac.Drivers, serviceName)) return true;
            return HasWord(serviceName);
        }

        /// <summary>
        /// The platform of a launcher or platform client that starts games: "Steam" for steam.exe, "Epic" for
        /// EpicGamesLauncher.exe, "Riot" for RiotClientServices.exe, "Rockstar" for Launcher.exe only under
        /// \Rockstar Games\Launcher\, and so on; null for anything else. String checks only.
        /// </summary>
        public static string LauncherPlatform(string exeName, string path)
        {
            string lower = path == null ? null : path.ToLowerInvariant();
            foreach (var p in Platforms)
                if (ByName(p.Launchers, exeName) || ByPath(p.Launchers, lower)) return p.Name;
            return null;
        }

        /// <summary>The platform called name ("Steam", or its display name), or null.</summary>
        internal static Platform FindPlatform(string name)
        {
            foreach (var p in Platforms)
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Display, name, StringComparison.OrdinalIgnoreCase))
                    return p;
            return null;
        }

        /// <summary>The platform a process belongs to (launcher or helper), or null.</summary>
        internal static Platform PlatformOf(string exeName, string lowerPath)
        {
            foreach (var p in Platforms)
                if (ByName(p.Launchers, exeName) || ByName(p.Processes, exeName)) return p;
            foreach (var p in Platforms)
                if (ByPath(p.Launchers, lowerPath) || ByPath(p.Processes, lowerPath)) return p;
            return null;
        }

        /// <summary>The anti-cheat called name, ignoring case, spaces and hyphens ("Riot Vanguard" finds Vanguard), or null.</summary>
        internal static AntiCheat FindAntiCheat(string name)
        {
            string wanted = Squeeze(name);
            if (wanted.Length == 0) return null;
            foreach (var ac in AntiCheats)
            {
                string known = Squeeze(ac.Name);
                if (wanted == known || wanted.EndsWith(known, StringComparison.Ordinal)) return ac;
            }
            return null;
        }

        /// <summary>The overlay, voice, recording or companion app a process belongs to, or null.</summary>
        internal static App AppOf(string exeName, string lowerPath)
        {
            foreach (var app in Apps)
                if (ByName(app.Processes, exeName)) return app;
            foreach (var app in Apps)
                if (ByPath(app.Processes, lowerPath)) return app;
            return null;
        }

        internal static bool IsVpnClient(string lowerPath) { return Contains(lowerPath, VpnPaths); }

        /// <summary>Microsoft Edge WebView2, which shows web pages inside other apps: it belongs to the app that started it.</summary>
        internal static bool IsWebView(string exeName) { return string.Equals(exeName, "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase); }

        internal static bool InLibrary(string lowerPath) { return Contains(lowerPath, LibraryPaths); }

        /// <summary>java.exe or javaw.exe: a runtime that runs many programs, so its path does not tell one program apart.</summary>
        internal static bool SharedRuntime(string exePath)
        {
            string name = FileName(exePath);
            return string.Equals(name, "java.exe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "javaw.exe", StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------ matching

        /// <summary>True when an entry without a backslash matches the exe name ("*" allowed).</summary>
        internal static bool ByName(string[] entries, string exeName)
        {
            if (entries == null || string.IsNullOrEmpty(exeName)) return false;
            foreach (var e in entries)
                if (e.IndexOf('\\') < 0 && Like(exeName, e)) return true;
            return false;
        }

        /// <summary>True when an entry with a backslash occurs in the lower-case path.</summary>
        internal static bool ByPath(string[] entries, string lowerPath)
        {
            if (entries == null || lowerPath == null) return false;
            foreach (var e in entries)
                if (e.IndexOf('\\') >= 0 && lowerPath.IndexOf(e, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>Case-insensitive match where "*" stands for any run of characters.</summary>
        internal static bool Like(string value, string pattern)
        {
            if (value == null) return false;
            if (pattern.IndexOf('*') < 0) return string.Equals(value, pattern, StringComparison.OrdinalIgnoreCase);
            string[] parts = pattern.Split('*');
            int at = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length == 0) continue;
                if (i == 0)
                {
                    if (!value.StartsWith(part, StringComparison.OrdinalIgnoreCase)) return false;
                    at = part.Length;
                }
                else if (i == parts.Length - 1)
                {
                    return value.Length - at >= part.Length && value.EndsWith(part, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    int found = value.IndexOf(part, at, StringComparison.OrdinalIgnoreCase);
                    if (found < 0) return false;
                    at = found + part.Length;
                }
            }
            return true;
        }

        static bool Contains(string lowerPath, string[] fragments)
        {
            if (lowerPath == null) return false;
            foreach (var f in fragments)
                if (lowerPath.IndexOf(f, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        static bool HasWord(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (var word in AntiCheatWords)
                if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static string Squeeze(string name)
        {
            return name == null ? "" : name.Replace(" ", "").Replace("-", "").ToLowerInvariant();
        }

        // ------------------------------------------------------------ markers in the game's folders

        static readonly Regex Executable = new Regex("\"executable\"\\s*:\\s*\"([^\"]+)\"",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// The exe's folder and its parents up to the install root, where anti-cheat markers live. An Unreal game
        /// sits in &lt;root&gt;\&lt;Project&gt;\Binaries\Win64, so its markers are reached even when the root given is the exe's own folder.
        /// </summary>
        static List<string> GameFolders(string root, string exePath)
        {
            var folders = new List<string>();
            string exeDir = Parent(exePath);
            string top = string.IsNullOrEmpty(root) ? null : root.TrimEnd('\\');
            bool inside = exeDir != null && top != null
                && (exeDir.Equals(top, StringComparison.OrdinalIgnoreCase) || exeDir.StartsWith(top + "\\", StringComparison.OrdinalIgnoreCase));

            string dir = exeDir;
            for (int depth = 0; dir != null && depth < 8; depth++)
            {
                folders.Add(dir);
                if (!inside || dir.Equals(top, StringComparison.OrdinalIgnoreCase)) break;
                dir = Parent(dir);
            }
            if (!inside && top != null) AddOnce(folders, top);

            int binaries = exeDir == null ? -1 : exeDir.IndexOf(@"\Binaries\", StringComparison.OrdinalIgnoreCase);
            if (binaries > 0 && (!inside || exeDir.Equals(top, StringComparison.OrdinalIgnoreCase)))
            {
                string project = exeDir.Substring(0, binaries);
                AddOnce(folders, project);
                string above = Parent(project);
                if (above != null && !NotGameFolders.Contains(FileName(above))) AddOnce(folders, above);
            }
            return folders;
        }

        static bool HasMarker(AntiCheat ac, List<string> folders, string exeName)
        {
            if (ac.Markers == null) return false;
            foreach (var folder in folders)
                foreach (var marker in ac.Markers)
                {
                    try
                    {
                        if (marker.EndsWith("\\", StringComparison.Ordinal))
                        {
                            if (Directory.Exists(Path.Combine(folder, marker))) return true;
                        }
                        else if (marker.IndexOf('*') >= 0)
                        {
                            foreach (var file in Directory.EnumerateFiles(folder, marker)) return true;
                        }
                        else if (marker.EndsWith("Settings.json", StringComparison.OrdinalIgnoreCase))
                        {
                            if (NamesExe(Path.Combine(folder, marker), exeName)) return true;
                        }
                        else if (File.Exists(Path.Combine(folder, marker))) return true;
                    }
                    catch (IOException) { }                    // folder gone, or the file is locked
                    catch (UnauthorizedAccessException) { }
                    catch (ArgumentException) { }              // a path Windows cannot use
                    catch (SecurityException) { }
                }
            return false;
        }

        /// <summary>True when an EasyAntiCheat Settings.json (a few hundred bytes) names this exe as the game it starts.</summary>
        static bool NamesExe(string settings, string exeName)
        {
            var info = new FileInfo(settings);
            if (exeName == null || !info.Exists || info.Length > 64 * 1024) return false;
            var match = Executable.Match(File.ReadAllText(settings));
            if (!match.Success) return false;
            string named = match.Groups[1].Value.Replace('/', '\\');
            return string.Equals(named.Substring(named.LastIndexOf('\\') + 1), exeName, StringComparison.OrdinalIgnoreCase);
        }

        static bool InFolders(string file, List<string> folders)
        {
            if (string.IsNullOrEmpty(file)) return false;
            foreach (var folder in folders)
                if (file.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string Parent(string path)
        {
            try { return string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(path); }
            catch (ArgumentException) { return null; }
            catch (PathTooLongException) { return null; }
        }

        static string FileName(string path)
        {
            try { return Path.GetFileName(path); }
            catch (ArgumentException) { return null; }
        }

        static void AddOnce(List<string> folders, string folder)
        {
            foreach (var f in folders)
                if (f.Equals(folder, StringComparison.OrdinalIgnoreCase)) return;
            folders.Add(folder);
        }

        // ------------------------------------------------------------ running anti-cheat drivers

        sealed class Driver
        {
            public AntiCheat Product;
            /// <summary>The driver file, as a plain path where the registry gives one.</summary>
            public string Image;
        }

        static readonly object Gate = new object();
        static List<Driver> drivers;
        static DateTime driversRead;

        /// <summary>
        /// Running services whose names match an anti-cheat's driver patterns. Lists the service names from the
        /// registry (about 3 ms for 950 names) and asks the service manager only about the few that match. Reused
        /// for 30 s: anti-cheats dislike being polled, and drivers rarely change while a game runs.
        /// </summary>
        static List<Driver> RunningDrivers()
        {
            lock (Gate)
            {
                if (drivers != null && DateTime.UtcNow - driversRead < TimeSpan.FromSeconds(30)) return drivers;
                var list = new List<Driver>();
                try
                {
                    using (var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                    {
                        if (services != null)
                            foreach (var name in services.GetSubKeyNames())
                            {
                                var product = DriverOf(name);
                                if (product != null && Running(name)) list.Add(new Driver { Product = product, Image = ImagePath(services, name) });
                            }
                    }
                }
                catch (SecurityException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                drivers = list;
                driversRead = DateTime.UtcNow;
                return list;
            }
        }

        static AntiCheat DriverOf(string serviceName)
        {
            foreach (var ac in AntiCheats)
                if (ByName(ac.Drivers, serviceName)) return ac;
            return null;
        }

        static bool Running(string serviceName)
        {
            try
            {
                using (var service = new ServiceController(serviceName))
                    return service.Status != ServiceControllerStatus.Stopped;
            }
            catch (InvalidOperationException) { return false; }   // gone since the registry was read, or no access
            catch (Win32Exception) { return false; }
            catch (ArgumentException) { return false; }
        }

        /// <summary>The service's file from ImagePath, without quotes or the \??\ prefix drivers use, or null.</summary>
        static string ImagePath(RegistryKey services, string name)
        {
            try
            {
                using (var key = services.OpenSubKey(name))
                {
                    var image = key == null ? null : key.GetValue("ImagePath") as string;
                    if (string.IsNullOrWhiteSpace(image)) return null;
                    image = image.Trim();
                    if (image.StartsWith("\"", StringComparison.Ordinal))
                    {
                        int end = image.IndexOf('"', 1);
                        image = end > 0 ? image.Substring(1, end - 1) : image.Trim('"');
                    }
                    if (image.StartsWith(@"\??\", StringComparison.Ordinal)) image = image.Substring(4);
                    return image;
                }
            }
            catch (SecurityException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }
}
