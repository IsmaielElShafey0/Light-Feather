using System;
using System.Collections.Generic;
using System.IO;
using System.ServiceProcess;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>
    /// Services that run a virtual machine. Stopping one ends its VM and whatever runs in it: WSLService ends every
    /// WSL 2 distro and container and Docker Desktop's engine, CoworkVMService ends Claude's Cowork VM, and Multipass
    /// suspends its instances. So while a VM runs, or seems about to, its services stay on, ticked or not. Process names
    /// are enough, which keeps the guard's check every few seconds cheap. When unsure, a service is kept: a kept service
    /// costs a little memory, a stopped one can lose work.
    /// </summary>
    internal static class VmHosts
    {
        [Flags]
        enum Sig
        {
            None = 0,
            WslClient = 1 << 0,
            WslService = 1 << 1,
            Docker = 1 << 2,
            DockerEngine = 1 << 3,
            CoworkService = 1 << 4,
            Worker = 1 << 5,
            VmConnect = 1 << 6,
            Sandbox = 1 << 7,
            Wsa = 1 << 8,
            VmwareVm = 1 << 9,
            VmwareApp = 1 << 10,
            VirtualBoxVm = 1 << 11,
            VirtualBoxApp = 1 << 12,
            PlayGames = 1 << 13,
            Emulator = 1 << 14,
            WslContainers = 1 << 15,
            Multipass = 1 << 16,
        }

        /// <summary>Processes that show a VM, or the app that runs one, is in use.</summary>
        static readonly Dictionary<string, Sig> Signals = new Dictionary<string, Sig>(StringComparer.OrdinalIgnoreCase)
        {
            // A distro's session, its background processes, its localhost relay, a Linux window starting.
            { "wsl.exe", Sig.WslClient }, { "wslhost.exe", Sig.WslClient }, { "wslrelay.exe", Sig.WslClient }, { "wslg.exe", Sig.WslClient },
            // WSL containers: the command-line tool, and the session host wslservice.exe starts for each user.
            { "wslc.exe", Sig.WslContainers }, { "wslcsession.exe", Sig.WslContainers },
            // Starts with Windows, so only a fresh start of it tells something.
            { "wslservice.exe", Sig.WslService },
            { "Docker Desktop.exe", Sig.Docker }, { "com.docker.backend.exe", Sig.Docker }, { "dockerd.exe", Sig.DockerEngine },
            // Also starts with Windows; while its VM runs it must run, or Windows ends the VM.
            { "cowork-svc.exe", Sig.CoworkService },
            // Multipass' service, also on all the time: it only says who may own an unnamed VM.
            { "multipassd.exe", Sig.Multipass },
            // One worker per running Hyper-V VM: WSL's, Cowork's, Windows Sandbox's and Hyper-V Manager's alike.
            { "vmwp.exe", Sig.Worker },
            { "vmconnect.exe", Sig.VmConnect },
            { "WindowsSandbox.exe", Sig.Sandbox }, { "WindowsSandboxClient.exe", Sig.Sandbox }, { "wsb.exe", Sig.Sandbox },
            { "WindowsSandboxRemoteSession.exe", Sig.Sandbox }, { "WindowsSandboxServer.exe", Sig.Sandbox },   // unverified
            { "WsaClient.exe", Sig.Wsa },
            { "vmware-vmx.exe", Sig.VmwareVm }, { "vmware.exe", Sig.VmwareApp }, { "vmplayer.exe", Sig.VmwareApp },
            { "VirtualBoxVM.exe", Sig.VirtualBoxVm }, { "VBoxHeadless.exe", Sig.VirtualBoxVm },
            { "VirtualBox.exe", Sig.VirtualBoxApp }, { "VBoxSVC.exe", Sig.VirtualBoxApp },
            // Google Play Games' Android VM.
            { "crosvm.exe", Sig.PlayGames },
            // BlueStacks; then LDPlayer, MEmu, Nox and MuMu (unverified).
            { "HD-Player.exe", Sig.Emulator }, { "dnplayer.exe", Sig.Emulator }, { "Ld9BoxHeadless.exe", Sig.Emulator },
            { "LdVBoxHeadless.exe", Sig.Emulator }, { "MEmuHeadless.exe", Sig.Emulator }, { "NoxVMHandle.exe", Sig.Emulator },
            { "MuMuVMMHeadless.exe", Sig.Emulator },
        };

        /// <summary>One kind of VM's services: by name (a trailing * is a prefix) or by a lower-case part of their program's path.</summary>
        sealed class Host
        {
            /// <summary>For the log: "A WSL distro or container".</summary>
            public readonly string Subject;
            public readonly string[] Names, Paths;

            public Host(string subject, string[] names, string[] paths)
            {
                Subject = subject;
                Names = names ?? new string[0];
                Paths = paths ?? new string[0];
            }

            public bool Owns(string service)
            {
                foreach (var name in Names)
                {
                    if (name.EndsWith("*", StringComparison.Ordinal)
                        ? service.StartsWith(name.Substring(0, name.Length - 1), StringComparison.OrdinalIgnoreCase)
                        : string.Equals(service, name, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                if (Paths.Length == 0) return false;
                string image = Image(service);
                foreach (var part in Paths)
                    if (image.IndexOf(part, StringComparison.Ordinal) >= 0) return true;
                return false;
            }
        }

        static readonly Host Wsl = new Host("A WSL distro or container", new[] { "WSLService", "LxssManager" }, null);
        // Docker Desktop's Linux engine runs in WSL.
        static readonly Host Docker = new Host("Docker Desktop", new[] { "com.docker.service", "docker", "WSLService", "LxssManager" }, null);
        static readonly Host Cowork = new Host("Claude's Cowork virtual machine", new[] { "CoworkVMService" }, new[] { @"\cowork-svc.exe" });
        // Its instances run in Hyper-V or VirtualBox; when its service stops, it suspends them.
        static readonly Host Multipass = new Host("A Multipass instance", new[] { "Multipass" }, new[] { @"\multipassd.exe" });
        // Windows' own services: the boost never lists them, they are named for the log.
        static readonly Host Sandbox = new Host("Windows Sandbox", new[] { "CmService", "vmcompute", "hns" }, null);
        static readonly Host HyperV = new Host("A Hyper-V virtual machine", new[] { "vmms", "vmcompute", "HvHost", "hns" }, null);
        static readonly Host Wsa = new Host("Windows Subsystem for Android", null, new[] { "microsoftcorporationii.windowssubsystemforandroid_" });
        // The NAT and DHCP services sit in SysWOW64, outside VMware's folder.
        static readonly Host Vmware = new Host("VMware",
            new[] { "VMAuthdService", "VMnetDHCP", "VMware NAT Service", "VMUSBArbService", "VMwareHostd" },
            new[] { @"\vmware\", @"\vmnat.exe", @"\vmnetdhcp.exe" });
        static readonly Host VirtualBox = new Host("VirtualBox", new[] { "VBoxSDS" }, new[] { @"\oracle\virtualbox\" });
        // Named after its version.
        static readonly Host PlayGames = new Host("Google Play Games' Android virtual machine",
            new[] { "GooglePlayGamesServices*" }, new[] { @"\google\play games" });
        static readonly Host Emulator = new Host("An Android emulator", null,
            new[] { @"\bluestacks", @"\ldplayer", @"\microvirt\", @"\nox\", @"\mumu" });

        static readonly Host[] All = { Wsl, Docker, Cowork, Multipass, Sandbox, HyperV, Wsa, Vmware, VirtualBox, PlayGames, Emulator };

        sealed class Finding
        {
            public Host Host;
            /// <summary>The start of the log line: "A WSL distro is running".</summary>
            public string Why;
            /// <summary>Kept for a short while only: its service just started, or its VM ran a moment ago.</summary>
            public bool ForNow;
            public readonly List<string> Services = new List<string>();
        }

        /// <summary>
        /// The running services of every VM that runs now, may be starting or stopped a moment ago, with one line per VM
        /// for the log. procs needs names only (ProcessScanner.Raw is enough); null takes a fresh list.
        /// </summary>
        public static HashSet<string> Keep(List<Proc> procs, Action<string> log)
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<Finding> found = null;
            try
            {
                if (procs == null) procs = ProcessScanner.Raw();
                if (procs.Count > 0) found = Find(procs);
            }
            catch { }
            if (found == null)
            {
                // The processes could not be read: keep what any VM may need rather than guess.
                foreach (var host in All) AddNames(host, keep);
                return keep;
            }
            if (found.Count > 0) Resolve(found, keep, log);
            return keep;
        }

        static List<Finding> Find(List<Proc> procs)
        {
            var seen = Sig.None;
            int workers = 0, memories = 0, wslMemories = 0, wslcMemories = 0, plainMemories = 0;
            Proc wslService = null, coworkService = null;
            foreach (var p in procs)
            {
                string name = p.Name;
                if (string.IsNullOrEmpty(name)) continue;
                Sig sig;
                if (Signals.TryGetValue(name, out sig))
                {
                    seen |= sig;
                    if (sig == Sig.Worker) workers++;
                    else if (sig == Sig.WslService) wslService = p;
                    else if (sig == Sig.CoworkService) coworkService = p;
                }
                else if (name.StartsWith("vmmem", StringComparison.OrdinalIgnoreCase))
                {
                    // A VM's memory, a process without a program file: "vmmemWSL" for WSL on Windows 11, "vmmem" for most others.
                    memories++;
                    string suffix = name.Substring(5);
                    if (suffix.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) suffix = suffix.Substring(0, suffix.Length - 4);
                    if (suffix.Length == 0) plainMemories++;
                    else if (string.Equals(suffix, "WSL", StringComparison.OrdinalIgnoreCase)) wslMemories++;
                    // WSL containers' VM is named after its session, "wslc-cli-<user>" by default.
                    else if (suffix.StartsWith("wslc", StringComparison.OrdinalIgnoreCase)) wslcMemories++;
                    else if (string.Equals(suffix, "WSA", StringComparison.OrdinalIgnoreCase)) seen |= Sig.Wsa;
                    else if (suffix.StartsWith("Cm", StringComparison.OrdinalIgnoreCase)) seen |= Sig.Sandbox;   // unverified
                }
            }

            // Before Windows 11, WSL's VM has a plain vmmem like the others.
            bool oldWindows = Environment.OSVersion.Version.Build < 22000;
            bool distro = wslMemories > 0 || Has(seen, Sig.WslClient);
            // A session's host can outlive its VM, so this says only that containers may be running.
            bool containers = wslcMemories > 0 || Has(seen, Sig.WslContainers);
            bool wsl = distro || containers;
            bool wslMaybe = !wsl && oldWindows && plainMemories > 0;
            bool docker = Has(seen, Sig.Docker | Sig.DockerEngine);
            bool sandbox = Has(seen, Sig.Sandbox), wsa = Has(seen, Sig.Wsa), vmconnect = Has(seen, Sig.VmConnect);
            // VMs not known to be WSL's. Which app made one, only HCS can tell (and only to an administrator), so while
            // Cowork's or Multipass' service runs, any of them may be its VM.
            int unknown = Math.Max(workers, memories) - wslMemories - wslcMemories;
            bool multipass = Has(seen, Sig.Multipass) && (unknown > 0 || Has(seen, Sig.VirtualBoxVm));
            bool otherOwner = docker || sandbox || wsa || vmconnect || multipass || (oldWindows && (wsl || wslMaybe));
            bool cowork = coworkService != null && unknown > 0;
            // Cowork's VM has a plain vmmem; a Hyper-V Manager VM may have none.
            bool coworkSure = cowork && plainMemories > 0 && !otherOwner;
            bool hyperV = vmconnect || (unknown > 0 && coworkService == null && !otherOwner);

            var found = new List<Finding>();
            if (wsl || wslMaybe)
                Add(found, Wsl, distro ? "A WSL distro is running" : containers ? "WSL containers may be running" : "A WSL distro may be running");
            else if (!docker && wslService != null && JustStarted(wslService))
                Add(found, Wsl, "WSL's service just started, perhaps for a distro", true);
            if (docker) Add(found, Docker, Has(seen, Sig.Docker) ? "Docker Desktop is running" : "Docker is running");
            if (cowork)
                Add(found, Cowork, coworkSure ? "Claude's Cowork virtual machine is running" : "Claude's Cowork virtual machine may be running");
            else if (coworkService != null && JustStarted(coworkService))
                Add(found, Cowork, "Claude's Cowork service just started, perhaps for its virtual machine", true);
            if (multipass) Add(found, Multipass, "A Multipass instance may be running");
            if (sandbox) Add(found, Sandbox, "Windows Sandbox is running");
            if (wsa) Add(found, Wsa, "Windows Subsystem for Android is running");
            if (hyperV) Add(found, HyperV, "A Hyper-V virtual machine is running");
            if (Has(seen, Sig.VmwareVm)) Add(found, Vmware, "A VMware virtual machine is running");
            else if (Has(seen, Sig.VmwareApp)) Add(found, Vmware, "VMware is open");
            if (Has(seen, Sig.VirtualBoxVm)) Add(found, VirtualBox, "A VirtualBox virtual machine is running");
            else if (Has(seen, Sig.VirtualBoxApp)) Add(found, VirtualBox, "VirtualBox is open");
            if (Has(seen, Sig.PlayGames)) Add(found, PlayGames, "Google Play Games' Android virtual machine is running");
            if (Has(seen, Sig.Emulator)) Add(found, Emulator, "An Android emulator is running");

            // A VM that restarts is gone for a moment: its services stay for one more guard review.
            DateTime now = DateTime.UtcNow;
            lock (LastSeen)
            {
                foreach (var f in found)
                    if (!f.ForNow) LastSeen[f.Host] = now;
                foreach (var host in All)
                {
                    DateTime last;
                    if (!found.Exists(f => f.Host == host) && LastSeen.TryGetValue(host, out last) && now - last < Linger)
                        Add(found, host, host.Subject + " was running a moment ago", true);
                }
            }
            return found;
        }

        /// <summary>When each kind of VM was last seen running.</summary>
        static readonly Dictionary<Host, DateTime> LastSeen = new Dictionary<Host, DateTime>();
        static readonly TimeSpan Linger = TimeSpan.FromSeconds(30);

        static bool Has(Sig seen, Sig any) { return (seen & any) != 0; }

        static void Add(List<Finding> found, Host host, string why, bool forNow = false)
        {
            found.Add(new Finding { Host = host, Why = why, ForNow = forNow });
        }

        static readonly TimeSpan StartWindow = TimeSpan.FromMinutes(2), BootWindow = TimeSpan.FromMinutes(5);

        /// <summary>
        /// The service's program started in the last two minutes, not with Windows: something wants it now and its VM
        /// may still be coming up, so the guard does not stop it again in between.
        /// </summary>
        static bool JustStarted(Proc p)
        {
            long created = p.Created;
            if (created == 0)
            {
                var fresh = new Proc { Pid = p.Pid };
                ProcessScanner.Fill(fresh);
                // A PID reused since the list was taken belongs to another program.
                if (fresh.Path == null || !string.Equals(Path.GetFileName(fresh.Path), p.Name, StringComparison.OrdinalIgnoreCase)) return false;
                created = fresh.Created;
            }
            if (created <= 0) return false;
            DateTime now = DateTime.UtcNow, started = DateTime.FromFileTimeUtc(created);
            DateTime boot = now - TimeSpan.FromMilliseconds(Native.GetTickCount64());
            return now - started < StartWindow && started - boot > BootWindow;
        }

        /// <summary>Adds the running services of what was found to keep and logs one line per VM, naming each service once.</summary>
        static void Resolve(List<Finding> found, HashSet<string> keep, Action<string> log)
        {
            ServiceController[] all;
            try { all = ServiceController.GetServices(); }
            catch
            {
                foreach (var f in found) AddNames(f.Host, keep);
                return;
            }
            foreach (var sc in all)
            {
                try
                {
                    if (sc.Status == ServiceControllerStatus.Stopped) continue;
                    string name = sc.ServiceName;
                    foreach (var f in found)
                    {
                        if (!f.Host.Owns(name)) continue;
                        keep.Add(name);
                        f.Services.Add(name);
                    }
                }
                catch { }
                finally { sc.Dispose(); }
            }
            if (log == null) return;

            var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in found)
            {
                var names = new List<string>();
                foreach (var name in f.Services)
                    if (named.Add(name)) names.Add(name);
                if (names.Count == 0) continue;
                log(f.Why + ", so " + Join(names) + (names.Count == 1 ? " stays on" : " stay on") + (f.ForNow ? " for now." : "."));
            }
        }

        static void AddNames(Host host, HashSet<string> keep)
        {
            foreach (var name in host.Names)
                if (!name.EndsWith("*", StringComparison.Ordinal)) keep.Add(name);
        }

        static string Join(List<string> names)
        {
            if (names.Count == 1) return names[0];
            return string.Join(", ", names.GetRange(0, names.Count - 1)) + " and " + names[names.Count - 1];
        }

        static readonly Dictionary<string, string> Images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A service's command line in lower case, "" when unknown. Read once per service: the guard asks often.</summary>
        static string Image(string service)
        {
            lock (Images)
            {
                string image;
                if (Images.TryGetValue(service, out image)) return image;
                try
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + service))
                        image = key == null ? null : key.GetValue("ImagePath") as string;
                }
                catch { image = null; }
                image = image == null ? "" : image.ToLowerInvariant();
                Images[service] = image;
                return image;
            }
        }
    }
}
