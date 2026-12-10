using System;
using System.Threading;

namespace FrameBench
{
    /// <summary>
    /// Background noise that behaves like real background apps. Every noise process ends itself
    /// when its parent harness is gone, and the harness also holds it in a kill-on-close job.
    ///   burst  — timer-driven bursts, like browser tabs and Electron apps
    ///   cpu    — sustained work with short pauses, like an updater, indexer or sync client
    ///   wake   — 1 ms wakeups doing almost nothing, like chatty tray agents
    ///   gpu    — fixed GPU work every 16 ms, like video, WebGL or an encoder (see GpuNoise)
    /// </summary>
    internal static class Noise
    {
        public static int Run(Args a)
        {
            string kind = a.Str("kind", "burst").ToLowerInvariant();
            if (kind == "gpu") return GpuNoise.Run(a, a.Int("parent", 0));
            int threads = a.Int("threads", 2);
            double ipu = a.Double("ipu", 0);
            if (ipu <= 0) ipu = Kernel.Calibrate();
            int parent = a.Int("parent", 0);
            int seed = a.Int("seed", Environment.TickCount);

            ThreadStart body;
            switch (kind)
            {
                case "burst":
                {
                    double period = a.Double("period", 10), workMs = a.Double("work", 3);
                    Native.timeBeginPeriod(1);   // browsers raise the timer resolution too
                    body = () =>
                    {
                        var random = new Random(Interlocked.Increment(ref seed));
                        long iters = (long)(workMs * 1000 * ipu);
                        while (true)
                        {
                            Thread.Sleep(Math.Max(1, (int)(period * (0.5 + random.NextDouble()))));
                            Kernel.Iterate(iters);
                        }
                    };
                    break;
                }
                case "cpu":
                {
                    double workMs = a.Double("work", 45), pauseMs = a.Double("pause", 5);
                    body = () =>
                    {
                        long iters = (long)(workMs * 1000 * ipu);
                        while (true)
                        {
                            Kernel.Iterate(iters);
                            Thread.Sleep(Math.Max(1, (int)pauseMs));
                        }
                    };
                    break;
                }
                case "wake":
                {
                    double workUs = a.Double("work", 50);
                    Native.timeBeginPeriod(1);
                    body = () =>
                    {
                        long iters = (long)(workUs * ipu);
                        while (true)
                        {
                            Thread.Sleep(1);
                            Kernel.Iterate(iters);
                        }
                    };
                    break;
                }
                default:
                    Console.Error.WriteLine("Unknown noise kind: " + kind);
                    return 2;
            }

            for (int i = 0; i < threads; i++)
                new Thread(body) { IsBackground = true, Name = kind + " " + i }.Start();

            while (true)
            {
                Thread.Sleep(500);
                if (parent != 0 && !Native.Alive(parent)) return 0;
            }
        }
    }
}
