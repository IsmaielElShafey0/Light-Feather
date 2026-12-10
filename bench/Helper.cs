using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FrameBench
{
    /// <summary>
    /// A small app the game needs, such as voice chat, a launcher or an anti-cheat agent: it must
    /// wake on time every few milliseconds. It runs at normal priority without MMCSS, so it is the
    /// worst case. Its lateness shows whether a treatment that helps the game starves what the game needs.
    /// </summary>
    internal static class Helper
    {
        const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x2;
        const uint TIMER_ALL_ACCESS = 0x1F0003;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateWaitableTimerExW")]
        static extern IntPtr CreateWaitableTimerEx(IntPtr attributes, string name, uint flags, uint access);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr routine, IntPtr arg, bool resume);

        public static int Run(Args a)
        {
            double seconds = a.Double("seconds", 12), warmup = a.Double("warmup", 2);
            double periodMs = a.Double("period", 10), workUs = a.Double("work", 300);
            double ipu = a.Double("ipu", 0);
            if (ipu <= 0) ipu = Kernel.Calibrate();
            string output = a.Str("out", null);

            IntPtr timer = CreateWaitableTimerEx(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
            if (timer == IntPtr.Zero)
            {
                Native.timeBeginPeriod(1);
                timer = CreateWaitableTimerEx(IntPtr.Zero, null, 0, TIMER_ALL_ACCESS);
            }

            long frequency = Stopwatch.Frequency;
            long period = (long)(periodMs * frequency / 1000);
            long iterations = (long)(workUs * ipu);
            long start = Stopwatch.GetTimestamp();
            long warmEnd = start + (long)(warmup * frequency), end = warmEnd + (long)(seconds * frequency);
            long next = start + period;
            var late = new List<double>((int)(seconds * 1000 / periodMs) + 16);

            while (true)
            {
                long wait = next - Stopwatch.GetTimestamp();
                if (wait > 0)
                {
                    long due = -(wait * 10000000 / frequency);   // relative, in 100 ns units
                    SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
                    Native.WaitForSingleObject(timer, 0xFFFFFFFF);
                }
                long now = Stopwatch.GetTimestamp();
                if (next >= warmEnd) late.Add(Math.Max(0, (now - next) * 1000.0 / frequency));
                Kernel.Iterate(iterations);
                next += period;
                if (Stopwatch.GetTimestamp() > next) next = Stopwatch.GetTimestamp();   // never queue up missed wakeups
                if (now >= end) break;
            }

            late.Sort();
            Func<double, double> pct = p => late.Count == 0 ? double.NaN : late[Math.Min(late.Count - 1, Math.Max(0, (int)Math.Ceiling(p * late.Count) - 1))];
            int misses = 0;
            foreach (var l in late) if (l > periodMs) misses++;
            var sb = new StringBuilder();
            sb.Append("wakeups=").Append(late.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("late_p50_ms=").Append(pct(0.5).ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("late_p99_ms=").Append(pct(0.99).ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("late_max_ms=").Append((late.Count > 0 ? late[late.Count - 1] : double.NaN).ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("misses=").Append(misses.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (output != null) File.WriteAllText(output, sb.ToString());
            else Console.Write(sb.ToString());
            return 0;
        }
    }
}
