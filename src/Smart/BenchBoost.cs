using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LightFeather
{
    /// <summary>
    /// FrameBench's view of Smart Boost: the same planner and treatments, applied only to processes the
    /// benchmark started, so it can measure the product without touching anything else on the machine.
    /// --bench-boost --game PID --scope "PID,PID" [--needed "PID,PID"] [--limit-only] [--state FILE] [--out FILE]
    /// Nothing is journaled: FrameBench ends every process it started after each run. With --state, what was changed is
    /// written to FILE, and --bench-undo --state FILE puts it back with the same code a boost's end uses, so a test can
    /// switch the boost on and off on a game that keeps running. --out FILE gets the summary line too: without admin
    /// rights Light Feather's log cannot be written.
    /// </summary>
    internal static class BenchBoost
    {
        public static int Run(string[] args, Func<string[], string, string> after)
        {
            try
            {
                uint game;
                if (!uint.TryParse(after(args, "--game"), out game)) return Fail("--game PID is required");
                var scope = Pids(after(args, "--scope"));
                var needed = Pids(after(args, "--needed"));
                bool limitOnly = args.Any(a => string.Equals(a, "--limit-only", StringComparison.OrdinalIgnoreCase));

                var procs = ProcessScanner.Scan().Where(p => p.Pid == game || scope.Contains(p.Pid) || needed.Contains(p.Pid)).ToList();
                var main = procs.FirstOrDefault(p => p.Pid == game);
                if (main == null) return Fail("the game process " + game + " is not running");
                // Everything here belongs to FrameBench, so the scope counts as ordinary background apps.
                foreach (var p in procs) p.Verdict = Verdict.Close;

                var session = new GameSession
                {
                    Pid = game, Created = main.Created, ExePath = main.Path, Title = Path.GetFileNameWithoutExtension(main.Name),
                    Root = main.Path == null ? null : Path.GetDirectoryName(main.Path), StartedUtc = DateTime.UtcNow,
                };
                session.Members.Add(game);
                var needs = new Needs();
                foreach (var pid in needed) needs.Pids[pid] = "needed (FrameBench)";

                var cfg = new Profile { CloseApps = !limitOnly, ReopenOnExit = false, ForceClose = true };
                var plan = Planner.Make(procs, cfg, session, needs, new InUseReport());
                var snap = new Snapshot();   // never saved

                var close = plan.Of(Treatment.Close).Select(d => d.Proc).ToList();
                var survivors = close.Count > 0 ? Closer.Close(close, snap, cfg, Console.WriteLine) : new List<Proc>();
                int limited = 0;
                foreach (var treated in plan.Of(Treatment.Limit).Select(d => Throttle.Limit(d.Proc, d.Level))
                    .Concat(survivors.Select(p => Throttle.Limit(p, LimitLevel.Strong))))
                {
                    if (treated == null) continue;
                    snap.Treated.Add(treated);
                    limited++;
                }
                var raised = Throttle.BoostGame(main);
                if (raised != null) snap.Treated.Add(raised);

                string kept = string.Join(", ", plan.Decisions.Where(d => d.Treatment == Treatment.Keep && !d.Game)
                    .Select(d => d.Proc.Name + " " + d.Proc.Pid + " (" + d.Reason + ")"));
                Report(args, after, "FrameBench boost: closed " + snap.ClosedCount + ", held back " + limited + ", game "
                    + (raised != null && raised.PrioritySet != 0 ? "raised" : "unchanged") + " (" + Throttle.DescribeBackgroundCores() + ")."
                    + (kept.Length > 0 ? " Kept: " + kept + "." : ""));
                string state = after(args, "--state");
                if (state != null) Store.Save(Path.GetFullPath(state), snap);
                return 0;
            }
            catch (Exception ex) { return Fail(Format.Error(ex)); }
        }

        /// <summary>--bench-undo --state FILE: puts back what a --bench-boost with that state file changed.</summary>
        public static int Undo(string[] args, Func<string[], string, string> after)
        {
            try
            {
                string state = after(args, "--state");
                if (state == null) return Fail("--state FILE is required");
                var snap = Store.Load<Snapshot>(Path.GetFullPath(state));
                if (snap == null) return Fail("no boost state in " + state);
                int undone = 0;
                foreach (var t in snap.Treated)
                    try { if (Throttle.Undo(t)) undone++; }
                    catch { }
                File.Delete(Path.GetFullPath(state));
                Report(args, after, "FrameBench boost undone: " + undone + " of " + snap.Treated.Count + " processes put back.");
                return 0;
            }
            catch (Exception ex) { return Fail(Format.Error(ex)); }
        }

        static void Report(string[] args, Func<string[], string, string> after, string message)
        {
            Log.Write(message);
            string file = after(args, "--out");
            if (file == null) return;
            try { File.AppendAllText(Path.GetFullPath(file), DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + Environment.NewLine); }
            catch { }
        }

        static HashSet<uint> Pids(string text)
        {
            var set = new HashSet<uint>();
            if (string.IsNullOrEmpty(text)) return set;
            foreach (var part in text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                uint pid;
                if (uint.TryParse(part, out pid)) set.Add(pid);
            }
            return set;
        }

        static int Fail(string message)
        {
            Log.Write("FrameBench boost failed: " + message);
            return 2;
        }
    }
}
