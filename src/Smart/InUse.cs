using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>
    /// What the user is actively using right now (detect.md 7.5 and 8): apps playing or capturing audio, the
    /// microphone or camera in use, and VPN tunnels that are up. Read-only: other processes are opened with
    /// PROCESS_QUERY_LIMITED_INFORMATION at most, and the audio APIs open none.
    /// </summary>
    internal static class InUse
    {
        const string Playing = "playing audio", Capturing = "capturing audio",
            Microphone = "using the microphone", Camera = "using the camera", Vpn = "VPN";

        /// <summary>Least to most telling: a process doing several of these is shown with the most telling one.</summary>
        static readonly string[] Ranked = { Vpn, Playing, Capturing, Camera, Microphone };

        const int Samples = 5;
        /// <summary>A peak above this in any sample counts as sound; peaks run from 0.0 to 1.0.</summary>
        const float Silence = 0.001f;
        /// <summary>How long past the sampling window the scan waits for the audio thread.</summary>
        const int AudioGraceMs = 3000;
        const int MaxSampleMs = 60000;

        const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

        /// <summary>
        /// Lower-case words in the description or name of a VPN tunnel adapter. Work VPNs too: GlobalProtect (PANGP),
        /// Cisco AnyConnect and Secure Client, FortiClient (Fortinet), Zscaler, Check Point, Pulse Secure (Juniper).
        /// Only adapters that are up count, so an idle one matches nothing.
        /// </summary>
        static readonly string[] TunnelWords =
        {
            "wireguard", "wintun", "tap-windows", "openvpn", "nordlynx", "nordvpn", "windscribe", "protonvpn", "mullvad",
            "expressvpn", "surfshark", "cyberghost", "private internet access", "tailscale", "zerotier", "hamachi",
            "radmin", "cloudflare warp", "cloudflarewarp",
            "vpn", "pangp", "anyconnect", "fortinet", "zscaler", "check point", "juniper", "pulse secure",
            "cisco secure client",   // AnyConnect 5 and later: "Cisco Secure Client Virtual Miniport Adapter for Windows x64"
        };

        /// <summary>
        /// Lower-case path fragments of VPN client apps. Kept narrow: a bare "warp" or "pia" would match unrelated
        /// programs, and a bare "mullvad" would match Mullvad Browser.
        /// </summary>
        static readonly string[] VpnClients =
        {
            "windscribe", "nordvpn", "protonvpn", @"\proton\vpn\", @"\mullvad vpn\", "expressvpn", "openvpn", "wireguard",
            "tailscale", "zerotier", "hamachi", @"\radmin vpn\", @"\cloudflare warp\", "surfshark", "cyberghost",
            @"\private internet access\", @"\pia-",
            @"\globalprotect\", @"\cisco anyconnect", @"\cisco secure client\", @"\forticlient\", @"\zscaler\",   // unverified
            @"\checkpoint\", @"\pulse secure\", @"\juniper networks\",                                         // unverified
        };

        /// <summary>An audio scan that never came back (a hung driver or audio service). No new one starts while it is stuck.</summary>
        static volatile Thread hung;

        /// <summary>
        /// Finds processes the user is actively using: playing audio (render session Active and a peak above
        /// about 0.001 in any of 5 samples spread over sampleMs), capturing audio (capture session Active:
        /// voice chat, recording; no peak needed), using the microphone or camera (CapabilityAccessManager
        /// ConsentStore, validated against running processes as detect.md 8.1 explains: stale entries exist on
        /// this machine), and VPN tunnels that are up.
        /// Runs the COM work on its own MTA thread and waits for it (timeout sampleMs + 3 s), so it is safe to
        /// call from any thread, including an STA UI thread. Never throws.
        /// Takes about sampleMs, less when no active render session stays silent. Meanwhile this thread reads
        /// the ConsentStore (about 200 keys on the dev machine, a few ms) and the adapter list (about 10 ms
        /// measured there); the audio thread spends a few ms in COM calls and sleeps the rest.
        /// </summary>
        /// <param name="user">The signed-in user's hive from <see cref="UserHive.Open"/>; null opens it here.</param>
        /// <param name="procs">From <see cref="ProcessScanner.Scan"/>: Path, Created, ParentPid and Session are used.</param>
        /// <param name="sampleMs">How long to listen for sound, 0 to 60000 ms.</param>
        public static InUseReport Scan(RegistryKey user, IList<Proc> procs, int sampleMs = 1000)
        {
            var report = new InUseReport();
            if (procs == null) procs = new Proc[0];
            sampleMs = Math.Max(0, Math.Min(sampleMs, MaxSampleMs));
            var clock = Stopwatch.StartNew();

            // The audio thread listens while this one reads the registry and the network adapters.
            var audio = new Dictionary<uint, string>();
            Thread worker = StartAudio(audio, sampleMs);

            RegistryKey own = null;
            if (user == null)
            {
                try { user = own = UserHive.Open(); }
                catch { }
            }
            Consent(user, procs, "microphone", Microphone, report.Pids);
            Consent(user, procs, "webcam", Camera, report.Pids);
            if (own != null) own.Dispose();

            Tunnels(procs, report);

            if (worker == null) return Stamped(report, procs);
            try
            {
                if (!worker.Join(Math.Max(0, sampleMs + AudioGraceMs - (int)clock.ElapsedMilliseconds))) hung = worker;
                lock (audio) PutAudio(report.Pids, audio, procs);   // after a timeout: what it found so far
            }
            catch { }
            return Stamped(report, procs);
        }

        /// <summary>Notes the start time of each process found, so a later process that reuses its PID is not taken for it.</summary>
        static InUseReport Stamped(InUseReport report, IList<Proc> procs)
        {
            try
            {
                foreach (var p in procs)
                    if (p != null && p.Created != 0 && report.Pids.ContainsKey(p.Pid)) report.Created[p.Pid] = p.Created;
            }
            catch { }
            return report;
        }

        // ------------------------------------------------------------ microphone and camera

        /// <summary>
        /// Processes using the microphone ("microphone") or the camera ("webcam"), from the user's ConsentStore.
        /// An entry whose LastUsedTimeStop is 0 says "in use now", but entries go stale (an app that crashed
        /// mid-call leaves one behind), so a hit counts only when a process in the signed-in session has exactly
        /// that exe (NonPackaged) or package family (packaged apps) and started at or before LastUsedTimeStart.
        /// Cost: one registry key per entry; a packaged hit adds one limited-access open per older process.
        /// </summary>
        static void Consent(RegistryKey user, IList<Proc> procs, string capability, string what, Dictionary<uint, string> pids)
        {
            if (user == null) return;
            var exes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);       // NonPackaged key name → start
            var packages = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);   // package family name → start
            try
            {
                using (var store = user.OpenSubKey(ConsentStore + capability))
                {
                    if (store == null) return;
                    foreach (string name in store.GetSubKeyNames())
                    {
                        if (string.Equals(name, "NonPackaged", StringComparison.OrdinalIgnoreCase)) InUseUnder(store, name, exes);
                        else InUseSince(store, name, packages);
                    }
                }
            }
            catch { }   // the store could not be listed: what was read still counts
            if (exes.Count == 0 && packages.Count == 0) return;

            try
            {
                long latest = 0;
                foreach (long start in packages.Values) latest = Math.Max(latest, start);
                foreach (var p in procs)
                {
                    if (p == null || p.Session != ProcessScanner.MySession || p.Created == 0) continue;
                    long since;
                    // Keys hold the exe path with '\' replaced by '#'. Encoding the process path, rather than
                    // decoding the key, still matches an exe whose path contains a '#'.
                    if (p.Path != null && exes.TryGetValue(p.Path.Replace('\\', '#'), out since))
                    {
                        if (p.Created <= since) Put(pids, p.Pid, what);
                    }
                    else if (p.Created <= latest)
                    {
                        string family = PackageFamily(p);
                        if (family != null && packages.TryGetValue(family, out since) && p.Created <= since) Put(pids, p.Pid, what);
                    }
                }
            }
            catch { }
        }

        /// <summary>Every entry under NonPackaged (one per exe path).</summary>
        static void InUseUnder(RegistryKey store, string name, Dictionary<string, long> hits)
        {
            try
            {
                using (var folder = store.OpenSubKey(name))
                {
                    if (folder == null) return;
                    foreach (string exe in folder.GetSubKeyNames()) InUseSince(folder, exe, hits);
                }
            }
            catch { }   // the packaged entries are read separately
        }

        /// <summary>Notes a ConsentStore entry that says the device is in use now: stop time 0 and a start time.</summary>
        static void InUseSince(RegistryKey parent, string name, Dictionary<string, long> hits)
        {
            try
            {
                using (var entry = parent.OpenSubKey(name))
                {
                    if (entry != null && entry.GetValue("LastUsedTimeStop") is long stop && stop == 0
                        && entry.GetValue("LastUsedTimeStart") is long start && start > 0)
                        hits[name] = start;
                }
            }
            catch { }   // one unreadable entry does not hide the others
        }

        /// <summary>
        /// The package family name of a running process, or null for a plain Win32 process, a process that has
        /// exited, or a PID that now belongs to another process. One PROCESS_QUERY_LIMITED_INFORMATION open.
        /// </summary>
        static string PackageFamily(Proc p)
        {
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                long created, exit, kernel, user;
                if (!Native.GetProcessTimes(h, out created, out exit, out kernel, out user) || created != p.Created) return null;
                uint length = 128;
                var name = new StringBuilder((int)length);
                return Api.GetPackageFamilyName(h, ref length, name) == 0 ? name.ToString() : null;   // 15700: not packaged
            }
            catch { return null; }
            finally { Native.CloseHandle(h); }
        }

        // ------------------------------------------------------------ VPN

        /// <summary>
        /// VPN tunnels that are up, by adapter description or name; then, only while one is up, the VPN client
        /// apps in the signed-in session. Cost: about 10 ms for the adapter list (GetAdaptersAddresses inside
        /// NetworkInterface, measured on the dev machine), then a string search per process.
        /// </summary>
        static void Tunnels(IList<Proc> procs, InUseReport report)
        {
            try
            {
                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (adapter.OperationalStatus != OperationalStatus.Up) continue;
                    string description = adapter.Description ?? "", name = adapter.Name ?? "";
                    if (!ContainsAny((description + " " + name).ToLowerInvariant(), TunnelWords)) continue;
                    report.VpnUp = true;
                    // The description names the driver ("WireGuard Tunnel"); the name is a connection name the user may have chosen.
                    string label = description.Length > 0 ? description : name;
                    if (!report.VpnAdapters.Contains(label)) report.VpnAdapters.Add(label);
                }
                if (!report.VpnUp) return;
                foreach (var p in procs)
                    if (p != null && p.Session == ProcessScanner.MySession
                        && ContainsAny((p.Path ?? "\\" + p.Name).ToLowerInvariant(), VpnClients))
                        Put(report.Pids, p.Pid, Vpn);
            }
            catch { }   // NetworkInformationException: no adapter list, so no VPN
        }

        static bool ContainsAny(string text, string[] words)
        {
            foreach (var word in words)
                if (text.IndexOf(word, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        // ------------------------------------------------------------ audio

        /// <summary>An active render session waiting to be heard.</summary>
        sealed class Meter
        {
            public uint Pid;
            public IAudioMeterInformation Info;
        }

        /// <summary>Starts <see cref="Audio"/> on a background MTA thread. Null when it cannot start or an earlier scan is stuck.</summary>
        static Thread StartAudio(Dictionary<uint, string> found, int sampleMs)
        {
            try
            {
                var stuck = hung;
                if (stuck != null && stuck.IsAlive) return null;
                var thread = new Thread(() => Audio(found, sampleMs))
                {
                    IsBackground = true,
                    Name = "Light Feather audio scan",
                    Priority = ThreadPriority.BelowNormal,
                };
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Start();
                return thread;
            }
            catch { return null; }
        }

        /// <summary>
        /// The WASAPI part (detect.md 8.2), on its own MTA thread: the sessions of every active render and
        /// capture endpoint, then <see cref="Listen"/>. Writes to <paramref name="found"/> under its lock and
        /// releases every COM object before it returns. Cost: a few ms of COM calls, then sleep.
        /// </summary>
        static void Audio(Dictionary<uint, string> found, int sampleMs)
        {
            var meters = new List<Meter>();
            object enumerator = null;
            try
            {
                enumerator = new MMDeviceEnumerator();
                var endpoints = (IMMDeviceEnumerator)enumerator;
                ReadEndpoints(endpoints, Render, found, meters);
                ReadEndpoints(endpoints, Capture, found, meters);
                Listen(meters, found, sampleMs);
            }
            catch { }   // no audio stack, or COM unavailable: nothing found
            finally
            {
                foreach (var m in meters) Release(m.Info);
                Release(enumerator);
            }
        }

        /// <summary>The active endpoints of one direction. A failing direction is skipped.</summary>
        static void ReadEndpoints(IMMDeviceEnumerator enumerator, int flow, Dictionary<uint, string> found, List<Meter> meters)
        {
            IMMDeviceCollection devices = null;
            try
            {
                int count;
                if (enumerator.EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE, out devices) != 0 || devices == null) return;
                if (devices.GetCount(out count) != 0) return;
                for (int i = 0; i < count; i++) ReadEndpoint(devices, i, flow == Capture, found, meters);
            }
            catch { }
            finally { Release(devices); }
        }

        /// <summary>The sessions of one endpoint. A bad driver or a stopped audio service skips just this endpoint.</summary>
        static void ReadEndpoint(IMMDeviceCollection devices, int index, bool capture, Dictionary<uint, string> found, List<Meter> meters)
        {
            IMMDevice device = null;
            object manager = null;
            IAudioSessionEnumerator sessions = null;
            try
            {
                if (devices.Item(index, out device) != 0 || device == null) return;
                Guid iid = typeof(IAudioSessionManager2).GUID;
                if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out manager) != 0 || manager == null) return;
                if (((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions) != 0 || sessions == null) return;
                int count;
                if (sessions.GetCount(out count) != 0) return;
                for (int i = 0; i < count; i++) ReadSession(sessions, i, capture, found, meters);
            }
            catch { }
            finally
            {
                Release(sessions);
                Release(manager);
                Release(device);
            }
        }

        /// <summary>
        /// One session. An active capture session counts at once (voice chat can be silent); an active render
        /// session is kept for <see cref="Listen"/>, because sessions stay active a while after the sound stops.
        /// Windows' system sounds and sessions without a process are skipped.
        /// </summary>
        static void ReadSession(IAudioSessionEnumerator sessions, int index, bool capture, Dictionary<uint, string> found, List<Meter> meters)
        {
            object session = null;
            bool kept = false;
            try
            {
                if (sessions.GetSession(index, out session) != 0 || session == null) return;
                var control = (IAudioSessionControl2)session;
                int state;
                uint pid;
                if (control.GetState(out state) != 0 || state != AudioSessionStateActive) return;
                if (control.IsSystemSoundsSession() == 0) return;              // S_OK: Windows' own sounds
                if (control.GetProcessId(out pid) < 0 || pid == 0) return;     // success includes AUDCLNT_S_NO_SINGLE_PROCESS
                if (capture)
                {
                    lock (found) Put(found, pid, Capturing);
                    return;
                }
                var meter = session as IAudioMeterInformation;
                if (meter == null) return;
                meters.Add(new Meter { Pid = pid, Info = meter });
                kept = true;
            }
            catch { }   // one misbehaving session does not hide the others
            finally
            {
                if (!kept) Release(session);
            }
        }

        /// <summary>
        /// Reads the peak of each waiting render session 5 times spread over sampleMs and reports the processes
        /// heard. Returns as soon as nothing is left to wait for.
        /// </summary>
        static void Listen(List<Meter> meters, Dictionary<uint, string> found, int sampleMs)
        {
            var heard = new HashSet<uint>();
            lock (found) heard.UnionWith(found.Keys);   // already reported as capturing, which says more
            for (int sample = 0; sample < Samples; sample++)
            {
                if (sample > 0) Thread.Sleep(sampleMs / (Samples - 1));
                bool waiting = false;
                foreach (var m in meters)
                {
                    if (heard.Contains(m.Pid)) continue;
                    float peak = 0;
                    try
                    {
                        if (m.Info.GetPeakValue(out peak) != 0) continue;
                    }
                    catch { continue; }
                    if (peak > Silence)
                    {
                        heard.Add(m.Pid);
                        lock (found) Put(found, m.Pid, Playing);
                    }
                    else waiting = true;
                }
                if (!waiting) return;
            }
        }

        /// <summary>
        /// Adds what the audio scan found, each with the processes above it that run the same exe: Chromium
        /// browsers play sound from a utility process and Discord talks from a child, so the app is reported too.
        /// A web view (WebView2) plays for the app that hosts it, so that app is reported as well.
        /// </summary>
        static void PutAudio(Dictionary<uint, string> pids, Dictionary<uint, string> audio, IList<Proc> procs)
        {
            if (audio.Count == 0) return;
            var byPid = new Dictionary<uint, Proc>();
            foreach (var p in procs)
                if (p != null) byPid[p.Pid] = p;
            foreach (var hit in audio)
            {
                Put(pids, hit.Key, hit.Value);
                Proc current;
                if (!byPid.TryGetValue(hit.Key, out current) || current.Path == null) continue;
                for (int depth = 0; depth < 8; depth++)
                {
                    Proc parent;
                    if (!byPid.TryGetValue(current.ParentPid, out parent) || parent == current) break;
                    if (!string.Equals(parent.Path, current.Path, StringComparison.OrdinalIgnoreCase)) break;
                    // A "parent" that started later is an unrelated process reusing the PID.
                    if (parent.Created != 0 && current.Created != 0 && parent.Created > current.Created) break;
                    Put(pids, parent.Pid, hit.Value);
                    current = parent;
                }

                Proc host;
                if (GameKnowledge.IsWebView(current.Name) && byPid.TryGetValue(current.ParentPid, out host) && host != current
                    && !GameKnowledge.IsWebView(host.Name) && host.Session == current.Session && host.Path != null
                    && !host.Path.StartsWith(ProcessScanner.WinDir, StringComparison.OrdinalIgnoreCase)
                    && (host.Created == 0 || current.Created == 0 || host.Created <= current.Created))
                    Put(pids, host.Pid, hit.Value);
            }
        }

        // ------------------------------------------------------------ helpers and interop

        /// <summary>Records what a process is doing, keeping the most telling label when it does several things.</summary>
        static void Put(Dictionary<uint, string> pids, uint pid, string what)
        {
            string old;
            if (pids.TryGetValue(pid, out old) && Array.IndexOf(Ranked, old) >= Array.IndexOf(Ranked, what)) return;
            pids[pid] = what;
        }

        static void Release(object com)
        {
            try
            {
                if (com != null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
            }
            catch { }
        }

        static class Api
        {
            /// <summary>0 on success; 15700 (APPMODEL_ERROR_NO_PACKAGE) for a process without package identity.</summary>
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            public static extern int GetPackageFamilyName(IntPtr process, ref uint length, StringBuilder name);
        }

        const int Render = 0, Capture = 1;   // EDataFlow
        const int DEVICE_STATE_ACTIVE = 1, CLSCTX_ALL = 23, AudioSessionStateActive = 1;

        // WASAPI, checked against the Windows SDK 10.0.26100 headers (mmdeviceapi.h, audiopolicy.h, endpointvolume.h).
        // Methods are in vtable order; each interface stops at the last method used.

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2
        {
            // IAudioSessionManager
            [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int streamFlags, out IntPtr control);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int streamFlags, out IntPtr volume);
            // IAudioSessionManager2
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            // Hands back an IAudioSessionControl. Taking it as IUnknown makes the cast to IAudioSessionControl2 a real QueryInterface.
            [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2
        {
            // IAudioSessionControl. The string getters would need CoTaskMemFree; they are never called.
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName(out IntPtr name);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
            [PreserveSig] int GetIconPath(out IntPtr path);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
            [PreserveSig] int GetGroupingParam(out Guid grouping);
            [PreserveSig] int SetGroupingParam(ref Guid grouping, ref Guid context);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
            // IAudioSessionControl2
            [PreserveSig] int GetSessionIdentifier(out IntPtr id);
            [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
            [PreserveSig] int GetProcessId(out uint pid);
            [PreserveSig] int IsSystemSoundsSession();
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
        }
    }
}
