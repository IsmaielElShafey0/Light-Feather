using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;

namespace LightFeather
{
    /// <summary>
    /// Works out what a running game needs left alone (notes/smart-boost/research/detect.md 7): its own processes
    /// and folder, the launch chain and platform, anti-cheat, Windows' related processes, apps in use, overlay
    /// owners, voice and recording apps, companions, the VPN and a local server the game is connected to. Windows
    /// itself, services and peripheral software stay with the existing ProcessScanner and Defaults rules. It opens no
    /// process and changes nothing but the game's list of anti-cheat.
    /// </summary>
    internal static class GameNeeds
    {
        /// <summary>
        /// What the running game needs left alone. procs: ProcessScanner.Scan() (Path, ParentPid, Created,
        /// Session filled where readable). inUse may be null (not scanned). library may be null.
        /// Cost: about 1 to 3 ms for 300 processes, plus <see cref="GameKnowledge.AntiCheatsFor"/> (a few file checks;
        /// its driver list is reused for 30 s), a few library lookups, one version-resource read per unknown app
        /// it names, and one read of the TCP connection tables. Opens no process and changes nothing, except that
        /// anti-cheat found here is added to game.AntiCheats (and game.GuessedProtection set when it is only a guess).
        /// Never throws.
        /// </summary>
        public static Needs Build(GameSession game, IList<Proc> procs, InUseReport inUse, GameLibrary library)
        {
            return Build(game, procs, inUse, library, null);
        }

        /// <summary>
        /// As above. closeList: the user's own Close list (Profile.Close). The overlay, recording and companion
        /// apps it names are not kept for the game; anti-cheat always is.
        /// </summary>
        public static Needs Build(GameSession game, IList<Proc> procs, InUseReport inUse, GameLibrary library, ICollection<string> closeList)
        {
            var needs = new Needs();
            if (game == null || procs == null) return needs;
            try { new Builder(game, procs, inUse, library, closeList, needs).Run(); }
            catch (Exception) { }   // every source is guarded; a bug here must not stop the boost, so keep what was found
            return needs;
        }

        sealed class Builder
        {
            readonly GameSession game;
            readonly InUseReport inUse;
            readonly GameLibrary library;
            readonly Needs needs;
            readonly Dictionary<uint, Proc> byPid = new Dictionary<uint, Proc>();
            readonly Dictionary<uint, List<Proc>> children = new Dictionary<uint, List<Proc>>();
            readonly Dictionary<uint, string> lowerPaths = new Dictionary<uint, string>();
            /// <summary>App → its summary line, so each app gets one line and all its processes the same reason.</summary>
            readonly Dictionary<string, string> lines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            readonly HashSet<GameKnowledge.Platform> platforms = new HashSet<GameKnowledge.Platform>();
            /// <summary>Exe names the user chose to close, or null.</summary>
            readonly HashSet<string> closing;
            /// <summary>The game's own processes, found by <see cref="Game"/>.</summary>
            readonly HashSet<uint> gamePids = new HashSet<uint>();
            readonly uint session;
            LibraryEntry entry;
            bool entryRead;

            public Builder(GameSession game, IList<Proc> procs, InUseReport inUse, GameLibrary library, ICollection<string> closeList, Needs needs)
            {
                this.game = game;
                this.inUse = inUse;
                this.library = library;
                this.needs = needs;
                if (closeList != null)
                {
                    try { closing = new HashSet<string>(closeList, StringComparer.OrdinalIgnoreCase); }
                    catch (InvalidOperationException) { closing = null; }   // the settings changed while being read: keep those apps this time
                }
                foreach (var p in procs)
                    if (p != null) byPid[p.Pid] = p;
                foreach (var p in byPid.Values)
                {
                    if (p.Path != null) lowerPaths[p.Pid] = p.Path.ToLowerInvariant();
                    var parent = ParentOf(p);
                    if (parent == null) continue;
                    List<Proc> list;
                    if (!children.TryGetValue(parent.Pid, out list)) children[parent.Pid] = list = new List<Proc>();
                    list.Add(p);
                }
                Proc main;
                session = byPid.TryGetValue(game.Pid, out main) ? main.Session : ProcessScanner.MySession;
            }

            public void Run()
            {
                Game();
                Platforms();
                AntiCheat();
                WindowsDependencies();
                AppsInUse();
                RunningApps();
                Companions();
                Vpn();
                Servers();
            }

            // ------------------------------------------------------------ sources

            /// <summary>The game's processes, their children and its folder, and the launch chain above it.</summary>
            void Game()
            {
                if (game.Pid != 0) KeepPid(game.Pid, game.Created, "the game", true);
                if (game.Members != null)
                    foreach (uint pid in game.Members) KeepPid(pid, 0, "the game", true);

                // Never the exe's own folder instead of Root: the detector leaves Root empty when that is too broad (a
                // user's profile folder). A Java runtime as Root (Minecraft's) serves other Java programs too, so only the
                // game's own processes, kept above, are the game there.
                string folder = RuntimeRoot() ? null : SafeFolder(game.Root);
                if (folder != null)
                {
                    AddFolder(folder);
                    foreach (var p in byPid.Values)
                        if (p.Path != null && p.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) KeepTree(p, "the game", true);
                }
                gamePids.UnionWith(needs.Pids.Keys);

                if (game.Ancestors == null) return;
                foreach (uint pid in game.Ancestors)
                {
                    Proc p;
                    // Exited, or its PID now belongs to a process that started after the game: keeping it would let that pass.
                    if (!byPid.TryGetValue(pid, out p) || (p.Created != 0 && game.Created != 0 && p.Created > game.Created)) continue;
                    // A launcher's helpers are kept with its platform below; any other starter keeps its own helpers here.
                    if (GameKnowledge.LauncherPlatform(p.Name, p.Path) != null) { Keep(p, "starts the game"); continue; }
                    KeepTree(p, "starts the game", false);
                    if (p.Path != null && !UnderWindows(p.Path) && (folder == null || !p.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)))
                        Summarize(Display(p), "starts the game");
                }
            }

            /// <summary>Root is the home of the Java runtime the game runs in (Minecraft's), not a folder of the game's own.</summary>
            bool RuntimeRoot()
            {
                return GameKnowledge.SharedRuntime(game.ExePath) && !string.IsNullOrEmpty(game.Root)
                    && string.Equals(game.Root.TrimEnd('\\'), Parent(Parent(game.ExePath)), StringComparison.OrdinalIgnoreCase);
            }

            /// <summary>The game's platform, from the session, the library and the launchers in its launch chain (detect.md 7.2).</summary>
            void Platforms()
            {
                var names = new List<string>();
                AddName(names, game.Platform);
                var found = Entry();
                if (found != null) AddName(names, found.Platform);
                if (game.Ancestors != null)
                    foreach (uint pid in game.Ancestors)
                    {
                        Proc p;
                        if (byPid.TryGetValue(pid, out p)) AddName(names, GameKnowledge.LauncherPlatform(p.Name, p.Path));
                    }
                if (names.Count == 0 && SteamRunsThisGame()) names.Add("Steam");

                foreach (var name in names)
                {
                    var platform = GameKnowledge.FindPlatform(name);
                    if (platform != null) KeepPlatform(platform, "the game's platform");
                    else Summarize(name, "the game's platform");
                }
            }

            /// <param name="userMayClose">Kept only for its overlay: the user's Close list wins.</param>
            void KeepPlatform(GameKnowledge.Platform platform, string why, bool userMayClose = false)
            {
                if (!platforms.Add(platform)) return;
                string reason = Summarize(platform.Display, why);
                AddNames(platform.Launchers, userMayClose);
                AddNames(platform.Processes, userMayClose);
                if (platform.Services != null) needs.Services.UnionWith(platform.Services);
                foreach (var p in byPid.Values)
                {
                    if (userMayClose && UserCloses(p.Name, p.Path)) continue;
                    string path = LowerPath(p);
                    if (GameKnowledge.ByName(platform.Processes, p.Name) || GameKnowledge.ByName(platform.Launchers, p.Name))
                    {
                        KeepTree(p, reason, false, userMayClose);
                    }
                    else if (GameKnowledge.ByPath(platform.Processes, path) || GameKnowledge.ByPath(platform.Launchers, path))
                    {
                        KeepTree(p, reason, false, userMayClose);
                        // A generic name (Agent.exe, Launcher.exe): keep its folder instead. Not for a platform kept only
                        // for its overlay: the folder would also keep what the user closes (EADesktop.exe).
                        if (!userMayClose) AddFolder(SafeFolder(Parent(p.Path)));
                    }
                }
            }

            /// <summary>Anti-cheat protecting the game, and every anti-cheat process that runs (detect.md 7.3).</summary>
            void AntiCheat()
            {
                var names = new List<string>();
                if (game.AntiCheats != null)
                    foreach (var name in game.AntiCheats) AddName(names, name);
                int before = names.Count;
                // The detector's finds, a marker or driver in the game's folders and the library tie a product to this game.
                bool tied = before > 0 && !game.GuessedProtection;
                foreach (var name in GameKnowledge.AntiCheatsFor(game.Root, game.ExePath, false)) { AddName(names, name); tied = true; }
                var found = Entry();
                if (found != null && found.AntiCheats != null)
                    foreach (var name in found.AntiCheats) { AddName(names, name); tied = true; }
                // Products that protect whatever game runs while their driver does are only a guess for this game, which
                // the game list does not keep for an exe name a launch setting cannot be tied to (GameBook.Played).
                foreach (var name in GameKnowledge.AntiCheatsFor(game.Root, game.ExePath, true)) AddName(names, name);
                game.GuessedProtection = !tied && names.Count > 0;
                // Detection only ever adds: what this later check or the library finds also keeps the game from being
                // opened. A new list, because another thread may be reading the old one.
                if (names.Count > before) game.AntiCheats = new List<string>(names);

                var ours = new HashSet<GameKnowledge.AntiCheat>();
                foreach (var name in names)
                {
                    var known = GameKnowledge.FindAntiCheat(name);
                    Summarize(known != null ? known.Name : name, "protects the game");
                    if (known == null || !ours.Add(known)) continue;
                    AddNames(known.Processes);
                    if (known.Services != null) needs.Services.UnionWith(known.Services);
                }

                foreach (var p in byPid.Values)
                {
                    bool byName;
                    var ac = GameKnowledge.AntiCheatOf(p.Name, LowerPath(p), out byName);
                    if (ac == null) continue;
                    string app = ac == GameKnowledge.UnknownAntiCheat ? Display(p) : ac.Name;
                    KeepTree(p, Summarize(app, ours.Contains(ac) ? "protects the game" : "anti-cheat"), false);
                    if (byName) needs.Names.Add(p.Name);
                    else AddFolder(SafeFolder(Parent(p.Path)));
                }
            }

            /// <summary>The processes Windows' own game list relates to this game (GameConfigStore ProcessDependencies).</summary>
            void WindowsDependencies()
            {
                WindowsGameEntry windows = null;
                if (library != null && !string.IsNullOrEmpty(game.ExePath))
                {
                    try { windows = library.FindWindowsGame(game.ExePath); }
                    catch (Exception) { }   // the library is best-effort; a failure only loses this hint
                }
                if (windows == null || windows.Dependencies == null) return;
                foreach (var dependency in windows.Dependencies)
                {
                    if (string.IsNullOrWhiteSpace(dependency)) continue;
                    string name = dependency.Trim();
                    needs.Names.Add(name);
                    foreach (var p in byPid.Values)   // Windows' own (dwm.exe, audiodg.exe) are protected already
                        if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Path != null && !UnderWindows(p.Path))
                            KeepTree(p, Summarize(Display(p), "Windows lists it for this game"), false);
                }
            }

            /// <summary>
            /// Apps playing or capturing audio, using the microphone or camera, or carrying the VPN (detect.md 8), each
            /// widened to its whole app: a browser's audio service brings the browser and its helpers.
            /// </summary>
            void AppsInUse()
            {
                if (inUse == null || inUse.Pids == null) return;
                foreach (var pair in inUse.Pids)
                {
                    string what = string.IsNullOrEmpty(pair.Value) ? "in use" : pair.Value;
                    Proc p;
                    // The report lasts the whole boost: the process may have exited, or its PID may belong to a later one.
                    if (!byPid.TryGetValue(pair.Key, out p) || !inUse.Same(p)) continue;
                    if (needs.Pids.ContainsKey(p.Pid)) continue;   // already kept: the game, its platform or anti-cheat

                    var root = AppRoot(p);
                    var app = GameKnowledge.AppOf(root.Name, LowerPath(root)) ?? GameKnowledge.AppOf(p.Name, LowerPath(p));
                    bool talking = Mentions(what, "microphone") || Mentions(what, "capturing");
                    bool voice = app != null && app.Kind == GameKnowledge.AppKind.Voice && talking;
                    bool vpn = Mentions(what, "vpn");
                    string name = app != null ? app.Name : vpn ? FolderName(root) ?? Display(root) : Display(root);
                    KeepTree(root, Summarize(name, voice ? "voice chat in use" : vpn ? "VPN connected" : what), false);
                    if (voice) AddNames(app.Processes);
                }
            }

            /// <summary>Overlay owners, voice apps that may start a call mid-game, recorders and companions that run (detect.md 7.4, 8.3).</summary>
            void RunningApps()
            {
                foreach (var p in byPid.Values)
                {
                    // An app the user chose to close is closed even here: their list wins over these apps.
                    if (p.Session != session || UserCloses(p.Name, p.Path)) continue;
                    string path = LowerPath(p);
                    var app = GameKnowledge.AppOf(p.Name, path);
                    if (app != null && app.Always)
                    {
                        KeepTree(p, Summarize(app.Name, app.Why), false, true);
                        AddNames(app.Processes, true);
                        continue;
                    }
                    // EA app, Ubisoft Connect, GOG Galaxy: their overlay may sit in the game, and their games need them running.
                    var platform = GameKnowledge.PlatformOf(p.Name, path);
                    if (platform != null && platform.Overlay) KeepPlatform(platform, "its overlay may be in the game", true);
                }
            }

            /// <summary>Store apps the library marks as companions (Lossless Scaling, SteamVR) that run.</summary>
            void Companions()
            {
                if (library == null) return;
                var seen = new Dictionary<string, LibraryEntry>();   // by folder: one lookup per app
                foreach (var p in byPid.Values)
                {
                    string path = LowerPath(p);
                    if (p.Session != session || path == null || needs.Pids.ContainsKey(p.Pid) || !GameKnowledge.InLibrary(path)
                        || UserCloses(p.Name, p.Path)) continue;
                    string folder = path.Substring(0, path.LastIndexOf('\\') + 1);
                    LibraryEntry found;
                    if (!seen.TryGetValue(folder, out found))
                    {
                        try { found = library.Find(p.Path); }
                        catch (Exception) { found = null; }   // the library is best-effort
                        seen[folder] = found;
                    }
                    if (found != null && found.Companion)
                        KeepTree(p, Summarize(string.IsNullOrEmpty(found.Name) ? Display(p) : found.Name, "companion app"), false, true);
                }
            }

            /// <summary>VPN clients while a tunnel is up: closing one mid-match drops the connection (detect.md 7.5).</summary>
            void Vpn()
            {
                if (inUse == null || !inUse.VpnUp) return;
                foreach (var p in byPid.Values)
                {
                    string path = LowerPath(p);
                    if (path == null || UnderWindows(p.Path) || !GameKnowledge.IsVpnClient(path)) continue;
                    if (p.Session != session && p.Session != 0) continue;
                    KeepTree(p, Summarize(FolderName(p) ?? Display(p), "VPN connected"), false);
                }
            }

            /// <summary>
            /// A server on this PC that the game is connected to over TCP, such as a Minecraft server the user hosts
            /// and plays on: held back, it would make the game lag. Over loopback or the PC's own address alike.
            /// </summary>
            void Servers()
            {
                foreach (uint pid in LocalSockets.ServersOf(gamePids))
                {
                    Proc p;
                    if (!byPid.TryGetValue(pid, out p) || needs.Pids.ContainsKey(pid) || p.Session != session || UnderWindows(p.Path)) continue;
                    KeepTree(p, Summarize(Display(p), "server the game is connected to"), false);
                }
            }

            // ------------------------------------------------------------ the process tree

            /// <summary>The process that started p, or null when it is gone, is the kernel, or its PID was reused by a later process.</summary>
            Proc ParentOf(Proc p)
            {
                Proc parent;
                if (p.ParentPid == 0 || p.ParentPid == 4 || p.ParentPid == p.Pid || !byPid.TryGetValue(p.ParentPid, out parent)) return null;
                return parent.Created != 0 && p.Created != 0 && parent.Created > p.Created ? null : parent;
            }

            /// <summary>
            /// Keeps the process with this PID from the scan. One missing from the scan has exited, and one whose start
            /// time differs from created (when both are known) reuses the PID: keeping either would only let a later
            /// process pass as needed.
            /// </summary>
            void KeepPid(uint pid, long created, string reason, bool wholeTree)
            {
                Proc p;
                if (byPid.TryGetValue(pid, out p) && (created == 0 || p.Created == 0 || p.Created == created)) KeepTree(p, reason, wholeTree);
            }

            /// <summary>
            /// Keeps p and what it started: for the game, everything; otherwise only processes from p's own install
            /// folder (its helpers) and its web views (WebView2, installed elsewhere), so a launcher does not take
            /// along every other game or app it started.
            /// </summary>
            /// <param name="userMayClose">Kept only for comfort (overlay, recording, companion): skips helpers the user chose to close.</param>
            void KeepTree(Proc p, string reason, bool wholeTree, bool userMayClose = false)
            {
                Keep(p, reason, userMayClose);
                if (UnderWindows(p.Path)) return;   // never adopt everything Explorer or a service started
                string home = wholeTree ? null : InstallRoot(LowerPath(p));
                if (!wholeTree && home == null) return;
                var visited = new HashSet<uint> { p.Pid };
                var queue = new Queue<Proc>();
                queue.Enqueue(p);
                while (queue.Count > 0)
                {
                    List<Proc> list;
                    if (!children.TryGetValue(queue.Dequeue().Pid, out list)) continue;
                    foreach (var child in list)
                    {
                        if (!visited.Add(child.Pid)
                            || (home != null && InstallRoot(LowerPath(child)) != home && !GameKnowledge.IsWebView(child.Name))) continue;
                        if (userMayClose && UserCloses(child.Name, child.Path)) continue;
                        Keep(child, reason, userMayClose);
                        queue.Enqueue(child);
                    }
                }
            }

            /// <summary>
            /// The top of p's app: up through parents in the same session and install folder (a browser's audio service
            /// → the browser). A web view (WebView2) belongs to the app that hosts it, so its climb goes on to that app.
            /// </summary>
            Proc AppRoot(Proc p)
            {
                string home = InstallRoot(LowerPath(p));
                if (home == null || UnderWindows(p.Path)) return p;
                var current = p;
                for (int depth = 0; depth < 16; depth++)
                {
                    var parent = ParentOf(current);
                    if (parent == null || parent.Session != p.Session || UnderWindows(parent.Path) || InstallRoot(LowerPath(parent)) != home) break;
                    current = parent;
                }
                if (GameKnowledge.IsWebView(current.Name))
                {
                    var host = ParentOf(current);
                    if (host != null && host.Session == p.Session && host.Path != null && !UnderWindows(host.Path) && !GameKnowledge.IsWebView(host.Name))
                        return host;
                }
                return current;
            }

            /// <summary>Records p as needed, with its start time so a later process reusing the PID is not.</summary>
            /// <param name="optional">Kept only for comfort (<see cref="Needs.Optional"/>), unless another source needs it too.</param>
            void Keep(Proc p, string reason, bool optional = false)
            {
                if (needs.Pids.ContainsKey(p.Pid))
                {
                    if (!optional) needs.Optional.Remove(p.Pid);
                    return;
                }
                needs.Pids[p.Pid] = reason;
                if (p.Created != 0) needs.Created[p.Pid] = p.Created;
                if (optional) needs.Optional.Add(p.Pid);
            }

            /// <summary>
            /// The folder an app was installed into, lower-case with a trailing backslash: the folder right below the
            /// deepest of Program Files, AppData\Local, a game library and the like. Null without a path.
            /// </summary>
            static string InstallRoot(string lowerPath)
            {
                if (lowerPath == null) return null;
                int slash = lowerPath.LastIndexOf('\\');
                if (slash < 0) return null;
                string dir = lowerPath.Substring(0, slash + 1);
                int start = dir.IndexOf('\\') + 1;
                foreach (var container in GameKnowledge.AppContainers)
                {
                    int at = dir.LastIndexOf(container, StringComparison.Ordinal);
                    if (at >= 0 && at + container.Length > start) start = at + container.Length;
                }
                int end = dir.IndexOf('\\', start);
                return end < 0 ? dir : dir.Substring(0, end + 1);
            }

            // ------------------------------------------------------------ helpers

            /// <summary>Adds "app (why)" to the summary once per app; returns that app's line, which its processes also get as their reason.</summary>
            string Summarize(string app, string why)
            {
                string line;
                if (lines.TryGetValue(app, out line)) return line;
                line = app + " (" + why + ")";
                lines[app] = line;
                needs.Summary.Add(line);
                return line;
            }

            /// <summary>A name the user knows: the known app or platform, else the exe's file description, else the exe name.</summary>
            string Display(Proc p)
            {
                string path = LowerPath(p);
                var app = GameKnowledge.AppOf(p.Name, path);
                if (app != null) return app.Name;
                var platform = GameKnowledge.PlatformOf(p.Name, path);
                if (platform != null) return platform.Display;
                return Description(p.Path) ?? Path.GetFileNameWithoutExtension(p.Name);
            }

            /// <summary>The exe's file description (reads its version resource, well under 1 ms), or null.</summary>
            static string Description(string path)
            {
                if (path == null) return null;
                try
                {
                    string text = FileVersionInfo.GetVersionInfo(path).FileDescription;
                    text = text == null ? null : text.Trim();
                    return string.IsNullOrEmpty(text) || text.Length > 60 ? null : text;
                }
                catch (IOException) { return null; }   // FileNotFoundException: the exe is gone
                catch (ArgumentException) { return null; }
                catch (SecurityException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            }

            /// <summary>The name of p's install folder as written on disk ("Windscribe", "OpenVPN Connect"), or null.</summary>
            string FolderName(Proc p)
            {
                string root = InstallRoot(LowerPath(p));
                if (root == null || root.Length > p.Path.Length) return null;
                string name = Path.GetFileName(p.Path.Substring(0, root.Length).TrimEnd('\\'));
                return string.IsNullOrEmpty(name) ? null : name;
            }

            /// <summary>The library's entry for the game's exe, looked up once, or null.</summary>
            LibraryEntry Entry()
            {
                if (entryRead) return entry;
                entryRead = true;
                if (library != null && !string.IsNullOrEmpty(game.ExePath))
                {
                    try { entry = library.Find(game.ExePath); }
                    catch (Exception) { entry = null; }   // the library is best-effort
                }
                return entry;
            }

            /// <summary>Steam reports a running app installed where the game lives.</summary>
            bool SteamRunsThisGame()
            {
                if (library == null || string.IsNullOrEmpty(game.ExePath)) return false;
                try
                {
                    int id = library.SteamRunningAppId();
                    var app = id > 0 ? library.SteamApp(id) : null;
                    return app != null && !string.IsNullOrEmpty(app.Root)
                        && game.ExePath.StartsWith(app.Root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception) { return false; }   // the library is best-effort
            }

            string LowerPath(Proc p)
            {
                string path;
                return lowerPaths.TryGetValue(p.Pid, out path) ? path : null;
            }

            /// <summary>Exe names from a table entry list, so new instances stay kept; patterns and folders are skipped.</summary>
            /// <param name="userMayClose">Kept only for comfort: names the user chose to close are skipped too.</param>
            void AddNames(string[] entries, bool userMayClose = false)
            {
                if (entries == null) return;
                foreach (var e in entries)
                    if (e.IndexOf('\\') < 0 && e.IndexOf('*') < 0 && !(userMayClose && UserCloses(e, null))) needs.Names.Add(e);
            }

            /// <summary>The user's Close list names this exe. It wins over overlay, recording and companion apps, never over anti-cheat.</summary>
            bool UserCloses(string exeName, string path)
            {
                return closing != null && exeName != null && closing.Contains(exeName) && !GameKnowledge.IsAntiCheat(exeName, path);
            }

            void AddFolder(string folder)
            {
                if (folder == null) return;
                foreach (var f in needs.Folders)
                    if (string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)) return;
                needs.Folders.Add(folder);
            }

            static void AddName(List<string> names, string name)
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                foreach (var n in names)
                    if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return;
                names.Add(name.Trim());
            }

            static bool Mentions(string text, string word)
            {
                return text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
            }

            static bool UnderWindows(string path)
            {
                return path != null && path.StartsWith(ProcessScanner.WinDir, StringComparison.OrdinalIgnoreCase);
            }

            /// <summary>
            /// The folder with a trailing backslash, or null when keeping all of it would be too broad (a drive, Windows,
            /// a library, OneDrive or a folder right inside it).
            /// </summary>
            static string SafeFolder(string folder)
            {
                if (string.IsNullOrWhiteSpace(folder)) return null;
                folder = folder.Trim().TrimEnd('\\');
                if (folder.Length <= 3 || UnderWindows(folder + "\\")) return null;
                string name;
                try { name = Path.GetFileName(folder); }
                catch (ArgumentException) { return null; }
                if (GameKnowledge.OneDrive(name) || GameKnowledge.OneDrive(Path.GetFileName(Parent(folder)))) return null;
                return GameKnowledge.NotGameFolders.Contains(name) ? null : folder + "\\";
            }

            static string Parent(string path)
            {
                try { return string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(path); }
                catch (ArgumentException) { return null; }
                catch (PathTooLongException) { return null; }
            }
        }
    }

    /// <summary>
    /// This PC's own TCP connections and UDP ports, from the IP helper tables (IPv4 and IPv6). Read-only: opens no
    /// process. About a millisecond per table.
    /// </summary>
    internal static class LocalSockets
    {
        const int AF_INET = 2, AF_INET6 = 23;
        const int TCP_TABLE_OWNER_PID_LISTENER = 3, TCP_TABLE_OWNER_PID_CONNECTIONS = 4, UDP_TABLE_OWNER_PID = 1;
        const uint MIB_TCP_STATE_ESTAB = 5, ERROR_INSUFFICIENT_BUFFER = 122;

        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedTcpTable([Out] byte[] table, ref int size, bool order, int family, int tableClass, int reserved);

        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedUdpTable([Out] byte[] table, ref int size, bool order, int family, int tableClass, int reserved);

        struct TcpRow
        {
            public string Local, Remote;
            public uint LocalPort, RemotePort, Pid;
        }

        /// <summary>
        /// The processes on this PC that the clients are connected to as servers: for each established connection of
        /// a client, the owner of the other end, when that owner also listens on the port. The clients themselves are
        /// left out. Empty when the tables cannot be read. Never throws.
        /// </summary>
        public static HashSet<uint> ServersOf(ICollection<uint> clients)
        {
            var servers = new HashSet<uint>();
            if (clients == null || clients.Count == 0) return servers;
            try
            {
                var connections = new List<TcpRow>();
                ReadTcp(AF_INET, TCP_TABLE_OWNER_PID_CONNECTIONS, connections);
                ReadTcp(AF_INET6, TCP_TABLE_OWNER_PID_CONNECTIONS, connections);
                var listeners = new List<TcpRow>();
                ReadTcp(AF_INET, TCP_TABLE_OWNER_PID_LISTENER, listeners);
                ReadTcp(AF_INET6, TCP_TABLE_OWNER_PID_LISTENER, listeners);

                var listening = new HashSet<string>();
                foreach (var row in listeners) listening.Add(row.Pid + ":" + row.LocalPort);
                var owners = new Dictionary<string, uint>();
                foreach (var row in connections) owners[row.Local] = row.Pid;
                foreach (var row in connections)
                {
                    uint owner;
                    // A listener on the port tells a server from a client the game itself serves (a browser on a login page).
                    if (clients.Contains(row.Pid) && owners.TryGetValue(row.Remote, out owner) && owner != 0 && !clients.Contains(owner)
                        && listening.Contains(owner + ":" + row.RemotePort))
                        servers.Add(owner);
                }
            }
            catch (Exception) { }   // best effort: without the tables no server is kept
            return servers;
        }

        /// <summary>
        /// Processes that take TCP connections from other PCs, as game servers do. Ones that listen only on this PC's
        /// loopback address are left out: development tools do that, game servers do not by default. Empty when the
        /// tables cannot be read. Never throws.
        /// </summary>
        public static HashSet<uint> TcpListeners()
        {
            var owners = new HashSet<uint>();
            try
            {
                var rows = new List<TcpRow>();
                ReadTcp(AF_INET, TCP_TABLE_OWNER_PID_LISTENER, rows);
                ReadTcp(AF_INET6, TCP_TABLE_OWNER_PID_LISTENER, rows);
                foreach (var row in rows)
                    if (!row.Local.StartsWith("7F-", StringComparison.Ordinal)
                        && !row.Local.StartsWith("00-00-00-00-00-00-00-00-00-00-00-00-00-00-00-01/", StringComparison.Ordinal))
                        owners.Add(row.Pid);
            }
            catch (Exception) { }
            owners.Remove(0);
            return owners;
        }

        /// <summary>Processes with a UDP port open, as game servers have. Empty when the tables cannot be read. Never throws.</summary>
        public static HashSet<uint> UdpOwners()
        {
            var owners = new HashSet<uint>();
            try
            {
                ReadUdp(AF_INET, 12, 8, owners);    // MIB_UDPROW_OWNER_PID: address, port, owner
                ReadUdp(AF_INET6, 28, 24, owners);  // MIB_UDP6ROW_OWNER_PID: address[16], scope, port, owner
            }
            catch (Exception) { }
            owners.Remove(0);
            return owners;
        }

        static void ReadTcp(int family, int tableClass, List<TcpRow> rows)
        {
            bool v6 = family == AF_INET6;
            int size = v6 ? 56 : 24;
            byte[] table = Read(true, family, tableClass);
            if (table == null) return;
            int count = Count(table, size);
            for (int i = 0; i < count; i++)
            {
                int at = 4 + i * size;
                // MIB_TCPROW_OWNER_PID: state, local address, local port, remote address, remote port, owner.
                // MIB_TCP6ROW_OWNER_PID: local address[16], scope, local port, remote address[16], scope, remote port, state, owner.
                if (tableClass == TCP_TABLE_OWNER_PID_CONNECTIONS && BitConverter.ToUInt32(table, at + (v6 ? 48 : 0)) != MIB_TCP_STATE_ESTAB) continue;
                var row = new TcpRow
                {
                    LocalPort = Port(table, at + (v6 ? 20 : 8)),
                    RemotePort = Port(table, at + (v6 ? 44 : 16)),
                    Pid = BitConverter.ToUInt32(table, at + (v6 ? 52 : 20)),
                };
                row.Local = Address(table, at + (v6 ? 0 : 4), v6) + "/" + row.LocalPort;
                row.Remote = Address(table, at + (v6 ? 24 : 12), v6) + "/" + row.RemotePort;
                rows.Add(row);
            }
        }

        static void ReadUdp(int family, int size, int ownerAt, HashSet<uint> owners)
        {
            byte[] table = Read(false, family, UDP_TABLE_OWNER_PID);
            if (table == null) return;
            int count = Count(table, size);
            for (int i = 0; i < count; i++) owners.Add(BitConverter.ToUInt32(table, 4 + i * size + ownerAt));
        }

        /// <summary>The rows a table says it holds, no more than its buffer has room for.</summary>
        static int Count(byte[] table, int rowSize)
        {
            if (table.Length < 4) return 0;
            return (int)Math.Min(BitConverter.ToUInt32(table, 0), (uint)((table.Length - 4) / rowSize));
        }

        /// <summary>A port as the table stores it (network byte order in the low 16 bits): fine for comparing.</summary>
        static uint Port(byte[] table, int at) { return BitConverter.ToUInt32(table, at) & 0xFFFF; }

        /// <summary>An address as a key. An IPv4 address in IPv6 form (::ffff:a.b.c.d) gives the same key as in IPv4.</summary>
        static string Address(byte[] table, int at, bool v6)
        {
            if (!v6) return BitConverter.ToString(table, at, 4);
            bool mapped = table[at + 10] == 0xFF && table[at + 11] == 0xFF;
            for (int i = 0; i < 10 && mapped; i++) mapped = table[at + i] == 0;
            return mapped ? BitConverter.ToString(table, at + 12, 4) : BitConverter.ToString(table, at, 16);
        }

        /// <summary>One whole table, or null. Tries again when the table grew between the size query and the read.</summary>
        static byte[] Read(bool tcp, int family, int tableClass)
        {
            byte[] table = null;
            int size = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint result = tcp ? GetExtendedTcpTable(table, ref size, false, family, tableClass, 0)
                                  : GetExtendedUdpTable(table, ref size, false, family, tableClass, 0);
                if (result == 0) return table;
                if (result != ERROR_INSUFFICIENT_BUFFER || size <= 0 || size > 64 << 20) return null;
                table = new byte[size + 4096];   // room for connections opened meanwhile
                size = table.Length;
            }
            return null;
        }
    }
}
