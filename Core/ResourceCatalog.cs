using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;

namespace XCraft.Core
{
    public sealed class ResourceFavorite
    {
        public string Title { get; set; }
        public string Url { get; set; }
    }

    public sealed class ResourcePage<T>
    {
        public readonly List<T> Items = new List<T>();
        public int? NextOffset { get; set; }
    }

    /// <summary>一个来源里的一条资源（Modrinth 或 CurseForge）。</summary>
    public class ResourceEntry
    {
        public string Source;
        public string Id;
        public string Slug;
        public string Name;
        public string NameZh;
        public string Desc;
        public string Author;
        public string IconUrl;
        public string Category;
        public long Downloads;
        public int VersionCount;
        public readonly List<string> GameVersions = new List<string>();
        public readonly List<string> Loaders = new List<string>();

        public string Title
        {
            get { return string.IsNullOrEmpty(NameZh) ? (Name ?? Slug ?? "未知") : NameZh; }
        }

        public string EnglishTitle
        {
            get { return string.IsNullOrEmpty(Name) ? (Slug ?? "未知") : Name; }
        }

        public string DownloadsText { get { return ResourceCatalog.HumanDownloads(Downloads); } }

        public override string ToString() { return (Source ?? "?") + " · " + Title; }
    }

    /// <summary>合并后的一行：主来源在前，其余作为备选。</summary>
    public class ResourceRow : INotifyPropertyChanged
    {
        public string Category;
        public readonly List<ResourceEntry> Entries = new List<ResourceEntry>();

        public event PropertyChangedEventHandler PropertyChanged;

        private object _icon;

        /// <summary>真实图标（由界面异步下载后塞进来，Core 不引用 WPF 类型）。</summary>
        public object Icon
        {
            get { return _icon; }
            set
            {
                if (ReferenceEquals(_icon, value)) return;
                _icon = value;
                var handler = PropertyChanged;
                if (handler != null) handler(this, new PropertyChangedEventArgs("Icon"));
            }
        }

        public string IconUrl { get { return Primary == null ? null : Primary.IconUrl; } }

        public ResourceEntry Primary { get { return Entries.Count > 0 ? Entries[0] : null; } }

        public string Title { get { return Primary == null ? "" : Primary.Title; } }

        public string Description { get { return Primary == null ? "" : Primary.Desc; } }

        public string CategoryText { get { return ResourceCatalog.CategoryText(Category); } }

        public string DownloadsText { get { return Primary == null ? "0" : Primary.DownloadsText; } }

        public string VersionRangeText
        {
            get
            {
                return Primary == null
                    ? "—"
                    : ResourceCatalog.VersionRange(Primary.GameVersions, Primary.Loaders);
            }
        }

        /// <summary>列表一行：中文名称 | 分类 | 下载量 | 支持版本。</summary>
        public string DisplayLine
        {
            get { return string.Join(" | ", new[] { Title, CategoryText, DownloadsText, VersionRangeText }); }
        }

        public string AltHint
        {
            get { return Entries.Count > 1 ? "共 " + Entries.Count + " 个来源，可切换" : null; }
        }

        public bool IsMerged { get { return Entries.Count > 1; } }

        /// <summary>英文名：和中文名一样就不显示。</summary>
        public string EnglishTitle
        {
            get
            {
                var p = Primary;
                if (p == null) return "";
                string en = p.EnglishTitle ?? "";
                return string.Equals(en, p.Title, StringComparison.OrdinalIgnoreCase) ? "" : en;
            }
        }

        public bool HasEnglish { get { return EnglishTitle.Length > 0; } }

        /// <summary>左侧图标方块里的字（PCL 那种一图一行，这里用分类首字代替真图标）。</summary>
        public string IconText
        {
            get
            {
                switch ((Category ?? "").ToLowerInvariant())
                {
                    case "mod": return "M";
                    case "modpack": return "包";
                    case "resourcepack": return "材";
                    case "shader": return "影";
                    case "datapack": return "数";
                    default: return "?";
                }
            }
        }

        public string LoaderText
        {
            get { return Primary == null ? "" : ResourceCatalog.LoaderLabel(Primary.Loaders); }
        }

        public bool HasLoader { get { return LoaderText.Length > 0; } }

        public string SourceText { get { return Primary == null ? "" : (Primary.Source ?? ""); } }

        /// <summary>行尾的灰色元信息：下载量 · 支持版本 · 来源（不知道版本就整段不写）。</summary>
        public string MetaLine
        {
            get
            {
                var parts = new List<string>();
                if (Primary != null) parts.Add("↓ " + DownloadsText);
                string range = Primary == null ? "" : ResourceCatalog.VersionRange(Primary.GameVersions, null);
                if (!string.IsNullOrEmpty(range)) parts.Add(range);
                if (SourceText.Length > 0) parts.Add(SourceText);
                return string.Join(" · ", parts);
            }
        }

        public override string ToString() { return DisplayLine; }
    }

    /// <summary>
    /// 多来源资源目录：同名合并、来源筛选、版本区间文案。
    /// 全是纯函数，不联网，自检直接跑。
    /// </summary>
    public static class ResourceCatalog
    {
        public const string SourceModrinth = "Modrinth";
        public const string SourceCurseForge = "CurseForge";
        public const string SourceAll = "全部来源";

        public static readonly string[] SourceLabels = { SourceAll, SourceModrinth, SourceCurseForge };

        public static string CategoryText(string category)
        {
            switch ((category ?? "").ToLowerInvariant())
            {
                case "mod": return "Mod";
                case "modpack": return "整合包";
                case "resourcepack": return "资源包";
                case "shader": return "光影";
                case "datapack": return "数据包";
                default: return category ?? "—";
            }
        }

        /// <summary>整合包 / 资源包 / 光影 / 数据包 不需要用户指定游戏版本。</summary>
        public static bool NeedsGameVersion(string category)
        {
            return string.Equals(category, "mod", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>只有 Mod 需要加载器。</summary>
        public static bool NeedsLoader(string category)
        {
            return string.Equals(category, "mod", StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------ 格式化

        public static string HumanDownloads(long downloads)
        {
            if (downloads <= 0) return "0";
            if (downloads >= 1000000000L) return Trim(downloads / 1000000000.0) + "B";
            if (downloads >= 1000000L) return Trim(downloads / 1000000.0) + "M";
            if (downloads >= 1000L) return Trim(downloads / 1000.0) + "k";
            return downloads.ToString(CultureInfo.InvariantCulture);
        }

        private static string Trim(double value)
        {
            string text = value.ToString("F1", CultureInfo.InvariantCulture);
            if (text.EndsWith(".0", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 2);
            return text;
        }

        /// <summary>加载器名统一成小写并按固定顺序拼（fabric/forge/neoforge/quilt）。</summary>
        public static string LoaderLabel(IEnumerable<string> loaders)
        {
            if (loaders == null) return "";
            var order = new[] { "fabric", "quilt", "forge", "neoforge" };
            var set = new List<string>();
            foreach (string raw in loaders)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                foreach (string part in raw.Split(new[] { ',', '/', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string key = part.Trim().ToLowerInvariant();
                    if (key == "vanilla" || key == "datapack" || key.Length == 0) continue;
                    if (!set.Contains(key)) set.Add(key);
                }
            }
            if (set.Count == 0) return "";
            set.Sort((a, b) =>
            {
                int ia = Array.IndexOf(order, a);
                int ib = Array.IndexOf(order, b);
                if (ia < 0) ia = order.Length;
                if (ib < 0) ib = order.Length;
                return ia != ib ? ia.CompareTo(ib) : string.CompareOrdinal(a, b);
            });
            return string.Join("/", set);
        }

        /// <summary>只保留形如 1.21 / 1.21.1 的游戏版本，并按数值排序。</summary>
        public static List<string> CleanVersions(IEnumerable<string> versions)
        {
            var list = new List<string>();
            if (versions == null) return list;
            foreach (string raw in versions)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                foreach (string part in raw.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string v = part.Trim();
                    if (!IsVersionLike(v)) continue;
                    if (!list.Contains(v)) list.Add(v);
                }
            }
            list.Sort(CompareVersion);
            return list;
        }

        public static bool IsVersionLike(string v)
        {
            if (string.IsNullOrEmpty(v)) return false;
            int dots = 0;
            foreach (char c in v)
            {
                if (c == '.') { dots++; continue; }
                if (c < '0' || c > '9') return false;
            }
            return dots >= 1 && dots <= 2;
        }

        private static int CompareVersion(string a, string b)
        {
            int[] va = VersionParts(a), vb = VersionParts(b);
            for (int i = 0; i < 3; i++)
            {
                if (va[i] != vb[i]) return va[i].CompareTo(vb[i]);
            }
            return string.CompareOrdinal(a, b);
        }

        private static int[] VersionParts(string v)
        {
            var parts = new int[3];
            string[] pieces = (v ?? "").Split('.');
            for (int i = 0; i < pieces.Length && i < 3; i++)
            {
                int n;
                int.TryParse(pieces[i], out n);
                parts[i] = n;
            }
            return parts;
        }

        /// <summary>「fabric 1.19–1.21.2」这种加载器 + 区间形式。</summary>
        public static string VersionRange(IEnumerable<string> gameVersions, IEnumerable<string> loaders)
        {
            List<string> versions = CleanVersions(gameVersions);
            string loader = LoaderLabel(loaders);

            string span;
            if (versions.Count == 0) span = "";
            else if (versions.Count == 1) span = versions[0];
            else span = versions[0] + "–" + versions[versions.Count - 1];

            if (string.IsNullOrEmpty(loader)) return span;
            return string.IsNullOrEmpty(span) ? loader : loader + " " + span;
        }

        /// <summary>从版本列表里取第一个能当目标版本的（最新的）。</summary>
        public static string FirstGameVersion(IEnumerable<string> gameVersions)
        {
            List<string> clean = CleanVersions(gameVersions);
            return clean.Count == 0 ? null : clean[clean.Count - 1];
        }

        // ------------------------------------------------------------ 名称匹配

        private static readonly string[] NoiseWords =
        {
            "mod", "fabric", "forge", "neoforge", "quilt"
        };

        /// <summary>规范化：去括号内容、去加载器等噪声词、只留字母数字与汉字、小写。</summary>
        public static string NormalizeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var sb = new StringBuilder();
            int depth = 0;
            foreach (char c in name)
            {
                if (c == '(' || c == '[' || c == '{' || c == '（' || c == '【') { depth++; continue; }
                if (c == ')' || c == ']' || c == '}' || c == '）' || c == '】') { if (depth > 0) depth--; continue; }
                if (depth > 0) continue;

                if (c >= 'A' && c <= 'Z') { sb.Append((char)(c + 32)); continue; }
                if (c >= 'a' && c <= 'z') { sb.Append(c); continue; }
                if (c >= '0' && c <= '9') { sb.Append(c); continue; }
                if (c >= 0x4e00 && c <= 0x9fff) { sb.Append(c); continue; }
                if (c == ' ') { sb.Append(' '); continue; }
            }

            var tokens = sb.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(t => !NoiseWords.Contains(t))
                .ToList();
            string normalized = string.Concat(tokens);
            return normalized.Length == 0 ? sb.ToString().Replace(" ", "") : normalized;
        }

        /// <summary>字符二元组 Dice 系数，0..1；短串退化成完全相等判断。</summary>
        public static double Similarity(string a, string b)
        {
            string x = NormalizeName(a), y = NormalizeName(b);
            if (x.Length == 0 || y.Length == 0) return 0;
            if (x == y) return 1.0;
            if (x.Length < 3 || y.Length < 3) return 0;

            var bx = Bigrams(x);
            var by = Bigrams(y);
            int same = 0;
            foreach (var pair in bx)
            {
                int count;
                if (by.TryGetValue(pair.Key, out count) && count > 0)
                {
                    same += Math.Min(pair.Value, count);
                }
            }
            double total = bx.Values.Sum() + by.Values.Sum();
            if (total <= 0) return 0;
            return 2.0 * same / total;
        }

        private static Dictionary<string, int> Bigrams(string s)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < s.Length; i++)
            {
                string g = s.Substring(i, 2);
                int n;
                map.TryGetValue(g, out n);
                map[g] = n + 1;
            }
            return map;
        }

        public const double NameThreshold = 0.85;
        public const double AuthorThreshold = 0.34;

        /// <summary>同名判断：分类一致 + 名称相似 + 作者未冲突（任一方没给作者就只比名称）。</summary>
        public static bool SameResource(ResourceEntry a, ResourceEntry b)
        {
            if (a == null || b == null) return false;
            if (!string.Equals(a.Category ?? "", b.Category ?? "", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(a.Source, b.Source, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase)) return true;

            double name = NameSimilarity(a, b);
            if (name < NameThreshold) return false;

            bool authorA = !string.IsNullOrWhiteSpace(a.Author);
            bool authorB = !string.IsNullOrWhiteSpace(b.Author);
            if (authorA && authorB && Similarity(a.Author, b.Author) < AuthorThreshold && name < 0.999)
                return false;
            return true;
        }

        private static double NameSimilarity(ResourceEntry a, ResourceEntry b)
        {
            double best = 0;
            foreach (string na in new[] { a.Slug, a.Name })
            {
                foreach (string nb in new[] { b.Slug, b.Name })
                {
                    best = Math.Max(best, Similarity(na, nb));
                }
            }
            return best;
        }

        // ------------------------------------------------------------ 合并

        /// <summary>主展示的下载量分数。</summary>
        public static double PrimaryScore(ResourceEntry entry)
        {
            return entry == null ? 0 : entry.Downloads;
        }

        /// <summary>下载量降序，同量按版本数降序。</summary>
        public static IOrderedEnumerable<ResourceEntry> ByDownloads(IEnumerable<ResourceEntry> entries)
        {
            return entries.OrderByDescending(e => e.Downloads).ThenByDescending(e => e.VersionCount);
        }

        /// <summary>整张结果表按主展示资源的下载量降序——「全部来源」时真正混排成一张下载榜。</summary>
        public static List<ResourceRow> SortByHeat(IEnumerable<ResourceRow> rows)
        {
            var list = rows == null ? new List<ResourceRow>() : rows.ToList();
            list.Sort((a, b) =>
            {
                long da = a.Primary == null ? 0 : a.Primary.Downloads;
                long db = b.Primary == null ? 0 : b.Primary.Downloads;
                int cmp = db.CompareTo(da);
                if (cmp != 0) return cmp;
                int va = a.Primary == null ? 0 : a.Primary.VersionCount;
                int vb = b.Primary == null ? 0 : b.Primary.VersionCount;
                return vb.CompareTo(va);
            });
            return list;
        }

        public static ResourceRow BuildRow(IEnumerable<ResourceEntry> entries, string category)
        {
            var row = new ResourceRow { Category = category };
            if (entries != null)
            {
                row.Entries.AddRange(ByDownloads(entries.Where(e => e != null)));
            }
            if (row.Entries.Count > 0) row.Category = row.Entries[0].Category ?? category;
            return row;
        }

        /// <summary>同名资源合成一条，按下载量降序选择主展示，下载量相同则优先选择版本数更多的来源。</summary>
        public static List<ResourceRow> Merge(IEnumerable<ResourceEntry> entries)
        {
            var rows = new List<ResourceRow>();
            if (entries == null) return rows;

            foreach (ResourceEntry entry in entries)
            {
                if (entry == null) continue;
                ResourceRow target = null;
                foreach (ResourceRow row in rows)
                {
                    if (row.Entries.Any(e => SameResource(e, entry)))
                    {
                        target = row;
                        break;
                    }
                }
                if (target == null)
                {
                    target = new ResourceRow { Category = entry.Category };
                    rows.Add(target);
                }
                target.Entries.Add(entry);
            }

            for (int i = 0; i < rows.Count; i++)
            {
                List<ResourceEntry> sorted = ByDownloads(rows[i].Entries).ToList();
                rows[i].Entries.Clear();
                rows[i].Entries.AddRange(sorted);
                if (rows[i].Category == null && sorted.Count > 0) rows[i].Category = sorted[0].Category;
            }
            return SortByHeat(rows);
        }

        /// <summary>来源筛选：全部来源不过滤；指定来源时只留该来源的条目并把它顶到主展示。</summary>
        public static List<ResourceRow> FilterBySource(IEnumerable<ResourceRow> rows, string source)
        {
            var result = new List<ResourceRow>();
            if (rows == null) return result;
            bool all = string.IsNullOrEmpty(source) || source == SourceAll;
            if (all)
            {
                result.AddRange(rows);
                return result;
            }

            foreach (ResourceRow row in rows)
            {
                var kept = ByDownloads(row.Entries
                    .Where(e => string.Equals(e.Source, source, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                if (kept.Count == 0) continue;
                var copy = new ResourceRow { Category = row.Category };
                copy.Entries.AddRange(kept);
                result.Add(copy);
            }
            return result;
        }

        // ------------------------------------------------------------ 版本组合过滤

        /// <summary>项目的声明（游戏版本 / 加载器）是否覆盖了这个组合。</summary>
        public static bool MatchesCombination(ResourceEntry entry, string gameVersion, string loader)
        {
            if (entry == null) return false;
            if (!string.IsNullOrEmpty(gameVersion))
            {
                List<string> games = CleanVersions(entry.GameVersions);
                if (games.Count > 0 && !games.Contains(gameVersion)) return false;
            }
            if (!string.IsNullOrEmpty(loader) && entry.Loaders.Count > 0)
            {
                string want = loader.Trim().ToLowerInvariant();
                bool any = entry.Loaders.Any(l => (l ?? "").Trim().ToLowerInvariant() == want);
                if (!any) return false;
            }
            return true;
        }

        /// <summary>
        /// 按「真实有文件」过滤：probe 返回该条目在此组合下的文件数，0 就剔除。
        /// probe 抛异常时保留该条（宁可多列，不误删）。
        /// </summary>
        public static List<ResourceRow> FilterByFileCount(IEnumerable<ResourceRow> rows, string gameVersion,
            string loader, Func<ResourceEntry, int> probe)
        {
            var result = new List<ResourceRow>();
            if (rows == null) return result;
            foreach (ResourceRow row in rows)
            {
                var kept = new List<ResourceEntry>();
                foreach (ResourceEntry entry in row.Entries)
                {
                    if (!MatchesCombination(entry, gameVersion, loader)) continue;
                    int count;
                    try
                    {
                        count = probe == null ? entry.VersionCount : probe(entry);
                    }
                    catch
                    {
                        count = Math.Max(1, entry.VersionCount);
                    }
                    entry.VersionCount = count;
                    if (count > 0) kept.Add(entry);
                }
                if (kept.Count == 0) continue;
                var copy = new ResourceRow { Category = row.Category };
                copy.Entries.AddRange(ByDownloads(kept));
                result.Add(copy);
            }
            return result;
        }
    }
}
