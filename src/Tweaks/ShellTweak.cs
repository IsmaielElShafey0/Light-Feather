using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LightFeather
{
    /// <summary>Optionally closes the Windows shell (taskbar, Start, desktop) and brings it back.</summary>
    internal static class ShellTweak
    {
        public static bool Running { get { return Native.GetShellWindow() != IntPtr.Zero; } }

        public static void Close(Snapshot snap, Action<string> log)
        {
            string shell = Path.Combine(ProcessScanner.WinDir, "explorer.exe");
            int closed = 0;
            bool marked = false;
            foreach (var p in ProcessScanner.Scan())
            {
                if (p.Session != ProcessScanner.MySession) continue;
                if (!string.Equals(p.Path, shell, StringComparison.OrdinalIgnoreCase)) continue;
                if (!snap.ShellClosed)
                {
                    // Journaled before the shell ends, so even a crash right after brings it back on exit.
                    snap.ShellClosed = true;
                    snap.Save();
                    marked = true;
                }
                int error;
                // Exit code 1 tells Windows this was deliberate, so it does not restart the shell.
                if (ProcessScanner.Kill(p, out error) == KillResult.Killed) closed++;
            }
            if (closed == 0)
            {
                // Nothing was ended here: drop this call's mark, unless the shell is gone anyway and exit should bring it back.
                if (marked && Running) snap.ShellClosed = false;
                log("The Windows shell was not running.");
                return;
            }

            Thread.Sleep(1500);
            if (Running)
            {
                snap.ShellClosed = false;
                log("Windows restarted its shell on its own; leaving it running.");
            }
            else
            {
                log("Windows shell closed. Press Ctrl+Alt+F11 to show Light Feather.");
            }
        }

        public static void Restore(Snapshot snap, Action<string> log)
        {
            if (!snap.ShellClosed || Running) return;
            string shell = Path.Combine(ProcessScanner.WinDir, "explorer.exe");
            if (Deelevate.Launch("\"" + shell + "\"", ProcessScanner.WinDir, log))
                for (int i = 0; i < 60 && !Running; i++) Thread.Sleep(250);
            log(Running
                ? "Windows shell is back."
                : "The shell did not come back. Press Ctrl+Shift+Esc, choose Run new task, and type: explorer");
        }
    }

    /// <summary>
    /// Light Feather runs as administrator; anything it starts for the user must not inherit that.
    /// This borrows the normal token of a process already running in the user's session.
    /// </summary>
    internal static class Deelevate
    {
        static readonly string[] TokenDonors = { "sihost.exe", "taskhostw.exe", "ctfmon.exe", "runtimebroker.exe" };

        /// <summary>CreateProcessWithTokenW refuses command lines of this many characters or more.</summary>
        const int MaxTokenCommandLine = 1024;

        public static bool Launch(string commandLine, string workingDirectory, Action<string> log)
        {
            if (!Program.Elevated) return StartPlain(commandLine, workingDirectory, log);

            IntPtr token = UserToken();
            if (token == IntPtr.Zero)
            {
                // Only the program: its arguments may hold a sign-in token.
                log("  Could not start without admin rights, skipped: " + ProgramOf(commandLine));
                return false;
            }

            IntPtr environment = IntPtr.Zero;
            try
            {
                Native.CreateEnvironmentBlock(out environment, token, false);
                // A longer line starts as a child of the shell instead; failing that, the program starts alone.
                if (commandLine.Length >= MaxTokenCommandLine)
                {
                    if (StartUnderShell(commandLine, workingDirectory, environment)) return true;
                    commandLine = ProgramOf(commandLine);
                    log("  The command line of " + commandLine + " is too long to pass on; it starts without its arguments.");
                }
                var startup = new Native.STARTUPINFO();
                startup.cb = Marshal.SizeOf(typeof(Native.STARTUPINFO));
                Native.PROCESS_INFORMATION info;
                var command = new StringBuilder(commandLine, commandLine.Length + 2);
                bool ok = Native.CreateProcessWithTokenW(token, 0, null, command,
                    environment != IntPtr.Zero ? Native.CREATE_UNICODE_ENVIRONMENT : 0,
                    environment, workingDirectory, ref startup, out info);
                if (!ok)
                {
                    log("  Could not start " + ProgramOf(commandLine) + " (error " + Marshal.GetLastWin32Error() + ")");
                    return false;
                }
                Native.CloseHandle(info.hThread);
                Native.CloseHandle(info.hProcess);
                return true;
            }
            finally
            {
                if (environment != IntPtr.Zero) Native.DestroyEnvironmentBlock(environment);
                Native.CloseHandle(token);
            }
        }

        static IntPtr UserToken()
        {
            var candidates = new List<uint>();
            uint shellPid;
            IntPtr shell = Native.GetShellWindow();
            if (shell != IntPtr.Zero && Native.GetWindowThreadProcessId(shell, out shellPid) != 0) candidates.Add(shellPid);
            foreach (var p in ProcessScanner.Scan())
                if (p.Session == ProcessScanner.MySession && Array.IndexOf(TokenDonors, p.Name.ToLowerInvariant()) >= 0)
                    candidates.Add(p.Pid);

            foreach (uint pid in candidates)
            {
                IntPtr process = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (process == IntPtr.Zero) continue;
                IntPtr token = IntPtr.Zero, primary;
                try
                {
                    if (!Native.OpenProcessToken(process, Native.TOKEN_DUPLICATE, out token)) continue;
                    if (Native.DuplicateTokenEx(token, Native.TOKEN_FOR_LAUNCH, IntPtr.Zero, 2, 1, out primary)) return primary;
                }
                finally
                {
                    if (token != IntPtr.Zero) Native.CloseHandle(token);
                    Native.CloseHandle(process);
                }
            }
            return IntPtr.Zero;
        }

        const uint PROCESS_CREATE_PROCESS = 0x0080, EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
        static readonly IntPtr ParentProcessAttribute = new IntPtr(0x00020000);   // PROC_THREAD_ATTRIBUTE_PARENT_PROCESS

        [StructLayout(LayoutKind.Sequential)]
        struct STARTUPINFOEX
        {
            public Native.STARTUPINFO StartupInfo;
            public IntPtr AttributeList;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size,
            IntPtr previousValue, IntPtr returnSize);

        [DllImport("kernel32.dll")]
        static extern void DeleteProcThreadAttributeList(IntPtr list);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateProcessW")]
        static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment, string currentDirectory,
            ref STARTUPINFOEX startupInfo, out Native.PROCESS_INFORMATION processInfo);

        /// <summary>
        /// Starts a command line as a child of the shell. Windows gives such a process its parent's token, so it
        /// runs without admin rights, and the line may be as long as for any program.
        /// </summary>
        static bool StartUnderShell(string commandLine, string workingDirectory, IntPtr environment)
        {
            uint shellPid;
            IntPtr window = Native.GetShellWindow();
            if (window == IntPtr.Zero || Native.GetWindowThreadProcessId(window, out shellPid) == 0) return false;
            IntPtr shell = Native.OpenProcess(PROCESS_CREATE_PROCESS, false, shellPid);
            if (shell == IntPtr.Zero) return false;
            IntPtr list = IntPtr.Zero, value = IntPtr.Zero;
            bool listReady = false;
            try
            {
                var size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                list = Marshal.AllocHGlobal(size);
                if (!InitializeProcThreadAttributeList(list, 1, 0, ref size)) return false;
                listReady = true;
                // The attribute points at the handle, which must stay valid until the list is deleted.
                value = Marshal.AllocHGlobal(IntPtr.Size);
                Marshal.WriteIntPtr(value, shell);
                if (!UpdateProcThreadAttribute(list, 0, ParentProcessAttribute, value, new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                    return false;

                var startup = new STARTUPINFOEX { AttributeList = list };
                startup.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
                Native.PROCESS_INFORMATION info;
                var command = new StringBuilder(commandLine, commandLine.Length + 2);
                if (!CreateProcess(null, command, IntPtr.Zero, IntPtr.Zero, false,
                    EXTENDED_STARTUPINFO_PRESENT | (environment != IntPtr.Zero ? Native.CREATE_UNICODE_ENVIRONMENT : 0),
                    environment, workingDirectory, ref startup, out info)) return false;
                Native.CloseHandle(info.hThread);
                Native.CloseHandle(info.hProcess);
                return true;
            }
            finally
            {
                if (listReady) DeleteProcThreadAttributeList(list);
                if (list != IntPtr.Zero) Marshal.FreeHGlobal(list);
                if (value != IntPtr.Zero) Marshal.FreeHGlobal(value);
                Native.CloseHandle(shell);
            }
        }

        /// <summary>The program part of a command line, quoted.</summary>
        static string ProgramOf(string commandLine)
        {
            string s = commandLine.Trim();
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                return end > 0 ? s.Substring(0, end + 1) : s;
            }
            int exe = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe > 0) return "\"" + s.Substring(0, exe + 4) + "\"";
            int space = s.IndexOf(' ');
            return space > 0 ? s.Substring(0, space) : s;
        }

        static bool StartPlain(string commandLine, string workingDirectory, Action<string> log)
        {
            try
            {
                string file = commandLine.Trim(), arguments = "";
                if (file.StartsWith("\""))
                {
                    int end = file.IndexOf('"', 1);
                    if (end > 0) { arguments = file.Substring(end + 1).Trim(); file = file.Substring(1, end - 1); }
                }
                else if (!File.Exists(file))
                {
                    int space = file.IndexOf(' ');
                    if (space > 0) { arguments = file.Substring(space + 1).Trim(); file = file.Substring(0, space); }
                }
                Process.Start(new ProcessStartInfo(file, arguments) { WorkingDirectory = workingDirectory, UseShellExecute = false });
                return true;
            }
            catch (Exception ex)
            {
                log("  Could not start " + ProgramOf(commandLine) + ": " + ex.Message);
                return false;
            }
        }
    }

    internal static class MemoryTweak
    {
        public static long Available()
        {
            var status = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX)) };
            return Native.GlobalMemoryStatusEx(ref status) ? (long)status.ullAvailPhys : 0;
        }

        /// <summary>
        /// Pages out the memory of large background apps that are still open, but only when memory is
        /// actually short. With memory to spare, trimming does nothing useful: the pages come straight
        /// back from disk when the app is used again (notes/smart-boost/research/memory-storage-io.md).
        /// Only processes the boost held back are trimmed: never the game, apps kept to be used while
        /// playing (held back only lightly), or the app in front.
        /// </summary>
        public static void Trim(Snapshot snap, Action<string> log)
        {
            var status = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX)) };
            if (!Native.GlobalMemoryStatusEx(ref status)) return;
            bool large = status.ullTotalPhys > 24UL << 30;
            uint gate = large ? 75u : 65u;
            if (status.dwMemoryLoad <= gate)
            {
                log("Memory is fine (" + status.dwMemoryLoad + "% in use), so nothing was trimmed.");
                return;
            }

            long minimum = large ? 512L << 20 : 196L << 20;
            uint front = 0;
            IntPtr window = Native.GetForegroundWindow();
            if (window != IntPtr.Zero) Native.GetWindowThreadProcessId(window, out front);

            int trimmed = 0;
            long bytes = 0;
            foreach (var t in snap.Treated)
            {
                if (t.Game || !t.Applied || t.Level == LimitLevel.Light || t.Pid == front) continue;
                IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_QUOTA, false, t.Pid);
                if (h == IntPtr.Zero) continue;
                try
                {
                    // The PID must still belong to the process that was held back.
                    long created, exit, kernel, user;
                    if (!Native.GetProcessTimes(h, out created, out exit, out kernel, out user) || created != t.Created) continue;
                    Native.PROCESS_MEMORY_COUNTERS counters;
                    if (!Native.GetProcessMemoryInfo(h, out counters, (uint)Marshal.SizeOf(typeof(Native.PROCESS_MEMORY_COUNTERS)))) continue;
                    long size = (long)counters.WorkingSetSize.ToUInt64();
                    if (size >= minimum && Native.EmptyWorkingSet(h)) { trimmed++; bytes += size; }
                }
                finally { Native.CloseHandle(h); }
            }
            log("Memory is " + status.dwMemoryLoad + "% in use: paged out " + trimmed + " large background apps (about "
                + Format.Bytes(bytes) + ").");
        }

        public static void TrimSelf() { Native.EmptyWorkingSet(Native.GetCurrentProcess()); }
    }
}
