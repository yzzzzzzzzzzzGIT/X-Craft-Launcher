using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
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

        public string DisplayName => Id;
        public string IconPath => GameVersion.IconFor(Type, versionId: Id);

        public string TypeText => GameVersion.TypeName(Type);

        /// <summary>列表左侧小方块里的字：正式版 / 快照 / 旧版本。</summary>
        public string Badge =>
            string.Equals(Type, "release", StringComparison.OrdinalIgnoreCase) ? "正"
            : string.Equals(Type, "snapshot", StringComparison.OrdinalIgnoreCase) ? "快"
            : "旧";

        public string DateText => string.IsNullOrEmpty(ReleaseTime) ? "" : ReleaseTime.Substring(0, 10);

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

        /// <summary>拉 manifest：所选源不可用时回官方地址。</summary>
        public static string FetchManifestText()
        {
            return FetchMetadataAsync(Mirror.Manifest, ManifestUrl, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>在 manifest 里按 id 找版本（整合包只写了版本号，URL 得从这里拿）。</summary>
        public static RemoteVersion FindVersion(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            var list = FetchVersions();
            return list.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>版本 json：使用所选源，镜像不可用时回官方 URL。</summary>
        public static Task<string> FetchVersionJsonAsync(RemoteVersion remote, CancellationToken ct)
            => FetchMetadataAsync(Mirror.IsOfficial ? remote.Url : Mirror.VersionJson(remote.Id), remote.Url, ct);

        private static async Task<string> FetchMetadataAsync(string url, string official, CancellationToken ct)
        {
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(8));
                    return await Downloader.GetStringAsync(url, null, timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested && url != official)
            {
                return await Downloader.GetStringAsync(official, null, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new IOException("获取游戏版本信息超时。");
            }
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
                jobs.Add(new Job(Mirror.IsOfficial ? clientUrl : Mirror.ClientJar(versionId), clientJarDest,
                    Json.Long(Json.Get(node, "downloads.client.size")), clientUrl, Json.GetStr(node, "downloads.client.sha1")));

            string librariesDir = Path.Combine(mcDir, "libraries");
            var libraries = Json.GetArr(node, "libraries");
            if (libraries != null)
            {
                foreach (object raw in libraries)
                {
                    var lib = Json.Obj(raw);
                    if (lib == null || !VersionSpec.IsAllowed(lib, null)) continue;
                    string path = Json.GetStr(lib, "downloads.artifact.path");
                    string url = Json.GetStr(lib, "downloads.artifact.url");
                    if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(url))
                        jobs.Add(new Job(Mirror.Library(url), Path.Combine(librariesDir, path.Replace('/', '\\')),
                            Json.Long(Json.Get(lib, "downloads.artifact.size")), url, Json.GetStr(lib, "downloads.artifact.sha1")));

                    var classifiers = Json.GetObj(lib, "downloads.classifiers");
                    if (classifiers == null) continue;
                    foreach (var kv in classifiers)
                    {
                        if (!kv.Key.StartsWith("natives-windows", StringComparison.OrdinalIgnoreCase)) continue;
                        string cPath = Json.GetStr(kv.Value, "path");
                        string cUrl = Json.GetStr(kv.Value, "url");
                        if (string.IsNullOrEmpty(cPath) || string.IsNullOrEmpty(cUrl)) continue;
                        jobs.Add(new Job(Mirror.Library(cUrl), Path.Combine(librariesDir, cPath.Replace('/', '\\')),
                            Json.Long(Json.Get(kv.Value, "size")), cUrl, Json.GetStr(kv.Value, "sha1")));
                    }
                }
            }

            string assetIndexUrl = Json.GetStr(node, "assetIndex.url");
            string assetIndexId = Json.GetStr(node, "assetIndex.id");
            if (!string.IsNullOrEmpty(assetIndexUrl) && !string.IsNullOrEmpty(assetIndexId))
            {
                log("获取资源索引 " + assetIndexId);
                string indexPath = Path.Combine(mcDir, "assets", "indexes", assetIndexId + ".json");
                string indexHash = Json.GetStr(node, "assetIndex.sha1");
                if (!File.Exists(indexPath) || string.IsNullOrEmpty(indexHash) ||
                    !Downloader.MatchesHash(indexPath, indexHash))
                {
                    await DownloadJobAsync(new Job(Mirror.AssetIndex(assetIndexUrl), indexPath,
                        Json.Long(Json.Get(node, "assetIndex.size")), assetIndexUrl, indexHash), null, ct).ConfigureAwait(false);
                }

                var index = Json.ParseFile(indexPath);
                var objects = Json.GetObj(index, "objects");
                if (objects != null)
                {
                    string objectsDir = Path.Combine(mcDir, "assets", "objects");
                    foreach (var kv in objects)
                    {
                        string hash = Json.GetStr(kv.Value, "hash");
                        if (string.IsNullOrEmpty(hash) || hash.Length < 2) continue;
                        string url = "https://resources.download.minecraft.net/" + hash.Substring(0, 2) + "/" + hash;
                        jobs.Add(new Job(Mirror.IsOfficial ? url : Mirror.Asset(hash),
                            Path.Combine(objectsDir, hash.Substring(0, 2), hash),
                            Json.Long(Json.Get(kv.Value, "size")),
                            url, hash));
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

            await DownloadFilesAsync(mcDir, node, Path.Combine(versionDir, id + ".jar"),
                progress, log, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            string versionJson = Path.Combine(versionDir, id + ".json");
            string staging = versionJson + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                File.WriteAllText(staging, jsonText);
                ct.ThrowIfCancellationRequested();
                File.Move(staging, versionJson);
            }
            finally
            {
                try { File.Delete(staging); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            progress(100, $"完成：{id}");
            log($"原版 {id} 安装完成");
            return id;
        }

        private class Job
        {
            public Job(string url, string dest, long size, string fallbackUrl, string sha1)
            {
                Url = url;
                Dest = dest;
                Size = size;
                FallbackUrl = fallbackUrl;
                Sha1 = sha1;
            }

            public string Url { get; }
            public string Dest { get; }
            public long Size { get; }
            public string FallbackUrl { get; }
            public string Sha1 { get; }
        }

        private static async Task DownloadJobAsync(Job job, Action<long> progress, CancellationToken ct)
        {
            try
            {
                await Downloader.DownloadGameFileAsync(job.Url, job.Dest, job.Size, job.Sha1, progress, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception) when (!ct.IsCancellationRequested && job.FallbackUrl != job.Url)
            {
                progress?.Invoke(0);
                await Downloader.DownloadGameFileAsync(job.FallbackUrl, job.Dest, job.Size, job.Sha1, progress, ct)
                    .ConfigureAwait(false);
            }
        }

        private static async Task DownloadJobsAsync(List<Job> jobs, Action<double, string> progress,
            Action<string> log, CancellationToken ct)
        {
            var pending = jobs.GroupBy(j => j.Dest, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Where(job =>
                {
                    ct.ThrowIfCancellationRequested();
                    return !File.Exists(job.Dest) || (job.Size > 0 && new FileInfo(job.Dest).Length != job.Size) ||
                        !Downloader.MatchesHash(job.Dest, job.Sha1);
                })
                .OrderByDescending(job => job.Size).ToArray();
            if (pending.Length == 0) return;

            long total = pending.Sum(job => Math.Max(0, job.Size));
            long transferred = 0;
            long received = 0;
            int finished = 0;
            int next = -1;
            string firstError = null;
            var timer = Stopwatch.StartNew();
            long lastTick = -300;
            long lastReceived = 0;

            async Task Worker()
            {
                while (Volatile.Read(ref firstError) == null)
                {
                    ct.ThrowIfCancellationRequested();
                    int index = Interlocked.Increment(ref next);
                    if (index >= pending.Length) return;
                    Job job = pending[index];
                    long previous = 0;
                    try
                    {
                        await DownloadJobAsync(job, bytes =>
                        {
                            long delta = bytes - previous;
                            previous = bytes;
                            Interlocked.Add(ref transferred, delta);
                            if (delta > 0) Interlocked.Add(ref received, delta);
                            long now = timer.ElapsedMilliseconds;
                            long previousTick = Volatile.Read(ref lastTick);
                            if (now - previousTick < 300 ||
                                Interlocked.CompareExchange(ref lastTick, now, previousTick) != previousTick) return;

                            long currentReceived = Volatile.Read(ref received);
                            double mbps = (currentReceived - Interlocked.Exchange(ref lastReceived, currentReceived))
                                / 1048576.0 * 1000 / (now - previousTick);
                            int count = Volatile.Read(ref finished);
                            double percent = total > 0 ? Math.Min(99, Volatile.Read(ref transferred) * 100.0 / total)
                                : count * 100.0 / pending.Length;
                            progress(percent, $"{percent:F0}% · {count}/{pending.Length} 个文件 · {mbps:F1} MB/s");
                        }, ct).ConfigureAwait(false);
                        Interlocked.Increment(ref finished);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        Interlocked.CompareExchange(ref firstError,
                            Path.GetFileName(job.Dest) + "：" + ex.Message, null);
                    }
                }
            }

            log($"下载 {pending.Length} 个游戏文件");
            await Task.WhenAll(Enumerable.Range(0, Math.Min(32, pending.Length)).Select(_ => Worker())).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (firstError != null) throw new IOException("游戏文件下载失败：" + firstError);
        }
    }
}
