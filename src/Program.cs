using System;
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

        /// <summary>
        /// Switches: --enter and --exit switch the mode without showing the window (for shortcuts);
        /// --dry-run [file] writes what gaming mode would do; --no-elevate and --shot are for development.
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            Elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            Log.TrimFile();

            if (Has(args, "--dry-run"))
            {
                string file = After(args, "--dry-run") ?? Path.Combine(Store.Dir, "dry-run.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
                File.WriteAllText(file, GamingMode.DryRun(Config.Load().Gaming));
                return 0;
            }

            // --register only refreshes the Start menu shortcut. A normal launch does the same, and does it
            // before asking for admin rights so the shortcut lands in the signed-in user's own Start menu.
            bool development = Has(args, "--no-elevate") || Has(args, "--shot");
            bool headless = Has(args, "--enter") || Has(args, "--exit");
            if (Has(args, "--register") || (!development && !headless)) StartMenu.Sync(Config.Load().StartMenuShortcut);
            if (Has(args, "--register")) return 0;

            if (!Elevated && !development) return RelaunchAsAdmin(args);

            if (Has(args, "--exit")) { GamingMode.Exit(HeadlessProfile(args), Log.Write); return 0; }
            if (Has(args, "--enter")) { GamingMode.Enter(HeadlessProfile(args), Log.Write); return 0; }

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
            using (new Mutex(true, @"Local\LightFeather.SingleInstance", out first))
            {
                if (!first)
                {
                    // Already running: ask that window to come forward.
                    Native.PostMessage(Native.HWND_BROADCAST, MainForm.ShowMessage, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }
                Application.Run(new MainForm(Config.Load()));
            }
            return 0;
        }

        /// <summary>--settings-only limits a run to Windows settings: no app is closed and no service stopped.</summary>
        static Profile HeadlessProfile(string[] args)
        {
            var profile = Config.Load().Gaming;
            if (Has(args, "--settings-only"))
            {
                profile.CloseApps = false;
                profile.StopServices = false;
                profile.CloseShell = false;
                profile.FreeMemory = false;
            }
            return profile;
        }

        static bool Has(string[] args, string name)
        {
            return args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        }

        static string After(string[] args, string name)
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
