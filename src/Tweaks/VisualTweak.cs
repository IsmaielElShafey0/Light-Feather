using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace LightFeather
{
    /// <summary>Desktop wallpaper, animations, transparency and the game-related registry switches.</summary>
    internal static class VisualTweak
    {
        const uint SPI_GETDESKWALLPAPER = 0x0073;
        const uint SPI_SETDESKWALLPAPER = 0x0014;
        const uint SPI_GETANIMATION = 0x0048;
        const uint SPI_SETANIMATION = 0x0049;

        // name, get action, set action — all plain on/off settings
        static readonly object[][] Effects =
        {
            new object[] { "Window content animation", 0x1042u, 0x1043u },
            new object[] { "Menu animation", 0x1002u, 0x1003u },
            new object[] { "Combo box animation", 0x1004u, 0x1005u },
            new object[] { "Smooth list scrolling", 0x1006u, 0x1007u },
            new object[] { "Selection fade", 0x1014u, 0x1015u },
            new object[] { "Tooltip animation", 0x1016u, 0x1017u },
        };

        const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        // ----- wallpaper -----

        [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDesktopWallpaper
        {
            // Only Enable is called; the other entries hold their places in the interface.
            void SetWallpaper();
            void GetWallpaper();
            void GetMonitorDevicePathAt();
            void GetMonitorDevicePathCount();
            void GetMonitorRECT();
            void SetBackgroundColor();
            void GetBackgroundColor();
            void SetPosition();
            void GetPosition();
            void SetSlideshow();
            void GetSlideshow();
            void SetSlideshowOptions();
            void GetSlideshowOptions();
            void AdvanceSlideshow();
            void GetStatus();
            void Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
        }

        [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
        class DesktopWallpaperClass { }

        static void EnableWallpaper(bool enable)
        {
            Exception error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var wallpaper = (IDesktopWallpaper)new DesktopWallpaperClass();
                    try { wallpaper.Enable(enable); }
                    finally { Marshal.ReleaseComObject(wallpaper); }
                }
                catch (Exception ex) { error = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            if (!thread.Join(8000)) throw new TimeoutException("Windows did not answer.");
            if (error != null) throw error;
        }

        /// <summary>
        /// Sets the wallpaper the classic way. Windows then tells every open window about the change and
        /// waits on each one, so this runs on its own thread: one hung app must not stall the boost.
        /// </summary>
        static bool SetWallpaperClassic(string path)
        {
            bool ok = false;
            var thread = new Thread(() => ok = Native.SpiSetString(SPI_SETDESKWALLPAPER, 0, path, Native.SPIF_SENDCHANGE)) { IsBackground = true };
            thread.Start();
            // Still running after 8 seconds: most likely still telling the apps, after the change itself.
            return !thread.Join(8000) || ok;
        }

        public static string CurrentWallpaper()
        {
            var path = new StringBuilder(520);
            return Native.SpiGetString(SPI_GETDESKWALLPAPER, (uint)path.Capacity, path, 0) ? path.ToString() : "";
        }

        public static void HideWallpaper(Snapshot snap, Action<string> log)
        {
            snap.WallpaperPath = CurrentWallpaper();
            if (string.IsNullOrEmpty(snap.WallpaperPath)) { log("Desktop has no wallpaper to remove."); return; }

            try
            {
                EnableWallpaper(false);   // keeps slideshow and picture settings intact
                snap.WallpaperMethod = "com";
            }
            catch
            {
                if (!SetWallpaperClassic(""))
                {
                    log("Could not remove the desktop wallpaper.");
                    return;
                }
                snap.WallpaperMethod = "spi";
            }
            snap.WallpaperHidden = true;
            log("Desktop wallpaper removed.");
        }

        // ----- animations and transparency -----

        public static void DisableEffects(Snapshot snap, Action<string> log)
        {
            foreach (var effect in Effects)
            {
                int value = 0;
                uint get = (uint)effect[1], set = (uint)effect[2];
                if (!Native.SpiGet(get, 0, ref value, 0) || value == 0) continue;
                if (Native.SpiSet(set, 0, IntPtr.Zero, 0))
                    snap.Effects.Add(new SavedEffect { Name = (string)effect[0], SetAction = set, Value = value });
            }

            var animation = new Native.ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf(typeof(Native.ANIMATIONINFO)) };
            if (Native.SpiAnimation(SPI_GETANIMATION, animation.cbSize, ref animation, 0) && animation.iMinAnimate != 0)
            {
                snap.MinAnimate = animation.iMinAnimate;
                animation.iMinAnimate = 0;
                Native.SpiAnimation(SPI_SETANIMATION, animation.cbSize, ref animation, 0);
            }

            RegistryTweak.Set(snap, PersonalizeKey, "EnableTransparency", 0);
            Broadcast();
            log("Animations and transparency turned off.");
        }

        public static void Restore(Snapshot snap, Action<string> log)
        {
            if (snap.WallpaperHidden)
            {
                try
                {
                    // Windows brings the picture back from its own cached copy (TranscodedWallpaper),
                    // so the path it reports afterwards may name that copy instead of the original file.
                    if (snap.WallpaperMethod == "com") EnableWallpaper(true);
                    else SetWallpaperClassic(snap.WallpaperPath);
                    log("Desktop wallpaper restored.");
                }
                catch (Exception ex) { log("Could not restore the wallpaper: " + Format.Error(ex)); }
            }

            foreach (var effect in snap.Effects)
                Native.SpiSet(effect.SetAction, 0, new IntPtr(effect.Value), 0);

            if (snap.MinAnimate > 0)
            {
                var animation = new Native.ANIMATIONINFO
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(Native.ANIMATIONINFO)),
                    iMinAnimate = snap.MinAnimate,
                };
                Native.SpiAnimation(SPI_SETANIMATION, animation.cbSize, ref animation, 0);
            }

            RegistryTweak.Restore(snap);
            if (snap.Effects.Count > 0 || snap.MinAnimate > 0 || snap.Registry.Count > 0)
            {
                Broadcast();
                log("Visual effects and game settings restored.");
            }
        }

        /// <summary>Tells running apps that settings changed, without waiting on any that are busy.</summary>
        static void Broadcast()
        {
            IntPtr result;
            Native.SendMessageTimeout(Native.HWND_BROADCAST, Native.WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", 0x2, 200, out result);
            Native.SendMessageTimeout(Native.HWND_BROADCAST, Native.WM_SETTINGCHANGE, IntPtr.Zero, "WindowMetrics", 0x2, 200, out result);
        }
    }

    /// <summary>Per-user registry switches, each remembered so it can be put back exactly.</summary>
    internal static class RegistryTweak
    {
        public static void ApplyGame(Snapshot snap, Action<string> log)
        {
            Set(snap, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1);
            Set(snap, @"Software\Microsoft\GameBar", "AllowAutoGameMode", 1);
            Set(snap, @"System\GameConfigStore", "GameDVR_Enabled", 0);
            Set(snap, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
            log("Windows Game Mode on, background recording off.");
        }

        public static void Set(Snapshot snap, string keyPath, string name, int value)
        {
            try
            {
                // The signed-in user's settings, even when another account's password elevated Light Feather.
                using (var user = UserHive.OpenWritable())
                using (var key = user.CreateSubKey(keyPath))
                {
                    object old = key.GetValue(name);
                    if (old is int && (int)old == value) return;
                    snap.Registry.Add(new SavedRegistry
                    {
                        Key = keyPath, Name = name, Existed = old is int, Value = old is int ? (int)old : 0,
                    });
                    key.SetValue(name, value, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        public static void Restore(Snapshot snap)
        {
            foreach (var saved in snap.Registry)
            {
                try
                {
                    using (var user = UserHive.OpenWritable())
                    using (var key = user.CreateSubKey(saved.Key))
                    {
                        if (saved.Existed) key.SetValue(saved.Name, saved.Value, RegistryValueKind.DWord);
                        else key.DeleteValue(saved.Name, false);
                    }
                }
                catch { }
            }
        }
    }
}
