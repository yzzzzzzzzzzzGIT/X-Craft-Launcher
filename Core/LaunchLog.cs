using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace XCraft.Core
{
    /// <summary>
    /// 把最终启动命令行原样落盘到 &lt;启动器目录&gt;\logs\launch-*.log。
    /// java.exe 自己弹「Could not create the Java Virtual Machine」时看不到任何一个参数，
    /// 只能回到这里逐条对：java 路径、工作目录、每个参数、拼好的命令行。
    /// </summary>
    public static class LaunchLog
    {
        public static string Dir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");

        public static string Write(LaunchPlan plan, string note)
        {
            if (plan == null) return null;
            var sb = new StringBuilder();
            sb.AppendLine("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] 启动命令行");
            if (!string.IsNullOrEmpty(note)) sb.AppendLine(note);
            sb.AppendLine("java: " + plan.JavaPath + "（文件存在：" + File.Exists(plan.JavaPath) + "）");
            sb.AppendLine("工作目录: " + plan.WorkDir + "（目录存在：" + Directory.Exists(plan.WorkDir) + "）");
            sb.AppendLine("参数个数: " + plan.Args.Count);
            sb.AppendLine("--- 参数（每行一个，未加引号的原始值）---");
            for (int i = 0; i < plan.Args.Count; i++)
                sb.AppendLine(string.Format("[{0}] {1}", i, MaskToken(plan.Args[i])));
            sb.AppendLine("--- 实际交给进程的命令行 ---");
            sb.AppendLine(MaskToken(plan.CommandLine));

            string text = sb.ToString();
            try
            {
                Directory.CreateDirectory(Dir);
                string file = Path.Combine(Dir, "launch-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
                File.WriteAllText(file, text, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(Dir, "launch-latest.log"), text, new UTF8Encoding(false));
                return file;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>正版令牌是 JWT，写进日志没有诊断价值，先抹掉再落盘。</summary>
        private static readonly Regex JwtPattern = new Regex(
            @"[A-Za-z0-9_-]{40,}\.[A-Za-z0-9_-]{20,}\.[A-Za-z0-9_-]{10,}", RegexOptions.Compiled);

        private static string MaskToken(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return JwtPattern.Replace(value, "<accessToken 已隐藏>");
        }

        public static void Append(string file, string line)
        {
            if (string.IsNullOrEmpty(file)) return;
            try
            {
                File.AppendAllText(file, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
            }
        }
    }
}
