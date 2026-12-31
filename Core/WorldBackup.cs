using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace XCraft.Core
{
    internal static class WorldBackup
    {
        internal static bool IsWorld(string path)
        {
            return File.Exists(Path.Combine(path, "level.dat")) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        }

        internal static void Export(string world, string destination)
        {
            if (!IsWorld(world)) throw new IOException("找不到可备份的世界。");
            if (ModpackInstaller.IsInside(world, destination))
                throw new IOException("请将备份保存到世界目录之外。");

            string staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string lockPath = Path.Combine(world, "session.lock");
                using (var worldLock = File.Exists(lockPath) ? File.Open(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null)
                using (var archive = ZipFile.Open(staging, ZipArchiveMode.Create))
                {
                    string root = Path.GetFullPath(world).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    foreach (string file in WorldFiles(root))
                    {
                        string relative = file.Substring(root.Length).Replace('\\', '/');
                        archive.CreateEntryFromFile(file, relative, CompressionLevel.Fastest);
                    }
                }
                if (File.Exists(destination)) File.Replace(staging, destination, null);
                else File.Move(staging, destination);
            }
            finally
            {
                if (File.Exists(staging)) File.Delete(staging);
            }
        }

        internal static void Import(string archivePath, string savesPath, string name, CancellationToken cancellation = default)
        {
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.TrimEnd(' ', '.') != name)
                throw new ArgumentException("存档文件名无效。");

            Directory.CreateDirectory(savesPath);
            string destination = Path.Combine(savesPath, name);
            if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("已有同名存档。");

            using (var archive = ZipFile.OpenRead(archivePath))
            {
                var levels = archive.Entries.Where(entry =>
                    string.Equals(entry.Name, "level.dat", StringComparison.OrdinalIgnoreCase)).ToList();
                if (levels.Count != 1) throw new InvalidDataException("ZIP 必须包含一个 Java 版世界的 level.dat。");

                string prefix = levels[0].FullName.Substring(0, levels[0].FullName.Length - levels[0].Name.Length);
                string staging = Path.Combine(savesPath, ".xcl-world-" + Guid.NewGuid().ToString("N"));
                try
                {
                    foreach (var entry in archive.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name) &&
                        entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        string relative = entry.FullName.Substring(prefix.Length).Replace('\\', '/');
                        if (relative.Split('/').Any(part => part == "." || part == ".." || part.Length == 0 ||
                            part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.TrimEnd(' ', '.') != part) ||
                            !ModpackInstaller.IsInside(staging, Path.Combine(staging, relative)))
                            throw new InvalidDataException("压缩包内含有无效的文件路径。");
                    }
                    ModpackInstaller.ExtractPrefix(archive, prefix, staging, cancellation, null, null, overwrite: false);
                    if (!IsWorld(staging)) throw new InvalidDataException("解压后没有找到存档。");
                    cancellation.ThrowIfCancellationRequested();
                    Directory.Move(staging, destination);
                }
                finally
                {
                    if (Directory.Exists(staging)) Directory.Delete(staging, true);
                }
            }
        }

        private static IEnumerable<string> WorldFiles(string root)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(root))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    foreach (string file in WorldFiles(path)) yield return file;
                }
                else if (!string.Equals(Path.GetFileName(path), "session.lock", StringComparison.OrdinalIgnoreCase))
                    yield return path;
            }
        }
    }
}
