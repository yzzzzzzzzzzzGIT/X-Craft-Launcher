using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    public enum ModpackKind
    {
        Unknown,
        Modrinth,
        CurseForge,
        Mcbbs,
        Hmcl,
        Mmc,
        PlainClient
    }

    public class ModpackFile
    {
        public string Path;
        public readonly List<string> Urls = new List<string>();
        public string Sha1;
        public long Size;
        public bool Optional;
        public int CurseForgeProjectId;
        public int CurseForgeFileId;

        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrEmpty(Path)) return Path;
                return "项目 " + CurseForgeProjectId + " / 文件 " + CurseForgeFileId;
            }
        }
    }

    /// <summary>
    /// 整合包元数据。对应 PCL 的 <c>ModModpack.ModpackInstall</c>
    /// （ModModpack.cs:719 识别、:1218 Modrinth、:888 CurseForge、:1905 客户端压缩包）。
    /// </summary>
    public class ModpackInfo
    {
        public string ArchivePath;
        public ModpackKind Kind = ModpackKind.Unknown;
        public string Name = "整合包";
        public string GameVersion;
        public LoaderKind Loader = LoaderKind.None;
        public string LoaderVersion;
        public string BaseFolder = "";
        public bool HasOverrides;
        public bool HasClientOverrides;
        public string ClientVersionId;
        public int DeclaredFiles;
        public readonly List<ModpackFile> Files = new List<ModpackFile>();
        public readonly List<string> Warnings = new List<string>();

        public string KindName
        {
            get
            {
                switch (Kind)
                {
                    case ModpackKind.Modrinth: return "Modrinth (.mrpack)";
                    case ModpackKind.CurseForge: return "CurseForge";
                    case ModpackKind.Mcbbs: return "MCBBS";
                    case ModpackKind.Hmcl: return "HMCL";
                    case ModpackKind.Mmc: return "MultiMC";
                    case ModpackKind.PlainClient: return "客户端压缩包";
                    default: return "未知";
                }
            }
        }

        public string LoaderText
        {
            get
            {
                if (Loader == LoaderKind.None) return "原版";
                string name = LoaderResolver.DisplayName(Loader);
                return string.IsNullOrEmpty(LoaderVersion) ? name : name + " " + LoaderVersion;
            }
        }

        public string Summary
        {
            get
            {
                return string.Format("{0} · {1} · 游戏 {2} · 加载器 {3} · {4} 个文件",
                    Name, KindName, GameVersion ?? "未知", LoaderText, Files.Count);
            }
        }

        public override string ToString() => Summary;
    }

    public class ModpackInstallResult
    {
        public string VersionId;
        public string InstanceDir;
        public int Files;
        public int Skipped;
        public readonly List<string> Warnings = new List<string>();
    }

    /// <summary>
    /// 整合包导入：.mrpack（Modrinth）、CurseForge zip、普通客户端压缩包。
    /// 解压 overrides → 装游戏版本（单版本合并）→ 按 modrinth.index.json 下模组 → 写版本 json。
    /// </summary>
    public static class ModpackInstaller
    {
        public const string OverridesDir = "overrides";
        public const string ClientOverridesDir = "client-overrides";

        // ------------------------------------------------------------ 识别

        /// <summary>只读分析：认出是什么格式、要装哪个游戏版本 / 加载器、有哪些文件要下。</summary>
        public static ModpackInfo Analyze(string archivePath)
        {
            if (!File.Exists(archivePath))
                throw new FileNotFoundException("找不到整合包文件：" + archivePath);
            if (!string.Equals(Path.GetExtension(archivePath), ".zip", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(Path.GetExtension(archivePath), ".mrpack", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "只支持 .zip / .mrpack（rar / 7z 请先解压再重新压成 zip）：" + Path.GetFileName(archivePath));

            var info = new ModpackInfo { ArchivePath = archivePath, Name = Path.GetFileNameWithoutExtension(archivePath) };

            using (var zip = ZipFile.OpenRead(archivePath))
            {
                var names = new HashSet<string>(zip.Entries.Select(e => e.FullName), StringComparer.OrdinalIgnoreCase);

                ZipArchiveEntry entry;
                string baseFolder;

                if (TryFind(zip, "modrinth.index.json", out entry, out baseFolder))
                {
                    info.Kind = ModpackKind.Modrinth;
                    info.BaseFolder = baseFolder;
                    ReadModrinth(info, ReadText(entry));
                }
                else if (TryFind(zip, "manifest.json", out entry, out baseFolder))
                {
                    var node = SafeParse(ReadText(entry));
                    if (node != null && Json.Get(node, "addons") != null)
                    {
                        // MMC 风格的 manifest.json
                        info.Kind = ModpackKind.Mmc;
                        info.BaseFolder = baseFolder;
                        ReadMmc(info, node);
                    }
                    else if (!string.IsNullOrEmpty(Json.GetStr(node, "minecraft.version")))
                    {
                        info.Kind = ModpackKind.CurseForge;
                        info.BaseFolder = baseFolder;
                        ReadCurseForge(info, node);
                    }
                    else
                    {
                        info.Kind = ModpackKind.Unknown;
                        info.Warnings.Add("manifest.json 里既不是 CurseForge 也不是 MultiMC 格式。");
                    }
                }
                else if (TryFind(zip, "mcbbs.packmeta", out entry, out baseFolder))
                {
                    info.Kind = ModpackKind.Mcbbs;
                    info.BaseFolder = baseFolder;
                    ReadPackMeta(info, ReadText(entry));
                }
                else if (TryFind(zip, "mmc-pack.json", out entry, out baseFolder))
                {
                    info.Kind = ModpackKind.Mmc;
                    info.BaseFolder = baseFolder;
                    ReadMmcPack(info, ReadText(entry));
                }
                else
                {
                    // 普通客户端压缩包：里面有 versions/<id>/<id>.json
                    string versionId = FindPlainClientVersion(names);
                    if (versionId != null)
                    {
                        info.Kind = ModpackKind.PlainClient;
                        info.ClientVersionId = versionId;
                        info.GameVersion = versionId;
                    }
                    else
                    {
                        info.Kind = ModpackKind.Unknown;
                        info.Warnings.Add("压缩包里既没有 modrinth.index.json / manifest.json，也没有 versions/<版本>/<版本>.json。");
                    }
                }

                if (info.Kind == ModpackKind.Modrinth || info.Kind == ModpackKind.CurseForge ||
                    info.Kind == ModpackKind.Mcbbs || info.Kind == ModpackKind.Mmc)
                {
                    // 有的打包工具不写目录项，只能靠前缀判断
                    info.HasOverrides = HasPrefix(names, info.BaseFolder + OverridesDir + "/");
                    info.HasClientOverrides = HasPrefix(names, info.BaseFolder + ClientOverridesDir + "/");
                }
            }

            return info;
        }

        private static void ReadModrinth(ModpackInfo info, string text)
        {
            var node = SafeParse(text);
            if (node == null) throw new InvalidDataException("modrinth.index.json 解析失败，整合包可能损坏。");

            string name = Json.GetStr(node, "name");
            if (!string.IsNullOrEmpty(name)) info.Name = name;

            var deps = Json.GetObj(node, "dependencies");
            info.GameVersion = Json.GetStr(deps, "minecraft");
            if (string.IsNullOrEmpty(info.GameVersion))
                throw new InvalidDataException("Modrinth 整合包没有写 Minecraft 版本（dependencies.minecraft）。");

            string forge = Json.GetStr(deps, "forge");
            string neoForge = Json.GetStr(deps, "neoforge") ?? Json.GetStr(deps, "neo-forge");
            string fabric = Json.GetStr(deps, "fabric-loader");
            string quilt = Json.GetStr(deps, "quilt-loader");

            if (!string.IsNullOrEmpty(neoForge))
            {
                info.Loader = LoaderKind.NeoForge;
                info.LoaderVersion = neoForge;
            }
            else if (!string.IsNullOrEmpty(forge))
            {
                info.Loader = LoaderKind.Forge;
                info.LoaderVersion = forge;
            }
            else if (!string.IsNullOrEmpty(fabric))
            {
                info.Loader = LoaderKind.Fabric;
                info.LoaderVersion = fabric;
            }
            else if (!string.IsNullOrEmpty(quilt))
            {
                info.Loader = LoaderKind.Fabric;
                info.LoaderVersion = fabric;
                info.Warnings.Add("整合包要求 Quilt " + quilt + "，本启动器按 Fabric 处理（Quilt 兼容 Fabric 模组）。");
            }

            if (deps != null)
            {
                foreach (var kv in deps)
                {
                    string key = (kv.Key ?? "").ToLowerInvariant();
                    if (key == "minecraft" || key == "forge" || key == "neoforge" || key == "neo-forge" ||
                        key == "fabric-loader" || key == "quilt-loader") continue;
                    info.Warnings.Add("整合包声明了不认识的前置：" + kv.Key + " = " + Json.Str(kv.Value));
                }
            }

            ReadMrpackFiles(info, node);
        }

        private static void ReadMrpackFiles(ModpackInfo info, Dictionary<string, object> node)
        {
            var files = Json.GetArr(node, "files");
            if (files == null) return;
            info.DeclaredFiles = files.Length;

            foreach (object raw in files)
            {
                var item = Json.Obj(raw);
                if (item == null) continue;

                string env = Json.GetStr(item, "env.client");
                if (string.Equals(env, "unsupported", StringComparison.OrdinalIgnoreCase))
                    continue; // 只给服务端用，客户端不装

                var file = new ModpackFile
                {
                    Path = (Json.GetStr(item, "path") ?? "").Replace('\\', '/').TrimStart('/'),
                    Sha1 = Json.GetStr(item, "hashes.sha1"),
                    Size = Json.Long(Json.Get(item, "fileSize")),
                    Optional = string.Equals(env, "optional", StringComparison.OrdinalIgnoreCase)
                };
                if (string.IsNullOrEmpty(file.Path)) continue;

                var downloads = Json.GetArr(item, "downloads");
                if (downloads != null)
                {
                    foreach (object url in downloads)
                    {
                        string value = Json.Str(url);
                        if (!string.IsNullOrEmpty(value)) file.Urls.Add(value);
                    }
                }
                if (file.Urls.Count == 0) continue;
                info.Files.Add(file);
            }
        }

        private static void ReadCurseForge(ModpackInfo info, Dictionary<string, object> node)
        {
            string name = Json.GetStr(node, "name");
            if (!string.IsNullOrEmpty(name)) info.Name = name;
            info.GameVersion = Json.GetStr(node, "minecraft.version");

            var loaders = Json.GetArr(node, "minecraft.modLoaders");
            if (loaders != null)
            {
                foreach (object raw in loaders)
                {
                    var item = Json.Obj(raw);
                    string id = Json.GetStr(item, "id") ?? "";
                    if (string.IsNullOrEmpty(id)) continue;
                    bool primary = Json.Bool(Json.Get(item, "primary"));
                    ApplyLoaderId(info, id);
                    if (primary) break;
                }
            }

            var files = Json.GetArr(node, "files");
            if (files == null) return;
            info.DeclaredFiles = files.Length;
            foreach (object raw in files)
            {
                var item = Json.Obj(raw);
                if (item == null) continue;
                var file = new ModpackFile
                {
                    Optional = !Json.Bool(Json.Get(item, "required")),
                    CurseForgeProjectId = Json.Int(Json.Get(item, "projectID")),
                    CurseForgeFileId = Json.Int(Json.Get(item, "fileID"))
                };
                if (file.CurseForgeProjectId <= 0 || file.CurseForgeFileId <= 0) continue;
                info.Files.Add(file);
            }
        }

        private static void ApplyLoaderId(ModpackInfo info, string id)
        {
            int dash = id.IndexOf('-');
            string kind = dash > 0 ? id.Substring(0, dash) : id;
            string version = dash > 0 ? id.Substring(dash + 1) : "";
            switch (kind.ToLowerInvariant())
            {
                case "forge":
                    info.Loader = LoaderKind.Forge;
                    info.LoaderVersion = version;
                    break;
                case "neoforge":
                    info.Loader = LoaderKind.NeoForge;
                    info.LoaderVersion = version;
                    break;
                case "fabric":
                case "fabric-loader":
                    info.Loader = LoaderKind.Fabric;
                    info.LoaderVersion = version;
                    break;
                case "quilt":
                    info.Loader = LoaderKind.Fabric;
                    info.LoaderVersion = version;
                    info.Warnings.Add("整合包要求 Quilt " + version + "，按 Fabric 处理。");
                    break;
            }
        }

        private static void ReadMmcPack(ModpackInfo info, string text)
        {
            var node = SafeParse(text);
            var components = Json.GetArr(node, "components");
            if (components == null) return;
            foreach (object raw in components)
            {
                var item = Json.Obj(raw);
                string uid = (Json.GetStr(item, "uid") ?? "").ToLowerInvariant();
                string version = Json.GetStr(item, "version");
                if (uid == "net.minecraft")
                {
                    info.GameVersion = version;
                }
                else if (uid.Contains("forge"))
                {
                    info.Loader = uid.Contains("neo") ? LoaderKind.NeoForge : LoaderKind.Forge;
                    info.LoaderVersion = version;
                }
                else if (uid.Contains("fabric"))
                {
                    info.Loader = LoaderKind.Fabric;
                    info.LoaderVersion = version;
                }
            }
        }

        private static void ReadPackMeta(ModpackInfo info, string text)
        {
            var node = SafeParse(text);
            info.GameVersion = Json.GetStr(node, "versions.minecraft") ?? Json.GetStr(node, "minecraft");
            info.Name = Json.GetStr(node, "name") ?? info.Name;
        }

        private static void ReadMmc(ModpackInfo info, Dictionary<string, object> node)
        {
            info.Name = Json.GetStr(node, "name") ?? info.Name;
            info.Warnings.Add("MultiMC 整合包只导入 overrides，游戏版本需手动选择。");
        }

        private static string FindPlainClientVersion(HashSet<string> names)
        {
            foreach (string name in names)
            {
                string[] parts = name.Split('/');
                for (int i = 0; i + 2 < parts.Length; i++)
                {
                    if (!string.Equals(parts[i], "versions", StringComparison.OrdinalIgnoreCase)) continue;
                    string id = parts[i + 1];
                    if (string.IsNullOrEmpty(id)) continue;
                    string expected = parts[i + 2];
                    if (string.Equals(expected, id + ".json", StringComparison.OrdinalIgnoreCase))
                        return id;
                }
            }
            return null;
        }

        private static bool HasPrefix(IEnumerable<string> names, string prefix)
        {
            return names.Any(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        private static bool TryFind(ZipArchive zip, string fileName, out ZipArchiveEntry entry, out string baseFolder)
        {
            entry = null;
            baseFolder = "";
            string best = null;
            foreach (ZipArchiveEntry candidate in zip.Entries)
            {
                string name = candidate.FullName;
                if (!name.EndsWith(fileName, StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Length != fileName.Length &&
                    !name.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase)) continue;

                string prefix = name.Length == fileName.Length ? "" : name.Substring(0, name.Length - fileName.Length);
                if (best == null || prefix.Length < best.Length)
                {
                    best = prefix;
                    entry = candidate;
                }
            }
            baseFolder = best ?? "";
            return entry != null;
        }

        private static Dictionary<string, object> SafeParse(string text)
        {
            try
            {
                return Json.ParseText(text);
            }
            catch
            {
                return null;
            }
        }

        private static string ReadText(ZipArchiveEntry entry)
        {
            using (var stream = entry.Open())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        // ------------------------------------------------------------ 安装

        /// <summary>
        /// 装一个整合包。已经在的版本不重装；overrides 先落盘，再补模组文件。
        /// </summary>
        public static async Task<ModpackInstallResult> InstallAsync(string archivePath, ModpackInfo info,
            string mcDir, string instanceName, bool versionIsolation, string javaPath,
            Action<string> log, Action<double, string> progress, CancellationToken ct,
            Func<ModpackFile, bool> confirmOptional = null, string curseForgeKey = null, bool overwriteClientFiles = true)
        {
            if (info == null) info = Analyze(archivePath);
            if (info.Kind == ModpackKind.Unknown)
                throw new InvalidDataException("无法识别的整合包：" + string.Join("；", info.Warnings));

            var result = new ModpackInstallResult();
            result.Warnings.AddRange(info.Warnings);

            if (info.Kind == ModpackKind.PlainClient)
            {
                progress(5, "解压客户端压缩包");
                ExtractAll(archivePath, mcDir, ct, p => progress(5 + p * 0.9, "解压中"), overwriteClientFiles);
                result.VersionId = info.ClientVersionId;
                result.InstanceDir = mcDir;
                progress(100, "完成");
                log("已解压到 " + mcDir + "，版本 " + info.ClientVersionId);
                return result;
            }

            if (string.IsNullOrEmpty(info.GameVersion))
                throw new InvalidDataException("整合包没写游戏版本，没法自动装。");

            // 1. 装游戏本体（+ 加载器），用一个版本 id
            string versionId = SanitizeName(instanceName ?? info.Name);
            if (string.IsNullOrEmpty(versionId)) versionId = "Modpack";

            var remote = GameDownloader.FindVersion(info.GameVersion);
            if (remote == null)
                throw new InvalidDataException("官方版本列表里没有 " + info.GameVersion + "，检查版本号是不是写错了。");

            string jsonPath = Path.Combine(mcDir, "versions", versionId, versionId + ".json");
            if (File.Exists(jsonPath))
            {
                log("版本 " + versionId + " 已经装过，跳过游戏本体安装。");
                progress(40, "游戏本体已存在");
            }
            else
            {
                progress(2, "安装游戏本体 " + info.GameVersion + " · " + info.LoaderText);
                await MergedInstaller.InstallAsync(mcDir, remote, info.Loader, info.LoaderVersion, javaPath,
                    log, (p, t) => progress(2 + p * 0.38, t), ct, versionId).ConfigureAwait(false);
            }

            // 2. 实例目录（版本隔离时就是版本目录本身）
            string instanceDir = versionIsolation
                ? Path.Combine(mcDir, "versions", versionId)
                : mcDir;
            Directory.CreateDirectory(instanceDir);
            result.VersionId = versionId;
            result.InstanceDir = instanceDir;

            // 3. overrides / client-overrides
            progress(42, "释放整合包覆写文件");
            using (var zip = ZipFile.OpenRead(archivePath))
            {
                string overrides = info.BaseFolder + OverridesDir + "/";
                ExtractPrefix(zip, overrides, instanceDir, ct,
                    p => progress(42 + p * 0.06, "覆写文件"), log);
                string clientOverrides = info.BaseFolder + ClientOverridesDir + "/";
                if (zip.Entries.Any(e => e.FullName.StartsWith(clientOverrides, StringComparison.OrdinalIgnoreCase)))
                    ExtractPrefix(zip, clientOverrides, instanceDir, ct,
                        p => progress(48 + p * 0.02, "客户端覆写"), log);
            }

            // 4. 按清单下载额外文件
            if (info.Kind == ModpackKind.CurseForge)
                ResolveCurseForgeFiles(info, curseForgeKey, result, log);

            int index = 0;
            int total = Math.Max(1, info.Files.Count);
            foreach (ModpackFile file in info.Files)
            {
                ct.ThrowIfCancellationRequested();
                index++;

                if (file.Optional && confirmOptional != null && !confirmOptional(file))
                {
                    result.Skipped++;
                    continue;
                }

                string dest = string.IsNullOrEmpty(file.Path)
                    ? null
                    : Path.Combine(instanceDir, file.Path.Replace('/', Path.DirectorySeparatorChar));

                if (dest == null)
                {
                    result.Skipped++;
                    result.Warnings.Add("无法确定文件落点，已跳过一条清单记录。");
                    continue;
                }
                if (!IsInside(instanceDir, dest))
                    throw new InvalidDataException("整合包里的文件路径超出实例目录：" + file.Path);

                if (!string.IsNullOrEmpty(file.Sha1) && File.Exists(dest) && Sha1Of(dest) == file.Sha1)
                {
                    result.Skipped++;
                    continue;
                }

                progress(50 + (index - 1) * 50.0 / total, "下载 " + Path.GetFileName(dest) + "（" + index + "/" + total + "）");
                try
                {
                    await DownloadFileAsync(file, dest, ct).ConfigureAwait(false);
                    result.Files++;
                }
                catch (Exception ex)
                {
                    if (file.Optional)
                    {
                        result.Skipped++;
                        result.Warnings.Add("可选文件失败：" + file.Path + "（" + ex.Message + "）");
                    }
                    else
                    {
                        throw new IOException("下载失败：" + file.Path + " —— " + ex.Message, ex);
                    }
                }
            }

            WriteMarker(instanceDir, info, versionId);
            progress(100, "完成");
            log(string.Format("整合包安装完成：{0}（{1} 个文件，跳过 {2}）", versionId, result.Files, result.Skipped));
            return result;
        }

        /// <summary>CurseForge 清单只给 projectID/fileID，落点和下载地址都要问 API。</summary>
        private static void ResolveCurseForgeFiles(ModpackInfo info, string apiKey,
            ModpackInstallResult result, Action<string> log)
        {
            if (!CurseForge.CanAccess(apiKey))
            {
                result.Warnings.Add("CurseForge 服务不可用，已导入 overrides，请补齐模组。");
                return;
            }

            var classIds = new Dictionary<int, int>();
            var resolved = new List<ModpackFile>();
            foreach (ModpackFile file in info.Files)
            {
                try
                {
                    int classId;
                    if (!classIds.TryGetValue(file.CurseForgeProjectId, out classId))
                    {
                        classId = CurseForge.FetchClassId(apiKey, file.CurseForgeProjectId);
                        classIds[file.CurseForgeProjectId] = classId;
                    }
                    string subDir = CurseForge.SubDirOfClassId(classId);
                    if (subDir == null)
                    {
                        result.Warnings.Add("跳过 CurseForge 分类 " + classId + " 的文件（不落进实例目录）。");
                        continue;
                    }

                    string fileName, url;
                    if (!CurseForge.FetchFile(apiKey, file.CurseForgeProjectId, file.CurseForgeFileId,
                            out fileName, out url))
                    {
                        result.Warnings.Add("CurseForge 文件 " + file.CurseForgeFileId + " 查不到下载地址。");
                        continue;
                    }

                    file.Path = subDir + "/" + fileName;
                    file.Urls.Add(url);
                    resolved.Add(file);
                }
                catch (Exception ex)
                {
                    result.Warnings.Add("CurseForge 项目 " + file.CurseForgeProjectId + " 解析失败：" + ex.Message);
                }
            }
            info.Files.Clear();
            info.Files.AddRange(resolved);
            log("CurseForge 清单解析完成：" + resolved.Count + " 个文件可下载。");
        }

        private static void WriteMarker(string instanceDir, ModpackInfo info, string versionId)
        {
            try
            {
                string dir = Path.Combine(instanceDir, "XCraft");
                Directory.CreateDirectory(dir);
                var marker = new Dictionary<string, object>
                {
                    { "version", versionId },
                    { "name", info.Name },
                    { "kind", info.KindName },
                    { "game", info.GameVersion },
                    { "loader", info.LoaderText },
                    { "archive", info.ArchivePath },
                    { "files", info.Files.Count },
                    { "installedAt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") }
                };
                File.WriteAllText(Path.Combine(dir, "modpack.json"), Json.Ser.Serialize(marker));
            }
            catch
            {
            }
        }

        // ------------------------------------------------------------ 解压

        public static void ExtractAll(string archivePath, string targetDir, CancellationToken ct, Action<double> progress,
            bool overwrite = true)
        {
            using (var zip = ZipFile.OpenRead(archivePath))
                ExtractPrefix(zip, "", targetDir, ct, progress, null, overwrite);
        }

        public static void ExtractPrefix(ZipArchive zip, string prefix, string targetDir,
            CancellationToken ct, Action<double> progress, Action<string> log, bool overwrite = true)
        {
            Directory.CreateDirectory(targetDir);
            var entries = zip.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .Where(e => prefix.Length == 0 || e.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (entries.Count == 0) return;

            if (!overwrite)
            {
                foreach (var entry in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string destination = Path.Combine(targetDir, entry.FullName.Substring(prefix.Length)
                        .Replace('/', Path.DirectorySeparatorChar));
                    if (IsInside(targetDir, destination) && (File.Exists(destination) || Directory.Exists(destination)))
                        throw new IOException("游戏目录已有同名文件：" + entry.FullName);
                }
            }

            int done = 0;
            foreach (ZipArchiveEntry entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                string relative = entry.FullName.Substring(prefix.Length).Replace('\\', '/');
                if (string.IsNullOrEmpty(relative)) continue;
                string dest = Path.Combine(targetDir, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!IsInside(targetDir, dest)) continue;

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    entry.ExtractToFile(dest, overwrite);
                }
                catch (Exception ex) when (overwrite)
                {
                    log?.Invoke("解压失败 " + relative + "：" + ex.Message);
                }

                done++;
                progress?.Invoke(done * 100.0 / entries.Count);
            }
        }

        public static bool IsInside(string root, string path)
        {
            string a = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string b = Path.GetFullPath(path);
            return b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------ 下载

        private static async Task DownloadFileAsync(ModpackFile file, string dest, CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            Exception last = null;
            foreach (string url in file.Urls)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        string temp = dest + ".xcltmp";
                        await Downloader.DownloadAsync(url, temp, null, ct).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(file.Sha1))
                        {
                            string sha1 = Sha1Of(temp);
                            if (!string.Equals(sha1, file.Sha1, StringComparison.OrdinalIgnoreCase))
                            {
                                TryDelete(temp);
                                throw new InvalidDataException("SHA1 不匹配（期望 " + file.Sha1.Substring(0, 8) +
                                                               "…，实际 " + sha1.Substring(0, 8) + "…）");
                            }
                        }
                        if (File.Exists(dest)) TryDelete(dest);
                        File.Move(temp, dest);
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        last = ex;
                    }
                }
            }
            throw last ?? new IOException("所有下载地址都失败");
        }

        public static string Sha1Of(string path)
        {
            using (var sha = SHA1.Create())
            using (var stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        public static string SanitizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var invalid = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder();
            foreach (char c in name.Trim())
                builder.Append(invalid.Contains(c) ? '_' : c);
            string result = builder.ToString().Trim().TrimEnd('.');
            if (result.Length > 60) result = result.Substring(0, 60).Trim();
            if (result.Length == 0) return null;
            // Windows 保留名
            string[] reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "LPT1", "LPT2", "LPT3" };
            if (reserved.Contains(result.ToUpperInvariant())) result = "_" + result;
            return result;
        }
    }
}
