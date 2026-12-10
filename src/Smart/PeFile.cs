using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LightFeather
{
    /// <summary>
    /// Reads a program file from disk: its subsystem, the DLLs it imports (delay-loaded ones included) and the
    /// manifest Windows reads when it starts the program. It never runs or opens the program itself, so it is safe
    /// with anti-cheat, and it reads a few kilobytes per file. A file it cannot read gives an empty result, never an
    /// exception.
    /// </summary>
    internal sealed class PeFile
    {
        public const int ConsoleSubsystem = 3;   // IMAGE_SUBSYSTEM_WINDOWS_CUI

        /// <summary>0 when the file is not a readable PE image.</summary>
        public int Subsystem;
        /// <summary>DLL names from the import and delay-import tables, compared without case.</summary>
        public readonly HashSet<string> Imports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>From <see cref="ReadManifest"/>: the manifest Windows reads when it starts the program, or null.</summary>
        public string Manifest;

        const int MaxSections = 96, MaxDescriptors = 2048, MaxName = 260, MaxManifest = 65536;
        const uint RtManifest = 24, ProcessManifest = 1;

        struct Section { public uint Va, Size, Raw; }
        Section[] sections = new Section[0];

        public static PeFile Read(string path) { return Open(path, true, false); }

        /// <summary>Only the headers and the embedded manifest, which says whether the program asks for admin rights.</summary>
        public static PeFile ReadManifest(string path) { return Open(path, false, true); }

        static PeFile Open(string path, bool imports, bool manifest)
        {
            var pe = new PeFile();
            if (string.IsNullOrEmpty(path)) return pe;
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess))
                    pe.Parse(file, imports, manifest);
            }
            // A manifest that could not be read must not look like a missing one: the file counts as unreadable.
            catch { if (manifest) pe.Subsystem = 0; }
            return pe;
        }

        void Parse(FileStream file, bool imports, bool manifest)
        {
            var dos = ReadAt(file, 0, 64);
            if (dos == null || dos[0] != 'M' || dos[1] != 'Z') return;
            long at = BitConverter.ToUInt32(dos, 0x3C);
            var head = ReadAt(file, at, 24);
            if (head == null || head[0] != 'P' || head[1] != 'E' || head[2] != 0 || head[3] != 0) return;
            int sectionCount = Math.Min((int)BitConverter.ToUInt16(head, 6), MaxSections);
            int optionalSize = BitConverter.ToUInt16(head, 20);
            var optional = ReadAt(file, at + 24, optionalSize);
            if (optional == null || optionalSize < 70) return;
            int magic = BitConverter.ToUInt16(optional, 0);
            bool plus = magic == 0x20b;
            if (!plus && magic != 0x10b) return;
            Subsystem = BitConverter.ToUInt16(optional, 68);

            ulong imageBase = plus ? BitConverter.ToUInt64(optional, 24) : BitConverter.ToUInt32(optional, 28);
            int directories = plus ? 112 : 96;
            int directoryCount = optionalSize >= directories ? (int)Math.Min(BitConverter.ToUInt32(optional, directories - 4), 16u) : 0;
            directoryCount = Math.Min(directoryCount, (optionalSize - directories) / 8);

            var table = ReadAt(file, at + 24 + optionalSize, sectionCount * 40);
            if (table == null) return;
            sections = new Section[sectionCount];
            for (int i = 0; i < sectionCount; i++)
            {
                uint virtualSize = BitConverter.ToUInt32(table, i * 40 + 8), rawSize = BitConverter.ToUInt32(table, i * 40 + 16);
                sections[i] = new Section
                {
                    Va = BitConverter.ToUInt32(table, i * 40 + 12),
                    Size = Math.Max(virtualSize, rawSize),
                    Raw = BitConverter.ToUInt32(table, i * 40 + 20),
                };
            }

            if (imports && directoryCount > 1) ReadTable(file, BitConverter.ToUInt32(optional, directories + 1 * 8), 20, 12, false, 0);
            if (imports && directoryCount > 13) ReadTable(file, BitConverter.ToUInt32(optional, directories + 13 * 8), 32, 4, true, imageBase);
            if (manifest && directoryCount > 2) Manifest = FindManifest(file, BitConverter.ToUInt32(optional, directories + 2 * 8));
        }

        /// <summary>
        /// Follows the resource tree to the manifest Windows reads when it starts a program: type 24, ID 1, its first
        /// language. Null when there is none or the tree is damaged.
        /// </summary>
        string FindManifest(FileStream file, uint rva)
        {
            long root = ToOffset(rva);
            if (rva == 0 || root < 0) return null;
            uint at = 0;   // the current directory, from the start of the tree
            for (int level = 0; level < 3; level++)
            {
                var directory = ReadAt(file, root + at, 16);
                if (directory == null) return null;
                int named = BitConverter.ToUInt16(directory, 12);
                int count = Math.Min(named + BitConverter.ToUInt16(directory, 14), MaxDescriptors);
                uint want = level == 0 ? RtManifest : ProcessManifest, next = 0;
                bool found = false;
                // Entries with names come before entries with IDs; a language is the first entry of any kind.
                for (int i = level == 2 ? 0 : named; i < count && !found; i++)
                {
                    var entry = ReadAt(file, root + at + 16 + i * 8L, 8);
                    if (entry == null) return null;
                    if (level < 2 && BitConverter.ToUInt32(entry, 0) != want) continue;
                    next = BitConverter.ToUInt32(entry, 4);
                    found = true;
                }
                // A type and an ID lead to a directory, a language to the data.
                if (!found || ((next & 0x80000000) != 0) != (level < 2)) return null;
                at = next & 0x7FFFFFFF;
            }
            var data = ReadAt(file, root + at, 16);
            if (data == null) return null;
            uint size = BitConverter.ToUInt32(data, 4);
            long offset = ToOffset(BitConverter.ToUInt32(data, 0));
            if (size == 0 || size > MaxManifest || offset < 0) return null;
            var bytes = ReadAt(file, offset, (int)size);
            if (bytes == null) return null;
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 2 && bytes[0] != 0 && bytes[1] == 0) return Encoding.Unicode.GetString(bytes);
            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>Walks an import (20-byte) or delay-import (32-byte) descriptor table until its empty entry.</summary>
        void ReadTable(FileStream file, uint rva, int entrySize, int nameAt, bool delayed, ulong imageBase)
        {
            long offset = ToOffset(rva);
            if (rva == 0 || offset < 0) return;
            for (int i = 0; i < MaxDescriptors; i++)
            {
                var entry = ReadAt(file, offset + (long)i * entrySize, entrySize);
                if (entry == null) return;
                ulong name = BitConverter.ToUInt32(entry, nameAt);
                if (name == 0) return;
                // Delay-import tables from old linkers hold addresses, not RVAs (attribute bit 0 clear).
                if (delayed && (BitConverter.ToUInt32(entry, 0) & 1) == 0) name = name >= imageBase ? name - imageBase : 0;
                string dll = ReadName(file, (uint)name);
                if (!string.IsNullOrEmpty(dll)) Imports.Add(dll);
            }
        }

        string ReadName(FileStream file, uint rva)
        {
            long offset = ToOffset(rva);
            if (rva == 0 || offset < 0 || offset >= file.Length) return null;
            var bytes = ReadAt(file, offset, (int)Math.Min(MaxName, file.Length - offset));
            if (bytes == null) return null;
            int end = Array.IndexOf(bytes, (byte)0);
            if (end <= 0) return null;
            for (int i = 0; i < end; i++) if (bytes[i] < 0x20 || bytes[i] > 0x7e) return null;
            return Encoding.ASCII.GetString(bytes, 0, end);
        }

        long ToOffset(uint rva)
        {
            foreach (var s in sections)
                if (rva >= s.Va && rva - s.Va < s.Size) return (long)s.Raw + (rva - s.Va);
            return -1;
        }

        static byte[] ReadAt(FileStream file, long offset, int count)
        {
            if (offset < 0 || count <= 0 || offset + count > file.Length) return null;
            var buffer = new byte[count];
            file.Position = offset;
            int done = 0;
            while (done < count)
            {
                int read = file.Read(buffer, done, count - done);
                if (read <= 0) return null;
                done += read;
            }
            return buffer;
        }
    }

    /// <summary>The graphics APIs a game can use, guessed from the imports of its exe and of the DLLs next to it.</summary>
    [Flags]
    internal enum GraphicsApi { None = 0, D3D9 = 1, Dxgi = 2, D3D10 = 4, D3D11 = 8, D3D12 = 16, Vulkan = 32, OpenGL = 64 }

    internal static class GraphicsApis
    {
        static readonly Dictionary<string, GraphicsApi> ByDll = new Dictionary<string, GraphicsApi>(StringComparer.OrdinalIgnoreCase)
        {
            { "d3d9.dll", GraphicsApi.D3D9 }, { "dxgi.dll", GraphicsApi.Dxgi },
            { "d3d10.dll", GraphicsApi.D3D10 }, { "d3d10_1.dll", GraphicsApi.D3D10 }, { "d3d11.dll", GraphicsApi.D3D11 },
            { "d3d12.dll", GraphicsApi.D3D12 }, { "vulkan-1.dll", GraphicsApi.Vulkan }, { "opengl32.dll", GraphicsApi.OpenGL },
        };

        const int MaxDlls = 300;

        /// <summary>
        /// Reads the exe and the DLLs in its folder (engines often keep the renderer in a DLL, such as UnityPlayer.dll
        /// or Source 2's rendersystemdx11.dll). A game that loads its renderer by name at run time shows nothing here.
        /// </summary>
        public static GraphicsApi Guess(string exePath)
        {
            var found = GraphicsApi.None;
            if (string.IsNullOrEmpty(exePath)) return found;
            found |= Of(exePath);
            try
            {
                string folder = Path.GetDirectoryName(exePath);
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(windows)
                    || (folder.TrimEnd('\\') + "\\").StartsWith(windows.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return found;
                int n = 0;
                foreach (var dll in Directory.EnumerateFiles(folder, "*.dll"))
                {
                    if (++n > MaxDlls) break;
                    // Unity loads its renderer at run time; DirectX 11 is its default on Windows.
                    if (string.Equals(Path.GetFileName(dll), "UnityPlayer.dll", StringComparison.OrdinalIgnoreCase)) found |= GraphicsApi.D3D11;
                    found |= Of(dll);
                }
            }
            catch { }
            return found;
        }

        /// <summary>
        /// Windows' optimizations for windowed games upgrade DirectX 10 and 11 games from blt to flip presentation.
        /// DirectX 12 swap chains are flip already, so DXGI on its own counts only without DirectX 12.
        /// </summary>
        public static bool WindowedOptimizationsApply(GraphicsApi api)
        {
            return (api & (GraphicsApi.D3D10 | GraphicsApi.D3D11)) != 0
                || ((api & GraphicsApi.Dxgi) != 0 && (api & GraphicsApi.D3D12) == 0);
        }

        public static string Describe(GraphicsApi api)
        {
            if (api == GraphicsApi.None) return "unknown";
            var names = new List<string>();
            if ((api & GraphicsApi.D3D12) != 0) names.Add("DirectX 12");
            if ((api & GraphicsApi.D3D11) != 0) names.Add("DirectX 11");
            if ((api & GraphicsApi.D3D10) != 0) names.Add("DirectX 10");
            if ((api & GraphicsApi.D3D9) != 0) names.Add("DirectX 9");
            if ((api & GraphicsApi.Vulkan) != 0) names.Add("Vulkan");
            if ((api & GraphicsApi.OpenGL) != 0) names.Add("OpenGL");
            if (names.Count == 0) names.Add("DXGI");
            return string.Join(", ", names);
        }

        static GraphicsApi Of(string file)
        {
            var api = GraphicsApi.None;
            foreach (var dll in PeFile.Read(file).Imports)
            {
                GraphicsApi one;
                if (ByDll.TryGetValue(dll, out one)) api |= one;
            }
            return api;
        }
    }
}
