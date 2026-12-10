using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Text;

namespace LightFeather
{
    /// <summary>
    /// Network priority for online games. While the game is boosted, a Windows QoS policy marks every packet the game
    /// sends as real-time traffic: DSCP 46, Expedited Forwarding, the mark voice calls use. Apps held back during the boost
    /// get their uploads capped (SyncCaps), so a backup, a sync or a seeding torrent on this PC cannot fill the
    /// connection the game uses, whatever the router does. What the mark buys depends on the network, and it never costs
    /// anything:
    /// <list type="bullet">
    /// <item>A router with QoS or "gaming priority" on sends the game's packets ahead of the rest of the home's uploads
    /// (a cloud backup, a video call, a console downloading), which is where ping spikes come from.</item>
    /// <item>On Wi-Fi, adapters and access points that read the mark send it in their faster WMM queues.</item>
    /// <item>The internet beyond usually ignores it.</item>
    /// </list>
    /// What the game downloads comes from its server, and only the router decides the order of that: its QoS or device
    /// priority is what puts the game first for the whole home. Light Feather tells the user so; it does not change the
    /// router and never touches other devices. The PC's own background downloads stop during a boost already (Windows
    /// Update, Delivery Optimization and BITS are among the services stopped).
    /// The policy lives in Windows' active store, which Windows empties at every restart, and it is journaled before it
    /// is made, so it never outlives the boost for long. Needs administrator rights, as the boost does.
    /// (notes/smart-boost/research/network.md)
    /// </summary>
    internal static class NetPriority
    {
        const string Namespace = @"\\.\root\StandardCimv2";
        const string Class = "MSFT_NetQosPolicySettingData";
        public const string Prefix = "Light Feather - ";
        const string CapPrefix = Prefix + "cap - ";
        /// <summary>Expedited Forwarding.</summary>
        public const int Dscp = 46;
        /// <summary>
        /// What the apps held back may upload together: a trickle that keeps chat and sync alive but cannot fill a home's
        /// uplink, even a 3 Mbit/s one (the dev machine's: an upload above it lost a real online game 8 to 18% of its
        /// packets). Split evenly between the capped apps, <see cref="CapFloorBitsPerSecond"/> at least each.
        /// </summary>
        public const ulong CapBudgetBitsPerSecond = 1000000;
        public const ulong CapFloorBitsPerSecond = 250000;

        /// <summary>Each capped app's share of the budget when <paramref name="apps"/> are capped.</summary>
        public static ulong CapRate(int apps)
        {
            return apps <= 1 ? CapBudgetBitsPerSecond : Math.Max(CapFloorBitsPerSecond, CapBudgetBitsPerSecond / (ulong)apps);
        }

        /// <summary>A rate for people: "1 Mbit/s", "330 kbit/s".</summary>
        public static string Rate(ulong bitsPerSecond)
        {
            return bitsPerSecond >= 1000000 ? (bitsPerSecond / 1e6).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " Mbit/s"
                : (bitsPerSecond / 1000) + " kbit/s";
        }
        public const int MaxCaps = 24;

        /// <summary>Hosts that run for many apps at once, kept ones too: a cap on one would reach them all.</summary>
        static readonly HashSet<string> SharedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "msedgewebview2.exe", "CefSharp.BrowserSubprocess.exe", "QtWebEngineProcess.exe", "java.exe", "javaw.exe",
            "python.exe", "pythonw.exe", "node.exe", "dotnet.exe", "conhost.exe", "cmd.exe", "powershell.exe", "pwsh.exe",
            "rundll32.exe", "dllhost.exe", "WindowsTerminal.exe", "OpenConsole.exe",
        };

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
        static bool routerTipShown;

        /// <summary>Windows' QoS policies take a store name with each call; the active store is not kept on disk.</summary>
        static ManagementNamedValueCollection ActiveStore()
        {
            var context = new ManagementNamedValueCollection();
            context.Add("PolicyStore", "ActiveStore");
            return context;
        }

        static ManagementScope Scope()
        {
            var scope = new ManagementScope(Namespace, new ConnectionOptions { Context = ActiveStore(), Timeout = Timeout });
            scope.Connect();
            return scope;
        }

        /// <summary>The policy name for a game: Light Feather's prefix and the exe name, in plain characters only.</summary>
        public static string PolicyName(string exePath)
        {
            var name = new StringBuilder(Prefix);
            foreach (char c in Path.GetFileName(exePath ?? "game"))
                name.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' ? c : '_');
            return name.ToString();
        }

        /// <summary>
        /// Marks the game's traffic. The policy's name is journaled first, so an Exit after a crash removes it. Already
        /// marked for this game: nothing changes.
        /// </summary>
        public static void Mark(Snapshot snap, GameSession game, Action<string> log)
        {
            if (game == null || string.IsNullOrEmpty(game.ExePath)) return;
            string name = PolicyName(game.ExePath);
            if (string.Equals(snap.QosPolicy, name, StringComparison.OrdinalIgnoreCase) && snap.QosPath == game.ExePath && Exists(name)) return;
            if (snap.QosPolicy != null && !string.Equals(snap.QosPolicy, name, StringComparison.OrdinalIgnoreCase)) Unmark(snap, log);
            if (!Program.Elevated)
            {
                log("Network priority needs administrator rights; " + game.Title + "'s traffic is not marked.");
                return;
            }

            snap.QosPolicy = name;
            snap.QosPath = game.ExePath;
            snap.Save();
            try
            {
                Delete(name);   // one left from a boost whose journal was lost
                Create(name, game.ExePath, Dscp, 0);
                log(game.Title + "'s network traffic is marked as real-time (DSCP " + Dscp + "): routers with QoS and Wi-Fi send it first.");
                if (!routerTipShown)
                {
                    routerTipShown = true;
                    string tip = RouterTip();
                    if (tip != null) log("Tip: " + tip);
                }
            }
            catch (Exception ex)
            {
                snap.QosPolicy = null;
                snap.QosPath = null;
                log("Network priority not set for " + game.Title + ": " + Format.Error(ex));
            }
        }

        /// <summary>Removes the boost's policy, if it made one.</summary>
        public static void Unmark(Snapshot snap, Action<string> log)
        {
            if (snap.QosPolicy == null) return;
            try
            {
                if (Delete(snap.QosPolicy) > 0) log("Network priority for the game ended.");
                snap.QosPolicy = null;
                snap.QosPath = null;
            }
            catch (Exception ex) { log("Could not remove the network priority: " + Format.Error(ex)); }
        }

        /// <summary>The policy name of an app's upload cap: its exe name and a hash of its path, as two apps may share a name.</summary>
        public static string CapName(string exePath)
        {
            uint hash = 2166136261;
            foreach (char c in exePath.ToLowerInvariant()) hash = (hash ^ c) * 16777619;
            var name = new StringBuilder(CapPrefix);
            foreach (char c in Path.GetFileName(exePath))
                name.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' ? c : '_');
            return name.Append(' ').Append(hash.ToString("x8")).ToString();
        }

        /// <summary>An app whose uploads may be capped: not part of Windows and not a host many apps share.</summary>
        public static bool CanCap(string exePath)
        {
            if (string.IsNullOrEmpty(exePath) || !Path.IsPathRooted(exePath)) return false;
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
            return !exePath.StartsWith(windows, StringComparison.OrdinalIgnoreCase) && !SharedHosts.Contains(Path.GetFileName(exePath));
        }

        /// <summary>
        /// Caps the uploads of the apps in the list, 1 Mbit/s between them (<see cref="CapRate"/>), and lifts the caps of
        /// apps no longer in it. The list is the exes held back with no process of theirs running free
        /// (GamingMode.SyncUploadCaps). Each name is journaled before its policy is made. When the number of capped apps
        /// changes, the caps that stay are made again at the new share.
        /// </summary>
        public static void SyncCaps(Snapshot snap, ICollection<string> exePaths, Action<string> log)
        {
            if (!Program.Elevated) return;   // the game's mark says why
            var wanted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in exePaths)
                if (CanCap(path) && wanted.Count < MaxCaps) wanted[CapName(path)] = path;

            int lifted = 0, added = 0, before = snap.QosCaps.Count;
            ulong rate = CapRate(wanted.Count);
            foreach (var name in snap.QosCaps.Where(n => !wanted.ContainsKey(n)).ToList())
            {
                try
                {
                    Delete(name);
                    snap.QosCaps.Remove(name);
                    lifted++;
                }
                catch (Exception ex) { log("Could not lift an upload cap: " + Format.Error(ex)); }
            }
            // Every cap is made at the share of the apps capped when it was made: a new count means a new share.
            if (before > 0 && CapRate(before) != rate)
            {
                foreach (var name in snap.QosCaps.ToList())
                {
                    string path;
                    if (!wanted.TryGetValue(name, out path)) continue;
                    try
                    {
                        Delete(name);
                        Create(name, path, -1, rate);
                    }
                    catch (Exception ex)
                    {
                        snap.QosCaps.Remove(name);
                        log("Could not change the upload cap of " + Path.GetFileName(path) + ": " + Format.Error(ex));
                    }
                }
                snap.Save();
            }
            var fresh = wanted.Where(w => !snap.QosCaps.Contains(w.Key, StringComparer.OrdinalIgnoreCase)).ToList();
            if (fresh.Count > 0)
            {
                snap.QosCaps.AddRange(fresh.Select(w => w.Key));
                snap.Save();
                foreach (var w in fresh)
                {
                    try
                    {
                        Delete(w.Key);
                        Create(w.Key, w.Value, -1, rate);
                        added++;
                    }
                    catch (Exception ex)
                    {
                        snap.QosCaps.Remove(w.Key);
                        log("Could not cap the uploads of " + Path.GetFileName(w.Value) + ": " + Format.Error(ex));
                    }
                }
            }
            snap.Save();
            if (added > 0)
                log("Uploads of " + added + " held-back app" + (added == 1 ? "" : "s") + " are capped"
                    + (snap.QosCaps.Count <= 1 ? " at " + Rate(rate) : ", " + Rate(rate) + " each for the " + snap.QosCaps.Count + " capped")
                    + ", so " + (added == 1 ? "it cannot" : "they cannot") + " fill the connection the game uses.");
            if (lifted > 0) log("Lifted the upload cap of " + lifted + " app" + (lifted == 1 ? "" : "s") + " no longer held back.");
        }

        /// <summary>Ends everything the boost made: the game's mark, the upload caps, and any policy a lost journal left.</summary>
        public static void EndAll(Snapshot snap, Action<string> log)
        {
            Unmark(snap, log);
            int lifted = 0;
            foreach (var name in snap.QosCaps.ToList())
            {
                try
                {
                    Delete(name);
                    snap.QosCaps.Remove(name);
                    lifted++;
                }
                catch (Exception ex) { log("Could not lift an upload cap: " + Format.Error(ex)); }
            }
            if (lifted > 0) log("Upload caps of " + lifted + " app" + (lifted == 1 ? "" : "s") + " ended.");
            RemoveStray(log);
        }

        /// <summary>
        /// Removes every Light Feather policy: one whose journal was lost stays only until Windows restarts, and this
        /// ends it sooner. Logs only when it removed one.
        /// </summary>
        public static void RemoveStray(Action<string> log)
        {
            if (!Program.Elevated) return;
            try
            {
                int removed = 0;
                foreach (var policy in All())
                    using (policy)
                    {
                        policy.Delete(new DeleteOptions(ActiveStore(), Timeout));
                        removed++;
                    }
                if (removed > 0) log("Removed " + removed + " network priority setting" + (removed == 1 ? "" : "s") + " left from an earlier boost.");
            }
            catch (Exception ex) { log("Could not check for network priority settings left from an earlier boost: " + Format.Error(ex)); }
        }

        static List<ManagementObject> All()
        {
            var context = ActiveStore();
            var query = new ObjectQuery("SELECT * FROM " + Class);
            using (var searcher = new ManagementObjectSearcher(Scope(), query, new EnumerationOptions { Context = context, Timeout = Timeout }))
            {
                var mine = new List<ManagementObject>();
                foreach (ManagementObject policy in searcher.Get())
                {
                    // Windows keeps policy names in lower case.
                    string name = policy["Name"] as string ?? "";
                    if (name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) mine.Add(policy);
                    else policy.Dispose();
                }
                return mine;
            }
        }

        /// <summary>A policy for one exe: a DSCP mark (-1: none) and an upload cap in bits per second (0: none).</summary>
        static void Create(string name, string exePath, int dscp, ulong throttle)
        {
            var context = ActiveStore();
            var scope = Scope();
            using (var policyClass = new ManagementClass(scope, new ManagementPath(Class), new ObjectGetOptions(context, Timeout, false)))
            using (var policy = policyClass.CreateInstance())
            {
                policy["Name"] = name;
                policy["AppPathNameMatchCondition"] = exePath;
                // No 802.1p tag: some home routers and switches drop tagged frames.
                if (dscp >= 0) policy["DSCPAction"] = (sbyte)dscp;
                if (throttle > 0) policy["ThrottleRateAction"] = throttle;
                policy["NetworkProfile"] = 7u;   // domain, private and public networks; any protocol
                policy.Put(new PutOptions(context, Timeout, false, PutType.CreateOnly));
            }
        }

        static bool Exists(string name)
        {
            try { return Find(name).Count > 0; }
            catch { return false; }
        }

        static List<ManagementObject> Find(string name)
        {
            var found = new List<ManagementObject>();
            foreach (var policy in All())
            {
                if (string.Equals(policy["Name"] as string, name, StringComparison.OrdinalIgnoreCase)) found.Add(policy);
                else policy.Dispose();
            }
            return found;
        }

        static int Delete(string name)
        {
            int removed = 0;
            foreach (var policy in Find(name))
                using (policy)
                {
                    policy.Delete(new DeleteOptions(ActiveStore(), Timeout));
                    removed++;
                }
            return removed;
        }

        /// <summary>Light Feather's policies in the active store, one line each, for the dry run and tests.</summary>
        public static List<string> List()
        {
            var lines = new List<string>();
            foreach (var policy in All())
                using (policy)
                    lines.Add(policy["Name"] + ": " + policy["AppPathNameMatchCondition"] + ", DSCP " + policy["DSCPAction"]
                        + ", cap " + policy["ThrottleRateAction"] + " bit/s, profiles " + policy["NetworkProfile"]);
            return lines;
        }

        /// <summary>One line for the dry run: the connection the game would use.</summary>
        public static string Describe()
        {
            var up = Connections();
            if (up.Count == 0) return "no network connection";
            return string.Join("; ", up.Select(n => n.Name + " (" + Kind(n) + ", " + Speed(n.Speed) + ")"))
                + ": the game's traffic would be marked DSCP " + Dscp + " while it is boosted";
        }

        /// <summary>
        /// What the user can do for the whole home, which only the router can: its QoS or device priority, with the
        /// address of its settings and this PC's MAC and IP, which its device list shows, and where the setting is on the
        /// router's make when its login page tells (<see cref="RouterMaker"/>). Null without a connection.
        /// </summary>
        /// <param name="identify">Read the router's login page now if it was not read yet (up to 2 seconds per file); otherwise
        /// it is read in the background for the next time.</param>
        public static string RouterTip(bool identify = false)
        {
            foreach (var n in Connections())
            {
                var ip = n.GetIPProperties();
                var gateway = ip.GatewayAddresses.Select(g => g.Address)
                    .FirstOrDefault(a => a != null && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Equals(System.Net.IPAddress.Any));
                var own = ip.UnicastAddresses.Select(u => u.Address)
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                if (gateway == null || own == null) continue;
                var mac = n.GetPhysicalAddress().GetAddressBytes();
                string macText = mac.Length == 0 ? "" : ", MAC " + string.Join("-", mac.Select(b => b.ToString("X2")));
                string pc = Kind(n) + macText + ", IP " + own;
                string maker = Maker(gateway.ToString(), identify);
                return "For the whole home, the router decides what goes first, downloads and the other devices included. "
                    + RouterSteps(maker, "http://" + gateway, pc);
            }
            return null;
        }

        /// <summary>The router's steps, for its make when known.</summary>
        static string RouterSteps(string maker, string address, string pc)
        {
            switch (maker)
            {
                case "Huawei fiber":
                    return "Yours is a Huawei fiber router (ONT), as internet providers supply. Sign in at " + address + " with the "
                        + "password on its label and look for QoS, Bandwidth or Speed limit: give this PC (" + pc + ") the top priority, "
                        + "or limit the other devices. Many provider units hide these pages from the user account: then your provider "
                        + "can turn them on, or a router with Smart Queue Management (SQM, \"cake\") behind it keeps your ping low while "
                        + "others download.";
                case "TP-Link":
                    return "On TP-Link routers: sign in at " + address + ", open QoS (Advanced > QoS, or HomeCare > QoS) and set this PC ("
                        + pc + ") to high priority, or turn on Gaming priority.";
                case "ASUS":
                    return "On ASUS routers: sign in at " + address + ", open Adaptive QoS (or Game Boost) and put this PC (" + pc
                        + ") first, or choose the Gaming preset.";
                case "Netgear":
                    return "On Netgear routers: sign in at " + address + ", open QoS (Setup > QoS, or Dynamic QoS) and give this PC ("
                        + pc + ") the highest priority.";
                case "FRITZ!Box":
                    return "On a FRITZ!Box: sign in at " + address + ", open Internet > Filters > Prioritization and add this PC (" + pc
                        + ") under Real-time applications.";
                default:
                    return (maker == null ? "" : "Yours is a " + maker + " router. ") + "In its settings (" + address
                        + "), turn on QoS or gaming priority and put this PC first: " + pc + ".";
            }
        }

        static string maker;
        static int identifying;

        /// <summary>The router's make, from its login page; null while unknown. Read once per run.</summary>
        static string Maker(string gateway, bool now)
        {
            if (maker != null) return maker.Length == 0 ? null : maker;
            if (now) { maker = RouterMaker(gateway) ?? ""; return maker.Length == 0 ? null : maker; }
            if (System.Threading.Interlocked.Exchange(ref identifying, 1) == 0)
                System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { maker = RouterMaker(gateway) ?? ""; } catch { maker = ""; } });
            return null;
        }

        /// <summary>
        /// The router's make, read from its login page on the home network: the page, and up to three of its own script or
        /// language files, searched for a maker's name (Huawei's pages name it only in their footer file). Nothing is sent
        /// but plain GET requests for public login-page files; no password, no setting. Null when it does not tell.
        /// </summary>
        public static string RouterMaker(string gateway)
        {
            string page = Get("http://" + gateway + "/");
            if (page == null) return null;
            string found = MakerIn(page);
            if (found == null)
            {
                var files = System.Text.RegularExpressions.Regex.Matches(page, "src=[\"']([^\"'?#]+\\.(?:js|res))[\"']", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                    .Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value)
                    .Where(f => !f.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !f.StartsWith("//", StringComparison.Ordinal))
                    .Distinct().Take(3);
                foreach (var f in files)
                {
                    string path = "/" + f.TrimStart('.', '/').Replace("../", "");
                    string text = Get("http://" + gateway + path);
                    if (text != null && (found = MakerIn(text)) != null) break;
                }
            }
            if (found == "Huawei" && (page.IndexOf("ONT", StringComparison.Ordinal) >= 0 || page.IndexOf("GPON", StringComparison.OrdinalIgnoreCase) >= 0
                || page.IndexOf("EchoLife", StringComparison.OrdinalIgnoreCase) >= 0)) found = "Huawei fiber";
            return found;
        }

        static string MakerIn(string text)
        {
            var makers = new[]
            {
                Tuple.Create("Huawei", "Huawei"), Tuple.Create("TP-Link", "TP-Link"), Tuple.Create("TPLINK", "TP-Link"), Tuple.Create("ASUSTeK", "ASUS"),
                Tuple.Create("ASUS Router", "ASUS"), Tuple.Create("NETGEAR", "Netgear"), Tuple.Create("FRITZ!Box", "FRITZ!Box"), Tuple.Create("ZTE", "ZTE"),
                Tuple.Create("D-Link", "D-Link"), Tuple.Create("Nokia", "Nokia"), Tuple.Create("Sagemcom", "Sagemcom"), Tuple.Create("Technicolor", "Technicolor"),
                Tuple.Create("FiberHome", "FiberHome"), Tuple.Create("MikroTik", "MikroTik"), Tuple.Create("Ubiquiti", "Ubiquiti"), Tuple.Create("Linksys", "Linksys"),
                Tuple.Create("Tenda", "Tenda"), Tuple.Create("Mercusys", "Mercusys"), Tuple.Create("Xiaomi", "Xiaomi"),
            };
            foreach (var m in makers)
                if (text.IndexOf(m.Item1, m.Item1 == "ZTE" ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase) >= 0) return m.Item2;
            return null;
        }

        /// <summary>A small GET on the home network: 2 seconds at most, 256 KB at most, null on any failure.</summary>
        static string Get(string url)
        {
            try
            {
                var request = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                request.Timeout = 2000;
                request.ReadWriteTimeout = 2000;
                request.AllowAutoRedirect = true;
                request.MaximumAutomaticRedirections = 2;
                request.Proxy = null;   // the router is on the home network, never behind a proxy
                request.UserAgent = "Light Feather";
                using (var response = request.GetResponse())
                using (var stream = response.GetResponseStream())
                {
                    var buffer = new byte[256 * 1024];
                    int total = 0, n;
                    while (total < buffer.Length && (n = stream.Read(buffer, total, buffer.Length - total)) > 0) total += n;
                    return Encoding.UTF8.GetString(buffer, 0, total);
                }
            }
            catch (System.Net.WebException) { return null; }
            catch (IOException) { return null; }
            catch (UriFormatException) { return null; }
        }

        /// <summary>
        /// A tip when a gigabit Ethernet adapter linked at 100 Mbps or less: the cable or the router's port holds back the
        /// connection, often a cable with only two of its four pairs working. Null otherwise.
        /// </summary>
        public static string SlowLinkTip()
        {
            foreach (var n in Connections())
            {
                if (n.NetworkInterfaceType != NetworkInterfaceType.Ethernet || n.Speed <= 0 || n.Speed > 100000000) continue;
                string d = n.Description ?? "";
                bool gigabit = d.IndexOf("Gigabit", StringComparison.OrdinalIgnoreCase) >= 0 || d.IndexOf("GbE", StringComparison.OrdinalIgnoreCase) >= 0
                    || d.IndexOf("2.5G", StringComparison.OrdinalIgnoreCase) >= 0 || d.IndexOf("Killer E", StringComparison.OrdinalIgnoreCase) >= 0
                    || d.IndexOf("I225", StringComparison.OrdinalIgnoreCase) >= 0 || d.IndexOf("I226", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!gigabit) continue;
                return "The wired connection runs at " + Speed(n.Speed) + " although " + d + " can do 1 Gbps: the cable or the router's "
                    + "port is holding it back, which caps an internet plan faster than that. A Cat5e or Cat6 cable, or another port "
                    + "on the router, usually fixes it.";
            }
            return null;
        }

        /// <summary>Connected adapters that carry internet traffic: no loopback, tunnels or the virtual ones of Hyper-V and VPNs.</summary>
        static List<NetworkInterface> Connections()
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                    && (n.NetworkInterfaceType == NetworkInterfaceType.Ethernet || n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                        || n.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet)
                    && !Virtual(n)
                    && n.GetIPProperties().GatewayAddresses.Any(g => g.Address != null && !g.Address.Equals(System.Net.IPAddress.Any)))
                .ToList();
        }

        static bool Virtual(NetworkInterface n)
        {
            string d = (n.Description ?? "") + " " + (n.Name ?? "");
            foreach (var word in new[] { "Hyper-V", "Virtual", "VMware", "VirtualBox", "TAP-Windows", "WireGuard", "OpenVPN", "Tailscale", "ZeroTier", "vEthernet" })
                if (d.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static string Kind(NetworkInterface n) { return n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "wired"; }

        static string Speed(long bits)
        {
            if (bits >= 1000000000) return (bits / 1000000000.0).ToString("0.#") + " Gbps";
            return (bits / 1000000) + " Mbps";
        }
    }
}
