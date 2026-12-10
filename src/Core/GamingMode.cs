using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LightFeather
{
    /// <summary>What Smart Boost knows about the game a boost is for.</summary>
    internal sealed class BoostContext
    {
        public GameSession Game;
        public GameLibrary Library;
        public Needs Needs;
        public InUseReport InUse;
        /// <summary>Started because the game was detected: the boost ends when the game ends.</summary>
        public bool Auto;
    }

    /// <summary>
    /// Turns gaming mode on and off. Everything a boost changes is written to a snapshot file first,
    /// so Windows can be put back even after a crash or a restart. With a game (Smart Boost) it keeps
    /// what that game needs, closes or holds back the rest, and raises the game. The launch settings
    /// made for a raised game are not part of the boost: they stay between boosts (see SetUpGame).
    /// </summary>
    internal static class GamingMode
    {
        public static Snapshot Current() { return Store.Load<Snapshot>(Store.ActiveFile, true); }

        /// <summary>
        /// Reads the journal for Enter and Exit. False when it exists but cannot be read now (another program has it
        /// open): then nothing may act on it. A damaged one is moved to active.json.bad, never written over or
        /// deleted, and counts as no journal.
        /// </summary>
        static bool ReadRecord(Action<string> log, out Snapshot snap)
        {
            LoadProblem problem;
            snap = Store.Load<Snapshot>(Store.ActiveFile, true, out problem);
            string kept = problem == LoadProblem.Damaged ? Store.SetAside(Store.ActiveFile) : null;
            if (kept != null)
                log("! The record of the last boost was damaged, perhaps by a crash, and was kept as " + kept
                    + ". What that boost changed (power plan, visual effects, services) may need to be put back by hand.");
            else if (problem != LoadProblem.None)
            {
                log("! The record of the boost could not be read just now; nothing was changed. Try again in a moment.");
                return false;
            }
            return true;
        }

        public static void Enter(Profile cfg, Action<string> log, BoostContext ctx = null)
        {
            ctx = ctx ?? new BoostContext();
            // Before a new boost saves this user's settings, so it never saves the ones an earlier boost left changed.
            RestoreLeft(log);
            Snapshot existing;
            if (!ReadRecord(log, out existing)) return;
            if (existing != null)
            {
                // Another Windows user's boost is theirs: a game of this account does not join it.
                if (ctx.Game != null && !OtherUser(existing)) Attach(cfg, log, existing, ctx);
                else log("Gaming mode is already on.");
                return;
            }

            var timer = Stopwatch.StartNew();
            var snap = new Snapshot
            {
                EnteredUtc = DateTime.UtcNow.ToString("o"),
                SessionStamp = ProcessScanner.SessionStamp(),
                AvailBefore = MemoryTweak.Available(),
                Auto = ctx.Auto && ctx.Game != null,
                // What --settings-only turns off is all off: a window started later keeps the boost that way.
                SettingsOnly = !cfg.CloseApps && !cfg.StopServices && !cfg.CloseShell && !cfg.FreeMemory,
                UserSid = UserHive.Sid(),
            };
            SetGame(snap, ctx.Game);
            snap.Save();
            log(ctx.Game != null ? "Boosting " + ctx.Game.Title + "…" : "Entering gaming mode…");

            // A screen reader needs the shell, high contrast its own visuals, and a remote session the host as it is.
            bool remote = SafetyNet.RemoteSession(), reader = SafetyNet.ScreenReaderOn(), contrast = SafetyNet.HighContrastOn();
            bool keepVisuals = remote || reader || contrast;
            if (remote) log("This is a Remote Desktop session: the power plan, visual effects, wallpaper and Windows shell are left as they are.");
            else if (reader) log("A screen reader is running: the visual effects, wallpaper and Windows shell are left as they are.");
            else if (contrast) log("High contrast is on: the visual effects and wallpaper are left as they are.");

            if (cfg.HighPerformancePower && !remote) Step("Power plan", snap, log, () => PowerTweak.Apply(snap, log));
            if (cfg.LaptopPerformance && !remote) Step("G-Mode", snap, log, () => LaptopMode.Apply(snap, log));
            if (cfg.GameTweaks) Step("Game settings", snap, log, () => RegistryTweak.ApplyGame(snap, log));
            if (cfg.DisableEffects && !keepVisuals) Step("Visual effects", snap, log, () => VisualTweak.DisableEffects(snap, log));
            if (cfg.HideWallpaper && !keepVisuals) Step("Wallpaper", snap, log, () => VisualTweak.HideWallpaper(snap, log));

            List<Proc> procs = null;
            Step("Background apps", snap, log, () => procs = Treat(cfg, snap, log, ctx));
            if (ctx.Game != null && cfg.NetworkPriority) Step("Network priority", snap, log, () => NetPriority.Mark(snap, ctx.Game, log));
            if (cfg.StopServices)
                Step("Services", snap, log, () => ServiceTweak.Stop(cfg, snap, log,
                    ServiceRules.Exceptions(ctx.Needs, procs ?? ProcessScanner.Scan(), ctx.InUse, log)));
            if (cfg.CloseShell && !reader && !remote) Step("Windows shell", snap, log, () => ShellTweak.Close(snap, log));
            if (cfg.FreeMemory) Step("Memory", snap, log, () => MemoryTweak.Trim(snap, log));
            DisplayRequest.On();
            WifiScan.Pause(log);

            Thread.Sleep(500);
            snap.AvailAfter = MemoryTweak.Available();
            // Like every step's save: the changes are journaled already, and a failure here must not cut the boost short.
            try { snap.Save(); } catch { }
            log((ctx.Game != null ? ctx.Game.Title + " is boosted" : "Gaming mode is on") + " ("
                + timer.Elapsed.TotalSeconds.ToString("0.0") + " s). Free memory: "
                + Format.Bytes(snap.AvailBefore) + " → " + Format.Bytes(snap.AvailAfter) + ".");
            Diagnostics.LogTips(log);
        }

        /// <summary>A game started while a boost without a game was on: give the game what it needs and raise it.</summary>
        static void Attach(Profile cfg, Action<string> log, Snapshot snap, BoostContext ctx)
        {
            if (snap.GamePid == ctx.Game.Pid && snap.GameCreated == ctx.Game.Created)
            {
                // Its own boost (Light Feather restarted, or Smart Boost was turned on again): nothing changes, but
                // the guard needs to know again what the game needs and what is in use.
                Prepare(ProcessScanner.Scan(), ctx, Rules.From(cfg).Close);
                return;
            }
            log("Boosting " + ctx.Game.Title + "…");
            SetGame(snap, ctx.Game);
            snap.Save();

            var procs = ProcessScanner.Scan();
            var rules = Rules.From(cfg);
            ProcessScanner.Classify(procs, rules);
            Prepare(procs, ctx, rules.Close);

            // Anything held back earlier that this game needs goes back to normal.
            var byPid = procs.ToDictionary(p => p.Pid);
            var released = new List<TreatedProcess>();
            foreach (var t in snap.Treated.ToList())
            {
                Proc p;
                if (t.Game || !byPid.TryGetValue(t.Pid, out p) || p.Created != t.Created || !ctx.Needs.Has(p)) continue;
                Throttle.Undo(t);
                snap.Treated.Remove(t);
                released.Add(t);
            }
            if (released.Count > 0)
            {
                log(released.Count + " held-back processes are needed by the game and run normally again.");
                // What they started while held back inherited idle priority, and Exit no longer knows them.
                NormaliseChildren(snap, log, released);
            }

            var plan = Planner.Make(procs, cfg, ctx.Game, ctx.Needs, ctx.InUse);
            snap.Kept = KeptLines(plan);
            if (cfg.LimitBackground)
            {
                var fresh = plan.Of(Treatment.Limit)
                    .Where(d => !snap.Treated.Any(t => t.Pid == d.Proc.Pid && t.Created == d.Proc.Created)).ToList();
                Limit(fresh, snap, log);
            }
            SetUpGame(ctx.Game, procs, snap, log, cfg.BoostGame);
            snap.Save();
            if (cfg.NetworkPriority)
            {
                Step("Network priority", snap, log, () => NetPriority.Mark(snap, ctx.Game, log));
                SyncUploadCaps(snap, procs, null, log);
            }
        }

        /// <summary>
        /// The upload caps follow the apps held back: an exe is capped while a process of it is held back and none runs
        /// free (kept, needed by the game, in use), and never the game or a game launcher. gone: processes closed meanwhile.
        /// </summary>
        static void SyncUploadCaps(Snapshot snap, List<Proc> procs, IEnumerable<uint> gone, Action<string> log)
        {
            try
            {
                var closed = new HashSet<uint>(gone ?? Enumerable.Empty<uint>());
                var treated = new Dictionary<uint, TreatedProcess>();
                foreach (var t in snap.Treated) if (!t.Game && t.Level != LimitLevel.Light) treated[t.Pid] = t;
                var running = procs.Where(p => !closed.Contains(p.Pid)).ToList();
                var held = new List<Proc>();
                foreach (var p in running)
                {
                    TreatedProcess t;
                    if (treated.TryGetValue(p.Pid, out t) && t.Created == p.Created) held.Add(p);
                }
                NetPriority.SyncCaps(snap, UploadCapTargets(held, running, snap.GamePath), log);
            }
            catch (Exception ex) { log("! Upload caps failed: " + Format.Error(ex)); }
        }

        /// <summary>
        /// The exes whose uploads are capped: one with a process held back and none running free, never the game or a
        /// game launcher, and only what <see cref="NetPriority.CanCap"/> allows. The boost and the dry run share it.
        /// </summary>
        /// <param name="held">Processes held back, not lightly.</param>
        /// <param name="running">Every process that stays running, held back or not.</param>
        static HashSet<string> UploadCapTargets(IEnumerable<Proc> held, IEnumerable<Proc> running, string gamePath)
        {
            var heldPids = new HashSet<uint>(held.Select(p => p.Pid));
            var capped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var free = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in running)
            {
                if (string.IsNullOrEmpty(p.Path)) continue;
                if (heldPids.Contains(p.Pid) && GameKnowledge.LauncherPlatform(p.Name, p.Path) == null) capped.Add(p.Path);
                else free.Add(p.Path);
            }
            if (gamePath != null) free.Add(gamePath);
            capped.ExceptWith(free);
            capped.RemoveWhere(path => !NetPriority.CanCap(path));
            return capped;
        }

        /// <summary>The game of a boost without a game ended: the boost stays on.</summary>
        public static void Detach(Snapshot snap, Action<string> log)
        {
            if (snap == null || snap.GamePath == null) return;
            foreach (var t in snap.Treated.Where(t => t.Game).ToList())
            {
                Throttle.Undo(t);
                snap.Treated.Remove(t);
            }
            log(snap.GameTitle + " closed.");
            Step("Network priority", null, log, () => NetPriority.Unmark(snap, log));
            SetGame(snap, null);
            snap.Kept.Clear();
            snap.Save();
        }

        static void SetGame(Snapshot snap, GameSession game)
        {
            snap.GameTitle = game != null ? game.Title : null;
            snap.GamePath = game != null ? game.ExePath : null;
            snap.GamePid = game != null ? game.Pid : 0;
            snap.GameCreated = game != null ? game.Created : 0;
        }

        /// <param name="closeList">The user's Close list: overlay and recording apps on it are not kept for the game.</param>
        static void Prepare(List<Proc> procs, BoostContext ctx, ICollection<string> closeList)
        {
            if (ctx.InUse == null)
                using (var user = UserHive.Open()) ctx.InUse = InUse.Scan(user, procs, 1000);
            if (ctx.Needs == null)
                ctx.Needs = ctx.Game != null ? GameNeeds.Build(ctx.Game, procs, ctx.InUse, ctx.Library, closeList) : new Needs();
        }

        /// <summary>Plans and applies the per-process part of the boost. Returns the scan it planned with.</summary>
        static List<Proc> Treat(Profile cfg, Snapshot snap, Action<string> log, BoostContext ctx)
        {
            var procs = ProcessScanner.Scan();
            var rules = Rules.From(cfg);
            ProcessScanner.Classify(procs, rules);
            Prepare(procs, ctx, rules.Close);
            var plan = Planner.Make(procs, cfg, ctx.Game, ctx.Needs, ctx.InUse);
            snap.Kept = KeptLines(plan);
            foreach (var line in snap.Kept) log("  Kept: " + line);

            foreach (var d in plan.Of(Treatment.Pause)) LiveWallpaper.Pause(d.Proc, snap, log);

            var close = plan.Of(Treatment.Close).Select(d => d.Proc).ToList();
            var survivors = close.Count > 0 ? Closer.Close(close, snap, cfg, log) : new List<Proc>();
            if (close.Count == 0) log("No background apps to close.");
            snap.Save();

            if (cfg.LimitBackground)
            {
                var limit = plan.Of(Treatment.Limit);
                limit.AddRange(survivors.Select(p => new Decision
                {
                    Proc = p, Treatment = Treatment.Limit, Level = LimitLevel.Strong, Reason = "did not close",
                }));
                Limit(limit, snap, log);
                if (cfg.NetworkPriority) SyncUploadCaps(snap, procs, close.Select(p => p.Pid).Except(survivors.Select(p => p.Pid)), log);
            }
            if (ctx.Game != null) SetUpGame(ctx.Game, procs, snap, log, cfg.BoostGame);
            return procs;
        }

        /// <summary>Holds processes back. Each change is journaled before it is made.</summary>
        static void Limit(List<Decision> decisions, Snapshot snap, Action<string> log)
        {
            if (decisions.Count == 0) return;
            var intents = decisions.Select(d => Throttle.Intent(d.Proc, d.Level, false)).ToList();
            snap.Treated.AddRange(intents);
            snap.Save();

            int held = 0, efficiencyOnly = 0;
            for (int i = 0; i < decisions.Count; i++)
            {
                TreatedProcess result = null;
                try { result = Throttle.Limit(decisions[i].Proc, decisions[i].Level); }
                catch { }
                int index = snap.Treated.IndexOf(intents[i]);
                if (result == null) snap.Treated.RemoveAt(index);
                else
                {
                    snap.Treated[index] = result;
                    if (result.Level == LimitLevel.Light) continue;
                    // A game launcher gets efficiency mode alone (Throttle.Limit): the rest would pass to the games it starts.
                    if (result.PrioritySet != 0 || result.CpuSets || result.IoPriority >= 0 || result.MemoryPriority != 0) held++;
                    else efficiencyOnly++;
                }
            }
            snap.Save();
            if (held > 0)
                log("Held back " + held + " background processes: efficiency mode on " + Throttle.DescribeBackgroundCores()
                    + ", low memory and disk priority.");
            if (efficiencyOnly > 0)
                log("Efficiency mode only for " + efficiencyOnly + " background processes: game launchers keep their priority, "
                    + "which the games they start inherit.");
        }

        /// <summary>
        /// Records the game and, when raising it is on, raises it. A game with anti-cheat, found now or on an earlier
        /// launch, is never opened: it gets above-normal priority from its next launch instead, which Windows applies
        /// when it starts the game. With an exe name too common for that launch setting it is not raised at all, and a
        /// guess on an earlier launch counts as found. A raised game also gets the fast GPU and Windows' optimizations
        /// for windowed games from its next launch. These launch settings are kept in the game list, not in the boost's
        /// journal: they stay between boosts until the user turns raising the game, or Smart Boost, off.
        /// </summary>
        static void SetUpGame(GameSession game, List<Proc> procs, Snapshot snap, Action<string> log, bool raise)
        {
            var book = GameBook.Load();
            if (book.Unreadable)
            {
                // The list holds what undoes earlier launch settings and which games had anti-cheat: without it,
                // nothing is set and the game is not opened.
                if (raise) log(game.Title + " is not raised this time: Light Feather's list of games could not be read.");
                return;
            }
            var record = book.Played(game);
            book.Save();
            if (!raise) return;

            // A guess on an earlier launch counts too where no launch setting can be made: this launch may have been
            // checked before the anti-cheat's driver loaded.
            if (game.Protected || record.Protected || (record.Guessed && !GameLaunch.CanSet(game.ExePath)))
            {
                if (GameLaunch.Current(game.ExePath) == 6) log(game.Title + " starts at above-normal priority (set on an earlier launch).");
                else if (!GameLaunch.CanSet(game.ExePath))
                    log(game.Title + " is not raised: an anti-cheat may be watching it, and its exe name is too common for a launch setting.");
                else GameLaunch.Set(record, book, log);
            }
            else
            {
                var p = procs.FirstOrDefault(x => x.Pid == game.Pid && x.Created == game.Created)
                    ?? new Proc { Pid = game.Pid, Created = game.Created, Name = Path.GetFileName(game.ExePath) };
                var intent = Throttle.Intent(p, LimitLevel.Normal, true);
                snap.Treated.Add(intent);
                snap.Save();
                TreatedProcess result = null;
                try { result = Throttle.BoostGame(p); }
                catch { }
                int index = snap.Treated.IndexOf(intent);
                if (result == null) snap.Treated.RemoveAt(index);
                else snap.Treated[index] = result;
                snap.Save();

                if (result != null && result.PrioritySet != 0) log(game.Title + " runs at above-normal priority.");
                else if (result == null) GameLaunch.Set(record, book, log);
            }
            GpuChoice.PreferFastGpu(record, book, log);
            GpuChoice.PreferWindowedOptimizations(record, book, log);
        }

        /// <summary>One line per kept app the user may wonder about, from the game's needs and what is in use.</summary>
        static List<string> KeptLines(BoostPlan plan)
        {
            var lines = new List<string>(plan.Needs.Summary);
            foreach (var d in plan.Decisions)
            {
                string why;
                if (d.Treatment != Treatment.Keep || !plan.InUse.Pids.TryGetValue(d.Proc.Pid, out why)) continue;
                string line = AppName(d.Proc) + " (" + why + ")";
                if (!lines.Any(l => l.StartsWith(AppName(d.Proc) + " ", StringComparison.OrdinalIgnoreCase))) lines.Add(line);
            }
            return lines;
        }

        static string AppName(Proc p)
        {
            string name = p.Name ?? "";
            return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
        }

        public static void Exit(Profile cfg, Action<string> log)
        {
            Exit(cfg, log, false);
        }

        /// <summary>
        /// Ends the boost and puts back what its journal recorded. sessionEnding: Windows is signing out or shutting
        /// down, so no closed app is reopened and the shell is not started again. A game's launch settings are not part
        /// of the boost and stay (see SetUpGame).
        /// </summary>
        public static void Exit(Profile cfg, Action<string> log, bool sessionEnding)
        {
            RestoreLeft(log, sessionEnding);
            Snapshot snap;
            if (!ReadRecord(log, out snap)) return;
            if (snap == null)
            {
                DisplayRequest.Off();
                WifiScan.Resume(log);
                CrispPicture.RestoreLeftover(log);
                NetPriority.RemoveStray(log);
                log("Gaming mode is not on.");
                return;
            }

            log("Restoring Windows…");
            // Another Windows user's boost changed their settings and session: written here, the saved values would
            // land in this user's. The power plan, services and processes are the same for everyone.
            string user = UserHive.Sid();
            bool theirs = snap.UserSid != null && user != null && !string.Equals(snap.UserSid, user, StringComparison.OrdinalIgnoreCase);
            if (theirs)
                log("Another Windows user started this boost: their wallpaper, visual effects and game settings cannot be"
                    + " put back from this account. Light Feather puts them back the next time it runs in that user's account.");
            // When the session ends, Windows may stop waiting at any moment: the power plan, which outlives the
            // session and takes no time, goes first, and the shell is not started again (the next sign-in starts it).
            if (sessionEnding) Step("Power plan", null, log, () => PowerTweak.Restore(snap, log));
            // Processes first, so apps are responsive again before anything else takes its time.
            Step("Held-back apps", null, log, () => RestoreTreated(snap, log));
            if (!theirs && !sessionEnding) Step("Windows shell", null, log, () => ShellTweak.Restore(snap, log));
            if (!theirs) Step("Live wallpaper", null, log, () => LiveWallpaper.Resume(snap, log));
            if (!sessionEnding) Step("Power plan", null, log, () => PowerTweak.Restore(snap, log));
            // The machine's, like the power plan: the same for every user.
            Step("G-Mode", null, log, () => LaptopMode.Restore(snap, log));
            Step("Network priority", null, log, () => NetPriority.EndAll(snap, log));
            if (!theirs) Step("Visual settings", null, log, () => VisualTweak.Restore(snap, log));
            Step("Services", null, log, () => ServiceTweak.Start(snap, log));
            if (cfg.ReopenOnExit && !sessionEnding) Step("Apps", null, log, () => AppCloser.Reopen(snap, log));
            else if (cfg.ReopenOnExit && snap.ClosedApps.Count > 0) log("Windows is ending the session, so the closed apps are not reopened.");
            DisplayRequest.Off();
            WifiScan.Resume(log);
            // A Light Feather that held the crisp picture and stopped (in this process the watcher puts it back itself).
            CrispPicture.RestoreLeftover(log);

            // What only that user can put back is kept for them in a file of their own (see RestoreLeft).
            if (theirs && snap.UserSid.All(c => char.IsLetterOrDigit(c) || c == '-'))
            {
                try { Store.Save(LeftFile(snap.UserSid), snap); }
                catch (Exception ex) { log("! Their settings could not be kept for them: " + Format.Error(ex)); }
            }
            try { File.Delete(Store.ActiveFile); }
            catch (Exception ex) { log("Could not clear the gaming-mode state: " + ex.Message); }
            log("Windows is back to normal.");
        }

        static string LeftFile(string sid) { return Path.Combine(Store.Dir, "left-" + sid + ".json"); }

        /// <summary>
        /// Puts back what this user's boost changed in their account (shell, live wallpaper, wallpaper, visual effects,
        /// game settings) when another Windows user ended that boost and could not.
        /// </summary>
        /// <param name="sessionEnding">Windows is signing out or shutting down: the shell is not started again.</param>
        public static void RestoreLeft(Action<string> log, bool sessionEnding = false)
        {
            string user = UserHive.Sid();
            if (user == null || !File.Exists(LeftFile(user))) return;
            LoadProblem problem;
            var left = Store.Load<Snapshot>(LeftFile(user), true, out problem);
            if (problem == LoadProblem.InUse) return;
            if (left != null)
            {
                log("Putting back your settings from a boost another Windows user ended…");
                if (!sessionEnding) Step("Windows shell", null, log, () => ShellTweak.Restore(left, log));
                Step("Live wallpaper", null, log, () => LiveWallpaper.Resume(left, log));
                Step("Visual settings", null, log, () => VisualTweak.Restore(left, log));
            }
            // A damaged file is kept for a person to look at, like the journal.
            if (problem == LoadProblem.Damaged) Store.SetAside(LeftFile(user));
            else
            {
                try { File.Delete(LeftFile(user)); }
                catch (Exception ex) { log("Could not clear the settings kept for you: " + ex.Message); }
            }
        }

        static void RestoreTreated(Snapshot snap, Action<string> log)
        {
            if (snap.Treated.Count == 0) return;
            int restored = 0;
            foreach (var t in snap.Treated)
            {
                try { if (Throttle.Undo(t)) restored++; }
                catch { }
            }
            if (restored > 0) log(restored + " held-back processes run normally again.");
            NormaliseChildren(snap, log, snap.Treated);
        }

        /// <summary>
        /// A process starts at idle priority when the app that starts it is at idle, so what a held-back app started
        /// during the boost (helpers, a dev server, an updater) would stay idle for good. Those still at idle go back to
        /// normal, also when the held-back app has exited. Left alone: the game and what it started, anything that may be
        /// a game or anti-cheat, programs that run at idle on purpose, and the children of apps that were at idle or below
        /// normal before the boost. records: the held-back apps whose children are looked for.
        /// </summary>
        static void NormaliseChildren(Snapshot snap, Action<string> log, IEnumerable<TreatedProcess> records)
        {
            var held = records.Where(t => !t.Game && t.PrioritySet == Throttle.IDLE && t.Created != 0
                && t.Priority != Throttle.IDLE && t.Priority != Throttle.BELOW_NORMAL && !IdleByDesign(t.Name, null)).ToList();
            DateTime entered;
            if (held.Count == 0
                || !DateTime.TryParse(snap.EnteredUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out entered)) return;
            // A record from before Windows started or before this sign-in: its PIDs belong to other processes now.
            if (snap.SessionStamp != ProcessScanner.SessionStamp() || entered.ToUniversalTime() < BootUtc()) return;
            long since = entered.ToFileTimeUtc();

            // The folder checks read the disk, so the answer for each exe is kept.
            var mayBeGame = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            Func<Proc, bool> leaveAlone = p =>
            {
                if (IsGame(snap, p) || IdleByDesign(p.Name, p.Path) || string.IsNullOrEmpty(p.Path)) return true;
                bool game;
                if (!mayBeGame.TryGetValue(p.Path, out game)) mayBeGame[p.Path] = game = Throttle.MayBeGame(p);
                return game;
            };

            var procs = ProcessScanner.Scan();
            var byPid = new Dictionary<uint, Proc>();
            foreach (var p in procs) byPid[p.Pid] = p;
            int normalised = 0;
            foreach (var p in procs)
            {
                if (p.Session != ProcessScanner.MySession || p.Created <= since || !FromHeldBack(p, byPid, held, since, leaveAlone)) continue;
                if (Throttle.Normalise(p, leaveAlone)) normalised++;
            }
            if (normalised > 0) log(normalised + " processes started by held-back apps run at normal priority again.");
        }

        /// <summary>
        /// The boost's game, by its process or its exe, or a process raised as the game: it may have anti-cheat, so it
        /// is not opened for changes here. A Java runtime's exe (Minecraft's) also runs other programs, so it counts
        /// only as the game's own process.
        /// </summary>
        internal static bool IsGame(Snapshot snap, Proc p)
        {
            return (snap.GamePid != 0 && p.Pid == snap.GamePid && (snap.GameCreated == 0 || p.Created == snap.GameCreated))
                || (snap.GamePath != null && !GameKnowledge.SharedRuntime(snap.GamePath)
                    && string.Equals(p.Path, snap.GamePath, StringComparison.OrdinalIgnoreCase))
                || snap.Treated.Any(t => t.Game && t.Pid == p.Pid && t.Created == p.Created);
        }

        /// <summary>
        /// Programs that run at idle priority on purpose: BOINC and its science apps, Folding@home and its cores, Prime95,
        /// and HandBrake's encoder, which HandBrake itself gives the priority chosen in its settings.
        /// </summary>
        static readonly string[] IdleByChoice =
        {
            "boinc*.exe", "FAHClient*.exe", "FahCore_*.exe", "prime95.exe", "HandBrake.Worker.exe", @"\boinc\", @"\fahclient\",
        };

        internal static bool IdleByDesign(string name, string path)
        {
            return GameKnowledge.ByName(IdleByChoice, name) || GameKnowledge.ByPath(IdleByChoice, path == null ? null : path.ToLowerInvariant());
        }

        /// <summary>
        /// When Windows last started; the tick count runs on through sleep. A shutdown with Fast Startup resumes Windows
        /// instead, so the caller checks the sign-in too.
        /// </summary>
        static DateTime BootUtc() { return DateTime.UtcNow - TimeSpan.FromMilliseconds(Native.GetTickCount64()); }

        /// <summary>The boost was started by another Windows user (fast user switching): it is theirs to change.</summary>
        internal static bool OtherUser(Snapshot snap)
        {
            if (snap == null || snap.UserSid == null) return false;
            string user = UserHive.Sid();
            return user != null && !string.Equals(snap.UserSid, user, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True when a parent up p's chain has the PID of a held-back process that started before the child, and the
        /// process now holding that PID, if any, is that one or started after the child (Windows reuses PIDs). The chain
        /// is followed only through processes started during the boost, and never through one left alone (the game).
        /// </summary>
        static bool FromHeldBack(Proc p, Dictionary<uint, Proc> byPid, List<TreatedProcess> held, long since, Func<Proc, bool> leaveAlone)
        {
            var child = p;
            for (int depth = 0; depth < 8; depth++)
            {
                Proc parent;
                bool alive = byPid.TryGetValue(child.ParentPid, out parent) && parent != child;
                foreach (var t in held)
                    if (t.Pid == child.ParentPid && t.Created <= child.Created
                        && (!alive || parent.Created == t.Created || parent.Created > child.Created)) return true;
                if (!alive || parent.Created <= since || parent.Created > child.Created || leaveAlone(parent)) return false;
                child = parent;
            }
            return false;
        }

        static void Step(string name, Snapshot snap, Action<string> log, Action action)
        {
            try { action(); }
            catch (Exception ex) { log("! " + name + " failed: " + Format.Error(ex)); }
            if (snap != null)
            {
                try { snap.Save(); } catch { }
            }
        }

        /// <summary>Describes what entering gaming mode would do, without changing anything.</summary>
        public static string DryRun(Config config)
        {
            var cfg = config.Gaming;
            var sb = new StringBuilder();
            sb.AppendLine("Light Feather — Smart Boost dry run. Nothing was changed.");
            sb.AppendLine("Running as administrator: " + (Program.Elevated ? "yes" : "no (some processes may be hidden)"));
            sb.AppendLine("Gaming mode currently on: " + (Current() != null ? "yes" : "no"));
            sb.AppendLine();

            var procs = ProcessScanner.Scan();
            var rules = Rules.From(cfg);
            ProcessScanner.Classify(procs, rules);
            var ctx = new BoostContext();
            using (var user = UserHive.Open())
            {
                ctx.Library = GameLibrary.Load(user);
                var candidates = new List<GameDetector.Candidate>();
                ctx.Game = GameDetector.FindRunningGame(ctx.Library, config.PinnedGames, config.NotGames, candidates);
                ctx.InUse = InUse.Scan(user, procs, 1000);
            }
            ctx.Needs = ctx.Game != null ? GameNeeds.Build(ctx.Game, procs, ctx.InUse, ctx.Library, rules.Close) : new Needs();
            var plan = Planner.Make(procs, cfg, ctx.Game, ctx.Needs, ctx.InUse);

            if (ctx.Game != null)
            {
                sb.AppendLine("GAME: " + ctx.Game.Title + " (score " + ctx.Game.Score + ": " + string.Join(", ", ctx.Game.Reasons) + ")");
                sb.AppendLine("  " + ctx.Game.ExePath);
                // Read as it is: a dry run moves no damaged list aside.
                var book = Store.Load<GameBook>(GameBook.FilePath, true);
                var record = book == null ? null : book.Find(ctx.Game.ExePath);
                bool guessed = record != null && record.Guessed && !GameLaunch.CanSet(ctx.Game.ExePath);   // as SetUpGame
                if (!cfg.BoostGame) sb.AppendLine("  Raising the game is off: its priority and launch settings are left as they are.");
                else if (ctx.Game.Protected || (record != null && record.Protected) || guessed)
                    sb.AppendLine("  Anti-cheat: " + (ctx.Game.Protected ? string.Join(", ", ctx.Game.AntiCheats)
                        : record.Protected ? "found on an earlier launch" : "guessed on an earlier launch")
                        + (GameLaunch.CanSet(ctx.Game.ExePath)
                            ? ". The game is never opened; it would get above-normal priority from its next launch."
                            : ". The game is not raised: an anti-cheat may be watching it, and its exe name is too common for a launch setting."));
                else sb.AppendLine("  Would run at above-normal priority now.");
                string windowed;
                try { windowed = GpuChoice.DescribeWindowed(ctx.Game.ExePath); }
                catch (Exception ex) { windowed = "could not be read: " + Format.Error(ex); }
                sb.AppendLine("  Windowed games: " + windowed + (cfg.BoostGame ? "" : " (nothing is set while raising the game is off)"));
                if (cfg.CrispPicture && cfg.CrispSharpen)
                {
                    string cap;
                    try { cap = FrameCap.Describe(ctx.Game.ExePath, Sharpener.RefreshOf(null)); }
                    catch (Exception ex) { cap = "could not be read: " + Format.Error(ex); }
                    sb.AppendLine("  Frame rate cap with sharpening: " + cap);
                }
            }
            else sb.AppendLine("GAME: none running. A boost now is a boost without a game; the game is added when it starts.");
            sb.AppendLine();

            sb.AppendLine("KEPT FOR THE GAME OR IN USE:");
            foreach (var line in KeptLines(plan)) sb.AppendLine("  " + line);
            sb.AppendLine();

            Section(sb, plan, Treatment.Close, "WOULD CLOSE");
            Section(sb, plan, Treatment.Pause, "WOULD PAUSE");
            Section(sb, plan, Treatment.Limit, "WOULD HOLD BACK (" + Throttle.DescribeBackgroundCores() + ")");
            Section(sb, plan, Treatment.Keep, "WOULD KEEP AS IS");
            sb.AppendLine("LEFT ALONE (Windows, services, other sessions): " + procs.Count(p => p.Verdict == Verdict.Protected) + " processes");
            sb.AppendLine();

            var keep = ServiceRules.Exceptions(ctx.Needs, procs, ctx.InUse, line => sb.AppendLine("  " + line));
            var services = ServiceTweak.List(Rules.From(cfg));
            var stopping = services.Where(s => s.WillStop && s.Running && !Defaults.NeverStop(s.Name) && !keep.Contains(s.Name)).ToList();
            sb.AppendLine("WOULD STOP: " + stopping.Count + " services");
            foreach (var s in stopping) sb.AppendLine(string.Format("  {0,-34} {1}", s.Name, s.Display));
            sb.AppendLine();
            sb.AppendLine("OTHER RUNNING ADD-ON SERVICES (kept unless you untick them):");
            foreach (var s in services.Where(s => !s.Curated && !s.WillStop))
                sb.AppendLine(string.Format("  {0,-34} {1}{2}", s.Name, s.Display, Defaults.NeverStop(s.Name) || keep.Contains(s.Name) ? "  (never stopped)" : ""));
            sb.AppendLine();

            sb.AppendLine("Power plan now: " + PowerTweak.Describe() + (PowerTweak.SeveralCoreDies() ? " (CPU with two core dies: Balanced is used)"
                : PowerTweak.HasBattery() ? " (laptop: Balanced with Best performance is used)" : " (desktop: Ultimate Performance is used)"));
            sb.AppendLine("Graphics: " + (GpuChoice.IsHybrid()
                ? "hybrid (integrated GPU active): " + (cfg.BoostGame ? "games are set to start on the high-performance GPU"
                    : "no GPU is chosen while raising the game is off")
                : "no integrated GPU active next to a discrete one: no GPU choice needed"));
            sb.AppendLine("Wi-Fi: " + WifiScan.Describe());
            string network;
            try { network = NetPriority.Describe(); }
            catch (Exception ex) { network = "could not be read: " + Format.Error(ex); }
            sb.AppendLine("Network priority: " + (cfg.NetworkPriority ? "on. " : "off. ") + network
                + (cfg.NetworkPriority ? ". Routers with QoS and Wi-Fi send marked traffic first; the router's own QoS orders what the game downloads."
                    + (cfg.LimitBackground ? " Held-back apps would share " + NetPriority.Rate(NetPriority.CapBudgetBitsPerSecond) + " of upload, at least " + NetPriority.Rate(NetPriority.CapFloorBitsPerSecond) + " each." : "") : ""));
            if (cfg.NetworkPriority && cfg.LimitBackground)
            {
                var closing = new HashSet<uint>(plan.Of(Treatment.Close).Select(d => d.Proc.Pid));
                var running = procs.Where(p => !closing.Contains(p.Pid)).ToList();
                var held = plan.Of(Treatment.Limit).Where(d => d.Level != LimitLevel.Light && !d.Game).Select(d => d.Proc);
                var caps = UploadCapTargets(held, running, ctx.Game != null ? ctx.Game.ExePath : null)
                    .Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                sb.AppendLine("  Uploads capped at " + NetPriority.Rate(NetPriority.CapRate(Math.Min(caps.Count, NetPriority.MaxCaps))) + (caps.Count > 1 ? " each" : "") + ": "
                    + (caps.Count == 0 ? "none" : caps.Count + " app" + (caps.Count == 1 ? "" : "s")
                    + (caps.Count > NetPriority.MaxCaps ? " (the first " + NetPriority.MaxCaps + ")" : "") + ": " + string.Join(", ", caps)));
            }
            if (cfg.NetworkPriority)
            {
                string router;
                try { router = NetPriority.RouterTip(identify: true); }
                catch (Exception ex) { router = "could not be read: " + Format.Error(ex); }
                if (router != null) sb.AppendLine("  " + router);
            }
            string laptop;
            try { laptop = LaptopMode.Describe(); }
            catch (Exception ex) { laptop = "could not be read: " + Format.Error(ex); }
            sb.AppendLine("Laptop performance mode: " + (cfg.LaptopPerformance ? "on. " : "off. ") + laptop);
            string screens;
            try { screens = CrispPicture.DescribeScreens(); }
            catch (Exception ex) { screens = "could not be read: " + Format.Error(ex); }
            sb.AppendLine("Crisp picture: " + (cfg.CrispPicture ? "on, " + CrispPicture.Describe(cfg.CrispStrength)
                + " (" + (cfg.CrispSharpen ? "sharpening " + (int)Math.Round(Sharpener.Amount(cfg.CrispStrength) * 100) + "% on full-screen games, " : "no sharpening, ")
                + "vibrance " + CrispPicture.Vibrance(cfg.CrispStrength) + "%, contrast +" + (int)Math.Round(CrispPicture.Contrast(cfg.CrispStrength) * 100)
                + "% while the game is in front)" : "off") + ". Screens: " + screens);
            string wallpaper = VisualTweak.CurrentWallpaper();
            sb.AppendLine("Wallpaper now: " + (string.IsNullOrEmpty(wallpaper) ? "(none)" : wallpaper));
            sb.AppendLine("Windows shell running: " + ShellTweak.Running);
            sb.AppendLine("Free memory now: " + Format.Bytes(MemoryTweak.Available()));
            sb.AppendLine();

            // Settings Light Feather reports but leaves to the user.
            sb.AppendLine("TIPS:");
            var tips = Diagnostics.Check();
            if (tips.Count == 0) sb.AppendLine("  none");
            foreach (var tip in tips) sb.AppendLine("  " + tip);
            return sb.ToString();
        }

        static void Section(StringBuilder sb, BoostPlan plan, Treatment treatment, string title)
        {
            var list = plan.Of(treatment);
            sb.AppendLine(title + ": " + list.Count + " processes, about " + Format.Bytes(list.Sum(d => d.Proc.WorkingSet)));
            foreach (var g in list.GroupBy(d => d.Proc.Name.ToLowerInvariant()).OrderByDescending(g => g.Sum(d => d.Proc.WorkingSet)))
            {
                var first = g.First();
                string level = treatment == Treatment.Limit ? first.Level.ToString().ToLowerInvariant() + ", " : "";
                sb.AppendLine(string.Format("  {0,-36} x{1,-3} {2,8}   {3}{4}", first.Proc.Name, g.Count(),
                    Format.Bytes(g.Sum(d => d.Proc.WorkingSet)), level, first.Reason));
            }
            sb.AppendLine();
        }
    }
}
