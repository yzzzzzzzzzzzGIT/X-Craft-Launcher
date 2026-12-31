using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    /// <summary>CurseForge API（需要 API Key，从 console.curseforge.com 申请）。</summary>
    public static class CurseForge
    {
        public static string DefaultApiKey
        {
            get
            {
                string key = Environment.GetEnvironmentVariable("XCRAFT_CURSEFORGE_API_KEY");
                return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
            }
        }

        public static bool CanAccess(string apiKey) => !string.IsNullOrWhiteSpace(apiKey) || Mirror.UseModMirror;

        /// <summary>
        /// 搜索和文件信息使用同一条请求链。API Key 只发送给官方服务。
        /// </summary>
        private static string ApiText(string pathAndQuery, string apiKey)
            => ApiTextAsync(pathAndQuery, apiKey, CancellationToken.None).GetAwaiter().GetResult();

        private static async Task<string> ApiTextAsync(string pathAndQuery, string apiKey, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(apiKey) && Mirror.UseModMirror)
                return await Downloader.GetStringAsync(Mirror.CfApiMirror + pathAndQuery, null, token).ConfigureAwait(false);

            try
            {
                return await Downloader.GetStringWithHeaderAsync(Mirror.CfApiOfficial + pathAndQuery,
                    "x-api-key", apiKey, token).ConfigureAwait(false);
            }
            catch (System.Net.Http.HttpRequestException ex) when (Mirror.UseModMirror &&
                !ex.Message.StartsWith("401", StringComparison.Ordinal) && !ex.Message.StartsWith("403", StringComparison.Ordinal))
            {
                return await Downloader.GetStringAsync(Mirror.CfApiMirror + pathAndQuery, null, token).ConfigureAwait(false);
            }
        }

        /// <summary>同上，POST 版（指纹反查用）。</summary>
        private static string ApiPost(string pathAndQuery, string body, string apiKey)
        {
            Exception mirrorError = null;
            if (Mirror.UseModMirror)
            {
                try
                {
                    return Downloader.PostJsonAsync(Mirror.CfApiMirror + pathAndQuery, body).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    mirrorError = ex;
                }
            }

            if (string.IsNullOrWhiteSpace(apiKey) && mirrorError != null)
                throw new InvalidOperationException("CurseForge 默认服务请求失败：" + mirrorError.Message, mirrorError);

            try
            {
                return Downloader.PostAsync(Mirror.CfApiOfficial + pathAndQuery, body, "application/json",
                    null, CancellationToken.None, "x-api-key", apiKey).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                if (mirrorError != null)
                    throw new InvalidOperationException(
                        "CurseForge 镜像和官方源都失败：镜像 " + mirrorError.Message + "；官方 " + ex.Message, ex);
                throw;
            }
        }
        public const int GameIdMinecraft = 432;

        // 分类 id：6=Mods 12=ResourcePacks 17=Worlds 4471=Modpacks 6552=Shaders 6945=DataPacks
        public static int ClassIdOf(string projectType)
        {
            switch (projectType)
            {
                case "mod": return 6;
                case "resourcepack": return 12;
                case "world": return 17;
                case "modpack": return 4471;
                case "shader": return 6552;
                case "datapack": return 6945;
                default: return 6;
            }
        }

        // 加载器：1=Forge 4=Fabric 5=Quilt 6=NeoForge
        public static int? LoaderOf(string loader)
        {
            switch ((loader ?? "").ToLowerInvariant())
            {
                case "forge": return 1;
                case "fabric": return 4;
                case "quilt": return 5;
                case "neoforge": return 6;
                default: return null;
            }
        }

        /// <summary>classId → 游戏目录里的子文件夹；返回 null 表示不该往实例里放。</summary>
        public static string SubDirOfClassId(int classId)
        {
            switch (classId)
            {
                case 6: return "mods";
                case 12: return "resourcepacks";
                case 6552: return "shaderpacks";
                case 6945: return "datapacks";
                default: return null;
            }
        }

        /// <summary>查项目的 classId（整合包清单只给 projectID，落点靠它判断）。</summary>
        public static int FetchClassId(string apiKey, int projectId)
        {
            string text = ApiText("/mods/" + projectId, apiKey);
            return Json.Int(Json.Get(Json.ParseText(text), "data.classId"), 6);
        }

        /// <summary>查某个文件的文件名与下载地址。</summary>
        public static bool FetchFile(string apiKey, int projectId, int fileId, out string fileName, out string url)
        {
            fileName = null;
            url = null;
            string text = ApiText("/mods/" + projectId + "/files/" + fileId, apiKey);
            var data = Json.GetObj(Json.ParseText(text), "data");
            if (data == null) return false;
            fileName = Json.GetStr(data, "fileName");
            url = Json.GetStr(data, "downloadUrl");
            if (string.IsNullOrEmpty(url) && !string.IsNullOrEmpty(fileName))
            {
                string more = ApiText("/mods/" + projectId + "/files/" + fileId + "/download-url", apiKey);
                url = Json.GetStr(Json.ParseText(more), "data");
            }
            return !string.IsNullOrEmpty(url) && !string.IsNullOrEmpty(fileName);
        }

        /// <summary>
        /// 按 murmur2 指纹批量反查文件（导出整合包用）：POST /v1/fingerprints。
        /// 返回 指纹 → (projectID, fileID)；查不到的不在字典里。
        /// </summary>
        public static Dictionary<uint, CurseForgeMatch> LookupFingerprints(string apiKey, IList<uint> fingerprints)
        {
            var map = new Dictionary<uint, CurseForgeMatch>();
            if (!CanAccess(apiKey) || fingerprints == null || fingerprints.Count == 0) return map;

            var body = new StringBuilder();
            body.Append("{\"fingerprints\":[");
            for (int i = 0; i < fingerprints.Count; i++)
            {
                if (i > 0) body.Append(',');
                body.Append(fingerprints[i]);
            }
            body.Append("]}");

            // PostAsync 签名是 (url, body, contentType, bearer, ct, headerName, headerValue)，
            // 这里必须把 "x-api-key" 和 apiKey 两个参数分开传；原先只传了 apiKey，
            // 它被当成 headerName，headerValue 为 null，请求根本没带鉴权头。
            string text = ApiPost("/fingerprints", body.ToString(), apiKey);
            return ParseFingerprintResponse(text, fingerprints);
        }

        /// <summary>解析 POST /v1/fingerprints 的返回；也接受 PCL 用的 /fingerprints/432 变体。</summary>
        public static Dictionary<uint, CurseForgeMatch> ParseFingerprintResponse(string text, IList<uint> asked)
        {
            var map = new Dictionary<uint, CurseForgeMatch>();
            var root = Json.ParseText(text);
            var matches = Json.GetArr(root, "data.exactMatches");
            if (matches == null) return map;

            foreach (object raw in matches)
            {
                var entry = Json.Obj(raw);
                if (entry == null) continue;
                var file = Json.GetObj(entry, "file");
                if (file == null) continue;

                uint hash = (uint)Json.Long(Json.Get(file, "fileFingerprint"));
                int fileId = Json.Int(Json.Get(file, "id"));
                int projectId = Json.Int(Json.Get(file, "modId"));
                if (fileId == 0) fileId = Json.Int(Json.Get(entry, "id"));
                if (hash == 0 || projectId == 0) continue;

                map[hash] = new CurseForgeMatch
                {
                    ProjectId = projectId,
                    FileId = fileId,
                    FileName = Json.GetStr(file, "fileName")
                };
            }

            // 返回里没带 fingerprint 时，按顺序跟请求的指纹对齐（CF 保证 exactMatches 与请求同序）
            if (map.Count == 0 && asked != null)
            {
                int i = 0;
                foreach (object raw in matches)
                {
                    if (i >= asked.Count) break;
                    var entry = Json.Obj(raw);
                    var file = entry == null ? null : Json.GetObj(entry, "file");
                    if (file == null) { i++; continue; }
                    map[asked[i]] = new CurseForgeMatch
                    {
                        ProjectId = Json.Int(Json.Get(file, "modId")),
                        FileId = Json.Int(Json.Get(file, "id")),
                        FileName = Json.GetStr(file, "fileName")
                    };
                    i++;
                }
            }
            return map;
        }

        /// <summary>CurseForge 的一个文件（列表 / 详情用）。</summary>
        public class CfFile
        {
            public int Id { get; set; }
            public string FileName { get; set; }
            public string DisplayName { get; set; }
            public string DownloadUrl { get; set; }
            public long FileLength { get; set; }
            public readonly List<string> GameVersions = new List<string>();
            public readonly List<string> Loaders = new List<string>();

            public override string ToString() { return DisplayName ?? FileName ?? ("file-" + Id); }
        }

        public class CfProject
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Slug { get; set; }
            public string IconUrl { get; set; }
            public string Summary { get; set; }
            public string WebsiteUrl { get; set; }
            public string Author { get; set; }
            public long Downloads { get; set; }
            public string DisplayName => ZhNames.DisplayName(Slug, Name);
            public string DisplayDescription => ZhNames.Lookup(Slug, Name)?.DescZh ?? Summary;

            public string DownloadsText => Downloads >= 1000000
                ? (Downloads / 1000000.0).ToString("F1") + "M"
                : (Downloads / 1000.0).ToString("F1") + "k";

            public override string ToString() => Name;
        }

        public static List<CfProject> Search(string apiKey, string query, string projectType,
            string gameVersion, string loader)
            => SearchPageAsync(apiKey, query, projectType, gameVersion, loader, 0, 20, CancellationToken.None)
                .GetAwaiter().GetResult().Items;

        private const int SearchLimit = 10000;

        internal static async Task<ResourcePage<CfProject>> SearchBedrockAsync(string key, string query, int offset,
            CancellationToken cancellation)
        {
            if (!CanAccess(key)) throw new InvalidOperationException("CurseForge 默认服务暂不可用。");
            const int bedrockGameId = 78022;
            int size = Math.Min(24, SearchLimit - offset);
            var url = "/mods/search?gameId=" + bedrockGameId + "&sortField=6&sortOrder=desc&pageSize=" + size +
                "&index=" + offset + "&searchFilter=" + Uri.EscapeDataString(query ?? "");
            return ParseSearchPage(await ApiTextAsync(url, key, cancellation).ConfigureAwait(false), offset, size);
        }

        public static async Task<ResourcePage<CfProject>> SearchPageAsync(string apiKey, string query, string projectType,
            string gameVersion, string loader, int offset, int limit, CancellationToken token)
        {
            if (!CanAccess(apiKey))
                throw new InvalidOperationException("CurseForge 默认服务暂不可用。");

            int pageSize = Math.Min(limit, SearchLimit - offset);
            var queryParts = new List<string>
            {
                "gameId=" + GameIdMinecraft,
                "classId=" + ClassIdOf(projectType),
                "pageSize=" + pageSize,
                "index=" + offset,
                "sortField=6",
                "sortOrder=desc",
                "searchFilter=" + Uri.EscapeDataString(query ?? "")
            };
            if (!string.IsNullOrEmpty(gameVersion))
                queryParts.Add("gameVersion=" + Uri.EscapeDataString(gameVersion));
            int? loaderType = LoaderOf(loader);
            if (loaderType.HasValue && projectType == "mod")
                queryParts.Add("modLoaderType=" + loaderType.Value);

            string text = await ApiTextAsync("/mods/search?" + string.Join("&", queryParts), apiKey, token)
                .ConfigureAwait(false);
            return ParseSearchPage(text, offset, pageSize);
        }

        internal static ResourcePage<CfProject> ParseSearchPage(string text, int offset, int pageSize)
        {
            var node = Json.ParseText(text);
            var data = Json.GetArr(node, "data") ?? Array.Empty<object>();
            var page = new ResourcePage<CfProject>();

            foreach (object raw in data)
            {
                var item = Json.Obj(raw);
                page.Items.Add(new CfProject
                {
                    Id = Json.Int(Json.Get(item, "id")),
                    Name = Json.GetStr(item, "name"),
                    Slug = Json.GetStr(item, "slug"),
                    IconUrl = Json.GetStr(item, "logo.thumbnailUrl") ?? Json.GetStr(item, "logo.url"),
                    Summary = Json.GetStr(item, "summary"),
                    WebsiteUrl = Json.GetStr(item, "links.websiteUrl"),
                    Author = Json.GetStr(item, "authors.0.name") ?? Json.GetStr(item, "author"),
                    Downloads = Json.Long(Json.Get(item, "downloadCount"))
                });
            }
            int next = offset + data.Length;
            object total = Json.Get(node, "pagination.totalCount");
            if (data.Length > 0 && next < SearchLimit &&
                (total != null ? next < Json.Int(total) : data.Length == pageSize))
                page.NextOffset = next;
            return page;
        }

        /// <summary>拿该项目当前游戏版本下最新的一个文件下载地址。</summary>
        public static string ResolveFileUrl(string apiKey, CfProject project, string gameVersion, string loader,
            out string fileName)
        {
            var file = ResolveFileAsync(apiKey, project, gameVersion, loader, CancellationToken.None).GetAwaiter().GetResult();
            fileName = file?.FileName;
            return file?.DownloadUrl;
        }

        private static async Task<CfFile> ResolveFileAsync(string apiKey, CfProject project, string gameVersion,
            string loader, CancellationToken token)
        {
            var queryParts = new List<string> { "pageSize=20" };
            if (!string.IsNullOrEmpty(gameVersion))
                queryParts.Add("gameVersion=" + Uri.EscapeDataString(gameVersion));
            int? loaderType = LoaderOf(loader);
            if (loaderType.HasValue) queryParts.Add("modLoaderType=" + loaderType.Value);

            string text = await ApiTextAsync("/mods/" + project.Id + "/files?" + string.Join("&", queryParts),
                apiKey, token).ConfigureAwait(false);
            var node = Json.ParseText(text);
            var files = Json.GetArr(node, "data");
            if (files == null || files.Length == 0) return null;

            var file = Json.Obj(files[0]);
            string fileName = Json.GetStr(file, "fileName") ?? ("curseforge-" + project.Id + ".jar");
            string download = Json.GetStr(file, "downloadUrl");
            if (string.IsNullOrEmpty(download))
            {
                int fileId = Json.Int(Json.Get(file, "id"));
                string urlText = await ApiTextAsync("/mods/" + project.Id + "/files/" + fileId + "/download-url",
                    apiKey, token).ConfigureAwait(false);
                download = Json.GetStr(Json.ParseText(urlText), "data");
            }
            return new CfFile { FileName = fileName, DownloadUrl = download };
        }

        /// <summary>列出一个项目的文件（详情面板的版本下拉）。</summary>
        public static List<CfFile> ListFiles(string apiKey, int projectId, string gameVersion, string loader)
        {
            if (!CanAccess(apiKey) || projectId <= 0) return new List<CfFile>();

            var queryParts = new List<string> { "pageSize=50" };
            if (!string.IsNullOrEmpty(gameVersion))
                queryParts.Add("gameVersion=" + Uri.EscapeDataString(gameVersion));
            int? loaderType = LoaderOf(loader);
            if (loaderType.HasValue) queryParts.Add("modLoaderType=" + loaderType.Value);

            return ParseFiles(ApiText("/mods/" + projectId + "/files?" + string.Join("&", queryParts), apiKey));
        }

        /// <summary>解析 /mods/{id}/files 的返回；gameVersions 里的数字串归到游戏版本，其余归到加载器。</summary>
        public static List<CfFile> ParseFiles(string text)
        {
            var list = new List<CfFile>();
            if (string.IsNullOrEmpty(text)) return list;
            Dictionary<string, object> root;
            try
            {
                root = Json.ParseText(text);
            }
            catch
            {
                return list;
            }
            var files = Json.GetArr(root, "data");
            if (files == null) return list;

            foreach (object raw in files)
            {
                var node = Json.Obj(raw);
                if (node == null) continue;
                var file = new CfFile
                {
                    Id = Json.Int(Json.Get(node, "id")),
                    FileName = Json.GetStr(node, "fileName"),
                    DisplayName = Json.GetStr(node, "displayName"),
                    DownloadUrl = Json.GetStr(node, "downloadUrl"),
                    FileLength = Json.Long(Json.Get(node, "fileLength"))
                };
                var games = Json.GetArr(node, "gameVersions");
                if (games != null)
                {
                    foreach (object g in games)
                    {
                        string value = Json.Str(g);
                        if (string.IsNullOrEmpty(value)) continue;
                        if (ResourceCatalog.IsVersionLike(value)) file.GameVersions.Add(value);
                        else if (LoaderOf(value).HasValue) file.Loaders.Add(value.ToLowerInvariant());
                    }
                }
                if (file.Id == 0) continue;
                list.Add(file);
            }
            return list;
        }

        /// <summary>按文件 id 直接下（详情里选定的那个版本）。</summary>
        public static async Task<string> DownloadFileAsync(string apiKey, int projectId, int fileId,
            string fileName, string targetDir, Action<double, string> progress, CancellationToken ct)
        {
            if (!CanAccess(apiKey))
                throw new InvalidOperationException("CurseForge 默认服务暂不可用。");

            string name = fileName;
            string url = null;
            var cached = Cache(apiKey, projectId, fileId);
            if (cached != null)
            {
                url = cached.DownloadUrl;
                if (string.IsNullOrEmpty(name)) name = cached.FileName;
            }
            if (string.IsNullOrEmpty(url))
                FetchFile(apiKey, projectId, fileId, out name, out url);
            if (string.IsNullOrEmpty(url))
                throw new InvalidOperationException("CurseForge 没给出这个文件的下载地址（可能作者禁止第三方下载）。");

            Directory.CreateDirectory(targetDir);
            if (string.IsNullOrWhiteSpace(name)) name = "curseforge-" + fileId + ".jar";
            if (name != Path.GetFileName(name) || name == "." || name == ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidOperationException("CurseForge 返回了无效的文件名。");
            string dest = Path.Combine(targetDir, name);
            progress?.Invoke(5, "下载 " + Path.GetFileName(dest));
            await Downloader.DownloadAsync(url, dest, null, ct).ConfigureAwait(false);
            progress?.Invoke(100, "完成");
            return dest;
        }

        private static readonly Dictionary<string, CfFile> FileCache =
            new Dictionary<string, CfFile>(StringComparer.OrdinalIgnoreCase);

        private static CfFile Cache(string apiKey, int projectId, int fileId)
        {
            lock (FileCache)
            {
                CfFile file;
                return FileCache.TryGetValue(projectId + "/" + fileId, out file) ? file : null;
            }
        }

        public static void CacheFiles(int projectId, IEnumerable<CfFile> files)
        {
            if (files == null) return;
            lock (FileCache)
            {
                foreach (CfFile file in files)
                {
                    if (file != null) FileCache[projectId + "/" + file.Id] = file;
                }
            }
        }

        public static async Task<string> DownloadAsync(string apiKey, CfProject project, string gameVersion,
            string loader, string targetDir, Action<double, string> progress, CancellationToken ct)
        {
            var file = await ResolveFileAsync(apiKey, project, gameVersion, loader, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(file?.DownloadUrl))
                throw new InvalidOperationException("没有找到适配当前版本 / 加载器的文件。");

            string fileName = Path.GetFileName(file.FileName);
            if (string.IsNullOrWhiteSpace(fileName) || fileName == "." || fileName == "..")
                throw new InvalidOperationException("CurseForge 返回了无效的文件名。");
            Directory.CreateDirectory(targetDir);
            string dest = Path.Combine(targetDir, fileName);
            progress?.Invoke(5, "下载 " + fileName);
            await Downloader.DownloadAsync(file.DownloadUrl, dest, null, ct).ConfigureAwait(false);
            progress?.Invoke(100, "完成");
            return dest;
        }
    }
}
