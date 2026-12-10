using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>One installed game or app that a store knows about.</summary>
    internal sealed class LibraryEntry
    {
        /// <summary>"Steam", "Epic", "GOG", "EA", "Ubisoft", "Battle.net", "Riot", "Rockstar" or "Xbox".</summary>
        public string Platform;
        /// <summary>The store's own ID (Steam app ID, Epic AppName, GOG game ID...), or null.</summary>
        public string Id;
        /// <summary>Display name, or null.</summary>
        public string Name;
        /// <summary>Install folder: full path, no trailing backslash.</summary>
        public string Root;
        /// <summary>Main exe when the store records it (Epic LaunchExecutable, Xbox MicrosoftGame.config): full path, or null.</summary>
        public string Exe;
        /// <summary>A store app that is not a game (Wallpaper Engine, redistributables, tools).</summary>
        public bool NotAGame;
        /// <summary>Not a game, but kept while a game runs if it was running (Lossless Scaling, SteamVR).</summary>
        public bool Companion;
        /// <summary>Anti-cheat the store records for this install, e.g. "Vanguard" from Riot's product settings.</summary>
        public List<string> AntiCheats = new List<string>();
    }

    /// <summary>What Windows itself recorded about a game it recognised (GameConfigStore\Children).</summary>
    internal sealed class WindowsGameEntry
    {
        /// <summary>MatchedExeFullPath: the exe Windows saw running and matched.</summary>
        public string ExePath;
        public string TitleId;
        /// <summary>FILETIME of the last launch, 0 when unknown.</summary>
        public long LastAccessed;
        /// <summary>Windows' "related processes" for the game (ProcessDependencies), lower-case exe names.</summary>
        public List<string> Dependencies = new List<string>();
    }

    /// <summary>A game that is running, and the processes that belong to it.</summary>
    internal sealed class GameSession
    {
        /// <summary>What the user sees: the store's name, else the exe's file description, else the exe name.</summary>
        public string Title;
        public string ExePath;
        /// <summary>Install folder (no trailing backslash): the store's root, else the folder that holds the game.</summary>
        public string Root;
        /// <summary>"Steam", "Epic", ... or null.</summary>
        public string Platform;
        public string AppId;
        /// <summary>The main game process.</summary>
        public uint Pid;
        public long Created;
        public int Score;
        /// <summary>Why it is a game, in words: "Steam library", "started by Steam", "in Windows' game list".</summary>
        public List<string> Reasons = new List<string>();
        /// <summary>Anti-cheat products protecting the game, e.g. "Easy Anti-Cheat".</summary>
        public List<string> AntiCheats = new List<string>();
        /// <summary>
        /// AntiCheats holds only products that protect whatever game runs while their driver does: nothing ties them
        /// to this game, so it may not be protected at all.
        /// </summary>
        public bool GuessedProtection;
        /// <summary>Live processes that belong to the game: its own tree and everything running from its install folder.</summary>
        public HashSet<uint> Members = new HashSet<uint>();
        /// <summary>The launch chain above the game (bootstrappers, launchers): live PIDs.</summary>
        public HashSet<uint> Ancestors = new HashSet<uint>();
        public DateTime StartedUtc;

        public bool Protected { get { return AntiCheats.Count > 0; } }
    }

    /// <summary>What a running game needs left alone.</summary>
    internal sealed class Needs
    {
        /// <summary>PID → why it is needed, for the Activity tab: "Steam (the game's launcher)".</summary>
        public Dictionary<uint, string> Pids = new Dictionary<uint, string>();
        /// <summary>PID → start time (FILETIME) of the needed process, where known, so a later process reusing the PID is not needed.</summary>
        public Dictionary<uint, long> Created = new Dictionary<uint, long>();
        /// <summary>
        /// PIDs kept only for comfort (overlay, recording and companion apps). An app on the user's Close list that one
        /// of them starts is not needed: the Close list wins over these apps.
        /// </summary>
        public HashSet<uint> Optional = new HashSet<uint>();
        /// <summary>Exe names needed whenever they run (platform helpers, anti-cheat, overlay owners), so new ones are kept too.</summary>
        public HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Services that must keep running (platform and anti-cheat services).</summary>
        public HashSet<string> Services = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Folders whose processes are needed (the game's install folder): full paths ending in a backslash.</summary>
        public List<string> Folders = new List<string>();
        /// <summary>Short lines for the UI, one per app: "Discord (voice chat in use)".</summary>
        public List<string> Summary = new List<string>();

        /// <summary>
        /// The PID is needed and, when both start times are known, created is the start time recorded for it:
        /// Windows reuses the PIDs of processes that exited.
        /// </summary>
        public bool Has(uint pid, long created)
        {
            if (!Pids.ContainsKey(pid)) return false;
            long known;
            return created == 0 || !Created.TryGetValue(pid, out known) || known == created;
        }

        public bool Has(Proc p)
        {
            if (Has(p.Pid, p.Created) || Names.Contains(p.Name)) return true;
            if (p.Path == null) return false;
            foreach (var folder in Folders)
                if (p.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    /// <summary>Processes the user is actively using: playing or capturing audio, microphone, camera, VPN.</summary>
    internal sealed class InUseReport
    {
        /// <summary>PID → what it is doing: "playing audio", "capturing audio", "using the microphone", "using the camera", "VPN".</summary>
        public Dictionary<uint, string> Pids = new Dictionary<uint, string>();
        /// <summary>PID → start time (FILETIME) of the process the scan saw, where known.</summary>
        public Dictionary<uint, long> Created = new Dictionary<uint, long>();
        public bool VpnUp;
        public List<string> VpnAdapters = new List<string>();

        /// <summary>
        /// False when p started at another time than the process the scan saw with its PID: the report is kept
        /// for a whole boost, and Windows reuses the PIDs of processes that exited.
        /// </summary>
        public bool Same(Proc p)
        {
            long created;
            return p.Created == 0 || !Created.TryGetValue(p.Pid, out created) || created == p.Created;
        }
    }

    /// <summary>
    /// The signed-in user's registry hive and account: their SID, whose account a process token belongs to,
    /// and whether their desktop shell runs as administrator. Light Feather runs elevated, and when another
    /// account's password elevated it, HKCU is that other account's hive.
    /// </summary>
    internal static class UserHive
    {
        const uint TOKEN_QUERY = 0x0008;
        const int TokenUser = 1, TokenElevation = 20;

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returnLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returnLength);

        static string sid;
        static int shellElevated = -1;

        /// <summary>The SID of the user who owns the desktop shell, or null.</summary>
        public static string Sid()
        {
            if (sid == null) ReadShell();
            return sid;
        }

        /// <summary>
        /// The desktop shell runs as administrator, so every program the user starts does too: UAC is off, or this is
        /// the built-in Administrator. False while the shell cannot be read.
        /// </summary>
        public static bool ShellElevated()
        {
            if (shellElevated < 0) ReadShell();
            return shellElevated == 1;
        }

        static void ReadShell()
        {
            uint pid;
            IntPtr shell = Native.GetShellWindow();
            if (shell == IntPtr.Zero || Native.GetWindowThreadProcessId(shell, out pid) == 0) return;
            IntPtr process = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero) return;
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!Native.OpenProcessToken(process, TOKEN_QUERY, out token)) return;
                string user = UserOf(token);
                if (user == null) return;
                int elevated, length;
                if (shellElevated < 0 && GetTokenInformation(token, TokenElevation, out elevated, 4, out length))
                    shellElevated = elevated != 0 ? 1 : 0;
                sid = user;
            }
            finally
            {
                if (token != IntPtr.Zero) Native.CloseHandle(token);
                Native.CloseHandle(process);
            }
        }

        /// <summary>The SID of the account a process token belongs to, or null.</summary>
        public static string UserOf(IntPtr token)
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                int length;
                GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out length);
                if (length <= 0 || length > 4096) return null;
                buffer = Marshal.AllocHGlobal(length);
                if (!GetTokenInformation(token, TokenUser, buffer, length, out length)) return null;
                return new SecurityIdentifier(Marshal.ReadIntPtr(buffer)).Value;   // TOKEN_USER.User.Sid
            }
            catch { return null; }
            finally { if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
        }

        /// <summary>The signed-in user's hive for writing (HKEY_USERS\SID), falling back to HKCU. Dispose it after use.</summary>
        public static RegistryKey OpenWritable()
        {
            string s = Sid();
            if (s != null)
            {
                try
                {
                    var key = Registry.Users.OpenSubKey(s, true);
                    if (key != null) return key;
                }
                catch { }
            }
            return Registry.CurrentUser.OpenSubKey("", true) ?? Registry.CurrentUser;
        }

        /// <summary>Opens the signed-in user's hive (HKEY_USERS\SID), falling back to HKCU. Dispose it after use.</summary>
        public static RegistryKey Open()
        {
            string s = Sid();
            if (s != null)
            {
                try
                {
                    var key = Registry.Users.OpenSubKey(s);
                    if (key != null) return key;
                }
                catch { }
            }
            return Registry.CurrentUser.OpenSubKey("", false) ?? Registry.CurrentUser;
        }
    }
}
