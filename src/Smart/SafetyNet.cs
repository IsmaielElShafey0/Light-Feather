using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>
    /// What a boost must never break (notes/smart-boost/research/safety.md): processes Windows itself
    /// protects, apps people depend on that have no window (screen readers, input methods, password
    /// managers, remote access, backups), and the journal the elevated app trusts.
    /// </summary>
    internal static class SafetyNet
    {
        // ------------------------------------------------------------ Windows says hands off

        /// <summary>HandsOff's reason for a process it could not open: usually one that has just exited.</summary>
        public const string CannotInspect = "cannot be inspected";

        /// <summary>
        /// True when Windows marks the process as critical (ending it crashes Windows), protected, or
        /// running as administrator (installers, updaters, disk and firmware tools). Where every program the
        /// user starts runs as administrator, that last one counts only for programs of other accounts and for
        /// one that would ask for admin rights with UAC on (<see cref="OrdinaryApp"/>). A process that cannot be
        /// inspected counts as hands-off too (<see cref="CannotInspect"/>). Opens it with query rights only;
        /// about 20 µs, plus reading a program file once where every program runs as administrator.
        /// </summary>
        public static bool HandsOff(uint pid, out string why)
        {
            why = null;
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) { why = CannotInspect; return true; }
            try
            {
                bool critical;
                if (IsProcessCritical(h, out critical) && critical) { why = "critical to Windows"; return true; }

                uint level = PROTECTION_LEVEL_NONE;
                if (GetProcessInformation(h, ProcessProtectionLevelInfo, ref level, 4) && level != PROTECTION_LEVEL_NONE)
                {
                    why = "protected by Windows";
                    return true;
                }

                IntPtr token;
                if (Native.OpenProcessToken(h, TOKEN_QUERY, out token))
                {
                    try
                    {
                        int elevated, length;
                        if (GetTokenInformation(token, TokenElevation, out elevated, 4, out length) && elevated != 0
                            && !OrdinaryApp(h, token))
                        {
                            why = "running as administrator";
                            return true;
                        }
                    }
                    finally { Native.CloseHandle(token); }
                }
                return false;
            }
            finally { Native.CloseHandle(h); }
        }

        /// <summary>
        /// True for a program of the signed-in user where every program they start runs as administrator (UAC off,
        /// or the built-in Administrator), so admin rights do not set an installer or updater apart from their own
        /// apps: only one that would ask for admin rights with UAC on stays hands-off (<see cref="AsksForAdmin"/>).
        /// A program elevated through a UAC prompt (a full token with a linked one) is never ordinary, whatever the
        /// shell does; nor is a program of another account (SYSTEM, or the administrator whose password elevated it),
        /// or one whose token, account or file cannot be read.
        /// </summary>
        static bool OrdinaryApp(IntPtr process, IntPtr token)
        {
            int type, length;
            if (!GetTokenInformation(token, TokenElevationType, out type, 4, out length) || type != TokenElevationTypeDefault) return false;
            if (!UserHive.ShellElevated()) return false;
            string shell = UserHive.Sid(), user = UserHive.UserOf(token);
            if (shell == null || user == null || !string.Equals(shell, user, StringComparison.OrdinalIgnoreCase)) return false;
            string path = ImagePath(process);
            return path != null && !AsksForAdmin(path);
        }

        static string ImagePath(IntPtr process)
        {
            var buffer = new StringBuilder(1024);
            uint size = (uint)buffer.Capacity;
            return Native.QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString(0, (int)size) : null;
        }

        /// <summary>
        /// The manifest asks Windows to start the program as administrator (an administrator gets highestAvailable).
        /// Matched once comments are gone: Visual Studio's template lists both levels in a comment above the real one.
        /// A match that takes too long throws, which counts as asking.
        /// </summary>
        static readonly Regex AdminManifest = new Regex(
            @"requestedExecutionLevel\b[^>]*\blevel\s*=\s*[""']\s*(requireAdministrator|highestAvailable)\s*[""']",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

        /// <summary>An XML comment, or an unclosed one up to the end, so removing them takes linear time.</summary>
        static readonly Regex XmlComment = new Regex(@"<!--.*?(?:-->|\z)", RegexOptions.Singleline | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(200));

        /// <summary>Words in an installer's or updater's name or description, which Windows also elevates programs by.</summary>
        static readonly string[] InstallerWords = { "setup", "install", "unins", "update", "patch" };

        static readonly Dictionary<string, bool> asksForAdmin = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// True when the program would run as administrator with UAC on as well: its manifest asks for admin rights, or
        /// its file name or description says setup, install, unins, update or patch. Reads the file from disk once
        /// (PeFile, never the running program). A file that cannot be read counts as asking.
        /// </summary>
        static bool AsksForAdmin(string path)
        {
            bool asks;
            lock (asksForAdmin)
                if (asksForAdmin.TryGetValue(path, out asks)) return asks;
            try
            {
                asks = InstallerLike(Path.GetFileName(path));
                if (!asks)
                {
                    var pe = PeFile.ReadManifest(path);
                    asks = pe.Subsystem == 0 || (pe.Manifest != null && AdminManifest.IsMatch(XmlComment.Replace(pe.Manifest, "")));
                }
                if (!asks) asks = InstallerLike(System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription);
            }
            catch { asks = true; }
            lock (asksForAdmin) asksForAdmin[path] = asks;
            return asks;
        }

        static bool InstallerLike(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (var word in InstallerWords)
                if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // ------------------------------------------------------------ apps people depend on

        static readonly Dictionary<string, string> EssentialNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // screen readers, magnifiers, dictation (third-party ones often have no window)
            { "nvda.exe", "screen reader" }, { "nvda_slave.exe", "screen reader" }, { "nvdahelperremoteloader.exe", "screen reader" },
            { "jfw.exe", "screen reader" }, { "zt.exe", "screen magnifier" }, { "zoomtext.exe", "screen magnifier" },
            { "natspeak.exe", "dictation" }, { "dragonbar.exe", "dictation" },
            // touch keyboard and handwriting (lives outside the Windows folder)
            { "tabtip.exe", "touch keyboard" },
            // password managers
            { "keepass.exe", "password manager" }, { "keepassxc.exe", "password manager" }, { "1password.exe", "password manager" },
            { "bitwarden.exe", "password manager" }, { "dashlane.exe", "password manager" }, { "enpass.exe", "password manager" },
            { "roboform.exe", "password manager" }, { "nordpass.exe", "password manager" }, { "protonpass.exe", "password manager" },
            { "keeperpasswordmanager.exe", "password manager" }, { "lastpass.exe", "password manager" },
            // remote access and game streaming hosts
            { "anydesk.exe", "remote access" }, { "teamviewer.exe", "remote access" }, { "teamviewer_service.exe", "remote access" },
            { "parsecd.exe", "remote access" }, { "sunshine.exe", "remote access" }, { "rustdesk.exe", "remote access" },
            { "remoting_host.exe", "remote access" }, { "tvnserver.exe", "remote access" }, { "winvnc.exe", "remote access" },
            { "vncserver.exe", "remote access" }, { "srservice.exe", "remote access" }, { "strwinclt.exe", "remote access" },
            { "nvstreamer.exe", "remote access" }, { "steamlink.exe", "remote access" },
            // backup (sync clients such as OneDrive resume after closing; backups may not)
            { "bztransmit.exe", "backup" }, { "bzbui.exe", "backup" }, { "reflectui.exe", "backup" }, { "reflectmonitor.exe", "backup" },
            { "veeam.endpoint.tray.exe", "backup" }, { "trueimagehomenotify.exe", "backup" }, { "carbonite.exe", "backup" },
            { "crashplandesktop.exe", "backup" }, { "idrivewindows.exe", "backup" }, { "duplicati.gui.trayicon.exe", "backup" },
        };

        static readonly string[] EssentialFolders =
        {
            @"\acronis\", @"\veeam\", @"\macrium\", @"\backblaze\", @"\carbonite\", @"\crashplan\",
            @"\nv access\", @"\freedom scientific\", @"\nuance\dragon",
        };

        static readonly object Gate = new object();
        static HashSet<string> atExes;
        static List<string> inputFolders;

        /// <summary>
        /// Why a process must never be closed or limited, or null. Covers assistive technology registered
        /// with Windows, third-party input methods (their DLL folders from the text-service registry),
        /// password managers, remote-access hosts and backup tools. Cheap after the first call.
        /// </summary>
        public static string Essential(Proc p)
        {
            string kind;
            if (EssentialNames.TryGetValue(p.Name, out kind)) return kind;
            Load();
            if (atExes.Contains(p.Name)) return "accessibility";
            if (string.IsNullOrEmpty(p.Path)) return null;
            string lower = p.Path.ToLowerInvariant();
            foreach (var folder in EssentialFolders)
                if (lower.IndexOf(folder, StringComparison.Ordinal) >= 0) return "backup or accessibility tool";
            foreach (var folder in inputFolders)
                if (lower.StartsWith(folder, StringComparison.Ordinal)) return "input method";
            return null;
        }

        static void Load()
        {
            lock (Gate)
            {
                if (atExes != null) return;
                atExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                inputFolders = new List<string>();
                try
                {
                    using (var ats = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Accessibility\ATs"))
                    {
                        if (ats != null)
                            foreach (var name in ats.GetSubKeyNames())
                                using (var at = ats.OpenSubKey(name))
                                {
                                    var exe = at == null ? null : at.GetValue("ATExe") as string;
                                    if (!string.IsNullOrWhiteSpace(exe)) atExes.Add(Path.GetFileName(exe.Trim()));
                                }
                    }
                }
                catch { }

                // Third-party input methods: the folders their text-service DLLs live in.
                string windows = ProcessScanner.WinDir.ToLowerInvariant();
                try
                {
                    using (var tips = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\CTF\TIP"))
                    {
                        if (tips == null) return;
                        foreach (var clsid in tips.GetSubKeyNames())
                        {
                            using (var server = Registry.ClassesRoot.OpenSubKey(@"CLSID\" + clsid + @"\InprocServer32"))
                            {
                                var dll = server == null ? null : server.GetValue(null) as string;
                                if (string.IsNullOrWhiteSpace(dll)) continue;
                                string folder;
                                try { folder = Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(dll.Trim('"', ' '))); }
                                catch { continue; }
                                if (string.IsNullOrEmpty(folder)) continue;
                                folder = folder.TrimEnd('\\').ToLowerInvariant() + "\\";
                                if (folder.StartsWith(windows, StringComparison.Ordinal) || folder.Length < 8) continue;
                                if (folder.EndsWith(@"\program files\", StringComparison.Ordinal)
                                    || folder.EndsWith(@"\program files (x86)\", StringComparison.Ordinal)) continue;
                                if (!inputFolders.Contains(folder)) inputFolders.Add(folder);
                            }
                        }
                    }
                }
                catch { }
            }
        }

        // ------------------------------------------------------------ the desktop the user depends on

        /// <summary>A screen reader is running: the user navigates through the shell, so leave it and the visuals alone.</summary>
        public static bool ScreenReaderOn()
        {
            bool on;
            return SystemParametersInfo(SPI_GETSCREENREADER, 0, out on, 0) && on;
        }

        /// <summary>High contrast is on: wallpaper and visual-effect changes are off limits.</summary>
        public static bool HighContrastOn()
        {
            var hc = new HIGHCONTRAST { cbSize = (uint)Marshal.SizeOf(typeof(HIGHCONTRAST)) };
            return SystemParametersInfo(SPI_GETHIGHCONTRAST, hc.cbSize, ref hc, 0) && (hc.dwFlags & HCF_HIGHCONTRASTON) != 0;
        }

        /// <summary>This is a Remote Desktop session: leave the shell, visuals and power plan alone.</summary>
        public static bool RemoteSession() { return GetSystemMetrics(SM_REMOTESESSION) != 0; }

        // ------------------------------------------------------------ the journal the elevated app trusts

        /// <summary>
        /// Gives Light Feather's data folder an administrators-only owner and access list, so a program
        /// running without admin rights cannot plant a journal that the elevated app would act on.
        /// Users keep read access. Runs once per start when elevated; cheap when already done.
        /// </summary>
        public static void ProtectStore(Action<string> log)
        {
            if (!Program.Elevated) return;
            try
            {
                Directory.CreateDirectory(Store.Dir);
                var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

                var current = Directory.GetAccessControl(Store.Dir);
                bool wasOpen = !current.AreAccessRulesProtected || !admins.Equals(current.GetOwner(typeof(SecurityIdentifier)))
                    || OthersMayChange(current);
                if (wasOpen)
                {
                    var security = new DirectorySecurity();
                    security.SetOwner(admins);
                    security.SetAccessRuleProtection(true, false);
                    var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                    security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                    security.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                    security.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
                    Directory.SetAccessControl(Store.Dir, security);
                }

                // A file keeps the owner and access rules it had before the folder was protected, and a file replaced in
                // place keeps the old file's rules: reset every file, even when the folder was protected already.
                // Taking a record over makes it trusted, so that is done only when an admin wrote it and no one else may
                // change it. One a program without admin rights could have planted or edited while the folder was open is
                // set aside. In a folder protected already only an admin can have added it (Light Feather may be saving
                // it this moment): it is left as it is, and reading it checks it again.
                var self = UnsplitAdmin();
                foreach (var file in Directory.GetFiles(Store.Dir))
                {
                    if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) { Own(file); continue; }
                    bool? written = OnlyAdminsMayChange(file, self);
                    if (written == true) Own(file);
                    else if (written == false && wasOpen) Store.SetAsideUntrusted(file);
                }
            }
            catch (Exception ex) { log("Could not protect Light Feather's data folder: " + Format.Error(ex)); }
        }

        /// <summary>
        /// This account, when every process it runs has admin rights (UAC off, or the built-in Administrator): the files
        /// it writes may name it as their owner instead of Administrators. Null with a split UAC token, where the same
        /// account also runs programs without admin rights.
        /// </summary>
        static SecurityIdentifier UnsplitAdmin()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    int type, length;
                    if (GetTokenInformation(identity.Token, TokenElevationType, out type, 4, out length) && type == TokenElevationTypeDefault)
                        return identity.User;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// True when the folder lets anyone but Administrators and SYSTEM add, change or delete files, or passes such
        /// a right on to the files in it, which Trusted would then refuse. For a file: anyone else may change it.
        /// </summary>
        static bool OthersMayChange(FileSystemSecurity security)
        {
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow
                    && (rule.FileSystemRights & (ChangeRights | FileSystemRights.DeleteSubdirectoriesAndFiles)) != 0
                    && !AdminOrSystem(rule.IdentityReference as SecurityIdentifier))
                    return true;
            return false;
        }

        /// <summary>
        /// True when a file in the data folder was written by an elevated process (owner Administrators
        /// or SYSTEM) and only Administrators and SYSTEM may change it. The elevated app acts only on such
        /// files; anything else could be planted, or edited in place by a program without admin rights.
        /// </summary>
        public static bool Trusted(string file)
        {
            if (!Program.Elevated) return true;   // without admin rights nothing dangerous can be done with it
            return OnlyAdminsMayChange(file, null) == true;
        }

        /// <summary>
        /// True when the file's owner is Administrators or SYSTEM and only they may change it; <paramref name="also"/>,
        /// when given, counts as one of them. Null when the file's rules cannot be read.
        /// </summary>
        static bool? OnlyAdminsMayChange(string file, SecurityIdentifier also)
        {
            try
            {
                var security = File.GetAccessControl(file, AccessControlSections.Owner | AccessControlSections.Access);
                var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                if (!AdminOrSystem(owner) && (also == null || !also.Equals(owner))) return false;
                foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                {
                    if (rule.AccessControlType != AccessControlType.Allow || (rule.FileSystemRights & ChangeRights) == 0) continue;
                    if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;   // applies to nothing on a file
                    var sid = rule.IdentityReference as SecurityIdentifier;
                    if (!AdminOrSystem(sid) && (also == null || !also.Equals(sid))) return false;
                }
                return true;
            }
            catch { return null; }
        }

        /// <summary>Write, delete, change the access rules or the owner; also as the generic write and all rights.</summary>
        const FileSystemRights ChangeRights = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes
            | FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete | FileSystemRights.ChangePermissions
            | FileSystemRights.TakeOwnership | (FileSystemRights)0x50000000;

        static bool AdminOrSystem(SecurityIdentifier sid)
        {
            return sid != null && (sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || sid.IsWellKnown(WellKnownSidType.LocalSystemSid));
        }

        /// <summary>
        /// Makes Administrators the owner of a file the elevated app wrote, and leaves it only the access rules it
        /// inherits from the data folder. Where Windows makes the creator the owner, Trusted would otherwise refuse
        /// Light Feather's own journal; and File.Replace keeps the replaced file's rules, so rules a file had of its
        /// own would outlive every save.
        /// </summary>
        public static void Own(string file)
        {
            if (!Program.Elevated) return;
            try
            {
                var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                var security = File.GetAccessControl(file, AccessControlSections.Owner);
                if (!admins.Equals(security.GetOwner(typeof(SecurityIdentifier))))
                {
                    security.SetOwner(admins);
                    File.SetAccessControl(file, security);
                }

                // After the owner, so rules inherited for "creator owner" name Administrators: a file made while that
                // named another user gets its inherited rules worked out again.
                var access = File.GetAccessControl(file, AccessControlSections.Access);
                if (!access.AreAccessRulesProtected && access.GetAccessRules(true, false, typeof(SecurityIdentifier)).Count == 0
                    && !OthersMayChange(access)) return;
                var inherited = new FileSecurity();   // no rules of its own
                inherited.SetAccessRuleProtection(false, false);
                File.SetAccessControl(file, inherited);
            }
            catch { }
        }

        // ------------------------------------------------------------ declarations

        const int ProcessProtectionLevelInfo = 7;
        const uint PROTECTION_LEVEL_NONE = 0xFFFFFFFE;
        const uint TOKEN_QUERY = 0x0008;
        const int TokenElevation = 20;
        const int TokenElevationType = 18, TokenElevationTypeDefault = 1;
        const uint SPI_GETSCREENREADER = 0x0046, SPI_GETHIGHCONTRAST = 0x0042, HCF_HIGHCONTRASTON = 0x1;
        const int SM_REMOTESESSION = 0x1000;

        [StructLayout(LayoutKind.Sequential)]
        struct HIGHCONTRAST { public uint cbSize; public uint dwFlags; public IntPtr lpszDefaultScheme; }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool IsProcessCritical(IntPtr process, out bool critical);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessInformation(IntPtr process, int infoClass, ref uint info, uint size);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returnLength);

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint param, out bool value, uint winIni);

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint param, ref HIGHCONTRAST value, uint winIni);

        [DllImport("user32.dll")]
        static extern int GetSystemMetrics(int index);
    }
}
