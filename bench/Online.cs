using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FrameBench
{
    /// <summary>
    /// A fake online game's network traffic: one small UDP packet per tick, 64 a second as many shooters send, to a
    /// server that answers each one. The server is a DNS server, the router's unless --server names another, because
    /// every home has one that answers: each packet is a DNS query and each answer stands for a server update. Reports
    /// round trips, jitter and losses, and its local port, so a packet capture can tell its packets from the rest
    /// (Light Feather's network priority marks a game's packets DSCP 46).
    /// </summary>
    internal static class Online
    {
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);

        public static int Run(Args a)
        {
            int seconds = Math.Max(1, a.Int("seconds", 20));
            int rate = Math.Max(1, Math.Min(500, a.Int("rate", 64)));
            int port = a.Int("port", 53);
            string name = a.Str("name", "example.com");
            string outFile = a.Str("out", null);
            IPAddress server = a.Str("server", null) != null ? IPAddress.Parse(a.Str("server", null)) : Gateway();
            if (server == null) { Console.Error.WriteLine("No default gateway: pass --server."); return 2; }

            int count = seconds * rate;
            var sent = new long[count];
            var rtt = new double[count];
            for (int i = 0; i < count; i++) rtt[i] = -1;
            var clock = Stopwatch.StartNew();
            double tick = 1000.0 / rate;

            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                socket.Bind(new IPEndPoint(IPAddress.Any, 0));
                socket.Connect(new IPEndPoint(server, port));
                socket.ReceiveTimeout = 500;
                int localPort = ((IPEndPoint)socket.LocalEndPoint).Port;
                bool done = false;

                var receiver = new Thread(() =>
                {
                    var buffer = new byte[1500];
                    while (!Volatile.Read(ref done))
                    {
                        int n;
                        try { n = socket.Receive(buffer); }
                        catch (SocketException) { continue; }
                        long now = clock.ElapsedTicks;
                        if (n < 2) continue;
                        int id = (buffer[0] << 8) | buffer[1];
                        // The 16-bit ID wraps every 65,536 packets: the latest packet with that ID is the one answered.
                        for (int i = id; i < count; i += 65536)
                        {
                            if (sent[i] == 0 || rtt[i] >= 0) continue;
                            if (i + 65536 < count && sent[i + 65536] != 0) continue;
                            rtt[i] = (now - sent[i]) * 1000.0 / Stopwatch.Frequency;
                            break;
                        }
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
                        var query = Query((ushort)(i & 0xFFFF), name);
                        sent[i] = clock.ElapsedTicks;
                        try { socket.Send(query); }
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
                report.AppendLine("Online game traffic: " + tried + " packets to " + server + ":" + port + " from local port " + localPort
                    + ", " + rate + " a second for " + seconds + " s.");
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

        /// <summary>A DNS query for an A record, with the packet's number as its ID.</summary>
        static byte[] Query(ushort id, string name)
        {
            var q = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in name.Split('.'))
            {
                q.Add((byte)label.Length);
                q.AddRange(Encoding.ASCII.GetBytes(label));
            }
            q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
            return q.ToArray();
        }

        static IPAddress Gateway()
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().GatewayAddresses)
                .Select(g => g.Address)
                .FirstOrDefault(g => g != null && g.AddressFamily == AddressFamily.InterNetwork && !g.Equals(IPAddress.Any));
        }

        static double At(List<double> sorted, double q) { return sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))]; }

        static string Percent(int part, int whole) { return whole == 0 ? "0%" : (100.0 * part / whole).ToString("0.0") + "%"; }
    }
}
