using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;

namespace LightFeather
{
    /// <summary>What Smart Boost changed in one running process, so it can be put back.</summary>
    [DataContract]
    internal sealed class TreatedProcess
    {
        [DataMember] public uint Pid;
        [DataMember] public long Created;
        [DataMember] public string Name;
        /// <summary>True for the game, false for a background process that was limited.</summary>
        [DataMember] public bool Game;
        [DataMember] public LimitLevel Level;
        /// <summary>Priority class before the change, and the one set; 0 when unchanged.</summary>
        [DataMember] public uint Priority, PrioritySet;
        /// <summary>Memory priority before the change; 0 when unchanged.</summary>
        [DataMember] public uint MemoryPriority;
        /// <summary>IO priority before the change; -1 when unchanged.</summary>
        [DataMember] public int IoPriority = -1;
        /// <summary>Power throttling was changed. The old masks are kept when Windows could report them.</summary>
        [DataMember] public bool Throttling, ThrottlingKnown;
        [DataMember] public uint ThrottlingControl, ThrottlingState;
        /// <summary>Default CPU sets were changed; the old list (empty: none) follows.</summary>
        [DataMember] public bool CpuSets;
        [DataMember] public uint[] OldCpuSets;
        /// <summary>
        /// False while the record only announces a change about to be made (written first, so a crash in
        /// between still leaves a trace); true once the old values above are known.
        /// </summary>
        [DataMember] public bool Applied;

        [OnDeserializing] void BeforeLoad(StreamingContext context) { IoPriority = -1; }
    }

    /// <summary>How hard a background process is held back. Values copy what Windows gives its own background work.</summary>
    internal enum LimitLevel
    {
        /// <summary>Low memory priority only: for apps the user keeps on purpose to use while playing.</summary>
        Light,
        /// <summary>Efficiency mode on the background cores, low memory and IO priority: for apps the game does not need.</summary>
        Normal,
        /// <summary>The same with very low memory and IO priority: for apps that refused to close.</summary>
        Strong,
    }

    /// <summary>
    /// The per-process levers of Smart Boost, chosen with FrameBench (notes/smart-boost/bench):
    /// a background process the game does not need goes into efficiency mode (idle priority plus
    /// EcoQoS) on the background cores, which won back most of the frame-time loss without starving
    /// the apps the game needs; the game itself goes one step above normal priority and is never
    /// power-throttled. Every change is recorded first and undone only if it is still in place.
    /// </summary>
    internal static class Throttle
    {
        public const uint IDLE = 0x40, BELOW_NORMAL = 0x4000, NORMAL = 0x20, ABOVE_NORMAL = 0x8000, HIGH = 0x80, REALTIME = 0x100;
        const uint MEMORY_VERY_LOW = 1, MEMORY_LOW = 2;
        const int IO_VERY_LOW = 0, IO_LOW = 1;

        const uint Access = Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_INFORMATION
            | Native.PROCESS_SET_LIMITED_INFORMATION;

        static readonly object Gate = new object();
        static uint[] background;
        static string backgroundText;

        // ------------------------------------------------------------ the background cores

        internal sealed class CpuSet
        {
            public uint Id;
            public int Group, Logical, Core, Cache, EfficiencyClass;
        }

        /// <summary>Every logical processor as Windows reports it for CPU sets.</summary>
        public static List<CpuSet> CpuSets()
        {
            var result = new List<CpuSet>();
            uint length;
            Native.GetSystemCpuSetInformation(IntPtr.Zero, 0, out length, IntPtr.Zero, 0);
            if (length == 0) return result;
            IntPtr buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!Native.GetSystemCpuSetInformation(buffer, length, out length, IntPtr.Zero, 0)) return result;
                // SYSTEM_CPU_SET_INFORMATION: Size, Type, then Id @8, Group @12, LogicalProcessorIndex @14,
                // CoreIndex @15, LastLevelCacheIndex @16, NumaNodeIndex @17, EfficiencyClass @18.
                int offset = 0;
                while (offset + 20 <= length)
                {
                    IntPtr entry = buffer + offset;
                    int size = Marshal.ReadInt32(entry, 0);
                    if (size <= 0) break;
                    if (Marshal.ReadInt32(entry, 4) == 0)
                    {
                        result.Add(new CpuSet
                        {
                            Id = (uint)Marshal.ReadInt32(entry, 8),
                            Group = Marshal.ReadInt16(entry, 12),
                            Logical = Marshal.ReadByte(entry, 14),
                            Core = Marshal.ReadByte(entry, 15),
                            Cache = Marshal.ReadByte(entry, 16),
                            EfficiencyClass = Marshal.ReadByte(entry, 18),
                        });
                    }
                    offset += size;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return result;
        }

        /// <summary>
        /// The CPU sets background work is confined to: the last physical core, or the last two from 12
        /// cores up. Null where confinement would not help:
        /// - hybrid CPUs, where EcoQoS already moves background work to the efficiency cores and Thread
        ///   Director should be left to place threads;
        /// - CPUs with more than one last-level cache (AMD dual-CCD), where Windows parks one CCD during
        ///   play and threads confined to parked cores just move elsewhere;
        /// - CPUs with fewer than four cores, where crowding everything onto one core costs more than it saves.
        /// </summary>
        public static uint[] BackgroundCpuSets()
        {
            lock (Gate)
            {
                if (background != null) return background.Length > 0 ? background : null;
                background = new uint[0];
                var sets = CpuSets().Where(s => s.Group == 0).ToList();
                backgroundText = "not confined (CPU sets unavailable)";
                if (sets.Count == 0) return null;

                if (sets.Select(s => s.EfficiencyClass).Distinct().Count() > 1)
                {
                    backgroundText = "efficiency cores, chosen by Windows (hybrid CPU)";
                    return null;
                }
                if (sets.Select(s => s.Cache).Distinct().Count() > 1)
                {
                    backgroundText = "not confined (CPU with more than one core cluster)";
                    return null;
                }

                var cores = sets.Select(s => s.Core).Distinct().OrderBy(c => c).ToList();
                backgroundText = "not confined (fewer than four cores)";
                if (cores.Count < 4) return null;
                int take = cores.Count >= 12 ? 2 : 1;
                var chosen = new HashSet<int>(cores.Skip(cores.Count - take));
                var picked = sets.Where(s => chosen.Contains(s.Core)).ToList();
                background = picked.Select(s => s.Id).ToArray();
                backgroundText = "the last " + (take == 1 ? "core" : take + " cores") + " (CPU "
                    + string.Join(", ", picked.Select(s => s.Logical.ToString())) + ")";
                return background;
            }
        }

        public static string DescribeBackgroundCores()
        {
            BackgroundCpuSets();
            lock (Gate) return backgroundText;
        }

        // ------------------------------------------------------------ treatments

        /// <summary>
        /// Holds back a background process the game does not need. Returns what changed, or null when
        /// nothing could be changed (the process is gone, protected, or already as low as it goes).
        /// </summary>
        public static TreatedProcess Limit(Proc p, LimitLevel level)
        {
            if (Program.Elevated) EnsurePrivilege();
            IntPtr h = Open(p);
            if (h == IntPtr.Zero) return null;
            try
            {
                var t = new TreatedProcess { Pid = p.Pid, Created = p.Created, Name = p.Name, Level = level, Applied = true };
                // A game a launcher starts inherits its priority class and its I/O and memory priority for its whole
                // run, so a launcher keeps them. It keeps its CPU sets too: Windows does not say whether those pass
                // to a child. EcoQoS does not, so it still gets that.
                bool launcher = GameKnowledge.LauncherPlatform(p.Name, p.Path) != null;

                if (level != LimitLevel.Light)
                {
                    // Efficiency mode, as Task Manager applies it. A priority someone raised on purpose
                    // (high, real-time) is left alone.
                    uint priority = Native.GetPriorityClass(h);
                    if ((priority == NORMAL || priority == BELOW_NORMAL || priority == ABOVE_NORMAL)
                        && !launcher && Native.SetPriorityClass(h, IDLE))
                    {
                        t.Priority = priority;
                        t.PrioritySet = IDLE;
                    }

                    SetThrottling(h, t, Native.POWER_THROTTLING_EXECUTION_SPEED, Native.POWER_THROTTLING_EXECUTION_SPEED);

                    uint[] cores = launcher ? null : BackgroundCpuSets();
                    if (cores != null)
                    {
                        uint[] old = DefaultCpuSets(h);
                        if (old != null && Native.SetProcessDefaultCpuSets(h, cores, (uint)cores.Length))
                        {
                            t.CpuSets = true;
                            t.OldCpuSets = old;
                        }
                    }

                    int io = 0, ignored;
                    int ioTarget = level == LimitLevel.Strong ? IO_VERY_LOW : IO_LOW;
                    if (!launcher && Native.NtQueryInformationProcess(h, Native.ProcessIoPriority, ref io, 4, out ignored) >= 0 && io > ioTarget
                        && Native.NtSetInformationProcess(h, Native.ProcessIoPriority, ref ioTarget, 4) >= 0)
                        t.IoPriority = io;
                }

                uint memory = 0;
                uint target = level == LimitLevel.Strong ? MEMORY_VERY_LOW : MEMORY_LOW;
                if (!launcher && Native.GetProcessInformation(h, Native.ProcessMemoryPriority, ref memory, 4) && memory > target
                    && Native.SetProcessInformation(h, Native.ProcessMemoryPriority, ref target, 4))
                    t.MemoryPriority = memory;

                return Changed(t) ? t : null;
            }
            finally { Native.CloseHandle(h); }
        }

        /// <summary>
        /// Gives the game one step above normal priority and opts it out of power throttling. High
        /// priority helped frames about as much in FrameBench but starved normal-priority apps the game
        /// needs (voice chat, launchers), so the game stops at above normal.
        /// </summary>
        public static TreatedProcess BoostGame(Proc p)
        {
            IntPtr h = Open(p);
            if (h == IntPtr.Zero) return null;
            try
            {
                var t = new TreatedProcess { Pid = p.Pid, Created = p.Created, Name = p.Name, Game = true, Applied = true };
                uint priority = Native.GetPriorityClass(h);
                // A game started by a held-back app inherits its idle or below-normal priority. It is raised all the
                // same, and put back to normal, not to what it inherited.
                if ((priority == NORMAL || priority == BELOW_NORMAL || priority == IDLE) && Native.SetPriorityClass(h, ABOVE_NORMAL))
                {
                    t.Priority = NORMAL;
                    t.PrioritySet = ABOVE_NORMAL;
                }
                SetThrottling(h, t, Native.POWER_THROTTLING_EXECUTION_SPEED | Native.POWER_THROTTLING_IGNORE_TIMER_RESOLUTION, 0);
                return Changed(t) ? t : null;
            }
            finally { Native.CloseHandle(h); }
        }

        /// <summary>
        /// Puts a held-back process back in efficiency mode when it raised its own priority or turned
        /// EcoQoS off since (Chromium-based apps manage their own). Only what Light Feather set is applied
        /// again; the journal keeps the original values. True when something changed. gone: the process has ended, or
        /// its PID now belongs to another one.
        /// </summary>
        public static bool Reassert(TreatedProcess t, out bool gone)
        {
            gone = false;
            if (t.Game || !t.Applied || (t.PrioritySet != IDLE && !t.Throttling)) return false;
            IntPtr h = Open(new Proc { Pid = t.Pid, Created = t.Created, Name = t.Name }, out gone);
            if (h == IntPtr.Zero) return false;
            try
            {
                bool changed = false;
                if (t.PrioritySet == IDLE)
                {
                    uint now = Native.GetPriorityClass(h);
                    changed |= (now == NORMAL || now == BELOW_NORMAL || now == ABOVE_NORMAL) && Native.SetPriorityClass(h, IDLE);
                }
                if (t.Throttling)
                {
                    uint speed = Native.POWER_THROTTLING_EXECUTION_SPEED;
                    var now = new Native.PROCESS_POWER_THROTTLING_STATE { Version = Native.POWER_THROTTLING_VERSION };
                    if (Native.GetProcessInformation(h, Native.ProcessPowerThrottling, ref now, 12)
                        && ((now.ControlMask & speed) == 0 || (now.StateMask & speed) == 0))
                    {
                        var wanted = new Native.PROCESS_POWER_THROTTLING_STATE
                        {
                            Version = Native.POWER_THROTTLING_VERSION, ControlMask = now.ControlMask | speed, StateMask = now.StateMask | speed,
                        };
                        changed |= Native.SetProcessInformation(h, Native.ProcessPowerThrottling, ref wanted, 12);
                    }
                }
                return changed;
            }
            finally { Native.CloseHandle(h); }
        }

        /// <summary>
        /// Idle priority (inherited from a held-back parent) back to normal. True when it changed. leaveAlone: true for a
        /// process that may not be opened for changes (a game, anti-cheat, a program idle on purpose).
        /// </summary>
        public static bool Normalise(Proc p, Func<Proc, bool> leaveAlone)
        {
            // Read with query rights first: a process that is not idle, or may not be touched, is never opened for changes.
            if (PriorityClass(p) != IDLE || leaveAlone(p)) return false;
            IntPtr h = Open(p);
            if (h == IntPtr.Zero) return false;
            try { return Native.GetPriorityClass(h) == IDLE && Native.SetPriorityClass(h, NORMAL); }
            finally { Native.CloseHandle(h); }
        }

        /// <summary>
        /// May be a game, a game launcher or anti-cheat, judged by name and folder: anti-cheat may take a handle with change
        /// rights as tampering. Also true without a known path. String checks plus a few File.Exists calls.
        /// </summary>
        public static bool MayBeGame(Proc p)
        {
            if (string.IsNullOrEmpty(p.Path)) return true;
            // A null root makes AntiCheatsFor look for markers in the exe's own folder.
            return GameKnowledge.IsAntiCheat(p.Name, p.Path) || GameKnowledge.InLibrary(p.Path.ToLowerInvariant())
                || GameKnowledge.LauncherPlatform(p.Name, p.Path) != null || Defaults.IsGaming(p.Name, p.Path)
                || GameKnowledge.AntiCheatsFor(null, p.Path).Count > 0;
        }

        /// <summary>The priority class, read with query rights only; 0 when unknown or the PID now belongs to another process.</summary>
        static uint PriorityClass(Proc p)
        {
            if (p.Pid == 0 || p.Pid == 4) return 0;
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Pid);
            if (h == IntPtr.Zero) return 0;
            try
            {
                long created, exit, kernel, user;
                if (p.Created != 0 && Native.GetProcessTimes(h, out created, out exit, out kernel, out user) && created != p.Created) return 0;
                return Native.GetPriorityClass(h);
            }
            finally { Native.CloseHandle(h); }
        }

        /// <summary>The record written before a change, so a crash part-way through can still be undone.</summary>
        public static TreatedProcess Intent(Proc p, LimitLevel level, bool game)
        {
            return new TreatedProcess { Pid = p.Pid, Created = p.Created, Name = p.Name, Level = level, Game = game, Applied = false };
        }

        /// <summary>Undoes a journaled change: exactly when the old values are known, else by putting back Windows' defaults.</summary>
        public static bool Undo(TreatedProcess t)
        {
            return t.Applied ? Restore(t) : RestoreDefaults(t);
        }

        /// <summary>
        /// For a change that was announced but never confirmed: every value that still equals what Smart
        /// Boost sets goes back to Windows' default (normal priority, no throttling decision, no CPU sets,
        /// normal memory and IO priority). Values that differ were not changed by Light Feather.
        /// </summary>
        static bool RestoreDefaults(TreatedProcess t)
        {
            if (t.Created == 0) return false;   // the process could not be told apart from a later one with its PID
            IntPtr h = Open(new Proc { Pid = t.Pid, Created = t.Created, Name = t.Name });
            if (h == IntPtr.Zero) return false;
            try
            {
                // Limit changes only the memory priority at this level; an idle class or efficiency mode is the process's own.
                if (t.Level == LimitLevel.Light)
                {
                    ResetMemoryPriority(h, t);
                    return true;
                }

                uint priority = Native.GetPriorityClass(h);
                if (priority == (t.Game ? ABOVE_NORMAL : IDLE)) Native.SetPriorityClass(h, NORMAL);

                var state = new Native.PROCESS_POWER_THROTTLING_STATE { Version = Native.POWER_THROTTLING_VERSION };
                if (Native.GetProcessInformation(h, Native.ProcessPowerThrottling, ref state, 12))
                {
                    uint control = t.Game ? Native.POWER_THROTTLING_EXECUTION_SPEED | Native.POWER_THROTTLING_IGNORE_TIMER_RESOLUTION
                                          : Native.POWER_THROTTLING_EXECUTION_SPEED;
                    uint wanted = t.Game ? 0 : Native.POWER_THROTTLING_EXECUTION_SPEED;
                    if ((state.ControlMask & control) == control && (state.StateMask & control) == wanted)
                    {
                        var reset = new Native.PROCESS_POWER_THROTTLING_STATE { Version = Native.POWER_THROTTLING_VERSION };
                        Native.SetProcessInformation(h, Native.ProcessPowerThrottling, ref reset, 12);
                    }
                }
                if (t.Game) return true;

                uint[] cores = BackgroundCpuSets(), now = DefaultCpuSets(h);
                if (cores != null && now != null && now.Length == cores.Length && !now.Except(cores).Any())
                    Native.SetProcessDefaultCpuSets(h, null, 0);

                ResetMemoryPriority(h, t);

                int io = 0, ignored;
                if (t.Level != LimitLevel.Light && Native.NtQueryInformationProcess(h, Native.ProcessIoPriority, ref io, 4, out ignored) >= 0
                    && io == (t.Level == LimitLevel.Strong ? IO_VERY_LOW : IO_LOW))
                {
                    int normal = 2;
                    Native.NtSetInformationProcess(h, Native.ProcessIoPriority, ref normal, 4);
                }
                return true;
            }
            finally { Native.CloseHandle(h); }
        }

        /// <summary>Normal memory priority again, when it is still what <see cref="Limit"/> sets at the record's level.</summary>
        static void ResetMemoryPriority(IntPtr h, TreatedProcess t)
        {
            uint memory = 0;
            if (Native.GetProcessInformation(h, Native.ProcessMemoryPriority, ref memory, 4)
                && memory == (t.Level == LimitLevel.Strong ? MEMORY_VERY_LOW : MEMORY_LOW))
            {
                uint normal = 5;
                Native.SetProcessInformation(h, Native.ProcessMemoryPriority, ref normal, 4);
            }
        }

        /// <summary>
        /// Puts back what <see cref="Limit"/> or <see cref="BoostGame"/> changed. A value someone changed
        /// again in the meantime is left as they set it. False when the process no longer exists.
        /// </summary>
        public static bool Restore(TreatedProcess t)
        {
            if (t.Created == 0) return false;   // the process could not be told apart from a later one with its PID
            IntPtr h = Open(new Proc { Pid = t.Pid, Created = t.Created, Name = t.Name });
            if (h == IntPtr.Zero) return false;
            try
            {
                if (t.PrioritySet != 0 && Native.GetPriorityClass(h) == t.PrioritySet) Native.SetPriorityClass(h, t.Priority);

                if (t.Throttling)
                {
                    var state = new Native.PROCESS_POWER_THROTTLING_STATE
                    {
                        Version = Native.POWER_THROTTLING_VERSION,
                        ControlMask = t.ThrottlingKnown ? t.ThrottlingControl : 0,
                        StateMask = t.ThrottlingKnown ? t.ThrottlingState : 0,
                    };
                    Native.SetProcessInformation(h, Native.ProcessPowerThrottling, ref state, 12);
                }

                if (t.CpuSets)
                {
                    var old = t.OldCpuSets ?? new uint[0];
                    Native.SetProcessDefaultCpuSets(h, old.Length > 0 ? old : null, (uint)old.Length);
                }

                if (t.MemoryPriority != 0)
                {
                    uint memory = t.MemoryPriority;
                    Native.SetProcessInformation(h, Native.ProcessMemoryPriority, ref memory, 4);
                }

                if (t.IoPriority >= 0)
                {
                    int io = t.IoPriority;
                    Native.NtSetInformationProcess(h, Native.ProcessIoPriority, ref io, 4);
                }
                return true;
            }
            finally { Native.CloseHandle(h); }
        }

        // ------------------------------------------------------------ helpers

        static bool privileged;

        /// <summary>
        /// Setting another process's IO priority may need SeIncreaseBasePriorityPrivilege, which
        /// administrators hold but have disabled. Enabled once; SeDebugPrivilege is never enabled.
        /// </summary>
        static void EnsurePrivilege()
        {
            if (privileged) return;
            privileged = true;
            IntPtr token;
            if (!OpenProcessToken(Native.GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token)) return;
            try
            {
                var state = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Attributes = SE_PRIVILEGE_ENABLED };
                if (LookupPrivilegeValue(null, "SeIncreaseBasePriorityPrivilege", out state.Luid))
                    AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally { Native.CloseHandle(token); }
        }

        const uint TOKEN_ADJUST_PRIVILEGES = 0x0020, TOKEN_QUERY = 0x0008, SE_PRIVILEGE_ENABLED = 0x2;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public long Luid;
            public uint Attributes;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "LookupPrivilegeValueW")]
        static extern bool LookupPrivilegeValue(string system, string name, out long luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, uint length, IntPtr previous, IntPtr returnLength);

        /// <summary>Opens the process for the changes above, making sure the PID still belongs to it.</summary>
        static IntPtr Open(Proc p)
        {
            bool gone;
            return Open(p, out gone);
        }

        /// <summary>
        /// Opens the process for the changes above. Change rights are asked for only once a handle that can just read
        /// shows the PID still belongs to the same, running process; that handle keeps the PID from being reused until
        /// then. gone: the process has ended, or its PID now belongs to another one.
        /// </summary>
        static IntPtr Open(Proc p, out bool gone)
        {
            gone = false;
            if (p.Pid == 0 || p.Pid == 4 || p.Pid == ProcessScanner.Self) return IntPtr.Zero;
            IntPtr query = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Pid);
            if (query == IntPtr.Zero)
            {
                gone = Marshal.GetLastWin32Error() == 87;   // 87: no process has this PID
                return IntPtr.Zero;
            }
            try
            {
                if (p.Created != 0)
                {
                    long created, exit, kernel, user;
                    if (!Native.GetProcessTimes(query, out created, out exit, out kernel, out user)) return IntPtr.Zero;
                    if (created != p.Created) { gone = true; return IntPtr.Zero; }
                }
                uint code;
                if (GetExitCodeProcess(query, out code) && code != STILL_ACTIVE) { gone = true; return IntPtr.Zero; }
                return Native.OpenProcess(Access, false, p.Pid);
            }
            finally { Native.CloseHandle(query); }
        }

        const uint STILL_ACTIVE = 259;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeProcess(IntPtr process, out uint code);

        static void SetThrottling(IntPtr h, TreatedProcess t, uint control, uint state)
        {
            var old = new Native.PROCESS_POWER_THROTTLING_STATE { Version = Native.POWER_THROTTLING_VERSION };
            bool known = Native.GetProcessInformation(h, Native.ProcessPowerThrottling, ref old, 12);
            if (known && (old.ControlMask & control) == control && (old.StateMask & control) == state) return;   // already so

            var wanted = new Native.PROCESS_POWER_THROTTLING_STATE
            {
                Version = Native.POWER_THROTTLING_VERSION,
                ControlMask = control | (known ? old.ControlMask : 0),
                StateMask = state | (known ? old.StateMask & ~control : 0),
            };
            if (!Native.SetProcessInformation(h, Native.ProcessPowerThrottling, ref wanted, 12)) return;
            t.Throttling = true;
            t.ThrottlingKnown = known;
            t.ThrottlingControl = known ? old.ControlMask : 0;
            t.ThrottlingState = known ? old.StateMask : 0;
        }

        /// <summary>The process's own default CPU sets (empty: none), or null when they cannot be read.</summary>
        static uint[] DefaultCpuSets(IntPtr h)
        {
            uint required;
            if (Native.GetProcessDefaultCpuSets(h, null, 0, out required)) return new uint[0];
            if (Marshal.GetLastWin32Error() != 122 || required == 0 || required > 4096) return null;   // 122: buffer too small
            var ids = new uint[required];
            return Native.GetProcessDefaultCpuSets(h, ids, required, out required) ? ids : null;
        }

        static bool Changed(TreatedProcess t)
        {
            return t.PrioritySet != 0 || t.Throttling || t.CpuSets || t.MemoryPriority != 0 || t.IoPriority >= 0;
        }
    }
}
