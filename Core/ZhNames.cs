using System;
using System.Collections.Generic;
using System.IO;

namespace XCraft.Core
{
    /// <summary>
    /// 中文名称 / 简介映射表：查 data\zh-names.json，键是 slug 或规范化后的英文名。
    /// 查不到就返回 null，调用方回落英文，绝不抛异常、不联网、不卡 UI。
    /// </summary>
    public static class ZhNames
    {
        private static readonly object Gate = new object();
        private static Dictionary<string, ZhEntry> _map;
        private static string _loadedFrom;

        public class ZhEntry
        {
            public string NameZh;
            public string DescZh;
        }

        public static int Count
        {
            get
            {
                EnsureLoaded();
                return _map.Count;
            }
        }

        public static string Source
        {
            get
            {
                EnsureLoaded();
                return _loadedFrom;
            }
        }

        /// <summary>用一个临时映射表顶掉文件内容（自检 / 外部补全用）。</summary>
        public static void Override(Dictionary<string, ZhEntry> map)
        {
            lock (Gate)
            {
                _map = map ?? new Dictionary<string, ZhEntry>(StringComparer.OrdinalIgnoreCase);
                _loadedFrom = "(override)";
            }
        }

        public static void Reset()
        {
            lock (Gate)
            {
                _map = null;
                _loadedFrom = null;
            }
        }

        /// <summary>候选路径：程序目录\data、当前目录\data、项目源码目录\data。</summary>
        public static List<string> CandidatePaths()
        {
            var list = new List<string>();
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                list.Add(Path.Combine(baseDir, "data", "zh-names.json"));

                string dir = baseDir;
                for (int i = 0; i < 4 && !string.IsNullOrEmpty(dir); i++)
                {
                    dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
                    if (string.IsNullOrEmpty(dir)) break;
                    list.Add(Path.Combine(dir, "data", "zh-names.json"));
                }

                string cwd = Directory.GetCurrentDirectory();
                list.Add(Path.Combine(cwd, "data", "zh-names.json"));
                list.Add(Path.Combine(cwd, "X Craft Launcher", "data", "zh-names.json"));
            }
            catch
            {
            }
            return list;
        }

        public static void EnsureLoaded()
        {
            lock (Gate)
            {
                if (_map != null) return;
                _map = new Dictionary<string, ZhEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in CandidatePaths())
                {
                    try
                    {
                        if (!File.Exists(path)) continue;
                        var parsed = Parse(File.ReadAllText(path));
                        if (parsed.Count == 0) continue;
                        _map = parsed;
                        _loadedFrom = path;
                        return;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("中文映射表读取失败：" + path + " · " + ex.Message);
                    }
                }
                // Keep external overrides, but a single-file release must be complete.
                try
                {
                    using (var source = typeof(ZhNames).Assembly.GetManifestResourceStream("XCraft.Data.zh-names.json"))
                    {
                        if (source != null)
                        {
                            using (var reader = new StreamReader(source))
                            {
                                var parsed = Parse(reader.ReadToEnd());
                                if (parsed.Count > 0)
                                {
                                    _map = parsed;
                                    _loadedFrom = "(内置资源)";
                                    return;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("内置中文映射表读取失败：" + ex.Message);
                }
                _loadedFrom = "(未找到，回落英文)";
            }
        }

        /// <summary>解析表文件；坏条目跳过，不整份失败。</summary>
        public static Dictionary<string, ZhEntry> Parse(string text)
        {
            var map = new Dictionary<string, ZhEntry>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(text)) return map;
            Dictionary<string, object> root;
            try
            {
                root = Json.ParseText(text);
            }
            catch
            {
                return map;
            }
            if (root == null) return map;

            foreach (var pair in root)
            {
                var node = Json.Obj(pair.Value);
                if (node == null) continue;
                string name = Json.GetStr(node, "name_zh") ?? Json.GetStr(node, "name");
                if (string.IsNullOrEmpty(name)) continue;
                map[pair.Key] = new ZhEntry
                {
                    NameZh = name,
                    DescZh = Json.GetStr(node, "desc_zh") ?? Json.GetStr(node, "desc")
                };
            }
            return map;
        }

        /// <summary>按 slug / 英文名查中文名；查不到返回 null。</summary>
        public static string NameOf(string slug, string englishName)
        {
            var entry = Lookup(slug, englishName);
            return entry == null ? null : entry.NameZh;
        }

        public static ZhEntry Lookup(string slug, string englishName)
        {
            EnsureLoaded();
            Dictionary<string, ZhEntry> map = _map;
            if (map == null || map.Count == 0) return null;

            ZhEntry hit;
            foreach (string key in Keys(slug, englishName))
            {
                if (map.TryGetValue(key, out hit) && !string.IsNullOrEmpty(hit.NameZh)) return hit;
            }
            return null;
        }

        private static IEnumerable<string> Keys(string slug, string englishName)
        {
            if (!string.IsNullOrEmpty(slug)) yield return slug.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(englishName))
            {
                yield return englishName.Trim().ToLowerInvariant();
                string normalized = ResourceCatalog.NormalizeName(englishName);
                if (!string.IsNullOrEmpty(normalized)) yield return normalized;
            }
        }

        /// <summary>显示名：有中文就用中文，否则英文；都没给就占位。</summary>
        public static string DisplayName(string slug, string englishName)
        {
            string zh = NameOf(slug, englishName);
            if (!string.IsNullOrEmpty(zh)) return zh;
            if (!string.IsNullOrEmpty(englishName)) return englishName;
            return slug ?? "未知项目";
        }

        // 已收录的中文全名可以直接用于搜索，远端仍收到项目的通用标识。
        public static string SearchTerm(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            EnsureLoaded();
            foreach (var pair in _map)
            {
                if (string.Equals(pair.Value.NameZh, text, StringComparison.OrdinalIgnoreCase) ||
                    pair.Value.NameZh.StartsWith(text + "（", StringComparison.OrdinalIgnoreCase))
                    return pair.Key.Replace('-', ' ');
            }
            return text;
        }
    }
}
