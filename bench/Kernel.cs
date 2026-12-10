using System.Collections.Generic;
using System.Diagnostics;

namespace FrameBench
{
    /// <summary>
    /// The unit of work for the fake game and the noise: random reads and writes over a 1 MiB
    /// per-thread buffer (about one core's L2), so contention shows up in caches as well as time.
    /// </summary>
    internal static class Kernel
    {
        const int Size = 1 << 18;   // 256 K ints = 1 MiB
        [System.ThreadStatic] static int[] buffer;
        static volatile int sink;

        static int[] NewBuffer()
        {
            var b = new int[Size];
            uint x = 88172645u;
            for (int i = 0; i < Size; i++)
            {
                x ^= x << 13; x ^= x >> 17; x ^= x << 5;
                b[i] = (int)x;
            }
            return b;
        }

        public static void Iterate(long iterations)
        {
            var b = buffer ?? (buffer = NewBuffer());
            uint x = 2463534242u;
            int acc = 0;
            for (long i = 0; i < iterations; i++)
            {
                x ^= x << 13; x ^= x >> 17; x ^= x << 5;
                int index = (int)(x & (Size - 1));
                acc += b[index];
                b[index] = acc ^ (int)i;
            }
            sink = acc;
        }

        /// <summary>Iterations per microsecond on one thread, as the median of several timed runs.</summary>
        public static double Calibrate()
        {
            Iterate(2000000);
            var samples = new List<double>();
            for (int i = 0; i < 9; i++)
            {
                const long n = 4000000;
                long t0 = Stopwatch.GetTimestamp();
                Iterate(n);
                double micros = (Stopwatch.GetTimestamp() - t0) * 1e6 / Stopwatch.Frequency;
                samples.Add(n / micros);
            }
            samples.Sort();
            return samples[samples.Count / 2];
        }
    }
}
