using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LightFeatherSetup
{
    internal sealed class Options
    {
        /// <summary>Start in the tray at sign-in, so Smart Boost watches before the first game.</summary>
        public bool AutoStart = true;
        public bool Desktop;
        /// <summary>Open Light Feather when setup finishes.</summary>
        public bool Run = true;
        /// <summary>Uninstall: also delete the settings, game list and log.</summary>
        public bool Purge;
    }

    /// <summary>
    /// Installs, updates and removes Light Feather. Its data (settings, game list, the record of a boost) lives in
    /// %ProgramData%\LightFeather and stays through an update. What Light Feather changed in Windows, Light Feather puts
    /// back itself: setup asks it to (--exit, --uninstall) instead of doing it on its own.
    /// </summary>
    internal static class Installer
    {
        public const string ExeName = "LightFeather.exe", UninstallerName = "Uninstall.exe";
        const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\LightFeather";
        const string Publisher = "Ismaiel ElShafey";
        static readonly string[] Files = { "LightFeather.exe", "README.md", "LICENSE.md", "CHANGELOG.md" };
        /// <summary>Light Feather's window title, and the message that asks it to close as its tray's Quit does.</summary>
        const string WindowTitle = "Light Feather";
        /// <summary>The sign-in task Light Feather's --autostart makes (AutoStart.TaskName).</summary>
        const string TaskName = "Light Feather";
        static readonly uint QuitMessage = Native.RegisterWindowMessage("LightFeather.Quit");
        /// <summary>How long a window that took the request has to close: its last work may take up to 25 s.</summary>
        const int QuitWaitMs = 30000;

        public static string Version
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        /// <summary>Program Files, where only administrators can change it: start with Windows runs it with their rights.</summary>
        public static string DefaultDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Light Feather"); }
        }

        static string DataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LightFeather"); }
        }

        static string DesktopLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Light Feather.lnk"); }
        }

        /// <summary>The version Windows lists as installed, or null.</summary>
        public static string InstalledVersion() { return Read("DisplayVersion"); }

        /// <summary>The folder of the installed Light Feather: the one Windows lists, else where this uninstaller runs.</summary>
        public static string InstalledDir()
        {
            string listed = Read("InstallLocation");
            if (!string.IsNullOrEmpty(listed)) return listed;
            string here = Path.GetDirectoryName(Application.ExecutablePath);
            return File.Exists(Path.Combine(here, ExeName)) ? here : DefaultDir;
        }

        /// <summary>The installed copy already has a desktop shortcut.</summary>
        public static bool HasDesktopShortcut()
        {
            try
            {
                return File.Exists(DesktopLink)
                    && string.Equals(Native.ShortcutTarget(DesktopLink), Path.Combine(DefaultDir, ExeName), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static string Read(string name)
        {
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = hklm.OpenSubKey(Key))
                    return key == null ? null : key.GetValue(name) as string;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------ install

        /// <param name="ask">A question and the answer to give without a window.</param>
        public static bool Install(Options options, Action<string> log, Func<string, bool, bool> ask)
        {
            string dir = DefaultDir, exe = Path.Combine(dir, ExeName);
            string old = InstalledVersion();
            log(old == null ? "Installing Light Feather " + Version + " in " + dir + "."
                : "Updating Light Feather " + old + " to " + Version + " in " + dir + ". Your settings and game list stay.");
            bool wasRunning = Running().Count > 0;
            if (!CloseRunning(log, ask)) return false;
            try
            {
                Directory.CreateDirectory(dir);
                foreach (var name in Files) Extract(name, Path.Combine(dir, name));
                string self = Path.GetFullPath(Application.ExecutablePath), uninstaller = Path.Combine(dir, UninstallerName);
                if (!string.Equals(self, Path.GetFullPath(uninstaller), StringComparison.OrdinalIgnoreCase))
                    Place(uninstaller, temp => File.Copy(self, temp, true));
                log("Copied Light Feather's files.");
                Register(dir);
                log("Added Light Feather to Windows' installed apps.");
            }
            catch (Exception ex)
            {
                log("! Could not copy Light Feather's files: " + ex.Message);
                return false;
            }

            // A boost left on by the Light Feather that was running is put back, so the new one starts clean.
            if (File.Exists(Path.Combine(DataDir, "active.json")))
                Run(exe, "--exit", 180000, log, "Put back the boost that was on.",
                    "! The boost that was on could not be put back now; Light Feather finishes that when it next runs.");
            Run(exe, "--register", 30000, log, null, "! Could not make the Start menu shortcut.");
            Desktop(options.Desktop, exe, log);
            bool autoStart = Run(exe, "--autostart " + (options.AutoStart ? "on" : "off"), 30000, log,
                options.AutoStart ? "Light Feather starts with Windows, in the tray." : null,
                "! Could not set up start with Windows; it can be turned on in Light Feather's Options.") && options.AutoStart;
            log("Light Feather " + Version + " is installed.");
            // Setup closed the Light Feather that was running. Unless it opens the window anyway, the new one goes back in the
            // tray through its sign-in task: the task starts it as the signed-in user, and not as setup's child, so a script
            // or deployment tool that waits for setup and everything it started is not left waiting on Light Feather.
            if (wasRunning && !options.Run)
            {
                if (autoStart && Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Run /TN \"" + TaskName + "\"", 30000, null, null, null))
                    log("Light Feather was running, so it is back in the tray.");
                else
                    log("Light Feather was closed for the update: open it from the Start menu to have Smart Boost watching again.");
            }
            return true;
        }

        /// <summary>Opens the installed Light Feather, with setup's administrator rights.</summary>
        public static void Open(Action<string> log)
        {
            string exe = Path.Combine(DefaultDir, ExeName);
            try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = DefaultDir }).Dispose(); }
            catch (Exception ex) { log("! Could not open Light Feather: " + ex.Message); }
        }

        static void Extract(string name, string dest)
        {
            Place(dest, temp =>
            {
                using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload\\" + name))
                {
                    if (source == null) throw new FileNotFoundException("this setup does not carry " + name);
                    using (var target = File.Create(temp)) source.CopyTo(target);
                }
            });
        }

        /// <summary>Writes a file beside its place, then swaps it in; a file still in use gets a few seconds.</summary>
        static void Place(string dest, Action<string> write)
        {
            string temp = dest + ".new";
            write(temp);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(dest)) File.Delete(dest);
                    File.Move(temp, dest);
                    return;
                }
                catch (Exception) when (attempt < 20) { Thread.Sleep(250); }
                catch (Exception)
                {
                    try { File.Delete(temp); } catch { }
                    throw;
                }
            }
        }

        static void Register(string dir)
        {
            string exe = Path.Combine(dir, ExeName), uninstaller = Path.Combine(dir, UninstallerName);
            long bytes = Files.Concat(new[] { UninstallerName }).Select(n => Path.Combine(dir, n)).Where(File.Exists)
                .Sum(f => new FileInfo(f).Length);
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = hklm.CreateSubKey(Key))
            {
                key.SetValue("DisplayName", "Light Feather");
                key.SetValue("DisplayVersion", Version);
                key.SetValue("Publisher", Publisher);
                key.SetValue("DisplayIcon", exe + ",0");
                key.SetValue("InstallLocation", dir);
                key.SetValue("UninstallString", "\"" + uninstaller + "\" /uninstall");
                key.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /uninstall /quiet");
                key.SetValue("Comments", "Smart Boost: each game gets the PC's full speed and the network's priority, and Windows is put back when it closes");
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                key.SetValue("EstimatedSize", (int)Math.Max(1, bytes / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        static void Desktop(bool want, string exe, Action<string> log)
        {
            string link = DesktopLink;
            try
            {
                if (want)
                {
                    Native.SaveShortcut(link, exe, "Light Feather: Smart Boost for games");
                    log("Made a desktop shortcut.");
                }
                else if (File.Exists(link) && string.Equals(Native.ShortcutTarget(link), exe, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(link);
                    log("Removed the desktop shortcut.");
                }
            }
            catch (Exception ex) { log("! Could not " + (want ? "make" : "remove") + " the desktop shortcut: " + ex.Message); }
        }

        // ------------------------------------------------------------ uninstall

        public static bool Uninstall(Options options, Action<string> log, Func<string, bool, bool> ask)
        {
            string dir = InstalledDir(), exe = Path.Combine(dir, ExeName);
            log("Uninstalling Light Feather from " + dir + ".");
            if (!CloseRunning(log, ask)) return false;
            if (File.Exists(exe))
            {
                log("Light Feather puts back what it changed…");
                string report = Path.Combine(Path.GetTempPath(), "LightFeather-uninstall-" + Guid.NewGuid().ToString("N") + ".txt");
                bool done = Run(exe, "--uninstall" + (options.Purge ? " --purge" : "") + " --out \"" + report + "\"", 600000, null, null, null);
                foreach (var line in ReadAndDelete(report)) log(line);
                if (!done && !ask("Not everything Light Feather changed could be put back (see above). Remove it anyway?"
                    + " What is left stays recorded in " + DataDir + ", and installing Light Feather again finishes it.", false))
                {
                    log("Light Feather stays installed.");
                    return false;
                }
            }
            else log("! LightFeather.exe is missing from " + dir + ", so what it changed could not be put back.");

            Desktop(false, exe, log);
            foreach (var name in Files) Delete(Path.Combine(dir, name), log);
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    hklm.DeleteSubKeyTree(Key, false);
                log("Removed Light Feather from Windows' installed apps.");
            }
            catch (Exception ex) { log("! Could not remove Light Feather from Windows' installed apps: " + ex.Message); }
            RemoveFolder(dir);
            log("Light Feather is uninstalled.");
            return true;
        }

        static IEnumerable<string> ReadAndDelete(string file)
        {
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch { return new string[0]; }
            try { File.Delete(file); } catch { }
            // Light Feather's lines start with the time.
            return lines.Select(l => l.Length > 10 && l[2] == ':' && l[5] == ':' ? l.Substring(10) : l);
        }

        static void Delete(string file, Action<string> log)
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception ex) { log("! Could not delete " + file + ": " + ex.Message); }
        }

        /// <summary>
        /// The uninstaller and the folder, if nothing else is in it. When this process is that uninstaller, they go a
        /// moment after it ends.
        /// </summary>
        static void RemoveFolder(string dir)
        {
            string uninstaller = Path.Combine(dir, UninstallerName);
            bool self = string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(uninstaller), StringComparison.OrdinalIgnoreCase);
            if (!self)
            {
                try { if (File.Exists(uninstaller)) File.Delete(uninstaller); } catch { }
                try { Directory.Delete(dir, false); } catch { }
                return;
            }
            removeOnExit = dir;   // a running exe cannot be deleted: RemoveUninstallerOnExit does that as this one exits
        }

        static string removeOnExit;

        /// <summary>
        /// Called as setup exits. When this is the uninstaller that just removed Light Feather, a hidden cmd.exe deletes
        /// Uninstall.exe and the then empty folder once this process is gone: it tries every second for half a minute, which
        /// also covers the copy that started this one without administrator rights and waits for it.
        /// </summary>
        public static void RemoveUninstallerOnExit()
        {
            if (removeOnExit == null) return;
            string uninstaller = Path.Combine(removeOnExit, UninstallerName);
            try
            {
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    "/d /c for /l %i in (1,1,30) do (ping 127.0.0.1 -n 2 >nul & del /f /q \"" + uninstaller + "\" >nul 2>&1"
                    + " & if not exist \"" + uninstaller + "\" (rd \"" + removeOnExit + "\" >nul 2>&1 & exit))")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Environment.SystemDirectory,
                }).Dispose();
            }
            catch { }
        }

        // ------------------------------------------------------------ shared

        /// <summary>
        /// Closes every running Light Feather, so its files can be replaced or removed. Its windows in this session are
        /// asked to close as the tray's Quit does: a boost that is on stays recorded and is put back afterwards. One that
        /// does not close, such as an older version, which does not know that request, or another Windows user's, is
        /// ended after asking.
        /// </summary>
        public static bool CloseRunning(Action<string> log, Func<string, bool, bool> ask)
        {
            var running = Running();
            if (running.Count == 0) return true;
            try
            {
                var asked = new HashSet<int>();
                IntPtr hwnd = IntPtr.Zero;
                while ((hwnd = Native.FindWindowEx(IntPtr.Zero, hwnd, null, WindowTitle)) != IntPtr.Zero)
                {
                    uint pid;
                    if (Native.GetWindowThreadProcessId(hwnd, out pid) == 0 || !running.Any(p => p.Id == (int)pid)) continue;
                    IntPtr result;
                    if (Native.SendMessageTimeout(hwnd, QuitMessage, IntPtr.Zero, IntPtr.Zero, Native.SMTO_ABORTIFHUNG, 5000, out result) != IntPtr.Zero
                        && result == new IntPtr(1)) asked.Add((int)pid);
                }
                var waited = Stopwatch.StartNew();
                foreach (var p in running.Where(p => asked.Contains(p.Id)))
                {
                    try { p.WaitForExit(Math.Max(0, QuitWaitMs - (int)waited.ElapsedMilliseconds)); } catch { }
                }
                var left = running.Where(p => !Exited(p)).ToList();
                if (left.Count == 0)
                {
                    log("Closed the running Light Feather.");
                    return true;
                }
                if (!ask("Light Feather is still running" + (left.Any(p => !asked.Contains(p.Id)) ? " (an older version, or another Windows user's)" : "")
                    + " and did not close by itself. End it now? A boost it has on is put back afterwards.", true))
                {
                    log("Setup stopped: Light Feather is still running. Quit it from its tray icon, then run setup again.");
                    return false;
                }
                foreach (var p in left)
                {
                    try
                    {
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                    catch (Exception ex)
                    {
                        if (Exited(p)) continue;
                        log("! Could not end Light Feather: " + ex.Message);
                        return false;
                    }
                }
                log("Ended the running Light Feather.");
                return true;
            }
            finally
            {
                foreach (var p in running) p.Dispose();
            }
        }

        static List<Process> Running()
        {
            int self = Process.GetCurrentProcess().Id;
            return Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)).Where(p => p.Id != self).ToList();
        }

        static bool Exited(Process p)
        {
            try { return p.HasExited; }
            catch { return false; }
        }

        /// <summary>Runs Light Feather with a switch and waits; true when it finished and reported success.</summary>
        static bool Run(string exe, string arguments, int timeoutMs, Action<string> log, string done, string failed)
        {
            string problem = null;
            try
            {
                using (var process = Process.Start(new ProcessStartInfo(exe, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(exe),
                }))
                {
                    if (!process.WaitForExit(timeoutMs)) problem = " (it did not finish)";
                    else if (process.ExitCode == 0)
                    {
                        if (done != null && log != null) log(done);
                        return true;
                    }
                }
            }
            catch (Exception ex) { problem = " " + ex.Message; }
            if (failed != null && log != null) log(failed + (problem ?? ""));
            return false;
        }
    }
}
