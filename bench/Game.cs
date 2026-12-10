using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime;
using System.Text;
using System.Threading;

namespace FrameBench
{
    /// <summary>
    /// A fake game: each frame runs a serial simulation step, a parallel job phase across worker
    /// threads (the slowest job decides the frame, as in real engines), then a serial submit step.
    /// No vsync and no sleeps, so background contention shows up directly as longer frames.
    /// </summary>
    internal static class Game
    {
        public static int Run(Args a)
        {
            double ipu = a.Double("ipu", 0);
            if (ipu <= 0) ipu = Kernel.Calibrate();
            int workers = a.Int("workers", Math.Max(1, Environment.ProcessorCount / 2 - 1));
            double simUs = a.Double("sim", 1200), jobUs = a.Double("job", 400), submitUs = a.Double("submit", 600);
            int jobs = a.Int("jobs", (workers + 1) * 6);
            double seconds = a.Double("seconds", 12), warmup = a.Double("warmup", 2);
            string output = a.Str("out", null);

            GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
            long simIters = (long)(simUs * ipu), jobIters = (long)(jobUs * ipu), submitIters = (long)(submitUs * ipu);
            var pool = new Pool(workers);
            var times = new List<double>((int)(seconds * 1000));

            long frequency = Stopwatch.Frequency;
            long warmEnd = Stopwatch.GetTimestamp() + (long)(warmup * frequency);
            long end = warmEnd + (long)(seconds * frequency);
            long t = Stopwatch.GetTimestamp();
            while (true)
            {
                long t0 = t;
                Kernel.Iterate(simIters);
                pool.RunFrame(jobs, jobIters);
                Kernel.Iterate(submitIters);
                t = Stopwatch.GetTimestamp();
                if (t0 >= warmEnd) times.Add((t - t0) * 1000.0 / frequency);
                if (t >= end) break;
            }
            pool.Stop();

            var stats = Stats.From(times);
            string text = stats.ToKeyValues();
            if (output != null) File.WriteAllText(output, text);
            else Console.Write(text);
            return 0;
        }

        sealed class Pool
        {
            readonly AutoResetEvent[] go;
            readonly ManualResetEventSlim done = new ManualResetEventSlim(false);
            int next, remaining, jobs;
            long jobIters;
            volatile bool quit;

            public Pool(int workers)
            {
                go = new AutoResetEvent[workers];
                for (int i = 0; i < workers; i++)
                {
                    var signal = go[i] = new AutoResetEvent(false);
                    new Thread(() =>
                    {
                        while (true)
                        {
                            signal.WaitOne();
                            if (quit) return;
                            Drain();
                        }
                    }) { IsBackground = true, Name = "worker " + i }.Start();
                }
            }

            void Drain()
            {
                while (Interlocked.Increment(ref next) - 1 < jobs)
                {
                    Kernel.Iterate(jobIters);
                    if (Interlocked.Decrement(ref remaining) == 0) done.Set();
                }
            }

            public void RunFrame(int jobCount, long iterations)
            {
                jobs = jobCount;
                jobIters = iterations;
                done.Reset();
                Volatile.Write(ref remaining, jobCount);
                Volatile.Write(ref next, 0);
                foreach (var signal in go) signal.Set();
                Drain();   // the main thread takes jobs too, as most engines do
                done.Wait();
            }

            public void Stop()
            {
                quit = true;
                foreach (var signal in go) signal.Set();
            }
        }
    }

    /// <summary>Frame-time statistics in the forms reviewers use: averages, percentiles and "lows".</summary>
    internal sealed class Stats
    {
        public int Frames;
        public double AvgFps, Low1, Low01, P50, P99, P999, Max, Stutters;
        /// <summary>Lateness of the needed helper app's wakeups during the same run.</summary>
        public double HelperP99 = double.NaN, HelperMax = double.NaN, HelperMisses = double.NaN;

        public static Stats From(List<double> frameMs)
        {
            var s = new Stats { Frames = frameMs.Count };
            if (frameMs.Count == 0) return s;
            var sorted = new List<double>(frameMs);
            sorted.Sort();
            double total = 0;
            foreach (var f in frameMs) total += f;
            s.AvgFps = 1000.0 * frameMs.Count / total;
            s.P50 = Percentile(sorted, 0.50);
            s.P99 = Percentile(sorted, 0.99);
            s.P999 = Percentile(sorted, 0.999);
            s.Max = sorted[sorted.Count - 1];
            s.Low1 = 1000.0 / WorstMean(sorted, 0.01);
            s.Low01 = 1000.0 / WorstMean(sorted, 0.001);
            int stutters = 0;
            foreach (var f in frameMs) if (f > 2 * s.P50) stutters++;
            s.Stutters = 1000.0 * stutters / frameMs.Count;   // per thousand frames
            return s;
        }

        static double Percentile(List<double> sorted, double p)
        {
            int index = (int)Math.Ceiling(p * sorted.Count) - 1;
            return sorted[Math.Max(0, Math.Min(sorted.Count - 1, index))];
        }

        /// <summary>Mean of the slowest fraction of frames: the basis of "1% low" and "0.1% low" FPS.</summary>
        static double WorstMean(List<double> sorted, double fraction)
        {
            int count = Math.Max(1, (int)Math.Round(sorted.Count * fraction));
            double sum = 0;
            for (int i = sorted.Count - count; i < sorted.Count; i++) sum += sorted[i];
            return sum / count;
        }

        public string ToKeyValues()
        {
            var sb = new StringBuilder();
            Action<string, double> put = (k, v) => sb.Append(k).Append('=').Append(v.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            put("frames", Frames);
            put("avg_fps", AvgFps);
            put("low1_fps", Low1);
            put("low01_fps", Low01);
            put("p50_ms", P50);
            put("p99_ms", P99);
            put("p999_ms", P999);
            put("max_ms", Max);
            put("stutters_per_k", Stutters);
            return sb.ToString();
        }

        public void AddHelper(string text)
        {
            var map = Map(text);
            double v;
            if (map.TryGetValue("late_p99_ms", out v)) HelperP99 = v;
            if (map.TryGetValue("late_max_ms", out v)) HelperMax = v;
            if (map.TryGetValue("misses", out v)) HelperMisses = v;
        }

        static Dictionary<string, double> Map(string text)
        {
            var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in text.Split('\n'))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                double value;
                if (double.TryParse(line.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                    map[line.Substring(0, eq).Trim()] = value;
            }
            return map;
        }

        public static Stats Parse(string text)
        {
            var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in text.Split('\n'))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                double value;
                if (double.TryParse(line.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                    map[line.Substring(0, eq).Trim()] = value;
            }
            Func<string, double> get = k => { double v; return map.TryGetValue(k, out v) ? v : double.NaN; };
            return new Stats
            {
                Frames = (int)get("frames"), AvgFps = get("avg_fps"), Low1 = get("low1_fps"), Low01 = get("low01_fps"),
                P50 = get("p50_ms"), P99 = get("p99_ms"), P999 = get("p999_ms"), Max = get("max_ms"), Stutters = get("stutters_per_k"),
            };
        }
    }
}
