using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace LightFeather
{
    internal enum Verdict
    {
        /// <summary>Part of Windows, another session, or otherwise off-limits.</summary>
        Protected,
        Close,
        KeepUser,
        KeepFolder,
        KeepGaming,
        KeepParent,
    }

    internal sealed class Proc
    {
        public uint Pid, ParentPid, Session;
        public string Name;
        public string Path;
        public long Created;
        public long WorkingSet;
        public Verdict Verdict;
        public bool ExplicitClose;
        public string KeptBy;

        public bool IsKept { get { return Verdict != Verdict.Close && Verdict != Verdict.Protected; } }
    }

    internal enum KillResult { Killed, Gone, Failed }

    internal static class ProcessScanner
    {
        public static readonly string WinDir =
            Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

        public static readonly uint Self = Native.GetCurrentProcessId();
        public static readonly uint MySession = SessionOf(Self);

        /// <summary>Windows command hosts that apps start their helpers through.</summary>
        public static readonly HashSet<string> PassThrough = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cmd.exe", "conhost.exe", "openconsole.exe", "powershell.exe", "wsl.exe", "wslhost.exe", "wscript.exe", "cscript.exe",
        };

        static uint SessionOf(uint pid)
        {
            uint session;
            return Native.ProcessIdToSessionId(pid, out session) ? session : uint.MaxValue;
        }

        /// <summary>Lists every process with its path, parent, session and memory use.</summary>
        public static List<Proc> Scan()
        {
            var list = Raw();
            foreach (var p in list) Fill(p);
            return list;
        }

        /// <summary>The cheap part of a scan: only IDs, parent IDs and names.</summary>
        public static List<Proc> Raw()
        {
            var list = new List<Proc>();
            IntPtr snapshot = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
            if (snapshot == Native.Invalid || snapshot == IntPtr.Zero) return list;
            try
            {
                var entry = new Native.PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(Native.PROCESSENTRY32)) };
                if (!Native.Process32First(snapshot, ref entry)) return list;
                do
                {
                    list.Add(new Proc
                    {
                        Pid = entry.th32ProcessID,
                        ParentPid = entry.th32ParentProcessID,
                        Name = entry.szExeFile ?? "",
                    });
                }
                while (Native.Process32Next(snapshot, ref entry));
            }
            finally { Native.CloseHandle(snapshot); }
            return list;
        }

        [ThreadStatic] static StringBuilder pathBuffer;

        /// <summary>Adds session, path, start time and memory use to a process from <see cref="Raw"/>.</summary>
        public static void Fill(Proc p)
        {
            p.Session = SessionOf(p.Pid);
            if (p.Pid == 0 || p.Pid == 4) return;
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Pid);
            if (h == IntPtr.Zero) return;
            try
            {
                var buffer = pathBuffer ?? (pathBuffer = new StringBuilder(1024));
                uint size = (uint)buffer.Capacity;
                if (Native.QueryFullProcessImageName(h, 0, buffer, ref size)) p.Path = buffer.ToString(0, (int)size);

                long created, exit, kernel, user;
                if (Native.GetProcessTimes(h, out created, out exit, out kernel, out user)) p.Created = created;

                Native.PROCESS_MEMORY_COUNTERS counters;
                if (Native.GetProcessMemoryInfo(h, out counters, (uint)Marshal.SizeOf(typeof(Native.PROCESS_MEMORY_COUNTERS))))
                    p.WorkingSet = (long)counters.WorkingSetSize.ToUInt64();
            }
            finally { Native.CloseHandle(h); }
        }

        /// <summary>Decides, for every process, whether gaming mode closes it or leaves it alone.</summary>
        public static void Classify(List<Proc> procs, Rules rules)
        {
            var byPid = new Dictionary<uint, Proc>();
            foreach (var p in procs)
            {
                byPid[p.Pid] = p;
                p.ExplicitClose = false;
                p.KeptBy = null;

                if (IsProtected(p)) p.Verdict = Verdict.Protected;
                else if (rules.Close.Contains(p.Name)) { p.Verdict = Verdict.Close; p.ExplicitClose = true; }
                else if (rules.Keep.Contains(p.Name)) p.Verdict = Verdict.KeepUser;
                else if (InFolder(p.Path, rules.Folders)) p.Verdict = Verdict.KeepFolder;
                else if (Defaults.IsGaming(p.Name, p.Path)) p.Verdict = Verdict.KeepGaming;
                else p.Verdict = Verdict.Close;
            }

            // Helpers started by a kept app (web views, crash handlers, renderers) stay with it.
            bool changed;
            do
            {
                changed = false;
                foreach (var p in procs)
                {
                    if (p.Verdict != Verdict.Close || p.ExplicitClose) continue;
                    Proc owner = KeptAncestor(p, byPid);
                    if (owner == null) continue;
                    p.Verdict = Verdict.KeepParent;
                    p.KeptBy = owner.KeptBy ?? owner.Name;
                    changed = true;
                }
            }
            while (changed);
        }

        /// <summary>The kept app that started this process, looking through command hosts in between.</summary>
        static Proc KeptAncestor(Proc p, Dictionary<uint, Proc> byPid)
        {
            var current = p;
            for (int depth = 0; depth < 8; depth++)
            {
                Proc parent;
                if (!byPid.TryGetValue(current.ParentPid, out parent) || parent == current) return null;
                // A "parent" that started later is an unrelated process reusing the PID.
                if (parent.Created != 0 && current.Created != 0 && parent.Created > current.Created) return null;
                if (parent.IsKept)
                {
                    // A frontend or Minecraft launcher kept by default keeps only its web views: a game, emulator or
                    // Minecraft client it started is judged on its own, so one left in the background is not kept at full speed.
                    if (parent.Verdict == Verdict.KeepGaming && Defaults.FrontendNames.Contains(parent.Name)
                        && !Defaults.FrontendWebViews.Contains(current.Name)) return null;
                    return parent;
                }
                if (parent.Verdict != Verdict.Protected || parent.Session != MySession || !PassThrough.Contains(parent.Name)) return null;
                current = parent;
            }
            return null;
        }

        static bool IsProtected(Proc p)
        {
            if (p.Pid == 0 || p.Pid == 4 || p.Pid == Self) return true;
            if (p.Session != MySession) return true;                  // services and other users
            if (string.IsNullOrEmpty(p.Path)) return true;            // cannot inspect: leave alone
            if (p.Path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase)) return true; // Windows itself
            if (p.Path.IndexOf(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return Defaults.NeverTouch.Contains(p.Name);
        }

        static bool InFolder(string path, string[] folders)
        {
            foreach (var f in folders)
                if (path.StartsWith(f, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Ends a process, checking first that the PID still belongs to the process we scanned.</summary>
        public static KillResult Kill(Proc p, out int error)
        {
            error = 0;
            IntPtr h = Native.OpenProcess(
                Native.PROCESS_TERMINATE | Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.SYNCHRONIZE, false, p.Pid);
            if (h == IntPtr.Zero)
            {
                error = Marshal.GetLastWin32Error();
                return error == 87 ? KillResult.Gone : KillResult.Failed; // 87: no such process
            }
            try
            {
                long created, exit, kernel, user;
                if (Native.GetProcessTimes(h, out created, out exit, out kernel, out user) && created != p.Created)
                    return KillResult.Gone;
                if (Native.WaitForSingleObject(h, 0) == 0) return KillResult.Gone;
                if (Native.TerminateProcess(h, 1)) return KillResult.Killed;
                error = Marshal.GetLastWin32Error();
                // A process that is already shutting down refuses a second request: give it a moment to finish.
                if (error == 5 && Native.WaitForSingleObject(h, 1500) == 0)
                {
                    error = 0;
                    return KillResult.Gone;
                }
                return KillResult.Failed;
            }
            finally { Native.CloseHandle(h); }
        }

        public static string CommandLine(uint pid)
        {
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                const int ProcessCommandLineInformation = 60;
                int length;
                Native.NtQueryInformationProcess(h, ProcessCommandLineInformation, IntPtr.Zero, 0, out length);
                if (length <= 0 || length > 1 << 20) return null;
                buffer = Marshal.AllocHGlobal(length);
                if (Native.NtQueryInformationProcess(h, ProcessCommandLineInformation, buffer, length, out length) != 0) return null;
                // UNICODE_STRING { USHORT Length; USHORT MaximumLength; PWSTR Buffer; }
                int chars = (ushort)Marshal.ReadInt16(buffer) / 2;
                IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return chars > 0 && text != IntPtr.Zero ? Marshal.PtrToStringUni(text, chars) : null;
            }
            catch { return null; }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                Native.CloseHandle(h);
            }
        }

        /// <summary>Identifies the current sign-in: it changes when the user signs out or restarts.</summary>
        public static long SessionStamp()
        {
            foreach (var p in Scan())
                if (p.Session == MySession && string.Equals(p.Name, "winlogon.exe", StringComparison.OrdinalIgnoreCase))
                    return p.Created != 0 ? p.Created : p.Pid;
            return 0;
        }

        /// <summary>Top-level windows a person can actually see, grouped by owning process.</summary>
        public static Dictionary<uint, List<IntPtr>> VisibleWindows()
        {
            var map = new Dictionary<uint, List<IntPtr>>();
            var title = new StringBuilder(4);
            Native.EnumWindowsProc callback = (hwnd, lParam) =>
            {
                if (!Native.IsWindowVisible(hwnd)) return true;
                if (Native.GetWindow(hwnd, 4) != IntPtr.Zero) return true;           // owned dialog
                if ((Native.GetWindowLong(hwnd, -20) & 0x80) != 0) return true;      // tool window
                int cloaked;
                if (Native.DwmGetWindowAttribute(hwnd, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                Native.RECT rect;
                if (!Native.GetWindowRect(hwnd, out rect) || rect.Right - rect.Left <= 1 || rect.Bottom - rect.Top <= 1) return true;
                if (Native.InternalGetWindowText(hwnd, title, title.Capacity) <= 0) return true;

                uint pid;
                Native.GetWindowThreadProcessId(hwnd, out pid);
                AddWindow(map, pid, hwnd);

                // A Store app's window is a frame that belongs to Windows; credit it to the app inside.
                IntPtr core = Native.FindWindowEx(hwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                if (core != IntPtr.Zero)
                {
                    uint appPid;
                    Native.GetWindowThreadProcessId(core, out appPid);
                    if (appPid != 0 && appPid != pid) AddWindow(map, appPid, hwnd);
                }
                return true;
            };
            Native.EnumWindows(callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            return map;
        }

        static void AddWindow(Dictionary<uint, List<IntPtr>> map, uint pid, IntPtr hwnd)
        {
            List<IntPtr> list;
            if (!map.TryGetValue(pid, out list)) map[pid] = list = new List<IntPtr>();
            list.Add(hwnd);
        }
    }
}
