using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace LightFeather
{
    /// <summary>
    /// Wi-Fi adapters scan other channels in the background and cannot receive while they do: each scan can
    /// leave a gap of 100 ms or more (Microsoft's SetSocketMediaStreamingMode documentation), felt as lag
    /// spikes online. During a boost Light Feather asks Windows to stop background scans and use media
    /// streaming mode on every connected Wi-Fi adapter. Windows tracks these requests per client, so they
    /// end when Light Feather withdraws them or its handle closes, crash included. While scans are off the
    /// adapter does not roam to a stronger access point. (notes/smart-boost/research/noise.md)
    /// </summary>
    internal static class WifiScan
    {
        static readonly object Gate = new object();
        static IntPtr client;
        static WlanNotify callback;   // kept alive while Windows may call it

        /// <summary>Pauses background scans on connected adapters until Resume. Cost: a few milliseconds.</summary>
        public static void Pause(Action<string> log)
        {
            lock (Gate)
            {
                if (client != IntPtr.Zero) return;
                IntPtr handle;
                uint version;
                try
                {
                    if (WlanOpenHandle(2, IntPtr.Zero, out version, out handle) != 0) return;   // no Wi-Fi service
                }
                catch (DllNotFoundException) { return; }

                var connected = Connected(handle);
                if (connected.Count == 0)
                {
                    WlanCloseHandle(handle, IntPtr.Zero);
                    return;
                }
                client = handle;
                foreach (var id in connected) Request(id, true);

                // A reconnect resets both switches: ask again once the adapter is connected.
                callback = OnNotification;
                uint previous;
                WlanRegisterNotification(client, WLAN_NOTIFICATION_SOURCE_ACM, true, callback, IntPtr.Zero, IntPtr.Zero, out previous);
            }
            log("Wi-Fi background scans paused, so scanning cannot stall the game's connection.");
        }

        /// <summary>Withdraws the requests. Windows also withdraws them if Light Feather ends.</summary>
        public static void Resume(Action<string> log)
        {
            lock (Gate)
            {
                if (client == IntPtr.Zero) return;
                uint previous;
                WlanRegisterNotification(client, 0, true, null, IntPtr.Zero, IntPtr.Zero, out previous);
                foreach (var id in Connected(client)) Request(id, false);
                WlanCloseHandle(client, IntPtr.Zero);
                client = IntPtr.Zero;
                callback = null;
            }
            log("Wi-Fi background scans back on.");
        }

        /// <summary>One line for the dry run, read-only.</summary>
        public static string Describe()
        {
            IntPtr handle;
            uint version;
            try
            {
                if (WlanOpenHandle(2, IntPtr.Zero, out version, out handle) != 0) return "no Wi-Fi service";
            }
            catch (DllNotFoundException) { return "no Wi-Fi support"; }
            try
            {
                var connected = Connected(handle);
                if (connected.Count == 0) return "not connected over Wi-Fi: nothing to pause";
                var parts = new List<string>();
                foreach (var id in connected)
                {
                    var guid = id;
                    int scanning = Query(handle, ref guid, wlan_intf_opcode_background_scan_enabled);
                    parts.Add("background scans " + (scanning < 0 ? "unknown" : scanning != 0 ? "on" : "off"));
                }
                return connected.Count + " connected adapter(s), " + string.Join(", ", parts) + " (paused during a boost)";
            }
            finally { WlanCloseHandle(handle, IntPtr.Zero); }
        }

        static void OnNotification(IntPtr data, IntPtr context)
        {
            try
            {
                var note = (WLAN_NOTIFICATION_DATA)Marshal.PtrToStructure(data, typeof(WLAN_NOTIFICATION_DATA));
                if (note.Source != WLAN_NOTIFICATION_SOURCE_ACM || note.Code != wlan_notification_acm_connection_complete) return;
                var id = note.InterfaceGuid;
                // Windows' callback thread must not block: ask from a pool thread.
                ThreadPool.QueueUserWorkItem(_ => { lock (Gate) { if (client != IntPtr.Zero) Request(id, true); } });
            }
            catch { }
        }

        /// <summary>Asks for scans off and media streaming on (pause), or withdraws both. Caller holds Gate.</summary>
        static void Request(Guid id, bool pause)
        {
            int scan = pause ? 0 : 1, streaming = pause ? 1 : 0;
            WlanSetInterface(client, ref id, wlan_intf_opcode_background_scan_enabled, 4, ref scan, IntPtr.Zero);
            WlanSetInterface(client, ref id, wlan_intf_opcode_media_streaming_mode, 4, ref streaming, IntPtr.Zero);
        }

        static List<Guid> Connected(IntPtr handle)
        {
            var result = new List<Guid>();
            IntPtr list;
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out list) != 0) return result;
            try
            {
                int count = Marshal.ReadInt32(list);
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = list + 8 + i * InterfaceInfoSize;
                    int state = Marshal.ReadInt32(item + 16 + 512);
                    if (state == wlan_interface_state_connected) result.Add((Guid)Marshal.PtrToStructure(item, typeof(Guid)));
                }
            }
            finally { WlanFreeMemory(list); }
            return result;
        }

        static int Query(IntPtr handle, ref Guid id, int opcode)
        {
            uint size;
            IntPtr data;
            if (WlanQueryInterface(handle, ref id, opcode, IntPtr.Zero, out size, out data, IntPtr.Zero) != 0) return -1;
            try { return size >= 4 ? Marshal.ReadInt32(data) : -1; }
            finally { WlanFreeMemory(data); }
        }

        // ------------------------------------------------------------ wlanapi.dll

        const int wlan_intf_opcode_background_scan_enabled = 2, wlan_intf_opcode_media_streaming_mode = 3;
        const int wlan_interface_state_connected = 1;
        const uint WLAN_NOTIFICATION_SOURCE_ACM = 0x8, wlan_notification_acm_connection_complete = 10;
        /// <summary>WLAN_INTERFACE_INFO: GUID (16), WCHAR[256] description (512), state (4).</summary>
        const int InterfaceInfoSize = 532;

        [StructLayout(LayoutKind.Sequential)]
        struct WLAN_NOTIFICATION_DATA { public uint Source; public uint Code; public Guid InterfaceGuid; public uint DataSize; public IntPtr Data; }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void WlanNotify(IntPtr data, IntPtr context);

        [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);
        [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern uint WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);
        [DllImport("wlanapi.dll")] static extern uint WlanSetInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, uint dataSize, ref int data, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, IntPtr reserved, out uint dataSize, out IntPtr data, IntPtr opcodeValueType);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);
        [DllImport("wlanapi.dll")] static extern uint WlanRegisterNotification(IntPtr clientHandle, uint notifSource, bool ignoreDuplicate, WlanNotify callback, IntPtr context, IntPtr reserved, out uint previousNotifSource);
    }
}
