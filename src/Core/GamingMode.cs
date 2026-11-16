using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LightFeather
{
    /// <summary>
    /// Turns gaming mode on and off. Everything it changes is written to a snapshot file first,
    /// so Windows can be put back even after a crash or a restart.
    /// </summary>
    internal static class GamingMode
    {
        public static Snapshot Current() { return Store.Load<Snapshot>(Store.ActiveFile); }

        public static void Enter(Profile cfg, Action<string> log)
        {
            if (Current() != null) { log("Gaming mode is already on."); return; }

            var timer = Stopwatch.StartNew();
            var snap = new Snapshot
            {
                EnteredUtc = DateTime.UtcNow.ToString("o"),
                SessionStamp = ProcessScanner.SessionStamp(),
                AvailBefore = MemoryTweak.Available(),
            };
            snap.Save();
            log("Entering gaming mode…");

            if (cfg.HighPerformancePower) Step("Power plan", snap, log, () => PowerTweak.Apply(snap, log));
            if (cfg.GameTweaks) Step("Game settings", snap, log, () => RegistryTweak.ApplyGame(snap, log));
            if (cfg.DisableEffects) Step("Visual effects", snap, log, () => VisualTweak.DisableEffects(snap, log));
            if (cfg.HideWallpaper) Step("Wallpaper", snap, log, () => VisualTweak.HideWallpaper(snap, log));
            if (cfg.CloseApps) Step("Background apps", snap, log, () => AppCloser.Run(cfg, snap, log));
            if (cfg.StopServices) Step("Services", snap, log, () => ServiceTweak.Stop(cfg, snap, log));
            if (cfg.CloseShell) Step("Windows shell", snap, log, () => ShellTweak.Close(snap, log));
            if (cfg.FreeMemory) Step("Memory", snap, log, () => MemoryTweak.Trim(cfg, log));

            Thread.Sleep(500);
            snap.AvailAfter = MemoryTweak.Available();
            snap.Save();
            log("Gaming mode is on (" + timer.Elapsed.TotalSeconds.ToString("0.0") + " s). Free memory: "
                + Format.Bytes(snap.AvailBefore) + " → " + Format.Bytes(snap.AvailAfter) + ".");
        }

        public static void Exit(Profile cfg, Action<string> log)
        {
            var snap = Current();
            if (snap == null)
            {
                try { File.Delete(Store.ActiveFile); } catch { }
                log("Gaming mode is not on.");
                return;
            }

            log("Restoring Windows…");
            // The instant steps go first so the desktop looks normal while services take their time.
            Step("Windows shell", null, log, () => ShellTweak.Restore(snap, log));
            Step("Power plan", null, log, () => PowerTweak.Restore(snap, log));
            Step("Visual settings", null, log, () => VisualTweak.Restore(snap, log));
            Step("Services", null, log, () => ServiceTweak.Start(snap, log));
            if (cfg.ReopenOnExit) Step("Apps", null, log, () => AppCloser.Reopen(snap, log));

            try { File.Delete(Store.ActiveFile); }
            catch (Exception ex) { log("Could not clear the gaming-mode state: " + ex.Message); }
            log("Windows is back to normal.");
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
        public static string DryRun(Profile cfg)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Light Feather — gaming mode dry run. Nothing was changed.");
            sb.AppendLine("Running as administrator: " + (Program.Elevated ? "yes" : "no (some processes may be hidden)"));
            sb.AppendLine("Gaming mode currently on: " + (Current() != null ? "yes" : "no"));
            sb.AppendLine();

            var rules = Rules.From(cfg);
            var procs = ProcessScanner.Scan();
            ProcessScanner.Classify(procs, rules);

            var closing = procs.Where(p => p.Verdict == Verdict.Close).ToList();
            sb.AppendLine("WOULD CLOSE: " + closing.Count + " processes, about " + Format.Bytes(closing.Sum(p => p.WorkingSet)));
            foreach (var g in closing.GroupBy(p => p.Name.ToLowerInvariant()).OrderByDescending(g => g.Sum(p => p.WorkingSet)))
                sb.AppendLine(string.Format("  {0,-38} x{1,-3} {2,8}   {3}", g.First().Name, g.Count(),
                    Format.Bytes(g.Sum(p => p.WorkingSet)), g.First().Path));
            sb.AppendLine();

            var kept = procs.Where(p => p.IsKept).ToList();
            sb.AppendLine("WOULD KEEP: " + kept.Count + " processes");
            foreach (var g in kept.GroupBy(p => p.Name.ToLowerInvariant()).OrderBy(g => g.Key))
                sb.AppendLine(string.Format("  {0,-38} x{1,-3} {2,-12} {3}", g.First().Name, g.Count(),
                    g.First().Verdict + (g.First().KeptBy != null ? " of " + g.First().KeptBy : ""), g.First().Path));
            sb.AppendLine();

            sb.AppendLine("LEFT ALONE (Windows, services, other sessions): " + procs.Count(p => p.Verdict == Verdict.Protected) + " processes");
            sb.AppendLine();

            var services = ServiceTweak.List(rules);
            var stopping = services.Where(s => s.WillStop && s.Running).ToList();
            sb.AppendLine("WOULD STOP: " + stopping.Count + " services");
            foreach (var s in stopping) sb.AppendLine(string.Format("  {0,-34} {1}", s.Name, s.Display));
            sb.AppendLine();
            sb.AppendLine("OTHER RUNNING ADD-ON SERVICES (kept unless you untick them):");
            foreach (var s in services.Where(s => !s.Curated && !s.WillStop))
                sb.AppendLine(string.Format("  {0,-34} {1}", s.Name, s.Display));
            sb.AppendLine();

            sb.AppendLine("Power plan now: " + PowerTweak.Describe());
            string wallpaper = VisualTweak.CurrentWallpaper();
            sb.AppendLine("Wallpaper now: " + (string.IsNullOrEmpty(wallpaper) ? "(none)" : wallpaper));
            sb.AppendLine("Windows shell running: " + ShellTweak.Running);
            sb.AppendLine("Free memory now: " + Format.Bytes(MemoryTweak.Available()));
            return sb.ToString();
        }
    }
}
