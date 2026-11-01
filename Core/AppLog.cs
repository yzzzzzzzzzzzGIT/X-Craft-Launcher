using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XCraft.Core
{
    /// <summary>
    /// 按天分文件的运行日志：界面上不再滚动显示，全部落 logs\app-yyyyMMdd.log。
    /// 写入永不抛异常，绝不因为日志失败影响下载 / 启动。
    /// </summary>
    public static class AppLog
    {
        private static readonly object Gate = new object();
        private static string _baseDir;

        /// <summary>日志根目录，默认 程序目录\logs；自检会指到临时目录。</summary>
        public static string BaseDir
        {
            get { return _baseDir ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs"); }
            set { _baseDir = value; }
        }

        public static string FileFor(DateTime day)
        {
            return Path.Combine(BaseDir, "app-" + day.ToString("yyyyMMdd") + ".log");
        }

        public static string Today
        {
            get { return FileFor(DateTime.Now); }
        }

        public static void Info(string message) { Write("INFO ", message); }
        public static void Warn(string message) { Write("WARN ", message); }
        public static void Error(string message) { Write("ERROR", message); }

        public static void Write(string level, string message)
        {
            if (message == null) return;
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(BaseDir);
                    string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] [" + level + "] " + message.Replace("\r", " ") +
                                  Environment.NewLine;
                    File.AppendAllText(Today, line, new UTF8Encoding(false));
                }
            }
            catch
            {
            }
        }

        /// <summary>读当天（或指定文件）的最后若干行，调试用。</summary>
        public static string[] Tail(int lines, string path = null)
        {
            try
            {
                string file = path ?? Today;
                if (!File.Exists(file)) return new string[0];
                string[] all = File.ReadAllLines(file);
                if (all.Length <= lines) return all;
                var tail = new string[lines];
                Array.Copy(all, all.Length - lines, tail, 0, lines);
                return tail;
            }
            catch
            {
                return new string[0];
            }
        }

        /// <summary>只留最近 n 天，别的按天文件删掉（不删 app-latest.log）。</summary>
        public static int Prune(int keepDays)
        {
            int removed = 0;
            try
            {
                if (!Directory.Exists(BaseDir)) return 0;
                DateTime limit = DateTime.Now.Date.AddDays(-Math.Max(1, keepDays));
                foreach (string file in Directory.GetFiles(BaseDir, "app-*.log"))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    DateTime day;
                    if (!DateTime.TryParseExact(name.Substring(4), "yyyyMMdd",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out day)) continue;
                    if (day >= limit) continue;
                    try
                    {
                        File.Delete(file);
                        removed++;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            return removed;
        }

        public static List<string> DayFiles()
        {
            var list = new List<string>();
            try
            {
                if (Directory.Exists(BaseDir)) list.AddRange(Directory.GetFiles(BaseDir, "app-*.log"));
            }
            catch
            {
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }
    }
}
