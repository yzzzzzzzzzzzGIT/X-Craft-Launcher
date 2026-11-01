using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace XCraft.Core
{
    public class ExportOptions
    {
        public bool IncludeMods = true;
        public bool IncludeConfig = true;
        public bool IncludeSaves;
        public bool IncludeResourcePacks;
        public bool IncludeShaderPacks;
        public bool IncludeScreenshots;
        public bool IncludeLogs;
        public bool IncludeOptions = true;

        public string Text
        {
            get
            {
                var parts = new List<string>();
                if (IncludeMods) parts.Add("mods");
                if (IncludeConfig) parts.Add("config");
                if (IncludeOptions) parts.Add("options.txt");
                if (IncludeSaves) parts.Add("存档");
                if (IncludeResourcePacks) parts.Add("资源包");
                if (IncludeShaderPacks) parts.Add("光影");
                if (IncludeScreenshots) parts.Add("截图");
                if (IncludeLogs) parts.Add("日志");
                return string.Join(" + ", parts);
            }
        }
    }

    public class ExportResult
    {
        public string Path { get; set; }
        public string VersionId { get; set; }
        public int EntryCount { get; set; }
        public long TotalBytes { get; set; }
        public int Skipped { get; set; }
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Entries = new List<string>();

        public string Text
        {
            get
            {
                string text = string.Format("已导出 {0} 个文件（{1}）→ {2}",
                    EntryCount, SizeText(TotalBytes), Path);
                if (Skipped > 0) text += "；跳过 " + Skipped + " 个";
                if (Warnings.Count > 0) text += "；" + string.Join("；", Warnings.Take(3));
                return text;
            }
        }

        public static string SizeText(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024 / 1024).ToString("F2") + " GB";
            if (bytes >= 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("F1") + " MB";
            if (bytes >= 1024) return (bytes / 1024.0).ToString("F0") + " KB";
            return bytes + " B";
        }
    }

    /// <summary>
    /// 把一个实例打成 zip：版本 json / jar + mods + config + 必要文件，
    /// 存档、资源包、光影、截图可选。包内统一放在 <c>versions/&lt;id&gt;/</c> 下，
    /// 和 PCL 的「客户端压缩包」布局一致（ModpackInstaller 能直接识别）。
    /// </summary>
    public static class InstanceExporter
    {
        private static readonly HashSet<string> AlwaysSkip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "libraries", "assets", "runtime", "logs", "crash-reports", "versions",
            ".xcl-java", "java", "cache", "downloads", "modpack"
        };

        private static readonly HashSet<string> OptionalDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "saves", "resourcepacks", "shaderpacks", "screenshots"
        };

        /// <summary>版本隔离开着就是 versions/&lt;id&gt;，否则是 .minecraft 根。</summary>
        public static string InstanceDir(string mcDir, string versionId, bool isolation)
        {
            if (isolation && !string.IsNullOrEmpty(versionId))
                return System.IO.Path.Combine(mcDir, "versions", versionId);
            return mcDir;
        }

        public static string VersionJsonPath(string mcDir, string versionId)
            => System.IO.Path.Combine(mcDir, "versions", versionId, versionId + ".json");

        public static ExportResult Export(string mcDir, string versionId, bool isolation, string zipPath,
            ExportOptions options, Action<string> log)
        {
            options = options ?? new ExportOptions();
            var result = new ExportResult { Path = zipPath, VersionId = versionId };
            if (string.IsNullOrEmpty(mcDir) || !Directory.Exists(mcDir))
                throw new DirectoryNotFoundException("游戏目录不存在：" + mcDir);

            string instanceDir = InstanceDir(mcDir, versionId, isolation);
            if (!Directory.Exists(instanceDir))
                throw new DirectoryNotFoundException("实例目录不存在：" + instanceDir);

            string jsonPath = VersionJsonPath(mcDir, versionId);
            if (!File.Exists(jsonPath))
                result.Warnings.Add("缺少版本 json：" + jsonPath);

            string dir = System.IO.Path.GetDirectoryName(zipPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(zipPath)) File.Delete(zipPath);

            string prefix = "versions/" + versionId + "/";
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                AddFile(zip, jsonPath, prefix + versionId + ".json", result);
                AddFile(zip, System.IO.Path.Combine(mcDir, "versions", versionId, versionId + ".jar"),
                    prefix + versionId + ".jar", result);

                foreach (string sub in options.IncludeMods ? new[] { "mods" } : new string[0])
                    AddDir(zip, System.IO.Path.Combine(instanceDir, sub), prefix + sub, result, options);
                foreach (string sub in options.IncludeConfig ? new[] { "config", "defaultconfigs", "scripts", "kubejs" }
                                                             : new string[0])
                    AddDir(zip, System.IO.Path.Combine(instanceDir, sub), prefix + sub, result, options);

                if (options.IncludeSaves)
                    AddDir(zip, System.IO.Path.Combine(instanceDir, "saves"), prefix + "saves", result, options);
                if (options.IncludeResourcePacks)
                    AddDir(zip, System.IO.Path.Combine(instanceDir, "resourcepacks"), prefix + "resourcepacks", result, options);
                if (options.IncludeShaderPacks)
                    AddDir(zip, System.IO.Path.Combine(instanceDir, "shaderpacks"), prefix + "shaderpacks", result, options);
                if (options.IncludeScreenshots)
                    AddDir(zip, System.IO.Path.Combine(instanceDir, "screenshots"), prefix + "screenshots", result, options);
                if (options.IncludeLogs)
                    AddDir(zip, System.IO.Path.Combine(instanceDir, "logs"), prefix + "logs", result, options);

                if (options.IncludeOptions)
                {
                    AddFile(zip, System.IO.Path.Combine(instanceDir, "options.txt"), prefix + "options.txt", result);
                    AddFile(zip, System.IO.Path.Combine(instanceDir, "servers.dat"), prefix + "servers.dat", result);
                }

                string manifest = BuildManifest(mcDir, versionId, instanceDir, options, result);
                var entry = zip.CreateEntry("xcraft-export.json", CompressionLevel.Optimal);
                using (Stream stream = entry.Open())
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    writer.Write(manifest);
                result.EntryCount++;
            }

            var info = new FileInfo(zipPath);
            result.TotalBytes = info.Exists ? info.Length : result.TotalBytes;
            log?.Invoke(result.Text);
            return result;
        }

        /// <summary>实例的加载器信息：从版本 json 的 libraries 里认 fabric / forge / neoforge / quilt。</summary>
        public static string DescribeLoader(string mcDir, string versionId, out string loaderVersion,
            out string gameVersion)
        {
            loaderVersion = null;
            gameVersion = versionId;
            string jsonPath = VersionJsonPath(mcDir, versionId);
            if (!File.Exists(jsonPath)) return null;

            try
            {
                var node = Json.ParseFile(jsonPath);
                string inherits = Json.GetStr(node, "inheritsFrom");
                if (!string.IsNullOrEmpty(inherits)) gameVersion = inherits;

                var libs = Json.GetArr(node, "libraries");
                if (libs != null)
                {
                    foreach (object raw in libs)
                    {
                        string name = Json.GetStr(Json.Obj(raw), "name") ?? "";
                        if (name.IndexOf("fabric-loader", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            loaderVersion = name.Split(':').LastOrDefault();
                            return "Fabric";
                        }
                        if (name.IndexOf("quilt-loader", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            loaderVersion = name.Split(':').LastOrDefault();
                            return "Quilt";
                        }
                        if (name.IndexOf("neoforge", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            loaderVersion = name.Split(':').LastOrDefault();
                            return "NeoForge";
                        }
                        if (name.IndexOf("net.minecraftforge:forge", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("net.minecraftforge:fmlloader", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            loaderVersion = name.Split(':').LastOrDefault();
                            return "Forge";
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static string BuildManifest(string mcDir, string versionId, string instanceDir,
            ExportOptions options, ExportResult result)
        {
            string loaderVersion;
            string gameVersion;
            string loader = DescribeLoader(mcDir, versionId, out loaderVersion, out gameVersion);

            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"launcher\": \"XCraftLauncher\",\n");
            sb.Append("  \"formatVersion\": 1,\n");
            sb.Append("  \"versionId\": ").Append(Quote(versionId)).Append(",\n");
            sb.Append("  \"gameVersion\": ").Append(Quote(gameVersion ?? versionId)).Append(",\n");
            sb.Append("  \"loader\": ").Append(Quote(loader ?? "vanilla")).Append(",\n");
            sb.Append("  \"loaderVersion\": ").Append(Quote(loaderVersion)).Append(",\n");
            sb.Append("  \"exportedAt\": ").Append(Quote(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))).Append(",\n");
            sb.Append("  \"includes\": ").Append(Quote(options.Text)).Append(",\n");
            sb.Append("  \"modCount\": ").Append(CountMods(instanceDir)).Append(",\n");
            sb.Append("  \"files\": ").Append(result.EntryCount + 1).Append('\n');
            sb.Append("}\n");
            return sb.ToString();
        }

        private static int CountMods(string instanceDir)
        {
            try
            {
                string mods = System.IO.Path.Combine(instanceDir, "mods");
                return Directory.Exists(mods) ? Directory.GetFiles(mods, "*.jar*").Length : 0;
            }
            catch
            {
                return 0;
            }
        }

        private static string Quote(string value)
        {
            if (value == null) return "null";
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private static void AddDir(ZipArchive zip, string dir, string entryPrefix, ExportResult result,
            ExportOptions options)
        {
            if (!Directory.Exists(dir)) return;
            string[] files;
            try
            {
                files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
            }
            catch
            {
                return;
            }

            foreach (string file in files)
            {
                string rel = file.Substring(dir.Length).TrimStart('\\', '/').Replace('\\', '/');
                AddFile(zip, file, entryPrefix + "/" + rel, result);
            }
        }

        private static void AddFile(ZipArchive zip, string file, string entryName, ExportResult result)
        {
            if (!File.Exists(file)) return;

            string name = entryName.Replace('\\', '/');
            while (name.Contains("//")) name = name.Replace("//", "/");

            long size;
            try
            {
                size = new FileInfo(file).Length;
            }
            catch
            {
                return;
            }

            if (size > 512L * 1024 * 1024)
            {
                result.Skipped++;
                result.Warnings.Add("跳过超大文件 " + System.IO.Path.GetFileName(file));
                return;
            }

            try
            {
                ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = File.GetLastWriteTime(file);
                using (Stream target = entry.Open())
                using (var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    source.CopyTo(target);

                result.EntryCount++;
                result.TotalBytes += size;
                if (result.Entries.Count < 200) result.Entries.Add(name);
            }
            catch (Exception ex)
            {
                result.Skipped++;
                result.Warnings.Add("打包失败 " + System.IO.Path.GetFileName(file) + "：" + ex.Message);
            }
        }

        /// <summary>自检 / 界面共用的条目枚举。</summary>
        public static List<string> ListEntries(string zipPath)
        {
            var list = new List<string>();
            using (var zip = ZipFile.OpenRead(zipPath))
                foreach (ZipArchiveEntry entry in zip.Entries)
                    list.Add(entry.FullName);
            return list;
        }
    }
}
