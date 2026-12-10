using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Windows.Forms;

namespace LightFeatherSetup
{
    /// <summary>
    /// Light Feather's setup. With no switch it shows the setup window. Switches: /uninstall (what Windows' installed
    /// apps runs: Uninstall.exe in the install folder); /quiet installs or uninstalls without a window, with /noautostart,
    /// /desktop, /run (open Light Feather afterwards) and /purge (uninstall: also delete the settings); /log file;
    /// /check file writes what this PC supports, without administrator rights; /shot file renders the window to a PNG
    /// (development). Exit codes: 0 done, 1 failed, 2 not supported here or an unknown switch, 1223 administrator rights
    /// refused.
    /// </summary>
    internal static class Program
    {
        static string logFile;

        static readonly string[] Switches = { "/uninstall", "/quiet", "/noautostart", "/desktop", "/run", "/purge" };
        static readonly string[] WithFile = { "/log", "/check", "/shot" };

        [STAThread]
        static int Main(string[] args)
        {
            // A switch setup does not know never falls back to installing.
            for (int i = 0; i < args.Length; i++)
            {
                if (WithFile.Any(s => string.Equals(args[i], s, StringComparison.OrdinalIgnoreCase)) && i + 1 < args.Length && !args[i + 1].StartsWith("/")) i++;
                else if (!Switches.Concat(WithFile).Any(s => string.Equals(args[i], s, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!args.Any(a => string.Equals(a, "/quiet", StringComparison.OrdinalIgnoreCase)))
                        MessageBox.Show("Setup does not know \"" + args[i] + "\". It takes /uninstall, /quiet, /noautostart, /desktop, /run,"
                            + " /purge, /log file and /check file.", "Light Feather Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 2;
                }
            }
            bool quiet = Has(args, "/quiet");
            bool uninstall = Has(args, "/uninstall");
            logFile = FullPath(args, "/log") ?? Path.Combine(Path.GetTempPath(), "LightFeather-Setup.log");

            if (Has(args, "/check"))
            {
                string report = Checks.Report(Checks.Run());
                string file = FullPath(args, "/check");
                if (file != null) File.WriteAllText(file, report);
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (Has(args, "/shot"))
            {
                string file = FullPath(args, "/shot");
                using (var form = new SetupForm(uninstall, new Options()))
                {
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-30000, -30000);
                    form.ShowInTaskbar = false;
                    form.Show();
                    Application.DoEvents();
                    using (var bitmap = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
                        bitmap.Save(file ?? "setup.png", ImageFormat.Png);
                    }
                }
                return 0;
            }

            if (!Elevated) return Relaunch(args, quiet);

            var options = new Options
            {
                AutoStart = !Has(args, "/noautostart"),
                Desktop = Has(args, "/desktop") || (!uninstall && Installer.HasDesktopShortcut()),
                Run = quiet ? Has(args, "/run") : true,
                Purge = Has(args, "/purge"),
            };
            Log("Light Feather Setup " + Installer.Version + (uninstall ? ", uninstall" : ", install") + (quiet ? ", quiet" : "") + ".");

            if (!quiet)
            {
                Application.Run(new SetupForm(uninstall, options));
                Installer.RemoveUninstallerOnExit();
                return 0;
            }

            if (!uninstall)
            {
                var checks = Checks.Run();
                foreach (var c in checks) Log(c.Mark + " " + c.Name + ": " + c.Detail);
                if (Checks.Blocked(checks)) return 2;
            }
            Func<string, bool, bool> answer = (question, quietAnswer) =>
            {
                Log((quietAnswer ? "Yes: " : "No: ") + question);
                return quietAnswer;
            };
            bool ok = uninstall ? Installer.Uninstall(options, Log, answer) : Installer.Install(options, Log, answer);
            if (ok && !uninstall && options.Run) Installer.Open(Log);
            Installer.RemoveUninstallerOnExit();
            return ok ? 0 : 1;
        }

        public static bool Elevated
        {
            get { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        }

        /// <summary>Appends a line to the setup log (%TEMP%\LightFeather-Setup.log unless /log names another).</summary>
        public static void Log(string line)
        {
            try { File.AppendAllText(logFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine); }
            catch { }
        }

        /// <summary>Starts this setup again with administrator rights; a quiet run waits for it and passes on its result.</summary>
        static int Relaunch(string[] args, bool quiet)
        {
            try
            {
                var copy = args.ToArray();
                int i = Array.FindIndex(copy, a => string.Equals(a, "/log", StringComparison.OrdinalIgnoreCase));
                if (i >= 0 && i + 1 < copy.Length) copy[i + 1] = logFile;   // the elevated copy may start in another folder
                using (var process = Process.Start(new ProcessStartInfo(Application.ExecutablePath)
                {
                    Arguments = string.Join(" ", copy.Select(a => "\"" + a + "\"")),
                    Verb = "runas",
                    UseShellExecute = true,
                }))
                {
                    if (!quiet || process == null) return 0;
                    process.WaitForExit();
                    return process.ExitCode;
                }
            }
            catch (Win32Exception)
            {
                if (!quiet)
                    MessageBox.Show("Setup needs administrator rights to install Light Feather in Program Files.",
                        "Light Feather Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 1223;
            }
        }

        static bool Has(string[] args, string name)
        {
            return args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        }

        static string FullPath(string[] args, string name)
        {
            int i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            if (i < 0 || i + 1 >= args.Length || args[i + 1].StartsWith("/")) return null;
            try { return Path.GetFullPath(args[i + 1]); }
            catch { return args[i + 1]; }
        }
    }
}
