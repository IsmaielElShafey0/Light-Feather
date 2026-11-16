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
        string lastError;

        public Guard(Profile cfg, Snapshot snap, Action<string> log, Action save, Action changed)
        {
            this.snap = snap;
            this.log = log;
            this.save = save;
            this.changed = changed;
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

        /// <summary>Returns once the guard has really stopped, so nothing reopened afterwards gets blocked.</summary>
        public void Stop()
        {
            stop.Set();
            if (thread != null && thread != Thread.CurrentThread) thread.Join(20000);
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
        }

        void Judge(Proc p)
        {
            if (p.Verdict == Verdict.Protected) return;   // Windows, services, other users
            if (IsFine(p)) { allowed.Add(p.Pid); return; }
            pending[p.Pid] = new Pending
            {
                Proc = p,
                Since = clock.ElapsedMilliseconds,
                Grace = p.ExplicitClose ? ExplicitGraceMs : GraceMs,
            };
        }

        bool IsFine(Proc p)
        {
            if (p.IsKept || gaveUp.Contains(p.Path)) return true;
            return !p.ExplicitClose && StartedByUser(p);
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
            var names = new List<string>();
            var failed = new List<ServiceTweak.Item>();
            var done = ServiceTweak.StopSelected(rules, serviceIgnore, 5, names, failed, null);
            foreach (var item in failed) serviceIgnore.Add(item.Name);
            if (done.Count == 0) return;

            lock (snap)
            {
                foreach (var name in names)
                    if (!snap.StoppedServices.Contains(name, StringComparer.OrdinalIgnoreCase)) snap.StoppedServices.Add(name);
            }
            save();

            foreach (var item in done)
            {
                log(item.Display + " started again; stopped it.");
                if (Strike("service:" + item.Name))
                {
                    serviceIgnore.Add(item.Name);
                    log(item.Display + " keeps restarting; leaving it running until you exit gaming mode.");
                }
            }
            changed();
        }
    }
}
