using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace XCraft.Core
{
    /// <summary>mods/ 里的一个 jar（含 .disabled）。</summary>
    public class InstalledMod
    {
        public string FilePath { get; set; }
        public string FileName { get; set; }
        public ImageSource Icon { get; set; }
        public string Name { get; set; }
        public string ModId { get; set; }
        public string Version { get; set; }
        public string Loader { get; set; }
        public string RequiresMc { get; set; }
        public bool Enabled { get; set; }
        public long Size { get; set; }
        public string Sha1 { get; set; }
        public bool UpdateAvailable { get; set; }
        public string UpdateVersion { get; set; }
        public string UpdateFileName { get; set; }
        public string UpdateUrl { get; set; }
        public string Note { get; set; }

        public string Display => string.IsNullOrEmpty(Name) ? Path.GetFileNameWithoutExtension(FileName) : Name;

        public string SubText
        {
            get
            {
                var parts = new List<string>();
                parts.Add(Version ?? "版本未知");
                if (!string.IsNullOrEmpty(Loader)) parts.Add(Loader);
                if (!string.IsNullOrEmpty(RequiresMc)) parts.Add("MC " + RequiresMc);
                parts.Add(Enabled ? "已启用" : "已禁用");
                if (!string.IsNullOrEmpty(Note)) parts.Add(Note);
                if (UpdateAvailable) parts.Add("可更新 → " + (UpdateVersion ?? "?"));
                return string.Join(" · ", parts);
            }
        }

        public override string ToString() => Display + "（" + Version + "）";
    }

    /// <summary>从 jar 里读 fabric.mod.json / quilt.mod.json / mods.toml / mcmod.info。</summary>
    public static class ModScanner
    {
        private static readonly string[] ModDirNames = { "mods" };

        public static string ModsDir(string instanceDir) => Path.Combine(instanceDir, "mods");

        public static List<InstalledMod> Scan(string modsDir)
        {
            var list = new List<InstalledMod>();
            if (string.IsNullOrEmpty(modsDir) || !Directory.Exists(modsDir)) return list;

            string[] files;
            try
            {
                files = Directory.GetFiles(modsDir);
            }
            catch
            {
                return list;
            }

            foreach (string path in files.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(path);
                bool disabled = name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                if (disabled) name = name.Substring(0, name.Length - ".disabled".Length);
                if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;

                var mod = new InstalledMod
                {
                    FilePath = path,
                    FileName = name,
                    Enabled = !disabled,
                    Size = SafeLength(path)
                };

                try
                {
                    ReadMeta(path, mod);
                }
                catch (Exception ex)
                {
                    mod.Note = "读不到元数据（" + ex.GetType().Name + "）";
                }

                list.Add(mod);
            }
            return list;
        }

        /// <summary>读一个 jar 的模组元数据；不是模组 jar 时不报错，Name 留空。</summary>
        public static void ReadMeta(string jarPath, InstalledMod mod)
        {
            if (!ZipFileIsJar(jarPath))
            {
                mod.Note = "不是有效的 jar（打不开 zip）";
                return;
            }

            using (var zip = ZipFile.OpenRead(jarPath))
            {
                ZipArchiveEntry fabric = Find(zip, "fabric.mod.json");
                if (fabric != null)
                {
                    var root = TryParse(ReadText(fabric));
                    if (root != null)
                    {
                        mod.Loader = "Fabric";
                        mod.ModId = Json.GetStr(root, "id");
                        mod.Name = Json.GetStr(root, "name") ?? HardenName(mod.ModId);
                        mod.Version = Clean(Json.GetStr(root, "version")) ?? FallbackVersion(mod.FileName);
                        mod.RequiresMc = FirstDependency(root, "depends", "minecraft");
                        mod.Icon = ReadIcon(zip, Json.Get(root, "icon"));
                        return;
                    }
                }

                ZipArchiveEntry quilt = Find(zip, "quilt.mod.json");
                if (quilt != null)
                {
                    var root = TryParse(ReadText(quilt));
                    if (root != null)
                    {
                        mod.Loader = "Quilt";
                        mod.ModId = Json.GetStr(root, "quilt_loader.id");
                        mod.Name = Json.GetStr(root, "quilt_loader.metadata.name") ?? HardenName(mod.ModId);
                        mod.Version = Clean(Json.GetStr(root, "quilt_loader.version")) ?? FallbackVersion(mod.FileName);
                        mod.Icon = ReadIcon(zip, Json.Get(root, "quilt_loader.metadata.icon"));
                        return;
                    }
                }

                ZipArchiveEntry toml = Find(zip, "META-INF/neoforge.mods.toml") ?? Find(zip, "META-INF/mods.toml");
                if (toml != null)
                {
                    string text = ReadText(toml);
                    bool neo = toml.FullName.IndexOf("neoforge", StringComparison.OrdinalIgnoreCase) >= 0;
                    mod.Loader = neo ? "NeoForge" : "Forge";
                    mod.ModId = TomlValue(text, "modId");
                    mod.Name = TomlValue(text, "displayName") ?? HardenName(mod.ModId);
                    mod.Version = Clean(TomlValue(text, "version")) ?? FallbackVersion(mod.FileName);
                    mod.RequiresMc = TomlDependencyRange(text);
                    mod.Icon = ReadIcon(zip, TomlValue(text, "logoFile"));
                    return;
                }

                ZipArchiveEntry info = Find(zip, "mcmod.info");
                if (info != null)
                {
                    string text = ReadText(info);
                    var root = TryParse(text);
                    var first = root != null ? root : FirstArrayObject(text);
                    if (first != null)
                    {
                        mod.Loader = mod.Loader ?? "Forge";
                        mod.ModId = Json.GetStr(first, "modid");
                        mod.Name = Json.GetStr(first, "name") ?? HardenName(mod.ModId);
                        mod.Icon = ReadIcon(zip, Json.Get(first, "logoFile"));
                        mod.Version = Clean(Json.GetStr(first, "version")) ?? FallbackVersion(mod.FileName);
                        if (string.IsNullOrEmpty(mod.RequiresMc))
                            mod.RequiresMc = Clean(Json.GetStr(first, "mcversion"));
                        return;
                    }
                }

                if (Find(zip, "META-INF/MANIFEST.MF") != null && string.IsNullOrEmpty(mod.Loader))
                    mod.Loader = "jar";
            }
        }

        private static ImageSource ReadIcon(ZipArchive zip, object metadata)
        {
            string path = metadata as string;
            var sizes = Json.Obj(metadata);
            if (sizes != null)
                path = sizes.OrderBy(entry => Math.Abs(Json.Int(entry.Key, 64) - 64))
                    .Select(entry => entry.Value as string).FirstOrDefault(value => !string.IsNullOrEmpty(value));
            if (string.IsNullOrWhiteSpace(path)) return null;
            var icon = Find(zip, path.Trim().TrimStart('/'));
            if (icon == null || icon.Length > 1024 * 1024) return null;
            try
            {
                using (var stream = icon.Open())
                using (var data = new MemoryStream())
                {
                    stream.CopyTo(data);
                    data.Position = 0;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.StreamSource = data;
                    image.DecodePixelWidth = 64;
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is NotSupportedException)
            {
                return null;
            }
        }

        public static bool SetEnabled(InstalledMod mod, bool enable, out string newPath)
        {
            newPath = mod.FilePath;
            if (mod == null || string.IsNullOrEmpty(mod.FilePath)) return false;
            if (mod.Enabled == enable) return true;

            try
            {
                if (enable)
                {
                    if (!mod.FilePath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) return false;
                    string target = mod.FilePath.Substring(0, mod.FilePath.Length - ".disabled".Length);
                    if (File.Exists(target)) return false;
                    File.Move(mod.FilePath, target);
                    newPath = target;
                }
                else
                {
                    string target = mod.FilePath + ".disabled";
                    if (File.Exists(target)) return false;
                    File.Move(mod.FilePath, target);
                    newPath = target;
                }
                mod.FilePath = newPath;
                mod.Enabled = enable;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool Delete(InstalledMod mod)
        {
            if (mod == null || string.IsNullOrEmpty(mod.FilePath)) return false;
            try
            {
                if (File.Exists(mod.FilePath)) File.Delete(mod.FilePath);
                return !File.Exists(mod.FilePath);
            }
            catch
            {
                return false;
            }
        }

        // ------------------------------------------------------------ 更新检查

        public class UpdateSummary
        {
            public int Checked;
            public int Identified;
            public int Updated;
            public int Unknown;
            public readonly List<string> Lines = new List<string>();
            public string Text => string.Format("检查 {0} 个，识别 {1} 个，可更新 {2} 个，未收录 {3} 个",
                Checked, Identified, Updated, Unknown);
        }

        /// <summary>用 Modrinth 的 sha1 反查项目，再按游戏版本 / 加载器取最新版比对。</summary>
        public static UpdateSummary CheckUpdates(IList<InstalledMod> mods, string gameVersion, string loader,
            Action<string> log)
        {
            var summary = new UpdateSummary();
            if (mods == null || mods.Count == 0) return summary;

            var byHash = new Dictionary<string, InstalledMod>(StringComparer.OrdinalIgnoreCase);
            foreach (InstalledMod mod in mods)
            {
                summary.Checked++;
                if (string.IsNullOrEmpty(mod.Sha1)) mod.Sha1 = ModpackInstaller.Sha1Of(mod.FilePath);
                if (string.IsNullOrEmpty(mod.Sha1)) continue;
                byHash[mod.Sha1] = mod;
            }
            if (byHash.Count == 0) return summary;

            Dictionary<string, ModVersion> found;
            try
            {
                found = Modrinth.VersionsByHashes(byHash.Keys.ToList());
            }
            catch (Exception ex)
            {
                log?.Invoke("Modrinth 查询失败：" + ex.Message);
                summary.Unknown = byHash.Count;
                return summary;
            }

            var projectCache = new Dictionary<string, List<ModVersion>>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in byHash)
            {
                ModVersion current;
                if (!found.TryGetValue(pair.Key, out current) || current == null)
                {
                    summary.Unknown++;
                    continue;
                }
                summary.Identified++;
                InstalledMod mod = pair.Value;
                if (string.IsNullOrEmpty(mod.Name)) mod.Name = current.Name;

                List<ModVersion> versions;
                if (!projectCache.TryGetValue(current.ProjectId ?? "", out versions))
                {
                    try
                    {
                        versions = Modrinth.ListVersions(current.ProjectId, gameVersion, loader);
                    }
                    catch
                    {
                        versions = new List<ModVersion>();
                    }
                    projectCache[current.ProjectId ?? ""] = versions;
                }

                ModVersion latest = versions.FirstOrDefault();
                if (latest == null) continue;

                bool newer = !string.Equals(latest.Id, current.Id, StringComparison.OrdinalIgnoreCase) &&
                             !string.Equals(latest.Sha1, pair.Key, StringComparison.OrdinalIgnoreCase);
                if (!newer) continue;

                mod.UpdateAvailable = true;
                mod.UpdateVersion = latest.VersionNumber ?? latest.Name;
                mod.UpdateFileName = latest.FileName;
                mod.UpdateUrl = latest.Url;
                summary.Updated++;
                summary.Lines.Add(mod.Display + "：" + (mod.Version ?? "?") + " → " + (mod.UpdateVersion ?? "?"));
                log?.Invoke(summary.Lines[summary.Lines.Count - 1]);
            }
            return summary;
        }

        /// <summary>把可更新的项按 Modrinth 的新文件覆盖下载回 mods/。</summary>
        public static async System.Threading.Tasks.Task<int> ApplyUpdatesAsync(IList<InstalledMod> mods, string modsDir,
            Action<double> progress, Action<string> log, System.Threading.CancellationToken ct)
        {
            var targets = (mods ?? new List<InstalledMod>()).Where(m => m.UpdateAvailable && !string.IsNullOrEmpty(m.UpdateUrl)).ToList();
            int done = 0;
            foreach (InstalledMod mod in targets)
            {
                ct.ThrowIfCancellationRequested();
                string name = string.IsNullOrEmpty(mod.UpdateFileName) ? mod.FileName : mod.UpdateFileName;
                string dest = Path.Combine(modsDir, name);
                try
                {
                    await Downloader.DownloadAsync(mod.UpdateUrl, dest + ".xcltmp", null, ct).ConfigureAwait(false);
                    if (File.Exists(dest)) File.Delete(dest);
                    File.Move(dest + ".xcltmp", dest);
                    if (!string.Equals(dest, mod.FilePath, StringComparison.OrdinalIgnoreCase) && File.Exists(mod.FilePath))
                        File.Delete(mod.FilePath);
                    mod.FilePath = dest;
                    mod.FileName = name;
                    mod.UpdateAvailable = false;
                    done++;
                    log?.Invoke("已更新 " + mod.Display + " → " + (mod.UpdateVersion ?? name));
                }
                catch (Exception ex)
                {
                    log?.Invoke("更新失败 " + mod.Display + "：" + ex.Message);
                }
                progress?.Invoke(targets.Count == 0 ? 0 : done / (double)targets.Count);
            }
            return done;
        }

        // ------------------------------------------------------------ 工具

        private static long SafeLength(string path)
        {
            try
            {
                return new FileInfo(path).Length;
            }
            catch
            {
                return 0;
            }
        }

        private static bool ZipFileIsJar(string path)        {
            try
            {
                using (ZipFile.OpenRead(path)) return true;
            }
            catch
            {
                return false;
            }
        }

        private static ZipArchiveEntry Find(ZipArchive zip, string name)
        {
            string target = name.Replace('\\', '/');
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                string full = entry.FullName.Replace('\\', '/');
                if (full.Equals(target, StringComparison.OrdinalIgnoreCase)) return entry;
                if (full.EndsWith("/" + target, StringComparison.OrdinalIgnoreCase)) return entry;
            }
            return null;
        }

        private static string ReadText(ZipArchiveEntry entry)
        {
            using (Stream stream = entry.Open())
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        private static Dictionary<string, object> TryParse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                return Json.ParseText(text);
            }
            catch
            {
                return null;
            }
        }

        private static Dictionary<string, object> FirstArrayObject(string text)
        {
            try
            {
                object[] array = Json.Arr(Json.Ser.DeserializeObject(text));
                return array != null && array.Length > 0 ? Json.Obj(array[0]) : null;
            }
            catch
            {
                return null;
            }
        }

        private static string FirstDependency(Dictionary<string, object> root, string section, string key)
        {
            var deps = Json.GetObj(root, section);
            return deps == null ? null : Clean(Json.GetStr(deps, key));
        }

        private static string TomlValue(string text, string key)
        {
            if (string.IsNullOrEmpty(text)) return null;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("#", StringComparison.Ordinal)) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                if (!line.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                string value = line.Substring(eq + 1).Trim().Trim(',').Trim();
                if (value.StartsWith("\"", StringComparison.Ordinal))
                {
                    int end = value.IndexOf('"', 1);
                    if (end > 0) return value.Substring(1, end - 1);
                }
                if (value.StartsWith("'", StringComparison.Ordinal))
                {
                    int end = value.IndexOf('\'', 1);
                    if (end > 0) return value.Substring(1, end - 1);
                }
                return value;
            }
            return null;
        }

        private static string TomlDependencyRange(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string[] lines = text.Split('\n');
            bool inMcBlock = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith("[[", StringComparison.Ordinal))
                {
                    inMcBlock = line.IndexOf("dependencies", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                line.IndexOf("minecraft", StringComparison.OrdinalIgnoreCase) >= 0;
                    continue;
                }
                if (!inMcBlock) continue;
                if (line.StartsWith("versionRange", StringComparison.OrdinalIgnoreCase))
                    return Clean(TomlValue(line, "versionRange"));
            }
            return Clean(TomlValue(text, "minecraft_version"));
        }

        private static string Clean(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            value = value.Trim();
            if (value.IndexOf("${", StringComparison.Ordinal) >= 0) return null;
            if (value.Equals("unknown", StringComparison.OrdinalIgnoreCase)) return null;
            return value;
        }

        private static string HardenName(string id) => string.IsNullOrEmpty(id) ? null : id;

        private static string FallbackVersion(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string[] parts = stem.Split('-', '_');
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                string part = parts[i];
                if (part.Length == 0) continue;
                if (part.Any(char.IsDigit)) return part;
            }
            return null;
        }
    }
}
