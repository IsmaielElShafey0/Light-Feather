using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LightFeather
{
    /// <summary>
    /// Closes background apps the way Windows Update and installers do: each app is first asked
    /// whether it can close (WM_QUERYENDSESSION with ENDSESSION_CLOSEAPP), and an app that says no,
    /// usually because of unsaved work, is kept. Apps that agree are told to save and close
    /// (WM_ENDSESSION). Tray apps that only hide get the usual close request, and agents without a
    /// window are ended. Never suspends anything.
    /// </summary>
    internal static class Closer
    {
        const uint WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;
        const uint SMTO_BLOCK = 0x0001, SMTO_ABORTIFHUNG = 0x0002;
        static readonly IntPtr ENDSESSION_CLOSEAPP = new IntPtr(0x1);
        const int AskBudgetMs = 4000, EndBudgetMs = 6000, ExitWaitMs = 4000, CloseWaitMs = 2500;

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        /// <summary>
        /// Closes the targets. Returns the ones still running: they objected, still show a window
        /// (probably asking to save), or could not be ended. The caller holds those back instead.
        /// </summary>
        public static List<Proc> Close(List<Proc> targets, Snapshot snap, Profile cfg, Action<string> log)
        {
            var survivors = new List<Proc>();
            if (targets.Count == 0) return survivors;
            // Saved before anything closes, so the apps are still reopened if Light Feather dies while closing them.
            if (cfg.ReopenOnExit) { AppCloser.RememberForReopen(targets, snap); snap.Save(); }

            // Handles opened now, so a PID reused by another program never looks like the app.
            var handles = new Dictionary<uint, IntPtr>();
            foreach (var t in targets)
            {
                IntPtr h = OpenForWait(t);
                if (h != IntPtr.Zero) handles[t.Pid] = h;
            }

            try
            {
                var windows = AllWindows();
                var asked = targets.Where(t => windows.ContainsKey(t.Pid) && handles.ContainsKey(t.Pid)).ToList();
                var answers = new ConcurrentDictionary<uint, bool>();
                Parallel.ForEach(asked, new ParallelOptions { MaxDegreeOfParallelism = 16 },
                    t => answers[t.Pid] = AskAndEnd(windows[t.Pid], handles[t.Pid]));

                var objected = new HashSet<uint>(asked.Where(t => !answers[t.Pid]).Select(t => t.Pid));
                var agreed = asked.Where(t => answers[t.Pid]).ToList();
                WaitForExit(agreed, handles, ExitWaitMs);

                // Tray apps that agreed but only hid: the classic close request for any window still up.
                var visible = ProcessScanner.VisibleWindows();
                var lingering = agreed.Where(t => Alive(t, handles) && visible.ContainsKey(t.Pid)).ToList();
                foreach (var t in lingering)
                    foreach (var hwnd in visible[t.Pid]) Native.PostMessage(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                if (lingering.Count > 0) WaitForExit(lingering, handles, CloseWaitMs);

                // An app that objected keeps its helper processes too.
                var kept = Descendants(objected, targets);
                visible = ProcessScanner.VisibleWindows();
                int closed = 0, failed = 0;
                long bytes = 0;
                var leftOpen = new List<string>();
                foreach (var t in targets)
                {
                    if (!Alive(t, handles)) { closed++; bytes += t.WorkingSet; continue; }
                    if (kept.Contains(t.Pid) || (visible.ContainsKey(t.Pid) && !cfg.ForceClose))
                    {
                        survivors.Add(t);
                        if (visible.ContainsKey(t.Pid) && !leftOpen.Contains(t.Name, StringComparer.OrdinalIgnoreCase)) leftOpen.Add(t.Name);
                        continue;
                    }
                    int error;
                    var result = ProcessScanner.Kill(t, out error);
                    if (result == KillResult.Failed)
                    {
                        failed++;
                        survivors.Add(t);
                        log("  Could not close " + t.Name + (error == 5 ? " (access denied)" : " (error " + error + ")"));
                    }
                    else
                    {
                        closed++;
                        bytes += t.WorkingSet;
                    }
                }

                snap.ClosedCount += closed;
                snap.LeftOpen += leftOpen.Count;
                log("Closed " + closed + " background processes (about " + Format.Bytes(bytes) + ")."
                    + (failed > 0 ? " " + failed + " could not be closed." : ""));
                if (leftOpen.Count > 0) log("Left open, they may have unsaved work: " + string.Join(", ", leftOpen) + ". They are held back instead.");
            }
            finally
            {
                foreach (var h in handles.Values) Native.CloseHandle(h);
            }
            return survivors;
        }

        /// <summary>
        /// Asks every top-level window of one app whether it can close; if all agree, tells them to save and
        /// close. False when any window objects or does not answer in time: then the windows that agreed are
        /// told the session is not ending after all, as Windows does.
        /// </summary>
        static bool AskAndEnd(List<IntPtr> windows, IntPtr process)
        {
            var clock = Stopwatch.StartNew();
            var agreed = new List<IntPtr>();
            foreach (var w in windows)
            {
                if (Native.WaitForSingleObject(process, 0) == 0) return true;   // it closed already
                long left = AskBudgetMs - clock.ElapsedMilliseconds;
                IntPtr ok = IntPtr.Zero;
                bool answered = left > 0 && SendMessageTimeout(w, WM_QUERYENDSESSION, IntPtr.Zero, ENDSESSION_CLOSEAPP,
                    SMTO_BLOCK | SMTO_ABORTIFHUNG, (uint)Math.Min(left, 3000), out ok) != IntPtr.Zero;
                if (!answered && !Native.IsWindow(w)) continue;   // the window went away meanwhile
                if (!answered || ok == IntPtr.Zero)
                {
                    foreach (var a in agreed)
                    {
                        IntPtr ignored;
                        SendMessageTimeout(a, WM_ENDSESSION, IntPtr.Zero, ENDSESSION_CLOSEAPP, SMTO_BLOCK | SMTO_ABORTIFHUNG, 1000, out ignored);
                    }
                    return false;
                }
                agreed.Add(w);
            }

            clock.Restart();
            foreach (var w in agreed)
            {
                if (Native.WaitForSingleObject(process, 0) == 0) break;
                long left = EndBudgetMs - clock.ElapsedMilliseconds;
                if (left <= 0) break;
                IntPtr ignored;
                SendMessageTimeout(w, WM_ENDSESSION, new IntPtr(1), ENDSESSION_CLOSEAPP, SMTO_BLOCK | SMTO_ABORTIFHUNG,
                    (uint)Math.Min(left, 5000), out ignored);
            }
            return true;
        }

        /// <summary>Every top-level window, visible or not, by owning process.</summary>
        static Dictionary<uint, List<IntPtr>> AllWindows()
        {
            var map = new Dictionary<uint, List<IntPtr>>();
            Native.EnumWindowsProc callback = (hwnd, lParam) =>
            {
                uint pid;
                Native.GetWindowThreadProcessId(hwnd, out pid);
                List<IntPtr> list;
                if (!map.TryGetValue(pid, out list)) map[pid] = list = new List<IntPtr>();
                list.Add(hwnd);
                return true;
            };
            Native.EnumWindows(callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            return map;
        }

        static IntPtr OpenForWait(Proc p)
        {
            IntPtr h = Native.OpenProcess(Native.SYNCHRONIZE | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Pid);
            if (h == IntPtr.Zero) return IntPtr.Zero;
            long created, exit, kernel, user;
            if (p.Created != 0 && Native.GetProcessTimes(h, out created, out exit, out kernel, out user) && created != p.Created)
            {
                Native.CloseHandle(h);
                return IntPtr.Zero;
            }
            return h;
        }

        /// <summary>True while the process runs; a process without a handle is treated as running.</summary>
        static bool Alive(Proc p, Dictionary<uint, IntPtr> handles)
        {
            IntPtr h;
            return !handles.TryGetValue(p.Pid, out h) || Native.WaitForSingleObject(h, 0) != 0;
        }

        static void WaitForExit(List<Proc> procs, Dictionary<uint, IntPtr> handles, int milliseconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds && procs.Any(p => Alive(p, handles))) Thread.Sleep(150);
        }

        static HashSet<uint> Descendants(HashSet<uint> roots, List<Proc> procs)
        {
            var result = new HashSet<uint>(roots);
            var byPid = procs.ToDictionary(p => p.Pid);
            bool grew;
            do
            {
                grew = false;
                foreach (var p in procs)
                {
                    if (result.Contains(p.Pid) || !result.Contains(p.ParentPid)) continue;
                    Proc parent;
                    if (byPid.TryGetValue(p.ParentPid, out parent) && parent.Created != 0 && p.Created != 0 && parent.Created > p.Created) continue;
                    result.Add(p.Pid);
                    grew = true;
                }
            }
            while (grew);
            return result;
        }

        // ------------------------------------------------------------ reopening

        const uint PROCESS_VM_READ = 0x0010;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetApplicationRestartSettings(IntPtr process, StringBuilder commandLine, ref uint size, out uint flags);

        /// <summary>
        /// The arguments an app registered for being restarted after an update (Windows Restart Manager),
        /// which usually reopen its documents or session; null when it registered none.
        /// </summary>
        public static string RestartArguments(uint pid)
        {
            IntPtr h = Native.OpenProcess(PROCESS_VM_READ | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                uint size = 1024, flags;
                var buffer = new StringBuilder((int)size);
                if (GetApplicationRestartSettings(h, buffer, ref size, out flags) != 0) return null;
                string arguments = buffer.ToString().Trim();
                return arguments.Length > 0 ? arguments : null;
            }
            catch { return null; }
            finally { Native.CloseHandle(h); }
        }
    }
}
