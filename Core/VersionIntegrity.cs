using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    public enum VersionState
    {
        Unknown,
        Current,
        Outdated
    }

    public class IntegrityReport
    {
        public string VersionId;
        public int TotalLibraries;
        public int MissingLibraries;
        public int MissingNatives;
        public int TotalAssets;
        public int MissingAssets;
        public bool MissingClientJar;
        public bool MissingAssetIndex;
        public string ClientJarPath;
        public readonly List<string> Messages = new List<string>();
        internal readonly List<KeyValuePair<string, string>> Jobs = new List<KeyValuePair<string, string>>();

        public bool Ok
        {
            get
            {
                return MissingLibraries == 0 && MissingNatives == 0 && MissingAssets == 0 &&
                       !MissingClientJar && !MissingAssetIndex;
            }
        }

        public string Summary
        {
            get
            {
                if (!string.IsNullOrEmpty(VersionId) && TotalLibraries == 0 && Messages.Count > 0)
                    return Messages[0];

                var parts = new List<string>();
                if (MissingClientJar) parts.Add("缺客户端 jar");
                if (MissingAssetIndex) parts.Add("缺资源索引");
                if (MissingLibraries > 0)
                    parts.Add(string.Format("缺 {0}/{1} 个库文件", MissingLibraries, TotalLibraries));
                if (MissingNatives > 0) parts.Add("缺 " + MissingNatives + " 个 natives");
                if (MissingAssets > 0)
                    parts.Add(string.Format("缺 {0}/{1} 个资源文件", MissingAssets, TotalAssets));

                if (parts.Count == 0)
                    return string.Format("完整（{0} 个库、{1} 个资源文件都在）", TotalLibraries, TotalAssets);
                return string.Join("，", parts);
            }
        }
    }

    /// <summary>
    /// 启动前完整性检查与修复。
    /// 对应 PCL 的 <c>ModMinecraft.McLibNetFilesFromInstance</c>（ModMinecraft.cs:2525）、
    /// <c>McAssetsFixList</c>（ModMinecraft.cs:2822）、<c>McDownloadClientUpdateHint</c>（ModMinecraft.cs:2881）。
    /// </summary>
    public static class VersionIntegrity
    {
        private static readonly Dictionary<string, bool> NoFeatures = new Dictionary<string, bool>();

        /// <summary>离线检查：逐个数库文件 / natives / 客户端 jar / 资源对象在不在。</summary>
        public static IntegrityReport Check(string mcDir, string versionId, bool countAssets = true,
            bool allowNetwork = true)
        {
            var report = new IntegrityReport { VersionId = versionId };
            if (string.IsNullOrEmpty(mcDir) || string.IsNullOrEmpty(versionId))
            {
                report.Messages.Add("没选版本或游戏目录。");
                return report;
            }

            VersionSpec spec;
            try
            {
                spec = VersionSpec.Load(mcDir, versionId);
            }
            catch (Exception ex)
            {
                report.Messages.Add("版本 json 读不出来：" + ex.Message);
                return report;
            }

            string librariesDir = Path.Combine(mcDir, "libraries");

            foreach (var lib in spec.Libraries)
            {
                if (!VersionSpec.IsAllowed(lib, NoFeatures)) continue;

                string artifact = VersionSpec.ArtifactPath(lib);
                if (!string.IsNullOrEmpty(artifact))
                {
                    report.TotalLibraries++;
                    string full = Path.Combine(librariesDir, artifact.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(full))
                    {
                        report.MissingLibraries++;
                        string url = Json.GetStr(lib, "downloads.artifact.url") ?? MavenUrl(lib);
                        if (!string.IsNullOrEmpty(url))
                            report.Jobs.Add(new KeyValuePair<string, string>(Mirror.Library(url), full));
                    }
                }

                string classifier = VersionSpec.NativeClassifier(lib);
                if (classifier != null)
                {
                    string nativeRel = VersionSpec.NativeJarPath(lib, classifier);
                    if (string.IsNullOrEmpty(nativeRel)) continue;
                    string nativeJar = Path.Combine(librariesDir, nativeRel.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(nativeJar))
                    {
                        report.MissingNatives++;
                        string url = Json.GetStr(lib, "downloads.classifiers." + classifier + ".url");
                        if (!string.IsNullOrEmpty(url))
                            report.Jobs.Add(new KeyValuePair<string, string>(Mirror.Library(url), nativeJar));
                    }
                }
            }

            string jarId = spec.JarId ?? versionId;
            report.ClientJarPath = Path.Combine(mcDir, "versions", jarId, jarId + ".jar");
            if (!File.Exists(report.ClientJarPath))
            {
                report.MissingClientJar = true;
                if (allowNetwork)
                {
                    try
                    {
                        var remote = GameDownloader.FindVersion(jarId);
                        if (remote != null)
                        {
                            string text = GameDownloader.FetchVersionJsonAsync(remote, CancellationToken.None)
                                .GetAwaiter().GetResult();
                            string url = Json.GetStr(Json.ParseText(text), "downloads.client.url");
                            if (!string.IsNullOrEmpty(url))
                                report.Jobs.Add(new KeyValuePair<string, string>(Mirror.ClientJar(jarId),
                                    report.ClientJarPath));
                        }
                    }
                    catch (Exception ex)
                    {
                        report.Messages.Add("查客户端 jar 下载地址失败：" + ex.Message);
                    }
                }
            }

            // 资源索引
            string indexId = Json.GetStr(spec.AssetIndex, "id") ?? spec.AssetsId ?? "legacy";
            string indexPath = Path.Combine(mcDir, "assets", "indexes", indexId + ".json");
            Dictionary<string, object> index = null;
            if (File.Exists(indexPath))
            {
                try
                {
                    index = Json.ParseFile(indexPath);
                }
                catch (Exception ex)
                {
                    report.Messages.Add("资源索引解析失败：" + ex.Message);
                }
            }
            else
            {
                report.MissingAssetIndex = true;
                string indexUrl = Json.GetStr(spec.AssetIndex, "url");
                if (!string.IsNullOrEmpty(indexUrl))
                    report.Jobs.Add(new KeyValuePair<string, string>(indexUrl, indexPath));
                report.Messages.Add("缺资源索引 " + indexId + ".json（材质 / 音效可能全丢）。");
            }

            if (countAssets && index != null)
            {
                var objects = Json.GetObj(index, "objects");
                if (objects != null)
                {
                    string objectsDir = Path.Combine(mcDir, "assets", "objects");
                    foreach (var kv in objects)
                    {
                        string hash = Json.GetStr(kv.Value, "hash");
                        if (string.IsNullOrEmpty(hash) || hash.Length < 2) continue;
                        report.TotalAssets++;
                        string full = Path.Combine(objectsDir, hash.Substring(0, 2), hash);
                        if (File.Exists(full)) continue;
                        report.MissingAssets++;
                        report.Jobs.Add(new KeyValuePair<string, string>(Mirror.Asset(hash), full));
                    }
                }
            }

            if (report.Ok) report.Messages.Add("完整性检查通过。");
            return report;
        }

        private static string MavenUrl(Dictionary<string, object> lib)
        {
            string name = Json.GetStr(lib, "name");
            if (string.IsNullOrEmpty(name)) return null;
            string baseUrl = Json.GetStr(lib, "url") ?? "https://libraries.minecraft.net/";
            string[] parts = name.Split(':');
            if (parts.Length < 3) return null;
            // group:artifact:version → group/artifact/version/artifact-version.jar
            string[] groupParts = parts[0].Split('.');
            string artifactPart = parts[1];
            string versionPart = parts[2];
            string relative = string.Join("/", groupParts) + "/" + artifactPart + "/" + versionPart + "/" +
                              artifactPart + "-" + versionPart + ".jar";
            if (!baseUrl.EndsWith("/")) baseUrl += "/";
            return baseUrl + relative;
        }

        /// <summary>把缺失的文件补回来，返回下载数量。</summary>
        public static async Task<int> RepairAsync(IntegrityReport report, Action<string> log,
            Action<double, string> progress, CancellationToken ct)
        {
            if (report == null || report.Jobs.Count == 0)
            {
                log?.Invoke(report == null ? "没有可修复的内容。" : "没有缺失文件，不用修。");
                return 0;
            }

            int done = 0;
            int total = report.Jobs.Count;
            foreach (var job in report.Jobs)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    progress(done * 100.0 / total, string.Format("补齐（{0}/{1}）{2}", done + 1, total,
                        Path.GetFileName(job.Value)));
                    await Downloader.DownloadAsync(job.Key, job.Value, null, ct).ConfigureAwait(false);
                    done++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    log?.Invoke("补文件失败：" + Path.GetFileName(job.Value) + " —— " + ex.Message);
                }
            }
            progress(100, string.Format("补齐 {0}/{1} 个文件", done, total));
            return done;
        }

        /// <summary>本地版本与官方 manifest 对比：判断是不是需要重装。</summary>
        public static VersionState CheckUpdate(string mcDir, string versionId, out string detail)
        {
            detail = null;
            if (string.IsNullOrEmpty(versionId))
            {
                detail = "没有选中版本。";
                return VersionState.Unknown;
            }

            RemoteVersion remote;
            try
            {
                remote = GameDownloader.FindVersion(versionId);
            }
            catch (Exception ex)
            {
                detail = "拿不到官方版本列表：" + ex.Message;
                return VersionState.Unknown;
            }

            if (remote == null)
            {
                detail = "官方列表里没有 " + versionId + "（模组版 / 整合包 / 自建版本，不参与比对）。";
                return VersionState.Unknown;
            }
            if (string.IsNullOrEmpty(remote.Sha1))
            {
                detail = "官方 manifest 没给这个版本的 sha1，无法比对。";
                return VersionState.Unknown;
            }

            return CompareJsonSha1(mcDir, versionId, remote.Sha1, out detail);
        }

        /// <summary>纯比较：本地版本 json 的 sha1 vs 官方 manifest 里的 sha1。</summary>
        public static VersionState CompareJsonSha1(string mcDir, string versionId, string remoteSha1,
            out string detail)
        {
            detail = null;
            if (string.IsNullOrEmpty(versionId) || string.IsNullOrEmpty(remoteSha1))
            {
                detail = "没有可比对的 sha1。";
                return VersionState.Unknown;
            }

            string json = Path.Combine(mcDir, "versions", versionId, versionId + ".json");
            if (!File.Exists(json))
            {
                detail = "本地没有 " + versionId + ".json。";
                return VersionState.Outdated;
            }

            string local = ModpackInstaller.Sha1Of(json);
            if (string.Equals(local, remoteSha1, StringComparison.OrdinalIgnoreCase))
            {
                detail = "版本 json 与官方一致。";
                return VersionState.Current;
            }

            detail = "版本 json 与官方不一致（本地 " + local.Substring(0, 8) + "… / 官方 " +
                     remoteSha1.Substring(0, 8) + "…），建议重装。";
            return VersionState.Outdated;
        }
    }
}
