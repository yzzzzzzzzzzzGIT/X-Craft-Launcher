using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace XCraft.Core
{
    /// <summary>把 inheritsFrom 版本链合并成一份扁平可用的版本描述。</summary>
    public class VersionSpec
    {
        public string Id;
        public string MainClass;
        public string JarId;
        public string AssetsId = "legacy";
        public string Type = "release";
        public Dictionary<string, object> AssetIndex;
        public Dictionary<string, object> Logging;
        public readonly List<Dictionary<string, object>> Libraries = new List<Dictionary<string, object>>();
        public readonly List<object> GameArgs = new List<object>();
        public readonly List<object> JvmArgs = new List<object>();
        public readonly List<string> ChainIds = new List<string>();

        public static VersionSpec Load(string mcDir, string versionId)
        {
            var chain = new List<Dictionary<string, object>>();
            var dirs = new List<string>();
            Collect(mcDir, versionId, chain, dirs, 0);

            var spec = new VersionSpec { Id = versionId };
            // 祖先 → 子，后应用的覆盖前面的
            for (int i = chain.Count - 1; i >= 0; i--)
                Apply(spec, chain[i], dirs[i]);

            for (int i = 0; i < chain.Count; i++)
                spec.ChainIds.Add(Json.GetStr(chain[i], "id") ?? Path.GetFileName(dirs[i].TrimEnd('\\')));

            // jar 定位：显式 "jar" > 子目录里自己的 <id>.jar > 最近一个有 jar 的祖先
            if (string.IsNullOrEmpty(spec.JarId))
            {
                for (int i = 0; i < chain.Count; i++)
                {
                    string nodeId = Json.GetStr(chain[i], "id") ?? Path.GetFileName(dirs[i].TrimEnd('\\'));
                    if (File.Exists(Path.Combine(dirs[i], nodeId + ".jar")))
                    {
                        spec.JarId = nodeId;
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(spec.JarId)) spec.JarId = versionId;

            if (string.IsNullOrEmpty(spec.MainClass))
                throw new InvalidDataException($"版本 {versionId} 的 JSON 没有 mainClass，无法启动。");

            return spec;
        }

        private static void Collect(string mcDir, string id, List<Dictionary<string, object>> chain,
            List<string> dirs, int depth)
        {
            if (depth > 12) throw new InvalidDataException("版本继承链过深，疑似 json 循环继承：" + id);

            string dir = Path.Combine(mcDir, "versions", id);
            string json = Path.Combine(dir, id + ".json");
            if (!File.Exists(json))
            {
                if (!Directory.Exists(dir))
                    throw new FileNotFoundException($"找不到版本 {id}（{dir}）");
                string[] found = Directory.GetFiles(dir, "*.json");
                if (found.Length == 0)
                    throw new FileNotFoundException($"版本 {id} 目录里没有 json");
                json = found[0];
            }

            var node = Json.ParseFile(json);
            chain.Add(node);
            dirs.Add(dir);

            string parent = Json.GetStr(node, "inheritsFrom");
            if (!string.IsNullOrEmpty(parent) &&
                !chain.Any(c => string.Equals(Json.GetStr(c, "id"), parent, StringComparison.OrdinalIgnoreCase)))
            {
                Collect(mcDir, parent, chain, dirs, depth + 1);
            }
        }

        private static void Apply(VersionSpec spec, Dictionary<string, object> node, string dir)
        {
            string mainClass = Json.GetStr(node, "mainClass");
            if (!string.IsNullOrEmpty(mainClass)) spec.MainClass = mainClass;

            string type = Json.GetStr(node, "type");
            if (!string.IsNullOrEmpty(type)) spec.Type = type;

            string assets = Json.GetStr(node, "assets");
            if (!string.IsNullOrEmpty(assets)) spec.AssetsId = assets;

            var assetIndex = Json.GetObj(node, "assetIndex");
            if (assetIndex != null) spec.AssetIndex = assetIndex;

            var logging = Json.GetObj(node, "logging");
            if (logging != null) spec.Logging = logging;

            string jar = Json.GetStr(node, "jar");
            if (!string.IsNullOrEmpty(jar)) spec.JarId = jar;

            // 1.6 以前的旧字段
            string legacyGame = Json.GetStr(node, "minecraftArguments");
            if (!string.IsNullOrEmpty(legacyGame))
            {
                spec.GameArgs.Clear();
                foreach (string token in legacyGame.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    spec.GameArgs.Add(token);
            }

            string legacyJvm = Json.GetStr(node, "minecraftJvmArguments");
            if (!string.IsNullOrEmpty(legacyJvm))
            {
                spec.JvmArgs.Clear();
                foreach (string token in legacyJvm.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    spec.JvmArgs.Add(token);
            }

            var args = Json.GetObj(node, "arguments");
            if (args != null)
            {
                var game = Json.GetArr(args, "game");
                if (game != null) spec.GameArgs.AddRange(game);
                var jvm = Json.GetArr(args, "jvm");
                if (jvm != null) spec.JvmArgs.AddRange(jvm);
            }

            var libs = Json.GetArr(node, "libraries");
            if (libs != null)
            {
                foreach (object raw in libs)
                {
                    var lib = Json.Obj(raw);
                    if (lib != null) spec.Libraries.Add(lib);
                }
            }
        }

        // ---------------------------------------------------------------- 规则

        public static bool IsAllowed(Dictionary<string, object> lib, IDictionary<string, bool> features)
        {
            var rules = Json.GetArr(lib, "rules");
            if (rules == null || rules.Length == 0) return true;

            bool allowed = false;
            foreach (object rawRule in rules)
            {
                var rule = Json.Obj(rawRule);
                if (rule == null) continue;
                if (!RuleMatches(rule, features)) continue;
                allowed = string.Equals(Json.GetStr(rule, "action"), "allow", StringComparison.OrdinalIgnoreCase);
            }
            return allowed;
        }

        private static bool RuleMatches(Dictionary<string, object> rule, IDictionary<string, bool> features)
        {
            var os = Json.GetObj(rule, "os");
            if (os != null)
            {
                string name = Json.GetStr(os, "name");
                if (!string.IsNullOrEmpty(name) && !string.Equals(name, "windows", StringComparison.OrdinalIgnoreCase))
                    return false;

                // 规则里的 arch 目前只有 x86（32 位专用库），64 位环境一律不匹配
                string arch = Json.GetStr(os, "arch");
                if (!string.IsNullOrEmpty(arch)) return false;

                // 简化处理：版本号规则（^10\. 之类）只做“不匹配”兜底
                string version = Json.GetStr(os, "version");
                if (!string.IsNullOrEmpty(version))
                {
                    try
                    {
                        if (!System.Text.RegularExpressions.Regex.IsMatch(
                                Environment.OSVersion.Version.ToString(), version))
                            return false;
                    }
                    catch
                    {
                    }
                }
            }

            var feats = Json.GetObj(rule, "features");
            if (feats != null)
            {
                foreach (var kv in feats)
                {
                    bool want = Json.Bool(kv.Value);
                    bool have = features != null && features.ContainsKey(kv.Key) && features[kv.Key];
                    if (want != have) return false;
                }
            }

            return true;
        }

        // ---------------------------------------------------------------- 库路径

        public static string ArtifactPath(Dictionary<string, object> lib)
        {
            string path = Json.GetStr(lib, "downloads.artifact.path");
            if (!string.IsNullOrEmpty(path)) return path;
            return MavenToPath(Json.GetStr(lib, "name"));
        }

        /// <summary>group:artifact:version[:classifier] → 相对路径。</summary>
        public static string MavenToPath(string name, string classifier = null)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string[] parts = name.Split(':');
            if (parts.Length < 3) return null;
            string group = parts[0].Replace('.', '/');
            string artifact = parts[1];
            string version = parts[2];
            string cls = classifier ?? (parts.Length > 3 ? parts[3] : null);
            string file = artifact + "-" + version + (cls != null ? "-" + cls : "") + ".jar";
            return group + "/" + artifact + "/" + version + "/" + file;
        }

        /// <summary>返回 windows 平台需要的 natives 分类器名，没有则 null。</summary>
        public static string NativeClassifier(Dictionary<string, object> lib)
        {
            var natives = Json.GetObj(lib, "natives");
            if (natives == null) return null;
            string cls = Json.GetStr(natives, "windows");
            if (string.IsNullOrEmpty(cls)) return null;
            return cls.Replace("${arch}", "64");
        }

        public static string NativeJarPath(Dictionary<string, object> lib, string classifier)
        {
            var path = Json.GetStr(lib, "downloads.classifiers." + classifier + ".path");
            if (!string.IsNullOrEmpty(path)) return path;
            return MavenToPath(Json.GetStr(lib, "name"), classifier);
        }
    }
}
