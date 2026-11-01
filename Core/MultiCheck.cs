using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace XCraft.Core
{
    /// <summary>
    /// <c>--multick=&lt;目录&gt;</c>：不启动任何游戏，只用假进程快照把多开判定跑一遍，
    /// 每个场景落一份 logs\multi-*.log，末尾汇总 PASS/FAIL。用来复现「没有游戏在跑也弹多开」。
    /// </summary>
    public static class MultiCheck
    {
        private const string Version = "1.21.1-Fabric";
        private const int SelfPid = 9001;

        public static int Run(string workDir)
        {
            if (string.IsNullOrEmpty(workDir))
                workDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "multick");
            string root = Path.Combine(workDir, "multick-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            var lines = new List<string>();
            int pass = 0, fail = 0;

            Action<string, bool, string> check = (name, ok, detail) =>
            {
                lines.Add((ok ? "PASS  " : "FAIL  ") + name + " — " + detail);
                if (ok) pass++; else fail++;
            };

            try
            {
                Directory.CreateDirectory(root);

                // ---- 场景 1：没有任何 java 进程
                var none = new List<ProcCommandLine>();
                bool warn1 = Judge(none, Version, root, "场景 1：没有任何 java 进程", out int count1,
                    out SharePlan share1, out string log1);
                check("无实例 → 不弹提醒", !warn1 && count1 == 0, "实例 " + count1 + " 个，log=" + log1);
                check("无实例 → 用完整单实例值", share1.Slots == 1 && share1.XmxMb == 4096,
                    share1.Describe());

                // ---- 场景 2：一个真实的同版本实例
                var one = new List<ProcCommandLine>
                {
                    Proc(7101, "javaw.exe", "\"C:\\jdk21\\bin\\javaw.exe\" -Xmx4096M " + MultiInstance.MarkerPrefix
                        + Version + " -cp a.jar net.fabricmc.loader.impl.launch.knot.KnotClient")
                };
                bool warn2 = Judge(one, Version, root, "场景 2：1 个真实例（同版本）", out int count2,
                    out SharePlan share2, out string log2);
                check("1 个真实例 → 弹提醒", warn2 && count2 == 1, "实例 " + count2 + " 个，log=" + log2);
                check("1 个实例 → 按 2 份分摊", share2.Slots == 2 && share2.XmxMb == 2048, share2.Describe());

                // ---- 场景 3：启动器自己的 PID 混进探测结果
                var self = new List<ProcCommandLine>
                {
                    Proc(SelfPid, "XCraftLauncher.exe", "\"" + MultiInstance.MarkerPrefix + Version + "\" --selftest"),
                    Proc(SelfPid + 7, "javaw.exe", "\"javaw.exe\" -Dxcraft.instance=" + Version + " Main")
                };
                bool warn3 = Judge(self, Version, root, "场景 3：启动器自身 PID 被排除", out int count3,
                    out SharePlan share3, out string log3);
                check("启动器自身 PID 被排除", count3 == 1 && !ContainsPid(self, SelfPid),
                    "实例 " + count3 + " 个（自己没算），log=" + log3);

                // ---- 场景 4：别的启动器的 java，没有我们的标记
                var other = new List<ProcCommandLine>
                {
                    Proc(7201, "javaw.exe", "\"javaw.exe\" -Xmx2048M -Dminecraft.launcher.brand=other -cp a.jar Main")
                };
                bool warn4 = Judge(other, Version, root, "场景 4：别的启动器的 java", out int count4,
                    out SharePlan share4, out string log4);
                check("别的启动器的进程不算实例", !warn4 && count4 == 0, "实例 " + count4 + " 个，log=" + log4);

                // ---- 场景 5：标记出现在别的参数值里（宽松匹配会误判）
                var loose = new List<ProcCommandLine>
                {
                    Proc(7301, "javaw.exe", "\"javaw.exe\" -Dfoo=bar-" + MultiInstance.MarkerPrefix
                        + Version + " -cp a.jar Main")
                };
                bool warn5 = Judge(loose, Version, root, "场景 5：标记藏在别的参数值里", out int count5,
                    out SharePlan share5, out string log5);
                check("标记藏在别的参数值里不算实例", !warn5 && count5 == 0, "实例 " + count5 + " 个，log=" + log5);

                // ---- 场景 6：PID 被复用（条目还在，命令行已经不是我们的游戏）
                var registry = new InstanceRegistry();
                registry.Add(new RunningInstance { Pid = 7401, VersionId = Version, StartTime = DateTime.Now });
                var recheck = new List<ProcCommandLine>
                {
                    Proc(7401, "notepad.exe", "\"notepad.exe\" C:\\a.txt")
                };
                MultiInstance.Sync(registry, MultiInstance.Classify(recheck, SelfPid, null),
                    pid => true, VerifyAgainst(recheck));
                bool warn6 = new MultiLaunchState().ShouldWarn(true, registry.Count);
                int count6 = registry.Count;
                string log6 = MultiInstance.WriteDecisionLog(root, SelfPid, Version, recheck,
                    registry.Snapshot(), count6, warn6, "场景 6：PID 被复用后重新枚举");
                check("PID 被复用 → 列表清空且不弹", count6 == 0 && !warn6,
                    "实例 " + count6 + " 个，log=" + log6);

                // ---- 场景 7：本次会话第 2 次启动、但没有实例在跑
                var state = new MultiLaunchState();
                state.OnLaunched();
                state.OnLaunched();
                bool warn7 = state.ShouldWarn(true, 0);
                string log7 = MultiInstance.WriteDecisionLog(root, SelfPid, Version, none, new List<RunningInstance>(),
                    0, warn7, "场景 7：本次会话已启动过 2 次，但没有实例");
                check("本次会话启动过 ≠ 有实例在跑", !warn7, "warn=" + warn7 + "，log=" + log7);

                // ---- 场景 8：真实探测本机（只读 WMI，不启动任何进程）
                string error;
                List<ProcCommandLine> probed = MultiInstance.ProbeJavaProcesses(out error);
                List<RunningInstance> real = MultiInstance.Classify(probed, MultiInstance.SelfPid, null);
                bool warn8 = new MultiLaunchState().ShouldWarn(true, real.Count);
                string log8 = MultiInstance.WriteDecisionLog(root, MultiInstance.SelfPid, Version, probed,
                    real, real.Count, warn8,
                    "场景 8：本机真实探测" + (string.IsNullOrEmpty(error) ? "" : "（WMI 失败：" + error + "）"));
                check("本机真实探测可重复执行且结论一致", (real.Count > 0) == warn8,
                    "探测到 " + probed.Count + " 个 java，判定 " + real.Count + " 个实例，log=" + log8);
            }
            catch (Exception ex)
            {
                fail++;
                lines.Add("FAIL  多开自检崩溃 — " + ex.GetType().Name + ": " + ex.Message);
            }

            lines.Add("");
            lines.Add(string.Format("=== 结果：{0} 通过，{1} 失败 ===", pass, fail));

            try
            {
                Directory.CreateDirectory(Path.Combine(root, "logs"));
                string dir = Path.Combine(root, "logs");
                File.WriteAllLines(Path.Combine(root, "multick.log"), lines, new UTF8Encoding(false));
                File.Copy(Path.Combine(root, "multick.log"), Path.Combine(dir, "multick.log"), true);
            }
            catch
            {
            }

            return fail == 0 ? 0 : 1;
        }

        private static ProcCommandLine Proc(int pid, string name, string cmd)
        {
            return new ProcCommandLine { Pid = pid, Name = name, CommandLine = cmd, StartTime = DateTime.Now };
        }

        /// <summary>假数据版的「PID 复核」：拿同一份快照重新判一次，模拟真机上的 VerifyPid。</summary>
        private static Func<RunningInstance, bool> VerifyAgainst(IEnumerable<ProcCommandLine> snapshot)
        {
            var list = snapshot == null ? new List<ProcCommandLine>() : snapshot.ToList();
            return local => list.Any(p => p.Pid == local.Pid
                                          && MultiInstance.IsGameProcess(p, SelfPid, local.VersionId));
        }

        private static bool ContainsPid(List<ProcCommandLine> probed, int pid)
        {
            List<RunningInstance> got = MultiInstance.Classify(probed, SelfPid, null);
            return got.Any(i => i.Pid == pid);
        }

        /// <summary>跑一遍「枚举 → 判定 → 要不要弹 → 分摊」，每次都写一份判定日志。</summary>
        private static bool Judge(List<ProcCommandLine> probed, string versionId, string logDir, string note,
            out int running, out SharePlan share, out string log)
        {
            List<RunningInstance> found = MultiInstance.Classify(probed, SelfPid, null);
            var registry = new InstanceRegistry();
            MultiInstance.Sync(registry, found, pid => true, VerifyAgainst(probed));
            running = registry.Count;
            int sameVersion = registry.CountFor(versionId);
            share = MultiInstance.Share(4096, running);
            bool warn = new MultiLaunchState().ShouldWarn(true, sameVersion);
            log = MultiInstance.WriteDecisionLog(logDir, SelfPid, versionId, probed, registry.Snapshot(),
                sameVersion, warn, note);
            return warn;
        }
    }
}
