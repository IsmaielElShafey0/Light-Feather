using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Threading;

namespace LightFeather
{
    /// <summary>Frame statistics of one game session, measured from the game's own Present calls.</summary>
    [DataContract]
    internal sealed class FrameSummary
    {
        [DataMember] public DateTime When;
        [DataMember] public double Minutes;
        [DataMember] public int Frames;
        [DataMember] public double AverageFps;
        /// <summary>1000 / the 99th percentile frame time: 99% of frames were faster than this.</summary>
        [DataMember] public double OnePercentLowFps;
        /// <summary>0 below 10,000 frames, where the 0.1% low rests on too few frames.</summary>
        [DataMember] public double PointOnePercentLowFps;
        [DataMember] public int Stutters;
        /// <summary>The rate a frame cap or V-Sync held the game at; 0 when it ran free.</summary>
        [DataMember] public int CappedAt;
        [DataMember] public bool Boosted;
        [DataMember] public string Process;

        public override string ToString()
        {
            string text = Math.Round(AverageFps) + " fps average, 1% low " + Math.Round(OnePercentLowFps) + " fps";
            if (PointOnePercentLowFps > 0) text += ", 0.1% low " + Math.Round(PointOnePercentLowFps) + " fps";
            text += ", " + Stutters + (Stutters == 1 ? " stutter" : " stutters") + " in "
                + (Minutes < 1 ? Math.Round(Minutes * 60) + " s" : Math.Round(Minutes) + " min");
            if (CappedAt > 0) text += " (held at " + CappedAt + " fps by a frame cap or V-Sync: the lows matter more than the average)";
            return text;
        }
    }

    /// <summary>
    /// Measures a game's frame rate the way PresentMon does: from the Present events that the DirectX runtimes
    /// write to Event Tracing for Windows. It never touches the game, so it is safe with anti-cheat. Covers
    /// DirectX 9 to 12; Vulkan and OpenGL games that present through the driver write no such events, and then
    /// there is simply no summary. Needs administrator rights, which Light Feather has. The trace session has a
    /// fixed name, so one left behind by a crash is found and stopped by the next start.
    /// (notes/smart-boost/research/measure.md, sections 2 and 3)
    /// </summary>
    internal static class FrameMeter
    {
        /// <summary>The trace session's name. A test sets its own, so it can run beside a --frame-test.</summary>
        internal static string SessionName = "LightFeather-FrameCapture";
        static readonly Guid DxgiGuid = new Guid("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
        static readonly Guid D3d9Guid = new Guid("783ACA0A-790E-4D7F-8451-AA850511C6B9");
        const ulong PresentKeywords = 0x8000000000000002UL;   // Events + the analytic channel bit

        static readonly object Gate = new object();
        static ulong session, trace;
        static IntPtr logfile, loggerName;
        static Thread processThread, analysisThread;
        static volatile bool capturing, broken;
        static long qpcFrequency;
        static DateTime startedAt;
        static int[] tracked = new int[0];   // replaced whole, never changed in place
        static bool trackAll;

        // The delegate stays referenced for the process lifetime: ETW keeps calling its pointer until ProcessTrace returns.
        static readonly EventRecordCallback Callback = OnEvent;

        public static bool Capturing { get { return capturing; } }

        const double RecentMs = 2000;
        /// <summary>
        /// How old a stream's newest frame may be and still count as showing frames now. ETW hands events over per CPU
        /// buffer, and a buffer that does not fill is flushed only once a second (FlushTimer): below about 1,000 fps the
        /// newest frame read was often over a second old (crisp.md, round thirteen).
        /// </summary>
        const int FreshSeconds = 3;
        static double recentFps;
        static volatile bool sawFrames;

        /// <summary>
        /// The game's frame rate over its last two seconds of frames shown in front, from its fastest stream that showed
        /// one in the last <see cref="FreshSeconds"/> seconds. 0 while it shows none just now (a loading screen, alt-tab)
        /// or has shown under two seconds of them; -1 when its frames cannot be read at all: not measuring, or no Present
        /// events from the game (Vulkan, OpenGL). Updated four times a second.
        /// </summary>
        public static double RecentFps
        {
            get { return !capturing || !sawFrames ? -1 : Volatile.Read(ref recentFps); }
        }

        /// <summary>
        /// Starts measuring the given processes (all processes when <paramref name="all"/> is set, for the test mode).
        /// Returns false, after one log line, when tracing is not possible here.
        /// </summary>
        public static bool Start(IEnumerable<int> pids, bool all, Action<string> log)
        {
            lock (Gate)
            {
                if (capturing) { Track(pids); return true; }
                if (broken || IntPtr.Size != 8) return false;
                Track(pids);
                trackAll = all;
                ResetState();
                StopNamedSession(log);

                IntPtr props = NewProperties(true);
                try
                {
                    uint rc = StartTraceW(out session, SessionName, props);
                    if (rc == ERROR_ALREADY_EXISTS) { StopNamedSession(log); rc = StartTraceW(out session, SessionName, props); }
                    if (rc != 0)
                    {
                        session = 0;
                        log(rc == ERROR_ACCESS_DENIED ? "Frame rate not measured: that needs administrator rights."
                            : rc == ERROR_NO_SYSTEM_RESOURCES ? "Frame rate not measured: Windows has no free trace sessions left."
                            : "Frame rate not measured: tracing failed (" + rc + ").");
                        return false;
                    }
                    var guid = new byte[16];
                    Marshal.Copy(props + 24, guid, 0, 16);   // Wnode.Guid, generated by ETW
                    var sessionGuid = new Guid(guid);

                    rc = Enable(DxgiGuid, sessionGuid, new ushort[] { 42, 43, 55, 56 });
                    uint rc9 = Enable(D3d9Guid, sessionGuid, new ushort[] { 1, 2 });
                    if (rc != 0 && rc9 != 0)
                    {
                        log(rc == ERROR_NO_SYSTEM_RESOURCES
                            ? "Frame rate not measured: other frame-rate tools already use every slot Windows allows."
                            : "Frame rate not measured: the DirectX events could not be turned on (" + rc + ").");
                        StopLocked(null);
                        return false;
                    }

                    logfile = Marshal.AllocHGlobal(LogfileSize);
                    Zero(logfile, LogfileSize);
                    loggerName = Marshal.StringToHGlobalUni(SessionName);
                    Marshal.WriteIntPtr(logfile, 8, loggerName);                                         // LoggerName
                    Marshal.WriteInt32(logfile, 28, PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_RAW_TIMESTAMP
                        | PROCESS_TRACE_MODE_EVENT_RECORD);                                             // ProcessTraceMode
                    Marshal.WriteIntPtr(logfile, 424, Marshal.GetFunctionPointerForDelegate(Callback));  // EventRecordCallback
                    trace = OpenTraceW(logfile);
                    if (trace == InvalidTrace)
                    {
                        int error = Marshal.GetLastWin32Error();
                        trace = 0;
                        log("Frame rate not measured: the trace could not be opened (" + error + ").");
                        StopLocked(null);
                        return false;
                    }
                    int clock = Marshal.ReadInt32(logfile, 392);        // LogfileHeader.ReservedFlags: 1 = QPC
                    long frequency = Marshal.ReadInt64(logfile, 376);   // LogfileHeader.PerfFreq
                    if (clock != 1)
                    {
                        log("Frame rate not measured: the trace clock is not the performance counter (" + clock + ").");
                        StopLocked(null);
                        return false;
                    }
                    qpcFrequency = frequency > 0 ? frequency : Stopwatch.Frequency;

                    capturing = true;
                    startedAt = DateTime.Now;
                    ulong handle = trace;
                    processThread = new Thread(() => ProcessTrace(new[] { handle }, 1, IntPtr.Zero, IntPtr.Zero))
                    { IsBackground = true, Name = "Light Feather frame events", Priority = ThreadPriority.AboveNormal };
                    processThread.Start();
                    analysisThread = new Thread(Analyze) { IsBackground = true, Name = "Light Feather frame analysis" };
                    analysisThread.Start();
                    return true;
                }
                finally { Marshal.FreeHGlobal(props); }
            }
        }

        /// <summary>Sets the processes whose frames count, for example when the game starts a second process.</summary>
        public static void Track(IEnumerable<int> pids)
        {
            var list = new List<int>();
            if (pids != null) foreach (int pid in pids) if (pid > 0 && !list.Contains(pid)) list.Add(pid);
            Volatile.Write(ref tracked, list.ToArray());
        }

        /// <summary>Stops measuring and returns the game's busiest stream, or null when there were too few frames.</summary>
        public static FrameSummary Stop(Action<string> log)
        {
            lock (Gate)
            {
                if (!capturing) return null;
                StopLocked(log);
                var best = BestStream();
                if (best == null || best.Count < MinFrames) return null;
                var summary = Compute(best.ToArray());
                summary.When = startedAt;
                summary.Process = best.Name;
                return summary;
            }
        }

        /// <summary>For the test mode: every stream with enough frames, busiest first.</summary>
        public static List<KeyValuePair<string, FrameSummary>> StopAll(Action<string> log)
        {
            var result = new List<KeyValuePair<string, FrameSummary>>();
            lock (Gate)
            {
                if (!capturing) return result;
                StopLocked(log);
                var list = new List<FrameStream>(streams.Values);
                list.Sort((a, b) => b.Count.CompareTo(a.Count));
                foreach (var s in list)
                {
                    if (s.Count < MinFrames) continue;
                    var summary = Compute(s.ToArray());
                    summary.When = startedAt;
                    summary.Process = s.Name;
                    result.Add(new KeyValuePair<string, FrameSummary>(s.Name + " (pid " + s.Pid + ", " + (s.Dxgi ? "DXGI" : "Direct3D 9")
                        + ", pauses " + s.Pauses + ", hidden " + s.Occluded + ", late " + s.Late + ")", summary));
                }
            }
            return result;
        }

        /// <summary>Stops a session that a crashed Light Feather left running. Cheap when there is none.</summary>
        public static void CleanUpLeftover(Action<string> log)
        {
            lock (Gate) if (!capturing) StopNamedSession(log);
        }

        // ------------------------------------------------------------ session control (caller holds Gate)

        static void StopLocked(Action<string> log)
        {
            capturing = false;
            if (session != 0)
            {
                Guid dxgi = DxgiGuid, d3d9 = D3d9Guid;
                EnableTraceEx2(session, ref dxgi, EVENT_CONTROL_CODE_DISABLE_PROVIDER, 0, 0, 0, 0, IntPtr.Zero);
                EnableTraceEx2(session, ref d3d9, EVENT_CONTROL_CODE_DISABLE_PROVIDER, 0, 0, 0, 0, IntPtr.Zero);
                IntPtr props = NewProperties(false);
                try
                {
                    if (ControlTraceW(session, null, props, EVENT_TRACE_CONTROL_QUERY) == 0)
                    {
                        int lost = Marshal.ReadInt32(props, 88) + Marshal.ReadInt32(props, 100);   // EventsLost + RealTimeBuffersLost
                        if (lost > 0 && log != null) log("Frame measurement lost " + lost + " events or buffers; the numbers may be slightly off.");
                    }
                    ControlTraceW(session, null, props, EVENT_TRACE_CONTROL_STOP);
                }
                finally { Marshal.FreeHGlobal(props); }
                session = 0;
            }
            if (trace != 0)
            {
                CloseTrace(trace);   // ERROR_CTX_CLOSE_PENDING: ProcessTrace finishes the queued events first
                trace = 0;
            }
            bool processDone = processThread == null || processThread.Join(5000);
            if (analysisThread != null) analysisThread.Join(5000);
            processThread = analysisThread = null;
            if (!processDone)
            {
                // Native code may still call back into the buffers: keep them, and measure no more this run.
                broken = true;
                if (log != null) log("Frame measurement did not stop in time; it stays off until Light Feather restarts.");
                return;
            }
            Drain();   // whatever arrived after the analysis thread's last pass
            if (logfile != IntPtr.Zero) { Marshal.FreeHGlobal(logfile); logfile = IntPtr.Zero; }
            if (loggerName != IntPtr.Zero) { Marshal.FreeHGlobal(loggerName); loggerName = IntPtr.Zero; }
        }

        static void StopNamedSession(Action<string> log)
        {
            if (IntPtr.Size != 8) return;
            IntPtr props = NewProperties(false);
            try
            {
                if (ControlTraceW(0, SessionName, props, EVENT_TRACE_CONTROL_STOP) == 0 && log != null)
                    log("Stopped a frame measurement left running by an earlier Light Feather.");
            }
            finally { Marshal.FreeHGlobal(props); }
        }

        static uint Enable(Guid provider, Guid sessionGuid, ushort[] ids)
        {
            IntPtr parameters = NewEnableParameters(sessionGuid, ids);
            try { return EnableTraceEx2(session, ref provider, EVENT_CONTROL_CODE_ENABLE_PROVIDER, 5, PresentKeywords, 0, 0, parameters); }
            finally { Marshal.FreeHGlobal(parameters); }   // ETW copies the filter
        }

        /// <summary>EVENT_TRACE_PROPERTIES (120 bytes, x64) followed by room for the session and file names.</summary>
        static IntPtr NewProperties(bool forStart)
        {
            IntPtr p = Marshal.AllocHGlobal(PropertiesTotal);
            Zero(p, PropertiesTotal);
            Marshal.WriteInt32(p, 0, PropertiesTotal);   // Wnode.BufferSize
            Marshal.WriteInt32(p, 40, 1);                // Wnode.ClientContext: QPC time stamps
            Marshal.WriteInt32(p, 44, WNODE_FLAG_TRACED_GUID);
            Marshal.WriteInt32(p, 116, PropertiesSize);  // LoggerNameOffset
            if (forStart)
            {
                Marshal.WriteInt32(p, 48, 64);           // BufferSize, KB
                Marshal.WriteInt32(p, 52, 0);            // MinimumBuffers: ETW uses 2 per CPU
                Marshal.WriteInt32(p, 56, 128);          // MaximumBuffers: at most 8 MB
                Marshal.WriteInt32(p, 64, EVENT_TRACE_REAL_TIME_MODE);
                Marshal.WriteInt32(p, 68, 1);            // FlushTimer, seconds
            }
            else Marshal.WriteInt32(p, 112, PropertiesSize + NameChars * 2);   // LogFileNameOffset: room for a returned name
            return p;
        }

        /// <summary>ENABLE_TRACE_PARAMETERS (48) + one EVENT_FILTER_DESCRIPTOR (16) + EVENT_FILTER_EVENT_ID with the wanted IDs.</summary>
        static IntPtr NewEnableParameters(Guid sessionGuid, ushort[] ids)
        {
            int filterSize = 4 + 2 * ids.Length;   // must agree with Count
            int total = 48 + 16 + filterSize;
            IntPtr p = Marshal.AllocHGlobal(total);
            Zero(p, total);
            IntPtr descriptor = p + 48, filter = p + 64;
            Marshal.WriteByte(filter, 0, 1);                       // FilterIn
            Marshal.WriteInt16(filter, 2, (short)ids.Length);      // Count
            for (int i = 0; i < ids.Length; i++) Marshal.WriteInt16(filter, 4 + 2 * i, (short)ids[i]);
            Marshal.WriteInt64(descriptor, 0, filter.ToInt64());   // Ptr
            Marshal.WriteInt32(descriptor, 8, filterSize);         // Size
            Marshal.WriteInt32(descriptor, 12, unchecked((int)EVENT_FILTER_TYPE_EVENT_ID));
            Marshal.WriteInt32(p, 0, ENABLE_TRACE_PARAMETERS_VERSION_2);
            Marshal.WriteInt32(p, 4, EVENT_ENABLE_PROPERTY_IGNORE_KEYWORD_0);
            Marshal.Copy(sessionGuid.ToByteArray(), 0, p + 12, 16);   // SourceId
            Marshal.WriteIntPtr(p, 32, descriptor);                   // EnableFilterDesc
            Marshal.WriteInt32(p, 40, 1);                             // FilterDescCount
            return p;
        }

        static void Zero(IntPtr p, int size)
        {
            for (int i = 0; i + 8 <= size; i += 8) Marshal.WriteInt64(p, i, 0);
            for (int i = size & ~7; i < size; i++) Marshal.WriteByte(p, i, 0);
        }

        // ------------------------------------------------------------ event callback (ProcessTrace thread)

        struct PresentRecord
        {
            public int Pid, Tid;
            public long Start, Stop, SwapChain;
            public uint Flags;
            public bool Dxgi;
            public byte Status;   // 0 shown, 1 hidden (window occluded or mode change), 2 failed
        }

        const int Slots = 1024;   // open presents, direct-mapped on thread ID
        static readonly int[] openTid = new int[Slots];
        static readonly PresentRecord[] open = new PresentRecord[Slots];
        const int RingSize = 1 << 14;   // 16,384 presents: 16 s of headroom at 1000 fps, drained every 250 ms
        static readonly PresentRecord[] ring = new PresentRecord[RingSize];
        static long written, read, dropped;

        static readonly long DxgiLow = BitConverter.ToInt64(DxgiGuid.ToByteArray(), 0), DxgiHigh = BitConverter.ToInt64(DxgiGuid.ToByteArray(), 8);
        static readonly long D3d9Low = BitConverter.ToInt64(D3d9Guid.ToByteArray(), 0), D3d9High = BitConverter.ToInt64(D3d9Guid.ToByteArray(), 8);

        /// <summary>EVENT_RECORD (x64): no allocation, no locks, no exception may escape.</summary>
        static void OnEvent(IntPtr record)
        {
            try
            {
                long g0 = Marshal.ReadInt64(record, 24), g1 = Marshal.ReadInt64(record, 32);   // ProviderId
                bool dxgi = g0 == DxgiLow && g1 == DxgiHigh;
                if (!dxgi && !(g0 == D3d9Low && g1 == D3d9High)) return;

                int pid = Marshal.ReadInt32(record, 12);
                if (!trackAll && !IsTracked(pid)) return;
                int id = (ushort)Marshal.ReadInt16(record, 40);
                int tid = Marshal.ReadInt32(record, 8);
                long time = Marshal.ReadInt64(record, 16);                    // raw QPC ticks
                bool is32 = (Marshal.ReadInt16(record, 4) & 0x20) != 0;      // EVENT_HEADER_FLAG_32_BIT_HEADER
                int length = (ushort)Marshal.ReadInt16(record, 86);           // UserDataLength
                IntPtr data = Marshal.ReadIntPtr(record, 96);                 // UserData
                int pointer = is32 ? 4 : 8;

                if (dxgi ? (id == 42 || id == 55) : id == 1)
                {
                    if (length < pointer + 4) return;
                    long swapChain = is32 ? (uint)Marshal.ReadInt32(data, 0) : Marshal.ReadInt64(data, 0);
                    uint flags = (uint)Marshal.ReadInt32(data, pointer);
                    PresentStart(pid, tid, time, swapChain, flags, dxgi);
                }
                else if (dxgi ? (id == 43 || id == 56) : id == 2)
                {
                    if (length < 4) return;
                    PresentStop(tid, time, (uint)Marshal.ReadInt32(data, 0), dxgi);
                }
            }
            catch { }
        }

        static bool IsTracked(int pid)
        {
            var list = Volatile.Read(ref tracked);
            for (int i = 0; i < list.Length; i++) if (list[i] == pid) return true;
            return false;
        }

        static int Slot(int tid) { return (tid >> 2) & (Slots - 1); }   // thread IDs are multiples of 4

        static void PresentStart(int pid, int tid, long time, long swapChain, uint flags, bool dxgi)
        {
            int i = Slot(tid);
            // DXGI_PRESENT_TEST only asks whether the window is still visible; it shows nothing. (In Direct3D 9 the
            // same bit means DONOTWAIT, a real present.)
            if (dxgi && (flags & 0x1) != 0) { if (openTid[i] == tid) openTid[i] = 0; return; }
            openTid[i] = tid;
            open[i] = new PresentRecord { Pid = pid, Tid = tid, Start = time, SwapChain = swapChain, Flags = flags, Dxgi = dxgi };
        }

        static void PresentStop(int tid, long time, uint result, bool dxgi)
        {
            int i = Slot(tid);
            if (openTid[i] != tid) return;   // a stop without its start
            openTid[i] = 0;
            var r = open[i];
            r.Stop = time;
            bool hidden = dxgi ? (result == DXGI_STATUS_OCCLUDED || result == DXGI_STATUS_NO_DESKTOP_ACCESS || result == DXGI_STATUS_MODE_CHANGE_IN_PROGRESS)
                : result == S_PRESENT_OCCLUDED;
            r.Status = (byte)((int)result < 0 ? 2 : hidden ? 1 : 0);
            long w = written;
            if (w - Volatile.Read(ref read) >= RingSize) { dropped++; return; }
            ring[w & (RingSize - 1)] = r;
            Volatile.Write(ref written, w + 1);
        }

        // ------------------------------------------------------------ analysis (its own thread, then Stop)

        const int MinFrames = 300;
        const double PauseMs = 1000;   // a longer gap is a loading screen, alt-tab or freeze: counted, not a frame

        struct StreamKey : IEquatable<StreamKey>
        {
            public int Pid; public long SwapChain;
            public bool Equals(StreamKey other) { return Pid == other.Pid && SwapChain == other.SwapChain; }
            public override bool Equals(object obj) { return obj is StreamKey && Equals((StreamKey)obj); }
            public override int GetHashCode() { return Pid * 397 ^ SwapChain.GetHashCode(); }
        }

        sealed class FrameStream
        {
            public int Pid; public bool Dxgi; public string Name;
            public long Previous;   // start of the last counted present; 0 ends the span
            public long LastAt;     // start of the last counted frame, for RecentFps
            public int SpanFrom;    // the first frame of the current unbroken span
            public int Count, Pauses, Occluded, Late;
            readonly List<float[]> chunks = new List<float[]>();
            const int ChunkSize = 16384;   // 64 KB, below the large-object heap threshold

            public void Add(float ms)
            {
                int at = Count % ChunkSize;
                if (at == 0) chunks.Add(new float[ChunkSize]);
                chunks[chunks.Count - 1][at] = ms;
                Count++;
            }

            /// <summary>Frames a second over the newest frames of the current span that add up to <paramref name="windowMs"/>; 0 with fewer.</summary>
            public double Rate(double windowMs)
            {
                double sum = 0;
                int n = 0;
                for (int i = Count - 1; i >= SpanFrom && sum < windowMs; i--, n++) sum += chunks[i / ChunkSize][i % ChunkSize];
                return sum >= windowMs ? n * 1000.0 / sum : 0;
            }

            public float[] ToArray()
            {
                var all = new float[Count];
                for (int c = 0, done = 0; c < chunks.Count; c++)
                {
                    int n = Math.Min(ChunkSize, Count - done);
                    Array.Copy(chunks[c], 0, all, done, n);
                    done += n;
                }
                return all;
            }
        }

        static readonly Dictionary<StreamKey, FrameStream> streams = new Dictionary<StreamKey, FrameStream>();
        // Spans in which no tracked process owned the foreground window, in QPC ticks; To = 0 while still open.
        static readonly List<long[]> background = new List<long[]>();
        static bool wasInFront = true;

        static void ResetState()
        {
            Array.Clear(openTid, 0, Slots);
            written = read = dropped = 0;
            Volatile.Write(ref recentFps, 0);
            sawFrames = false;
            streams.Clear();
            background.Clear();
            wasInFront = true;
        }

        static void Analyze()
        {
            while (capturing)
            {
                try
                {
                    if (!trackAll) WatchForeground();
                    Drain();
                }
                catch { }
                Thread.Sleep(250);
            }
        }

        /// <summary>Frames rendered while the game is in the background (alt-tab) are left out of its numbers.</summary>
        static void WatchForeground()
        {
            uint pid = 0;
            IntPtr window = GetForegroundWindow();
            if (window != IntPtr.Zero) GetWindowThreadProcessId(window, out pid);
            bool inFront = pid != 0 && IsTracked((int)pid);
            if (inFront == wasInFront) return;
            long now = Stopwatch.GetTimestamp();
            lock (background)
            {
                if (!inFront) background.Add(new[] { now, 0L });
                else if (background.Count > 0) background[background.Count - 1][1] = now;
            }
            wasInFront = inFront;
        }

        static bool InBackground(long time)
        {
            lock (background)
                foreach (var span in background)
                    if (time >= span[0] && (span[1] == 0 || time < span[1])) return true;
            return false;
        }

        static void Drain()
        {
            long end = Volatile.Read(ref written);
            for (long i = read; i < end; i++)
            {
                var r = ring[i & (RingSize - 1)];
                var key = new StreamKey { Pid = r.Pid, SwapChain = r.SwapChain };
                FrameStream s;
                if (!streams.TryGetValue(key, out s))
                {
                    s = new FrameStream { Pid = r.Pid, Dxgi = r.Dxgi, Name = ProcessName(r.Pid) };
                    streams[key] = s;
                }
                if (r.Status == 2) continue;                                       // failed: nothing shown
                if (r.Status == 1) { s.Occluded++; s.Previous = 0; continue; }     // hidden: ends the span
                if (!trackAll && InBackground(r.Start)) { s.Previous = 0; continue; }
                if (s.Previous != 0)
                {
                    double ms = (r.Start - s.Previous) * 1000.0 / qpcFrequency;
                    if (ms <= 0) { s.Late++; continue; }
                    if (ms > PauseMs) { s.Pauses++; s.SpanFrom = s.Count; }
                    else
                    {
                        s.Add((float)ms);
                        s.LastAt = r.Start;
                        if (!trackAll && !sawFrames && IsTracked(s.Pid)) sawFrames = true;
                    }
                }
                else s.SpanFrom = s.Count;
                s.Previous = r.Start;
            }
            Volatile.Write(ref read, end);
            PublishRecent();
        }

        /// <summary>RecentFps: the fastest tracked stream that showed a frame in the last <see cref="FreshSeconds"/> seconds.</summary>
        static void PublishRecent()
        {
            if (trackAll) return;
            long now = Stopwatch.GetTimestamp();   // the same clock as the events' raw time stamps (QPC)
            double best = 0;
            foreach (var s in streams.Values)
            {
                if (s.LastAt == 0 || now - s.LastAt > FreshSeconds * qpcFrequency || !IsTracked(s.Pid)) continue;
                double rate = s.Rate(RecentMs);
                if (rate > best) best = rate;
            }
            Volatile.Write(ref recentFps, best);
        }

        static string ProcessName(int pid)
        {
            try { using (var p = System.Diagnostics.Process.GetProcessById(pid)) return p.ProcessName + ".exe"; }
            catch { return "pid " + pid; }
        }

        static FrameStream BestStream()
        {
            FrameStream best = null;
            foreach (var s in streams.Values)
                if (s.Count > 0 && (trackAll || IsTracked(s.Pid)) && (best == null || s.Count > best.Count)) best = s;
            return best;
        }

        /// <summary>The statistics from measure.md section 3, on the frame times in ms.</summary>
        static FrameSummary Compute(float[] ft)
        {
            int n = ft.Length;
            double total = 0;
            foreach (var f in ft) total += f;
            var sorted = (float[])ft.Clone();
            Array.Sort(sorted);
            Func<double, double> at = q => sorted[Math.Min(n - 1, Math.Max(0, (int)Math.Ceiling(q * n) - 1))];
            double median = at(0.50), p99 = at(0.99);

            // A stutter is a frame far slower than the session's typical one: more than 2.5 times the median and 8 ms over it.
            double stutterAt = Math.Max(2.5 * median, median + 8);
            int stutters = 0;
            foreach (var f in ft) if (f > stutterAt) stutters++;

            // Held by a cap or V-Sync when nearly every frame takes the same time.
            double p5 = at(0.05), p95 = at(0.95);
            int capped = p5 >= median * 0.97 && p95 <= median * 1.03 ? (int)Math.Round(1000 / median) : 0;

            return new FrameSummary
            {
                Frames = n,
                Minutes = total / 60000,
                AverageFps = 1000.0 * n / total,
                OnePercentLowFps = 1000 / p99,
                PointOnePercentLowFps = n >= 10000 ? 1000 / at(0.999) : 0,
                Stutters = stutters,
                CappedAt = capped,
            };
        }

        // ------------------------------------------------------------ advapi32 (x64 layouts from measure.md 2.4)

        const int PropertiesSize = 120, NameChars = 1024, FileChars = 260;
        const int PropertiesTotal = PropertiesSize + (NameChars + FileChars) * 2;
        const int LogfileSize = 448;
        const ulong InvalidTrace = ulong.MaxValue;
        const int WNODE_FLAG_TRACED_GUID = 0x00020000, EVENT_TRACE_REAL_TIME_MODE = 0x00000100;
        const int PROCESS_TRACE_MODE_REAL_TIME = 0x00000100, PROCESS_TRACE_MODE_RAW_TIMESTAMP = 0x00001000, PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;
        const uint EVENT_CONTROL_CODE_DISABLE_PROVIDER = 0, EVENT_CONTROL_CODE_ENABLE_PROVIDER = 1;
        const uint EVENT_TRACE_CONTROL_QUERY = 0, EVENT_TRACE_CONTROL_STOP = 1;
        const int ENABLE_TRACE_PARAMETERS_VERSION_2 = 2, EVENT_ENABLE_PROPERTY_IGNORE_KEYWORD_0 = 0x10;
        const uint EVENT_FILTER_TYPE_EVENT_ID = 0x80000200;
        const uint ERROR_ACCESS_DENIED = 5, ERROR_ALREADY_EXISTS = 183, ERROR_NO_SYSTEM_RESOURCES = 1450;
        const uint DXGI_STATUS_OCCLUDED = 0x087A0001, DXGI_STATUS_NO_DESKTOP_ACCESS = 0x087A0005, DXGI_STATUS_MODE_CHANGE_IN_PROGRESS = 0x087A0008;
        const uint S_PRESENT_OCCLUDED = 0x08760868;

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate void EventRecordCallback(IntPtr eventRecord);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint StartTraceW(out ulong sessionHandle, string sessionName, IntPtr properties);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint ControlTraceW(ulong sessionHandle, string sessionName, IntPtr properties, uint controlCode);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        static extern uint EnableTraceEx2(ulong sessionHandle, ref Guid providerId, uint controlCode, byte level,
            ulong matchAnyKeyword, ulong matchAllKeyword, uint timeoutMs, IntPtr enableParameters);

        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        static extern ulong OpenTraceW(IntPtr logfile);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        static extern uint ProcessTrace([In] ulong[] handles, uint handleCount, IntPtr startTime, IntPtr endTime);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        static extern uint CloseTrace(ulong traceHandle);

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    }
}
