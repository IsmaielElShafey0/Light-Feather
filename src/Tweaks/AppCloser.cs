using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace LightFeather
{
    /// <summary>Closes background apps on entry and reopens them on exit.</summary>
    internal static class AppCloser
    {
        const int PoliteWaitMs = 4000;

        public static void Run(Profile cfg, Snapshot snap, Action<string> log)
        {
            var procs = ProcessScanner.Scan();
            ProcessScanner.Classify(procs, Rules.From(cfg));
            var targets = procs.Where(p => p.Verdict == Verdict.Close).ToList();
            if (targets.Count == 0) { log("No background apps to close."); return; }

            if (cfg.ReopenOnExit) RememberForReopen(targets, snap);
            snap.Save();

            // 1) Ask windowed apps to close, so they can save state or prompt.
            var windows = ProcessScanner.VisibleWindows();
            var asked = targets.Where(t => windows.ContainsKey(t.Pid)).ToList();
            foreach (var t in asked)
                foreach (var hwnd in windows[t.Pid])
                    Native.PostMessage(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

            if (asked.Count > 0)
            {
                var timer = Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < PoliteWaitMs)
                {
                    Thread.Sleep(200);
                    var now = ProcessScanner.VisibleWindows();
                    if (!asked.Any(t => now.ContainsKey(t.Pid))) break;
                }
            }

            // 2) End everything that is left. An app still showing a window is probably asking to save.
            var stillVisible = ProcessScanner.VisibleWindows();
            int closed = 0, failed = 0;
            long bytes = 0;
            var leftOpen = new List<string>();
            foreach (var t in targets)
            {
                if (!cfg.ForceClose && stillVisible.ContainsKey(t.Pid))
                {
                    if (!leftOpen.Contains(t.Name, StringComparer.OrdinalIgnoreCase)) leftOpen.Add(t.Name);
                    continue;
                }
                int error;
                var result = ProcessScanner.Kill(t, out error);
                if (result == KillResult.Failed)
                {
                    failed++;
                    log("  Could not close " + t.Name + (error == 5 ? " (access denied)" : " (error " + error + ")"));
                }
                else
                {
                    closed++;
                    bytes += t.WorkingSet;
                }
            }

            snap.ClosedCount = closed;
            snap.LeftOpen = leftOpen.Count;
            log("Closed " + closed + " background processes (about " + Format.Bytes(bytes) + ")."
                + (failed > 0 ? " " + failed + " could not be closed." : ""));
            if (leftOpen.Count > 0)
                log("Left open, they may have unsaved work: " + string.Join(", ", leftOpen));
        }

        internal static void RememberForReopen(List<Proc> targets, Snapshot snap)
        {
            var byPid = targets.ToDictionary(t => t.Pid);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string temp = Path.GetTempPath();
            foreach (var t in targets)
            {
                // Only the app itself, not the helper processes it started.
                Proc parent;
                if (byPid.TryGetValue(t.ParentPid, out parent) && parent != t && parent.Created <= t.Created) continue;
                if (t.Path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0) continue; // Store apps cannot be started by path
                if (t.Path.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) continue;               // installers, one-off tools

                // An app that registered with Windows to be restarted after updates says how to reopen it. Reading that
                // needs a memory-read handle, which anti-cheat watches for, so a game is reopened from its command line.
                string restart = MayBeGame(t) ? null : Closer.RestartArguments(t.Pid);
                string command = restart != null ? "\"" + t.Path + "\" " + restart : ProcessScanner.CommandLine(t.Pid);
                if (string.IsNullOrWhiteSpace(command)) command = "\"" + t.Path + "\"";
                if (command.IndexOf("--type=", StringComparison.OrdinalIgnoreCase) >= 0) continue;       // orphaned browser helper
                // Every account on the PC can read the record: a sign-in token on the command line (a Minecraft client's
                // --accessToken) must not reach it, so such an app is not reopened.
                if (command.IndexOf("--accessToken", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (seen.Add(command)) snap.ClosedApps.Add(new ClosedApp { Path = t.Path, CommandLine = command });
            }
        }

        /// <summary>
        /// A game or anti-cheat, judged by its folder (a game library or gaming path, or anti-cheat files next to the
        /// exe) and name. Cheap string checks first; the folder check costs a few File.Exists calls.
        /// </summary>
        static bool MayBeGame(Proc t)
        {
            return GameKnowledge.InLibrary(t.Path.ToLowerInvariant()) || Defaults.IsGaming(t.Name, t.Path)
                || GameKnowledge.IsAntiCheat(t.Name, t.Path) || GameKnowledge.AntiCheatsFor(null, t.Path, false).Count > 0;
        }

        public static void Reopen(Snapshot snap, Action<string> log)
        {
            if (snap.ClosedApps.Count == 0) return;
            if (snap.SessionStamp != ProcessScanner.SessionStamp())
            {
                log("You signed out or restarted since gaming mode began, so apps are not reopened.");
                return;
            }

            var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in ProcessScanner.Scan())
                if (p.Path != null) running.Add(p.Path);

            int started = 0;
            foreach (var app in snap.ClosedApps)
            {
                if (running.Contains(app.Path) || !File.Exists(app.Path)) continue;
                if (Deelevate.Launch(app.CommandLine, Path.GetDirectoryName(app.Path), log)) started++;
                Thread.Sleep(120);
            }
            log("Reopened " + started + " apps.");
        }
    }

    internal static class Format
    {
        public static string Bytes(long bytes)
        {
            if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.0") + " GB";
            return (bytes / (double)(1L << 20)).ToString("0") + " MB";
        }

        public static string Error(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return ex.Message;
        }
    }
}
