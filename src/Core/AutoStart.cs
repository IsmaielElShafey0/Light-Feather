using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Principal;
using System.Windows.Forms;
using System.Xml.Linq;

namespace LightFeather
{
    /// <summary>
    /// Start with Windows: a scheduled task that starts Light Feather in the tray when this user signs in, with the
    /// administrator rights it needs and no UAC prompt, so Smart Boost watches from the first game on. The task runs the
    /// exe as administrator, so it is made only for an exe ordinary users cannot replace: one installed in Program Files.
    /// </summary>
    internal static class AutoStart
    {
        public const string TaskName = "Light Feather";
        /// <summary>The switch the task starts Light Feather with: in the tray, without showing the window.</summary>
        public const string TraySwitch = "--tray";

        const string TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        const int TASK_CREATE_OR_UPDATE = 6, TASK_LOGON_INTERACTIVE_TOKEN = 3;

        /// <summary>This exe sits where only administrators can change it, so a task may run it with their rights.</summary>
        public static bool Allowed { get { return Protected(Application.ExecutablePath); } }

        static bool Protected(string exe)
        {
            string dir;
            try { dir = Path.GetDirectoryName(Path.GetFullPath(exe)).TrimEnd('\\') + "\\"; }
            catch { return false; }
            foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string path = Environment.GetFolderPath(root);
                if (!string.IsNullOrEmpty(path) && dir.StartsWith(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>The task exists and starts this exe.</summary>
        public static bool IsOn()
        {
            try
            {
                string command = Command(Folder());
                return command != null && string.Equals(command, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        /// <summary>Makes or removes the task; false, with the reason logged, when that failed.</summary>
        public static bool Set(bool on, Action<string> log)
        {
            try
            {
                var folder = Folder();
                if (!on)
                {
                    if (Command(folder) == null) return true;
                    folder.DeleteTask(TaskName, 0);
                    log("Light Feather no longer starts with Windows.");
                    return true;
                }
                if (!Allowed)
                {
                    log("Start with Windows needs Light Feather installed with its setup, in Program Files: the task runs it with"
                        + " administrator rights, so it may only start an exe that ordinary users cannot replace.");
                    return false;
                }
                var user = WindowsIdentity.GetCurrent().User;
                if (user == null)
                {
                    log("Could not make Light Feather start with Windows: this account has no user ID.");
                    return false;
                }
                folder.RegisterTask(TaskName, Xml(user.Value, Application.ExecutablePath), TASK_CREATE_OR_UPDATE, null, null,
                    TASK_LOGON_INTERACTIVE_TOKEN, null);
                log("Light Feather starts with Windows now, in the tray: Smart Boost watches for games from the moment you sign in.");
                return true;
            }
            catch (Exception ex)
            {
                log("Could not " + (on ? "make Light Feather start" : "stop Light Feather starting") + " with Windows: " + Format.Error(ex));
                return false;
            }
        }

        /// <summary>Task Scheduler's root folder, through its COM interface.</summary>
        static dynamic Folder()
        {
            var type = Type.GetTypeFromProgID("Schedule.Service", true);
            dynamic service = Activator.CreateInstance(type);
            service.Connect();
            return service.GetFolder("\\");
        }

        /// <summary>The exe the task starts, or null when there is no task.</summary>
        static string Command(dynamic folder)
        {
            string xml;
            try { xml = folder.GetTask(TaskName).Xml; }
            catch (Exception ex) when (NotFound(ex)) { return null; }
            var command = XDocument.Parse(xml).Descendants(XName.Get("Command", TaskNamespace)).FirstOrDefault();
            return command == null ? "" : Environment.ExpandEnvironmentVariables(command.Value.Trim().Trim('"'));
        }

        /// <summary>No such task: Task Scheduler answers 0x80070002, which .NET turns into a FileNotFoundException.</summary>
        static bool NotFound(Exception ex)
        {
            for (; ex != null; ex = ex.InnerException)
                if (ex.HResult == unchecked((int)0x80070002)) return true;
            return false;
        }

        /// <summary>
        /// At this user's sign-in, ten seconds in: the exe in the tray, with the highest rights the account has. No time
        /// limit and normal priority: a task's default runs below normal and is stopped after three days, and the apps a
        /// boost reopens would start at Light Feather's priority. Runs on battery too.
        /// </summary>
        static string Xml(string sid, string exe)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n"
                + "<Task version=\"1.3\" xmlns=\"" + TaskNamespace + "\">\n"
                + "  <RegistrationInfo><Description>Starts Light Feather in the tray when you sign in, so Smart Boost catches every game. Turn it off in Light Feather's Options.</Description></RegistrationInfo>\n"
                + "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + sid + "</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>\n"
                + "  <Principals><Principal id=\"User\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\n"
                + "  <Settings>\n"
                + "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\n"
                + "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\n"
                + "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\n"
                + "    <AllowHardTerminate>true</AllowHardTerminate>\n"
                + "    <StartWhenAvailable>false</StartWhenAvailable>\n"
                + "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\n"
                + "    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\n"
                + "    <AllowStartOnDemand>true</AllowStartOnDemand>\n"
                + "    <Enabled>true</Enabled>\n"
                + "    <Hidden>false</Hidden>\n"
                + "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\n"
                + "    <WakeToRun>false</WakeToRun>\n"
                + "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\n"
                + "    <Priority>5</Priority>\n"
                + "  </Settings>\n"
                + "  <Actions Context=\"User\"><Exec><Command>\"" + SecurityElement.Escape(exe) + "\"</Command><Arguments>" + TraySwitch + "</Arguments>"
                + "<WorkingDirectory>" + SecurityElement.Escape(Path.GetDirectoryName(exe)) + "</WorkingDirectory></Exec></Actions>\n"
                + "</Task>\n";
        }
    }
}
