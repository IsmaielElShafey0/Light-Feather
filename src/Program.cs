using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace LightFeather
{
    internal static class Program
    {
        public static bool Elevated;

        const string SingleInstance = @"Local\LightFeather.SingleInstance";
        /// <summary>Held while a shortcut's --enter or --exit changes the boost without a window.</summary>
        const string CommandMutex = @"Local\LightFeather.Command";
        /// <summary>How long a second Light Feather keeps trying to reach the window, which may still be starting.</summary>
        const int ForwardWaitMs = 10000;
        /// <summary>How long one command waits for another; a boost takes seconds, a slow service stop a little longer.</summary>
        const int CommandWaitMs = 60000;
        const uint SMTO_ABORTIFHUNG = 0x2;

        /// <summary>
        /// Where a report goes when no file is given: the data folder, which takes changes from administrators only,
        /// or without admin rights this user's own folder (%LOCALAPPDATA%\LightFeather).
        /// </summary>
        static string ReportFile(string name)
        {
            string dir = Elevated ? Store.Dir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LightFeather");
            return Path.Combine(dir, name);
        }

        /// <summary>
        /// Switches: --enter and --exit switch the boost without showing the window (for shortcuts; when Light Feather
        /// is already running, that instance makes the change); --dry-run [file] writes what a boost would do; --detect
        /// [file] writes which running programs look like games and why; --bench-boost is FrameBench's scoped boost, --bench-undo puts it back;
        /// --frame-test [file] measures the frame rate of every program for 20 seconds; --crisp-test, --net-test,
        /// --laptop-test, --sharpen-test and --frame-cap try one part of the boost on its own (see DevTest); --no-elevate
        /// and --shot are for development. --tray starts in the tray without showing the window (start with Windows);
        /// --autostart on|off makes or removes that start; --uninstall [--purge] [--out file] is what the uninstaller runs
        /// before it removes the files.
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            Elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            // Before anything reads the journal: one Light Feather wrote with admin rights before the folder was
            // protected is taken over here, instead of being set aside as untrusted. Does nothing without admin rights.
            SafetyNet.ProtectStore(Log.Write);
            Log.TrimFile();

            if (Has(args, "--dry-run"))
            {
                string file = After(args, "--dry-run") ?? ReportFile("dry-run.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
                File.WriteAllText(file, GamingMode.DryRun(Config.Load()));
                return 0;
            }

            if (Has(args, "--detect"))
            {
                string file = After(args, "--detect") ?? ReportFile("detect.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
                var config = Config.Load();
                GameLibrary library;
                using (var user = UserHive.Open()) library = GameLibrary.Load(user);
                File.WriteAllText(file, GameDetector.Describe(library, config.PinnedGames, config.NotGames));
                return 0;
            }

            if (Has(args, "--bench-boost")) return BenchBoost.Run(args, After);
            if (Has(args, "--bench-undo")) return BenchBoost.Undo(args, After);
            if (Has(args, "--crisp-test") || Has(args, "--net-test") || Has(args, "--laptop-test") || Has(args, "--sharpen-test") || Has(args, "--frame-cap"))
                return DevTest.Run(args, After);

            // --register only refreshes the Start menu shortcut. A normal launch does the same, and does it
            // before asking for admin rights so the shortcut lands in the signed-in user's own Start menu.
            bool development = Has(args, "--no-elevate") || Has(args, "--shot");
            bool headless = Has(args, "--enter") || Has(args, "--exit") || Has(args, "--frame-test")
                || Has(args, "--autostart") || Has(args, "--uninstall");
            if (Has(args, "--register") || (!development && !headless)) StartMenu.Sync(Config.Load().StartMenuShortcut);
            if (Has(args, "--register")) return 0;

            // Light Feather already runs, for instance in the tray since sign-in: a start from the Start menu shows that
            // window, without the UAC prompt a second copy with admin rights would need (the window takes this one message
            // from programs without them). A start in the tray has nothing to do then.
            bool tray = Has(args, AutoStart.TraySwitch);
            if (!Elevated && !development && !headless && WindowRuns())
            {
                if (tray) return 0;
                if (Forward(MainForm.ShowMessage, IntPtr.Zero)) return 0;
            }

            if (!Elevated && !development)
            {
                FullPathAfter(args, "--frame-test");   // the elevated copy may start in another folder
                FullPathAfter(args, "--out");
                return RelaunchAsAdmin(args);
            }

            if (Has(args, "--frame-test")) return FrameTest(After(args, "--frame-test"));
            if (Has(args, "--autostart")) return SetAutoStart(After(args, "--autostart"));
            if (Has(args, "--uninstall")) return Uninstall(Has(args, "--purge"), After(args, "--out"));

            if (Has(args, "--exit") || Has(args, "--enter"))
            {
                bool exit = Has(args, "--exit");
                uint message = exit ? MainForm.ExitMessage : MainForm.EnterMessage;
                var settingsOnly = new IntPtr(!exit && Has(args, "--settings-only") ? 1 : 0);
                Stopwatch forwarding = null;
                // Never the window's mutex: a window started meanwhile must not be turned away. The command mutex keeps
                // two commands, or a command and a starting window, from using the journal at the same time.
                using (var command = new Mutex(false, CommandMutex))
                {
                    while (true)
                    {
                        if (!Take(command, CommandWaitMs))
                        {
                            Log.Write("Gaming mode was not " + (exit ? "ended" : "started") + ": another Light Feather command did not finish.");
                            return 1;
                        }
                        try
                        {
                            if (!WindowRuns())
                            {
                                if (exit) GamingMode.Exit(HeadlessProfile(args), Log.Write);
                                else GamingMode.Enter(HeadlessProfile(args), Log.Write, RunningGame());
                                return 0;
                            }
                        }
                        finally { command.ReleaseMutex(); }
                        // Light Feather is running: the boost, its guard and the requests that keep the PC awake
                        // belong to that process, so it makes the change itself. It may still be starting.
                        if (Forward(message, settingsOnly)) return 0;
                        if (forwarding == null) forwarding = Stopwatch.StartNew();
                        else if (forwarding.ElapsedMilliseconds > ForwardWaitMs)
                        {
                            Log.Write("Gaming mode was not " + (exit ? "ended" : "started") + ": the Light Feather window did not answer.");
                            return 1;
                        }
                        Thread.Sleep(250);
                    }
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Every error is logged; only the first one interrupts with a message.
            bool quiet = Has(args, "--shot");
            Application.ThreadException += (s, e) =>
            {
                Log.Write("Unexpected error: " + e.Exception);
                if (quiet) return;
                quiet = true;
                MessageBox.Show(e.Exception.Message + "\n\nDetails are on the Activity tab.", "Light Feather",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            };

            if (Has(args, "--shot"))
            {
                using (var form = new MainForm(Config.Load()))
                    form.Screenshot(After(args, "--shot"), After(args, "--page"));
                return 0;
            }

            bool first;
            using (var instance = new Mutex(true, SingleInstance, out first))
            {
                if (!first)
                {
                    if (tray) return 0;
                    // Already running: ask that window to come forward. One that is closing, or a command that looks at
                    // the mutex for a moment, lets go of it soon: then this one opens instead.
                    var waited = Stopwatch.StartNew();
                    while (true)
                    {
                        if (Forward(MainForm.ShowMessage, IntPtr.Zero)) return 0;
                        if (Take(instance, 250)) break;
                        if (waited.ElapsedMilliseconds > ForwardWaitMs)
                        {
                            Log.Write("Light Feather is already running, but its window did not answer.");
                            return 1;
                        }
                    }
                }
                // A shortcut's command that is changing the boost right now finishes before the window reads the journal.
                // The wait ends: every step of a command has a time limit, and a command that dies abandons the mutex,
                // which counts as taken.
                using (var command = new Mutex(false, CommandMutex))
                {
                    if (!Take(command, CommandWaitMs))
                    {
                        Log.Write("Waiting for a shortcut's --enter or --exit to finish before opening.");
                        while (!Take(command, CommandWaitMs)) { }
                    }
                    command.ReleaseMutex();
                }
                Application.Run(new MainForm(Config.Load()) { StartInTray = tray });
            }
            return 0;
        }

        /// <summary>--autostart on|off: the setup's "Start with Windows" (see AutoStart).</summary>
        static int SetAutoStart(string value)
        {
            bool on = string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);
            if (!on && !string.Equals(value, "off", StringComparison.OrdinalIgnoreCase))
            {
                Log.Write("--autostart needs on or off.");
                return 2;
            }
            return AutoStart.Set(on, Log.Write) ? 0 : 1;
        }

        /// <summary>How long a window that took the request to quit has to close; its controller waits up to 25 s.</summary>
        const int QuitWaitMs = 30000;

        /// <summary>
        /// --uninstall [--purge] [--out file]: what the uninstaller runs before it removes the files. Closes the Light
        /// Feather windows of this session, ends a boost that is on and puts back what it changed, takes away games'
        /// launch settings and frame rate caps, start with Windows and the Start menu shortcut; with --purge also the data
        /// folder (settings, game list, log). 0 when everything was put back.
        /// </summary>
        static int Uninstall(bool purge, string file)
        {
            var lines = new List<string>();
            bool purged = false;
            Action<string> log = line =>
            {
                lines.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
                if (!purged) Log.Write(line);   // the log is in the data folder
            };
            log("Uninstalling Light Feather: putting back what it changed.");
            bool ok = QuitWindows(log);
            using (var command = new Mutex(false, CommandMutex))
            {
                if (!Take(command, CommandWaitMs))
                {
                    log("! Another Light Feather command did not finish, so a boost that is on was not ended.");
                    ok = false;
                }
                else
                {
                    try { GamingMode.Exit(Config.Load().Gaming, log); }
                    finally { command.ReleaseMutex(); }
                }
            }
            if (File.Exists(Store.ActiveFile))
            {
                log("! The boost could not be fully put back; its record stays in " + Store.Dir + ".");
                ok = false;
            }
            if (!BoostController.RemoveAllLaunchSettings(log)) ok = false;
            // A boost still recorded puts its own plan back later; the power plan Light Feather made goes once none is.
            if (!File.Exists(Store.ActiveFile) && !PowerTweak.RemoveFeatherScheme(log)) ok = false;
            if (!AutoStart.Set(false, log)) ok = false;
            StartMenu.Sync(false);
            if (purge && !ok) log("Light Feather's data folder stays, because not everything could be put back: " + Store.Dir);
            else if (purge)
            {
                string message;
                purged = Purge(out message);
                log(message);
            }
            log(ok ? "Everything Light Feather changed is put back." : "! Not everything could be put back: see the lines above.");
            if (file != null)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
                    File.WriteAllLines(file, lines);
                }
                catch { }
            }
            return ok ? 0 : 1;
        }

        /// <summary>Deletes the data folder (settings, game list, journal, log) and this user's report folder.</summary>
        static bool Purge(out string message)
        {
            try
            {
                if (Directory.Exists(Store.Dir)) Directory.Delete(Store.Dir, true);
                string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LightFeather");
                if (Directory.Exists(local)) Directory.Delete(local, true);
                message = "Deleted Light Feather's settings, game list and log.";
                return true;
            }
            catch (Exception ex)
            {
                message = "Could not delete all of Light Feather's data: " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Closes every Light Feather window of this session, as its tray's Quit does: a boost that is on stays recorded,
        /// for the caller to end or to carry on. A window that does not take the request (an older version) is ended; its
        /// boost is recorded too. False when one is still running.
        /// </summary>
        static bool QuitWindows(Action<string> log)
        {
            string exe = Path.GetFileName(Application.ExecutablePath);
            uint self = Native.GetCurrentProcessId();
            var asked = new Dictionary<uint, bool>();
            IntPtr hwnd = IntPtr.Zero;
            while ((hwnd = Native.FindWindowEx(IntPtr.Zero, hwnd, null, MainForm.WindowTitle)) != IntPtr.Zero)
            {
                uint pid;
                if (Native.GetWindowThreadProcessId(hwnd, out pid) == 0 || pid == self) continue;
                var owner = new Proc { Pid = pid };
                ProcessScanner.Fill(owner);
                if (owner.Path == null || !string.Equals(Path.GetFileName(owner.Path), exe, StringComparison.OrdinalIgnoreCase)) continue;
                IntPtr result;
                bool taken = Native.SendMessageTimeout(hwnd, MainForm.QuitMessage, IntPtr.Zero, null, SMTO_ABORTIFHUNG, 5000, out result) != IntPtr.Zero
                    && result == new IntPtr(1);
                bool before;
                asked[pid] = taken || (asked.TryGetValue(pid, out before) && before);
            }
            bool ok = true;
            var waited = Stopwatch.StartNew();
            foreach (var entry in asked)
            {
                Process process;
                try { process = Process.GetProcessById((int)entry.Key); }
                catch (ArgumentException) { continue; }   // already closed
                using (process)
                {
                    int left = entry.Value ? Math.Max(0, QuitWaitMs - (int)waited.ElapsedMilliseconds) : 0;
                    if (process.WaitForExit(left))
                    {
                        log("Closed Light Feather.");
                        continue;
                    }
                    try
                    {
                        process.Kill();
                        process.WaitForExit(5000);
                        log("Ended a Light Feather that did not close by itself" + (entry.Value ? "" : " (an older version)")
                            + "; a boost it had on is put back with the rest.");
                    }
                    catch (Exception ex)
                    {
                        log("! Could not end a running Light Feather: " + ex.Message);
                        ok = false;
                    }
                }
            }
            return ok;
        }

        /// <summary>Waits for a mutex. One whose owner ended without letting go is taken over.</summary>
        static bool Take(Mutex mutex, int timeoutMs)
        {
            try { return mutex.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { return true; }
        }

        /// <summary>A Light Feather window runs in this session (it holds the single-instance mutex).</summary>
        static bool WindowRuns()
        {
            Mutex mutex;
            try
            {
                if (!Mutex.TryOpenExisting(SingleInstance, out mutex)) return false;
                mutex.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }   // it exists
        }

        /// <summary>
        /// Hands a message to the Light Feather window of this session and waits for its answer: true when the window
        /// took the request. Other windows with the same title (a message box) are passed over.
        /// </summary>
        static bool Forward(uint message, IntPtr wParam)
        {
            string exe = Path.GetFileName(Application.ExecutablePath);
            uint self = Native.GetCurrentProcessId();
            IntPtr hwnd = IntPtr.Zero;
            while ((hwnd = Native.FindWindowEx(IntPtr.Zero, hwnd, null, MainForm.WindowTitle)) != IntPtr.Zero)
            {
                uint pid;
                if (Native.GetWindowThreadProcessId(hwnd, out pid) == 0 || pid == self) continue;
                var owner = new Proc { Pid = pid };
                ProcessScanner.Fill(owner);
                if (owner.Path == null || !string.Equals(Path.GetFileName(owner.Path), exe, StringComparison.OrdinalIgnoreCase)) continue;
                IntPtr result;
                if (Native.SendMessageTimeout(hwnd, message, wParam, null, SMTO_ABORTIFHUNG, 5000, out result) != IntPtr.Zero
                    && result == new IntPtr(1)) return true;
            }
            return false;
        }

        /// <summary>--settings-only limits a run to Windows settings: no app is closed and no service stopped.</summary>
        static Profile HeadlessProfile(string[] args)
        {
            var profile = Config.Load().Gaming;
            if (Has(args, "--settings-only")) LimitToSettings(profile);
            return profile;
        }

        /// <summary>What --settings-only means; the running window applies it too when a shortcut hands it the boost.</summary>
        internal static void LimitToSettings(Profile profile)
        {
            profile.CloseApps = false;
            profile.StopServices = false;
            profile.CloseShell = false;
            profile.FreeMemory = false;
        }

        /// <summary>
        /// Development aid: measures the frame rate of every program that shows frames for 20 seconds, and writes one
        /// line per stream plus anything the measurement reported.
        /// </summary>
        static int FrameTest(string file)
        {
            file = file ?? ReportFile("frame-test.txt");
            var lines = new List<string>();
            bool started = FrameMeter.Start(null, true, lines.Add);
            if (started)
            {
                Thread.Sleep(20000);
                var streams = FrameMeter.StopAll(lines.Add);
                foreach (var stream in streams) lines.Add(stream.Key + ": " + stream.Value);
                if (streams.Count == 0) lines.Add("No program showed enough frames in 20 seconds to measure.");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
            File.WriteAllLines(file, lines);
            return started ? 0 : 1;
        }

        /// <summary>Turns the file named after a switch into a full path.</summary>
        static void FullPathAfter(string[] args, string name)
        {
            if (After(args, name) == null) return;
            int i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            try { args[i + 1] = Path.GetFullPath(args[i + 1]); }
            catch { }   // an unusable path fails where it is used
        }

        /// <summary>A game that is running now, so a boost from a shortcut is for it.</summary>
        static BoostContext RunningGame()
        {
            try
            {
                var config = Config.Load();
                GameLibrary library;
                using (var user = UserHive.Open()) library = GameLibrary.Load(user);
                return new BoostContext
                {
                    Library = library,
                    Game = GameDetector.FindRunningGame(library, config.PinnedGames, config.NotGames, null),
                };
            }
            catch (Exception ex)
            {
                Log.Write("Could not look for a running game: " + Format.Error(ex));
                return new BoostContext();
            }
        }

        internal static bool Has(string[] args, string name)
        {
            return args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        }

        internal static string After(string[] args, string name)
        {
            int i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null;
        }

        static int RelaunchAsAdmin(string[] args)
        {
            try
            {
                var info = new ProcessStartInfo(Application.ExecutablePath)
                {
                    Arguments = string.Join(" ", args.Select(a => "\"" + a + "\"")),
                    Verb = "runas",
                    UseShellExecute = true,
                };
                Process.Start(info);
                return 0;
            }
            catch (Win32Exception)
            {
                MessageBox.Show(
                    "Light Feather needs administrator rights to stop services and close background apps.",
                    "Light Feather", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 1;
            }
        }
    }
}
