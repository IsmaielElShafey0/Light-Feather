using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Forms;

namespace LightFeather
{
    /// <summary>
    /// Keeps a Start menu shortcut to this exe, which is what makes the app show up
    /// when its name is typed into Windows Search. Follows the exe if it is moved.
    /// </summary>
    internal static class StartMenu
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr findData, uint flags);
            void GetIDList(out IntPtr idList);
            void SetIDList(IntPtr idList);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int size);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int size);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int showCommand);
            void SetShowCmd(int showCommand);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int size, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string relativePath, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        public static string ShortcutPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Light Feather.lnk"); }
        }

        /// <summary>Creates, repairs or removes the shortcut so it matches the setting.</summary>
        public static void Sync(bool wanted)
        {
            try
            {
                string link = ShortcutPath, exe = Application.ExecutablePath;
                if (!wanted)
                {
                    if (File.Exists(link)) File.Delete(link);
                    return;
                }
                string description;
                if (File.Exists(link) && string.Equals(Target(link, out description), exe, StringComparison.OrdinalIgnoreCase)
                    && description == Description) return;

                var shortcut = (IShellLinkW)new ShellLink();
                try
                {
                    shortcut.SetPath(exe);
                    shortcut.SetWorkingDirectory(Path.GetDirectoryName(exe));
                    shortcut.SetDescription(Description);
                    shortcut.SetIconLocation(exe, 0);
                    Directory.CreateDirectory(Path.GetDirectoryName(link));
                    ((IPersistFile)shortcut).Save(link, true);
                }
                finally { Marshal.ReleaseComObject(shortcut); }
            }
            catch (Exception ex) { Log.Write("Could not update the Start menu shortcut: " + ex.Message); }
        }

        const string Description = "Smart Boost: boosts each game you start and puts Windows back when it closes";

        /// <summary>The shortcut's target and its description (what Windows shows as its tip), or null.</summary>
        static string Target(string link, out string description)
        {
            description = null;
            var shortcut = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)shortcut).Load(link, 0);
                var path = new StringBuilder(520);
                shortcut.GetPath(path, path.Capacity, IntPtr.Zero, 0);
                var tip = new StringBuilder(1024);
                shortcut.GetDescription(tip, tip.Capacity);
                description = tip.ToString();
                return path.ToString();
            }
            catch { return null; }
            finally { Marshal.ReleaseComObject(shortcut); }
        }
    }
}
