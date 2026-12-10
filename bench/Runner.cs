using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace FrameBench
{
    /// <summary>
    /// Runs scenarios in rotation and compares them. A scenario is a '+'-joined list of tokens:
    ///   clean | noise            whether background noise runs
    ///   game-high | game-above   priority class of the fake game
    ///   game-hiqos               opt the game out of power throttling (EcoQoS)
    ///   idle | below             priority class of the noise
    ///   eco                      EcoQoS for the noise;  effmode = idle + eco (Task Manager's Efficiency mode)
    ///   mempri | iopri           very low memory / IO priority for the noise
    ///   trim                     empty the noise's working sets
    ///   cpuset1 | cpuset2        confine the noise to the last 1 or 2 physical cores (CPU sets, soft)
    ///   affinity1 | affinity2    the same with a hard affinity mask
    ///   jobcap                   hard-cap the noise at 5% of the machine with a job object
    ///   suspend | kill           suspend or end the noise
    ///   lf                       let LightFeather.exe treat game and noise (needs --lf path)
    ///   lf-limit                 the same, with closing apps turned off: the noise is held back instead
    /// Only processes the harness started are ever touched.
    /// </summary>
    internal static class Runner
    {
        sealed class NoiseSpec
        {
            public string Kind, Extra;
            public int Threads;
            public NoiseSpec(string kind, int threads, string extra = "") { Kind = kind; Threads = threads; Extra = extra; }
        }

        static readonly Dictionary<string, NoiseSpec[]> Presets = new Dictionary<string, NoiseSpec[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["light"] = new[] { new NoiseSpec("burst", 2), new NoiseSpec("burst", 2), new NoiseSpec("wake", 2) },
            ["typical"] = new[]
            {
                new NoiseSpec("burst", 2), new NoiseSpec("burst", 2), new NoiseSpec("burst", 2),
                new NoiseSpec("cpu", 2), new NoiseSpec("wake", 4),
            },
            ["heavy"] = new[]
            {
                new NoiseSpec("burst", 2), new NoiseSpec("burst", 2), new NoiseSpec("burst", 2),
                new NoiseSpec("burst", 2), new NoiseSpec("burst", 2), new NoiseSpec("burst", 2),
                new NoiseSpec("cpu", 2), new NoiseSpec("cpu", 2), new NoiseSpec("wake", 4),
            },
        };

        sealed class Context
        {
            public string Exe, TempDir, LightFeather;
            public IntPtr KillJob;
            public double Ipu, Seconds, Warmup;
            public int Workers, Self;
            public NoiseSpec[] Preset;
        }

        public static int Run(Args a)
        {
            int reps = a.Int("reps", 5);
            double cooldown = a.Double("cooldown", 3);
            string presetName = a.Str("noise", "typical");
            string[] scenarios = a.Str("scenarios", "clean,noise,noise+effmode,noise+effmode+game-high")
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToArray();
            string outFile = a.Str("out", null);

            NoiseSpec[] preset;
            if (!Presets.TryGetValue(presetName, out preset)) { Console.Error.WriteLine("Unknown noise preset: " + presetName); return 2; }

            var c = new Context
            {
                Exe = Process.GetCurrentProcess().MainModule.FileName,
                TempDir = Path.Combine(Path.GetTempPath(), "FrameBench"),
                LightFeather = a.Str("lf", null),
                KillJob = Native.KillOnCloseJob(),
                Seconds = a.Double("seconds", 12),
                Warmup = a.Double("warmup", 2),
                Workers = a.Int("workers", Math.Max(1, Environment.ProcessorCount / 2 - 1)),
                Self = Process.GetCurrentProcess().Id,
                Preset = preset,
            };
            Directory.CreateDirectory(c.TempDir);

            Console.WriteLine("Calibrating…");
            c.Ipu = Kernel.Calibrate();
            string header = string.Format(CultureInfo.InvariantCulture,
                "FrameBench: {0} reps x {1:0} s (+{2:0} s warm-up), {3} workers + main thread, noise '{4}' ({5} processes), {6:0.0} iterations/us, {7} logical CPUs",
                reps, c.Seconds, c.Warmup, c.Workers, presetName, preset.Length, c.Ipu, Environment.ProcessorCount);
            Console.WriteLine(header);

            var results = scenarios.ToDictionary(s => s, s => new Stats[reps]);
            var csv = new StringBuilder("scenario,rep,avg_fps,low1_fps,low01_fps,p50_ms,p99_ms,p999_ms,max_ms,stutters_per_k,helper_p99_ms,helper_max_ms,helper_misses\n");
            for (int rep = 0; rep < reps; rep++)
            {
                for (int k = 0; k < scenarios.Length; k++)
                {
                    string scenario = scenarios[(k + rep) % scenarios.Length];   // rotate so heat and drift spread evenly
                    var s = RunOne(scenario, c);
                    results[scenario][rep] = s;
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "  rep {0}  {1,-40} avg {2,6:0.0}  1% {3,6:0.0}  0.1% {4,6:0.0}  p99 {5,5:0.00} ms  max {6,6:0.00} ms  helper p99 {7,5:0.00} max {8,6:0.00} ms",
                        rep + 1, scenario, s.AvgFps, s.Low1, s.Low01, s.P99, s.Max, s.HelperP99, s.HelperMax));
                    csv.AppendLine(string.Join(",", scenario, (rep + 1).ToString(),
                        F(s.AvgFps), F(s.Low1), F(s.Low01), F(s.P50), F(s.P99), F(s.P999), F(s.Max), F(s.Stutters),
                        F(s.HelperP99), F(s.HelperMax), F(s.HelperMisses)));
                    Thread.Sleep((int)(cooldown * 1000));
                }
            }

            string report = header + "\n\n" + Table(scenarios, results);
            Console.WriteLine();
            Console.WriteLine(report);
            if (outFile != null)
            {
                File.WriteAllText(outFile, report);
                File.WriteAllText(Path.ChangeExtension(outFile, ".csv"), csv.ToString());
            }
            return 0;
        }

        static string F(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        static double Median(IEnumerable<double> values)
        {
            var list = values.Where(v => !double.IsNaN(v)).OrderBy(v => v).ToList();
            if (list.Count == 0) return double.NaN;
            int mid = list.Count / 2;
            return list.Count % 2 == 1 ? list[mid] : (list[mid - 1] + list[mid]) / 2;
        }

        static string Table(string[] scenarios, Dictionary<string, Stats[]> results)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Medians across reps. 'recovered' pairs each rep with that rep's clean and noise runs and gives the median share of");
            sb.AppendLine("the lost 1% low (and p99 frame time) won back. 'helper' is the needed app's wakeup lateness: higher means it is starved.");
            sb.AppendLine(string.Format("{0,-40} {1,7} {2,7} {3,8} {4,7} {5,7} {6,8} {7,11} {8,9} {9,9} {10,9} {11,7}",
                "scenario", "avg fps", "1% low", "0.1% low", "p99 ms", "max ms", "stutt/k", "1% range", "rec 1%", "rec p99", "helper99", "hmax"));
            Stats[] clean, noise;
            results.TryGetValue("clean", out clean);
            results.TryGetValue("noise", out noise);
            foreach (var scenario in scenarios)
            {
                var list = results[scenario].Where(s => s != null).ToList();
                string rec1 = "", rec99 = "";
                if (clean != null && noise != null && scenario != "clean" && scenario != "noise")
                {
                    var r1 = new List<double>();
                    var r99 = new List<double>();
                    for (int i = 0; i < results[scenario].Length; i++)
                    {
                        var s = results[scenario][i];
                        if (s == null || clean[i] == null || noise[i] == null) continue;
                        if (Math.Abs(clean[i].Low1 - noise[i].Low1) > 2) r1.Add((s.Low1 - noise[i].Low1) / (clean[i].Low1 - noise[i].Low1));
                        if (Math.Abs(noise[i].P99 - clean[i].P99) > 0.1) r99.Add((noise[i].P99 - s.P99) / (noise[i].P99 - clean[i].P99));
                    }
                    if (r1.Count > 0) rec1 = (Median(r1) * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
                    if (r99.Count > 0) rec99 = (Median(r99) * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
                }
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-40} {1,7:0.0} {2,7:0.0} {3,8:0.0} {4,7:0.00} {5,7:0.00} {6,8:0.0} {7,11} {8,9} {9,9} {10,9:0.00} {11,7:0.0}",
                    scenario, Median(list.Select(s => s.AvgFps)), Median(list.Select(s => s.Low1)), Median(list.Select(s => s.Low01)),
                    Median(list.Select(s => s.P99)), Median(list.Select(s => s.Max)), Median(list.Select(s => s.Stutters)),
                    list.Min(s => s.Low1).ToString("0", CultureInfo.InvariantCulture) + "-" + list.Max(s => s.Low1).ToString("0", CultureInfo.InvariantCulture),
                    rec1, rec99, Median(list.Select(s => s.HelperP99)), Median(list.Select(s => s.HelperMax))));
            }
            return sb.ToString();
        }

        static Stats RunOne(string scenario, Context c)
        {
            var tokens = new HashSet<string>(scenario.Split('+').Select(t => t.Trim()), StringComparer.OrdinalIgnoreCase);
            var noise = new List<Process>();
            IntPtr capJob = IntPtr.Zero;
            try
            {
                if (tokens.Contains("noise"))
                {
                    int seed = 1;
                    foreach (var spec in c.Preset)
                        noise.Add(Start(c, "noise --kind " + spec.Kind + " --threads " + spec.Threads + " --seed " + (seed++ * 7919) + " " + spec.Extra));
                    Thread.Sleep(1500);   // let the noise reach its steady state
                }

                string id = Guid.NewGuid().ToString("N");
                string resultFile = Path.Combine(c.TempDir, "game-" + id + ".txt");
                string helperFile = Path.Combine(c.TempDir, "helper-" + id + ".txt");
                var helper = Start(c, string.Format(CultureInfo.InvariantCulture, "helper --seconds {0} --warmup {1} --out \"{2}\"",
                    c.Seconds, c.Warmup, helperFile));
                var game = Start(c, string.Format(CultureInfo.InvariantCulture, "game --workers {0} --seconds {1} --warmup {2} --out \"{3}\"",
                    c.Workers, c.Seconds, c.Warmup, resultFile));
                using (helper)
                using (game)
                {
                    // Treatments land during the game's warm-up, as a boost would land while a real game loads.
                    capJob = TreatNoise(noise, tokens);
                    TreatGame(game, tokens);
                    if (tokens.Contains("lf") || tokens.Contains("lf-limit")) LightFeatherBoost(c, game, noise, helper, tokens.Contains("lf-limit"));

                    int timeout = (int)((c.Seconds + c.Warmup + 60) * 1000);
                    if (!game.WaitForExit(timeout))
                    {
                        try { game.Kill(); } catch { }
                        throw new TimeoutException("The fake game did not finish: " + scenario);
                    }
                    if (!helper.WaitForExit(15000)) { try { helper.Kill(); } catch { } }
                }
                var stats = Stats.Parse(File.ReadAllText(resultFile));
                if (File.Exists(helperFile)) stats.AddHelper(File.ReadAllText(helperFile));
                try { File.Delete(resultFile); File.Delete(helperFile); } catch { }
                return stats;
            }
            finally
            {
                foreach (var p in noise)
                {
                    try { if (!p.HasExited) { p.Kill(); p.WaitForExit(3000); } } catch { }
                    p.Dispose();
                }
                if (capJob != IntPtr.Zero) Native.CloseHandle(capJob);
            }
        }

        static Process Start(Context c, string arguments)
        {
            var info = new ProcessStartInfo(c.Exe, arguments + string.Format(CultureInfo.InvariantCulture, " --ipu {0:R} --parent {1}", c.Ipu, c.Self))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            var p = Process.Start(info);
            Native.AssignProcessToJobObject(c.KillJob, p.Handle);
            return p;
        }

        static void TreatGame(Process game, HashSet<string> t)
        {
            if (t.Contains("game-high")) game.PriorityClass = ProcessPriorityClass.High;
            else if (t.Contains("game-above")) game.PriorityClass = ProcessPriorityClass.AboveNormal;
            if (t.Contains("game-hiqos"))
            {
                var state = new Native.PROCESS_POWER_THROTTLING_STATE
                {
                    Version = Native.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                    ControlMask = Native.PROCESS_POWER_THROTTLING_EXECUTION_SPEED | Native.PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
                    StateMask = 0,
                };
                Check(Native.SetProcessInformation(game.Handle, Native.ProcessPowerThrottling, ref state, 12), "game-hiqos");
            }
        }

        static IntPtr TreatNoise(List<Process> noise, HashSet<string> t)
        {
            if (noise.Count == 0) return IntPtr.Zero;
            if (t.Contains("kill"))
            {
                foreach (var p in noise) { try { p.Kill(); } catch { } }
                return IntPtr.Zero;
            }

            uint[] cpuSets = null;
            IntPtr affinity = IntPtr.Zero;
            int cores = t.Contains("cpuset1") || t.Contains("affinity1") ? 1 : t.Contains("cpuset2") || t.Contains("affinity2") ? 2 : 0;
            if (cores > 0)
            {
                var sets = Native.CpuSets().Where(s => s.Group == 0).ToList();
                var lastCores = sets.Select(s => s.Core).Distinct().OrderByDescending(x => x).Take(cores).ToList();
                var chosen = sets.Where(s => lastCores.Contains(s.Core)).ToList();
                cpuSets = chosen.Select(s => s.Id).ToArray();
                long mask = 0;
                foreach (var s in chosen) mask |= 1L << s.Logical;
                affinity = new IntPtr(mask);
            }

            IntPtr capJob = t.Contains("jobcap") ? Native.HardCapJob(500) : IntPtr.Zero;

            foreach (var p in noise)
            {
                IntPtr h = p.Handle;
                if (t.Contains("idle") || t.Contains("effmode")) p.PriorityClass = ProcessPriorityClass.Idle;
                else if (t.Contains("below")) p.PriorityClass = ProcessPriorityClass.BelowNormal;
                if (t.Contains("eco") || t.Contains("effmode"))
                {
                    var state = new Native.PROCESS_POWER_THROTTLING_STATE
                    {
                        Version = Native.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                        ControlMask = Native.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                        StateMask = Native.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                    };
                    Check(Native.SetProcessInformation(h, Native.ProcessPowerThrottling, ref state, 12), "eco");
                }
                if (t.Contains("mempri"))
                {
                    uint veryLow = 1;
                    Check(Native.SetProcessInformation(h, Native.ProcessMemoryPriority, ref veryLow, 4), "mempri");
                }
                if (t.Contains("iopri"))
                {
                    int veryLow = 0;
                    Check(Native.NtSetInformationProcess(h, Native.NtProcessIoPriority, ref veryLow, 4) >= 0, "iopri");
                }
                if (t.Contains("trim")) Native.EmptyWorkingSet(h);
                if (cpuSets != null && (t.Contains("cpuset1") || t.Contains("cpuset2")))
                    Check(Native.SetProcessDefaultCpuSets(h, cpuSets, (uint)cpuSets.Length), "cpuset");
                if (affinity != IntPtr.Zero && (t.Contains("affinity1") || t.Contains("affinity2")))
                    p.ProcessorAffinity = affinity;
                if (capJob != IntPtr.Zero) Check(Native.AssignProcessToJobObject(capJob, h), "jobcap");
                if (t.Contains("suspend")) Native.NtSuspendProcess(h);
            }
            return capJob;
        }

        /// <summary>
        /// Asks the real product to boost: the fake game is the game, and only the noise processes are
        /// in scope, so nothing else on the machine is touched.
        /// </summary>
        static void LightFeatherBoost(Context c, Process game, List<Process> noise, Process helper, bool limitOnly)
        {
            if (string.IsNullOrEmpty(c.LightFeather) || !File.Exists(c.LightFeather))
                throw new InvalidOperationException("The 'lf' token needs --lf <path to LightFeather.exe>.");
            // The helper is in scope too: Light Feather has to work out that it should leave it alone.
            string scope = string.Join(",", noise.Select(p => p.Id).Concat(new[] { helper.Id }).Select(id => id.ToString(CultureInfo.InvariantCulture)));
            var info = new ProcessStartInfo(c.LightFeather,
                string.Format(CultureInfo.InvariantCulture, "--bench-boost --game {0} --scope \"{1}\" --needed {2} --no-elevate{3}", game.Id, scope, helper.Id,
                    limitOnly ? " --limit-only" : ""))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using (var lf = Process.Start(info))
            {
                if (!lf.WaitForExit(15000)) { try { lf.Kill(); } catch { } throw new TimeoutException("LightFeather --bench-boost did not finish."); }
                if (lf.ExitCode != 0) throw new InvalidOperationException("LightFeather --bench-boost exited with " + lf.ExitCode);
            }
        }

        static void Check(bool ok, string what)
        {
            if (!ok) Console.Error.WriteLine("  ! " + what + " failed (error " + System.Runtime.InteropServices.Marshal.GetLastWin32Error() + ")");
        }
    }
}
