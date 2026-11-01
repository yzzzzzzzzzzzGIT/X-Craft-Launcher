using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    /// <summary>Modrinth 项目详情页用的数据：GET /v2/project/{id}，缓存 10 分钟。</summary>
    public class ModrinthDetail
    {
        public string Id;
        public string Slug;
        public string Title;
        public string Description;
        public string Body;
        public string IconUrl;
        public string ProjectType;
        public string Author;
        public string LicenseName;
        public string LicenseUrl;
        public string SourceUrl;
        public string IssuesUrl;
        public string WikiUrl;
        public string DiscordUrl;
        public string Updated;
        public long Downloads;
        public long Followers;
        public readonly List<string> Categories = new List<string>();
        public readonly List<string> Loaders = new List<string>();
        public readonly List<string> GameVersions = new List<string>();
        public readonly List<ModVersion> Versions = new List<ModVersion>();
        public ModVersion LatestVersion;

        public string DownloadsText => Format(Downloads);
        public string FollowersText => Format(Followers) + " 关注";
        public string AuthorText => string.IsNullOrEmpty(Author) ? "作者未知" : "by " + Author;

        public string TagsText
        {
            get
            {
                var tags = new List<string>();
                if (Categories.Count > 0) tags.AddRange(Categories.Select(TranslateCategory));
                return tags.Count == 0 ? "无标签" : string.Join(" · ", tags);
            }
        }

        public string LoadersText
        {
            get { return Loaders.Count == 0 ? "加载器未标注" : string.Join(" / ", Loaders.Select(DisplayLoader)); }
        }

        public string GameVersionsText
        {
            get
            {
                if (GameVersions.Count == 0) return "版本未标注";
                if (GameVersions.Count <= 4) return string.Join(" / ", GameVersions);
                return GameVersions[0] + " … " + GameVersions[GameVersions.Count - 1] +
                       "（共 " + GameVersions.Count + " 个）";
            }
        }

        public string VersionsText => Versions.Count + " 个版本";

        public string LatestText
        {
            get
            {
                if (LatestVersion == null) return "暂无可用版本";
                return "最新 " + (LatestVersion.VersionNumber ?? LatestVersion.Name ?? LatestVersion.Id);
            }
        }

        public string SummaryText => string.Format("{0} · {1} 次下载 · {2}",
            AuthorText, DownloadsText, LatestText);

        public string LinksText
        {
            get
            {
                var links = new List<string>();
                if (!string.IsNullOrEmpty(SourceUrl)) links.Add("源码 " + SourceUrl);
                if (!string.IsNullOrEmpty(IssuesUrl)) links.Add("问题 " + IssuesUrl);
                if (!string.IsNullOrEmpty(WikiUrl)) links.Add("Wiki " + WikiUrl);
                if (!string.IsNullOrEmpty(DiscordUrl)) links.Add("Discord " + DiscordUrl);
                if (!string.IsNullOrEmpty(LicenseName)) links.Add("协议 " + LicenseName);
                return links.Count == 0 ? "没有外链" : string.Join("\n", links);
            }
        }

        public string TypeText
        {
            get
            {
                switch ((ProjectType ?? "").ToLowerInvariant())
                {
                    case "mod": return "Mod";
                    case "modpack": return "整合包";
                    case "resourcepack": return "资源包";
                    case "shader": return "光影";
                    case "datapack": return "数据包";
                    case "plugin": return "插件";
                    default: return "项目";
                }
            }
        }

        public static string Format(long value)
        {
            if (value >= 100000000) return (value / 100000000.0).ToString("F1") + "亿";
            if (value >= 10000) return (value / 10000.0).ToString("F1") + "万";
            if (value >= 1000) return (value / 1000.0).ToString("F1") + "k";
            return value.ToString();
        }

        public static string DisplayLoader(string loader)
        {
            switch ((loader ?? "").ToLowerInvariant())
            {
                case "fabric": return "Fabric";
                case "forge": return "Forge";
                case "neoforge": return "NeoForge";
                case "quilt": return "Quilt";
                case "liteloader": return "LiteLoader";
                case "rift": return "Rift";
                case "vanilla": return "原版";
                case "bukkit": return "Bukkit";
                case "paper": return "Paper";
                case "purpur": return "Purpur";
                case "spigot": return "Spigot";
                case "folia": return "Folia";
                default: return loader;
            }
        }

        public static string TranslateCategory(string category)
        {
            switch ((category ?? "").ToLowerInvariant())
            {
                case "adventure": return "冒险";
                case "cursed": return "邪门";
                case "decoration": return "装饰";
                case "economy": return "经济";
                case "equipment": return "装备";
                case "food": return "食物";
                case "game-mechanics": return "游戏机制";
                case "library": return "前置库";
                case "magic": return "魔法";
                case "management": return "管理";
                case "minigame": return "小游戏";
                case "mobs": return "生物";
                case "optimization": return "优化";
                case "social": return "社交";
                case "storage": return "存储";
                case "technology": return "科技";
                case "transportation": return "交通";
                case "utility": return "实用";
                case "worldgen": return "世界生成";
                case "shaders": return "光影";
                case "fonts": return "字体";
                case "gui": return "界面";
                case "locale": return "语言";
                case "audio": return "音效";
                default: return category;
            }
        }
    }

    /// <summary>
    /// 项目详情的取数与缓存。10 分钟内同一个项目只打一次 API，
    /// 版本列表一起缓存，点选条目就能直接选版本下载。
    /// </summary>
    public static class ModrinthDetails
    {
        public const int TtlMinutes = 10;
        private const string Api = "https://api.modrinth.com/v2";

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, CacheItem> Cache =
            new Dictionary<string, CacheItem>(StringComparer.OrdinalIgnoreCase);

        private class CacheItem
        {
            public ModrinthDetail Detail;
            public DateTime At;
        }

        public static bool IsFresh(DateTime at, DateTime now)
        {
            if (at == default(DateTime)) return false;
            var age = now - at;
            return age >= TimeSpan.Zero && age.TotalMinutes < TtlMinutes;
        }

        public static bool TryGetCached(string key, out ModrinthDetail detail)
        {
            detail = null;
            if (string.IsNullOrEmpty(key)) return false;
            lock (Gate)
            {
                CacheItem item;
                if (!Cache.TryGetValue(key, out item)) return false;
                if (!IsFresh(item.At, DateTime.Now)) return false;
                detail = item.Detail;
                return true;
            }
        }

        public static void PutCached(string key, ModrinthDetail detail)
        {
            if (string.IsNullOrEmpty(key) || detail == null) return;
            lock (Gate) Cache[key] = new CacheItem { Detail = detail, At = DateTime.Now };
        }

        public static void ClearCache()
        {
            lock (Gate) Cache.Clear();
        }

        /// <summary>取详情（带缓存）。网络错误往外抛，界面自己显示。</summary>
        public static ModrinthDetail Get(string idOrSlug, bool includeVersions = true)
        {
            if (string.IsNullOrEmpty(idOrSlug)) return null;
            ModrinthDetail cached;
            if (TryGetCached(idOrSlug, out cached)) return cached;

            string json = Downloader.GetString(Api + "/project/" + Uri.EscapeDataString(idOrSlug));
            var detail = Parse(json);
            if (detail == null) return null;

            if (includeVersions)
            {
                try
                {
                    var versions = Modrinth.ListVersions(detail.Id ?? idOrSlug, null, null);
                    detail.Versions.Clear();
                    detail.Versions.AddRange(versions);
                    detail.LatestVersion = versions.FirstOrDefault(v => !string.IsNullOrEmpty(v.Url)) ??
                                           versions.FirstOrDefault();
                }
                catch
                {
                }
            }

            if (!string.IsNullOrEmpty(ParseTeamId(json)))
            {
                try
                {
                    detail.Author = FetchAuthor(ParseTeamId(json));
                }
                catch
                {
                }
            }

            PutCached(idOrSlug, detail);
            if (!string.IsNullOrEmpty(detail.Id)) PutCached(detail.Id, detail);
            if (!string.IsNullOrEmpty(detail.Slug)) PutCached(detail.Slug, detail);
            return detail;
        }

        public static async Task<ModrinthDetail> GetAsync(string idOrSlug, bool includeVersions = true,
            CancellationToken ct = default(CancellationToken))
        {
            return await Task.Run(() => Get(idOrSlug, includeVersions), ct).ConfigureAwait(false);
        }

        /// <summary>纯解析，自检直接喂 JSON。</summary>
        public static ModrinthDetail Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            Dictionary<string, object> node;
            try
            {
                node = Json.ParseText(json);
            }
            catch
            {
                return null;
            }
            if (node == null) return null;

            var detail = new ModrinthDetail
            {
                Id = Json.GetStr(node, "id"),
                Slug = Json.GetStr(node, "slug"),
                Title = Json.GetStr(node, "title"),
                Description = Json.GetStr(node, "description"),
                Body = Json.GetStr(node, "body"),
                IconUrl = Json.GetStr(node, "icon_url"),
                ProjectType = Json.GetStr(node, "project_type"),
                Downloads = Json.Long(Json.Get(node, "downloads")),
                Followers = Json.Long(Json.Get(node, "followers")),
                Updated = Json.GetStr(node, "updated"),
                SourceUrl = Json.GetStr(node, "source_url"),
                IssuesUrl = Json.GetStr(node, "issues_url"),
                WikiUrl = Json.GetStr(node, "wiki_url"),
                DiscordUrl = Json.GetStr(node, "discord_url"),
                LicenseName = Json.GetStr(node, "license.name"),
                LicenseUrl = Json.GetStr(node, "license.url")
            };

            FillList(detail.Categories, Json.GetArr(node, "categories"));
            FillList(detail.Loaders, Json.GetArr(node, "loaders"));
            FillList(detail.GameVersions, Json.GetArr(node, "game_versions"));
            if (detail.Title == null) detail.Title = detail.Slug ?? detail.Id;
            return detail;
        }

        public static string ParseTeamId(string json)
        {
            try
            {
                return Json.GetStr(Json.ParseText(json), "team");
            }
            catch
            {
                return null;
            }
        }

        /// <summary>团队成员的返回里挑 owner / 第一个成员当作者名。</summary>
        public static string ParseAuthorName(string json)
        {
            try
            {
                var array = Json.Arr(Json.Ser.DeserializeObject(json));
                if (array == null) return null;
                string fallback = null;
                foreach (object raw in array)
                {
                    var member = Json.Obj(raw);
                    if (member == null) continue;
                    string name = Json.GetStr(member, "user.username");
                    if (string.IsNullOrEmpty(name)) continue;
                    if (fallback == null) fallback = name;
                    if (string.Equals(Json.GetStr(member, "role"), "owner", StringComparison.OrdinalIgnoreCase))
                        return name;
                }
                return fallback;
            }
            catch
            {
                return null;
            }
        }

        public static string FetchAuthor(string teamId)
        {
            string json = Downloader.GetString(Api + "/team/" + Uri.EscapeDataString(teamId) + "/members");
            return ParseAuthorName(json);
        }

        /// <summary>按游戏版本 / 加载器筛版本，保持原有顺序（新的在前）。</summary>
        public static List<ModVersion> FilterVersions(IEnumerable<ModVersion> versions, string gameVersion, string loader)
        {
            var list = (versions ?? Enumerable.Empty<ModVersion>()).Where(v => v != null).ToList();
            if (!string.IsNullOrEmpty(gameVersion))
            {
                var filtered = list.Where(v => ContainsToken(v.GameVersions, gameVersion)).ToList();
                if (filtered.Count > 0) list = filtered;
            }
            if (!string.IsNullOrEmpty(loader))
            {
                var filtered = list.Where(v => ContainsToken(v.Loaders, loader)).ToList();
                if (filtered.Count > 0) list = filtered;
            }
            return list;
        }

        private static bool ContainsToken(string joined, string token)
        {
            if (string.IsNullOrEmpty(joined)) return false;
            foreach (string part in joined.Split(','))
                if (string.Equals(part.Trim(), token, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void FillList(List<string> target, object[] array)
        {
            if (array == null) return;
            foreach (object raw in array)
            {
                string value = Json.Str(raw);
                if (!string.IsNullOrEmpty(value)) target.Add(value);
            }
        }

        public static async Task<string> DownloadVersionAsync(ModVersion version, string targetDir,
            Action<double, string> progress, CancellationToken ct)
        {
            if (version == null || string.IsNullOrEmpty(version.Url))
                throw new InvalidOperationException("这个版本没有可用的下载地址。");
            Directory.CreateDirectory(targetDir);
            string dest = Path.Combine(targetDir, version.FileName ?? (version.Id + ".jar"));
            progress?.Invoke(5, "下载 " + Path.GetFileName(dest));
            await Downloader.DownloadAsync(version.Url, dest,
                (done, total) =>
                {
                    if (total > 0) progress?.Invoke(5 + done * 95.0 / total, "下载 " + Path.GetFileName(dest));
                }, ct).ConfigureAwait(false);
            progress?.Invoke(100, "完成");
            return dest;
        }
    }
}
