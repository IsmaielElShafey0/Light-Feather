using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace FrameBench
{
    /// <summary>Win32 and NT declarations the harness uses to treat the processes it started.</summary>
    internal static class Native
    {
        // ---------- process information classes ----------
        public const int ProcessMemoryPriority = 0;
        public const int ProcessPowerThrottling = 4;
        public const int NtProcessIoPriority = 33;

        public const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
        public const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
        public const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PROCESS_POWER_THROTTLING_STATE info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetProcessInformation(IntPtr process, int infoClass, ref uint info, uint size);

        [DllImport("ntdll.dll")]
        public static extern int NtSetInformationProcess(IntPtr process, int infoClass, ref int info, int size);

        [DllImport("ntdll.dll")]
        public static extern int NtSuspendProcess(IntPtr process);

        [DllImport("ntdll.dll")]
        public static extern int NtResumeProcess(IntPtr process);

        [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet")]
        public static extern bool EmptyWorkingSet(IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll")]
        public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        public const uint SYNCHRONIZE = 0x00100000;

        public static bool Alive(int pid)
        {
            IntPtr h = OpenProcess(SYNCHRONIZE, false, (uint)pid);
            if (h == IntPtr.Zero) return false;
            try { return WaitForSingleObject(h, 0) != 0; }
            finally { CloseHandle(h); }
        }

        // ---------- timer resolution ----------
        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint period);

        // ---------- CPU sets ----------
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetSystemCpuSetInformation(IntPtr information, uint bufferLength, out uint returnedLength, IntPtr process, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetProcessDefaultCpuSets(IntPtr process, uint[] cpuSetIds, uint count);

        internal sealed class CpuSet
        {
            public uint Id;
            public int Group, Logical, Core, EfficiencyClass;
        }

        /// <summary>Every logical processor, as Windows reports it for CPU sets.</summary>
        public static List<CpuSet> CpuSets()
        {
            var result = new List<CpuSet>();
            uint length;
            GetSystemCpuSetInformation(IntPtr.Zero, 0, out length, IntPtr.Zero, 0);
            if (length == 0) return result;
            IntPtr buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetSystemCpuSetInformation(buffer, length, out length, IntPtr.Zero, 0)) return result;
                int offset = 0;
                while (offset < length)
                {
                    IntPtr entry = buffer + offset;
                    int size = Marshal.ReadInt32(entry, 0);
                    if (size <= 0) break;
                    if (Marshal.ReadInt32(entry, 4) == 0)   // CpuSetInformation
                    {
                        result.Add(new CpuSet
                        {
                            Id = (uint)Marshal.ReadInt32(entry, 8),
                            Group = Marshal.ReadInt16(entry, 12),
                            Logical = Marshal.ReadByte(entry, 14),
                            Core = Marshal.ReadByte(entry, 15),
                            EfficiencyClass = Marshal.ReadByte(entry, 18),
                        });
                    }
                    offset += size;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return result;
        }

        // ---------- job objects ----------
        public const int JobObjectExtendedLimitInformation = 9;
        public const int JobObjectCpuRateControlInformation = 15;
        public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
        public const uint JOB_OBJECT_CPU_RATE_CONTROL_ENABLE = 0x1;
        public const uint JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
        {
            public uint ControlFlags;
            public uint CpuRate;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_CPU_RATE_CONTROL_INFORMATION info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        /// <summary>A job that ends every process in it when the harness exits, even if it crashes.</summary>
        public static IntPtr KillOnCloseJob()
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) throw new InvalidOperationException("CreateJobObject failed: " + Marshal.GetLastWin32Error());
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf(info)))
                throw new InvalidOperationException("SetInformationJobObject failed: " + Marshal.GetLastWin32Error());
            return job;
        }

        public static IntPtr HardCapJob(uint percentTimes100)
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            var info = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
            {
                ControlFlags = JOB_OBJECT_CPU_RATE_CONTROL_ENABLE | JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP,
                CpuRate = percentTimes100,
            };
            if (job == IntPtr.Zero || !SetInformationJobObject(job, JobObjectCpuRateControlInformation, ref info, (uint)Marshal.SizeOf(info)))
                throw new InvalidOperationException("CPU rate job failed: " + Marshal.GetLastWin32Error());
            return job;
        }
    }
}
