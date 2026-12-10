using System;
using System.Runtime.InteropServices;
using System.Text;

namespace LightFeather
{
    /// <summary>
    /// The few NVIDIA driver calls Light Feather makes, through the QueryInterface export of nvapi64.dll, which the
    /// driver installs: the digital vibrance of a display, and one setting of a game's driver profile (its frame rate
    /// cap, see <see cref="FrameCap"/>). The IDs of NvAPI_Initialize, the display handle and the driver profile calls
    /// come from NVIDIA's public nvapi_interface.h; digital vibrance is left out of the public headers, and its IDs are
    /// the ones vibranceGUI has used for years. Calls return an NvAPI status, 0 on success. A PC without an NVIDIA
    /// driver simply has nothing here. Works without admin rights.
    /// </summary>
    internal static class Nvapi
    {
        public const int OK = 0;

        static readonly object Gate = new object();
        static bool tried, ready;

        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr QueryInterface(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Fn0();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDisplayByName([MarshalAs(UnmanagedType.LPStr)] string name, out IntPtr display);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDvc(IntPtr display, uint output, ref DVC_INFO_EX info);

        /// <summary>NV_DISPLAY_DVC_INFO_EX: levels 0 to 100, where the NVIDIA Control Panel's default 50% is 50.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct DVC_INFO_EX { public uint Version; public int Current, Min, Max, Default; }

        static T Fn<T>(uint id) where T : class
        {
            IntPtr p = QueryInterface(id);
            return p == IntPtr.Zero ? null : (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        static uint Version(int size, int version) { return (uint)(size | (version << 16)); }

        /// <summary>The NVIDIA driver is installed and NvAPI started. Checked once per run.</summary>
        public static bool Available
        {
            get
            {
                lock (Gate)
                {
                    if (tried) return ready;
                    tried = true;
                    try
                    {
                        var init = Fn<Fn0>(0x0150E828);
                        ready = init != null && init() == OK;
                    }
                    catch (DllNotFoundException) { ready = false; }
                    catch (BadImageFormatException) { ready = false; }
                    catch (EntryPointNotFoundException) { ready = false; }
                    return ready;
                }
            }
        }

        // ------------------------------------------------------------ digital vibrance

        /// <summary>
        /// The NVIDIA handle of a display by its Windows name (\\.\DISPLAY1). False when an NVIDIA GPU does not drive
        /// it, for example the integrated GPU's panel on an Optimus laptop.
        /// </summary>
        public static bool Display(string gdiName, out IntPtr display)
        {
            display = IntPtr.Zero;
            if (!Available || string.IsNullOrEmpty(gdiName)) return false;
            lock (Gate)
            {
                var fn = Fn<FnDisplayByName>(0x35C29134);
                return fn != null && fn(gdiName, out display) == OK && display != IntPtr.Zero;
            }
        }

        /// <summary>The display's digital vibrance, 0 to 100 (default 50). False when the driver does not report it.</summary>
        public static bool GetVibrance(IntPtr display, out DVC_INFO_EX info)
        {
            info = new DVC_INFO_EX { Version = Version(Marshal.SizeOf(typeof(DVC_INFO_EX)), 1) };
            lock (Gate)
            {
                var fn = Fn<FnDvc>(0x0E45002D);
                return fn != null && fn(display, 0, ref info) == OK && info.Max > info.Min;
            }
        }

        /// <summary>Sets the display's digital vibrance, 0 to 100. Applied by the display hardware: it costs no frames.</summary>
        public static bool SetVibrance(IntPtr display, int level)
        {
            DVC_INFO_EX info;
            if (!GetVibrance(display, out info)) return false;
            info.Current = Math.Max(info.Min, Math.Min(info.Max, level));
            lock (Gate)
            {
                var fn = Fn<FnDvc>(0x4A82C2B1);
                return fn != null && fn(display, 0, ref info) == OK;
            }
        }

        // ------------------------------------------------------------ driver profiles

        // NvAPI_DRS: the per-game settings the NVIDIA Control Panel lists under "Manage 3D settings". Each call opens a
        // session, loads the driver's settings, works on the profile that runs the exe and, for a change, saves.
        public const int SETTING_NOT_FOUND = -160, PROFILE_NOT_FOUND = -163, EXECUTABLE_NOT_FOUND = -166, NO_DRIVER = -6;
        const int SettingSize = 0x3020, ProfileSize = 4116, ApplicationSize = 16396;   // NVDRS_SETTING_V1, NVDRS_PROFILE_V1, NVDRS_APPLICATION_V3
        const int NameBytes = 4096;   // NvAPI_UnicodeString: 2048 UTF-16 units

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnSessionOut(out IntPtr session);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnSession(IntPtr session);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnFindApp(IntPtr session, IntPtr name, out IntPtr profile, IntPtr application);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnFindProfile(IntPtr session, IntPtr name, out IntPtr profile);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnProfileInfo(IntPtr session, IntPtr profile, IntPtr info);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnGetSetting(IntPtr session, IntPtr profile, uint id, IntPtr setting);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnSetSetting(IntPtr session, IntPtr profile, IntPtr setting);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDeleteSetting(IntPtr session, IntPtr profile, uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnCreateProfile(IntPtr session, IntPtr info, out IntPtr profile);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnCreateApp(IntPtr session, IntPtr profile, IntPtr application);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnDeleteProfile(IntPtr session, IntPtr profile);

        /// <summary>A DWORD setting as it applies to an exe.</summary>
        internal struct ProfileValue
        {
            /// <summary>0; SETTING_NOT_FOUND: set nowhere; EXECUTABLE_NOT_FOUND: no profile runs the exe; or another NvAPI error.</summary>
            public int Status;
            public uint Value;
            /// <summary>The exe's own profile sets it, rather than the profile for every game.</summary>
            public bool Own;
            /// <summary>The name of the profile that runs the exe.</summary>
            public string Profile;
        }

        /// <summary>The value of a DWORD setting for an exe ("game.exe"), from the driver profile that runs it.</summary>
        public static ProfileValue ReadProfileSetting(string exe, uint id)
        {
            var result = new ProfileValue { Status = NO_DRIVER };
            if (!Available) return result;
            lock (Gate)
            {
                uint value = 0;
                bool own = false;
                string name = null;
                result.Status = InSession(false, session =>
                {
                    IntPtr profile;
                    int rc = FindApp(session, exe, out profile);
                    if (rc != OK) return rc;
                    name = ProfileName(session, profile);
                    return Get(session, profile, id, out value, out own);
                });
                result.Value = value;
                result.Own = own;
                result.Profile = name;
            }
            return result;
        }

        /// <summary>
        /// Sets a DWORD setting in the profile that runs the exe, and saves. When no profile runs it, first makes one
        /// named <paramref name="newProfile"/> for it (null: none is made); <paramref name="madeProfile"/> says so.
        /// </summary>
        public static int WriteProfileSetting(string exe, uint id, uint value, string newProfile, out bool madeProfile)
        {
            madeProfile = false;
            if (!Available) return NO_DRIVER;
            bool made = false;
            int status;
            lock (Gate)
            {
                status = InSession(true, session =>
                {
                    IntPtr profile;
                    int rc = FindApp(session, exe, out profile);
                    if (rc == EXECUTABLE_NOT_FOUND && newProfile != null)
                    {
                        rc = MakeProfile(session, newProfile, exe, out profile);
                        made = rc == OK;
                    }
                    return rc != OK ? rc : Set(session, profile, id, value);
                });
            }
            madeProfile = made && status == OK;
            return status;
        }

        /// <summary>Takes the exe's profile's own value of a setting away, so the value for every game applies again, and saves.</summary>
        public static int RemoveProfileSetting(string exe, uint id)
        {
            if (!Available) return NO_DRIVER;
            lock (Gate)
            {
                return InSession(true, session =>
                {
                    IntPtr profile;
                    int rc = FindApp(session, exe, out profile);
                    if (rc != OK) return rc;
                    var delete = Fn<FnDeleteSetting>(0xE4A26362);
                    if (delete == null) return NO_IMPLEMENTATION;
                    rc = delete(session, profile, id);
                    return rc == SETTING_NOT_FOUND ? OK : rc;
                });
            }
        }

        /// <summary>Deletes the profile with this name, only while it is the one that runs the exe, and saves.</summary>
        public static int DeleteProfile(string name, string exe)
        {
            if (!Available) return NO_DRIVER;
            lock (Gate)
            {
                return InSession(true, session =>
                {
                    IntPtr profile;
                    int rc = FindApp(session, exe, out profile);
                    if (rc != OK) return rc;
                    if (!string.Equals(ProfileName(session, profile), name, StringComparison.Ordinal)) return PROFILE_NOT_FOUND;
                    var delete = Fn<FnDeleteProfile>(0x17093206);
                    return delete == null ? NO_IMPLEMENTATION : delete(session, profile);
                });
            }
        }

        const int NO_IMPLEMENTATION = -3;

        static int InSession(bool save, Func<IntPtr, int> work)
        {
            var create = Fn<FnSessionOut>(0x0694D52E);
            var load = Fn<FnSession>(0x375DBD6B);
            var destroy = Fn<FnSession>(0xDAD9CFF8);
            var store = Fn<FnSession>(0xFCBC7E14);
            if (create == null || load == null || destroy == null || store == null) return NO_IMPLEMENTATION;
            IntPtr session;
            int rc = create(out session);
            if (rc != OK) return rc;
            try
            {
                rc = load(session);
                if (rc == OK) rc = work(session);
                if (rc == OK && save) rc = store(session);
                return rc;
            }
            finally { destroy(session); }
        }

        static int FindApp(IntPtr session, string exe, out IntPtr profile)
        {
            profile = IntPtr.Zero;
            var find = Fn<FnFindApp>(0xEEE566B2);
            if (find == null) return NO_IMPLEMENTATION;
            IntPtr name = Zeroed(NameBytes), app = Zeroed(ApplicationSize);
            try
            {
                Put(name, 0, exe);
                Marshal.WriteInt32(app, (int)Version(ApplicationSize, 3));
                return find(session, name, out profile, app);
            }
            finally { Marshal.FreeHGlobal(name); Marshal.FreeHGlobal(app); }
        }

        static string ProfileName(IntPtr session, IntPtr profile)
        {
            var info = Fn<FnProfileInfo>(0x61CD6FD6);
            if (info == null) return null;
            IntPtr p = Zeroed(ProfileSize);
            try
            {
                Marshal.WriteInt32(p, (int)Version(ProfileSize, 1));
                return info(session, profile, p) == OK ? Marshal.PtrToStringUni(p + 4) : null;
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        static int Get(IntPtr session, IntPtr profile, uint id, out uint value, out bool own)
        {
            value = 0;
            own = false;
            var get = Fn<FnGetSetting>(0x73BF8338);
            if (get == null) return NO_IMPLEMENTATION;
            IntPtr setting = Zeroed(SettingSize);
            try
            {
                Marshal.WriteInt32(setting, (int)Version(SettingSize, 1));
                int rc = get(session, profile, id, setting);
                if (rc != OK) return rc;
                value = (uint)Marshal.ReadInt32(setting, 8220);   // u32CurrentValue
                own = Marshal.ReadInt32(setting, 4108) == 0;       // settingLocation: 0 = this profile
                return OK;
            }
            finally { Marshal.FreeHGlobal(setting); }
        }

        static int Set(IntPtr session, IntPtr profile, uint id, uint value)
        {
            var set = Fn<FnSetSetting>(0x577DD202);
            if (set == null) return NO_IMPLEMENTATION;
            IntPtr setting = Zeroed(SettingSize);
            try
            {
                Marshal.WriteInt32(setting, (int)Version(SettingSize, 1));
                Marshal.WriteInt32(setting, 4100, (int)id);      // settingId
                Marshal.WriteInt32(setting, 4104, 0);            // settingType: DWORD
                Marshal.WriteInt32(setting, 8220, (int)value);   // u32CurrentValue
                return set(session, profile, setting);
            }
            finally { Marshal.FreeHGlobal(setting); }
        }

        static int MakeProfile(IntPtr session, string name, string exe, out IntPtr profile)
        {
            profile = IntPtr.Zero;
            var create = Fn<FnCreateProfile>(0xCC176068);
            var add = Fn<FnCreateApp>(0x4347A9DE);
            if (create == null || add == null) return NO_IMPLEMENTATION;
            IntPtr info = Zeroed(ProfileSize), app = Zeroed(ApplicationSize);
            try
            {
                Marshal.WriteInt32(info, (int)Version(ProfileSize, 1));
                Put(info, 4, name);
                int rc = create(session, info, out profile);
                if (rc != OK) return rc;
                Marshal.WriteInt32(app, (int)Version(ApplicationSize, 3));
                Put(app, 8, exe.ToLowerInvariant());   // appName
                return add(session, profile, app);
            }
            finally { Marshal.FreeHGlobal(info); Marshal.FreeHGlobal(app); }
        }

        static IntPtr Zeroed(int size)
        {
            IntPtr p = Marshal.AllocHGlobal(size);
            Marshal.Copy(new byte[size], 0, p, size);
            return p;
        }

        static void Put(IntPtr buffer, int offset, string text)
        {
            byte[] bytes = Encoding.Unicode.GetBytes(text ?? "");
            Marshal.Copy(bytes, 0, buffer + offset, Math.Min(bytes.Length, NameBytes - 2));
        }
    }
}
