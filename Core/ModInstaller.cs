using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    /// <summary>一个待下载的资源文件（已经定位到具体版本、具体落点）。</summary>
    public class ResolvedFile
    {
        public string Title;
        public string ProjectId;
        public string VersionId;
        public string VersionNumber;
        public string FileName;
        public string Url;
        public string Sha1;
        public long Size;
        public string DestDir;
        public bool IsDependency;
        public readonly List<ModDependency> Dependencies = new List<ModDependency>();

        public string DisplayName => string.IsNullOrEmpty(Title) ? (FileName ?? Url) : Title;

        public override string ToString() => DisplayName + (IsDependency ? "（前置）" : "");
    }

    public class ModInstallSummary
    {
        public int Downloaded;
        public int Skipped;
        public int Dependencies;
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Installed = new List<string>();

        public string Text
        {
            get
            {
                string text = string.Format("下载 {0} 个，跳过 {1} 个，其中前置 {2} 个", Downloaded, Skipped, Dependencies);
                if (Warnings.Count > 0) text += "；" + string.Join("；", Warnings);
                return text;
            }
        }
    }

    /// <summary>
    /// Mod / 资源包 / 光影 / 数据包 的下载链路：依赖解析 → 批量下载 → 落进按版本隔离算出的子目录。
    /// 对应 PCL 的 <c>ModDownloadLib</c> 与 <c>ResourceVersion.FromProjectId(…, LoadDependencies)</c>
    /// （ResourceVersion.cs:567、:628-642 的依赖闭包）。
    /// </summary>
    public static class ModInstaller
    {
        private static readonly Dictionary<string, string> SubDirs = new Dictionary<string, string>
        {
            { "modpack", "modpacks" }, { "mod", "mods" }, { "resourcepack", "resourcepacks" },
            { "shader", "shaderpacks" }, { "datapack", "datapacks" }
        };

        public static string SubDirOf(string category)
        {
            string dir;
            return SubDirs.TryGetValue(category ?? "", out dir) ? dir : "mods";
        }

        /// <summary>版本隔离开着就装进 versions/&lt;版本&gt;/ 里，否则装进 .minecraft 根目录。</summary>
        public static string TargetDir(string mcDir, string category, bool isolation, string versionId)
        {
            string sub = SubDirOf(category);
            if (isolation && !string.IsNullOrEmpty(versionId))
                return Path.Combine(mcDir, "versions", versionId, sub);
            return Path.Combine(mcDir, sub);
        }

        /// <summary>哪些分类需要加载器过滤（资源包 / 光影 / 数据包的 loader 字段含义不同）。</summary>
        public static string LoaderFilterFor(string category, string loader)
        {
            return category == "mod" ? loader : null;
        }

        // ------------------------------------------------------------ 依赖

        /// <summary>
        /// 依赖闭包：把每个文件的 required 前置递归补齐（同一项目只装一次，遇到环不会死循环）。
        /// resolveProject 由调用方注入（真实实现打 Modrinth，自检时给假数据）。
        /// </summary>
        public static List<ResolvedFile> ExpandDependencies(IEnumerable<ResolvedFile> roots,
            Func<string, ResolvedFile> resolveProject, bool includeOptional, Action<string> log)
        {
            var result = new List<ResolvedFile>();
            var byProject = new Dictionary<string, ResolvedFile>(StringComparer.OrdinalIgnoreCase);

            foreach (ResolvedFile root in roots ?? Enumerable.Empty<ResolvedFile>())
            {
                if (root == null) continue;
                string key = root.ProjectId ?? root.Url ?? Guid.NewGuid().ToString("N");
                if (byProject.ContainsKey(key)) continue;
                byProject[key] = root;
                result.Add(root);
            }

            var queue = new Queue<ResolvedFile>(result);
            int guard = 0;
            while (queue.Count > 0 && guard++ < 500)
            {
                ResolvedFile current = queue.Dequeue();
                foreach (ModDependency dep in current.Dependencies)
                {
                    if (dep == null || string.IsNullOrEmpty(dep.ProjectId)) continue;
                    string type = (dep.Type ?? "required").ToLowerInvariant();

                    if (type == "embedded")
                        continue; // 已经打进 jar 里了
                    if (type == "incompatible")
                    {
                        log?.Invoke("提示：" + current.DisplayName + " 与项目 " + dep.ProjectId + " 声明不兼容。");
                        continue;
                    }
                    if (type == "optional" && !includeOptional)
                        continue;
                    if (byProject.ContainsKey(dep.ProjectId))
                        continue;

                    ResolvedFile resolved = resolveProject?.Invoke(dep.ProjectId);
                    if (resolved == null)
                    {
                        log?.Invoke("缺前置：项目 " + dep.ProjectId + " 在目标版本下没有可用文件。");
                        continue;
                    }
                    resolved.IsDependency = true;
                    if (string.IsNullOrEmpty(resolved.Title)) resolved.Title = dep.FileName ?? resolved.FileName;
                    byProject[dep.ProjectId] = resolved;
                    result.Add(resolved);
                    queue.Enqueue(resolved);
                }
            }

            return result;
        }

        /// <summary>真实依赖解析器：拿项目 id 打 Modrinth，选目标版本下最新的一个文件。</summary>
        public static Func<string, ResolvedFile> ModrinthResolver(string gameVersion, string loader,
            string destDir, Action<string> log)
        {
            return projectId =>
            {
                try
                {
                    var versions = Modrinth.ListVersions(projectId, gameVersion, loader);
                    var version = Modrinth.PickVersion(versions);
                    if (version == null)
                    {
                        log?.Invoke("Modrinth 项目 " + projectId + " 没有适配 " +
                                    (gameVersion ?? "任意版本") + " / " + (loader ?? "任意加载器") + " 的文件。");
                        return null;
                    }
                    return new ResolvedFile
                    {
                        ProjectId = projectId,
                        VersionId = version.Id,
                        VersionNumber = version.VersionNumber,
                        Title = version.Name,
                        FileName = version.FileName,
                        Url = version.Url,
                        Sha1 = version.Sha1,
                        Size = version.Size,
                        DestDir = destDir
                    }.FillDependencies(version.Dependencies);
                }
                catch (Exception ex)
                {
                    log?.Invoke("查询前置项目 " + projectId + " 失败：" + ex.Message);
                    return null;
                }
            };
        }

        private static ResolvedFile FillDependencies(this ResolvedFile file, List<ModDependency> deps)
        {
            if (deps != null) file.Dependencies.AddRange(deps);
            return file;
        }

        /// <summary>把一个搜索结果的版本对象转成待下载项。</summary>
        public static ResolvedFile FromVersion(ModVersion version, string title, string destDir)
        {
            if (version == null) return null;
            var file = new ResolvedFile
            {
                ProjectId = version.ProjectId,
                VersionId = version.Id,
                VersionNumber = version.VersionNumber,
                Title = string.IsNullOrEmpty(title) ? version.Name : title,
                FileName = version.FileName,
                Url = version.Url,
                Sha1 = version.Sha1,
                Size = version.Size,
                DestDir = destDir
            };
            file.Dependencies.AddRange(version.Dependencies);
            return file;
        }

        // ------------------------------------------------------------ 下载

        public static async Task<ModInstallSummary> DownloadAllAsync(IEnumerable<ResolvedFile> files,
            Action<double, string> progress, Action<string> log, CancellationToken ct)
        {
            var summary = new ModInstallSummary();
            var list = (files ?? Enumerable.Empty<ResolvedFile>()).Where(f => f != null && !string.IsNullOrEmpty(f.Url)).ToList();
            if (list.Count == 0)
            {
                summary.Warnings.Add("没有可下载的文件。");
                return summary;
            }

            int index = 0;
            foreach (ResolvedFile file in list)
            {
                ct.ThrowIfCancellationRequested();
                index++;
                double basePercent = (index - 1) * 100.0 / list.Count;

                string destDir = string.IsNullOrEmpty(file.DestDir) ? "" : file.DestDir;
                string fileName = string.IsNullOrEmpty(file.FileName)
                    ? Path.GetFileName(new Uri(file.Url).AbsolutePath)
                    : file.FileName;
                string dest = Path.Combine(destDir, fileName);

                progress(basePercent, string.Format("（{0}/{1}）{2}{3}", index, list.Count,
                    file.DisplayName, file.IsDependency ? " · 前置" : ""));

                if (!string.IsNullOrEmpty(file.Sha1) && File.Exists(dest) &&
                    string.Equals(ModpackInstaller.Sha1Of(dest), file.Sha1, StringComparison.OrdinalIgnoreCase))
                {
                    summary.Skipped++;
                    continue;
                }

                try
                {
                    Directory.CreateDirectory(destDir);
                    await DownloadWithVerifyAsync(file.Url, dest, file.Sha1, ct).ConfigureAwait(false);
                    summary.Downloaded++;
                    if (file.IsDependency) summary.Dependencies++;
                    summary.Installed.Add(dest);
                    log?.Invoke("已装：" + fileName);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    summary.Warnings.Add(file.DisplayName + " 下载失败：" + ex.Message);
                    log?.Invoke("下载失败：" + file.DisplayName + " —— " + ex.Message);
                }
            }

            progress(100, summary.Text);
            return summary;
        }

        public static async Task DownloadWithVerifyAsync(string url, string dest, string sha1, CancellationToken ct)
        {
            string temp = dest + ".xcltmp";
            await Downloader.DownloadAsync(url, temp, null, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(sha1))
            {
                string actual = ModpackInstaller.Sha1Of(temp);
                if (!string.Equals(actual, sha1, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(temp); } catch { }
                    throw new InvalidDataException("SHA1 校验失败（期望 " + sha1.Substring(0, 8) +
                                                   "…，实际 " + actual.Substring(0, 8) + "…）");
                }
            }
            if (File.Exists(dest))
            {
                try { File.Delete(dest); } catch { }
            }
            File.Move(temp, dest);
        }

        /// <summary>完整链路：算目录 → 解析依赖 → 批量下载。</summary>
        public static async Task<ModInstallSummary> InstallAsync(string category, IEnumerable<ResolvedFile> roots,
            string mcDir, string gameVersion, string loader, bool isolation, string versionId,
            bool includeOptional, Action<double, string> progress, Action<string> log, CancellationToken ct, string targetDirectory = null)
        {
            string destDir = targetDirectory ?? TargetDir(mcDir, category, isolation, versionId);
            foreach (ResolvedFile root in roots ?? Enumerable.Empty<ResolvedFile>())
                root.DestDir = destDir;

            progress(0, "解析前置依赖…");
            var resolver = ModrinthResolver(gameVersion, LoaderFilterFor(category, loader), destDir, log);
            List<ResolvedFile> files;
            try
            {
                files = await Task.Run(
                    () => ExpandDependencies(roots, resolver, includeOptional, log), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                log?.Invoke("依赖解析失败（继续装主文件）：" + ex.Message);
                files = (roots ?? Enumerable.Empty<ResolvedFile>()).ToList();
            }

            var summary = await DownloadAllAsync(files, progress, log, ct).ConfigureAwait(false);
            summary.Installed.InsertRange(0, files.Where(f => f.IsDependency).Select(f => f.DisplayName));
            log?.Invoke("目标目录：" + destDir);
            return summary;
        }

        /// <summary>本地已装的文件名（给「已安装」标记用）。</summary>
        public static HashSet<string> ListInstalled(string dir)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Directory.Exists(dir)) return set;
                foreach (string file in Directory.GetFiles(dir))
                    set.Add(Path.GetFileName(file));
            }
            catch
            {
            }
            return set;
        }
    }
}
