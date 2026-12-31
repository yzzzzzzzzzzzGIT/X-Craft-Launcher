using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace XCraft.Core
{
    public class CrashFinding
    {
        public string Title { get; set; }
        public string Category { get; set; }
        public string Detail { get; set; }
        public string Advice { get; set; }
        public int Priority { get; set; }

        public string LevelText => Priority >= 9 ? "确定" : Priority >= 6 ? "很可能" : "可能";

        public override string ToString() => "[" + LevelText + "] " + Title + (string.IsNullOrEmpty(Detail) ? "" : "：" + Detail);
    }

    public class CrashAnalysis
    {
        internal string AiExcerpt { get; set; } = "";
        public bool HasSource { get; set; }
        public readonly List<string> Sources = new List<string>();
        public readonly List<CrashFinding> Findings = new List<CrashFinding>();

        public string TopTitle => Findings.Count == 0 ? "没有匹配到已知的崩溃特征" : Findings[0].Title;
        public string TopAdvice => Findings.Count == 0 ? null : Findings[0].Advice;

        public string Text
        {
            get
            {
                var sb = new StringBuilder();
                if (!HasSource)
                {
                    sb.AppendLine("没找到可分析的文件。");
                    sb.AppendLine("找过：crash-reports/*.txt、logs/latest.log、hs_err_pid*.log（实例目录和 .minecraft 根目录）");
                    return sb.ToString();
                }

                sb.AppendLine("结论：" + TopTitle);
                if (Findings.Count > 0 && !string.IsNullOrEmpty(Findings[0].Advice))
                    sb.AppendLine("建议：" + Findings[0].Advice);
                sb.AppendLine("分析文件：" + string.Join("、", Sources));
                sb.AppendLine();
                if (Findings.Count == 0)
                {
                    sb.AppendLine("日志里没有命中已知特征。把 latest.log 最后 50 行贴到社区问一下更快。");
                    return sb.ToString();
                }

                sb.AppendLine("—— 可能原因（按可能性排序）——");
                foreach (CrashFinding finding in Findings)
                {
                    sb.AppendLine("[" + finding.LevelText + "] " + finding.Title +
                                  (string.IsNullOrEmpty(finding.Category) ? "" : "（" + finding.Category + "）"));
                    if (!string.IsNullOrEmpty(finding.Detail)) sb.AppendLine("  依据：" + finding.Detail);
                    if (!string.IsNullOrEmpty(finding.Advice)) sb.AppendLine("  建议：" + finding.Advice);
                }
                return sb.ToString();
            }
        }
    }

    /// <summary>
    /// 崩溃分析：照 PCL 的 <c>ModCrashAnalyzer</c>（CrashAnalyzer.cs:700-1030）的特征表，
    /// 认「缺前置 / Java 版本不符 / 内存不足 / 模组冲突 / GL 初始化失败 / 模组被解压 / Mixin / 手动崩溃」这些常见情况。
    /// </summary>
    public static class CrashAnalyzer
    {
        private class Rule
        {
            public string Keyword;
            public string Title;
            public string Category;
            public string Advice;
            public int Priority;
            public bool IgnoreCase = true;
        }

        private static readonly Rule[] Rules = BuildRules();

        public static CrashAnalysis Analyze(string instanceDir, string mcDir)
        {
            var analysis = new CrashAnalysis();

            string crashText = null;
            string logText = null;
            string hsText = null;

            FileInfo crashFile = Newest(instanceDir, mcDir, "crash-reports", "*.txt");
            if (crashFile != null)
            {
                crashText = SafeRead(crashFile.FullName);
                analysis.Sources.Add(Shorten(crashFile.FullName, instanceDir ?? mcDir));
            }

            FileInfo logFile = Newest(instanceDir, mcDir, "logs", "latest.log");
            if (logFile == null) logFile = Newest(instanceDir, mcDir, "logs", "debug.log");
            if (logFile != null)
            {
                logText = SafeRead(logFile.FullName);
                analysis.Sources.Add(Shorten(logFile.FullName, instanceDir ?? mcDir));
            }

            FileInfo hsFile = Newest(instanceDir, mcDir, null, "hs_err_pid*.log");
            if (hsFile != null)
            {
                hsText = SafeRead(hsFile.FullName);
                analysis.Sources.Add(Shorten(hsFile.FullName, instanceDir ?? mcDir));
            }

            analysis.HasSource = crashText != null || logText != null || hsText != null;
            Fill(analysis, crashText, logText, hsText);
            analysis.AiExcerpt = Excerpt(crashText, 6500) + "\n" + Excerpt(logText, 8500, true)
                + "\n" + Excerpt(hsText, 3200);
            return analysis;
        }

        private static string Excerpt(string text, int count, bool takeTail = false)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.Length <= count) return text;
            return takeTail ? text.Substring(text.Length - count) : text.Substring(0, count);
        }

        public static CrashAnalysis AnalyzeText(string crashText, string logText, string hsText)
        {
            var analysis = new CrashAnalysis
            {
                HasSource = crashText != null || logText != null || hsText != null
            };
            if (crashText != null) analysis.Sources.Add("crash-report");
            if (logText != null) analysis.Sources.Add("latest.log");
            if (hsText != null) analysis.Sources.Add("hs_err");
            Fill(analysis, crashText, logText, hsText);
            return analysis;
        }

        /// <summary>列出能拿来分析的崩溃文件（新的在前），界面用。</summary>
        public static List<string> ListCrashFiles(string instanceDir, string mcDir, int limit = 12)
        {
            var list = new List<string>();
            foreach (string root in new[] { instanceDir, mcDir })
            {
                if (string.IsNullOrEmpty(root)) continue;
                string dir = Path.Combine(root, "crash-reports");
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (string file in Directory.GetFiles(dir, "*.txt").OrderByDescending(File.GetLastWriteTimeUtc))
                        if (!list.Contains(file)) list.Add(file);
                }
                catch
                {
                }
            }
            return list.Take(limit).ToList();
        }

        // ------------------------------------------------------------ 匹配

        private static void Fill(CrashAnalysis analysis, string crashText, string logText, string hsText)
        {
            var found = new Dictionary<string, CrashFinding>(StringComparer.Ordinal);

            foreach (Rule rule in Rules)
            {
                string text = TextFor(rule, crashText, logText, hsText);
                if (string.IsNullOrEmpty(text)) continue;
                if (text.IndexOf(rule.Keyword,
                        rule.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) < 0)
                    continue;

                CrashFinding existing;
                if (found.TryGetValue(rule.Title, out existing))
                {
                    if (rule.Priority > existing.Priority) existing.Priority = rule.Priority;
                    continue;
                }

                found[rule.Title] = new CrashFinding
                {
                    Title = rule.Title,
                    Category = rule.Category,
                    Advice = rule.Advice,
                    Priority = rule.Priority,
                    Detail = ExtractDetail(rule.Title, text)
                };
            }

            analysis.Findings.AddRange(found.Values
                .OrderByDescending(f => PriorityOf(f))
                .ThenBy(f => f.Title, StringComparer.Ordinal));

            if (analysis.Findings.Count == 0 && !string.IsNullOrEmpty(crashText))
            {
                string hint = ExtractFirstException(crashText);
                if (hint != null)
                    analysis.Findings.Add(new CrashFinding
                    {
                        Title = "未匹配到已知特征的异常",
                        Category = "堆栈",
                        Detail = hint,
                        Advice = "先按异常类型搜一次；把 latest.log 和 crash-reports 一起贴出去问。",
                        Priority = 4
                    });
            }
        }

        private static int PriorityOf(CrashFinding f)
        {
            int weight = f.Priority;
            if (f.Title == "内存不足") weight += 1;
            return weight;
        }

        private static string TextFor(Rule rule, string crashText, string logText, string hsText)
        {
            if (rule.Category == "虚拟机") return hsText;
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(crashText)) sb.Append(crashText).Append('\n');
            if (!string.IsNullOrEmpty(logText)) sb.Append(logText).Append('\n');
            if (rule.Category == "崩溃报告") return sb.Length > 0 ? sb.ToString() : hsText;
            if (!string.IsNullOrEmpty(hsText)) sb.Append(hsText);
            return sb.Length == 0 ? null : sb.ToString();
        }

        private static string ExtractDetail(string title, string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try
            {
                switch (title)
                {
                    case "缺少前置或与游戏版本不匹配":
                    {
                        var m = Regex.Match(text, @"Missing or unsupported mandatory dependencies:([\s\S]{0,300})");
                        if (m.Success)
                        {
                            var deps = Regex.Matches(m.Groups[1].Value, @"\t([^\r\n]+)")
                                .Cast<Match>().Select(x => x.Groups[1].Value.Trim())
                                .Where(x => x.Length > 0).Distinct().Take(4).ToList();
                            if (deps.Count > 0) return string.Join("；", deps);
                        }
                        break;
                    }
                    case "某个模组导致游戏崩溃":
                    {
                        var m = Regex.Match(text, @"(?:Caught exception from |LoaderExceptionModCrash: Caught exception from )([^\r\n]+)");
                        if (m.Success) return m.Groups[1].Value.Trim();
                        break;
                    }
                    case "模组之间不兼容":
                    {
                        var m = Regex.Match(text, @"Incompatible mods found!([\s\S]{0,600}?)(?=\n\s+at |$)");
                        if (m.Success)
                        {
                            string body = Regex.Replace(m.Groups[1].Value, @"[ \t]+", " ").Trim();
                            body = Regex.Replace(body, @"\r?\n", "；").Trim('；', ' ', ':');
                            if (body.Length > 0) return body.Length > 160 ? body.Substring(0, 160) : body;
                        }
                        break;
                    }
                    case "模组重复安装":
                    {
                        var m = Regex.Match(text, @"Found a duplicate mod[^\r\n]*|DuplicateModsFoundException[^\r\n]*");
                        if (m.Success) return m.Value.Trim();
                        break;
                    }
                    case "内存不足":
                    {
                        var m = Regex.Match(text, @"(java\.lang\.)?OutOfMemoryError[^\r\n]*|Could not reserve enough space[^\r\n]*");
                        if (m.Success) return m.Value.Trim();
                        break;
                    }
                    case "模组 jar 被解压成了文件夹":
                    {
                        var m = Regex.Match(text, @"[^\s\\/]+\.jar[^\r\n]{0,60}");
                        if (m.Success) return m.Value.Trim();
                        break;
                    }
                }
                var line = Regex.Match(text, @"([\w.]*(?:Exception|Error)[^\r\n]{0,120})");
                return line.Success ? line.Groups[1].Value.Trim() : null;
            }
            catch
            {
                return null;
            }
        }

        private static string ExtractFirstException(string text)
        {
            var m = Regex.Match(text, @"^([\s\S]{0,2000}?)((?:java\.|net\.|com\.|org\.|[A-Za-z_]+)[\w.$]*(?:Exception|Error)[: ][^\r\n]{0,160})",
                RegexOptions.Multiline);
            return m.Success ? m.Groups[2].Value.Trim() : null;
        }

        private static Rule[] BuildRules()
        {
            var list = new List<Rule>();

            void Add(string keyword, string title, string category, string advice, int priority)
            {
                list.Add(new Rule
                {
                    Keyword = keyword, Title = title, Category = category,
                    Advice = advice, Priority = priority
                });
            }

            // 内存
            Add("java.lang.OutOfMemoryError", "内存不足", "日志",
                "把启动器里的「内存」调大（不要超过机器物理内存的一半），确认用的是 64 位 Java。", 10);
            Add("an out of memory error", "内存不足", "日志",
                "把启动器里的「内存」调大（不要超过机器物理内存的一半），确认用的是 64 位 Java。", 8);
            Add("Out of Memory Error", "内存不足", "虚拟机",
                "堆内存不够：调大内存，或排查某个模组吃内存（大量区块/实体）。", 9);
            Add("The system is out of physical RAM or swap space", "内存不足", "虚拟机",
                "物理内存不足：关掉别的程序，或把内存值调小一点让 JVM 别抢满。", 10);
            Add("Could not reserve enough space", "内存不足", "日志",
                "分配不到连续内存：把内存值调小、换 64 位 Java，或重启机器清一下碎片。", 9);
            Add("Invalid maximum heap size", "用的是 32 位 Java，分不到大内存", "日志",
                "32 位 Java 最多约 1.5G：换成 x64 的 Java 8/17/21。", 10);

            // 缺少前置 / 版本
            Add("Missing or unsupported mandatory dependencies:", "缺少前置或与游戏版本不匹配", "日志",
                "按报错列出的模组 ID 去补前置，且前置的游戏版本 / 加载器要和本体一致。", 10);
            Add("java.lang.NoClassDefFoundError", "缺少前置或依赖库", "日志",
                "多半是少了前置模组或它依赖的库：看堆栈里缺的类属于哪个模组，把那个模组装上。", 6);

            // 模组冲突
            Add("Incompatible mods found!", "模组之间不兼容", "日志",
                "按列出的组合拆开：装兼容版本，或去掉其中一个。", 9);
            Add("Some of your mods are incompatible", "模组之间不兼容", "日志",
                "按列出的组合拆开：装兼容版本，或去掉其中一个。", 8);
            Add("Found a duplicate mod", "模组重复安装", "日志",
                "同一个模组装了两份：删掉 mods/ 里重复的那个 jar。", 9);
            Add("DuplicateModsFoundException", "模组重复安装", "日志",
                "同一个模组装了两份：删掉 mods/ 里重复的那个 jar。", 9);
            Add("Multiple entries with same key:", "模组重复安装", "崩溃报告",
                "多半是同一模组的两个版本同时存在：清掉重复 jar。", 9);
            Add("has mods that were not found", "缺少前置或与游戏版本不匹配", "崩溃报告",
                "装上报告里点名缺失的模组；注意版本要对得上。", 8);
            Add("maximum id range exceeded", "模组装太多，超出方块/物品 ID 上限", "崩溃报告",
                "删掉一些大内容模组，或换用带 ID 扩展的加载器方案。", 9);

            // 显卡 / OpenGL
            Add("The driver does not appear to support OpenGL", "显卡驱动不支持 OpenGL（GL 初始化失败）", "日志",
                "更新显卡驱动；核显/虚拟机里跑的话换用支持 OpenGL 3.2+ 的驱动，或关掉光影。", 10);
            Add("Couldn't set pixel format", "显卡驱动不支持导致无法设置像素格式（GL 初始化失败）", "日志",
                "更新显卡驱动，或在驱动面板里把 Java 指定用独显；远程桌面/虚拟机会这样。", 10);
            Add("Pixel format not accelerated", "显卡没有硬件加速（GL 初始化失败）", "崩溃报告",
                "驱动没装好或走了软件渲染：重装显卡驱动，别在远程桌面里玩。", 10);
            Add("Failed to create GLFW window", "创建游戏窗口失败（GL 初始化失败）", "日志",
                "显卡驱动 / OpenGL 库问题：更新驱动，检查是否缺少 opengl32.dll。", 8);
            Add("GLFW error", "GLFW 初始化出错（GL 初始化失败）", "日志",
                "看紧邻的 GLFW 错误码；常见是驱动太旧或显卡不支持。", 7);
            Add("1282: Invalid operation", "光影或资源包导致的 OpenGL 1282 错误", "日志",
                "先关光影 / 换资源包试；仍崩就更新驱动。", 8);
            Add("Maybe try a lower resolution resourcepack?", "材质太大或显存不足", "日志",
                "换低分辨率资源包，或调大显存/内存。", 8);

            // Java 版本
            Add("Unsupported class file major version", "Java 版本太低（模组要求更高）", "日志",
                "换成更高大版本的 Java（1.20.5+ 用 21，1.18-1.20.4 用 17）。", 10);
            Add("Unsupported major.minor version", "Java 版本太低（模组要求更高）", "日志",
                "换成更高大版本的 Java（1.20.5+ 用 21，1.18-1.20.4 用 17）。", 10);
            Add("java.lang.UnsupportedClassVersionError", "Java 版本太低（模组要求更高）", "日志",
                "换成更高大版本的 Java（1.20.5+ 用 21，1.18-1.20.4 用 17）。", 10);
            Add("java.lang.NoSuchFieldException: ucp", "Java 版本太高（老 Forge 不认）", "日志",
                "降到 Java 8（1.12.2 及更老的 Forge 只认 8）。", 9);
            Add("because module java.base does not export", "Java 版本太高（老模组反射被拦）", "日志",
                "降 Java 大版本，或加 --add-opens 参数。", 8);
            Add("Level is not supported by the active JRE", "Java 版本与模组要求的字节码不匹配", "日志",
                "按模组要求换 Java（常见是 8 ↔ 17 混用）。", 9);
            Add("Unable to make protected final java.lang.Class", "Java 版本太高（反射被拦）", "崩溃报告",
                "降到符合该版本要求的 Java。", 8);
            Add("JAVA_11 could not be set", "模组需要 Java 11 及以上", "日志",
                "换 Java 11/17/21。", 8);
            Add("java.lang.NoSuchMethodError: sun.security.util.ManifestEntryVerifier", "低版本 Forge 配了高版本 Java", "日志",
                "把 Java 换回 8。", 9);
            Add("OpenJ9 is not supported", "用的是 OpenJ9 虚拟机", "日志",
                "换 HotSpot 的 JDK（Adoptium / Zulu / Liberica）。", 8);
            Add("java.lang.ClassCastException: java.base/jdk", "用的是 JDK 而不是 JRE（部分老 Forge 会崩）", "日志",
                "换一个 JRE 或换 JDK 版本；1.12.2 建议 Java 8 的 JRE。", 7);

            // 模组本身
            Add("Caught exception from ", "某个模组导致游戏崩溃", "日志",
                "按点名的模组单独去掉试；它常常是缺前置或版本不对。", 9);
            Add("LoaderExceptionModCrash: Caught exception from ", "某个模组导致游戏崩溃", "崩溃报告",
                "按点名的模组单独去掉试；它常常是缺前置或版本不对。", 9);
            Add("Failed loading config file ", "模组配置文件损坏", "崩溃报告",
                "删掉 config/ 里对应的那个配置文件让它重新生成。", 8);
            Add("Mixin apply failed", "模组 Mixin 注入失败", "日志",
                "多半是模组版本与游戏/加载器不匹配：换对应版本。", 7);
            Add("org.spongepowered.asm.launch.MixinTweaker", "缺少 MixinBootstrap", "日志",
                "1.12.2 的 Mixin 模组需要 MixinBootstrap 前置，装上。", 8);
            Add("Extracted mod jars found", "模组 jar 被解压成了文件夹", "日志",
                "把 mods/ 里解压出来的同名文件夹删掉，只留 jar。", 10);
            Add("appear to be extracted jar files", "模组 jar 被解压成了文件夹", "日志",
                "把 mods/ 里解压出来的同名文件夹删掉，只留 jar。", 10);
            Add("Manually triggered debug crash", "玩家手动触发的调试崩溃", "崩溃报告",
                "这是按 F3+C 自己崩的，不是故障。", 10);
            Add("Cannot find launch target fmlclient", "Forge 安装不完整", "日志",
                "重装该版本的 Forge（版本 json 里的库缺失）。", 9);

            return list.ToArray();
        }

        // ------------------------------------------------------------ 文件

        private static FileInfo Newest(string instanceDir, string mcDir, string sub, string pattern)
        {
            FileInfo best = null;
            foreach (string root in new[] { instanceDir, mcDir })
            {
                if (string.IsNullOrEmpty(root)) continue;
                string dir = string.IsNullOrEmpty(sub) ? root : Path.Combine(root, sub);
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (string file in Directory.GetFiles(dir, pattern))
                    {
                        var info = new FileInfo(file);
                        if (best == null || info.LastWriteTimeUtc > best.LastWriteTimeUtc) best = info;
                    }
                }
                catch
                {
                }
            }
            return best;
        }

        private static string SafeRead(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                    return reader.ReadToEnd();
            }
            catch
            {
                return null;
            }
        }

        private static string Shorten(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return path;
            try
            {
                string fullRoot = Path.GetFullPath(root);
                string full = Path.GetFullPath(path);
                if (full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                    return full.Substring(fullRoot.Length).TrimStart('\\', '/');
            }
            catch
            {
            }
            return Path.GetFileName(path);
        }
    }
}
