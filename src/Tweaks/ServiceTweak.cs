using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>Pauses background services on entry and starts them again on exit.</summary>
    internal static class ServiceTweak
    {
        internal sealed class Item
        {
            public string Name;      // real service name
            public string Key;       // name stored in settings (stable across sign-ins)
            public string Display;
            public string Note;
            public bool Running;
            public bool Curated;
            public bool WillStop;
        }

        /// <summary>The built-in list (where installed) plus running services that are not part of Windows.</summary>
        public static List<Item> List(Rules rules)
        {
            var result = new List<Item>();
            ServiceController[] all;
            try { all = ServiceController.GetServices(); }
            catch { return result; }

            foreach (var sc in all)
            {
                try
                {
                    int type = (int)sc.ServiceType;
                    if ((type & 0x40) != 0 && (type & 0x80) == 0) continue; // per-user template, never runs itself

                    string name = sc.ServiceName;
                    bool running = sc.Status == ServiceControllerStatus.Running;
                    var curated = Defaults.FindService(name);
                    bool listed = curated != null
                        || ((running && sc.CanStop || rules.ServiceStop.Contains(name)) && !IsPartOfWindows(name));
                    // Services the boost never stops (audio, cooling, drivers' helpers) are not offered either.
                    if (!listed || (curated == null && Defaults.NeverStop(name)) || !CanStart(name)) continue;

                    result.Add(curated != null
                        ? new Item
                        {
                            Name = name, Key = curated.Name, Display = sc.DisplayName, Note = curated.Note,
                            Running = running, Curated = true, WillStop = !rules.ServiceSkip.Contains(curated.Name),
                        }
                        : new Item
                        {
                            Name = name, Key = name, Display = sc.DisplayName, Note = "Add-on, not part of Windows",
                            Running = running, Curated = false, WillStop = rules.ServiceStop.Contains(name),
                        });
                }
                catch { }
                finally { sc.Dispose(); }
            }

            return result
                .OrderByDescending(i => i.Curated)
                .ThenBy(i => i.Display, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        static bool IsPartOfWindows(string serviceName)
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName))
                {
                    string image = key == null ? null : key.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (string.IsNullOrEmpty(image)) return true;
                    string lower = image.ToLowerInvariant();
                    bool inWindows = lower.Contains(@"\windows\") || lower.Contains("%systemroot%") || lower.Contains("%windir%")
                        || lower.Contains(@"\systemroot\") || lower.StartsWith("system32") || lower.Contains("windows defender");
                    if (!inWindows) return false;

                    // Some drivers put their services in System32 (Killer, Nahimic): those are judged by who made the file.
                    string exe = ExecutablePath(image);
                    if (exe == null || !File.Exists(exe)) return true;
                    string company = FileVersionInfo.GetVersionInfo(exe).CompanyName ?? "";
                    return company.Trim().Length == 0 || company.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { return true; }
        }

        /// <summary>The program file in a service's command line, or null.</summary>
        static string ExecutablePath(string image)
        {
            string s = Environment.ExpandEnvironmentVariables(image.Trim());
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                if (end < 2) return null;
                s = s.Substring(1, end - 1);
            }
            else
            {
                int end = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (end < 0) return null;
                s = s.Substring(0, end + 4);
            }
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) return Path.Combine(windows, s.Substring(12));
            if (s.StartsWith(@"\??\")) return s.Substring(4);
            return Path.IsPathRooted(s) ? s : Path.Combine(windows, s);
        }

        /// <summary>
        /// Some Windows services may be stopped by an administrator but only started by Windows itself.
        /// Stopping one of those could not be undone on exit, so they are left alone.
        /// </summary>
        static bool CanStart(string serviceName)
        {
            if (!Program.Elevated) return true;   // cannot tell without admin rights
            const uint SC_MANAGER_CONNECT = 0x0001, SERVICE_START = 0x0010;
            IntPtr manager = Native.OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (manager == IntPtr.Zero) return true;
            try
            {
                IntPtr service = Native.OpenService(manager, serviceName, SERVICE_START);
                if (service == IntPtr.Zero) return Marshal.GetLastWin32Error() != 5;   // 5: access denied
                Native.CloseServiceHandle(service);
                return true;
            }
            finally { Native.CloseServiceHandle(manager); }
        }

        /// <summary>
        /// Stops every selected service that is running right now.
        /// Service names actually stopped (including dependents) are added to <paramref name="stoppedNames"/>.
        /// <paramref name="record"/>, when given, gets each name just before its service is stopped, so it can be
        /// journaled first; the stops run in parallel. Returns only once every stop has finished (each is bounded
        /// by Windows' own time-outs), so nothing is added to the lists or recorded afterwards.
        /// </summary>
        public static List<Item> StopSelected(Rules rules, ICollection<string> ignore, int waitSeconds,
            List<string> stoppedNames, List<Item> failed, Action<string> log, Action<string> record = null)
        {
            var items = List(rules).Where(i => i.WillStop && i.Running && !Defaults.NeverStop(i.Name)
                && (ignore == null || !ignore.Contains(i.Name))).ToList();
            var done = new List<Item>();
            if (items.Count == 0) return done;

            var tasks = items.Select(item => Task.Run(() =>
            {
                try
                {
                    using (var sc = new ServiceController(item.Name)) StopTree(sc, stoppedNames, 0, waitSeconds, record);
                    lock (done) done.Add(item);
                }
                catch (Exception ex)
                {
                    if (failed != null) lock (failed) failed.Add(item);
                    if (log != null) log("  Could not stop " + item.Display + ": " + Format.Error(ex));
                }
            })).ToArray();
            Task.WaitAll(tasks);
            lock (done) return done.ToList();
        }

        /// <param name="keep">Services to leave running even if ticked (what the game needs, anti-cheat, busy updates).</param>
        public static void Stop(Profile cfg, Snapshot snap, Action<string> log, ICollection<string> keep = null)
        {
            var names = new List<string>();
            StopSelected(Rules.From(cfg), keep, 12, names, null, log, name => Record(snap, name));
            int count;
            lock (names) count = names.Distinct(StringComparer.OrdinalIgnoreCase).Count();
            log(count == 0 ? "No services to stop." : "Stopped " + count + " services.");
        }

        /// <summary>
        /// Adds a service to the journal and saves it before the service is stopped, so even a crash during the
        /// stop starts it again on exit. The stops run in parallel and share the lock, so saves do not collide.
        /// </summary>
        static void Record(Snapshot snap, string name)
        {
            lock (snap)
            {
                if (!snap.StoppedServices.Contains(name, StringComparer.OrdinalIgnoreCase)) snap.StoppedServices.Add(name);
                snap.Save();
            }
        }

        static void StopTree(ServiceController sc, List<string> stopped, int depth, int waitSeconds, Action<string> record)
        {
            sc.Refresh();
            if (sc.Status == ServiceControllerStatus.Stopped) return;
            if (!CanStart(sc.ServiceName)) throw new InvalidOperationException(sc.ServiceName + " could not be started again afterwards");

            // Anything that depends on this service has to stop first. Stop() checks the same dependents again,
            // so they are disposed only after it.
            var dependents = sc.DependentServices;
            try
            {
                if (depth < 4)
                    foreach (var dependent in dependents) StopTree(dependent, stopped, depth + 1, waitSeconds, record);

                bool stopping = sc.Status == ServiceControllerStatus.StopPending;
                if (!stopping && !sc.CanStop) throw new InvalidOperationException("it does not allow stopping");
                // Recorded before the stop. Start skips services that are not stopped, so a stop that fails does no harm.
                if (record != null) record(sc.ServiceName);
                if (!stopping) sc.Stop();
            }
            finally
            {
                foreach (var dependent in dependents) dependent.Dispose();
            }
            lock (stopped) stopped.Add(sc.ServiceName);
            try { sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(waitSeconds)); }
            catch (System.ServiceProcess.TimeoutException) { }
        }

        public static void Start(Snapshot snap, Action<string> log)
        {
            if (snap.StoppedServices.Count == 0) return;
            int started = 0;
            var gate = new object();
            var names = Enumerable.Reverse(snap.StoppedServices).ToList();
            var tasks = names.Select(name => Task.Run(() =>
            {
                try
                {
                    using (var sc = new ServiceController(name))
                    {
                        if (sc.Status == ServiceControllerStatus.Stopped)
                        {
                            sc.Start();
                            try { sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15)); }
                            catch (System.ServiceProcess.TimeoutException) { }
                        }
                        lock (gate) started++;
                    }
                }
                catch (Exception ex) { log("  Could not start " + name + ": " + Format.Error(ex)); }
            })).ToArray();
            Task.WaitAll(tasks, TimeSpan.FromSeconds(40));
            log("Started " + started + " of " + names.Count + " services again.");
        }
    }
}
