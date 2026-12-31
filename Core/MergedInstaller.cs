using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    /// <summary>
    /// 合并安装：原版文件照下（libraries / assets / client jar），但 versions 下只生成一个
    /// 模组版（json 里去掉 inheritsFrom，直接把原版内容并进来），和 PCL2 的行为一致。
    /// 这样删掉原版版本目录也不影响模组版启动。
    /// </summary>
    public static class MergedInstaller
    {
        public static async Task<string> InstallAsync(string mcDir, RemoteVersion remote, LoaderKind kind,
            string loaderVersion, string javaPath, Action<string> log, Action<double, string> progress,
            CancellationToken ct, string preferredId = null, OptiFineVersion optiFine = null, bool isolation = true)
        {
            if (optiFine == null)
                return await InstallGameAsync(mcDir, remote, kind, loaderVersion, javaPath, log, progress, ct, preferredId)
                    .ConfigureAwait(false);

            if (kind != LoaderKind.Forge || !string.Equals(optiFine.McVersion, remote.Id, StringComparison.OrdinalIgnoreCase) ||
                !OptiFine.FitsForge(optiFine, loaderVersion))
                throw new InvalidOperationException("OptiFine 与所选游戏或 Forge 版本不兼容。");

            string fileName = Path.GetFileName(optiFine.FileName);
            if (string.IsNullOrEmpty(fileName)) fileName = OptiFine.VersionIdOf(optiFine) + ".jar";
            if (!fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidOperationException("OptiFine 文件名无效。");

            Directory.CreateDirectory(mcDir);
            string staging = Path.Combine(mcDir, ".xc-optifine-" + Guid.NewGuid().ToString("N") + ".part");
            try
            {
                await Downloader.DownloadGameFileAsync(optiFine.DownloadUrl, staging, 0, null,
                    null, ct).ConfigureAwait(false);
                using (var archive = System.IO.Compression.ZipFile.OpenRead(staging))
                    if (archive.Entries.Count == 0) throw new IOException("OptiFine JAR 内容为空。");

                string versionId = await InstallGameAsync(mcDir, remote, kind, loaderVersion, javaPath, log,
                    (p, t) => progress(p * 0.95, t), ct, preferredId).ConfigureAwait(false);
                string mods = ModScanner.ModsDir(InstanceExporter.InstanceDir(mcDir, versionId, isolation));
                Directory.CreateDirectory(mods);
                string dest = Path.Combine(mods, fileName);
                if (!File.Exists(dest)) File.Move(staging, dest);
                progress(100, "OptiFine 已安装");
                return versionId;
            }
            finally
            {
                TryDelete(staging);
            }
        }

        internal static RemoteVersion FindBaseVersion(GameVersion version)
        {
            var manifest = GameDownloader.FetchVersions();
            return manifest.FirstOrDefault(remote => string.Equals(remote.Id, version.MinecraftVersion, StringComparison.OrdinalIgnoreCase))
                ?? manifest.FirstOrDefault(remote => !string.IsNullOrEmpty(remote.ReleaseTime) &&
                    DateTimeOffset.TryParse(remote.ReleaseTime, out var official) &&
                    DateTimeOffset.TryParse(version.ReleaseTime, out var installed) && official == installed)
                ?? throw new InvalidOperationException("无法从版本信息确定这个实例对应的原版 Minecraft 版本。");
        }

        internal static async Task ReplaceLoaderAsync(GameVersion version, RemoteVersion remote, LoaderKind kind,
            string loaderVersion, string javaPath, Action<string> status, CancellationToken token)
        {
            string staging = Path.Combine(version.Root, ".xcraft-loader-" + Guid.NewGuid().ToString("N"));
            try
            {
                string id = await InstallAsync(staging, remote, kind, loaderVersion, javaPath, AppLog.Info,
                    (p, t) => status($"{p:0}% · {t}"), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                status("正在应用加载器文件…");
                foreach (string dependency in new[] { "libraries", "assets", "resources" })
                {
                    string source = Path.Combine(staging, dependency);
                    if (!Directory.Exists(source)) continue;
                    foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                    {
                        token.ThrowIfCancellationRequested();
                        string target = Path.Combine(version.Root, dependency, file.Substring(source.Length + 1));
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        if (!File.Exists(target))
                        {
                            try { File.Move(file, target); }
                            catch (IOException) when (File.Exists(target)) { }
                        }
                    }
                }

                string installed = Path.Combine(staging, "versions", id);
                string stagedJson = Path.Combine(installed, id + ".json");
                var metadata = Json.ParseFile(stagedJson);
                metadata["id"] = version.Id;
                metadata["jar"] = version.Id;
                metadata["xcraftBaseVersion"] = remote.Id;
                File.WriteAllText(stagedJson, Json.Ser.Serialize(metadata));
                token.ThrowIfCancellationRequested();
                CommitReplacement(stagedJson, Path.Combine(installed, id + ".jar"), version.JsonPath,
                    Path.Combine(version.DirPath, version.Id + ".jar"));
            }
            finally { TryDelete(staging); }
        }

        internal static void CommitReplacement(string stagedJson, string stagedJar, string targetJson, string targetJar)
        {
            bool hadJar = File.Exists(targetJar);
            string backup = targetJar + "." + Guid.NewGuid().ToString("N") + ".bak";
            if (hadJar) File.Replace(stagedJar, targetJar, backup);
            else File.Move(stagedJar, targetJar);
            try { File.Replace(stagedJson, targetJson, null); }
            catch
            {
                if (hadJar) File.Replace(backup, targetJar, null);
                else File.Delete(targetJar);
                throw;
            }
            TryDelete(backup);
        }

        private static async Task<string> InstallGameAsync(string mcDir, RemoteVersion remote, LoaderKind kind,
            string loaderVersion, string javaPath, Action<string> log, Action<double, string> progress,
            CancellationToken ct, string preferredId)
        {
            if (kind == LoaderKind.None)
            {
                string plainId = await GameDownloader.InstallAsync(mcDir, remote, log, progress, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(preferredId) &&
                    !string.Equals(preferredId, plainId, StringComparison.OrdinalIgnoreCase))
                {
                    RenameVersion(mcDir, plainId, preferredId, log);
                    return preferredId;
                }
                return plainId;
            }

            string vanillaId = remote.Id;
            string vanillaDir = Path.Combine(mcDir, "versions", vanillaId);
            string vanillaJson = Path.Combine(vanillaDir, vanillaId + ".json");
            bool vanillaExisted = Directory.Exists(vanillaDir);

            // 1. 原版元数据
            log($"获取原版 {vanillaId} 元数据（镜像优先）");
            string vanillaText = await GameDownloader.FetchVersionJsonAsync(remote, ct).ConfigureAwait(false);
            var vanillaNode = Json.ParseText(vanillaText);

            // 2. 目标 id：Fabric 自己命名；Forge / NeoForge 用安装器生成的目录
            string targetId = null;
            string targetDir = null;
            if (kind == LoaderKind.Fabric)
            {
                targetId = string.IsNullOrEmpty(preferredId) ? $"{vanillaId}-Fabric {loaderVersion}" : preferredId;
                targetDir = Path.Combine(mcDir, "versions", targetId);
                if (File.Exists(Path.Combine(targetDir, targetId + ".json")))
                    throw new InvalidOperationException($"版本 {targetId} 已存在，先删掉再装。");
                Directory.CreateDirectory(targetDir);
            }

            // Forge 安装器会复用标准原版目录里的客户端，避免重复从官方下载。
            string clientJar = kind == LoaderKind.Fabric
                ? Path.Combine(targetDir, targetId + ".jar")
                : Path.Combine(vanillaDir, vanillaId + ".jar");

            progress(1, "下载原版文件（libraries / assets）");
            await GameDownloader.DownloadFilesAsync(mcDir, vanillaNode, clientJar,
                (p, t) => progress(p * 0.7, "原版：" + t), log, ct).ConfigureAwait(false);

            // 4. 加载器
            Dictionary<string, object> loaderNode;
            if (kind == LoaderKind.Fabric)
            {
                progress(72, "获取 Fabric profile");
                loaderNode = await FabricInstaller.FetchProfileAsync(vanillaId, loaderVersion, ct).ConfigureAwait(false);
                await FabricInstaller.DownloadLibrariesAsync(mcDir, loaderNode,
                    (p, t) => progress(72 + p * 0.2, "Fabric 库：" + t), log, ct).ConfigureAwait(false);
            }
            else
            {
                progress(72, $"运行 {LoaderResolver.DisplayName(kind)} 安装器…");
                Directory.CreateDirectory(vanillaDir);
                bool addedVanillaJson = !File.Exists(vanillaJson);
                if (addedVanillaJson) File.WriteAllText(vanillaJson, vanillaText);
                var before = ListVersions(mcDir);
                try
                {
                    await ForgeInstaller.RunLoaderInstallerAsync(kind, loaderVersion, javaPath, mcDir, log,
                        (p, t) => progress(72 + p * 0.2, t), ct).ConfigureAwait(false);
                }
                finally
                {
                    if (addedVanillaJson) TryDelete(vanillaJson);
                }

                var after = ListVersions(mcDir);
                var created = after.Where(v => !before.Contains(v) && v != vanillaId).ToList();
                targetId = created.FirstOrDefault(v => InheritsFrom(mcDir, v) == vanillaId)
                           ?? created.FirstOrDefault()
                           ?? throw new InvalidOperationException(
                               "安装器没生成新版本（看看上面的输出）。常见原因：Java 版本不对，或安装器下载失败。");
                targetDir = Path.Combine(mcDir, "versions", targetId);

                if (!string.IsNullOrEmpty(preferredId) &&
                    !string.Equals(preferredId, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    RenameVersion(mcDir, targetId, preferredId, log);
                    targetId = preferredId;
                    targetDir = Path.Combine(mcDir, "versions", targetId);
                }

                loaderNode = Json.ParseText(File.ReadAllText(Path.Combine(targetDir, targetId + ".json")));
                File.Copy(clientJar, Path.Combine(targetDir, targetId + ".jar"), true);
            }

            // 5. 合并成单版本 json（去掉 inheritsFrom）
            progress(95, "合并版本 json");
            var merged = Merge(vanillaNode, loaderNode, targetId);
            File.WriteAllText(Path.Combine(targetDir, targetId + ".json"), Json.Ser.Serialize(merged));

            // 6. 清掉这次安装顺带生成的原版目录（本来就有的话不动）
            if (!vanillaExisted && Directory.Exists(vanillaDir))
            {
                TryDelete(vanillaDir);
                log($"已删除中间产物原版目录（{vanillaId}），只保留模组版 {targetId}。");
            }

            progress(100, "完成");
            log($"安装完成：{targetId}（单版本，自带原版内容）");
            return targetId;
        }

        /// <summary>把装好的版本改名（整合包用包名当版本名）。</summary>
        public static string RenameVersion(string mcDir, string fromId, string toId, Action<string> log)
        {
            string versionsDir = Path.Combine(mcDir, "versions");
            string fromDir = Path.Combine(versionsDir, fromId);
            string toDir = Path.Combine(versionsDir, toId);
            if (!Directory.Exists(fromDir))
                throw new DirectoryNotFoundException("找不到版本目录：" + fromDir);
            if (Directory.Exists(toDir))
                throw new InvalidOperationException("版本 " + toId + " 已存在，先删掉再装。");

            Directory.Move(fromDir, toDir);
            string fromJson = Path.Combine(toDir, fromId + ".json");
            string toJson = Path.Combine(toDir, toId + ".json");
            if (File.Exists(fromJson)) File.Move(fromJson, toJson);
            string fromJar = Path.Combine(toDir, fromId + ".jar");
            string toJar = Path.Combine(toDir, toId + ".jar");
            if (File.Exists(fromJar)) File.Move(fromJar, toJar);

            if (File.Exists(toJson))
            {
                try
                {
                    var node = Json.ParseFile(toJson);
                    node["id"] = toId;
                    if (!string.IsNullOrEmpty(Json.GetStr(node, "jar"))) node["jar"] = toId;
                    node.Remove("inheritsFrom");
                    File.WriteAllText(toJson, Json.Ser.Serialize(node));
                }
                catch
                {
                }
            }

            log?.Invoke($"版本已改名：{fromId} → {toId}");
            return toId;
        }

        private static HashSet<string> ListVersions(string mcDir)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string dir = Path.Combine(mcDir, "versions");
            if (!Directory.Exists(dir)) return set;
            foreach (string sub in Directory.GetDirectories(dir))
                set.Add(Path.GetFileName(sub));
            return set;
        }

        private static string InheritsFrom(string mcDir, string versionId)
        {
            try
            {
                string json = Path.Combine(mcDir, "versions", versionId, versionId + ".json");
                if (!File.Exists(json)) return null;
                return Json.GetStr(Json.ParseFile(json), "inheritsFrom");
            }
            catch
            {
                return null;
            }
        }

        private static void TryDelete(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                else File.Delete(dir);
            }
            catch
            {
            }
        }

        /// <summary>原版节点 + 加载器节点 → 一个自包含的版本 json。</summary>
        private static Dictionary<string, object> Merge(Dictionary<string, object> vanilla,
            Dictionary<string, object> loader, string targetId)
        {
            var merged = new Dictionary<string, object>(vanilla);
            merged.Remove("inheritsFrom");
            merged["id"] = targetId;
            merged["xcraftBaseVersion"] = Json.GetStr(vanilla, "id");
            merged["type"] = Json.GetStr(vanilla, "type") ?? "release";
            merged["jar"] = targetId;

            string mainClass = Json.GetStr(loader, "mainClass");
            if (!string.IsNullOrEmpty(mainClass)) merged["mainClass"] = mainClass;

            merged["libraries"] = Concat(Json.GetArr(vanilla, "libraries"), Json.GetArr(loader, "libraries"));

            var vArgs = Json.GetObj(vanilla, "arguments");
            var lArgs = Json.GetObj(loader, "arguments");
            if (vArgs != null || lArgs != null)
            {
                var args = new Dictionary<string, object>();
                foreach (string key in new[] { "game", "jvm" })
                {
                    var joined = Concat(
                        vArgs == null ? null : Json.GetArr(vArgs, key),
                        lArgs == null ? null : Json.GetArr(lArgs, key));
                    if (joined != null) args[key] = joined;
                }
                merged["arguments"] = args;
            }

            string legacyGame = Json.GetStr(loader, "minecraftArguments");
            if (!string.IsNullOrEmpty(legacyGame)) merged["minecraftArguments"] = legacyGame;

            if (loader.TryGetValue("assetIndex", out var loaderAssetIndex) && loaderAssetIndex != null)
                merged["assetIndex"] = loaderAssetIndex;
            if (loader.TryGetValue("assets", out var loaderAssets) && loaderAssets != null)
                merged["assets"] = loaderAssets;

            return merged;
        }

        private static object[] Concat(object[] first, object[] second)
        {
            if (first == null && second == null) return null;
            var list = new List<object>();
            if (first != null) list.AddRange(first);
            if (second != null) list.AddRange(second);
            return list.ToArray();
        }
    }
}
