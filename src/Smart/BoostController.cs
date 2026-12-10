using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace LightFeather
{
    /// <summary>
    /// The one place that changes the boost: the window, the tray and the hotkey, and Smart Boost
    /// starting and ending boosts as games come and go. Everything runs in order on one worker thread,
    /// so a boost never starts while another is being undone, and the background guard is always
    /// stopped before the boost's record changes (the guard writes to the same record).
    /// </summary>
    internal sealed class BoostController : IDisposable
    {
        /// <summary>A boost the detector started is ended this long after arming if its game is gone.</summary>
        const int StaleCheckMs = 25000;
        /// <summary>Frame statistics kept per game: the newest sessions.</summary>
        const int FrameHistoryLength = 20;

        readonly Func<Config> config;
        readonly Action<string> log;
        readonly Action changed;
        readonly bool headless;
        readonly BlockingCollection<Action> work = new BlockingCollection<Action>();
        readonly Thread worker;

        volatile Snapshot active;
        volatile bool busy, entering, armed;
        /// <summary>The boost came from a shortcut with --settings-only: it closes no app and stops no service.</summary>
        volatile bool settingsOnly;
        /// <summary>The boost's game (or none) and what is in use; kept for a boost without a game too.</summary>
        volatile BoostContext context;

        // Worker thread only.
        Guard guard;
        GameLibrary library;
        GameDetector detector;
        Timer staleCheck;
        /// <summary>Turns the crisp picture on while the boosted game is in front; null when it is off.</summary>
        CrispWatcher crisp;
        GameSession crispGame;

        /// <param name="config">The live settings.</param>
        /// <param name="changed">Raised after every change, on any thread.</param>
        public BoostController(Func<Config> config, Action<string> log, Action changed, bool headless)
        {
            this.config = config;
            this.log = log;
            this.changed = changed;
            this.headless = headless;
            active = GamingMode.Current();
            // A --settings-only boost from an earlier run stays one: its guard closes no app and stops no service.
            settingsOnly = active != null && active.SettingsOnly;
            worker = new Thread(Loop) { IsBackground = true, Name = "Light Feather boost" };
            worker.Start();
            // A frame measurement that a crash left running would keep one of Windows' few trace sessions.
            if (!headless && Program.Elevated) Queue(() => FrameMeter.CleanUpLeftover(log));
            // A power-mode position an earlier boost still owes (it ended on the other power source) goes back now,
            // or once the PC is on that source again.
            if (!headless && Program.Elevated) Queue(() => PowerTweak.ResumePending(log));
            // Settings of this user's last boost that another Windows user ended, and could not put back for them.
            if (!headless && Program.Elevated) Queue(() => GamingMode.RestoreLeft(log));
            // A screen a crash left with the crisp picture on gets its own colours back; the watcher turns it on again
            // once the game is in front.
            if (!headless) Queue(() => CrispPicture.RestoreLeftover(log));
            // A boost that stayed on while Light Feather was closed: the requests that end with the process come back,
            // and the guard learns again what is in use (a VPN whose services must keep running).
            if (!headless) Queue(() =>
            {
                if (active == null) return;
                DisplayRequest.On();
                WifiScan.Pause(log);
                if (context == null) context = new BoostContext { InUse = InUse.Scan(null, ProcessScanner.Scan(), 1000) };
            });
        }

        /// <summary>The boost's record, or null when no boost is on. Read-only for callers.</summary>
        public Snapshot Active { get { return active; } }
        public bool Busy { get { return busy; } }
        public bool Entering { get { return entering; } }
        /// <summary>Smart Boost is watching for games.</summary>
        public bool Armed { get { return armed; } }
        /// <summary>The game being boosted, or null.</summary>
        public GameSession Game { get { var ctx = context; return ctx == null ? null : ctx.Game; } }

        void Loop()
        {
            foreach (var action in work.GetConsumingEnumerable())
            {
                try { action(); }
                catch (Exception ex) { log("Unexpected error: " + Format.Error(ex)); }
            }
        }

        bool Queue(Action action)
        {
            try { work.Add(action); return true; }
            catch (InvalidOperationException) { return false; }   // shutting down
        }

        void Notify()
        {
            try { changed(); }
            catch { }
        }

        // ------------------------------------------------------------ requests

        // The checks below read the record in memory first: the guard may be replacing the file right now.
        // Without a record in memory no guard runs, so the file can be read then.

        /// <summary>
        /// Starts a boost by hand (without a game, unless one is running). With settingsOnly (a shortcut's
        /// --settings-only) the boost closes no app and stops no service. False when Light Feather is closing.
        /// </summary>
        public bool Enter(bool settingsOnly = false)
        {
            return Queue(() =>
            {
                if (active != null || GamingMode.Current() != null) { log("Gaming mode is already on."); return; }
                this.settingsOnly = settingsOnly;
                var ctx = RunningGame();
                Change(true, ctx);
                // The watcher may not count a game found by hand (an emulator in a window): it follows this very
                // process from now on, so the boost lets go of the game when it closes.
                if (detector != null && ctx.Game != null && active != null) detector.Accept(ctx.Game.Pid, ctx.Game.Created);
            });
        }

        /// <summary>
        /// Ends the boost, also when its record is gone: what this process holds for it still ends. False when Light
        /// Feather is closing.
        /// </summary>
        public bool Exit() { return Queue(() => { if (active != null || GamingMode.Current() != null) Change(false, null); }); }

        /// <summary>Turns Smart Boost on or off. Off also ends a boost it started.</summary>
        public void SetArmed(bool on) { Queue(() => { if (on) Arm(); else Disarm(); }); }

        /// <summary>
        /// Takes away what Light Feather set up for games' next launches (start-up priority, GPU choice, windowed-game
        /// optimizations), after the user turns that option or Smart Boost off; with <paramref name="frameCaps"/>, the
        /// frame rate caps that go with sharpening too, which belong to the crisp picture rather than to that option.
        /// </summary>
        public void RemoveLaunchSettings(bool frameCaps)
        {
            Queue(() => RemoveLaunchSettings(frameCaps, log));
        }

        /// <summary>Takes away every game's launch settings and frame rate cap now (the uninstaller); false if one stays.</summary>
        public static bool RemoveAllLaunchSettings(Action<string> log)
        {
            if (!RemoveLaunchSettings(true, log)) return false;
            var left = GameBook.Load().Games.Where(HasLaunchSettings(true)).ToList();
            foreach (var record in left) log("! Launch settings of " + (record.Title ?? record.Exe) + " stay: they could not be taken away.");
            return left.Count == 0;
        }

        static bool RemoveLaunchSettings(bool frameCaps, Action<string> log)
        {
            var book = GameBook.Load();
            if (book.Unreadable)
            {
                log("! The game list could not be read, so games' launch settings stay as they are.");
                return false;
            }
            foreach (var record in book.Games.Where(HasLaunchSettings(frameCaps)).ToList())
            {
                GameLaunch.Remove(record, book, log);
                GpuChoice.Remove(record, book, log);
                GpuChoice.RemoveWindowedOptimizations(record, book, log);
                if (frameCaps) FrameCap.Remove(record, book, log);
            }
            return true;
        }

        static Func<GameRecord, bool> HasLaunchSettings(bool frameCaps)
        {
            return g => g.LaunchPriority || g.GpuPreferenceSet || g.WindowedOptimizationSet
                || (frameCaps && (g.FrameCap > 0 || g.FrameCapProfile != null));
        }

        /// <summary>
        /// Windows is signing out or shutting down, and nothing would end the boost until Light Feather runs again:
        /// ends it now, reopening no app. Waits at most the given time; false if the boost had not ended by then.
        /// </summary>
        /// <param name="signOut">Only this account is signing out. Another Windows user's boost is then left on: their
        /// game may still be running, and their own Light Feather ends it.</param>
        public bool EndForSession(int timeoutMs, bool signOut)
        {
            var done = new ManualResetEventSlim();
            bool queued = Queue(() =>
            {
                try
                {
                    var snap = active ?? GamingMode.Current();
                    if (snap != null && !(signOut && GamingMode.OtherUser(snap))) Change(false, null, true);
                }
                finally { done.Set(); }
            });
            return queued && done.Wait(timeoutMs);
        }

        /// <summary>Call after the user changes settings.</summary>
        public void SettingsChanged() { Queue(SyncGuard); }

        // ------------------------------------------------------------ Smart Boost

        void Arm()
        {
            if (detector != null) return;
            var timer = Stopwatch.StartNew();
            library = LoadLibrary();
            detector = new GameDetector(library, () => config().PinnedGames, () => config().NotGames, log);
            detector.Started += game => Queue(() => OnStarted(game));
            detector.Changed += game => Queue(() => OnChanged(game));
            detector.Ended += game => Queue(() => OnEnded(game));
            // The game of a boost that is on (Light Feather restarted, or Smart Boost turned on during a boost by hand):
            // the watcher follows that process even where it would not count it on its own (an emulator out of view).
            var snap = active;
            if (snap != null && snap.GamePid != 0) detector.Accept(snap.GamePid, snap.GameCreated);
            detector.Start();
            armed = true;
            log("Smart Boost is on: games are boosted when they start (" + library.Entries.Count + " installed games found in "
                + timer.ElapsedMilliseconds + " ms).");

            // A boost Smart Boost started before Light Feather last closed, for a game that is gone now.
            if (snap != null && snap.Auto)
            {
                staleCheck = new Timer(_ => Queue(() =>
                {
                    var now = active;
                    // Another Windows user's game cannot be seen from this account, so their boost is never stale here.
                    string user = UserHive.Sid();
                    bool theirs = now != null && now.UserSid != null && user != null
                        && !string.Equals(now.UserSid, user, StringComparison.OrdinalIgnoreCase);
                    if (now != null && now.Auto && !theirs && detector != null && detector.Current == null)
                    {
                        // The watcher may not count the game yet (out of view): while the process the boost raised
                        // runs, the boost stays and is checked again later.
                        if (now.GamePid != 0 && ProcessScanner.Scan().Any(p => p.Pid == now.GamePid && p.Created == now.GameCreated))
                        {
                            try { if (staleCheck != null) staleCheck.Change(StaleCheckMs, Timeout.Infinite); }
                            catch (ObjectDisposedException) { }
                            return;
                        }
                        log(now.GameTitle + " is no longer running; ending its boost.");
                        Change(false, null);
                    }
                }), null, StaleCheckMs, Timeout.Infinite);
            }
            Notify();
        }

        void Disarm()
        {
            if (staleCheck != null) { staleCheck.Dispose(); staleCheck = null; }
            if (detector != null)
            {
                detector.Stop();
                detector = null;
            }
            bool was = armed;
            armed = false;
            var snap = active;
            // Another Windows user's boost was not started by this Smart Boost.
            if (snap != null && snap.Auto && !GamingMode.OtherUser(snap)) Change(false, null);
            else
            {
                // A game in a boost started by hand: nothing watches it any more, so its measurement ends here.
                var ctx = context;
                if (ctx != null && ctx.Game != null) StopFrames(ctx.Game);
            }
            if (was) log("Smart Boost is off.");
            Notify();
        }

        static GameLibrary LoadLibrary()
        {
            using (var user = UserHive.Open()) return GameLibrary.Load(user);
        }

        void OnStarted(GameSession game)
        {
            if (!armed) return;
            log("Game detected: " + game.Title + " (" + string.Join(", ", game.Reasons) + ").");
            // Another Windows user's boost is theirs: this game neither joins it nor, when it closes, ends it.
            // With no record in memory the file decides: their boost may have started after this one last read it.
            // No guard runs while there is no record, so the file can be read here.
            if (GamingMode.OtherUser(active ?? GamingMode.Current()))
            {
                log("Another Windows user's boost is on, so " + game.Title + " is not boosted.");
                return;
            }
            if (active == null) settingsOnly = false;   // a boost of its own, with the full settings
            Change(true, new BoostContext { Game = game, Library = library, Auto = true });
        }

        void OnChanged(GameSession game)
        {
            var ctx = context;
            if (ctx == null || ctx.Game == null || !SameGame(ctx.Game, game)) return;
            // A new main process (the game restarted, or a frontend started it again): it is raised too, and the
            // boost's record follows it.
            if (game.Pid != ctx.Game.Pid || game.Created != ctx.Game.Created)
            {
                Change(true, new BoostContext { Game = game, Library = ctx.Library, InUse = ctx.InUse, Auto = ctx.Auto });
                return;
            }
            // New game processes and launchers: the guard reads these to leave them alone.
            var procs = ProcessScanner.Scan();
            context = new BoostContext
            {
                Game = game, Library = ctx.Library, InUse = ctx.InUse, Auto = ctx.Auto,
                Needs = GameNeeds.Build(game, procs, ctx.InUse, ctx.Library, config().Gaming.Close),
            };
            TrackFrames(game);
        }

        void OnEnded(GameSession game)
        {
            var ctx = context;
            if (ctx == null || ctx.Game == null || !SameGame(ctx.Game, game)) return;
            // The record in memory: the guard may be replacing the file right now.
            var snap = active ?? GamingMode.Current();
            if (GamingMode.OtherUser(snap))
            {
                // Another Windows user's boost turned up while this game ran: it is theirs to end. Only this game's
                // measurement stops, and it is not saved as a boosted run.
                try { FrameMeter.Stop(log); } catch { }
                context = null;
                Notify();
                return;
            }
            if (snap == null || snap.Auto)
            {
                log(game.Title + " closed.");
                Change(false, null);
                return;
            }
            // A boost started by hand stays on; only the game's part ends. The record is read once the guard
            // has stopped, so Detach does not save over what the guard wrote last.
            StopFrames(ctx.Game);
            StopGuard();
            var current = GamingMode.Current();
            if (current == null) { Change(false, null); return; }   // the record is gone: end what this process holds
            GamingMode.Detach(current, log);
            // The boost goes on without a game; the guard still needs to know what is in use (a VPN).
            context = new BoostContext { Library = ctx.Library, InUse = ctx.InUse };
            Refresh();
        }

        static bool SameGame(GameSession a, GameSession b)
        {
            return string.Equals(a.ExePath, b.ExePath, StringComparison.OrdinalIgnoreCase) || (a.Pid == b.Pid && a.Created == b.Created);
        }

        /// <summary>A game that is running now, for a boost started by hand.</summary>
        BoostContext RunningGame()
        {
            try
            {
                var lib = library ?? LoadLibrary();
                // The game the watcher follows, which a single look may miss now that Light Feather is in front, but only
                // while its main process runs: in its grace period a session outlives its game.
                var current = detector != null ? detector.Current : null;
                if (current != null && !ProcessScanner.Scan().Any(p => p.Pid == current.Pid && p.Created == current.Created))
                    current = null;
                var game = current ?? GameDetector.FindRunningGame(lib, config().PinnedGames, config().NotGames, null);
                return new BoostContext { Game = game, Library = lib };
            }
            catch (Exception ex)
            {
                log("Could not look for a running game: " + Format.Error(ex));
                return new BoostContext();
            }
        }

        // ------------------------------------------------------------ the change itself

        /// <param name="sessionEnding">Windows is signing out or shutting down: no closed app is reopened.</param>
        void Change(bool enter, BoostContext ctx, bool sessionEnding = false)
        {
            busy = true;
            entering = enter;
            Notify();
            StopGuard();
            try
            {
                var profile = Gaming();
                if (enter)
                {
                    ctx = ctx ?? new BoostContext { Library = library };
                    var previous = context;
                    if (previous != null && previous.Game != null && ctx.Game != null && !SameGame(previous.Game, ctx.Game))
                        StopFrames(previous.Game);
                    // Set before Enter: if it fails part-way, the boost still ends with its game.
                    context = ctx;
                    GamingMode.Enter(profile, log, ctx);
                    if (ctx.Game != null)
                    {
                        StartFrames(ctx.Game);
                        if (ctx.Needs == null)
                            ctx.Needs = GameNeeds.Build(ctx.Game, ProcessScanner.Scan(), ctx.InUse, ctx.Library, config().Gaming.Close);
                    }
                }
                else
                {
                    var ended = context;
                    if (ended != null && ended.Game != null) StopFrames(ended.Game);
                    GamingMode.Exit(profile, log, sessionEnding);
                    context = null;
                    settingsOnly = false;
                    // A process a boost by hand handed over counts as a game only during that boost.
                    if (detector != null) detector.Accept(0, 0);
                }
            }
            finally
            {
                busy = false;
                Refresh();
            }
        }

        /// <summary>The live settings; for a --settings-only boost, without closing apps or stopping services.</summary>
        Profile Gaming()
        {
            if (!settingsOnly) return config().Gaming;
            var profile = Config.Load().Gaming;
            Program.LimitToSettings(profile);
            return profile;
        }

        void Refresh()
        {
            active = GamingMode.Current();
            SyncGuard();
            Notify();
        }

        void SyncGuard()
        {
            var profile = Gaming();
            var snapshot = active;
            // Not over another Windows user's boost: their Light Feather records into it, and these saves would write over that.
            bool wanted = snapshot != null && !busy && !headless && profile.BlockNew && (profile.CloseApps || profile.StopServices)
                && !GamingMode.OtherUser(snapshot);
            if (wanted && guard == null)
            {
                guard = new Guard(profile, snapshot, log, () => SaveForGuard(snapshot), Notify, () => context);
                guard.Start();
                log("Blocking new background apps while the boost is on.");
            }
            else if (!wanted && guard != null) StopGuard();
            else if (guard != null) guard.Update(profile);
            SyncCrisp(profile, snapshot);

            // Light Feather itself must never compete with the game.
            try
            {
                using (var self = Process.GetCurrentProcess())
                    self.PriorityClass = snapshot != null ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
            }
            catch { }
        }

        void StopGuard()
        {
            if (guard == null) return;
            guard.Stop();
            guard = null;
        }

        /// <summary>
        /// Runs the crisp picture's watcher while a boost with a game is on and the option is on. Not over another Windows
        /// user's boost: their screen settings are theirs.
        /// </summary>
        void SyncCrisp(Profile profile, Snapshot snapshot)
        {
            var ctx = context;
            var game = ctx == null ? null : ctx.Game;
            bool wanted = !headless && !busy && snapshot != null && game != null && profile.CrispPicture && !GamingMode.OtherUser(snapshot);
            if (crisp != null && (!wanted || !SameGame(crispGame, game)))
            {
                crisp.Dispose();
                crisp = null;
                crispGame = null;
            }
            if (!wanted || crisp != null) return;
            crispGame = game;
            var book = GameBook.Load();
            bool capped = FrameCap.InPlace(book.Unreadable ? null : book.Find(game.ExePath), game.Created);
            crisp = new CrispWatcher(CrispPids, () => config().Gaming.CrispStrength, () => config().Gaming.CrispSharpen, log,
                game.Title, () => FrameMeter.RecentFps, capped, hz => Queue(() => CapForSharpening(game, hz)));
        }

        /// <summary>Holds a game too fast for free sharpening at 1.5 times the screen's refresh rate from its next launch (FrameCap).</summary>
        void CapForSharpening(GameSession game, int refreshHz)
        {
            var g = config().Gaming;
            if (!g.CrispSharpen || !g.CrispPicture || game == null) return;
            var book = GameBook.Load();
            var record = book.Unreadable ? null : book.Find(game.ExePath);
            if (record != null) FrameCap.Set(record, book, refreshHz, log);
        }

        /// <summary>Takes away the frame rate caps that went with sharpening, after the user turns it or the crisp picture off.</summary>
        public void RemoveFrameCaps()
        {
            Queue(() =>
            {
                var book = GameBook.Load();
                foreach (var record in book.Games.Where(g => g.FrameCap > 0 || g.FrameCapProfile != null).ToList())
                    FrameCap.Remove(record, book, log);
            });
        }

        /// <summary>The boosted game's processes, read on the watcher's thread: the game's list may change meanwhile.</summary>
        ICollection<uint> CrispPids()
        {
            var ctx = context;
            var set = new HashSet<uint>();
            if (ctx == null || ctx.Game == null) return set;
            set.Add(ctx.Game.Pid);
            try { foreach (uint pid in ctx.Game.Members.ToList()) set.Add(pid); }
            catch (InvalidOperationException) { }   // changed while being read: the main process is enough this time
            return set;
        }

        void StopCrisp()
        {
            if (crisp == null) return;
            crisp.Dispose();
            crisp = null;
            crispGame = null;
        }

        /// <summary>
        /// The guard's save, on the guard's thread. A record that is gone was ended by another Light Feather: it is not
        /// written back, the guard's change is refused (a service is then not stopped), and the boost ends here too.
        /// </summary>
        void SaveForGuard(Snapshot snapshot)
        {
            lock (snapshot)
            {
                if (System.IO.File.Exists(Store.ActiveFile))
                {
                    snapshot.Save();
                    return;
                }
            }
            // Ended on the worker: the guard cannot stop itself from inside its own pass.
            Queue(() =>
            {
                if (active == null || System.IO.File.Exists(Store.ActiveFile)) return;
                log("Gaming mode was ended outside this window; it ends here too.");
                Change(false, null);
            });
            throw new InvalidOperationException("the boost's record is gone");
        }

        // ------------------------------------------------------------ frame rate

        static List<int> GamePids(GameSession game)
        {
            var pids = new List<int> { (int)game.Pid };
            foreach (uint pid in game.Members.ToList()) pids.Add((int)pid);
            return pids;
        }

        /// <summary>Measures the game's frame rate while it is boosted. It reads Windows' events and never touches the game.</summary>
        void StartFrames(GameSession game)
        {
            try { FrameMeter.Start(GamePids(game), false, log); }
            catch (Exception ex) { log("Frame rate not measured: " + Format.Error(ex)); }
        }

        /// <summary>The game started or ended processes: count the frames of the ones it has now.</summary>
        void TrackFrames(GameSession game)
        {
            try { FrameMeter.Track(GamePids(game)); }
            catch (Exception ex) { log("Frame rate measurement could not follow " + game.Title + ": " + Format.Error(ex)); }
        }

        /// <summary>Ends the game's measurement and keeps the result with the game.</summary>
        void StopFrames(GameSession game)
        {
            FrameSummary summary;
            try { summary = FrameMeter.Stop(log); }
            catch (Exception ex) { log("Frame rate not measured: " + Format.Error(ex)); return; }
            if (summary == null) return;
            summary.Boosted = true;
            log(game.Title + ": " + summary);
            var book = GameBook.Load();
            var record = book.Find(game.ExePath);
            if (record == null) return;
            if (record.FrameHistory == null) record.FrameHistory = new List<FrameSummary>();
            record.FrameHistory.Add(summary);
            if (record.FrameHistory.Count > FrameHistoryLength)
                record.FrameHistory.RemoveRange(0, record.FrameHistory.Count - FrameHistoryLength);
            book.Save();
        }

        /// <summary>Stops watching and the guard. A boost that is on stays on (and is restored later).</summary>
        public void Dispose()
        {
            Queue(() =>
            {
                if (staleCheck != null) staleCheck.Dispose();
                if (detector != null) detector.Stop();
                detector = null;
                var ctx = context;
                if (ctx != null && ctx.Game != null) StopFrames(ctx.Game);
                // Nothing would turn it off at alt-tab any more.
                StopCrisp();
                bool hadGuard = guard != null;
                StopGuard();
                if (hadGuard) log("Light Feather closed: the boost stays on, but new background apps are no longer blocked.");
            });
            work.CompleteAdding();
            worker.Join(25000);
        }
    }
}
