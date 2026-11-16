using System;
using System.Collections.Generic;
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
                    if (!listed || !CanStart(name)) continue;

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
                    image = image.ToLowerInvariant();
                    return image.Contains(@"\windows\") || image.Contains("%systemroot%") || image.Contains("%windir%")
                        || image.Contains(@"\systemroot\") || image.StartsWith("system32") || image.Contains("windows defender");
                }
            }
            catch { return true; }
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
        /// </summary>
        public static List<Item> StopSelected(Rules rules, ICollection<string> ignore, int waitSeconds,
            List<string> stoppedNames, List<Item> failed, Action<string> log)
        {
            var items = List(rules).Where(i => i.WillStop && i.Running && (ignore == null || !ignore.Contains(i.Name))).ToList();
            var done = new List<Item>();
            if (items.Count == 0) return done;

            var tasks = items.Select(item => Task.Run(() =>
            {
                try
                {
                    using (var sc = new ServiceController(item.Name)) StopTree(sc, stoppedNames, 0, waitSeconds);
                    lock (done) done.Add(item);
                }
                catch (Exception ex)
                {
                    if (failed != null) lock (failed) failed.Add(item);
                    if (log != null) log("  Could not stop " + item.Display + ": " + Format.Error(ex));
                }
            })).ToArray();
            Task.WaitAll(tasks, TimeSpan.FromSeconds(waitSeconds + 18));
            lock (done) return done.ToList();
        }

        public static void Stop(Profile cfg, Snapshot snap, Action<string> log)
        {
            var names = new List<string>();
            StopSelected(Rules.From(cfg), null, 12, names, null, log);
            lock (names) snap.StoppedServices = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            log(snap.StoppedServices.Count == 0 ? "No services to stop." : "Stopped " + snap.StoppedServices.Count + " services.");
        }

        static void StopTree(ServiceController sc, List<string> stopped, int depth, int waitSeconds)
        {
            sc.Refresh();
            if (sc.Status == ServiceControllerStatus.Stopped) return;
            if (!CanStart(sc.ServiceName)) throw new InvalidOperationException(sc.ServiceName + " could not be started again afterwards");

            // Anything that depends on this service has to stop first.
            if (depth < 4)
                foreach (var dependent in sc.DependentServices)
                    using (dependent) StopTree(dependent, stopped, depth + 1, waitSeconds);

            if (sc.Status != ServiceControllerStatus.StopPending)
            {
                if (!sc.CanStop) throw new InvalidOperationException("it does not allow stopping");
                sc.Stop();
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
