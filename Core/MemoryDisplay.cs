using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace XCraft.Core
{
    /// <summary>
    /// 一份内存结论：参数栏显示、启动参数、多开提醒窗口都从它取值，谁也不再自己算一遍。
    /// </summary>
    public class MemoryDisplayResult
    {
        /// <summary>单实例值（不分摊时给 JVM 的 Xmx）。</summary>
        public int SingleMb;

        /// <summary>这次探测到的运行中实例数。</summary>
        public int RunningCount;

        /// <summary>分摊份数：没有实例时是 1。</summary>
        public int Slots;

        /// <summary>最终值：显示与启动都用这个。</summary>
        public int XmxMb;

        /// <summary>是否走了 ÷(N+1) 分摊。</summary>
        public bool Divided;

        /// <summary>分摊后低于下限被抬回 1024。</summary>
        public bool Floored;

        /// <summary>「单实例」/「2 实例分摊」。</summary>
        public string Tag;

        /// <summary>带来源的显示文案：-Xmx 4096 MB（单实例）。</summary>
        public string Text;

        public SharePlan Plan;

        /// <summary>WMI 探测失败的原因（失败按 0 个实例处理，绝不沿用旧计数）。</summary>
        public string ProbeError;

        public List<ProcCommandLine> Probed = new List<ProcCommandLine>();
        public List<RunningInstance> Instances = new List<RunningInstance>();

        /// <summary>这次判定落盘的 multi-*.log（没写就是 null）。</summary>
        public string LogFile;

        public string Describe()
        {
            return string.Format("探测 {0} 个实例 · 单实例 {1} MB · 显示 {2} MB · {3}",
                RunningCount, SingleMb, XmxMb, Tag);
        }
    }

    /// <summary>
    /// 内存显示值的唯一入口。
    ///
    /// 规则：先数运行中实例，0 个就返回完整单实例值；N 个就按 floor((单实例 / (N+1)) / 4) × 4 分摊并兜 1024 下限。
    /// 探测失败（WMI 关掉 / 读不到命令行）当作 0 个实例——这条是关键：之前显示路径在探测失败时沿用
    /// 上一次的实例计数，游戏退出后幽灵条目一直留着，参数栏就永远显示 ÷(N+1) 的值。
    /// </summary>
    public static class MemoryDisplay
    {
        /// <summary>配置里的单实例值：自动用上次算好的，手动用滑块。</summary>
        public static int SingleXmx(Config cfg)
        {
            if (cfg == null) return 4096;
            int mb = cfg.AutoMemory && cfg.CachedXmxMb > 0 ? cfg.CachedXmxMb : cfg.MaxMemoryMb;
            return Math.Max(512, mb);
        }

        /// <summary>纯计算：给定单实例值与运行中实例数，得到显示/启动用的那份结论。</summary>
        public static MemoryDisplayResult Resolve(int singleXmxMb, int runningCount)
        {
            int running = runningCount < 0 ? 0 : runningCount;
            SharePlan plan = MultiInstance.Share(singleXmxMb, running);
            string tag = running > 0 ? plan.Slots + " 实例分摊" : "单实例";

            return new MemoryDisplayResult
            {
                SingleMb = plan.SingleMb,
                RunningCount = running,
                Slots = plan.Slots,
                XmxMb = plan.XmxMb,
                Divided = running > 0,
                Floored = plan.Floored,
                Tag = tag,
                Text = "-Xmx " + plan.XmxMb + " MB（" + tag + "）",
                Plan = plan
            };
        }

        public static MemoryDisplayResult Resolve(Config cfg, int runningCount)
        {
            return Resolve(SingleXmx(cfg), runningCount);
        }

        /// <summary>把一次探测结果判成显示值。探测失败或 probed 为空 → 0 个实例 → 单实例值。</summary>
        public static MemoryDisplayResult Detect(Config cfg, string versionId, int selfPid,
            IEnumerable<ProcCommandLine> probed, string probeError)
        {
            var snapshot = probed == null ? new List<ProcCommandLine>() : probed.ToList();
            List<RunningInstance> found = string.IsNullOrEmpty(probeError)
                ? MultiInstance.Classify(snapshot, selfPid, null)
                : new List<RunningInstance>();

            MemoryDisplayResult result = Resolve(cfg, found.Count);
            result.Probed = snapshot;
            result.Instances = found;
            result.ProbeError = probeError;
            return result;
        }

        /// <summary>把「扫到几个实例、各自 PID、最终显示值」落进 logs\multi-*.log。</summary>
        public static string WriteLog(string baseDir, string versionId, int selfPid, MemoryDisplayResult display)
        {
            if (display == null) return null;

            string ids = display.Instances == null || display.Instances.Count == 0
                ? "(无)"
                : string.Join("、", display.Instances.Select(i => i.Pid + "(" + i.VersionId + ")").ToArray());
            string line = string.Format("{0} | 单实例 {1} MB | {2} | 探测到 {3} 个实例，PID {4}{5}",
                display.Text, display.SingleMb,
                display.Divided ? "按 " + display.Slots + " 份分摊" : "不分工（没有实例在跑）",
                display.RunningCount, ids,
                string.IsNullOrEmpty(display.ProbeError) ? "" : " | 探测失败：" + display.ProbeError);

            string note = string.Format("参数栏内存显示刷新：{0}（实例数 {1}，单实例 {2} MB → 显示 {3} MB）",
                display.Tag, display.RunningCount, display.SingleMb, display.XmxMb);

            display.LogFile = MultiInstance.WriteDecisionLog(baseDir, selfPid, versionId,
                display.Probed, display.Instances,
                display.Instances == null ? 0 : display.Instances.Count(i =>
                    string.Equals(i.VersionId, versionId, StringComparison.OrdinalIgnoreCase)),
                false, note, line);
            return display.LogFile;
        }
    }
}
