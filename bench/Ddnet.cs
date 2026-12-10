using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FrameBench
{
    /// <summary>
    /// The round trip to a real DDNet (Teeworlds) game server, measured as the game's own server browser measures its
    /// ping: a server-info request ("gie3", Teeworlds 0.6 connless packet) answered by "inf3", which echoes the request's
    /// token. 10 a second by default, well under what a DDNet server answers (sv_server_info_per_second, 50).
    /// Reports round trips, jitter and losses in the same lines as Online.
    /// With --servers "ip:port,ip:port" instead of --server, sends 5 requests to each and prints their medians, to pick
    /// the nearest.
    /// With --pipe NAME --log FILE instead, it asks the running DDNet client itself: the client's console command "ping"
    /// (sent through its named pipe, cl_input_fifo) times a ping message over the game connection and logs
    /// "latency X". One ping at a time, so a slow answer is never timed from a later ping; 1 s without one is a loss.
    /// </summary>
    internal static class Ddnet
    {
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);

        static readonly byte[] GetInfo = { 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, (byte)'g', (byte)'i', (byte)'e', (byte)'3' };
        static readonly byte[] Info = { 255, 255, 255, 255, (byte)'i', (byte)'n', (byte)'f', (byte)'3' };

        public static int Run(Args a)
        {
            string list = a.Str("servers", null);
            if (list != null) return Pick(list, a.Str("out", null));
            if (a.Str("pipe", null) != null) return Client(a);
            string server = a.Str("server", null);
            if (server == null) { Console.Error.WriteLine("Pass --server IP:PORT."); return 2; }
            int seconds = Math.Max(1, a.Int("seconds", 20));
            int rate = Math.Max(1, Math.Min(25, a.Int("rate", 10)));
            string outFile = a.Str("out", null);
            var target = Parse(server);

            int count = seconds * rate;
            var sent = new long[count];
            var rtt = new double[count];
            for (int i = 0; i < count; i++) rtt[i] = -1;
            var slot = new int[256];   // token -> the latest request that carried it
            for (int i = 0; i < 256; i++) slot[i] = -1;
            var clock = Stopwatch.StartNew();
            double tick = 1000.0 / rate;
            string name = null;

            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                socket.Bind(new IPEndPoint(IPAddress.Any, 0));
                socket.Connect(target);
                socket.ReceiveTimeout = 500;
                int localPort = ((IPEndPoint)socket.LocalEndPoint).Port;
                bool done = false;
                var receiver = new Thread(() =>
                {
                    var buffer = new byte[2048];
                    while (!Volatile.Read(ref done))
                    {
                        int n;
                        try { n = socket.Receive(buffer); }
                        catch (SocketException) { continue; }
                        long now = clock.ElapsedTicks;
                        int token;
                        string serverName;
                        if (!Answer(buffer, n, out token, out serverName)) continue;
                        if (name == null) name = serverName;
                        int i;
                        lock (slot) i = slot[token & 255];
                        if (i >= 0 && rtt[i] < 0) rtt[i] = (now - sent[i]) * 1000.0 / Stopwatch.Frequency;
                    }
                }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
                receiver.Start();

                timeBeginPeriod(1);
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        double due = i * tick;
                        while (clock.Elapsed.TotalMilliseconds < due)
                        {
                            if (due - clock.Elapsed.TotalMilliseconds > 2) Thread.Sleep(1);
                            else Thread.SpinWait(40);
                        }
                        byte token = (byte)(i & 255);
                        lock (slot) slot[token] = i;
                        sent[i] = clock.ElapsedTicks;
                        try { socket.Send(Request(token)); }
                        catch (SocketException) { sent[i] = 0; }
                    }
                    Thread.Sleep(1000);   // late answers
                }
                finally { timeEndPeriod(1); }
                Volatile.Write(ref done, true);
                receiver.Join(1000);

                var answered = rtt.Where(r => r >= 0).OrderBy(r => r).ToList();
                int tried = sent.Count(s => s != 0);
                var report = new StringBuilder();
                report.AppendLine("Online game traffic: " + tried + " DDNet server-info requests to " + target + (name == null ? "" : " (" + name + ")")
                    + " from local port " + localPort + ", " + rate + " a second for " + seconds + " s.");
                report.AppendLine("Answered " + answered.Count + " (" + Percent(tried - answered.Count, tried) + " lost).");
                if (answered.Count > 0)
                {
                    double jitter = 0;
                    var inOrder = rtt.Where(r => r >= 0).ToList();
                    for (int i = 1; i < inOrder.Count; i++) jitter += Math.Abs(inOrder[i] - inOrder[i - 1]);
                    jitter /= Math.Max(1, inOrder.Count - 1);
                    report.AppendLine(string.Format("Round trip ms: median {0:0.00}, p95 {1:0.00}, p99 {2:0.00}, max {3:0.00}; jitter {4:0.00}.",
                        At(answered, 0.5), At(answered, 0.95), At(answered, 0.99), answered[answered.Count - 1], jitter));
                }
                Console.Write(report);
                if (outFile != null) File.WriteAllText(outFile, report.ToString());
            }
            return 0;
        }

        /// <summary>Five requests to each server, 200 ms apart; prints the median round trip of each, nearest first.</summary>
        static int Pick(string list, string outFile)
        {
            var results = new List<Tuple<double, string>>();
            foreach (var entry in list.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                IPEndPoint target;
                try { target = Parse(entry); }
                catch (FormatException) { continue; }
                var times = new List<double>();
                string name = null;
                using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    socket.Bind(new IPEndPoint(IPAddress.Any, 0));
                    socket.Connect(target);
                    socket.ReceiveTimeout = 400;
                    var buffer = new byte[2048];
                    for (int k = 0; k < 5; k++)
                    {
                        byte token = (byte)(17 + k);
                        var clock = Stopwatch.StartNew();
                        try
                        {
                            socket.Send(Request(token));
                            while (clock.ElapsedMilliseconds < 400)
                            {
                                int n = socket.Receive(buffer);
                                int got;
                                string serverName;
                                if (Answer(buffer, n, out got, out serverName) && got == token)
                                {
                                    times.Add(clock.Elapsed.TotalMilliseconds);
                                    name = name ?? serverName;
                                    break;
                                }
                            }
                        }
                        catch (SocketException) { }
                        Thread.Sleep(200);
                    }
                }
                times.Sort();
                results.Add(Tuple.Create(times.Count == 0 ? double.MaxValue : times[times.Count / 2],
                    entry + " " + (times.Count == 0 ? "no answer" : times[times.Count / 2].ToString("0.0") + " ms (" + times.Count + "/5)") + (name == null ? "" : " " + name)));
            }
            var text = string.Join(Environment.NewLine, results.OrderBy(r => r.Item1).Select(r => r.Item2)) + Environment.NewLine;
            Console.Write(text);
            if (outFile != null) File.WriteAllText(outFile, text);
            return 0;
        }

        /// <summary>The game's own pings: the client's "ping" command, one at a time, every --interval ms (100).</summary>
        static int Client(Args a)
        {
            string pipe = a.Str("pipe", null), logFile = a.Str("log", null), outFile = a.Str("out", null), label = a.Str("label", "");
            if (logFile == null) { Console.Error.WriteLine("Pass --log FILE (the client's logfile)."); return 2; }
            int seconds = Math.Max(1, a.Int("seconds", 20));
            int interval = Math.Max(20, a.Int("interval", 100));
            var times = new List<double>();
            int asked = 0, lost = 0;
            var pattern = new System.Text.RegularExpressions.Regex(@"latency ([0-9]+(?:\.[0-9]+)?)");
            using (var pipeStream = new System.IO.Pipes.NamedPipeClientStream(".", pipe, System.IO.Pipes.PipeDirection.Out))
            using (var log = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                pipeStream.Connect(5000);
                log.Seek(0, SeekOrigin.End);
                var reader = new StreamReader(log, Encoding.UTF8);
                var command = Encoding.ASCII.GetBytes("ping\n");
                var clock = Stopwatch.StartNew();
                string partial = "";
                timeBeginPeriod(1);
                try
                {
                    while (clock.Elapsed.TotalSeconds < seconds)
                    {
                        double sentAt = clock.Elapsed.TotalMilliseconds;
                        pipeStream.Write(command, 0, command.Length);
                        pipeStream.Flush();
                        asked++;
                        double got = -1;
                        while (got < 0 && clock.Elapsed.TotalMilliseconds - sentAt < 1000)
                        {
                            string chunk = reader.ReadToEnd();
                            if (chunk.Length == 0) { Thread.Sleep(1); continue; }
                            partial += chunk;
                            int end;
                            while ((end = partial.IndexOf('\n')) >= 0)
                            {
                                string line = partial.Substring(0, end);
                                partial = partial.Substring(end + 1);
                                var m = pattern.Match(line);
                                if (m.Success) got = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                            }
                        }
                        if (got < 0) lost++;
                        else times.Add(got);
                        double next = sentAt + interval;
                        while (clock.Elapsed.TotalMilliseconds < next) Thread.Sleep(1);
                    }
                }
                finally { timeEndPeriod(1); }
            }
            var report = new StringBuilder();
            report.AppendLine("DDNet's own pings" + (label.Length == 0 ? "" : " (" + label + ")") + ": " + asked + " over the game connection, one at a time, every "
                + interval + " ms for " + seconds + " s.");
            report.AppendLine("Answered " + times.Count + " (" + Percent(lost, asked) + " lost).");
            if (times.Count > 0)
            {
                double jitter = 0;
                for (int i = 1; i < times.Count; i++) jitter += Math.Abs(times[i] - times[i - 1]);
                jitter /= Math.Max(1, times.Count - 1);
                var sorted = times.OrderBy(t => t).ToList();
                report.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Round trip ms: median {0:0.00}, p95 {1:0.00}, p99 {2:0.00}, max {3:0.00}; jitter {4:0.00}.",
                    At(sorted, 0.5), At(sorted, 0.95), At(sorted, 0.99), sorted[sorted.Count - 1], jitter));
            }
            Console.Write(report);
            if (outFile != null) File.WriteAllText(outFile, report.ToString());
            return 0;
        }

        static byte[] Request(byte token)
        {
            var packet = new byte[GetInfo.Length + 1];
            Buffer.BlockCopy(GetInfo, 0, packet, 0, GetInfo.Length);
            packet[GetInfo.Length] = token;
            return packet;
        }

        /// <summary>An "inf3" answer: 6 bytes of header, the marker, then the token, version and name as text.</summary>
        static bool Answer(byte[] buffer, int n, out int token, out string name)
        {
            token = -1;
            name = null;
            const int at = 6;
            if (n < at + Info.Length + 2) return false;
            for (int i = 0; i < Info.Length; i++) if (buffer[at + i] != Info[i]) return false;
            var fields = new List<string>();
            int start = at + Info.Length;
            for (int i = start; i < n && fields.Count < 3; i++)
                if (buffer[i] == 0) { fields.Add(Encoding.UTF8.GetString(buffer, start, i - start)); start = i + 1; }
            if (fields.Count < 1 || !int.TryParse(fields[0], out token)) return false;
            if (fields.Count >= 3) name = fields[2];
            return true;
        }

        static IPEndPoint Parse(string text)
        {
            int colon = text.LastIndexOf(':');
            if (colon <= 0) throw new FormatException("IP:PORT expected: " + text);
            return new IPEndPoint(IPAddress.Parse(text.Substring(0, colon)), int.Parse(text.Substring(colon + 1)));
        }

        static double At(List<double> sorted, double q) { return sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))]; }

        static string Percent(int part, int whole) { return whole == 0 ? "0%" : (100.0 * part / whole).ToString("0.0") + "%"; }
    }
}
