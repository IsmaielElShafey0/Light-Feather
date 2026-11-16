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
            foreach (var p in ProcessScanner.Scan())
            {
                if (p.Session != ProcessScanner.MySession) continue;
                if (!string.Equals(p.Path, shell, StringComparison.OrdinalIgnoreCase)) continue;
                int error;
                // Exit code 1 tells Windows this was deliberate, so it does not restart the shell.
                if (ProcessScanner.Kill(p, out error) == KillResult.Killed) closed++;
            }
            if (closed == 0) { log("The Windows shell was not running."); return; }

            snap.ShellClosed = true;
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

        public static bool Launch(string commandLine, string workingDirectory, Action<string> log)
        {
            if (!Program.Elevated) return StartPlain(commandLine, workingDirectory, log);

            IntPtr token = UserToken();
            if (token == IntPtr.Zero)
            {
                log("  Could not start without admin rights, skipped: " + commandLine);
                return false;
            }

            IntPtr environment = IntPtr.Zero;
            try
            {
                Native.CreateEnvironmentBlock(out environment, token, false);
                var startup = new Native.STARTUPINFO();
                startup.cb = Marshal.SizeOf(typeof(Native.STARTUPINFO));
                Native.PROCESS_INFORMATION info;
                var command = new StringBuilder(commandLine, commandLine.Length + 2);
                bool ok = Native.CreateProcessWithTokenW(token, 0, null, command,
                    environment != IntPtr.Zero ? Native.CREATE_UNICODE_ENVIRONMENT : 0,
                    environment, workingDirectory, ref startup, out info);
                if (!ok)
                {
                    log("  Could not start " + commandLine + " (error " + Marshal.GetLastWin32Error() + ")");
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
                log("  Could not start " + commandLine + ": " + ex.Message);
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

        /// <summary>Asks Windows to page out idle memory of everything except kept apps.</summary>
        public static void Trim(Profile cfg, Action<string> log)
        {
            var procs = ProcessScanner.Scan();
            ProcessScanner.Classify(procs, Rules.From(cfg));
            int trimmed = 0;
            foreach (var p in procs)
            {
                if (p.IsKept || p.Pid == 0 || p.Pid == 4) continue;
                IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_QUOTA, false, p.Pid);
                if (h == IntPtr.Zero) continue;
                if (Native.EmptyWorkingSet(h)) trimmed++;
                Native.CloseHandle(h);
            }
            log("Trimmed memory of " + trimmed + " background processes.");
        }

        public static void TrimSelf() { Native.EmptyWorkingSet(Native.GetCurrentProcess()); }
    }
}
