using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LightFeather
{
    internal enum Treatment
    {
        /// <summary>Left exactly as it is.</summary>
        Keep,
        /// <summary>Closed for the session; apps are reopened afterwards.</summary>
        Close,
        /// <summary>Kept running but held back (see <see cref="LimitLevel"/>).</summary>
        Limit,
        /// <summary>Paused with the app's own command (Wallpaper Engine) and resumed afterwards.</summary>
        Pause,
    }

    internal sealed class Decision
    {
        public Proc Proc;
        public Treatment Treatment;
        public LimitLevel Level;
        /// <summary>Why, in a few words, for the Activity tab and the dry run.</summary>
        public string Reason;
        /// <summary>The game's main process.</summary>
        public bool Game;
    }

    /// <summary>What Smart Boost will do with every process in the user's session.</summary>
    internal sealed class BoostPlan
    {
        public GameSession Game;
        public Needs Needs;
        public InUseReport InUse;
        public List<Decision> Decisions = new List<Decision>();

        public List<Decision> Of(Treatment treatment) { return Decisions.Where(d => d.Treatment == treatment).ToList(); }

        public Decision For(uint pid) { return Decisions.FirstOrDefault(d => d.Proc.Pid == pid); }
    }

    /// <summary>
    /// Decides what happens to each process. Reads only; nothing is changed here. In order:
    /// 1. Windows, services and other sessions are never in the plan.
    /// 2. The game, its launch chain and everything it needs (platform, anti-cheat, overlays, voice
    ///    chat, apps playing audio or using the microphone, camera or VPN) are kept as they are.
    /// 3. Software that must never be closed or slowed (assistive technology, input methods, password
    ///    managers, remote access, backup) and processes Windows protects or that run as administrator
    ///    are kept as they are.
    /// 4. Apps the user chose to keep are only given low memory priority.
    /// 5. Other game stores the game does not need are held back.
    /// 6. Everything else is closed, or held back when closing is off, when it is a terminal or a
    ///    command-line job, or when the PC is used remotely.
    /// </summary>
    internal static class Planner
    {
        /// <summary>
        /// Device software that keeps the CPU busy in the background although the device works without it
        /// (Killer.exe used 3.8% of a core around the clock in the research measurements).
        /// </summary>
        static readonly HashSet<string> BusyVendorAgents = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "killer.exe" };

        /// <summary>Terminal windows and the shells inside them: closing one would end whatever runs in it.</summary>
        static readonly HashSet<string> Terminals = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "windowsterminal.exe", "openconsole.exe", "conhost.exe", "cmd.exe", "powershell.exe", "pwsh.exe",
            "bash.exe", "wsl.exe", "wslhost.exe", "mintty.exe", "alacritty.exe", "wezterm-gui.exe", "wezterm.exe",
            "conemu64.exe", "conemu.exe", "conemuc64.exe", "kitty.exe", "putty.exe", "mobaxterm.exe", "tabby.exe",
            "hyper.exe", "warp.exe", "fluent terminal.exe",
        };

        /// <summary>
        /// Hosts that run the user's own scripts and programs without a console (a .pyw script, a Java server started
        /// with "nogui", a .vbs job). Ending one could lose its work, as with a command-line job.
        /// </summary>
        static readonly HashSet<string> ScriptHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "pythonw.exe", "pyw.exe", "javaw.exe", "wscript.exe",
        };

        /// <summary>Live wallpapers that draw all the time; Wallpaper Engine has its own pause command.</summary>
        static readonly HashSet<string> WallpaperEngine = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "wallpaper64.exe", "wallpaper32.exe",
        };

        /// <summary>Wallpaper Engine's renderers and service: they stop with the wallpaper, so they are left to it.</summary>
        static readonly HashSet<string> WallpaperEngineParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "webwallpaper64.exe", "webwallpaper32.exe", "edgewallpaper64.exe", "edgewallpaper32.exe",
            "wallpaperservice64.exe", "wallpaperservice32.exe", "wallpaperui.exe", "ui32.exe",
        };

        static readonly HashSet<string> OtherLiveWallpapers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "lively.exe", "livelywpf.exe", "livelycefsharp.exe", "wallpaperalive.exe", "wallpaperalivemenu.exe",
            "rainwallpaper.exe", "deskscapes.exe",
        };

        public static bool IsWallpaperEngine(Proc p) { return WallpaperEngine.Contains(p.Name) && p.Path != null; }

        static readonly Dictionary<string, bool> consoleCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// A command-line program (console subsystem in its exe header). One that runs on after its terminal
        /// closed (a script, a render, a server) has no terminal parent left, but it is still the user's job.
        /// Cost: one 1 KB read per program, then cached.
        /// </summary>
        static bool IsConsoleProgram(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            lock (consoleCache)
            {
                bool known;
                if (consoleCache.TryGetValue(path, out known)) return known;
            }
            bool console = false;
            try
            {
                var header = new byte[1024];
                int read;
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    read = file.Read(header, 0, header.Length);
                if (read >= 0x40 && header[0] == 'M' && header[1] == 'Z')
                {
                    int pe = BitConverter.ToInt32(header, 0x3C);
                    // PE signature (4) + file header (20) + Subsystem at offset 68 of the optional header, PE32 and PE32+ alike.
                    if (pe > 0 && pe + 24 + 70 <= read && header[pe] == 'P' && header[pe + 1] == 'E' && header[pe + 2] == 0 && header[pe + 3] == 0)
                        console = BitConverter.ToUInt16(header, pe + 24 + 68) == 3;   // IMAGE_SUBSYSTEM_WINDOWS_CUI
                }
            }
            catch { }
            lock (consoleCache) consoleCache[path] = console;
            return console;
        }

        public static BoostPlan Make(List<Proc> procs, Profile cfg, GameSession game, Needs needs, InUseReport inUse)
        {
            var plan = new BoostPlan { Game = game, Needs = needs ?? new Needs(), InUse = inUse ?? new InUseReport() };
            var byPid = new Dictionary<uint, Proc>();
            foreach (var p in procs) byPid[p.Pid] = p;

            bool remote = SafetyNet.RemoteSession();
            bool enginePaused = procs.Any(p => p.Verdict != Verdict.Protected && IsWallpaperEngine(p));
            // Processes with a port open to the network. Unlike the game's connections, these also show a server the
            // game joins only after the boost has started.
            var ports = LocalSockets.UdpOwners();
            ports.UnionWith(LocalSockets.TcpListeners());
            var decided = new Dictionary<uint, Decision>();
            var helpers = new List<Proc>();

            // Why each process must be kept, first for all of them, so what a kept app started can stay with it.
            var reasons = new Dictionary<uint, string>();
            foreach (var p in procs)
            {
                if (p.Verdict == Verdict.Protected) continue;
                var keep = KeepReason(p, plan, game, enginePaused);
                if (keep != null) reasons[p.Pid] = keep;
            }

            foreach (var p in procs)
            {
                if (p.Verdict == Verdict.Protected) continue;
                string keep;
                Proc starter;
                Decision d;
                if (reasons.TryGetValue(p.Pid, out keep)) d = Keep(p, keep);
                else if (p.Verdict == Verdict.KeepParent) { helpers.Add(p); continue; }
                // A web view, renderer or tool of an app kept for the game or in use: closing it would break that app.
                else if (p.Verdict == Verdict.Close && !p.ExplicitClose && (starter = KeptStarter(p, byPid, reasons)) != null)
                    d = Keep(p, "helper of " + starter.Name);
                else d = Choose(p, cfg, game, remote, byPid, ports);
                if (game != null && p.Pid == game.Pid) d.Game = true;
                decided[p.Pid] = d;
                plan.Decisions.Add(d);
            }

            // Helpers of a kept app (renderers, web views, crash handlers) share their app's treatment.
            foreach (var p in helpers)
            {
                var owner = DecidedAncestor(p, byPid, decided);
                Decision d;
                if (owner == null) d = Keep(p, "helper of " + (p.KeptBy ?? "a kept app"));
                else if (owner.Treatment == Treatment.Limit)
                    d = new Decision { Proc = p, Treatment = Treatment.Limit, Level = owner.Level, Reason = "helper of " + owner.Proc.Name };
                else d = Keep(p, "helper of " + owner.Proc.Name);
                decided[p.Pid] = d;
                plan.Decisions.Add(d);
            }
            return plan;
        }

        /// <summary>Why a process must be left exactly as it is, or null.</summary>
        static string KeepReason(Proc p, BoostPlan plan, GameSession game, bool enginePaused)
        {
            string why;
            if (game != null)
            {
                if (p.Pid == game.Pid) return "the game";
                if (game.Members.Contains(p.Pid)) return "part of the game";
                if (game.Ancestors.Contains(p.Pid)) return "starts the game";
            }
            if (plan.Needs.Pids.TryGetValue(p.Pid, out why) && plan.Needs.Has(p.Pid, p.Created)) return why;
            if (plan.Needs.Has(p)) return "needed by the game";
            if (GameKnowledge.IsAntiCheat(p.Name, p.Path)) return "anti-cheat";
            if (plan.InUse.Pids.TryGetValue(p.Pid, out why) && plan.InUse.Same(p)) return why;
            why = SafetyNet.Essential(p);
            if (why != null) return why;
            if (SafetyNet.HandsOff(p.Pid, out why)) return why;
            if (enginePaused && WallpaperEngineParts.Contains(p.Name)) return "stops with Wallpaper Engine";
            return null;
        }

        /// <param name="ports">Processes with a UDP port open or a TCP port that takes connections from other PCs
        /// (<see cref="LocalSockets.UdpOwners"/>, <see cref="LocalSockets.TcpListeners"/>).</param>
        static Decision Choose(Proc p, Profile cfg, GameSession game, bool remote, Dictionary<uint, Proc> byPid, HashSet<uint> ports)
        {
            if (IsWallpaperEngine(p))
                return new Decision { Proc = p, Treatment = Treatment.Pause, Reason = "live wallpaper, paused with its own command" };

            switch (p.Verdict)
            {
                case Verdict.KeepUser:
                case Verdict.KeepFolder:
                    return Limit(p, LimitLevel.Light, "you keep it running");

                case Verdict.KeepGaming:
                    if (OtherLiveWallpapers.Contains(p.Name)) return Close(p, cfg, remote, "live wallpaper, draws all the time");
                    string platform = GameKnowledge.LauncherPlatform(p.Name, p.Path);
                    if (game != null && platform != null && !SamePlatform(platform, game.Platform))
                        return Limit(p, LimitLevel.Normal, "another game store; this game does not use it");
                    if (BusyVendorAgents.Contains(p.Name))
                        return Limit(p, LimitLevel.Normal, "device control panel that stays busy; the driver keeps working without it");
                    return Keep(p, "gaming, driver or device software");
            }

            // An ordinary background app.
            if (p.ExplicitClose) return Close(p, cfg, remote, "you chose to close it");
            if (Terminals.Contains(p.Name) || ScriptHosts.Contains(p.Name) || InTerminal(p, byPid) || IsConsoleProgram(p.Path))
            {
                // A port open to the network may be a game server someone plays on, also one the game has not joined
                // yet (servers it is connected to are kept as its needs).
                if (ports.Contains(p.Pid))
                    return Limit(p, LimitLevel.Light, "command-line job with a network port open, maybe a game server; not slowed");
                return Limit(p, LimitLevel.Normal, "terminal or command-line job; left running so nothing is interrupted");
            }
            if (OtherLiveWallpapers.Contains(p.Name)) return Close(p, cfg, remote, "live wallpaper, draws all the time");
            if (!cfg.CloseApps) return Limit(p, LimitLevel.Normal, "not needed while playing (closing apps is off)");
            return Close(p, cfg, remote, "not needed while playing");
        }

        static Decision Close(Proc p, Profile cfg, bool remote, string reason)
        {
            if (remote) return Limit(p, LimitLevel.Normal, reason + "; held back, not closed, during a remote session");
            if (!cfg.CloseApps && !p.ExplicitClose) return Limit(p, LimitLevel.Normal, reason + " (closing apps is off)");
            return new Decision { Proc = p, Treatment = Treatment.Close, Reason = reason };
        }

        static Decision Keep(Proc p, string reason) { return new Decision { Proc = p, Treatment = Treatment.Keep, Reason = reason }; }

        static Decision Limit(Proc p, LimitLevel level, string reason)
        {
            return new Decision { Proc = p, Treatment = Treatment.Limit, Level = level, Reason = reason };
        }

        static bool SamePlatform(string a, string b)
        {
            return b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Started from a terminal or command prompt, looking up to three parents.</summary>
        static bool InTerminal(Proc p, Dictionary<uint, Proc> byPid)
        {
            var current = p;
            for (int depth = 0; depth < 3; depth++)
            {
                Proc parent;
                if (!byPid.TryGetValue(current.ParentPid, out parent) || parent == current) return false;
                if (parent.Created != 0 && current.Created != 0 && parent.Created > current.Created) return false;   // reused PID
                if (Terminals.Contains(parent.Name)) return true;
                current = parent;
            }
            return false;
        }

        /// <summary>
        /// The app with a keep reason that started p, looking up through other apps and command hosts: an app kept
        /// for the game or in use takes its web views (WebView2), renderers and tools with it, and a part of Windows
        /// its web views. Null when an app the user chose to close, or another part of Windows, comes first.
        /// </summary>
        static Proc KeptStarter(Proc p, Dictionary<uint, Proc> byPid, Dictionary<uint, string> reasons)
        {
            var current = p;
            for (int depth = 0; depth < 8; depth++)
            {
                Proc parent;
                if (!byPid.TryGetValue(current.ParentPid, out parent) || parent == current) return null;
                if (parent.Created != 0 && current.Created != 0 && parent.Created > current.Created) return null;   // reused PID
                // One that could not be opened has usually just exited: it must not vouch for what it started.
                string reason;
                if (reasons.TryGetValue(parent.Pid, out reason) && reason != SafetyNet.CannotInspect) return parent;
                if (parent.ExplicitClose) return null;
                // A web view of a part of Windows (the search box, for one) is left alone like that part.
                if (parent.Verdict == Verdict.Protected && GameKnowledge.IsWebView(current.Name)) return parent;
                if (parent.Verdict == Verdict.Protected
                    && (parent.Session != ProcessScanner.MySession || !ProcessScanner.PassThrough.Contains(parent.Name))) return null;
                current = parent;
            }
            return null;
        }

        static Decision DecidedAncestor(Proc p, Dictionary<uint, Proc> byPid, Dictionary<uint, Decision> decided)
        {
            var current = p;
            for (int depth = 0; depth < 8; depth++)
            {
                Proc parent;
                if (!byPid.TryGetValue(current.ParentPid, out parent) || parent == current) return null;
                if (parent.Created != 0 && current.Created != 0 && parent.Created > current.Created) return null;
                Decision d;
                if (decided.TryGetValue(parent.Pid, out d)) return d;
                current = parent;
            }
            return null;
        }
    }
}
