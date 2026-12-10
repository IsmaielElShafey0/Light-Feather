using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;

namespace FrameBench
{
    /// <summary>
    /// A background upload, as a cloud backup or a seeding torrent makes: HTTPS POSTs of random data to Cloudflare's
    /// speed test upload endpoint (the one speed.cloudflare.com uses), over --connections connections, for --seconds.
    /// Reports what it sent each second. Run it from a copy of FrameBench.exe with its own name, so a QoS policy can tell
    /// it from the fake game (Online.cs).
    /// </summary>
    internal static class Upload
    {
        public static int Run(Args a)
        {
            int seconds = Math.Max(1, a.Int("seconds", 10));
            int connections = Math.Max(1, Math.Min(8, a.Int("connections", 2)));
            string url = a.Str("url", "https://speed.cloudflare.com/__up");
            string outFile = a.Str("out", null);
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = 16;
            ServicePointManager.Expect100Continue = false;

            var clock = Stopwatch.StartNew();
            var stop = TimeSpan.FromSeconds(seconds);
            var perSecond = new long[seconds + 1];
            int errors = 0;
            var threads = Enumerable.Range(0, connections).Select(i => new Thread(() =>
            {
                var buffer = new byte[64 * 1024];
                new Random(i * 7919 + 1).NextBytes(buffer);
                while (clock.Elapsed < stop)
                {
                    HttpWebRequest request = null;
                    try
                    {
                        request = (HttpWebRequest)WebRequest.Create(url);
                        request.Method = "POST";
                        request.ContentType = "application/octet-stream";
                        request.AllowWriteStreamBuffering = false;
                        request.ContentLength = 25L * 1000 * 1000;
                        request.Timeout = 30000;
                        request.ReadWriteTimeout = 30000;
                        long left = request.ContentLength;
                        var body = request.GetRequestStream();
                        while (left > 0 && clock.Elapsed < stop)
                        {
                            int n = (int)Math.Min(buffer.Length, left);
                            body.Write(buffer, 0, n);
                            left -= n;
                            int second = Math.Min(seconds, (int)clock.Elapsed.TotalSeconds);
                            Interlocked.Add(ref perSecond[second], n);
                        }
                        if (left > 0) { request.Abort(); break; }
                        body.Close();
                        using (request.GetResponse()) { }
                    }
                    catch (Exception)
                    {
                        Interlocked.Increment(ref errors);
                        if (request != null) try { request.Abort(); } catch { }
                        if (clock.Elapsed < stop) Thread.Sleep(200);
                    }
                }
            }) { IsBackground = true }).ToList();
            foreach (var t in threads) t.Start();
            foreach (var t in threads) t.Join(TimeSpan.FromSeconds(seconds + 5));

            long total = perSecond.Sum();
            var rates = perSecond.Take(seconds).Select(b => (b * 8 / 1e6).ToString("0.0")).ToArray();
            var report = new StringBuilder();
            report.AppendLine(string.Format("Upload: {0:0.0} MB in {1} s over {2} connections, {3:0.0} Mbit/s on average; {4} request errors.",
                total / 1e6, seconds, connections, total * 8 / 1e6 / seconds, errors));
            report.AppendLine("Mbit/s each second: " + string.Join(" ", rates));
            Console.Write(report);
            if (outFile != null) File.WriteAllText(outFile, report.ToString());
            return 0;
        }
    }
}
