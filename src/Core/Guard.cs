using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace LightFeather
{
    /// <summary>
    /// Runs while gaming mode is on. Ends apps that start by themselves in the background and
    /// stops paused services that come back. Anything the user opens is left alone: apps started
    /// from the desktop, Start menu, taskbar or Task Manager, from an app that is already running,
    /// or that show a window of their own.
    /// </summary>
    internal sealed class Guard
    {
        const int TickMs = 2000;
        /// <summary>How long a new app gets to show a window before it counts as a background start.</summary>
        const int GraceMs = 8000;
        /// <summary>Apps the user chose to always close get no such chance.</summary>
        const int ExplicitGraceMs = 1500;
        const int ServiceEveryTicks = 10;
        /// <summary>How often held-back apps are checked for having raised their own priority again.</summary>
        const int ReassertEveryTicks = 5;
        /// <summary>Something that restarts this often is left alone rather than fought all session.</summary>
        const int GiveUpAfter = 3;
        const int SameWaveMs = 15000;

        static readonly HashSet<string> UserLaunchers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer.exe", "taskmgr.exe",
        };
        static readonly string SystemApps = ProcessScanner.WinDir + @"SystemApps\";

        sealed class Pending
        {
            public Proc Proc;
            public long Since;
            public int Grace;
        }

        readonly Snapshot snap;
        readonly Action<string> log;
        readonly Action save, changed;
        /// <summary>The game being boosted and what it needs; null or empty without a game.</summary>
        readonly Func<BoostContext> context;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly Stopwatch clock = Stopwatch.StartNew();
        Thread thread;

        volatile Rules rules;
        volatile bool watchApps, watchServices, rulesChanged;

        // Everything below belongs to the guard thread.
        readonly Dictionary<uint, Proc> table = new Dictionary<uint, Proc>();
        readonly HashSet<uint> allowed = new HashSet<uint>();
        readonly Dictionary<uint, Pending> pending = new Dictionary<uint, Pending>();
        readonly Dictionary<string, int> strikes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, long> lastStrike = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> gaveUp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> serviceIgnore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>What the last service review kept from stopping; null before the first review.</summary>
        HashSet<string> keptLast;
        string lastError;

        public Guard(Profile cfg, Snapshot snap, Action<string> log, Action save, Action changed, Func<BoostContext> context = null)
        {
            this.snap = snap;
            this.log = log;
            this.save = save;
            this.changed = changed;
            this.context = context;
            Update(cfg);
        }

        /// <summary>Call after the user changes settings; safe from any thread.</summary>
        public void Update(Profile cfg)
        {
            rules = Rules.From(cfg);
            watchApps = cfg.CloseApps;
            watchServices = cfg.StopServices;
            rulesChanged = true;
        }

        public void Start()
        {
            thread = new Thread(Run) { IsBackground = true, Name = "Light Feather guard", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        /// <summary>
        /// Returns once the guard has really stopped, so nothing reopened afterwards gets blocked and nothing it
        /// saves lands after the boost's record has changed. Every pass is bounded, so there is no time limit.
        /// </summary>
        public void Stop()
        {
            stop.Set();
            if (thread != null && thread != Thread.CurrentThread) thread.Join();
        }

        void Run()
        {
            try
            {
                // Whatever is running now was either kept or survived entry: it and its helpers are fine.
                foreach (var p in ProcessScanner.Scan()) table[p.Pid] = p;
                ProcessScanner.Classify(new List<Proc>(table.Values), rules);
                foreach (var p in table.Values)
                    if (p.Verdict != Verdict.Protected) allowed.Add(p.Pid);
                rulesChanged = false;
            }
            catch (Exception ex) { Report(ex); }

            int tick = 0;
            while (!stop.WaitOne(TickMs))
            {
                tick++;
                try
                {
                    if (watchApps) ReviewApps();
                    if (watchServices && tick % ServiceEveryTicks == 0) ReviewServices();
                    if (tick % ReassertEveryTicks == 0) ReassertHeldBack();
                }
                catch (Exception ex) { Report(ex); }
            }
        }

        void Report(Exception ex)
        {
            string message = Format.Error(ex);
            if (message == lastError) return;
            lastError = message;
            log("Background blocking hit a problem: " + message);
        }

        // ------------------------------------------------------------ apps

        void ReviewApps()
        {
            var live = new HashSet<uint>();
            List<Proc> fresh = null;
            foreach (var raw in ProcessScanner.Raw())
            {
                live.Add(raw.Pid);
                Proc known;
                if (table.TryGetValue(raw.Pid, out known))
                {
                    if (known.ParentPid == raw.ParentPid && string.Equals(known.Name, raw.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    Forget(raw.Pid);   // the PID was reused by a different program
                }
                ProcessScanner.Fill(raw);
                table[raw.Pid] = raw;
                if (fresh == null) fresh = new List<Proc>();
                fresh.Add(raw);
            }

            if (table.Count != live.Count)
                foreach (uint pid in table.Keys.Where(k => !live.Contains(k)).ToList()) Forget(pid);

            if (fresh != null || rulesChanged)
            {
                rulesChanged = false;
                ProcessScanner.Classify(new List<Proc>(table.Values), rules);
            }
            if (fresh != null)
                foreach (var p in fresh) Judge(p);

            ReviewPending();
        }

        void Forget(uint pid)
        {
            table.Remove(pid);
            allowed.Remove(pid);
            pending.Remove(pid);
            watchWindow.Remove(pid);
        }

        // ------------------------------------------------------------ children of held-back apps

        /// <summary>
        /// A process started by a held-back app inherits its idle priority. When it turns out to be something
        /// the user opened (it shows a window, like a browser opened from a link), it gets normal priority back.
        /// </summary>
        readonly Dictionary<uint, Pending> watchWindow = new Dictionary<uint, Pending>();
        const int WatchWindowMs = 30000;

        bool HeldBack(uint pid)
        {
            Proc parent;
            if (!table.TryGetValue(pid, out parent)) return false;
            lock (snap) return snap.Treated.Any(t => !t.Game && t.Pid == pid && t.Created == parent.Created);
        }

        void ReviewWatched(Dictionary<uint, List<IntPtr>> windows)
        {
            if (watchWindow.Count == 0) return;
            if (windows == null) windows = ProcessScanner.VisibleWindows();
            foreach (var entry in watchWindow.Values.ToList())
            {
                var p = entry.Proc;
                if (windows.ContainsKey(p.Pid))
                {
                    watchWindow.Remove(p.Pid);
                    if (Throttle.Normalise(p, LeaveAlone)) log(p.Name + " was opened from a held-back app; it runs at normal priority.");
                }
                else if (clock.ElapsedMilliseconds - entry.Since > WatchWindowMs) watchWindow.Remove(p.Pid);
            }
        }

        /// <summary>
        /// The game and its processes, anything that may be a game or anti-cheat (a second game opened from a browser),
        /// and programs idle on purpose: not opened for changes.
        /// </summary>
        bool LeaveAlone(Proc p)
        {
            var ctx = context == null ? null : context();
            var game = ctx == null ? null : ctx.Game;
            // A Java runtime's exe (Minecraft's) also runs other programs: there only the game's own processes count.
            if (game != null && (game.Pid == p.Pid || game.Members.Contains(p.Pid)
                || (!GameKnowledge.SharedRuntime(game.ExePath)
                    && string.Equals(game.ExePath, p.Path, StringComparison.OrdinalIgnoreCase)))) return true;
            bool boosted;
            lock (snap) boosted = GamingMode.IsGame(snap, p);
            return boosted || GamingMode.IdleByDesign(p.Name, p.Path) || Throttle.MayBeGame(p);
        }

        readonly HashSet<uint> reasserted = new HashSet<uint>();
        /// <summary>
        /// Held-back apps found ended: never opened again, as their PIDs may be reused. Their records stay in the
        /// journal, which the exit needs to find the idle children they left.
        /// </summary>
        readonly HashSet<TreatedProcess> gone = new HashSet<TreatedProcess>();

        /// <summary>
        /// Held-back apps that raised their own priority since go back to efficiency mode. The app in front is
        /// left as it is, with every process of the same exe (a browser's tabs and GPU process): the user
        /// switched to it.
        /// </summary>
        void ReassertHeldBack()
        {
            // The boost was ended elsewhere (another Light Feather): its apps are no longer held back.
            if (!System.IO.File.Exists(Store.ActiveFile)) return;
            List<TreatedProcess> held;
            lock (snap) held = snap.Treated.Where(t => !t.Game && t.Applied && !gone.Contains(t)).ToList();
            if (held.Count == 0) return;
            uint front = 0;
            IntPtr window = Native.GetForegroundWindow();
            if (window != IntPtr.Zero) Native.GetWindowThreadProcessId(window, out front);
            string frontName = FrontName(front);
            foreach (var t in held)
            {
                if (t.Pid == front || (frontName != null && string.Equals(t.Name, frontName, StringComparison.OrdinalIgnoreCase))) continue;
                bool ended;
                bool changed = Throttle.Reassert(t, out ended);
                if (ended) gone.Add(t);
                if (!changed || !reasserted.Add(t.Pid)) continue;
                log(t.Name + " raised its own priority again; it is held back again.");
            }
        }

        /// <summary>
        /// The exe name of the app in front, read from the process itself because the table is not kept up
        /// to date when apps are not watched. Null for the game: a held-back app that shares its exe name
        /// is not one the user switched to.
        /// </summary>
        string FrontName(uint front)
        {
            if (front == 0) return null;
            var ctx = context == null ? null : context();
            if (ctx != null && ctx.Game != null && (ctx.Game.Pid == front || ctx.Game.Members.Contains(front))) return null;
            var p = new Proc { Pid = front };
            ProcessScanner.Fill(p);
            return p.Path == null ? null : System.IO.Path.GetFileName(p.Path);
        }

        void Judge(Proc p)
        {
            if (p.Verdict == Verdict.Protected) return;   // Windows, services, other users
            if (IsFine(p))
            {
                allowed.Add(p.Pid);
                if (HeldBack(p.ParentPid)) watchWindow[p.Pid] = new Pending { Proc = p, Since = clock.ElapsedMilliseconds };
                return;
            }
            pending[p.Pid] = new Pending
            {
                Proc = p,
                Since = clock.ElapsedMilliseconds,
                Grace = p.ExplicitClose ? ExplicitGraceMs : GraceMs,
            };
        }

        bool IsFine(Proc p)
        {
            if (p.IsKept || gaveUp.Contains(p.Path) || NeededByGame(p)) return true;
            // What a boost never closes when it starts (Planner.KeepReason) is not ended when it starts later either,
            // Close list or not: backup and accessibility tools, password managers, remote-access hosts, input
            // methods, and programs that run as administrator (installers, updaters) or that Windows protects.
            // One that cannot be opened has usually just exited: it must not vouch for what it started.
            string why;
            if (SafetyNet.Essential(p) != null || (SafetyNet.HandsOff(p.Pid, out why) && why != SafetyNet.CannotInspect)) return true;
            return !p.ExplicitClose && StartedByUser(p);
        }

        /// <summary>Started by the game or its launcher, or something the game needs (anti-cheat, overlay, its platform).</summary>
        bool NeededByGame(Proc p)
        {
            if (GameKnowledge.IsAntiCheat(p.Name, p.Path)) return true;
            var ctx = context == null ? null : context();
            if (ctx == null || ctx.Game == null) return false;
            if (ctx.Game.Members.Contains(p.Pid) || ctx.Game.Ancestors.Contains(p.Pid)) return true;
            if (ctx.Needs != null && ctx.Needs.Has(p)) return true;
            var parent = ParentOf(p);
            // An app on the Close list started by an overlay or companion app kept only for comfort: the Close list
            // wins, as in the plan.
            return parent != null && (parent.Pid == ctx.Game.Pid || ctx.Game.Members.Contains(parent.Pid)
                || (ctx.Needs != null && ctx.Needs.Has(parent.Pid, parent.Created)
                    && !(p.ExplicitClose && ctx.Needs.Optional.Contains(parent.Pid))));
        }

        Proc ParentOf(Proc p)
        {
            Proc parent;
            if (!table.TryGetValue(p.ParentPid, out parent) || parent == p) return null;
            if (parent.Created != 0 && p.Created != 0 && parent.Created > p.Created) return null;   // reused PID
            return parent;
        }

        /// <summary>
        /// True when the app was opened from the desktop, Start menu, taskbar, search or Task Manager,
        /// or by something that is already allowed to run — looking through command hosts in between.
        /// </summary>
        bool StartedByUser(Proc p)
        {
            var current = p;
            for (int depth = 0; depth < 8; depth++)
            {
                var parent = ParentOf(current);
                if (parent == null) return false;
                if (parent.Pid == ProcessScanner.Self || allowed.Contains(parent.Pid)) return true;
                if (parent.Verdict != Verdict.Protected || parent.Session != ProcessScanner.MySession || parent.Path == null) return false;
                if (UserLaunchers.Contains(parent.Name)) return true;
                if (parent.Path.StartsWith(SystemApps, StringComparison.OrdinalIgnoreCase)) return true;
                if (!ProcessScanner.PassThrough.Contains(parent.Name)) return false;
                current = parent;
            }
            return false;
        }

        void ReviewPending()
        {
            if (watchWindow.Count > 0) ReviewWatched(null);
            if (pending.Count == 0) return;
            Dictionary<uint, List<IntPtr>> windows = null;
            List<Proc> blocked = null;

            foreach (var entry in pending.Values.ToList())
            {
                var p = entry.Proc;
                if (IsFine(p))
                {
                    allowed.Add(p.Pid);
                    pending.Remove(p.Pid);
                    continue;
                }
                if (!p.ExplicitClose)
                {
                    if (windows == null) windows = ProcessScanner.VisibleWindows();
                    if (windows.ContainsKey(p.Pid))
                    {
                        allowed.Add(p.Pid);
                        pending.Remove(p.Pid);
                        log(p.Name + " opened a window on its own; left running.");
                        continue;
                    }
                }
                if (clock.ElapsedMilliseconds - entry.Since < entry.Grace) continue;

                pending.Remove(p.Pid);
                int error;
                var result = ProcessScanner.Kill(p, out error);
                if (result == KillResult.Failed)
                {
                    allowed.Add(p.Pid);   // do not retry every two seconds
                    log("Could not block " + p.Name + (error == 5 ? " (access denied)." : " (error " + error + ")."));
                }
                else if (result == KillResult.Killed)
                {
                    if (blocked == null) blocked = new List<Proc>();
                    blocked.Add(p);
                }
            }

            if (blocked == null) return;
            foreach (var group in blocked.GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase))
            {
                var first = group.First();
                var parent = ParentOf(first);
                int count = group.Count();
                log("Blocked " + first.Name + (count > 1 ? " ×" + count : "") + ", started in the background by "
                    + (parent != null ? parent.Name : "a program that has already exited") + ".");
                if (Strike(group.Key))
                {
                    gaveUp.Add(group.Key);
                    log(first.Name + " keeps coming back; leaving it alone until you exit gaming mode.");
                }
            }
            lock (snap) snap.Blocked += blocked.Count;
            save();
            changed();
        }

        /// <summary>Counts one restart wave; true once the limit is reached.</summary>
        bool Strike(string key)
        {
            long now = clock.ElapsedMilliseconds, last;
            if (lastStrike.TryGetValue(key, out last) && now - last < SameWaveMs) return false;   // same wave as before
            lastStrike[key] = now;
            int count;
            strikes.TryGetValue(key, out count);
            strikes[key] = ++count;
            return count >= GiveUpAfter;
        }

        // ------------------------------------------------------------ services

        void ReviewServices()
        {
            // What the boost keeps running is worked out again each time: an install or a print job may have
            // started since. The reasons were logged when the boost began, so they are not repeated here.
            var ctx = context == null ? null : context();
            var keep = ServiceRules.Exceptions(ctx == null ? null : ctx.Needs, ProcessScanner.Raw(),
                ctx == null ? null : ctx.InUse, _ => { });
            keep.UnionWith(serviceIgnore);

            var names = new List<string>();
            var failed = new List<ServiceTweak.Item>();
            // What the boost stopped before this review: one of these that runs again has restarted.
            HashSet<string> stoppedBefore;
            lock (snap) stoppedBefore = new HashSet<string>(snap.StoppedServices, StringComparer.OrdinalIgnoreCase);
            // Each service is journaled before it is stopped, and every stop has finished when this returns.
            var done = ServiceTweak.StopSelected(rules, keep, 5, names, failed, null, RecordStop);
            bool any;
            lock (names) any = names.Count > 0;
            lock (failed) foreach (var item in failed) serviceIgnore.Add(item.Name);

            foreach (var item in done)
            {
                // Kept by the last review (its VM ran, a document waited to print) and never stopped before: a
                // release, not a restart. One kept only because it had just started again still counts as a restart.
                if (keptLast != null && keptLast.Contains(item.Name) && !stoppedBefore.Contains(item.Name))
                {
                    log(item.Display + " is no longer needed; stopped it.");
                    continue;
                }
                log(item.Display + " started again; stopped it.");
                if (Strike("service:" + item.Name))
                {
                    serviceIgnore.Add(item.Name);
                    log(item.Display + " keeps restarting; leaving it running until you exit gaming mode.");
                }
            }
            keptLast = keep;
            if (any) changed();
        }

        /// <summary>Adds a service to the record and saves it before the guard stops it; the stops run in parallel.</summary>
        void RecordStop(string name)
        {
            lock (snap)
            {
                if (!snap.StoppedServices.Contains(name, StringComparer.OrdinalIgnoreCase)) snap.StoppedServices.Add(name);
                save();
            }
        }
    }
}
