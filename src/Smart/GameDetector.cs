using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;

namespace LightFeather
{
    /// <summary>
    /// Notices games starting and ending (notes/smart-boost/research/detect.md, sections 2, 3, 5 and 6). A process is
    /// scored mostly from facts about its exe, worked out once per exe and cached: store library, Windows' game list,
    /// engine and SDK files, emulators, anti-cheat, graphics imports. Live signals break ties: Steam's running app, the
    /// launcher or frontend that started it, Minecraft's command line, a full-screen foreground window. The watcher lists
    /// process IDs once a second and looks closer only at new ones; while a game runs it only follows the game's own processes.
    /// Read-only and anti-cheat safe: processes are opened with PROCESS_QUERY_LIMITED_INFORMATION (plus SYNCHRONIZE on
    /// the game's own processes while its session lasts), never for memory or modules, and nothing is written.
    /// </summary>
    internal sealed class GameDetector
    {
        const int TickMs = 1000;
        /// <summary>A session ends this long after its last game process; a restart within it continues the session.</summary>
        const int GraceMs = 20000;
        /// <summary>A new or newly focused process is re-scored once a second for this long.</summary>
        const int WatchMs = 15000;
        const int FullShortMs = 3000, FullLongMs = 10000;
        const int GameScore = 60, ProbableScore = 35, ReportScore = 20, PinScore = 1000;
        /// <summary>
        /// A probable game (35 to 59) needs this much game evidence: graphics imports and full screen alone are not
        /// enough, as many apps have both. Exclusive full screen is not enough either: video players use it too (madVR).
        /// </summary>
        const int MinEvidence = 20;
        const int EngineCap = 40, ImportCap = 15;
        /// <summary>NtQueryInformationProcess class for the command line (Windows 8.1 and later; limited query right only).</summary>
        const int ProcessCommandLineInformation = 60;
        /// <summary>The longest command line Windows allows (32,767 characters) plus the UNICODE_STRING header.</summary>
        const int MaxCommandBytes = 32768 * 2 + 64;
        /// <summary>Game processes held open (limited query and wait rights only), so their PIDs cannot be reused unseen.</summary>
        const int MaxHeld = 16;
        const int MaxFiles = 400, MaxFolders = 40, MaxFacts = 1024;
        const uint StillActive = 259, WaitTimeout = 258;

        /// <summary>Launchers, bootstrappers, crash reporters, installers and services: part of a game, never the game itself (detect.md 5).</summary>
        static readonly string[] HelperNames =
        {
            "*launcher*.exe", "*bootstrap*.exe", "*patcher*.exe", "*updater*.exe", "*update.exe", "*downloader*.exe", "*helper*.exe",
            "*service*.exe", "*subprocess*.exe", "QtWebEngineProcess.exe", "PlayGTA*.exe", "PlayRDR*.exe", "*_BE.exe", "*_EAC*.exe",
            "*crashreport*.exe", "*crashhandler*.exe", "*crash_handler*.exe", "*crashpad*.exe", "*crashsender*.exe", "*crashupload*.exe",
            "*errorreporter*.exe", "BsSndRpt*.exe", "BugSplat*.exe",
            "*setup*.exe", "*install*.exe", "unins*.exe", "*redist*.exe", "*prereq*.exe", "dotNetFx*.exe", "oalinst.exe",
        };

        /// <summary>
        /// Words that make an exe a dedicated server when they start a word of its name (PalServer.exe, valheim_server.exe),
        /// not when they are inside one (Observer.exe).
        /// </summary>
        static readonly string[] ServerWords = { "server", "dedicated" };

        static readonly string[] HelperFolders = { @"\_commonredist\", @"\commonredist\", @"\__installer\", @"\redist\", @"\redistributables\", @"\directx\" };

        /// <summary>Wallpaper apps: full screen, GPU busy, often installed through Steam, never games.</summary>
        static readonly string[] WallpaperNames =
        {
            "wallpaper32.exe", "wallpaper64.exe", "webwallpaper*.exe", "edgewallpaper*.exe", "applicationwallpaperinject*.exe",
            "wallpaperui.exe", "wallpaperservice*.exe", "WallpaperAlive*.exe", "Lively.exe", "Livelywpf.exe",
            "Live2DViewerEX.exe",   // unverified
        };

        static readonly string[] WallpaperFolders = { @"\steamapps\common\wallpaper_engine\", @"\steamapps\common\wallpaper alive\", @"\lively wallpaper\" };

        /// <summary>
        /// Emulators, by the exe that runs the game (ES-DE's and RetroBat's find rules, the projects' own releases). They
        /// run games, so they are never helpers. Being in front, either full screen or started by a launcher or frontend,
        /// decides the rest (detect.md 5): until then Score keeps them below 60, except in a boost by hand. Their setup
        /// tools, updaters and netplay room servers have other names. Names other apps use too (Play.exe, Player.exe,
        /// Fusion.exe, fuse.exe, SSF.exe, kronos.exe) stay out.
        /// </summary>
        static readonly string[] EmulatorNames =
        {
            "retroarch.exe", "retroarch_angle.exe",
            "Dolphin.exe", "PrimeHack.exe",                                     // GameCube and Wii; Study tells KDE's file manager apart
            "pcsx2-qt*.exe", "pcsx2.exe",                                       // PlayStation 2: Qt builds (-qtx64, -qtx64-avx2) and 1.6
            "duckstation-qt*.exe", "duckstation-nogui*.exe", "PPSSPPWindows*.exe", "rpcs3.exe", "Vita3K.exe", "shadPS4.exe",
            "Ryujinx.exe", "Ryujinx.Ava.exe",                                   // Switch: Ryujinx, now released as Ryubing
            "eden.exe", "citron.exe", "sudachi.exe", "yuzu.exe",                // Switch: yuzu's forks (Eden and Citron still released)
            "Cemu.exe",
            "citra-qt.exe", "lime3ds.exe", "lime3ds-gui.exe", "lime-qt.exe", "azahar.exe", "azaharplus.exe", "mandarine-qt.exe",
            "Alber.exe",                                                        // 3DS: Citra and its forks, Panda3DS
            "melonDS.exe", "mGBA.exe", "visualboyadvance-m.exe", "SameBoy.exe", "Gearboy.exe", "SkyEmu.exe",
            "xemu.exe", "xenia.exe", "xenia_canary.exe", "xenia_edge.exe", "cxbx.exe",
            "flycast.exe", "flycast-dojo.exe", "redream.exe", "demul.exe",
            "mame.exe", "groovymame.exe", "fbneo64.exe", "fbneo.exe", "Supermodel.exe",
            "Project64.exe", "simple64-gui.exe", "RMG.exe", "mupen64plus-ui-console.exe", "ares.exe",
            "snes9x-x64.exe", "bsnes.exe", "Mesen.exe", "punes64.exe",
            "Stella.exe", "Altirra64.exe", "Altirra.exe", "hatari.exe", "blastem.exe", "yabasanshiro.exe", "mednafen.exe", "BigPEmu.exe",
            "dosbox.exe", "dosbox-x.exe", "DOSBoxPure.exe", "scummvm.exe", "pico8.exe", "tic80.exe",
            "ymir-sdl3.exe", "gopher64*.exe", "Geargrafx.exe", "noods.exe", "openmsx.exe", "hypseus.exe",
            "x64sc.exe", "xvic.exe", "xplus4.exe",                              // VICE: Commodore 64, VIC-20 and Plus/4
            "Triforce.exe", "DolphinWX.exe",                                    // Triforce, Dolphin's arcade fork
            "VPinballX*.exe",                                                   // Visual Pinball X: DirectX, OpenGL and BGFX builds
            "snes9x.exe", "winuae64.exe", "winuae.exe",   // unverified
        };

        /// <summary>
        /// Frontends that start games and emulators, by exe name, each followed by the name shown. Never the game
        /// themselves: like a store's launcher, they give the game they start its launcher points and join its launch chain.
        /// They start media players and other apps too, so the points go only to a program with game evidence of its own.
        /// </summary>
        static readonly string[] Frontends =
        {
            "LaunchBox.exe", "LaunchBox", "BigBox.exe", "LaunchBox Big Box",
            "Playnite.DesktopApp.exe", "Playnite", "Playnite.FullscreenApp.exe", "Playnite",
            "ES-DE.exe", "ES-DE", "EmulationStation.exe", "EmulationStation", "RetroBat.exe", "RetroBat", "emulatorLauncher.exe", "RetroBat",
            "pegasus-fe.exe", "Pegasus", "attract.exe", "Attract-Mode", "attractplus.exe", "Attract-Mode Plus",
            "parallel-launcher.exe", "Parallel Launcher", "shadPS4QtLauncher.exe", "shadPS4's launcher", "retrofe.exe", "RetroFE",
            "PinUpMenu.exe", "PinUP Popper", "PinballY.exe", "PinballY", "PinballX.exe", "PinballX",   // virtual pinball
            "HyperSpin.exe", "HyperSpin", "RocketLauncher.exe", "RocketLauncher",   // unverified
        };

        /// <summary>
        /// Words in a java.exe or javaw.exe command line that only Minecraft: Java Edition's client has: the main classes of
        /// the game and its mod loaders, and the entry points of launchers that pass the rest on standard input.
        /// </summary>
        static readonly string[] MinecraftClients =
        {
            "net.minecraft.client.main.Main",                       // vanilla and OptiFine
            ".launch.knot.KnotClient",                              // Fabric (net.fabricmc.loader[.impl]) and Quilt (org.quiltmc.loader.impl)
            "net.neoforged.fml.startup.Client",                     // NeoForge for Minecraft 1.21.9 and later
            "io.github.zekerzhayard.forgewrapper.installer.Main",   // ForgeWrapper, which some launchers use to start Forge and NeoForge
            "org.prismlauncher.EntryPoint", "org.multimc.EntryPoint", "NewLaunch",   // Prism Launcher, MultiMC, PolyMC
            "com.moonsworth.lunar.",                                // Lunar Client
        };

        /// <summary>Words only a Minecraft server's command line has. A server is never the game played on this PC.</summary>
        static readonly string[] MinecraftServers =
        {
            ".launch.knot.KnotServer",                              // Fabric and Quilt
            "net.minecraft.server.Main", "net.minecraft.bundler.Main", "net.fabricmc.installer.ServerLauncher",
            "ServerTweaker",   // unverified, this line and the one above (Forge's FMLServerTweaker before Minecraft 1.13)
        };

        /// <summary>Apps that go full screen or use the GPU but are not games (detect.md 2, negative), by kind.</summary>
        static readonly Dictionary<string, string[]> AppKinds = new Dictionary<string, string[]>
        {
            { "browser", new[] { "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "iexplore.exe",
                "waterfox.exe", "librewolf.exe", "thorium.exe", "msedgewebview2.exe" } },
            { "video player", new[] { "vlc.exe", "mpc-hc*.exe", "mpc-be*.exe", "PotPlayer*.exe", "mpv.exe", "kodi.exe", "Plex*.exe",
                "KMPlayer*.exe", "Stremio*.exe", "smplayer.exe", "mpvnet.exe", "mpc-qt.exe", "GOM.exe", "wmplayer.exe",
                "JellyfinMediaPlayer.exe",
                // JRiver, Zoom Player, MediaPortal and DVBViewer can take exclusive full screen (madVR), as games do.
                "Media Center*.exe", "zplayer.exe", "MediaPortal.exe", "DVBViewer.exe" } },
            { "Office app", new[] { "POWERPNT.EXE", "WINWORD.EXE", "EXCEL.EXE", "OUTLOOK.EXE", "ONENOTE.EXE", "MSACCESS.EXE",
                "VISIO.EXE", "soffice*.exe", "Acrobat.exe", "AcroRd32.exe" } },
            { "code editor", new[] { "devenv.exe", "Code.exe", "Cursor.exe", "idea64.exe", "rider64.exe", "pycharm64.exe",
                "clion64.exe", "webstorm64.exe", "goland64.exe", "studio64.exe", "sublime_text.exe", "notepad++.exe" } },
            { "creative app", new[] { "blender.exe", "Photoshop.exe", "Illustrator.exe", "AfterFX.exe", "Adobe Premiere Pro.exe",
                "Resolve.exe", "krita.exe", "gimp*.exe", "3dsmax.exe", "maya.exe", "houdini*.exe", "Cinema 4D.exe", "Substance*.exe",
                "Aseprite.exe", "UnrealEditor*.exe", "UE4Editor*.exe", "Unity.exe", "Unity Hub.exe", "Godot*.exe",
                // Made with Godot or GameMaker: the engine files beside the exe look like a portable game's.
                "Pixelorama.exe", "PixelComposer.exe", "material_maker.exe", "Dungeondraft.exe",
                "Lorien.exe" } },   // unverified
            { "mod manager", new[] { "Vortex.exe", "ModOrganizer.exe", "r2modman.exe" } },
            { "remote desktop or virtual machine", new[] { "msrdc.exe", "vmware*.exe", "VirtualBox*.exe", "AnyDesk.exe",
                "TeamViewer*.exe", "RustDesk.exe" } },
            // Apps from the Steam library that run all day (Unity, Godot or Unreal ones look like games): as games they would
            // take the only session.
            { "streaming avatar app", new[] { "VTube Studio.exe", "Warudo.exe",
                "VSeeFace.exe", "VNyan.exe", "Animaze.exe" } },   // unverified: the last three
            { "desktop companion that runs all day", new[] { "BongoCat.exe", "Banana.exe", "Rusty's Retirement.exe", "DesktopMate.exe",
                "MateEngineX.exe", "VPet-Simulator.Windows*.exe", "VPet.Solution.exe", "TinyPasture.exe",
                "SpiritCity.exe", "SpiritCity-Win64-Shipping.exe" } },   // Spirit City: Lofi Sessions
        };

        /// <summary>Library path fragments (lower case) and their platforms, for games without a store record.</summary>
        static readonly string[] LibraryPlatforms =
        {
            @"\steamapps\common\", "Steam", @"\epic games\", "Epic", @"\gog games\", "GOG", @"\gog galaxy\games\", "GOG",
            @"\xboxgames\", "Xbox", @"\riot games\", "Riot", @"\ubisoft game launcher\games\", "Ubisoft", @"\ea games\", "EA",
            @"\origin games\", "EA", @"\rockstar games\", "Rockstar",
        };

        /// <summary>Launchers' own folders inside library paths: not game folders.</summary>
        static readonly string[] LauncherFolders =
        {
            @"\steamapps\common\steamworks shared\", @"\epic games\launcher\", @"\epic games\epic online services\",
            @"\riot games\riot client\", @"\rockstar games\launcher\", @"\rockstar games\social club\",
        };

        static readonly Dictionary<string, int> ImportPoints = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "d3d12.dll", 10 }, { "vulkan-1.dll", 10 }, { "GameInput.dll", 10 }, { "xinput9_1_0.dll", 10 },
            { "d3d11.dll", 5 }, { "d3d9.dll", 5 }, { "dxgi.dll", 5 }, { "opengl32.dll", 5 },
        };

        /// <summary>Folder names a game keeps its exe in below its install folder.</summary>
        static readonly HashSet<string> BuildFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "bin32", "bin64", "binaries", "win32", "win64", "x86", "x64", "x86_64", "amd64", "_retail_", "_classic_", "_ptr_",
            "retail", "release", "shipping", "game", "client",
        };

        static readonly HashSet<string> GenericTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "BootstrapPackagedGame", "UnrealGame", "UE4Game", "Unity Player", "Game", "Launcher", "Application",
        };

        static readonly string[] ShellClasses = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };
        static readonly int BasicSize = Marshal.SizeOf(typeof(Native.PROCESS_BASIC_INFORMATION));

        readonly GameLibrary library;
        readonly Pins games, notGames;
        readonly Action<string> log;
        readonly object gate = new object();
        ManualResetEvent stopping;
        Thread thread;
        GameSession published;

        // The watcher thread's state (or the one-shot scan's, which owns its own instance).
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Dictionary<uint, Seen> table = new Dictionary<uint, Seen>();
        readonly Dictionary<string, Facts> facts = new Dictionary<string, Facts>(StringComparer.OrdinalIgnoreCase);
        readonly List<Seen> fresh = new List<Seen>(), watched = new List<Seen>();
        readonly List<uint> gone = new List<uint>();
        readonly HashSet<string> reported = new HashSet<string>();
        readonly StringBuilder className = new StringBuilder(64);
        uint[] ids = new uint[1024];
        long now, fullSince;
        int tick, steamTick = -1, steamApp, held, studied;
        IntPtr front;
        uint frontPid;
        bool frontIgnored, full, reviewAll = true, dirty, changed, graceExtended;
        /// <summary>The session is Minecraft's: other programs from its Java runtime are not part of it.</summary>
        bool minecraftSession;
        /// <summary>
        /// A boost started by hand (<see cref="FindRunningGame"/>): Light Feather or the desktop is in front then, so an
        /// emulator counts without being in front. Missed there, it could be closed with the background apps.
        /// </summary>
        bool byHand;
        /// <summary>
        /// The process a boost by hand took as its game (PID and start time, 0 for none), counted as byHand counts it,
        /// so the watcher follows it and the boost lets go of it when it closes. Copied from what <see cref="Accept"/>
        /// leaves under gate at the start of each pass.
        /// </summary>
        uint handedPid, acceptPid;
        long handedCreated, acceptCreated;
        /// <summary>The live session, never handed out. graceSince: when its last game process went, -1 while one runs.</summary>
        GameSession session;
        long graceSince = -1;
        /// <summary>A session that ended in this pass: reported after it, once a game that replaced it has started.</summary>
        GameSession endedLater;

        /// <param name="pinnedGames">Full exe paths the user marked as games (any case); read through the delegate on every check.</param>
        /// <param name="pinnedNotGames">Full exe paths the user marked as not games.</param>
        /// <param name="log">One line per session event the controller cannot see itself, such as a restart kept in the same session.</param>
        public GameDetector(GameLibrary library, Func<ICollection<string>> pinnedGames, Func<ICollection<string>> pinnedNotGames, Action<string> log)
        {
            this.library = library;
            games = new Pins(pinnedGames);
            notGames = new Pins(pinnedNotGames);
            this.log = log;
        }

        /// <summary>
        /// Raised on the detector thread, outside any lock, each with its own copy. Started: a game session began (pinned;
        /// or score 60 or more, which an emulator reaches only in front, either full screen or started by a launcher or
        /// frontend, or when a boost by hand took it (<see cref="Accept"/>); or 35 and more after 10 s full screen in
        /// front, with 20 points of game evidence). Helpers (launchers, bootstrappers, crash reporters, anti-cheat,
        /// platform apps, frontends) never start one. Changed: processes joined
        /// the session or its launch chain, or its main process changed (a restart); processes that exit leave quietly,
        /// and Current shows them gone. Ended: none of the game's own processes for 20 s; helpers left running (a launcher
        /// that stays open) do not keep it alive. A game that replaces the session in the same pass is Started before the
        /// old one is Ended, unless it has the old one's exe: then it is Started after.
        /// ExePath never changes within a session, so it identifies the session in all three.
        /// </summary>
        public event Action<GameSession> Started, Changed, Ended;

        /// <summary>A copy of the current session (never the live object), or null. Cost: one copy under a lock.</summary>
        public GameSession Current
        {
            get { lock (gate) return published == null ? null : Copy(published); }
        }

        /// <summary>
        /// Starts the watcher thread (below normal priority, background). The first pass treats every running process as
        /// new, so a game that is already running is found. Cost of that pass: 90 to 140 ms on the development PC (257
        /// processes, 26 exes studied; more on a cold disk), once. After it, 0.03 ms per second (median measured there):
        /// one process list and one foreground check, no allocations. While a game runs, no foreground check either.
        /// </summary>
        public void Start()
        {
            if (thread != null) return;
            stopping = new ManualResetEvent(false);
            thread = new Thread(Run) { IsBackground = true, Name = "Light Feather game detector", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        /// <summary>Stops and joins the thread (at most 3 s). Safe to call twice, and from an event handler (which only asks it to stop).</summary>
        public void Stop()
        {
            var t = thread;
            if (t == null) return;
            stopping.Set();
            if (t != Thread.CurrentThread) t.Join(3000);
        }

        /// <summary>
        /// A boost by hand took this process (PID and start time) as its game. The watcher counts it as that boost did
        /// (an emulator in a window), so it starts a session for it and reports when it ends; 0 hands nothing over. Any
        /// thread; taken at the next pass.
        /// </summary>
        public void Accept(uint pid, long created)
        {
            lock (gate)
            {
                acceptPid = pid;
                acceptCreated = created;
            }
        }

        /// <summary>
        /// One-shot scan for a boost started by hand: the best game running now as a session (Members and Ancestors
        /// filled), or null. A single look cannot wait, so a full-screen foreground window counts as 10 s of full screen,
        /// and an emulator counts without being in front (byHand).
        /// Fills report (if not null) with every process scored 20 or more, best first. Never throws. Cost: like the
        /// watcher's first pass, about 0.1 s.
        /// </summary>
        public static GameSession FindRunningGame(GameLibrary library, ICollection<string> pinnedGames, ICollection<string> pinnedNotGames,
            List<Candidate> report)
        {
            try { return new GameDetector(library, () => pinnedGames, () => pinnedNotGames, null).FindNow(report); }
            catch (Exception) { return null; }   // the public API never throws: no game is the safe answer
        }

        /// <summary>One process the one-shot scan scored, with its reasons and their points.</summary>
        internal sealed class Candidate
        {
            public uint Pid;
            public string Path;
            public int Score;
            public List<string> Reasons;
        }

        /// <summary>
        /// For --detect: a readable report of the installed games per platform, what is in front now, the game found (as
        /// Smart Boost finds it on its own, not as a boost by hand: see byHand) and every candidate scored 20 or more
        /// (score, game evidence, reasons, path, root, processes, anti-cheat), and what the scan cost.
        /// Read-only. Cost: one first pass plus 20 watcher checks, under a second.
        /// </summary>
        public static string Describe(GameLibrary library, ICollection<string> pinnedGames, ICollection<string> pinnedNotGames)
        {
            var text = new StringBuilder();
            var scan = new GameDetector(library, () => pinnedGames, () => pinnedNotGames, null);
            IntPtr dpi = PerMonitorDpi();
            try { scan.Write(text); }
            catch (Exception ex) { text.AppendLine().AppendLine("The scan stopped early: " + Format.Error(ex)); }   // a report, never a crash
            finally
            {
                scan.ReleaseAll();
                RestoreDpi(dpi);
            }
            return text.ToString();
        }

        // ------------------------------------------------------------ records

        /// <summary>Points and the words that explain them.</summary>
        struct Reason
        {
            public readonly int Points;
            public readonly string Text;
            public Reason(int points, string text) { Points = points; Text = text; }
        }

        /// <summary>What an exe file and its folders say about it. Worked out once per exe, reused while its size and write time stay the same.</summary>
        sealed class Facts
        {
            public long Size, Written;
            public LibraryEntry Entry;
            /// <summary>Install folder (no trailing backslash), or null when that would be too broad to claim.</summary>
            public string Root, Platform;
            public int Points;
            /// <summary>The positive points that are game evidence: everything but graphics imports (<see cref="MinEvidence"/>).</summary>
            public int Evidence;
            public readonly List<Reason> Why = new List<Reason>();
            /// <summary>Never the game itself: launcher, bootstrapper, crash reporter, installer, anti-cheat, platform client, or not a game at all.</summary>
            public bool Helper;
            /// <summary>An emulator: a game only in front, either full screen or started by a launcher or frontend.</summary>
            public bool Emulator;
            /// <summary>Built on Chromium (Electron, CEF, NW.js) and outside the game libraries: it never keeps a session alive.</summary>
            public bool Chromium;
            public bool InSteamFolder;
            public readonly List<string> AntiCheats = new List<string>();
        }

        /// <summary>A process the detector knows, keyed by PID; Created tells a reused PID apart.</summary>
        sealed class Seen
        {
            public uint Pid, Parent, Session;
            public long Created;
            public string Path, Name;
            /// <summary>In this session, still running, not under Windows and not Light Feather.</summary>
            public bool Eligible, Exited;
            public Facts Facts;
            /// <summary>
            /// Platform of the nearest launcher above it, else the name of the nearest frontend above it, and whether Steam
            /// is among its ancestors (read once).
            /// </summary>
            public string Launcher, Frontend;
            public bool SteamChild, LineageRead;
            /// <summary>A Minecraft: Java Edition client, known once its command line was read (Java processes only).</summary>
            public bool Minecraft, MinecraftRead;
            public long WatchUntil;
            public int Listed, Born;
            /// <summary>Held while it is one of the game's own processes.</summary>
            public IntPtr Handle;
        }

        sealed class Rated
        {
            public Seen Seen;
            public int Score, Evidence;
            public List<Reason> Why;
            public bool Game;
        }

        /// <summary>
        /// The user's pinned paths, read through a delegate on every check. The set is rebuilt only when the list's count
        /// or the hash of its paths changes. Cost: microseconds for a short list, no allocations unless it changed.
        /// </summary>
        sealed class Pins
        {
            readonly Func<ICollection<string>> source;
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int count = -1, hash;

            public Pins(Func<ICollection<string>> source) { this.source = source; }

            /// <summary>True when the list changed. The settings window may change it meanwhile: then the next check retries.</summary>
            public bool Refresh()
            {
                try
                {
                    var list = source != null ? source() : null;
                    int n = list != null ? list.Count : 0, h = 0;
                    var indexed = list as IList<string>;
                    if (indexed != null)
                        for (int i = 0; i < n; i++) h = h * 31 + (indexed[i] == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(indexed[i]));
                    else if (list != null)
                        foreach (var path in list) h = h * 31 + (path == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(path));
                    if (n == count && h == hash) return false;
                    var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (list != null)
                        foreach (var path in list)
                        {
                            string clean = Clean(path);
                            if (clean != null) next.Add(clean);
                        }
                    set = next;
                    count = n;
                    hash = h;
                    return true;
                }
                catch (InvalidOperationException) { return false; }   // changed while being read
                catch (ArgumentException) { return false; }           // shrank while being read
            }

            public bool Has(string path) { return path != null && set.Contains(path); }
        }

        // ------------------------------------------------------------ the watcher

        void Run()
        {
            PerMonitorDpi();
            try
            {
                do
                {
                    try { Tick(); }
                    catch (Exception ex) { Report(ex); }   // one bad pass must not end detection
                }
                while (!stopping.WaitOne(TickMs));
            }
            finally
            {
                ReleaseAll();
                lock (gate) published = null;
            }
        }

        /// <summary>
        /// One pass: list PIDs, learn the new ones, follow the session or look for a game. Cost with nothing new: one
        /// EnumProcesses, a dictionary pass and one foreground check, 0.03 ms in all for 257 processes, no allocations.
        /// A session that ended in the pass is reported last: a game that replaced it then starts first, and a boost
        /// carries on to it instead of ending and starting again. A game with the same exe starts after the end (Look).
        /// </summary>
        void Tick()
        {
            try { Pass(); }
            finally
            {
                var ended = endedLater;
                endedLater = null;
                if (ended != null) Raise(Ended, ended);
            }
        }

        void Pass()
        {
            now = clock.ElapsedMilliseconds;
            tick++;
            lock (gate)
            {
                // A new handover is scored at once, wherever the process is in the table.
                if (acceptPid != handedPid || acceptCreated != handedCreated) reviewAll = true;
                handedPid = acceptPid;
                handedCreated = acceptCreated;
            }
            if (games.Refresh() | notGames.Refresh()) PinsChanged();
            int count = Enumerate();
            if (count < 0) return;
            fresh.Clear();
            for (int i = 0; i < count; i++)
            {
                Seen s;
                if (!table.TryGetValue(ids[i], out s))
                {
                    s = Learn(ids[i]);
                    s.Born = tick;
                    table[s.Pid] = s;
                    fresh.Add(s);
                }
                s.Listed = tick;
            }
            gone.Clear();
            foreach (var pair in table)
                if (pair.Value.Listed != tick) gone.Add(pair.Key);
            foreach (uint pid in gone) Forget(pid);

            if (session != null) Follow();
            if (session == null || graceSince >= 0) Look();
            Publish();
            if (changed && session != null)
            {
                changed = false;
                Raise(Changed, Copy(session));
            }
        }

        /// <summary>Fills ids with every process ID; -1 when listing failed. Cost: tens of microseconds; the buffer only grows.</summary>
        int Enumerate()
        {
            while (true)
            {
                uint bytes;
                if (!Native.EnumProcesses(ids, (uint)ids.Length * 4, out bytes)) return -1;
                if (bytes < ids.Length * 4 || ids.Length >= 1 << 20) return (int)(bytes / 4);
                ids = new uint[ids.Length * 2];
            }
        }

        /// <summary>
        /// A process seen for the first time. Outside this session only its session is read. Inside it, two limited
        /// opens read its path and start time (ProcessScanner.Fill), its parent and whether it already exited (a
        /// zombie kept by someone's handle). Cost: about 20 µs.
        /// </summary>
        static Seen Learn(uint pid)
        {
            var s = new Seen { Pid = pid, Session = uint.MaxValue };
            uint id;
            if (pid == 0 || pid == 4 || !Native.ProcessIdToSessionId(pid, out id)) return s;
            s.Session = id;
            if (id != ProcessScanner.MySession) return s;
            var p = new Proc { Pid = pid };
            ProcessScanner.Fill(p);
            s.Path = p.Path;
            s.Created = p.Created;
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    var info = new Native.PROCESS_BASIC_INFORMATION();
                    int length;
                    if (Native.NtQueryInformationProcess(h, Native.ProcessBasicInformation, ref info, BasicSize, out length) == 0)
                        s.Parent = (uint)info.InheritedFromUniqueProcessId.ToUInt64();
                    uint code;
                    s.Exited = Api.GetExitCodeProcess(h, out code) && code != StillActive;
                }
                finally { Native.CloseHandle(h); }
            }
            s.Name = FileName(s.Path);
            s.Eligible = s.Path != null && !s.Exited && pid != ProcessScanner.Self && !UnderWindows(s.Path);
            return s;
        }

        void Forget(uint pid)
        {
            Seen s;
            if (!table.TryGetValue(pid, out s)) return;
            table.Remove(pid);
            Release(s);
            // Gone processes leave the published copy quietly: Changed is for what the controller must act on.
            if (session != null && (session.Members.Remove(pid) | session.Ancestors.Remove(pid))) dirty = true;
        }

        void PinsChanged()
        {
            reviewAll = true;
            if (session != null && notGames.Has(session.ExePath))
            {
                Say(session.Title + " is marked as not a game, so its game session ends.");
                End();
            }
        }

        // ------------------------------------------------------------ looking for a game

        /// <summary>
        /// Scores new processes (or everything after a session or a pin change), re-scores the foreground process and
        /// recent probable games, and starts a session for the best one that qualifies (detect.md 2.1).
        /// </summary>
        void Look()
        {
            Foreground();
            Seen best = null;
            int bestScore = int.MinValue;
            if (reviewAll)
            {
                reviewAll = false;
                foreach (var s in table.Values) Consider(s, ref best, ref bestScore);
            }
            else foreach (var s in fresh) Consider(s, ref best, ref bestScore);

            for (int i = watched.Count - 1; i >= 0; i--)
            {
                var s = watched[i];
                Seen current;
                if (s.WatchUntil <= now || !table.TryGetValue(s.Pid, out current) || current != s) watched.RemoveAt(i);
                else Consider(s, ref best, ref bestScore);
            }
            if (best == null) return;
            if (session != null) End();   // a different game during the grace period: the old one is over
            // The controller tells sessions apart by exe: a game with the exe of the session that just ended starts only
            // after that one's end, or that end would end the new game's boost.
            if (endedLater != null && Same(endedLater.ExePath, best.Path))
            {
                var ended = endedLater;
                endedLater = null;
                Raise(Ended, ended);
            }
            Begin(best, bestScore);
        }

        void Consider(Seen s, ref Seen best, ref int bestScore)
        {
            if (!s.Eligible || (session != null && session.Members.Contains(s.Pid))) return;
            int evidence;
            int score = Score(s, null, out evidence);
            if (Qualifies(s, score, evidence))
            {
                if (score > bestScore) { best = s; bestScore = score; }
            }
            else if (s.Born == tick && score >= ProbableScore && s.Facts != null && !s.Facts.Helper) Watch(s);
        }

        /// <summary>
        /// A game: pinned; or 60 and more; or 35 to 59 after 10 s full screen in front, with 20 points of game evidence
        /// (store, Windows' game lists, engine files, emulator, anti-cheat, the launcher that started it). Graphics imports
        /// and a full-screen window alone are not enough, borderless or exclusive: many apps have both, video players too.
        /// </summary>
        bool Qualifies(Seen s, int score, int evidence)
        {
            if (score >= PinScore) return true;
            if (score <= -PinScore || s.Facts == null || s.Facts.Helper) return false;
            if (score >= GameScore) return true;
            return score >= ProbableScore && full && frontPid == s.Pid && now - fullSince >= FullLongMs && evidence >= MinEvidence;
        }

        /// <summary>Re-scores the process once a second for the next 15 s (detect.md 3). Cost: a scan of a list of a few entries.</summary>
        void Watch(Seen s)
        {
            if (!s.Eligible) return;
            if (!watched.Contains(s)) watched.Add(s);
            s.WatchUntil = now + WatchMs;
        }

        int Score(Seen s, List<Reason> why)
        {
            int evidence;
            return Score(s, why, out evidence);
        }

        /// <summary>
        /// The score of one process: its exe's static points plus what is true now (detect.md 2.1). A pin decides alone.
        /// evidence: the game evidence among them, static and live (Steam, the launcher or frontend that started it,
        /// Minecraft), never graphics imports or full screen. An emulator stays below 60 until it is in front, either full
        /// screen or started by a launcher or frontend, except in a boost by hand and for the process one took.
        /// Cost: microseconds once the exe was studied; the foreground process adds one notification-state query (about
        /// 10 µs); a new Java process adds one command-line read (<see cref="MinecraftClient"/>).
        /// </summary>
        int Score(Seen s, List<Reason> why, out int evidence)
        {
            evidence = 0;
            if (notGames.Has(s.Path)) return Add(why, -PinScore, "you marked it as not a game");
            if (games.Has(s.Path)) return Add(why, PinScore, "you marked it as a game");
            var f = FactsOf(s);
            if (f == null) return 0;
            if (why != null) why.AddRange(f.Why);
            int live = 0;
            Lineage(s);
            int app = SteamApp();
            if (app != 0)
            {
                var entry = library.SteamApp(app);
                if (entry != null && Under(s.Path, entry.Root)) live += Add(why, 60, "Steam says it is running");
                else if (entry == null && f.InSteamFolder && s.SteamChild) live += Add(why, 40, "Steam runs a game from its folder");
            }
            if (s.Launcher != null) live += Add(why, 25, "started by ", DisplayOf(s.Launcher));
            // A frontend also starts media players and other apps: it counts only for a program with game evidence of its own.
            else if (s.Frontend != null && f.Evidence > 0) live += Add(why, 25, "started by ", s.Frontend);
            if (MinecraftClient(s)) live += Add(why, 60, "Minecraft: Java Edition");
            evidence = f.Evidence + live;
            int score = f.Points + live;
            bool inFront = frontPid != 0 && s.Pid == frontPid;
            if (inFront)
            {
                long shown = full ? now - fullSince : 0;
                if (shown >= FullLongMs) score += Add(why, 20, "full screen for 10 s");
                else if (shown >= FullShortMs) score += Add(why, 10, "full screen for 3 s");
                int state;
                if (Api.SHQueryUserNotificationState(out state) == 0)
                {
                    if (state == 3) score += Add(why, 15, "exclusive full screen");
                    else if (state == 2) score += Add(why, 5, "Windows reports a full-screen app");
                }
            }
            // An emulator is also opened to set up controllers or browse its games, minimized or windowed, and frontends
            // run it without a window to build their game lists: it plays a game only in front, either full screen or
            // started by a launcher or frontend. A boost by hand takes it as it is (byHand), and so does the watcher for
            // the very process that boost took (not another copy a frontend runs to build its list).
            bool handed = handedPid != 0 && s.Pid == handedPid && s.Created == handedCreated;
            if (f.Emulator && !byHand && !handed && score >= GameScore && !(inFront && (full || s.Launcher != null || s.Frontend != null)))
                score += Add(why, GameScore - 1 - score,
                    "emulator: a game once in front, either full screen or started by a launcher or frontend (a boost by hand counts it now)");
            return score;
        }

        /// <summary>
        /// The launcher that started it, when it lives outside the launcher's own folder (detect.md 2: launcher_parent),
        /// else the frontend that started it, and whether Steam is above it. Read once per process.
        /// </summary>
        void Lineage(Seen s)
        {
            if (s.LineageRead) return;
            s.LineageRead = true;
            var current = s;
            for (int depth = 0; depth < 8; depth++)
            {
                Seen parent;
                if (!table.TryGetValue(current.Parent, out parent) || parent == current || !Older(parent, current)
                    || parent.Path == null || parent.Session != s.Session) return;
                string platform = GameKnowledge.LauncherPlatform(parent.Name, parent.Path), frontend = FrontendOf(parent.Name);
                if (platform != null)
                {
                    if (platform == "Steam") s.SteamChild = true;
                    // A frontend keeps emulators in its own folder (ES-DE, RetroBat, LaunchBox): its children count wherever they are.
                    if (s.Launcher == null && s.Frontend == null && (frontend != null || !Under(s.Path, Parent(parent.Path))
                        || GameKnowledge.InLibrary(s.Path.ToLowerInvariant())))
                        s.Launcher = platform;
                }
                else if (frontend != null && s.Frontend == null) s.Frontend = frontend;
                if (string.Equals(parent.Name, "explorer.exe", StringComparison.OrdinalIgnoreCase)) return;
                current = parent;
            }
        }

        /// <summary>The name shown for a frontend's exe, or null when it is not one. String checks only.</summary>
        static string FrontendOf(string name)
        {
            for (int i = 0; i + 1 < Frontends.Length; i += 2)
                if (GameKnowledge.Like(name, Frontends[i])) return Frontends[i + 1];
            return null;
        }

        /// <summary>Steam's running app ID, read at most once per pass (tens of microseconds).</summary>
        int SteamApp()
        {
            if (steamTick != tick)
            {
                steamTick = tick;
                steamApp = library != null ? library.SteamRunningAppId() : 0;
            }
            return steamApp;
        }

        // ------------------------------------------------------------ Minecraft: Java Edition

        /// <summary>
        /// True for Minecraft: Java Edition's client. It runs as java.exe or javaw.exe, which says nothing by itself; its
        /// command line names the game. Read once per Java process, and only for Java processes: others cost a name check.
        /// </summary>
        static bool MinecraftClient(Seen s)
        {
            if (!s.MinecraftRead)
            {
                s.MinecraftRead = true;
                s.Minecraft = IsJava(s.Name) && IsMinecraftClient(CommandLineOf(s));
            }
            return s.Minecraft;
        }

        /// <summary>
        /// The process's command line: one limited-rights open, a start-time check (so a reused PID is never read), and
        /// one query that Windows answers from the process's own record, with no read of its memory by us. Null on any
        /// failure. It can hold the player's access token: callers only look for words in it and never keep or show it.
        /// Cost: one open and three small queries, once per Java process.
        /// </summary>
        static string CommandLineOf(Seen s)
        {
            if (s.Session != ProcessScanner.MySession || s.Created == 0) return null;
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, s.Pid);
            if (h == IntPtr.Zero) return null;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                long created, exit, kernel, user;
                if (!Native.GetProcessTimes(h, out created, out exit, out kernel, out user) || created != s.Created) return null;
                int length, header = 2 * IntPtr.Size;   // UNICODE_STRING { USHORT Length; USHORT MaximumLength; PWSTR Buffer; }
                Native.NtQueryInformationProcess(h, ProcessCommandLineInformation, IntPtr.Zero, 0, out length);
                if (length <= header || length > MaxCommandBytes) return null;
                buffer = Marshal.AllocHGlobal(length);
                if (Native.NtQueryInformationProcess(h, ProcessCommandLineInformation, buffer, length, out length) != 0) return null;
                int bytes = (ushort)Marshal.ReadInt16(buffer);
                long start = Marshal.ReadIntPtr(buffer, IntPtr.Size).ToInt64() - buffer.ToInt64();
                // The text follows the header inside our buffer; anything else is not trusted.
                if (bytes == 0 || start < header || start + bytes > length) return null;
                return Marshal.PtrToStringUni(new IntPtr(buffer.ToInt64() + start), bytes / 2);
            }
            catch (OutOfMemoryException) { return null; }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                Native.CloseHandle(h);
            }
        }

        /// <summary>
        /// A client's command line: never a server's (nogui, a server main class or launch target, a server jar), then the
        /// client's main class, a mod loader's or a launcher's entry point (<see cref="MinecraftClients"/>), a launch
        /// target naming the client (Forge since 1.13, NeoForge before 1.21.9), or the arguments only the client takes
        /// (--assetIndex or --assetsDir with --accessToken or --gameDir), for launchers that pass the game's own
        /// arguments on the command line.
        /// </summary>
        static bool IsMinecraftClient(string line)
        {
            if (string.IsNullOrEmpty(line)) return false;
            if (Word(line, "nogui") || Word(line, "--nogui") || Contains(line, MinecraftServers) || Target(line, "server") || ServerJar(line))
                return false;
            if (Contains(line, MinecraftClients) || Target(line, "client")) return true;
            return (Has(line, "--assetIndex") || Has(line, "--assetsDir")) && (Has(line, "--accessToken") || Has(line, "--gameDir"));
        }

        static bool Has(string line, string word) { return line.IndexOf(word, StringComparison.Ordinal) >= 0; }

        /// <summary>The word appears on its own, between spaces or quotes (nogui, not part of a path).</summary>
        static bool Word(string line, string word)
        {
            for (int at = line.IndexOf(word, StringComparison.Ordinal); at >= 0; at = line.IndexOf(word, at + 1, StringComparison.Ordinal))
            {
                int end = at + word.Length;
                if ((at == 0 || line[at - 1] == ' ' || line[at - 1] == '"') && (end == line.Length || line[end] == ' ' || line[end] == '"'))
                    return true;
            }
            return false;
        }

        /// <summary>The value after the given option, up to the next space or quote, or null.</summary>
        static string ValueAfter(string line, string option)
        {
            int at = line.IndexOf(option, StringComparison.Ordinal);
            if (at < 0) return null;
            at += option.Length;
            while (at < line.Length && (line[at] == ' ' || line[at] == '"')) at++;
            int end = at;
            while (end < line.Length && line[end] != ' ' && line[end] != '"') end++;
            return line.Substring(at, end - at);
        }

        /// <summary>Forge's and NeoForge's --launchTarget names the side: forgeclient, fmlclient, neoforgeserver, ...</summary>
        static bool Target(string line, string side)
        {
            string target = ValueAfter(line, "--launchTarget");
            return target != null && target.IndexOf(side, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Started from a server jar (server.jar, minecraft_server.1.21.jar, fabric-server-launch.jar).</summary>
        static bool ServerJar(string line)
        {
            string jar = ValueAfter(line, " -jar ");
            return jar != null && (FileName(jar.Replace('/', '\\')) ?? "").IndexOf("server", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ------------------------------------------------------------ what an exe says (static facts)

        Facts FactsOf(Seen s)
        {
            if (s.Facts != null || s.Path == null) return s.Facts;
            long size, written;
            Stat(s.Path, out size, out written);
            Facts f;
            if (!facts.TryGetValue(s.Path, out f) || f.Size != size || f.Written != written)
            {
                if (facts.Count >= MaxFacts) facts.Clear();
                f = Study(s.Path, s.Name ?? "");
                f.Size = size;
                f.Written = written;
                facts[s.Path] = f;
            }
            return s.Facts = f;
        }

        /// <summary>
        /// What the exe and its folders say, without running or opening the program (detect.md 2): store library or
        /// library folder, emulators, apps that are never games, helpers that are never the game itself (frontends
        /// included), Windows' game list, engine and SDK files, anti-cheat and graphics imports. Cost: string checks only
        /// for helpers and non-games; otherwise 1 to 5 ms once per exe (the first known-list lookup reads a 1.8 MB file,
        /// about 12 ms).
        /// </summary>
        Facts Study(string path, string name)
        {
            studied++;
            var f = new Facts();
            string lower = path.ToLowerInvariant();
            var entry = f.Entry = library != null ? library.Find(path) : null;
            bool java = IsJava(name), emulator = IsEmulator(name, path);
            f.Emulator = emulator;
            // A Java runtime serves every Java program on the PC: Minecraft's session claims the runtime, never the folder around it.
            f.Root = java && entry == null ? JavaHome(path) : RootOf(path, entry);
            f.InSteamFolder = lower.Contains(@"\steamapps\common\");
            f.Platform = entry != null ? entry.Platform : PathPlatform(lower);
            bool inLibrary = entry != null || GameKnowledge.InLibrary(lower);

            if (entry != null && entry.NotAGame)
            {
                // A store may file an emulator as a tool; it still runs games.
                if (!emulator)
                    Deny(f, (entry.Name ?? "this app") + (entry.Companion ? ": a companion app" : ": a tool") + " in the " + entry.Platform
                        + " library, not a game");
            }
            else if (entry != null && (entry.Id != null || entry.Platform != "Steam")) Add(f, 45, entry.Platform + " library");
            else if (inLibrary && !Contains(lower, LauncherFolders)) Add(f, 30, "in a " + (f.Platform ?? "game") + " library folder");

            if (!f.Helper)
            {
                var app = GameKnowledge.AppOf(name, lower);
                string kind = KindOf(name);
                if (emulator) Add(f, 30, "emulator");   // checked first: an emulator is never a helper
                else if (Matches(WallpaperNames, name) || Contains(lower, WallpaperFolders)) Deny(f, "wallpaper app, not a game");
                else if (app != null) Deny(f, app.Name + " (" + app.Why + "), not a game");
                else if (kind != null)
                {
                    Add(f, -40, kind + ", not a game");
                    f.Helper = true;
                }
                else if (GameKnowledge.IsAntiCheat(name, path)) Helper(f, "anti-cheat");
                else if (GameKnowledge.PlatformOf(name, lower) != null) Helper(f, "game platform's own app");
                else if (FrontendOf(name) != null) Helper(f, "frontend that starts games");
                else if (Matches(HelperNames, name) || Contains(lower, HelperFolders)) Helper(f, "launcher or helper");
                else if (IsServer(name)) Helper(f, "dedicated server");
            }
            if (f.Helper) return f;

            bool generic;
            if (library != null && library.FindWindowsGame(path) != null) Add(f, 40, "in Windows' game list");
            else if (library != null && library.InKnownGameList(name, out generic))
                Add(f, generic ? 5 : 25, generic ? "common game name in Windows' list" : "in Windows' list of known games");
            if (library != null && library.InRecentGames(path)) Add(f, 10, "in Windows' recent games");

            // A Java runtime's folder says nothing about the program it runs (JetBrains' runtime even carries Chromium).
            if (!java) Folder(f, path, name, inLibrary, emulator);
            if (f.Helper) return f;

            foreach (var ac in GameKnowledge.AntiCheatsFor(f.Root, path)) AddOnce(f.AntiCheats, ac);
            // A product that is only a driver loads with its game, so it may not run yet: its games count by path. One with
            // a client of its own (FACEIT) protects a game only while its driver runs, which AntiCheatsFor checks.
            foreach (var ac in GameKnowledge.AntiCheats)
                if (ac.Processes == null && ac.Services == null && GameKnowledge.ByPath(ac.Games, lower)) AddOnce(f.AntiCheats, ac.Name);
            if (entry != null)
                foreach (var ac in entry.AntiCheats) AddOnce(f.AntiCheats, ac);
            if (f.AntiCheats.Count > 0) Add(f, 30, "protected by " + string.Join(", ", f.AntiCheats));

            Imports(f, path);
            return f;
        }

        /// <summary>
        /// Engine, upscaler and store SDK files next to the exe, in Unity's plugin folders and in up to two parent folders
        /// inside the game's root (detect.md 2: engine_fingerprint, capped at 40). Engines of portable games are known by
        /// files right beside the exe (Godot, GameMaker, RPG Maker, Ren'Py, LOVE, MonoGame, FNA, XNA, Cocos2d-x, Source,
        /// CryEngine; SDL counts for less, as some apps ship it too). Also notes anti-cheat driver files there
        /// (HoYoKProtect.sys, randgrid.sys), tells browser-based launchers from browser-based games, and marks Unreal's
        /// bootstrap exe; an emulator is never made a helper here. Cost: folder listings of at most 400 names each plus a
        /// few existence checks, 0.2 to 2 ms; a browser-based exe in a game library adds <see cref="GameNear"/>.
        /// </summary>
        void Folder(Facts f, string path, string name, bool inLibrary, bool emulator)
        {
            string dir = Parent(path);
            if (dir == null) return;
            string stem = Path.GetFileNameWithoutExtension(name);
            var files = new Files();
            files.ListOwn(dir, stem);
            bool chromium = files.Chromium;   // its own folder only: a game's launcher may be browser-based, the game below it not
            bool unity = files.UnityPlayer ? Directory.Exists(Path.Combine(dir, stem + "_Data")) : Directory.Exists(Path.Combine(dir, stem + @"_Data\Managed"));
            if (unity)
            {
                files.List(Path.Combine(dir, stem + @"_Data\Plugins\x86_64"));
                files.List(Path.Combine(dir, stem + @"_Data\Plugins"));
            }
            bool unreal = name.EndsWith("-Shipping.exe", StringComparison.OrdinalIgnoreCase) || UnrealBinaries(dir);
            if (!unity && !unreal && !emulator && UnrealStub(dir))
            {
                Helper(f, "Unreal Engine bootstrapper");
                return;
            }
            string engine = unity || unreal ? null : files.Engine ?? PortableEngine(dir, files);
            string folder = dir;
            for (int level = 0; level < 2 && f.Root != null && Under(folder, f.Root); level++)
            {
                folder = Parent(folder);
                if (folder == null) break;
                files.List(folder);
            }
            files.D3D12Core |= File.Exists(Path.Combine(dir, @"D3D12\D3D12Core.dll"));
            foreach (var ac in files.AntiCheats) AddOnce(f.AntiCheats, ac);   // known whether or not its driver runs yet

            int room = EngineCap;
            if (unity) room -= Capped(f, 30, "Unity engine", room);
            else if (unreal) room -= Capped(f, 30, "Unreal Engine", room);
            else if (engine != null) room -= Capped(f, 20, engine, room);
            if (files.Upscaler) room -= Capped(f, 20, "upscaler files (DLSS, FSR or XeSS)", room);
            if (files.D3D12Core) room -= Capped(f, 10, "DirectX 12 Agility SDK", room);
            if (files.GameAssembly) room -= Capped(f, 10, "IL2CPP game code", room);
            if (files.Sdl) room -= Capped(f, 10, "SDL beside the exe", room);
            if (files.Sdk) Capped(f, 5, "store SDK (Steamworks, Epic or GOG)", room);
            if (chromium && !unity && !unreal && engine == null && !emulator)
            {
                if (!inLibrary)
                {
                    f.Chromium = true;
                    Add(f, -40, "Electron or browser-based app");
                }
                else if (GameNear(f.Root ?? dir, path)) Helper(f, "browser-based launcher");
            }
        }

        /// <summary>
        /// True when another exe in the game's folder, or up to two folders below it, looks like a game: Unity's player
        /// beside it, graphics imports, or a place in Windows' game lists. A browser-based exe with a game near it is that
        /// game's launcher (3dat.exe starts resources\bin\3D Aim Trainer.exe, LeagueClient.exe starts Game\League of
        /// Legends.exe); one without is a browser-based game (RPG Maker, Electron). Cost: lists the folder and at most 40
        /// below it, plus a few small reads per exe found, once per exe.
        /// </summary>
        bool GameNear(string root, string self)
        {
            var level = new List<string> { root };
            int folders = 0;
            for (int depth = 0; depth <= 2 && level.Count > 0; depth++)
            {
                var below = new List<string>();
                foreach (var folder in level)
                {
                    try
                    {
                        foreach (var exe in Directory.EnumerateFiles(folder, "*.exe"))
                            if (!Same(exe, self) && GameLike(exe)) return true;
                        if (depth < 2)
                            foreach (var sub in Directory.EnumerateDirectories(folder))
                            {
                                if (++folders > MaxFolders) break;
                                below.Add(sub);
                            }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (SecurityException) { }
                    catch (ArgumentException) { }
                }
                level = below;
            }
            return false;
        }

        /// <summary>An exe that is a game and not one of its helpers: Unity's player beside it, graphics imports, or in Windows' game lists.</summary>
        bool GameLike(string exe)
        {
            string name = FileName(exe);
            if (name == null || Matches(HelperNames, name) || GameKnowledge.IsAntiCheat(name, exe)) return false;
            if (File.Exists(Path.Combine(Parent(exe) ?? "", "UnityPlayer.dll"))) return true;
            foreach (var dll in PeFile.Read(exe).Imports)
                if (ImportPoints.ContainsKey(dll) || dll.StartsWith("xinput1_", StringComparison.OrdinalIgnoreCase)) return true;
            bool generic;
            return library != null && (library.FindWindowsGame(exe) != null || (library.InKnownGameList(name, out generic) && !generic));
        }

        /// <summary>What folder listings found, by file name.</summary>
        sealed class Files
        {
            public bool UnityPlayer, GameAssembly, Upscaler, Sdk, D3D12Core, Cef, Pak, ChromeData;
            /// <summary>Anti-cheat products whose driver file (named like their driver service, plus .sys) was seen.</summary>
            public readonly List<string> AntiCheats = new List<string>();
            /// <summary>
            /// Seen right beside the exe only: a portable engine's file, SDL, and the exe's own .ini or .py (RPG Maker's
            /// Game.ini, Ren'Py's game.py), which <see cref="PortableEngine"/> follows up.
            /// </summary>
            public string Engine;
            public bool Sdl, Ini, Py;
            string pck, ini, py;   // the exe's own file names while its folder is listed

            public bool Chromium { get { return Cef || (Pak && ChromeData); } }

            /// <summary>Lists the exe's own folder, also looking for the files portable engines leave right beside the exe.</summary>
            public void ListOwn(string folder, string stem)
            {
                pck = stem + ".pck";
                ini = stem + ".ini";
                py = stem + ".py";
                List(folder);
                pck = ini = py = null;
            }

            /// <summary>Looks at up to 400 file names in the folder; a missing or unreadable folder adds nothing.</summary>
            public void List(string folder)
            {
                try
                {
                    int n = 0;
                    foreach (var file in Directory.EnumerateFiles(folder))
                    {
                        if (++n > MaxFiles) break;
                        See(Path.GetFileName(file));
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (SecurityException) { }
                catch (ArgumentException) { }
            }

            void See(string file)
            {
                if (pck != null) Beside(file);
                if (Is(file, "UnityPlayer.dll")) UnityPlayer = true;
                else if (Is(file, "GameAssembly.dll")) GameAssembly = true;
                else if (Starts(file, "nvngx_dlss") || Starts(file, "libxess") || Starts(file, "amd_fidelityfx") || Starts(file, "ffx_fsr")
                    || Is(file, "sl.interposer.dll")) Upscaler = true;
                else if (Is(file, "steam_api64.dll") || Is(file, "steam_api.dll") || Starts(file, "EOSSDK-Win") || Is(file, "Galaxy64.dll")
                    || Is(file, "Galaxy.dll")) Sdk = true;
                else if (Is(file, "libcef.dll") || Is(file, "nw.dll")) Cef = true;
                else if (Is(file, "resources.pak")) Pak = true;
                else if (Is(file, "icudtl.dat") || Is(file, "v8_context_snapshot.bin") || Is(file, "snapshot_blob.bin")) ChromeData = true;
                else if (file.EndsWith(".sys", StringComparison.OrdinalIgnoreCase))
                {
                    string driver = file.Substring(0, file.Length - 4);
                    foreach (var ac in GameKnowledge.AntiCheats)
                        if (GameKnowledge.ByName(ac.Drivers, driver)) AddOnce(AntiCheats, ac.Name);
                }
            }

            void Beside(string file)
            {
                if (Is(file, "SDL2.dll") || Is(file, "SDL3.dll")) Sdl = true;
                else if (Is(file, ini)) Ini = true;
                else if (Is(file, py)) Py = true;
                else if (Engine == null) Engine = EngineOf(file);
            }

            /// <summary>The engine a file right beside the exe belongs to, as a reason, or null.</summary>
            string EngineOf(string file)
            {
                if (Is(file, pck)) return "Godot engine";
                if (Is(file, "data.win")) return "GameMaker engine";
                if ((Starts(file, "RGSS") && Ends(file, ".dll")) || Ends(file, ".rgssad") || Ends(file, ".rgss2a") || Ends(file, ".rgss3a"))
                    return "RPG Maker engine";
                if (Is(file, "love.dll")) return "LOVE engine";
                if (Is(file, "MonoGame.Framework.dll")) return "MonoGame engine";
                if (Is(file, "FNA.dll")) return "FNA engine";
                if (Starts(file, "Microsoft.Xna.Framework") && Ends(file, ".dll")) return "XNA Framework";
                if (Starts(file, "libcocos2d") && Ends(file, ".dll")) return "Cocos2d-x engine";
                if (Is(file, "CrySystem.dll")) return "CryEngine";
                return null;
            }

            static bool Is(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

            static bool Starts(string a, string b) { return a.StartsWith(b, StringComparison.OrdinalIgnoreCase); }

            static bool Ends(string a, string b) { return a.EndsWith(b, StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>
        /// Engines that need one look past the exe's folder listing, each only where the listing points: Ren'Py (a renpy
        /// folder beside &lt;game&gt;.exe and &lt;game&gt;.py, or two levels above lib\py3-windows-x86_64, where its
        /// running process lives), RPG Maker's RGSS library in System\ beside Game.ini, and Source's bin\engine.dll.
        /// Cost: one to three existence checks.
        /// </summary>
        static string PortableEngine(string dir, Files files)
        {
            try
            {
                if (files.Py && Directory.Exists(Path.Combine(dir, "renpy"))) return "Ren'Py engine";
                string lib = Parent(dir), leaf = FileName(dir) ?? "";
                if (lib != null && Same(FileName(lib), "lib") && leaf.IndexOf("windows", StringComparison.OrdinalIgnoreCase) >= 0
                    && Parent(lib) != null && Directory.Exists(Path.Combine(Parent(lib), "renpy"))) return "Ren'Py engine";
                string system = Path.Combine(dir, "System");
                if (files.Ini && Directory.Exists(system))
                    foreach (var dll in Directory.EnumerateFiles(system, "RGSS*.dll")) return "RPG Maker engine";
                if (File.Exists(Path.Combine(dir, @"bin\engine.dll"))) return "Source engine";
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            catch (ArgumentException) { }
            return null;
        }

        /// <summary>Unreal's layout: the exe in &lt;root&gt;\&lt;Project&gt;\Binaries\Win64 (or WinGDK), with an Engine folder in &lt;root&gt;.</summary>
        static bool UnrealBinaries(string dir)
        {
            string leaf = FileName(dir), binaries = Parent(dir);
            if (binaries == null || !(Same(leaf, "Win64") || Same(leaf, "WinGDK")) || !Same(FileName(binaries), "Binaries")) return false;
            string project = Parent(binaries), root = Parent(project);
            try { return root != null && !Same(FileName(project), "Engine") && Directory.Exists(Path.Combine(root, "Engine")); }
            catch (ArgumentException) { return false; }
        }

        /// <summary>Unreal's bootstrap exe (or Riot's VALORANT.exe): a folder holding a project folder with Binaries\Win64, whose game it starts.</summary>
        static bool UnrealStub(string dir)
        {
            try
            {
                int n = 0;
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    if (++n > MaxFolders) break;
                    if (!Same(FileName(sub), "Engine")
                        && (Directory.Exists(Path.Combine(sub, @"Binaries\Win64")) || Directory.Exists(Path.Combine(sub, @"Binaries\WinGDK")))) return true;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            catch (ArgumentException) { }
            return false;
        }

        /// <summary>
        /// Graphics and controller DLLs in the exe's import tables, read from the file on disk (detect.md 2: pe_imports,
        /// capped at 15). Cost: a few small reads.
        /// </summary>
        static void Imports(Facts f, string path)
        {
            int points = 0;
            var found = new List<string>();
            foreach (var dll in PeFile.Read(path).Imports)
            {
                int p;
                if (!ImportPoints.TryGetValue(dll, out p)) p = dll.StartsWith("xinput1_", StringComparison.OrdinalIgnoreCase) ? 10 : 0;
                if (p == 0) continue;
                points += p;
                found.Add(dll.ToLowerInvariant());
            }
            // Not game evidence: video players, browsers and many tools import these too.
            if (points > 0) Add(f, Math.Min(points, ImportCap), "imports " + string.Join(", ", found), false);
        }

        /// <summary>
        /// The game's install folder: the store's, else the exe's folder after climbing out of bin, Win64 and Unreal's
        /// Binaries folders; null when that is too broad to claim (a drive, Windows, a library, a user's folders).
        /// </summary>
        static string RootOf(string path, LibraryEntry entry)
        {
            if (entry != null && SafeRoot(entry.Root)) return entry.Root.TrimEnd('\\');
            string dir = Parent(path);
            if (dir == null) return null;
            int binaries = dir.IndexOf(@"\Binaries\", StringComparison.OrdinalIgnoreCase);
            if (binaries > 0)
            {
                // Unreal 4 and 5 keep the Engine folder beside the project; Unreal 3 keeps it inside the game's own folder.
                string project = dir.Substring(0, binaries), above = Parent(project);
                dir = above != null && SafeRoot(above) && Directory.Exists(Path.Combine(above, "Engine")) ? above : project;
            }
            else
            {
                for (int i = 0; i < 3; i++)
                {
                    string up = Parent(dir);
                    if (up == null || !BuildFolders.Contains(FileName(dir) ?? "") || !SafeRoot(up)) break;
                    dir = up;
                }
            }
            return SafeRoot(dir) ? dir.TrimEnd('\\') : null;
        }

        static bool SafeRoot(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            folder = folder.TrimEnd('\\');
            if (folder.Length <= 3 || UnderWindows(folder + "\\")) return false;
            string name = FileName(folder), lower = folder.ToLowerInvariant() + "\\";
            if (name == null || GameKnowledge.NotGameFolders.Contains(name)) return false;
            foreach (var container in GameKnowledge.AppContainers)
                if (lower.EndsWith(container, StringComparison.Ordinal)) return false;
            string parent = FileName(Parent(folder));
            if (GameKnowledge.OneDrive(name) || GameKnowledge.OneDrive(parent)) return false;
            return !Same(parent, "Users");   // a user's profile folder
        }

        static bool IsServer(string name)
        {
            foreach (var word in ServerWords)
            {
                int at = name.IndexOf(word, StringComparison.OrdinalIgnoreCase);
                if (at >= 0 && (at == 0 || !char.IsLower(name[at - 1]) || char.IsUpper(name[at]))) return true;
            }
            return false;
        }

        /// <summary>
        /// An emulator by its exe name. Dolphin.exe is also KDE's file manager: the emulator keeps its Sys folder beside
        /// the exe. Cost: string checks; one existence check for Dolphin.exe.
        /// </summary>
        static bool IsEmulator(string name, string path)
        {
            if (!Matches(EmulatorNames, name)) return false;
            if (!Same(name, "Dolphin.exe")) return true;
            try { return Directory.Exists(Path.Combine(Parent(path) ?? "", "Sys")); }
            catch (ArgumentException) { return false; }
        }

        static bool IsJava(string name) { return Same(name, "java.exe") || Same(name, "javaw.exe"); }

        /// <summary>
        /// The runtime's home for &lt;home&gt;\bin\java.exe or javaw.exe, when it is a whole Java runtime (lib\modules, or
        /// lib\rt.jar before Java 9) that is safe to claim; else null, so a java.exe dropped into a shared folder claims nothing.
        /// </summary>
        static string JavaHome(string path)
        {
            string bin = Parent(path), home = Parent(bin);
            if (home == null || !Same(FileName(bin), "bin") || !SafeRoot(home)) return null;
            try
            {
                return File.Exists(Path.Combine(home, @"lib\modules")) || File.Exists(Path.Combine(home, @"lib\rt.jar")) ? home.TrimEnd('\\') : null;
            }
            catch (ArgumentException) { return null; }
        }

        static string PathPlatform(string lower)
        {
            for (int i = 0; i + 1 < LibraryPlatforms.Length; i += 2)
                if (lower.IndexOf(LibraryPlatforms[i], StringComparison.Ordinal) >= 0) return LibraryPlatforms[i + 1];
            return null;
        }

        static string KindOf(string name)
        {
            foreach (var kind in AppKinds)
                if (Matches(kind.Value, name)) return kind.Key;
            return null;
        }

        /// <summary>Adds static points; positive ones are game evidence unless evidence is false (graphics imports).</summary>
        static void Add(Facts f, int points, string text, bool evidence = true)
        {
            f.Points += points;
            if (evidence && points > 0) f.Evidence += points;
            f.Why.Add(new Reason(points, text));
        }

        static int Capped(Facts f, int points, string text, int room)
        {
            int p = Math.Min(points, room);
            if (p > 0) Add(f, p, text);
            return Math.Max(p, 0);
        }

        static void Deny(Facts f, string text)
        {
            Add(f, -100, text);
            f.Helper = true;
        }

        static void Helper(Facts f, string what)
        {
            f.Helper = true;
            f.Why.Add(new Reason(0, what + ", not the game itself"));
        }

        static int Add(List<Reason> why, int points, string text, string detail = null)
        {
            if (why != null) why.Add(new Reason(points, detail == null ? text : text + detail));
            return points;
        }

        // ------------------------------------------------------------ the session

        void Begin(Seen main, int score)
        {
            var why = new List<Reason>();
            Score(main, why);
            session = Build(main, score, why);
            minecraftSession = MinecraftClient(main);
            foreach (uint pid in session.Members)
            {
                Seen m;
                if (table.TryGetValue(pid, out m) && Counts(m)) Hold(m);
            }
            graceSince = -1;
            graceExtended = false;
            changed = false;
            watched.Clear();
            dirty = true;
            Publish();
            Raise(Started, Copy(session));
        }

        /// <summary>
        /// The session for main, with its processes and launch chain. Cost: a pass over the process table and the anti-cheat
        /// check (a few file checks; the running drivers are read again at most every 30 s).
        /// </summary>
        GameSession Build(Seen main, int score, List<Reason> why)
        {
            var f = FactsOf(main);
            Lineage(main);
            var game = new GameSession
            {
                Title = MinecraftClient(main) ? "Minecraft" : TitleOf(main.Path, f),   // not "OpenJDK Platform binary"
                ExePath = main.Path,
                Root = f != null ? f.Root : null,
                Platform = (f != null ? f.Platform : null) ?? main.Launcher,
                AppId = AppIdOf(main, f),
                Pid = main.Pid,
                Created = main.Created,
                Score = score,
                StartedUtc = DateTime.UtcNow,
            };
            foreach (var r in why)
                if (r.Points > 0) game.Reasons.Add(r.Text);
            if (f != null) game.AntiCheats.AddRange(f.AntiCheats);
            // Asked again, not only when the exe was first studied: a driver the game loads may run by now.
            foreach (var ac in GameKnowledge.AntiCheatsFor(game.Root, main.Path)) AddOnce(game.AntiCheats, ac);
            Gather(game, main);
            return game;
        }

        /// <summary>
        /// The game's processes (main, everything under its root, their descendants) and the launch chain above them
        /// (detect.md 2.2, 7.1). Minecraft's root is its Java runtime: only Minecraft joins from there, never the runtime's
        /// tools (jshell, jconsole) or other Java programs; its children still do.
        /// </summary>
        void Gather(GameSession game, Seen main)
        {
            bool minecraft = MinecraftClient(main);
            game.Members.Add(main.Pid);
            foreach (var s in table.Values)
                if (Mine(s) && Under(s.Path, game.Root) && !(minecraft && !MinecraftClient(s))) game.Members.Add(s.Pid);
            for (bool grew = true; grew; )
            {
                grew = false;
                foreach (var s in table.Values)
                    if (!game.Members.Contains(s.Pid) && Mine(s) && ChildOf(s, game)) grew = game.Members.Add(s.Pid);
            }
            foreach (uint pid in game.Members)
            {
                Seen s;
                if (table.TryGetValue(pid, out s)) Climb(game, s);
            }
        }

        /// <summary>
        /// Adds the launch chain above a game process: launchers and bootstrappers, through command hosts, up to Explorer or
        /// another part of Windows, or an app that only opened the game (<see cref="Bystander"/>).
        /// </summary>
        void Climb(GameSession game, Seen s)
        {
            var current = s;
            for (int depth = 0; depth < 8; depth++)
            {
                Seen parent;
                if (!table.TryGetValue(current.Parent, out parent) || parent == current || !Older(parent, current) || !Mine(parent)
                    || parent.Path == null || game.Members.Contains(parent.Pid)) return;
                if (UnderWindows(parent.Path))
                {
                    if (!ProcessScanner.PassThrough.Contains(parent.Name ?? "")) return;
                }
                else if (Bystander(parent)) return;
                else if (game.Ancestors.Add(parent.Pid)) changed = dirty = true;
                current = parent;
            }
        }

        /// <summary>
        /// A browser, Office app or chat app: it can open a game (Roblox from its web page, a game sent in a chat) but the
        /// game runs without it, so it is not part of the launch chain. Editors, terminals, mod managers and unknown
        /// frontends stay in it: a game run under their debugger, shell or virtual file system ends with them. String
        /// checks only.
        /// </summary>
        static bool Bystander(Seen s)
        {
            if (Matches(AppKinds["browser"], s.Name) || Matches(AppKinds["Office app"], s.Name)) return true;
            var app = GameKnowledge.AppOf(s.Name, s.Path.ToLowerInvariant());
            return app != null && app.Kind == GameKnowledge.AppKind.Voice && GameKnowledge.LauncherPlatform(s.Name, s.Path) == null;
        }

        /// <summary>
        /// Keeps the session's process lists current and ends it 20 s after its last game process (detect.md 2.2). A new
        /// process from the game's root, the game's own exe again, a child of the game, or the game coming back through
        /// Steam continues the session; a launcher or anti-cheat bootstrapper starting within the grace period extends it
        /// once. Cost while the game runs: a set lookup per game process and an exit check per held handle, microseconds.
        /// </summary>
        void Follow()
        {
            // New processes join first: a child still finds its parent when the parent exited within the same second.
            bool inGrace = graceSince >= 0;
            for (bool grew = true; grew; )
            {
                grew = false;
                foreach (var s in fresh)
                    if (!session.Members.Contains(s.Pid) && Joins(s, inGrace))
                    {
                        AddMember(s);
                        grew = true;
                    }
            }

            gone.Clear();
            foreach (uint pid in session.Members)
            {
                Seen m;
                if (table.TryGetValue(pid, out m) && m.Handle != IntPtr.Zero && Exited(m.Handle)) gone.Add(pid);
            }
            foreach (uint pid in gone) Forget(pid);   // exited: its PID stays listed until our handle closes

            Seen main;
            if (!table.TryGetValue(session.Pid, out main) || main.Created != session.Created || !Counts(main)) Succeed(inGrace);

            if (Alive())
            {
                graceSince = -1;
                graceExtended = false;
                return;
            }
            if (!inGrace)
            {
                graceSince = now;
                graceExtended = false;
                return;
            }
            if (!graceExtended && Extends())
            {
                graceSince = now;
                graceExtended = true;
            }
            if (now - graceSince >= GraceMs) End();
        }

        /// <summary>
        /// The main process is gone (restarted, or handed over to another of its processes): the game's process with
        /// the same exe takes its place, else its newest game process, and anti-cheat found for it joins the session's.
        /// Changed tells the controller. Cost: the anti-cheat check (a few file checks) when the main process changes.
        /// </summary>
        void Succeed(bool restarted)
        {
            Seen next = null;
            foreach (uint pid in session.Members)
            {
                Seen m;
                if (!table.TryGetValue(pid, out m) || !Counts(m)) continue;
                int rank = Same(m.Path, session.ExePath) ? 1 : 0, nextRank = next == null ? -1 : Same(next.Path, session.ExePath) ? 1 : 0;
                if (rank > nextRank || (rank == nextRank && m.Created > next.Created)) next = m;
            }
            if (next == null) return;
            session.Pid = next.Pid;
            session.Created = next.Created;
            // Another exe may have anti-cheat of its own (a pre-launcher's client in bin64 with BattlEye beside it): the
            // controller raises the new main process, so it must know before it opens it.
            var nf = FactsOf(next);
            if (nf != null)
                foreach (var ac in nf.AntiCheats) AddOnce(session.AntiCheats, ac);
            foreach (var ac in GameKnowledge.AntiCheatsFor(session.Root, next.Path)) AddOnce(session.AntiCheats, ac);
            dirty = changed = true;
            if (restarted) Say(session.Title + " restarted; Smart Boost treats it as the same game.");
        }

        /// <summary>
        /// A new process joins the game: from its root, the game's own exe (a restart, also without a root), a child of its
        /// processes, or (after it closed) Steam starting the same app again. In Minecraft's session a process from its
        /// runtime joins only as Minecraft again (a Java process's command line is read once).
        /// </summary>
        bool Joins(Seen s, bool inGrace)
        {
            if (!Mine(s)) return false;
            if (ChildOf(s, session)) return true;
            if ((Under(s.Path, session.Root) || Same(s.Path, session.ExePath)) && !(minecraftSession && !MinecraftClient(s))) return true;
            int app;
            if (!inGrace || !s.Eligible || session.Platform != "Steam" || (library != null && Under(s.Path, library.SteamPath))
                || !int.TryParse(session.AppId, NumberStyles.None, CultureInfo.InvariantCulture, out app) || app != SteamApp()) return false;
            Lineage(s);
            return s.SteamChild;
        }

        bool Extends()
        {
            foreach (var s in fresh)
                if (session.Members.Contains(s.Pid) || (session.AntiCheats.Count > 0 && s.Eligible && GameKnowledge.IsAntiCheat(s.Name, s.Path))) return true;
            return false;
        }

        void AddMember(Seen s)
        {
            session.Members.Add(s.Pid);
            session.Ancestors.Remove(s.Pid);
            Climb(session, s);
            if (Counts(s)) Hold(s);
            dirty = changed = true;
        }

        bool Alive()
        {
            foreach (uint pid in session.Members)
            {
                Seen m;
                if (table.TryGetValue(pid, out m) && Counts(m)) return true;
            }
            return false;
        }

        /// <summary>The game's own processes keep its session alive; launchers, helpers, browser parts and Windows do not.</summary>
        bool Counts(Seen s)
        {
            if (!s.Eligible) return false;
            if (Same(s.Path, session.ExePath) || games.Has(s.Path)) return true;
            if (notGames.Has(s.Path)) return false;
            var f = FactsOf(s);
            return f != null && !f.Helper && !f.Chromium;
        }

        void End()
        {
            var old = session;
            session = null;
            minecraftSession = false;
            ReleaseAll();
            graceSince = -1;
            graceExtended = false;
            changed = false;
            reviewAll = true;   // another game may be running already
            dirty = true;
            Publish();
            // Raised after the pass (Tick), or before a game with its exe starts (Look). No longer live: the controller may keep it.
            if (endedLater != null) Raise(Ended, endedLater);
            endedLater = old;
        }

        /// <summary>Opens a game process for limited queries and waiting only, so its exit is seen and its PID cannot be reused meanwhile.</summary>
        void Hold(Seen s)
        {
            if (s.Handle != IntPtr.Zero || held >= MaxHeld) return;
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.SYNCHRONIZE, false, s.Pid);
            if (h == IntPtr.Zero) return;
            long created, exit, kernel, user;
            if (!Native.GetProcessTimes(h, out created, out exit, out kernel, out user) || created != s.Created)
            {
                Native.CloseHandle(h);
                return;
            }
            s.Handle = h;
            held++;
        }

        /// <summary>
        /// True once a held process has ended. The wait needs SYNCHRONIZE, which an anti-cheat may strip from the handle it
        /// grants; the wait then fails, and the exit code answers with the limited query right alone. Our own handle keeps
        /// an ended process listed, so this check is what lets a session end. Cost: one call, two when the wait fails.
        /// </summary>
        static bool Exited(IntPtr h)
        {
            uint wait = Native.WaitForSingleObject(h, 0), code;
            if (wait == 0) return true;
            return wait != WaitTimeout && Api.GetExitCodeProcess(h, out code) && code != StillActive;
        }

        void Release(Seen s)
        {
            if (s.Handle == IntPtr.Zero) return;
            Native.CloseHandle(s.Handle);
            s.Handle = IntPtr.Zero;
            held--;
        }

        void ReleaseAll()
        {
            foreach (var s in table.Values) Release(s);
            held = 0;
        }

        void Publish()
        {
            if (!dirty) return;
            dirty = false;
            var copy = session == null ? null : Copy(session);
            lock (gate) published = copy;
        }

        void Raise(Action<GameSession> handler, GameSession game)
        {
            if (handler == null) return;
            try { handler(game); }
            catch (Exception ex) { Report(ex); }   // a handler's failure must not stop detection
        }

        void Report(Exception ex)
        {
            string message = Format.Error(ex);
            if (reported.Count < 50 && reported.Add(message)) Say("Game detection hit a problem: " + message);
        }

        void Say(string line)
        {
            if (log == null) return;
            try { log(line); }
            catch (InvalidOperationException) { }   // the log's window is closing
        }

        static GameSession Copy(GameSession s)
        {
            var c = new GameSession
            {
                Title = s.Title, ExePath = s.ExePath, Root = s.Root, Platform = s.Platform, AppId = s.AppId,
                Pid = s.Pid, Created = s.Created, Score = s.Score, StartedUtc = s.StartedUtc,
            };
            c.Reasons.AddRange(s.Reasons);
            c.AntiCheats.AddRange(s.AntiCheats);
            c.Members.UnionWith(s.Members);
            c.Ancestors.UnionWith(s.Ancestors);
            return c;
        }

        /// <summary>What the user sees: the store's name, else the exe's description, else its name without Unreal's suffix.</summary>
        static string TitleOf(string path, Facts f)
        {
            if (f != null && f.Entry != null && !f.Entry.NotAGame && !string.IsNullOrWhiteSpace(f.Entry.Name)) return f.Entry.Name.Trim();
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                foreach (var text in new[] { info.FileDescription, info.ProductName })
                {
                    string t = text == null ? "" : text.Trim();
                    if (t.Length > 0 && t.Length <= 60 && !GenericTitles.Contains(t)) return t;
                }
            }
            catch (IOException) { }
            catch (ArgumentException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            string stem = Path.GetFileNameWithoutExtension(path) ?? "";
            foreach (var suffix in new[] { "-Win64-Shipping", "-WinGDK-Shipping", "-Shipping" })
                if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return stem.Substring(0, stem.Length - suffix.Length);
            return stem;
        }

        string AppIdOf(Seen main, Facts f)
        {
            if (f != null && f.Entry != null && f.Entry.Id != null) return f.Entry.Id;
            int app = SteamApp();
            if (app == 0) return null;
            var entry = library.SteamApp(app);
            bool runs = entry != null ? Under(main.Path, entry.Root) : f != null && f.InSteamFolder && main.SteamChild;
            return runs ? app.ToString(CultureInfo.InvariantCulture) : null;
        }

        // ------------------------------------------------------------ the foreground window

        /// <summary>Follows the foreground window and whether it covers its monitor. Cost: about 20 µs, no allocations unless the window changed.</summary>
        void Foreground()
        {
            IntPtr window = Native.GetForegroundWindow();
            Seen s;
            if (window != front)
            {
                front = window;
                frontPid = 0;
                full = false;
                if (window != IntPtr.Zero) Native.GetWindowThreadProcessId(window, out frontPid);
                frontIgnored = window == IntPtr.Zero || Desktop(window);
                if (frontPid != 0 && table.TryGetValue(frontPid, out s)) Watch(Confirm(s));
            }
            bool isFull = !frontIgnored && FullScreen(front);
            if (isFull && !full)
            {
                full = true;
                fullSince = now;
                if (table.TryGetValue(frontPid, out s)) Watch(s);
            }
            else if (!isFull) full = false;
        }

        /// <summary>
        /// The process behind this PID now: the same record, or a new one when the PID was reused between two process
        /// lists (a window in front always belongs to this session). Cost: one limited open.
        /// </summary>
        Seen Confirm(Seen s)
        {
            if (s.Handle != IntPtr.Zero) return s;   // held: its PID cannot have been reused
            if (s.Session == ProcessScanner.MySession)
            {
                long created = 0;
                IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, s.Pid);
                if (h != IntPtr.Zero)
                {
                    long exit, kernel, user;
                    if (!Native.GetProcessTimes(h, out created, out exit, out kernel, out user)) created = 0;
                    Native.CloseHandle(h);
                }
                if (created == 0 || created == s.Created) return s;
            }
            Forget(s.Pid);
            var renewed = Learn(s.Pid);
            renewed.Born = renewed.Listed = tick;
            table[renewed.Pid] = renewed;
            fresh.Add(renewed);
            return renewed;
        }

        /// <summary>The desktop and the taskbar cover a monitor but are never a game. Cost: one class-name read.</summary>
        bool Desktop(IntPtr window)
        {
            if (window == Native.GetShellWindow()) return true;
            className.Length = 0;
            if (Api.GetClassName(window, className, className.Capacity) <= 0) return false;
            string name = className.ToString();
            foreach (var shell in ShellClasses)
                if (name == shell) return true;
            return false;
        }

        /// <summary>
        /// True when a window without a title bar covers its whole monitor (borderless or exclusive full screen). A window
        /// with a title bar is not, however big: with the taskbar set to hide itself, an app's large window covers the
        /// monitor too (Windows does not call it full screen either). Cost: about 20 µs, no allocations.
        /// </summary>
        static bool FullScreen(IntPtr window)
        {
            if (window == IntPtr.Zero || !Native.IsWindowVisible(window) || Api.IsIconic(window)) return false;
            if ((Native.GetWindowLong(window, -16) & 0x00C00000) == 0x00C00000) return false;   // GWL_STYLE has WS_CAPTION
            int cloaked;
            if (Native.DwmGetWindowAttribute(window, 14, out cloaked, 4) == 0 && cloaked != 0) return false;   // DWMWA_CLOAKED
            Native.RECT rect;
            var monitor = new Api.MONITORINFO { cbSize = 40 };
            IntPtr handle = Api.MonitorFromWindow(window, 2);   // MONITOR_DEFAULTTONEAREST
            if (!Native.GetWindowRect(window, out rect) || handle == IntPtr.Zero || !Api.GetMonitorInfo(handle, ref monitor)) return false;
            return rect.Left <= monitor.rcMonitor.Left && rect.Top <= monitor.rcMonitor.Top
                && rect.Right >= monitor.rcMonitor.Right && rect.Bottom >= monitor.rcMonitor.Bottom;
        }

        /// <summary>Makes this thread per-monitor DPI aware, so window and monitor sizes compare in real pixels. Returns the old setting, or zero.</summary>
        static IntPtr PerMonitorDpi()
        {
            try { return Api.SetThreadDpiAwarenessContext(new IntPtr(-4)); }   // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
            catch (EntryPointNotFoundException) { return IntPtr.Zero; }        // before Windows 10 1607
        }

        static void RestoreDpi(IntPtr old)
        {
            if (old == IntPtr.Zero) return;
            try { Api.SetThreadDpiAwarenessContext(old); }
            catch (EntryPointNotFoundException) { }
        }

        // ------------------------------------------------------------ one-shot scans

        /// <summary>Every process now, scored with reasons, best first.</summary>
        List<Rated> RateAll()
        {
            now = clock.ElapsedMilliseconds;
            tick++;
            games.Refresh();
            notGames.Refresh();
            int count = Enumerate();
            for (int i = 0; i < count; i++)
            {
                Seen s;
                if (!table.TryGetValue(ids[i], out s))
                {
                    s = Learn(ids[i]);
                    s.Born = tick;
                    table[s.Pid] = s;
                }
                s.Listed = tick;
            }
            Foreground();
            if (full) fullSince = now - FullLongMs;   // a single look cannot wait: full screen now counts as long enough
            var list = new List<Rated>();
            foreach (var s in table.Values)
            {
                if (!s.Eligible) continue;
                var why = new List<Reason>();
                int evidence;
                int score = Score(s, why, out evidence);
                list.Add(new Rated { Seen = s, Score = score, Evidence = evidence, Why = why, Game = Qualifies(s, score, evidence) });
            }
            list.Sort((a, b) => b.Score.CompareTo(a.Score));
            reviewAll = false;
            return list;
        }

        GameSession FindNow(List<Candidate> report)
        {
            IntPtr dpi = PerMonitorDpi();
            try
            {
                byHand = true;
                var rated = RateAll();
                if (report != null)
                    foreach (var r in rated)
                        if (r.Score >= ReportScore) report.Add(new Candidate { Pid = r.Seen.Pid, Path = r.Seen.Path, Score = r.Score, Reasons = Texts(r.Why) });
                var best = rated.Find(r => r.Game);
                return best == null ? null : Build(best.Seen, best.Score, best.Why);
            }
            finally { RestoreDpi(dpi); }
        }

        void Write(StringBuilder text)
        {
            var timer = Stopwatch.StartNew();
            var rated = RateAll();
            double firstMs = timer.Elapsed.TotalMilliseconds;
            var best = rated.Find(r => r.Game);
            int mine = 0;
            foreach (var s in table.Values)
                if (s.Session == ProcessScanner.MySession) mine++;

            text.AppendLine("Light Feather game detection (--detect). Read-only: nothing was changed or closed.");
            text.AppendLine("Running as administrator: " + (Program.Elevated ? "yes." : "no, so apps running as administrator are not visible."));
            text.AppendLine();
            text.AppendLine("INSTALLED");
            WriteLibrary(text);
            text.AppendLine();

            text.AppendLine("NOW");
            int app = SteamApp();
            var steamEntry = app != 0 ? library.SteamApp(app) : null;
            text.AppendLine("  Steam's running game: " + (app == 0 ? "none" : "app " + app.ToString(CultureInfo.InvariantCulture)
                + (steamEntry != null && steamEntry.Name != null ? " (" + steamEntry.Name + ")" : "")) + ".");
            Seen fg;
            table.TryGetValue(frontPid, out fg);
            int state;
            string notify = Api.SHQueryUserNotificationState(out state) == 0 ? state.ToString(CultureInfo.InvariantCulture) : "unknown";
            text.AppendLine("  In front: " + (fg != null && fg.Name != null ? fg.Name : frontPid == 0 ? "nothing" : "PID " + frontPid)
                + (full ? ", full screen" : ", not full screen") + ". Windows notification state: " + notify
                + " (2 busy, 3 exclusive full screen, 5 normal).");
            text.AppendLine();

            if (best == null) text.AppendLine("GAME: none running.");
            else
            {
                var game = Build(best.Seen, best.Score, best.Why);
                text.AppendLine("GAME: " + game.Title + " (score " + game.Score + ")");
                WriteSession(text, game, "  ");
            }
            text.AppendLine();

            text.AppendLine("CANDIDATES (score " + ReportScore + " or more, best first)");
            int shown = 0;
            foreach (var r in rated)
            {
                if (r.Score < ReportScore) break;
                shown++;
                var f = r.Seen.Facts;
                // From 35 to 59 a game also needs game evidence; full screen alone is not enough, exclusive or not.
                bool probable = r.Score >= ProbableScore && r.Score < GameScore, gated = probable && r.Evidence < MinEvidence;
                string verdict = r == best ? "the game"
                    : r.Game ? "also qualifies (one game at a time)"
                    : r.Score <= -PinScore ? "marked as not a game"
                    : f != null && f.Helper ? "never the game itself"
                    : r.Score < ProbableScore || gated ? "not enough evidence"
                    : "probable: a game after 10 s full screen in front";
                if (r.Score < PinScore && r.Score > -PinScore && f != null && !f.Helper)
                    verdict += " (game evidence " + r.Evidence.ToString(CultureInfo.InvariantCulture)
                        + (probable ? " of the " + MinEvidence + " needed" : "") + ")";
                text.AppendLine("  " + r.Score.ToString(CultureInfo.InvariantCulture).PadLeft(5) + "  " + r.Seen.Name + " (PID " + r.Seen.Pid + "): "
                    + verdict);
                text.AppendLine("         " + string.Join("; ", Texts(r.Why)));
                text.AppendLine("         Path: " + r.Seen.Path);
                if (f == null || f.Helper || r == best) continue;
                WriteSession(text, Build(r.Seen, r.Score, r.Why), "         ");
            }
            if (shown == 0) text.AppendLine("  none");
            text.AppendLine();

            // What the watcher costs here: the first pass above, then steady checks with nothing new (after one that compiles the code).
            watched.Clear();
            Tick();
            var samples = new double[20];
            for (int i = 0; i < samples.Length; i++)
            {
                var one = Stopwatch.StartNew();
                Tick();
                samples[i] = one.Elapsed.TotalMilliseconds;
            }
            ReleaseAll();
            Array.Sort(samples);
            text.AppendLine("COSTS (measured just now)");
            text.AppendLine("  First look: " + table.Count + " processes (" + mine + " in this session), " + studied + " programs studied, "
                + firstMs.ToString("0", CultureInfo.InvariantCulture) + " ms.");
            text.AppendLine("  Watcher check with nothing new: " + samples[samples.Length / 2].ToString("0.000", CultureInfo.InvariantCulture)
                + " ms median, " + samples[samples.Length - 1].ToString("0.000", CultureInfo.InvariantCulture) + " ms slowest of " + samples.Length + ".");
        }

        void WriteSession(StringBuilder text, GameSession game, string indent)
        {
            if (game.Root != null) text.AppendLine(indent + "Root: " + game.Root);
            if (game.Platform != null) text.AppendLine(indent + "Platform: " + game.Platform + (game.AppId != null ? ", app " + game.AppId : ""));
            text.AppendLine(indent + "Processes: " + Names(game.Members) + ". Started by: "
                + (game.Ancestors.Count > 0 ? Names(game.Ancestors) : "nothing seen") + ".");
            text.AppendLine(indent + "Anti-cheat: " + (game.AntiCheats.Count > 0 ? string.Join(", ", game.AntiCheats) : "none found") + ".");
        }

        void WriteLibrary(StringBuilder text)
        {
            if (library == null)
            {
                text.AppendLine("  No library was read.");
                return;
            }
            var counts = new SortedDictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            var others = new List<string>();
            int total = 0;
            foreach (var e in library.Entries)
            {
                int[] c;
                string platform = e.Platform ?? "other";
                if (!counts.TryGetValue(platform, out c)) counts[platform] = c = new int[2];
                if (e.NotAGame) { c[1]++; others.Add(e.Name ?? FileName(e.Root)); }
                else { c[0]++; total++; }
            }
            foreach (var pair in counts)
                text.AppendLine("  " + pair.Key + ": " + pair.Value[0] + (pair.Value[0] == 1 ? " game" : " games")
                    + (pair.Value[1] > 0 ? ", " + pair.Value[1] + " not games" : "") + ".");
            text.AppendLine("  Installed games: " + total + "." + (others.Count > 0 ? " Not games: " + string.Join(", ", others) + "." : ""));
        }

        string Names(HashSet<uint> pids)
        {
            var names = new List<string>();
            foreach (uint pid in pids)
            {
                if (names.Count == 8)
                {
                    names.Add("and " + (pids.Count - 8) + " more");
                    break;
                }
                Seen s;
                names.Add((table.TryGetValue(pid, out s) && s.Name != null ? s.Name : "?") + " " + pid);
            }
            return names.Count > 0 ? string.Join(", ", names) : "none";
        }

        static List<string> Texts(List<Reason> why)
        {
            var list = new List<string>();
            foreach (var r in why)
                list.Add(r.Points == 0 ? r.Text : (r.Points > 0 ? "+" : "") + r.Points.ToString(CultureInfo.InvariantCulture) + " " + r.Text);
            return list;
        }

        // ------------------------------------------------------------ small helpers

        bool Mine(Seen s)
        {
            return s.Session == ProcessScanner.MySession && !s.Exited && s.Pid != ProcessScanner.Self && s.Path != null;
        }

        bool ChildOf(Seen s, GameSession game)
        {
            Seen parent;
            return table.TryGetValue(s.Parent, out parent) && parent != s && game.Members.Contains(parent.Pid) && Older(parent, s);
        }

        /// <summary>The parent started first: a "parent" that started later is an unrelated process reusing the PID.</summary>
        static bool Older(Seen parent, Seen child)
        {
            return parent.Created != 0 && child.Created != 0 && parent.Created <= child.Created;
        }

        /// <summary>True when path is inside the folder root (with or without a trailing backslash). No allocations.</summary>
        static bool Under(string path, string root)
        {
            if (path == null || string.IsNullOrEmpty(root)) return false;
            int n = root[root.Length - 1] == '\\' ? root.Length - 1 : root.Length;
            return path.Length > n + 1 && path[n] == '\\' && string.Compare(path, 0, root, 0, n, StringComparison.OrdinalIgnoreCase) == 0;
        }

        static bool UnderWindows(string path)
        {
            return path.StartsWith(ProcessScanner.WinDir, StringComparison.OrdinalIgnoreCase);
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        static bool Matches(string[] patterns, string name)
        {
            foreach (var pattern in patterns)
                if (GameKnowledge.Like(name, pattern)) return true;
            return false;
        }

        static bool Contains(string lower, string[] fragments)
        {
            foreach (var fragment in fragments)
                if (lower.IndexOf(fragment, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        static void AddOnce(List<string> list, string item)
        {
            if (!string.IsNullOrEmpty(item) && !list.Contains(item)) list.Add(item);
        }

        static string DisplayOf(string platform)
        {
            var p = GameKnowledge.FindPlatform(platform);
            return p != null ? p.Display : platform;
        }

        static string Clean(string path)
        {
            if (path == null) return null;
            path = path.Trim().Trim('"').Replace('/', '\\');
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
            return path.Length > 0 ? path : null;
        }

        static string FileName(string path)
        {
            if (path == null) return null;
            try { return Path.GetFileName(path); }
            catch (ArgumentException) { return null; }
        }

        static string Parent(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try { return Path.GetDirectoryName(path); }
            catch (ArgumentException) { return null; }
            catch (PathTooLongException) { return null; }
        }

        static void Stat(string path, out long size, out long written)
        {
            size = written = -1;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return;
                size = info.Length;
                written = info.LastWriteTimeUtc.Ticks;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (SecurityException) { }
        }

        /// <summary>Declarations Native.cs does not have.</summary>
        static class Api
        {
            [StructLayout(LayoutKind.Sequential)]
            public struct MONITORINFO
            {
                public int cbSize;
                public Native.RECT rcMonitor, rcWork;
                public uint dwFlags;
            }

            [DllImport("user32.dll")]
            public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

            [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
            public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

            [DllImport("user32.dll")]
            public static extern bool IsIconic(IntPtr hwnd);

            [DllImport("user32.dll")]
            public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

            [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
            public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

            [DllImport("shell32.dll")]
            public static extern int SHQueryUserNotificationState(out int state);

            [DllImport("kernel32.dll")]
            public static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
        }
    }
}
