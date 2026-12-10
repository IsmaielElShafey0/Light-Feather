using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace LightFeather
{
    /// <summary>
    /// Lets the sharpening run only while it takes no frames from the game. Sharpening runs beside the game on the same
    /// card: Windows' capture of the game's window costs about 0.7 ms of the 3D engine per screen refresh and the
    /// filter 0.15 ms more (crisp.md, round nine). On ULTRAKILL that took nothing from the game while it ran at up to
    /// 1.5 times the screen's refresh rate with the card mostly idle; it took frames when the game ran faster, or kept
    /// the card busy (crisp.md, rounds ten to twelve). So two rules, checked about once a second, must both allow it:
    /// <list type="bullet">
    /// <item>Frame rate: the game's (FrameMeter, from its own Present events) is at most 1.5 times the screen's refresh
    /// rate (<see cref="FrameCap.For"/>, with a cap's own spread), for <see cref="FrameSeconds"/> readings in a row; or
    /// it cannot be read (Vulkan, OpenGL) and Light Feather's NVIDIA cap was in place when the game started. A game that
    /// runs faster, or whose rate cannot be read, gets the cap from its next launch (<see cref="WantsCap"/>).</item>
    /// <item>Graphics card: its 3D engine stays under <see cref="ResumeBelow"/>% busy for <see cref="StartSeconds"/>
    /// seconds before the sharpening first starts, and <see cref="ResumeSeconds"/> after a pause, which leaves room for
    /// the sharpening's own share; at <see cref="PauseAt"/>% or more for <see cref="PauseSeconds"/> seconds while it
    /// runs, it stops. Readings come from Windows' GPU engine counters, which need no admin rights.</item>
    /// </list>
    /// </summary>
    internal sealed class SharpenGuard : IDisposable
    {
        public const double PauseAt = 85, ResumeBelow = 65;
        public const int PauseSeconds = 3, StartSeconds = 3, ResumeSeconds = 10, FrameSeconds = 3, UnknownSeconds = 5;
        /// <summary>A frame rate this far over the limit still counts as held at it: a cap's own spread.</summary>
        const double Slack = 1.05;

        readonly string title;
        readonly GpuBusy gpu = new GpuBusy();
        bool gpuAllows, gpuStarted, gpuSaid;
        int over, under, busyFor;
        bool frameAllows;
        int held, fast, unknown;
        string frameSaid;   // the last reason given for waiting, so each is said once

        /// <param name="title">The game's name, for the log.</param>
        public SharpenGuard(string title) { this.title = title; }

        /// <summary>The sharpening is kept off for the game.</summary>
        public bool Paused { get { return !gpuAllows || !frameAllows; } }

        /// <summary>The latest reading of the card's 3D engine, in percent; negative before the first one.</summary>
        public double Busy { get; private set; } = -1;

        /// <summary>The game runs too fast, or its rate cannot be read: holding it at the limit from its next launch would let the sharpening run.</summary>
        public bool WantsCap { get; private set; }

        /// <summary>
        /// Call about once a second. False while the sharpening should stay off. <paramref name="change"/> gets a line
        /// for the log when that changes.
        /// </summary>
        /// <param name="pids">The game's processes: the card they draw on is the one read.</param>
        /// <param name="sharpening">The sharpening runs now.</param>
        /// <param name="fps">The game's frame rate now (<see cref="FrameMeter.RecentFps"/>): 0 when it shows no frames at the
        /// moment (a loading screen), which changes nothing; negative when its frames cannot be read at all.</param>
        /// <param name="limit">The fastest frame rate at which the sharpening is free (<see cref="FrameCap.For"/>); 0 when the screen's rate is unknown.</param>
        /// <param name="capped">Light Feather's NVIDIA cap was in place when the game started, so the driver holds it at <paramref name="limit"/>.</param>
        public bool Allow(ICollection<uint> pids, bool sharpening, double fps, int limit, bool capped, out string change)
        {
            change = null;
            bool frames = CheckFrames(fps, limit, capped, ref change);
            bool card = CheckCard(pids, sharpening, frames, ref change);
            return frames && card;
        }

        bool CheckFrames(double fps, int limit, bool capped, ref string change)
        {
            if (limit <= 0) { frameAllows = true; WantsCap = false; return true; }   // no screen rate to judge against
            if (fps > 0)
            {
                unknown = 0;
                if (fps <= limit * Slack) { held++; fast = 0; } else { fast++; held = 0; }
                if (!frameAllows && held >= FrameSeconds)
                {
                    frameAllows = true;
                    WantsCap = false;
                    if (frameSaid != null) Add(ref change, string.Format("Sharpening can run: {0} runs at {1:0} fps now, so it costs the game no frames.", title, fps));
                    frameSaid = null;
                }
                else if (fast >= FrameSeconds)
                {
                    frameAllows = false;
                    WantsCap = true;
                    if (frameSaid != "fast")
                        Add(ref change, string.Format("Sharpening waits: {0} runs at {1:0} fps, more than 1.5 times the screen's refresh rate ({2} fps), so sharpening would take frames from it. "
                            + "It runs while the game is held at {2} fps or less: with NVIDIA graphics Light Feather holds it there from its next launch; otherwise set that cap in the game.", title, fps, limit));
                    frameSaid = "fast";
                }
            }
            else if (fps < 0)
            {
                held = fast = 0;
                if (capped)
                {
                    WantsCap = false;
                    if (!frameAllows && frameSaid != null) Add(ref change, string.Format("Sharpening can run: {0} is held at {1} fps since its launch, so it costs the game no frames.", title, limit));
                    if (!frameAllows) frameSaid = null;
                    frameAllows = true;
                }
                else if (++unknown >= UnknownSeconds)
                {
                    frameAllows = false;
                    WantsCap = true;
                    if (frameSaid != "unknown")
                        Add(ref change, string.Format("Sharpening waits: {0}'s frame rate cannot be read, so Light Feather cannot tell whether sharpening would take frames from it. "
                            + "With NVIDIA graphics it runs from the game's next launch, when Light Feather holds the game at {1} fps.", title, limit));
                    frameSaid = "unknown";
                }
            }
            return frameAllows;   // 0: no frames just now, so nothing to judge
        }

        /// <param name="frames">The frame rate allows the sharpening: only then is a busy card worth a line.</param>
        bool CheckCard(ICollection<uint> pids, bool sharpening, bool frames, ref string change)
        {
            double busy;
            if (!gpu.Read(pids, out busy)) return gpu.Available ? gpuAllows : (gpuAllows = true);   // no counters at all: nothing to judge
            Busy = busy;
            if (gpuAllows)
            {
                over = sharpening && busy >= PauseAt ? over + 1 : 0;
                if (over >= PauseSeconds)
                {
                    gpuAllows = false;
                    under = 0;
                    Add(ref change, string.Format("Sharpening paused: the game keeps the graphics card {0:0}% busy, and sharpening would take frames from it. It comes back when the card has room.", busy));
                }
                return gpuAllows;
            }
            under = busy < ResumeBelow ? under + 1 : 0;
            busyFor = busy < ResumeBelow ? 0 : busyFor + 1;
            if (under >= (gpuStarted ? ResumeSeconds : StartSeconds))
            {
                if (gpuStarted) Add(ref change, string.Format("Sharpening back on: the graphics card has room again ({0:0}% busy).", busy));
                else if (gpuSaid) Add(ref change, string.Format("Sharpening can run: the graphics card has room now ({0:0}% busy).", busy));
                gpuAllows = gpuStarted = true;
                over = 0;
            }
            else if (!gpuStarted && !gpuSaid && frames && busyFor >= StartSeconds)
            {
                gpuSaid = true;
                Add(ref change, string.Format("Sharpening waits: the game keeps the graphics card {0:0}% busy, and sharpening would take frames from it. It starts when the card has room.", busy));
            }
            return gpuAllows;
        }

        static void Add(ref string change, string line) { change = change == null ? line : change + " " + line; }

        public void Dispose() { gpu.Dispose(); }
    }

    /// <summary>
    /// How busy the 3D engine of the graphics card a game draws on is, from the "GPU Engine" performance counters:
    /// every process's share added up, on the card where the game's processes have the most. Two readings make a rate,
    /// so the first <see cref="Read"/> only starts the count.
    /// </summary>
    internal sealed class GpuBusy : IDisposable
    {
        const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000, PDH_MORE_DATA = 0x800007D2;
        static readonly Regex Instance = new Regex(@"^pid_(\d+)_luid_(0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)_", RegexOptions.Compiled);

        IntPtr query, counter;
        bool primed, broken;

        public GpuBusy()
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) { broken = true; return; }
            if (PdhAddEnglishCounter(query, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out counter) != 0) broken = true;
        }

        /// <summary>Windows has the GPU counters: false on systems without them, where no reading will ever come.</summary>
        public bool Available { get { return !broken; } }

        /// <summary>False until two readings exist, or when Windows has no GPU counters.</summary>
        public bool Read(ICollection<uint> pids, out double busy)
        {
            busy = 0;
            if (broken || PdhCollectQueryData(query) != 0) return false;
            if (!primed) { primed = true; return false; }

            uint size = 0, count;
            uint rc = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, IntPtr.Zero);
            if (rc != PDH_MORE_DATA || size == 0) return false;
            IntPtr items = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, items) != 0) return false;
                var total = new Dictionary<string, double>();
                var game = new Dictionary<string, double>();
                int stride = IntPtr.Size == 8 ? 24 : 16;
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = items + i * stride;
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                    int status = Marshal.ReadInt32(item, IntPtr.Size);
                    if (name == null || (status != 0 && status != 1)) continue;   // PDH_CSTATUS_VALID_DATA, NEW_DATA
                    double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, IntPtr.Size + 8));
                    var m = Instance.Match(name);
                    if (!m.Success) continue;
                    string luid = m.Groups[2].Value;
                    double t;
                    total.TryGetValue(luid, out t);
                    total[luid] = t + value;
                    uint pid;
                    if (pids != null && uint.TryParse(m.Groups[1].Value, out pid) && pids.Contains(pid))
                    {
                        game.TryGetValue(luid, out t);
                        game[luid] = t + value;
                    }
                }
                if (total.Count == 0) return false;
                string card = null;
                double best = -1;
                foreach (var pair in game) if (pair.Value > best) { best = pair.Value; card = pair.Key; }
                if (card == null || best <= 0) foreach (var pair in total) if (pair.Value > best) { best = pair.Value; card = pair.Key; }
                busy = Math.Min(100, total[card]);
                return true;
            }
            finally { Marshal.FreeHGlobal(items); }
        }

        public void Dispose()
        {
            if (query != IntPtr.Zero) PdhCloseQuery(query);
            query = IntPtr.Zero;
            broken = true;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQuery(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
        [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
    }
}
