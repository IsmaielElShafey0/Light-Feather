using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace FrameBench
{
    internal static class Program
    {
        const string Usage = @"FrameBench — Light Feather's development benchmark.

  FrameBench run [--reps 5] [--seconds 12] [--warmup 2] [--cooldown 3] [--noise light|typical|heavy]
                 [--workers N] [--scenarios ""clean,noise,noise+effmode,...""] [--lf path\LightFeather.exe] [--out report.txt]
      Runs every scenario --reps times in rotation and prints medians. See Runner.cs for scenario tokens.
  FrameBench game [--seconds 12] [--warmup 2] [--workers N] [--sim 1200] [--job 400] [--jobs N] [--submit 600] [--out file]
      The fake game on its own. Work sizes are in microseconds of single-thread work.
  FrameBench noise --kind burst|cpu|wake [--threads 2] [--parent PID]
  FrameBench noise --kind gpu [--draws 8] [--iterations 48] [--period 16.7] [--parent PID] [--out FILE]
      One background noise process.
  FrameBench helper [--seconds 12] [--warmup 2] [--period 10] [--work 300] [--out file]
      A needed app (voice chat, launcher, anti-cheat) that must wake every --period ms; reports its lateness.
  FrameBench online [--seconds 20] [--rate 64] [--server IP] [--port 53] [--out file]
      An online game's traffic: one small UDP packet per tick to a server that answers (DNS, the router's by default);
      reports round trips, jitter, losses and the local port.
  FrameBench ddnet --server IP:PORT [--seconds 20] [--rate 10] [--out file]   |   FrameBench ddnet --servers ""IP:PORT,...""
      The round trip to a real DDNet game server, as its server browser measures ping (server-info requests);
      --servers sends 5 to each and lists them nearest first.
  FrameBench ddnet --pipe NAME --log FILE [--seconds 20] [--interval 100] [--label text] [--out file]
      The running DDNet client's own pings over its game connection (its console's ""ping"", through cl_input_fifo).
  FrameBench upload [--seconds 10] [--connections 2] [--url URL] [--out file]
      A background upload (backup, sync, torrent): HTTPS POSTs of random data to Cloudflare's speed test.
      Run it from a renamed copy of FrameBench.exe, so a QoS policy can tell it from the fake game.
  FrameBench gpugame [--draws 4] [--iterations 48] [--seconds 60] [--out file]
      A GPU-bound fake game: a borderless window over the main screen, a heavy shader drawn --draws times a frame,
      no V-Sync. For checking that sharpening steps aside when the graphics card is full.
  FrameBench calibrate
      Prints kernel iterations per microsecond.

Only processes FrameBench starts are ever touched.";

        static int Main(string[] args)
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            string role = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
            var a = new Args(args);
            try
            {
                switch (role)
                {
                    case "run": return Runner.Run(a);
                    case "game": return Game.Run(a);
                    case "noise": return Noise.Run(a);
                    case "helper": return Helper.Run(a);
                    case "online": return Online.Run(a);
                    case "ddnet": return Ddnet.Run(a);
                    case "upload": return Upload.Run(a);
                    case "gpugame": return GpuGame.Run(a);
                    case "calibrate":
                        Console.WriteLine(Kernel.Calibrate().ToString("0.000", CultureInfo.InvariantCulture));
                        return 0;
                    default:
                        Console.WriteLine(Usage);
                        return role == "help" || role == "--help" ? 0 : 2;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FrameBench: " + ex);
                return 1;
            }
        }
    }

    /// <summary>--name value pairs.</summary>
    internal sealed class Args
    {
        readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public Args(string[] args)
        {
            for (int i = 1; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
                string name = args[i].Substring(2);
                bool hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
                values[name] = hasValue ? args[++i] : "true";
            }
        }

        public string Str(string name, string fallback) { string v; return values.TryGetValue(name, out v) ? v : fallback; }

        public int Int(string name, int fallback)
        {
            int v;
            return int.TryParse(Str(name, null), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public double Double(string name, double fallback)
        {
            double v;
            return double.TryParse(Str(name, null), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
    }
}
