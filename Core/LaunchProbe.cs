using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace XCraft.Core
{
    /// <summary>
    /// 诊断模式：用真实配置把启动命令行拼一遍并落盘，不启动任何游戏进程。
    /// 走 Launcher.Build 的 dryRun，不建目录、不解压 natives，游戏目录一个字节都不碰。
    /// </summary>
    public static class LaunchProbe
    {
        public static int Dump()
        {
            var lines = new List<string>();
            try
            {
                Config cfg = Config.Load();
                List<GameVersion> versions = GameVersion.Scan(cfg.GameDir);
                GameVersion version =
                    versions.FirstOrDefault(v => string.Equals(v.Id, cfg.SelectedVersion, StringComparison.OrdinalIgnoreCase))
                    ?? versions.FirstOrDefault();
                if (version == null)
                    throw new InvalidOperationException("在 " + cfg.GameDir + "\\versions 下没找到任何版本");

                string javaPath = cfg.JavaPath;
                List<JavaEntry> found = JavaFinder.FindAll(cfg.GameDir);
                JavaEntry java = found.FirstOrDefault(j =>
                    string.Equals(j.Path, javaPath, StringComparison.OrdinalIgnoreCase));
                if (java == null && found.Count > 0) java = found[0];
                if (java != null) javaPath = java.Path;
                int major = java == null ? 0 : java.Major;

                int totalMb, freeMb;
                MemoryCleaner.GetMemoryMb(out totalMb, out freeMb);
                // 与参数栏同一个入口：先数实例，0 个就是单实例值，否则 ÷(N+1)
                int running = MultiInstance.Discover(MultiInstance.SelfPid, null).Count;
                MemoryDisplayResult display = MemoryDisplay.Resolve(cfg, running);
                int xmx = display.XmxMb;

                lines.Add("配置：GameDir=" + cfg.GameDir);
                lines.Add("配置：版本=" + version.Id + "，Java=" + javaPath + "（大版本 " + major + "）");
                lines.Add("内存：总量 " + totalMb + " MB / 空闲 " + freeMb + " MB，档位 " + cfg.MemoryTierName
                          + "，自动=" + cfg.AutoMemory + "，实例 " + running + " 个，"
                          + "单实例 " + display.SingleMb + " MB → " + display.Text);
                lines.Add("GC 微调=" + cfg.GcTuning + "，" + (JavaFinder.Is32Bit(javaPath) ? "32 位 Java" : "64 位 Java"));

                var detail = new List<string>();
                LaunchPlan plan = Launcher.Build(cfg, version, javaPath, cfg.SelectedAccount,
                    m => detail.Add(m), xmx, major, cfg.GcTuning, true);
                string file = LaunchLog.Write(plan, string.Join(Environment.NewLine, lines));

                WriteText(Path.Combine(LaunchLog.Dir, "dumpplan.log"),
                    string.Join(Environment.NewLine, lines) + Environment.NewLine
                    + "命令行为空：" + (plan.Args.Count == 0) + Environment.NewLine
                    + "落盘：" + file + Environment.NewLine
                    + "--- 组装日志 ---" + Environment.NewLine
                    + string.Join(Environment.NewLine, detail));
                return 0;
            }
            catch (Exception ex)
            {
                lines.Add("失败：" + ex.GetType().Name + "：" + ex.Message);
                lines.Add(ex.StackTrace ?? "");
                WriteText(Path.Combine(LaunchLog.Dir, "dumpplan.log"), string.Join(Environment.NewLine, lines));
                return 1;
            }
        }

        private static void WriteText(string path, string text)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, text, new UTF8Encoding(false));
            }
            catch
            {
            }
        }
    }
}
