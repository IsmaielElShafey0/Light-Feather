using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LightFeather
{
    /// <summary>
    /// For development: tries one part of the boost on its own, without a boost and without closing anything.
    /// <list type="bullet">
    /// <item>--crisp-test screens|live --out FILE [--exe PATH] [--strength 1-3] [--sharpen] [--capped] [--state FILE]
    /// [--seconds N]: live runs the crisp picture's watcher on the game's processes and keeps the screen's journal in
    /// --state. With administrator rights it measures the game's frame rate for the sharpening's guard, in a trace
    /// session of its own, so a --frame-test can run beside it; --capped tells the guard that Light Feather's NVIDIA cap
    /// was in place when the game started. The cap the guard asks for is only reported, not set.</item>
    /// <item>--net-test mark|unmark|cap|uncap|share|clean|list --out FILE [--exe PATH] [--exe2 PATH]: the network priority's QoS policies
    /// (admin): the game's mark, and the upload cap of an app held back; share caps --exe and --exe2 together, then --exe
    /// alone, then neither, listing the policies after each (the shared budget); clean removes every Light Feather policy,
    /// as Exit does when the journal was lost.</item>
    /// <item>--laptop-test read|cycle --out FILE [--seconds N]: reads the laptop's thermal mode; cycle turns G-Mode on for
    /// N seconds and back (admin).</item>
    /// <item>--frame-cap show|cycle --exe PATH --out FILE [--hz N] [--release FILE] [--seconds N]: the NVIDIA frame rate
    /// cap that goes with sharpening; cycle sets it as a boost would, then takes it away when the release file appears.</item>
    /// <item>--sharpen-test --exe PATH --out FILE [--strength 1-3] [--seconds N] [--snapshot DIR]: runs the crisp picture's
    /// sharpening over the game's window for N seconds and reports frames, GPU time and delay; --snapshot saves one frame
    /// before and after sharpening. The LF_SHARPEN_EXP environment variable runs a variant to measure the parts' costs
    /// (copy, passthru, hidden, opaque: see Sharpener).</item>
    /// </list>
    /// </summary>
    internal static class DevTest
    {
        public static int Run(string[] args, Func<string[], string, string> after)
        {
            var report = new StringBuilder();
            Action<string> log = line => { lock (report) report.AppendLine(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line); };
            string outFile = after(args, "--out") ?? Path.Combine(Path.GetTempPath(), "light-feather-test.txt");
            string exe = after(args, "--exe");
            int strength, seconds;
            if (!int.TryParse(after(args, "--strength"), out strength)) strength = CrispPicture.Medium;
            if (!int.TryParse(after(args, "--seconds"), out seconds)) seconds = 20;
            // A test's journal is its own: a Light Feather that is running never takes it for a boost.
            Store.ActiveFile = Path.Combine(Path.GetTempPath(), "light-feather-test-active.json");
            Func<string, bool> has = name => args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            try
            {
                log("Administrator: " + (Program.Elevated ? "yes" : "no"));
                if (has("--crisp-test"))
                    Crisp(after(args, "--crisp-test") ?? "screens", exe, strength, has("--sharpen"), has("--capped"), after(args, "--state"), seconds, log);
                else if (has("--net-test")) Net(after(args, "--net-test") ?? "list", exe, after(args, "--exe2"), log);
                else if (has("--laptop-test")) Laptop(after(args, "--laptop-test") ?? "read", seconds, log);
                else if (has("--sharpen-test")) { Sharpener.ProbeOnly = has("--probe"); Sharpen(exe, strength, seconds, after(args, "--snapshot"), log); }
                else if (has("--frame-cap"))
                    Cap(after(args, "--frame-cap") ?? "show", exe, after(args, "--hz"), after(args, "--release"), seconds, log,
                        () => { lock (report) File.WriteAllText(outFile, report.ToString()); });
            }
            catch (Exception ex) { log("Failed: " + ex); }
            finally { try { File.Delete(Store.ActiveFile); } catch { } }
            File.WriteAllText(outFile, report.ToString());
            return 0;
        }

        // ------------------------------------------------------------ crisp picture

        static void Crisp(string action, string exe, int strength, bool sharpen, bool capped, string state, int seconds, Action<string> log)
        {
            log("NVIDIA driver: " + (Nvapi.Available ? "yes" : "no"));
            if (action == "screens") { log(CrispPicture.DescribeScreens()); return; }
            if (action != "live") { log("Unknown action " + action); return; }

            if (state != null) CrispPicture.StateFile = state;
            CrispPicture.RestoreLeftover(log);
            var pids = ProcessScanner.Scan().Where(p => string.Equals(p.Path, exe, StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Pid).ToList();
            if (pids.Count == 0) { log("The game is not running: " + exe); return; }
            log("Game processes: " + string.Join(", ", pids));

            var before = Readback();
            log("Before: " + before.Item1);
            bool measuring = false;
            if (Program.Elevated)
            {
                FrameMeter.SessionName = "LightFeather-CrispTest";
                measuring = FrameMeter.Start(pids.Select(p => (int)p), false, log);
            }
            string title = Path.GetFileNameWithoutExtension(exe);
            using (new CrispWatcher(() => pids, () => strength, () => sharpen, log, title, () => FrameMeter.RecentFps, capped,
                hz => log("Asked for the frame rate cap: " + title + " would be held at " + FrameCap.For(hz) + " fps from its next launch (not set by this test).")))
            {
                var stop = Stopwatch.StartNew();
                string last = null;
                int nextRate = 5;
                while (stop.Elapsed.TotalSeconds < seconds)
                {
                    Thread.Sleep(500);
                    if (measuring && stop.Elapsed.TotalSeconds >= nextRate)
                    {
                        log("Game's frame rate now: " + FrameMeter.RecentFps.ToString("0"));
                        nextRate += 5;
                    }
                    uint front = 0;
                    IntPtr window = Native.GetForegroundWindow();
                    if (window != IntPtr.Zero) Native.GetWindowThreadProcessId(window, out front);
                    string line = (pids.Contains(front) ? "game in front" : "other window in front (pid " + front + ")")
                        + ", applied " + CrispPicture.Applied + ": " + Readback().Item1;
                    if (line != last) log(line);
                    last = line;
                }
            }
            if (measuring)
            {
                var summary = FrameMeter.Stop(log);
                log("Game during the test: " + (summary == null ? "too few frames" : summary.ToString()));
            }
            var now = Readback();
            log("After: " + now.Item1);
            log(now.Item2 == before.Item2 ? "Screens are back exactly as before." : "! The screens differ from before.");
            log("Journal left: " + File.Exists(CrispPicture.StateFile));
        }

        /// <summary>Vibrance and the gamma ramp's quarter, middle and three-quarter points of every screen.</summary>
        static Tuple<string, string> Readback()
        {
            var parts = new List<string>();
            var exact = new StringBuilder();
            foreach (var display in new[] { @"\\.\DISPLAY1", @"\\.\DISPLAY2", @"\\.\DISPLAY3" })
            {
                var ramp = CrispPicture.ReadRamp(display);
                if (ramp == null) continue;
                IntPtr nv;
                Nvapi.DVC_INFO_EX dvc;
                string vibrance = Nvapi.Display(display, out nv) && Nvapi.GetVibrance(nv, out dvc) ? dvc.Current + "%" : "n/a";
                parts.Add(display.Replace(@"\\.\", "") + " vibrance " + vibrance + ", ramp 64/128/192 = "
                    + ramp[64] + "/" + ramp[128] + "/" + ramp[192]);
                exact.Append(display).Append(vibrance).Append(string.Join(",", ramp));
            }
            return Tuple.Create(string.Join("; ", parts), exact.ToString());
        }

        // ------------------------------------------------------------ frame rate cap with sharpening

        /// <summary>
        /// show: what the cap would do for the exe. cycle: sets it as a boost would (with a game list of its own, in the
        /// temp folder), writes the report so far, waits for the --release file or N seconds, and takes it away again.
        /// </summary>
        static void Cap(string action, string exe, string hzText, string release, int seconds, Action<string> log, Action flush)
        {
            int hz;
            if (!int.TryParse(hzText, out hz)) hz = Sharpener.RefreshOf(null);
            if (string.IsNullOrEmpty(exe)) { log("--exe is needed"); return; }
            log("Screen: " + hz + " Hz, cap " + FrameCap.For(hz) + " fps. " + FrameCap.Describe(exe, hz));
            if (action == "show") return;
            if (action != "cycle") { log("Unknown action " + action); return; }
            GameBook.FilePath = Path.Combine(Path.GetTempPath(), "light-feather-test-games.json");
            try
            {
                var book = new GameBook();
                var record = new GameRecord { Exe = exe, Title = Path.GetFileNameWithoutExtension(exe) };
                book.Games.Add(record);
                FrameCap.Set(record, book, hz, log);
                log("Set: cap " + record.FrameCap + ", profile made: " + (record.FrameCapProfile ?? "none") + ". Now " + FrameCap.Describe(exe, hz));
                flush();
                var wait = Stopwatch.StartNew();
                while (wait.Elapsed.TotalSeconds < seconds && (release == null || !File.Exists(release))) Thread.Sleep(250);
                FrameCap.Remove(record, book, log);
                log("Removed: cap " + record.FrameCap + ". Now " + FrameCap.Describe(exe, hz));
            }
            finally { try { File.Delete(GameBook.FilePath); } catch { } }
        }

        // ------------------------------------------------------------ sharpening

        static void Sharpen(string exe, int strength, int seconds, string snapshot, Action<string> log)
        {
            IntPtr window = exe == null ? Native.GetForegroundWindow() : MainWindow(exe);
            if (window == IntPtr.Zero) { log("No window of " + (exe ?? "the foreground app") + " found."); return; }
            uint front;
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out front);
            uint owner;
            Native.GetWindowThreadProcessId(window, out owner);
            log("Game window 0x" + window.ToString("X") + ", pid " + owner + (owner == front ? ", in front" : ", not in front (pid " + front + " is)"));
            using (var s = Sharpener.Start(window, strength, log, snapshot))
            {
                if (s == null) return;
                var clock = Stopwatch.StartNew();
                int next = 5;
                while (clock.Elapsed.TotalSeconds < seconds && s.Running)
                {
                    Thread.Sleep(250);
                    if (clock.Elapsed.TotalSeconds >= next) { log(s.Stats()); next += 5; }
                }
                if (!s.Running) log("! Sharpening stopped by itself.");
                log("Final: " + s.Stats());
                if (s.Note != null) log(s.Note);
            }
            log("Sharpening off.");
        }

        /// <summary>The largest visible top-level window of the exe's processes.</summary>
        static IntPtr MainWindow(string exe)
        {
            var pids = new HashSet<uint>(ProcessScanner.Scan().Where(p => string.Equals(p.Path, exe, StringComparison.OrdinalIgnoreCase)).Select(p => p.Pid));
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            Native.EnumWindowsProc callback = (hwnd, lParam) =>
            {
                uint pid;
                Native.GetWindowThreadProcessId(hwnd, out pid);
                Native.RECT r;
                if (pids.Contains(pid) && Native.IsWindowVisible(hwnd) && Native.GetWindowRect(hwnd, out r))
                {
                    long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                    if (area > bestArea) { bestArea = area; best = hwnd; }
                }
                return true;
            };
            Native.EnumWindows(callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            return best;
        }

        // ------------------------------------------------------------ network priority

        static void Net(string action, string exe, string exe2, Action<string> log)
        {
            var snap = new Snapshot();   // never saved: Mark journals into it only
            if (action == "share")
            {
                // The shared budget: two apps capped, then one (its cap made again at the whole budget), then none.
                Action<string> list = when =>
                {
                    var lines = NetPriority.List();
                    log(when + ": " + (lines.Count == 0 ? "no Light Feather policies" : string.Join(" | ", lines)));
                };
                NetPriority.SyncCaps(snap, new[] { exe, exe2 }, log);
                list("Two apps held back");
                NetPriority.SyncCaps(snap, new[] { exe }, log);
                list("One app held back");
                NetPriority.SyncCaps(snap, new string[0], log);
                list("None held back");
                return;
            }
            if (action == "cap" || action == "uncap")
            {
                // As if the exe were held back during a boost, then no longer.
                if (action == "uncap") snap.QosCaps.Add(NetPriority.CapName(exe));
                NetPriority.SyncCaps(snap, action == "cap" ? new[] { exe } : new string[0], log);
            }
            else if (action == "mark" || action == "unmark")
            {
                var game = new GameSession { ExePath = exe, Title = Path.GetFileNameWithoutExtension(exe) };
                snap.QosPolicy = action == "unmark" ? NetPriority.PolicyName(exe) : null;
                if (action == "mark") NetPriority.Mark(snap, game, log);
                else NetPriority.Unmark(snap, log);
            }
            else if (action == "clean") NetPriority.RemoveStray(log);   // as Exit does when the journal was lost
            try
            {
                var lines = NetPriority.List();
                log("Light Feather policies in the active store: " + (lines.Count == 0 ? "none" : ""));
                foreach (var line in lines) log("  " + line);
            }
            catch (Exception ex) { log("Policies could not be listed: " + Format.Error(ex)); }
            log(NetPriority.Describe());
            log("Tip: " + (NetPriority.SlowLinkTip() ?? "none"));
        }

        // ------------------------------------------------------------ laptop mode

        static void Laptop(string action, int seconds, Action<string> log)
        {
            log("Dell G-series: " + LaptopMode.DellGSeries);
            log(LaptopMode.Describe());
            if (action != "cycle") return;
            var snap = new Snapshot();
            LaptopMode.Apply(snap, log);
            log("After apply: " + LaptopMode.Describe());
            Thread.Sleep(seconds * 1000);
            LaptopMode.Restore(snap, log);
            log("After restore: " + LaptopMode.Describe());
        }
    }
}
