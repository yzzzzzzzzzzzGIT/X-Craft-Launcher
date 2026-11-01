using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    public class RemoteVersion
    {
        public string Id { get; set; }
        public string Type { get; set; }
        public string ReleaseTime { get; set; }
        public string Url { get; set; }
        public string Sha1 { get; set; }
        public bool IsRecommended { get; set; }

        public string SubText => GameVersion.TypeName(Type) + " · " +
                                 (string.IsNullOrEmpty(ReleaseTime) ? "" : ReleaseTime.Substring(0, 10));

        public override string ToString() => Id ?? base.ToString();
    }

    /// <summary>原版（Vanilla）下载：manifest → 版本 json → 客户端 jar → libraries → assets。</summary>
    public static class GameDownloader
    {
        private const string ManifestUrl = "https://launchermeta.mojang.com/mc/game/version_manifest_v2.json";

        public static List<RemoteVersion> FetchVersions()
        {
            string manifestText = FetchManifestText();
            var manifest = Json.ParseText(manifestText);
            var list = new List<RemoteVersion>();
            var versions = Json.GetArr(manifest, "versions");
            if (versions == null) return list;

            bool recommendedMarked = false;
            foreach (object raw in versions)
            {
                var item = Json.Obj(raw);
                if (item == null) continue;
                string type = Json.GetStr(item, "type");
                var version = new RemoteVersion
                {
                    Id = Json.GetStr(item, "id"),
                    Type = type,
                    ReleaseTime = Json.GetStr(item, "releaseTime"),
                    Url = Json.GetStr(item, "url"),
                    Sha1 = Json.GetStr(item, "sha1")
                };
                // manifest 是按时间倒序的，第一个正式版就是「最新正式版」
                if (!recommendedMarked && string.Equals(type, "release", StringComparison.OrdinalIgnoreCase))
                {
                    version.IsRecommended = true;
                    recommendedMarked = true;
                }
                list.Add(version);
            }
            return list;
        }

        /// <summary>拉 manifest：当前源失败就顺着测速排序换下一个，全都不行再回官方地址。</summary>
        public static string FetchManifestText()
        {
            int attempts = SourceBench.Last == null ? 1 : Math.Max(1, SourceBench.Last.Items.Count);
            Exception last = null;
            for (int i = 0; i < attempts; i++)
            {
                string baseUrl = Mirror.Base;
                try
                {
                    return Downloader.GetString(baseUrl.TrimEnd('/') + "/mc/game/version_manifest_v2.json");
                }
                catch (Exception ex)
                {
                    last = ex;
                    string next = SourceBench.NextFallback(baseUrl);
                    if (string.Equals(next, baseUrl, StringComparison.OrdinalIgnoreCase)) break;
                }
            }

            try
            {
                return Downloader.GetString(ManifestUrl);
            }
            catch (Exception) when (last != null)
            {
                throw last;
            }
        }

        /// <summary>在 manifest 里按 id 找版本（整合包只写了版本号，URL 得从这里拿）。</summary>
        public static RemoteVersion FindVersion(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            var list = FetchVersions();
            return list.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>版本 json：先镜像，失败换源，最后回官方 URL。</summary>
        public static async Task<string> FetchVersionJsonAsync(RemoteVersion remote, CancellationToken ct)
        {
            int attempts = SourceBench.Last == null ? 1 : Math.Max(1, SourceBench.Last.Items.Count);
            for (int i = 0; i < attempts; i++)
            {
                string baseUrl = Mirror.Base;
                try
                {
                    return await Downloader.GetStringAsync(Mirror.VersionJson(remote.Id), null, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    string next = SourceBench.NextFallback(baseUrl);
                    if (string.Equals(next, baseUrl, StringComparison.OrdinalIgnoreCase)) break;
                }
            }
            return await Downloader.GetStringAsync(remote.Url, null, ct).ConfigureAwait(false);
        }

        public static bool IsInstalled(string mcDir, string versionId)
        {
            return File.Exists(Path.Combine(mcDir, "versions", versionId, versionId + ".json"));
        }

        /// <summary>
        /// 只准备「文件」：客户端 jar 落到指定路径，libraries / assets 补齐，不创建任何版本目录。
        /// 模组版合并安装时用它，这样 versions/ 下只会有一个版本。
        /// </summary>
        public static async Task DownloadFilesAsync(string mcDir, Dictionary<string, object> node, string clientJarDest,
            Action<double, string> progress, Action<string> log, CancellationToken ct)
        {
            var jobs = new List<Job>();

            string versionId = Json.GetStr(node, "id");
            string clientUrl = Json.GetStr(node, "downloads.client.url");
            if (!string.IsNullOrEmpty(clientUrl))
                jobs.Add(new Job(Mirror.ClientJar(versionId), clientJarDest,
                    Json.Long(Json.Get(node, "downloads.client.size")), clientUrl));

            string librariesDir = Path.Combine(mcDir, "libraries");
            var libraries = Json.GetArr(node, "libraries");
            if (libraries != null)
            {
                foreach (object raw in libraries)
                {
                    var lib = Json.Obj(raw);
                    string path = Json.GetStr(lib, "downloads.artifact.path");
                    string url = Json.GetStr(lib, "downloads.artifact.url");
                    if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(url)) continue;
                    jobs.Add(new Job(Mirror.Library(url), Path.Combine(librariesDir, path.Replace('/', '\\')),
                        Json.Long(Json.Get(lib, "downloads.artifact.size")), url));

                    var classifiers = Json.GetObj(lib, "downloads.classifiers");
                    if (classifiers == null) continue;
                    foreach (var kv in classifiers)
                    {
                        if (!kv.Key.StartsWith("natives-windows", StringComparison.OrdinalIgnoreCase)) continue;
                        string cPath = Json.GetStr(kv.Value, "path");
                        string cUrl = Json.GetStr(kv.Value, "url");
                        if (string.IsNullOrEmpty(cPath) || string.IsNullOrEmpty(cUrl)) continue;
                        jobs.Add(new Job(Mirror.Library(cUrl), Path.Combine(librariesDir, cPath.Replace('/', '\\')),
                            Json.Long(Json.Get(kv.Value, "size")), cUrl));
                    }
                }
            }

            string assetIndexUrl = Json.GetStr(node, "assetIndex.url");
            string assetIndexId = Json.GetStr(node, "assetIndex.id");
            if (!string.IsNullOrEmpty(assetIndexUrl) && !string.IsNullOrEmpty(assetIndexId))
            {
                log("获取资源索引 " + assetIndexId);
                string indexText = await Downloader.GetStringAsync(assetIndexUrl, null, ct).ConfigureAwait(false);
                string indexDir = Path.Combine(mcDir, "assets", "indexes");
                Directory.CreateDirectory(indexDir);
                File.WriteAllText(Path.Combine(indexDir, assetIndexId + ".json"), indexText);

                var index = Json.ParseText(indexText);
                var objects = Json.GetObj(index, "objects");
                if (objects != null)
                {
                    string objectsDir = Path.Combine(mcDir, "assets", "objects");
                    foreach (var kv in objects)
                    {
                        string hash = Json.GetStr(kv.Value, "hash");
                        if (string.IsNullOrEmpty(hash) || hash.Length < 2) continue;
                        jobs.Add(new Job(Mirror.Asset(hash),
                            Path.Combine(objectsDir, hash.Substring(0, 2), hash),
                            Json.Long(Json.Get(kv.Value, "size")),
                            "https://resources.download.minecraft.net/" + hash.Substring(0, 2) + "/" + hash));
                    }
                }
            }

            await DownloadJobsAsync(jobs, progress, log, ct).ConfigureAwait(false);
        }

        public static async Task<string> InstallAsync(string mcDir, RemoteVersion remote,
            Action<string> log, Action<double, string> progress, CancellationToken ct)
        {
            log($"获取 {remote.Id} 的版本元数据（镜像优先）");
            string jsonText = await FetchVersionJsonAsync(remote, ct).ConfigureAwait(false);
            var node = Json.ParseText(jsonText);

            string id = Json.GetStr(node, "id") ?? remote.Id;
            string versionDir = Path.Combine(mcDir, "versions", id);
            if (File.Exists(Path.Combine(versionDir, id + ".json")))
                throw new InvalidOperationException($"版本 {id} 已经存在，不覆盖（要重装先手动删掉那个版本目录）。");

            Directory.CreateDirectory(versionDir);
            File.WriteAllText(Path.Combine(versionDir, id + ".json"), jsonText);
            progress(2, "版本 JSON 已保存");

            await DownloadFilesAsync(mcDir, node, Path.Combine(versionDir, id + ".jar"),
                progress, log, ct).ConfigureAwait(false);

            progress(100, $"完成：{id}");
            log($"原版 {id} 安装完成");
            return id;
        }

        private class Job
        {
            public Job(string url, string dest, long size, string fallbackUrl = null)
            {
                Url = url;
                Dest = dest;
                Size = size;
                FallbackUrl = fallbackUrl;
            }

            public string Url { get; }
            public string Dest { get; }
            public long Size { get; }
            public string FallbackUrl { get; }
        }

        private static async Task DownloadJobsAsync(List<Job> jobs, Action<double, string> progress,
            Action<string> log, CancellationToken ct)
        {
            if (jobs.Count == 0) return;

            long total = jobs.Sum(j => Math.Max(0, j.Size));
            long done = 0;
            int finished = 0;
            string lastError = null;

            using (var semaphore = new SemaphoreSlim(16))
            {
                var tasks = jobs.Select(async job =>
                {
                    await semaphore.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        if (File.Exists(job.Dest))
                        {
                            long length = new FileInfo(job.Dest).Length;
                            if (job.Size <= 0 || length == job.Size)
                            {
                                Interlocked.Add(ref done, Math.Max(0, job.Size));
                                Interlocked.Increment(ref finished);
                                return;
                            }
                        }

                        try
                        {
                            await Downloader.DownloadAsync(job.Url, job.Dest, null, ct).ConfigureAwait(false);
                        }
                        catch (Exception) when (!string.IsNullOrEmpty(job.FallbackUrl) && job.FallbackUrl != job.Url)
                        {
                            // 镜像失败就回官方源
                            await Downloader.DownloadAsync(job.FallbackUrl, job.Dest, null, ct).ConfigureAwait(false);
                        }
                        Interlocked.Add(ref done, Math.Max(0, job.Size));
                        Interlocked.Increment(ref finished);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastError = Path.GetFileName(job.Dest) + "：" + ex.Message;
                    }
                    finally
                    {
                        semaphore.Release();
                    }
                }).ToList();

                var all = Task.WhenAll(tasks);
                long lastDone = 0;
                var lastTick = DateTime.UtcNow;
                while (!all.IsCompleted)
                {
                    long nowDone = Volatile.Read(ref done);
                    var tick = DateTime.UtcNow;
                    double seconds = Math.Max(0.001, (tick - lastTick).TotalSeconds);
                    double mbps = Math.Max(0, (nowDone - lastDone) / 1048576.0 / seconds);
                    lastDone = nowDone;
                    lastTick = tick;

                    double percent = total > 0 ? Math.Min(99, nowDone * 100.0 / total) : 0;
                    progress(percent, $"{percent:F0}% · {Volatile.Read(ref finished)}/{jobs.Count} 个文件 · {mbps:F1} MB/s");
                    await Task.Delay(300, ct).ConfigureAwait(false);
                }
                await all.ConfigureAwait(false);
            }

            if (lastError != null) log("部分文件失败：" + lastError);
        }
    }
}
