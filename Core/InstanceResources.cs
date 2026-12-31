using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace XCraft.Core
{
    internal static class InstanceResources
    {
        private const string DisabledFolder = ".xcraft-disabled";

        internal sealed class Entry
        {
            public string Path { get; set; }
            public string Name => System.IO.Path.GetFileName(Path);
            public bool IsDirectory { get; set; }
            public bool Enabled { get; set; } = true;
            public string SubText => Kind + " · " + (Enabled ? "已启用" : "已禁用");
            public string Kind => IsDirectory ? "文件夹" : "ZIP";
        }

        internal static List<Entry> Worlds(string instanceDir)
        {
            if (string.IsNullOrWhiteSpace(instanceDir)) return new List<Entry>();
            var saves = new DirectoryInfo(Path.Combine(instanceDir, "saves"));
            if (!saves.Exists) return new List<Entry>();

            return saves.EnumerateDirectories()
                .Where(d => NotLink(d) && HasWorldMetadata(d.FullName))
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(d => new Entry { Path = d.FullName, IsDirectory = true }).ToList();
        }

        internal static string DirectoryFor(string instanceDir, string category, Entry world)
        {
            if (string.IsNullOrEmpty(instanceDir) ||
                (category == "datapack" && (world == null || !HasWorldMetadata(world.Path)))) return null;
            return Path.Combine(category == "datapack" ? world.Path : instanceDir, ModInstaller.SubDirOf(category));
        }

        internal static List<Entry> List(string directory, string category)
        {
            if (!Directory.Exists(directory)) return new List<Entry>();
            return ListEntries(new DirectoryInfo(directory), category, true)
                .Concat(ListEntries(DisabledDirectory(directory), category, false))
                .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(item => item.Enabled).ToList();
        }

        private static IEnumerable<Entry> ListEntries(DirectoryInfo directory, string category, bool enabled)
        {
            if (!directory.Exists || !NotLink(directory) || !NotLink(directory.Parent))
                return Enumerable.Empty<Entry>();
            return directory.EnumerateFileSystemInfos()
                .Where(item => NotLink(item))
                .Where(item => item is DirectoryInfo folder
                    ? IsUnpackedResource(folder, category)
                    : string.Equals(item.Extension, ".zip", StringComparison.OrdinalIgnoreCase))
                .Select(item => new Entry { Path = item.FullName, IsDirectory = item is DirectoryInfo, Enabled = enabled });
        }

        private static DirectoryInfo DisabledDirectory(string directory)
        {
            var active = new DirectoryInfo(directory);
            return new DirectoryInfo(Path.Combine(active.Parent.FullName, DisabledFolder, active.Name));
        }

        internal static void SetEnabled(string directory, Entry entry, bool enabled)
        {
            if (entry.Enabled == enabled) return;
            var disabled = DisabledDirectory(directory);
            if ((disabled.Parent.Exists && !NotLink(disabled.Parent)) || (disabled.Exists && !NotLink(disabled)))
                throw new IOException("无法使用链接目录存放已禁用的资源。");
            disabled.Create();
            string destination = Path.Combine(enabled ? directory : disabled.FullName, entry.Name);
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("目标目录已有同名资源。");
            if (entry.IsDirectory) Directory.Move(entry.Path, destination);
            else File.Move(entry.Path, destination);
        }

        internal static void ImportZip(string source, string directory, string category)
        {
            if (category == "datapack" && !HasWorldMetadata(Path.GetDirectoryName(directory)))
                throw new IOException("目标存档已不存在。");
            string filename = Path.GetFileName(source);
            using (var archive = ZipFile.OpenRead(source))
            {
                bool valid = category == "shader"
                    ? archive.Entries.Any(entry => entry.FullName.StartsWith("shaders/", StringComparison.Ordinal) && entry.Name.Length > 0)
                    : archive.GetEntry("pack.mcmeta") != null;
                if (!valid) throw new InvalidDataException(filename + " 的 ZIP 根目录缺少 " +
                    (category == "shader" ? "shaders/" : "pack.mcmeta") + "。");
            }

            CopyArchive(source, directory, filename);
        }

        internal static void ImportMod(string source, string instanceDir)
        {
            string filename = Path.GetFileName(source);
            using (var archive = ZipFile.OpenRead(source))
                if (archive.Entries.Count == 0) throw new InvalidDataException(filename + " 的 JAR 文件没有内容。");
            CopyArchive(source, ModScanner.ModsDir(instanceDir), filename);
        }

        private static void CopyArchive(string source, string directory, string filename)
        {
            var target = new DirectoryInfo(directory);
            if ((target.Exists && !NotLink(target)) || (target.Parent.Exists && !NotLink(target.Parent)))
                throw new IOException("无法将文件安装到链接目录。");
            string destination = Path.Combine(directory, filename);
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("目标目录已有同名文件：" + filename);
            target.Create();
            string temp = Path.Combine(directory, ".import-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.Copy(source, temp);
                File.Move(temp, destination);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        private static bool NotLink(FileSystemInfo item) => (item.Attributes & FileAttributes.ReparsePoint) == 0;

        private static bool IsUnpackedResource(DirectoryInfo folder, string category)
        {
            return category == "shader"
                ? Directory.Exists(Path.Combine(folder.FullName, "shaders"))
                : File.Exists(Path.Combine(folder.FullName, "pack.mcmeta"));
        }

        private static bool HasWorldMetadata(string directory) =>
            File.Exists(Path.Combine(directory, "level.dat")) || File.Exists(Path.Combine(directory, "level.dat_old"));
    }
}
