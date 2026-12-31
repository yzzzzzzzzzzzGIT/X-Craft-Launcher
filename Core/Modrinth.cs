using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    public class ModrinthProject
    {
        public string Id { get; set; }
        public string Slug { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string IconUrl { get; set; }
        public string ProjectType { get; set; }
        public string Author { get; set; }
        public long Downloads { get; set; }
        public string DisplayName => ZhNames.DisplayName(Slug, Title);
        public string DisplayDescription => ZhNames.Lookup(Slug, Title)?.DescZh ?? Description;
        /// <summary>搜索结果里带的游戏版本列表（不需要再查 /version）。</summary>
        public readonly List<string> Versions = new List<string>();
        /// <summary>搜索结果里带的加载器（来自 categories 里的 fabric/forge/neoforge/quilt）。</summary>
        public readonly List<string> Loaders = new List<string>();

        public string DownloadsText => Downloads >= 1000000
            ? (Downloads / 1000000.0).ToString("F1") + "M"
            : (Downloads / 1000.0).ToString("F1") + "k";

        public override string ToString() => Title;
    }

    public class ModDependency
    {
        public string ProjectId { get; set; }
        public string VersionId { get; set; }
        public string FileName { get; set; }
        /// <summary>required / optional / incompatible / embedded</summary>
        public string Type { get; set; }
    }

    public class ModVersion
    {
        public string Id { get; set; }
        public string ProjectId { get; set; }
        public string Name { get; set; }
        public string VersionNumber { get; set; }
        public string GameVersions { get; set; }
        /// <summary>逗号分隔的加载器（fabric / forge / neoforge / quilt / vanilla）。</summary>
        public string Loaders { get; set; }
        public string FileName { get; set; }
        public string Url { get; set; }
        public string Sha1 { get; set; }
        public long Size { get; set; }
        public readonly List<ModDependency> Dependencies = new List<ModDependency>();

        public override string ToString() => VersionNumber ?? Name ?? Id;
    }

    /// <summary>Modrinth 搜索 + 下载（免费公开 API，无需 key）。</summary>
    public static class Modrinth
    {
        private const string Api = "https://api.modrinth.com/v2";

        public static List<ModrinthProject> Search(string query, string projectType, string gameVersion, string loader)
            => SearchPageAsync(query, projectType, gameVersion, loader, 0, 20, CancellationToken.None)
                .GetAwaiter().GetResult().Items;

        public static async Task<ResourcePage<ModrinthProject>> SearchPageAsync(string query, string projectType,
            string gameVersion, string loader, int offset, int limit, CancellationToken token)
        {
            var facets = new List<string> { "[\"project_type:" + projectType + "\"]" };
            if (!string.IsNullOrEmpty(gameVersion))
                facets.Add("[\"versions:" + gameVersion + "\"]");
            if (!string.IsNullOrEmpty(loader))
                facets.Add("[\"categories:" + loader + "\"]");

            string url = Api + "/search?limit=" + limit + "&offset=" + offset +
                         "&index=" + (string.IsNullOrEmpty(query) ? "downloads" : "relevance") +
                         "&query=" + Uri.EscapeDataString(query ?? "") +
                         "&facets=" + Uri.EscapeDataString("[" + string.Join(",", facets) + "]");

            string text = await Downloader.GetStringAsync(url, null, token).ConfigureAwait(false);
            return ParseSearchPage(text, offset, limit);
        }

        internal static ResourcePage<ModrinthProject> ParseSearchPage(string text, int offset, int limit)
        {
            var node = Json.ParseText(text);
            var hits = Json.GetArr(node, "hits") ?? Array.Empty<object>();
            var page = new ResourcePage<ModrinthProject>();

            foreach (object raw in hits)
            {
                var item = Json.Obj(raw);
                var project = new ModrinthProject
                {
                    Id = Json.GetStr(item, "project_id"),
                    Slug = Json.GetStr(item, "slug"),
                    Title = Json.GetStr(item, "title"),
                    Description = Json.GetStr(item, "description"),
                    IconUrl = Json.GetStr(item, "icon_url"),
                    ProjectType = Json.GetStr(item, "project_type"),
                    Author = Json.GetStr(item, "author"),
                    Downloads = Json.Long(Json.Get(item, "downloads"))
                };
                var versions = Json.GetArr(item, "versions");
                if (versions != null)
                {
                    foreach (object v in versions) project.Versions.Add(Json.Str(v));
                }
                var categories = Json.GetArr(item, "categories");
                if (categories != null)
                {
                    foreach (object c in categories)
                    {
                        string name = (Json.Str(c) ?? "").ToLowerInvariant();
                        if (name == "fabric" || name == "forge" || name == "neoforge" || name == "quilt")
                            project.Loaders.Add(name);
                    }
                }
                page.Items.Add(project);
            }
            int next = offset + hits.Length;
            object total = Json.Get(node, "total_hits");
            if (hits.Length > 0 && (total != null ? next < Json.Int(total) : hits.Length == limit))
                page.NextOffset = next;
            return page;
        }

        /// <summary>拿该项目在该版本/加载器下最新的一个文件。</summary>
        public static string ResolveFileUrl(ModrinthProject project, string gameVersion, string loader,
            out string fileName)
        {
            fileName = null;
            var version = PickVersion(ListVersions(project.Id, gameVersion, loader));
            if (version == null) return null;
            fileName = version.FileName ?? "download.jar";
            return version.Url;
        }

        /// <summary>列出一个项目在指定游戏版本 / 加载器下的所有版本（新的在前）。</summary>
        public static List<ModVersion> ListVersions(string projectIdOrSlug, string gameVersion, string loader)
        {
            if (string.IsNullOrEmpty(projectIdOrSlug)) return new List<ModVersion>();

            string url = Api + "/project/" + Uri.EscapeDataString(projectIdOrSlug) + "/version";
            var query = new List<string>();
            if (!string.IsNullOrEmpty(gameVersion))
                query.Add("game_versions=" + Uri.EscapeDataString("[\"" + gameVersion + "\"]"));
            if (!string.IsNullOrEmpty(loader))
                query.Add("loaders=" + Uri.EscapeDataString("[\"" + loader + "\"]"));
            if (query.Count > 0) url += "?" + string.Join("&", query);

            return ParseVersions(Downloader.GetString(url));
        }

        /// <summary>按版本 id 查（依赖里给的是 version_id）。</summary>
        public static ModVersion GetVersion(string versionId)
        {
            if (string.IsNullOrEmpty(versionId)) return null;
            try
            {
                return ParseVersion(Json.ParseText(Downloader.GetString(Api + "/version/" + Uri.EscapeDataString(versionId))));
            }
            catch
            {
                return null;
            }
        }

        public static List<ModVersion> ParseVersions(string text)
        {
            var list = new List<ModVersion>();
            var array = Json.Arr(Json.Ser.DeserializeObject(text));
            if (array == null) return list;
            foreach (object raw in array)
            {
                var version = ParseVersion(Json.Obj(raw));
                if (version != null) list.Add(version);
            }
            return list;
        }

        private static ModVersion ParseVersion(Dictionary<string, object> node)
        {
            if (node == null) return null;

            var version = new ModVersion
            {
                Id = Json.GetStr(node, "id"),
                ProjectId = Json.GetStr(node, "project_id"),
                Name = Json.GetStr(node, "name"),
                VersionNumber = Json.GetStr(node, "version_number")
            };

            var games = Json.GetArr(node, "game_versions");
            if (games != null)
                version.GameVersions = string.Join(", ", games.Select(g => Json.Str(g)));

            var loaders = Json.GetArr(node, "loaders");
            if (loaders != null)
                version.Loaders = string.Join(", ", loaders.Select(l => Json.Str(l)));

            var files = Json.GetArr(node, "files");
            if (files != null && files.Length > 0)
            {
                Dictionary<string, object> pick = null;
                foreach (object raw in files)
                {
                    var file = Json.Obj(raw);
                    if (file == null) continue;
                    if (pick == null) pick = file;
                    if (Json.Bool(Json.Get(file, "primary")))
                    {
                        pick = file;
                        break;
                    }
                }
                if (pick != null)
                {
                    version.FileName = Json.GetStr(pick, "filename");
                    version.Url = Json.GetStr(pick, "url");
                    version.Sha1 = Json.GetStr(pick, "hashes.sha1");
                    version.Size = Json.Long(Json.Get(pick, "size"));
                }
            }

            var deps = Json.GetArr(node, "dependencies");
            if (deps != null)
            {
                foreach (object raw in deps)
                {
                    var dep = Json.Obj(raw);
                    if (dep == null) continue;
                    version.Dependencies.Add(new ModDependency
                    {
                        ProjectId = Json.GetStr(dep, "project_id"),
                        VersionId = Json.GetStr(dep, "version_id"),
                        FileName = Json.GetStr(dep, "file_name"),
                        Type = Json.GetStr(dep, "dependency_type") ?? "required"
                    });
                }
            }

            return version;
        }

        /// <summary>按本地文件 sha1 反查是哪个项目的哪个版本（POST /version_files）。</summary>
        public static Dictionary<string, ModVersion> VersionsByHashes(IList<string> hashes)
        {
            var map = new Dictionary<string, ModVersion>(StringComparer.OrdinalIgnoreCase);
            if (hashes == null || hashes.Count == 0) return map;

            var clean = hashes.Where(h => !string.IsNullOrEmpty(h) && h.Length == 40)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (clean.Count == 0) return map;

            var body = new StringBuilder();
            body.Append("{\"algorithm\":\"sha1\",\"hashes\":[");
            for (int i = 0; i < clean.Count; i++)
            {
                if (i > 0) body.Append(',');
                body.Append('"').Append(clean[i]).Append('"');
            }
            body.Append("]}");

            string text = Downloader.PostJsonAsync(Api + "/version_files", body.ToString())
                .GetAwaiter().GetResult();
            var root = Json.ParseText(text);
            if (root == null) return map;

            foreach (var pair in root)
            {
                var version = ParseVersion(Json.Obj(pair.Value));
                if (version != null) map[pair.Key] = version;
            }
            return map;
        }

        public static ModVersion VersionByHash(string sha1)
        {
            var map = VersionsByHashes(new List<string> { sha1 });
            ModVersion value;
            return map.TryGetValue(sha1 ?? "", out value) ? value : null;
        }

        /// <summary>挑一个：清单已经按发布时间倒序，第一个就是最新。</summary>
        public static ModVersion PickVersion(IEnumerable<ModVersion> versions)
        {
            if (versions == null) return null;
            var list = versions.Where(v => v != null && !string.IsNullOrEmpty(v.Url)).ToList();
            if (list.Count == 0) return null;
            return list[0];
        }

        public static async Task<string> DownloadAsync(ModrinthProject project, string gameVersion, string loader,
            string targetDir, Action<double, string> progress, CancellationToken ct)
        {
            string fileName;
            string url = ResolveFileUrl(project, gameVersion, loader, out fileName);
            if (string.IsNullOrEmpty(url))
                throw new InvalidOperationException("没有找到适配当前版本 / 加载器的文件。");

            Directory.CreateDirectory(targetDir);
            string dest = Path.Combine(targetDir, fileName);
            progress?.Invoke(5, "下载 " + fileName);
            await Downloader.DownloadAsync(url, dest, null, ct).ConfigureAwait(false);
            progress?.Invoke(100, "完成");
            return dest;
        }
    }
}
