using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace XCraft.Core
{
    public enum PackFormat
    {
        Zip,
        Mrpack,
        CurseForgeZip
    }

    /// <summary>单个 mod 文件的反查结果。</summary>
    public class PackFileLink
    {
        public string RelPath;
        public string FullPath;
        public string Sha1;
        public string Sha512;
        public uint Fingerprint;
        public long Size;
        public bool Linked;
        public int ProjectId;
        public int FileId;
        public string Url;
        public string FileName;

        public string DisplayName => string.IsNullOrEmpty(FileName) ? RelPath : FileName;
    }

    public class CurseForgeMatch
    {
        public int ProjectId;
        public int FileId;
        public string FileName;
    }

    public class PackExportResult
    {
        public string Path;
        public PackFormat Format;
        public string VersionId;
        public string GameVersion;
        public string LoaderKey;
        public string LoaderVersion;
        public int Linked;
        public int Overrides;
        public int Entries;
        public long Bytes;
        public readonly List<PackFileLink> Files = new List<PackFileLink>();
        public readonly List<string> Warnings = new List<string>();

        public string FormatName
        {
            get
            {
                switch (Format)
                {
                    case PackFormat.Mrpack: return "Modrinth .mrpack";
                    case PackFormat.CurseForgeZip: return "CurseForge zip";
                    default: return "整包 zip";
                }
            }
        }

        public string Text
        {
            get
            {
                string text = string.Format("已导出 {0}（{1}）：{2} 个文件反查到远端，{3} 个进 overrides",
                    FormatName, ExportResult.SizeText(Bytes), Linked, Overrides);
                if (Warnings.Count > 0) text += "；" + Warnings[0];
                return text;
            }
        }
    }

    /// <summary>
    /// 整合包导出：整包 zip / Modrinth .mrpack / CurseForge zip。
    /// 反查靠 ContentIndexer：Modrinth 走 sha1 → POST /v2/version_files，CurseForge 走 murmur2 → POST /v1/fingerprints。
    /// 反查不到的文件照旧塞进 overrides/，包依然能装。
    /// </summary>
    public static class PackExporter
    {
        public const string Overrides = "overrides";
        public const string ModrinthIndex = "modrinth.index.json";
        public const string CurseManifest = "manifest.json";

        /// <summary>可注入的反查器，自检用假数据，界面用真网络。</summary>
        public class Resolvers
        {
            public Func<IList<string>, Dictionary<string, ModVersion>> ModrinthBySha1;
            public Func<IList<uint>, Dictionary<uint, CurseForgeMatch>> CurseForgeByFingerprint;
        }

        public static Resolvers DefaultResolvers(string cfApiKey)
        {
            return new Resolvers
            {
                ModrinthBySha1 = hashes => Modrinth.VersionsByHashes(hashes),
                CurseForgeByFingerprint = hashes =>
                {
                    if (!CurseForge.CanAccess(cfApiKey)) return new Dictionary<uint, CurseForgeMatch>();
                    return CurseForge.LookupFingerprints(cfApiKey, hashes);
                }
            };
        }

        public static PackExportResult Export(string mcDir, string versionId, bool isolation, string outPath,
            PackFormat format, ExportOptions options, string cfApiKey, Action<string> log)
        {
            return Export(mcDir, versionId, isolation, outPath, format, options,
                DefaultResolvers(cfApiKey), log);
        }

        public static PackExportResult Export(string mcDir, string versionId, bool isolation, string outPath,
            PackFormat format, ExportOptions options, Resolvers resolvers, Action<string> log)
        {
            options = options ?? new ExportOptions();
            resolvers = resolvers ?? new Resolvers();

            if (string.IsNullOrEmpty(mcDir) || !Directory.Exists(mcDir))
                throw new DirectoryNotFoundException("游戏目录不存在：" + mcDir);

            string instanceDir = InstanceExporter.InstanceDir(mcDir, versionId, isolation);
            if (!Directory.Exists(instanceDir))
                throw new DirectoryNotFoundException("实例目录不存在：" + instanceDir);

            string loaderVersion;
            string gameVersion;
            string loader = InstanceExporter.DescribeLoader(mcDir, versionId, out loaderVersion, out gameVersion);
            if (string.IsNullOrEmpty(gameVersion)) gameVersion = versionId;

            var result = new PackExportResult
            {
                Path = outPath,
                Format = format,
                VersionId = versionId,
                GameVersion = gameVersion,
                LoaderKey = LoaderKeyOf(loader),
                LoaderVersion = loaderVersion
            };

            string dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(outPath)) File.Delete(outPath);
            log?.Invoke("收集 " + instanceDir + " 里的文件…");

            // 1. mods：算哈希，反查
            var mods = new List<PackFileLink>();
            string modsDir = Path.Combine(instanceDir, "mods");
            if (options.IncludeMods && Directory.Exists(modsDir))
            {
                foreach (string file in SafeFiles(modsDir))
                {
                    var link = new PackFileLink
                    {
                        FullPath = file,
                        RelPath = "mods/" + Path.GetFileName(file),
                        Size = new FileInfo(file).Length
                    };
                    try
                    {
                        link.Sha1 = Sha1Of(file);
                        if (format == PackFormat.Mrpack) link.Sha512 = Sha512Of(file);
                        if (format == PackFormat.CurseForgeZip) link.Fingerprint = Fingerprint(file);
                    }
                    catch (Exception ex)
                    {
                        result.Warnings.Add("哈希失败 " + Path.GetFileName(file) + "：" + ex.Message);
                        link = null;
                    }
                    if (link != null) mods.Add(link);
                }
            }

            // 2. 反查
            if (format == PackFormat.Mrpack && mods.Count > 0)
                LinkModrinth(mods, resolvers, result, log);
            else if (format == PackFormat.CurseForgeZip && mods.Count > 0)
                LinkCurseForge(mods, resolvers, result, log);

            result.Linked = mods.Count(m => m.Linked);
            result.Overrides = mods.Count(m => !m.Linked);
            result.Files.AddRange(mods);

            // 3. 打包
            log?.Invoke(format == PackFormat.Zip ? "写入整包 zip…" : "写入 " + result.FormatName + "…");
            using (var zip = ZipFile.Open(outPath, ZipArchiveMode.Create))
            {
                if (format == PackFormat.Zip)
                {
                    WritePlain(zip, mcDir, instanceDir, versionId, options, result);
                }
                else
                {
                    WriteOverrides(zip, instanceDir, options, mods, result);
                    if (format == PackFormat.Mrpack)
                        WriteText(zip, ModrinthIndex, BuildModrinthIndex(versionId, gameVersion, result, mods, options), result);
                    else
                        WriteText(zip, CurseManifest, BuildCurseManifest(versionId, gameVersion, result, mods, options), result);
                }
            }

            var info = new FileInfo(outPath);
            result.Bytes = info.Exists ? info.Length : 0;
            log?.Invoke(result.Text);
            return result;
        }

        private static void LinkModrinth(List<PackFileLink> mods, Resolvers resolvers, PackExportResult result,
            Action<string> log)
        {
            if (resolvers?.ModrinthBySha1 == null) return;
            var hashes = mods.Select(m => m.Sha1).Where(h => !string.IsNullOrEmpty(h)).Distinct().ToList();
            if (hashes.Count == 0) return;
            try
            {
                log?.Invoke("Modrinth 反查 " + hashes.Count + " 个 sha1…");
                var map = resolvers.ModrinthBySha1(hashes) ?? new Dictionary<string, ModVersion>();
                foreach (var mod in mods)
                {
                    ModVersion version;
                    if (mod.Sha1 == null || !map.TryGetValue(mod.Sha1, out version) || version == null) continue;
                    mod.Linked = true;
                    mod.Url = version.Url;
                    mod.FileName = string.IsNullOrEmpty(version.FileName) ? mod.DisplayName : version.FileName;
                    mod.ProjectId = 0;
                }
                int missing = mods.Count(m => !m.Linked);
                if (missing > 0)
                    result.Warnings.Add("Modrinth 上有 " + missing + " 个文件查不到来源，已放进 overrides/");
            }
            catch (Exception ex)
            {
                result.Warnings.Add("Modrinth 反查失败（" + ex.Message + "），全部文件进 overrides");
            }
        }

        private static void LinkCurseForge(List<PackFileLink> mods, Resolvers resolvers, PackExportResult result,
            Action<string> log)
        {
            if (resolvers?.CurseForgeByFingerprint == null) return;
            var hashes = mods.Select(m => m.Fingerprint).Where(f => f != 0).Distinct().ToList();
            if (hashes.Count == 0) return;
            try
            {
                log?.Invoke("CurseForge 反查 " + hashes.Count + " 个指纹…");
                var map = resolvers.CurseForgeByFingerprint(hashes) ?? new Dictionary<uint, CurseForgeMatch>();
                foreach (var mod in mods)
                {
                    CurseForgeMatch match;
                    if (!map.TryGetValue(mod.Fingerprint, out match) || match == null) continue;
                    mod.Linked = true;
                    mod.ProjectId = match.ProjectId;
                    mod.FileId = match.FileId;
                    if (!string.IsNullOrEmpty(match.FileName)) mod.FileName = match.FileName;
                }
                int missing = mods.Count(m => !m.Linked);
                if (missing > 0)
                    result.Warnings.Add("CurseForge 上有 " + missing + " 个文件查不到来源，已放进 overrides/");
            }
            catch (Exception ex)
            {
                result.Warnings.Add("CurseForge 反查失败（" + ex.Message + "），全部文件进 overrides");
            }
        }

        public static string LoaderKeyOf(string loader)
        {
            switch ((loader ?? "").ToLowerInvariant())
            {
                case "fabric": return "fabric-loader";
                case "quilt": return "quilt-loader";
                case "forge": return "forge";
                case "neoforge": return "neoforge";
                default: return null;
            }
        }

        public static string BuildModrinthIndex(string versionId, string gameVersion, PackExportResult result,
            IList<PackFileLink> mods, ExportOptions options = null)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"game\": \"minecraft\",\n");
            sb.Append("  \"formatVersion\": 1,\n");
            sb.Append("  \"versionId\": ").Append(Quote(string.IsNullOrWhiteSpace(options?.PackVersion) ? versionId : options.PackVersion)).Append(",\n");
            sb.Append("  \"name\": ").Append(Quote(string.IsNullOrWhiteSpace(options?.PackName) ? versionId : options.PackName)).Append(",\n");
            sb.Append("  \"summary\": ").Append(Quote("由 X Craft Launcher 导出的 " + versionId)).Append(",\n");

            sb.Append("  \"files\": [");
            bool first = true;
            foreach (var mod in mods)
            {
                if (!mod.Linked || string.IsNullOrEmpty(mod.Url)) continue;
                sb.Append(first ? "\n" : ",\n");
                first = false;
                sb.Append("    {\n");
                sb.Append("      \"path\": ").Append(Quote(mod.RelPath)).Append(",\n");
                sb.Append("      \"hashes\": { \"sha1\": ").Append(Quote(mod.Sha1));
                if (!string.IsNullOrEmpty(mod.Sha512)) sb.Append(", \"sha512\": ").Append(Quote(mod.Sha512));
                sb.Append(" },\n");
                sb.Append("      \"downloads\": [ ").Append(Quote(mod.Url)).Append(" ],\n");
                sb.Append("      \"fileSize\": ").Append(mod.Size).Append('\n');
                sb.Append("    }");
            }
            sb.Append(first ? "],\n" : "\n  ],\n");

            sb.Append("  \"dependencies\": {");
            sb.Append(" \"minecraft\": ").Append(Quote(gameVersion));
            if (!string.IsNullOrEmpty(result.LoaderKey) && !string.IsNullOrEmpty(result.LoaderVersion))
                sb.Append(", ").Append(Quote(result.LoaderKey)).Append(": ").Append(Quote(result.LoaderVersion));
            sb.Append(" }\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        public static string BuildCurseManifest(string versionId, string gameVersion, PackExportResult result,
            IList<PackFileLink> mods, ExportOptions options = null)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"minecraft\": {\n");
            sb.Append("    \"version\": ").Append(Quote(gameVersion)).Append(",\n");
            sb.Append("    \"modLoaders\": [");
            if (!string.IsNullOrEmpty(result.LoaderKey) && !string.IsNullOrEmpty(result.LoaderVersion))
                sb.Append("{ \"id\": ").Append(Quote(result.LoaderKey + "-" + result.LoaderVersion))
                    .Append(", \"primary\": true }");
            sb.Append("]\n");
            sb.Append("  },\n");
            sb.Append("  \"manifestType\": \"minecraftModpack\",\n");
            sb.Append("  \"manifestVersion\": 1,\n");
            sb.Append("  \"name\": ").Append(Quote(string.IsNullOrWhiteSpace(options?.PackName) ? versionId : options.PackName)).Append(",\n");
            sb.Append("  \"version\": ").Append(Quote(string.IsNullOrWhiteSpace(options?.PackVersion) ? "1.0.0" : options.PackVersion)).Append(",\n");
            sb.Append("  \"author\": \"XCraftLauncher\",\n");
            sb.Append("  \"overrides\": ").Append(Quote(Overrides)).Append(",\n");
            sb.Append("  \"files\": [");
            bool first = true;
            foreach (var mod in mods)
            {
                if (!mod.Linked || mod.ProjectId == 0 || mod.FileId == 0) continue;
                sb.Append(first ? "\n" : ",\n");
                first = false;
                sb.Append("    { \"projectID\": ").Append(mod.ProjectId)
                    .Append(", \"fileID\": ").Append(mod.FileId)
                    .Append(", \"required\": true }");
            }
            sb.Append(first ? "]\n" : "\n  ]\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        private static void WritePlain(ZipArchive zip, string mcDir, string instanceDir, string versionId,
            ExportOptions options, PackExportResult result)
        {
            string prefix = "versions/" + versionId + "/";
            string json = InstanceExporter.VersionJsonPath(mcDir, versionId);
            AddFile(zip, json, prefix + versionId + ".json", result);
            AddFile(zip, Path.Combine(mcDir, "versions", versionId, versionId + ".jar"),
                prefix + versionId + ".jar", result);
            AddDir(zip, Path.Combine(instanceDir, "mods"), prefix + "mods", result);
            if (options.IncludeConfig)
                foreach (string sub in new[] { "config", "defaultconfigs", "scripts", "kubejs" })
                    AddDir(zip, Path.Combine(instanceDir, sub), prefix + sub, result);
            if (options.IncludeSaves) AddDir(zip, Path.Combine(instanceDir, "saves"), prefix + "saves", result);
            if (options.IncludeResourcePacks)
                AddDir(zip, Path.Combine(instanceDir, "resourcepacks"), prefix + "resourcepacks", result);
            if (options.IncludeShaderPacks)
                AddDir(zip, Path.Combine(instanceDir, "shaderpacks"), prefix + "shaderpacks", result);
            if (options.IncludeScreenshots)
                AddDir(zip, Path.Combine(instanceDir, "screenshots"), prefix + "screenshots", result);
            if (options.IncludeLogs) AddDir(zip, Path.Combine(instanceDir, "logs"), prefix + "logs", result);
            if (options.IncludeOptions)
            {
                AddFile(zip, Path.Combine(instanceDir, "options.txt"), prefix + "options.txt", result);
                AddFile(zip, Path.Combine(instanceDir, "servers.dat"), prefix + "servers.dat", result);
            }
        }

        private static void WriteOverrides(ZipArchive zip, string instanceDir, ExportOptions options,
            IList<PackFileLink> mods, PackExportResult result)
        {
            string prefix = Overrides + "/";
            foreach (var mod in mods.Where(m => !m.Linked))
                AddFile(zip, mod.FullPath, prefix + mod.RelPath, result);

            if (options.IncludeConfig)
                foreach (string sub in new[] { "config", "defaultconfigs", "scripts", "kubejs" })
                    AddDir(zip, Path.Combine(instanceDir, sub), prefix + sub, result);
            if (options.IncludeSaves) AddDir(zip, Path.Combine(instanceDir, "saves"), prefix + "saves", result);
            if (options.IncludeResourcePacks)
                AddDir(zip, Path.Combine(instanceDir, "resourcepacks"), prefix + "resourcepacks", result);
            if (options.IncludeShaderPacks)
                AddDir(zip, Path.Combine(instanceDir, "shaderpacks"), prefix + "shaderpacks", result);
            if (options.IncludeScreenshots)
                AddDir(zip, Path.Combine(instanceDir, "screenshots"), prefix + "screenshots", result);
            if (options.IncludeLogs) AddDir(zip, Path.Combine(instanceDir, "logs"), prefix + "logs", result);
            if (options.IncludeOptions)
            {
                AddFile(zip, Path.Combine(instanceDir, "options.txt"), prefix + "options.txt", result);
                AddFile(zip, Path.Combine(instanceDir, "servers.dat"), prefix + "servers.dat", result);
            }
        }

        private static IEnumerable<string> SafeFiles(string dir)
        {
            try
            {
                return Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
            }
            catch
            {
                return new string[0];
            }
        }

        private static void AddDir(ZipArchive zip, string dir, string entryPrefix, PackExportResult result)
        {
            if (!Directory.Exists(dir)) return;
            foreach (string file in SafeFiles(dir))
            {
                string rel = file.Substring(dir.Length).TrimStart('\\', '/').Replace('\\', '/');
                AddFile(zip, file, entryPrefix + "/" + rel, result);
            }
        }

        private static void AddFile(ZipArchive zip, string file, string entryName, PackExportResult result)
        {
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) return;
            string name = entryName.Replace('\\', '/');
            while (name.Contains("//")) name = name.Replace("//", "/");
            try
            {
                ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = File.GetLastWriteTime(file);
                using (Stream target = entry.Open())
                using (var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    source.CopyTo(target);
                result.Entries++;
            }
            catch (Exception ex)
            {
                result.Warnings.Add("打包失败 " + Path.GetFileName(file) + "：" + ex.Message);
            }
        }

        private static void WriteText(ZipArchive zip, string entryName, string text, PackExportResult result)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (Stream stream = entry.Open())
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                writer.Write(text);
            result.Entries++;
        }

        // ------------------------------------------------------------ 哈希

        public static string Sha1Of(string file)
        {
            using (var sha = SHA1.Create())
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                return ToHex(sha.ComputeHash(stream));
        }

        public static string Sha512Of(string file)
        {
            using (var sha = SHA512.Create())
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                return ToHex(sha.ComputeHash(stream));
        }

        /// <summary>CurseForge 指纹：去掉 9/10/13/32 四个字节后算 murmur2（seed 1）。</summary>
        public static uint Fingerprint(string file)
        {
            byte[] raw = File.ReadAllBytes(file);
            var filtered = new List<byte>(raw.Length);
            foreach (byte b in raw)
                if (b != 9 && b != 10 && b != 13 && b != 32) filtered.Add(b);
            return Murmur2(filtered.ToArray());
        }

        public static uint FingerprintOf(byte[] raw)
        {
            var filtered = new List<byte>(raw.Length);
            foreach (byte b in raw)
                if (b != 9 && b != 10 && b != 13 && b != 32) filtered.Add(b);
            return Murmur2(filtered.ToArray());
        }

        public static uint Murmur2(byte[] data)
        {
            const uint m = 1540483477u;
            int len = data.Length;
            uint h = (uint)(1 ^ len);
            int i = 0;
            unchecked
            {
                for (; i + 4 <= len; i += 4)
                {
                    uint k = (uint)(data[i] | (data[i + 1] << 8) | (data[i + 2] << 16) | (data[i + 3] << 24));
                    k *= m;
                    k ^= k >> 24;
                    k *= m;
                    h *= m;
                    h ^= k;
                }

                switch (len - i)
                {
                    case 3:
                        h ^= (uint)(data[i] | (data[i + 1] << 8) | (data[i + 2] << 16));
                        h *= m;
                        break;
                    case 2:
                        h ^= (uint)(data[i] | (data[i + 1] << 8));
                        h *= m;
                        break;
                    case 1:
                        h ^= data[i];
                        h *= m;
                        break;
                }

                h ^= h >> 13;
                h *= m;
                h ^= h >> 15;
            }
            return h;
        }

        private static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static string Quote(string value)
        {
            if (value == null) return "null";
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
        }
    }
}
