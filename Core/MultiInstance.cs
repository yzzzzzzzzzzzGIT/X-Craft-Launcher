using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;

namespace XCraft.Core
{
    /// <summary>一条已运行的游戏实例：版本 id、开始时间、分到的 Xmx。</summary>
    public class RunningInstance
    {
        public int Pid;
        public string VersionId;
        public string Root;
        public DateTime StartTime;
        public int XmxMb;

        /// <summary>判定依据：这条命令行是从哪个进程读出来的（写日志用，可能为空）。</summary>
        public string CommandLine;

        public string Describe()
        {
            string time = StartTime == DateTime.MinValue ? "时间未知" : StartTime.ToString("HH:mm:ss");
            string mem = XmxMb > 0 ? XmxMb + " MB" : "内存未知";
            return VersionId + " · " + time + " 开始 · " + mem + " · PID " + Pid;
        }
    }

    /// <summary>进程快照（判定只认这几样），探测与判定分开，便于自检喂假数据。</summary>
    public class ProcCommandLine
    {
        public int Pid;
        public string Name;
        public string CommandLine;
        public DateTime StartTime;
    }

    /// <summary>分摊结果：slots 份、单实例原始值、单份原始值、取整并兜底后的 Xmx。</summary>
    public class SharePlan
    {
        public int Slots;
        public int SingleMb;
        public int RawMb;
        public int XmxMb;
        public bool Floored;

        public string Describe()
        {
            if (!Floored)
                return "单实例 " + SingleMb + " MB ÷ " + Slots + " 份 = " + XmxMb + " MB";
            return "单实例 " + SingleMb + " MB ÷ " + Slots + " 份 = " + RawMb
                   + " MB，低于 " + MultiInstance.MinXmxMb + " MB 下限，按 " + XmxMb + " MB 分配";
        }
    }

    /// <summary>本次会话的多开状态：只活在这个进程里，不写配置。</summary>
    public class MultiLaunchState
    {
        /// <summary>本次会话已经启动过几次（只用来记日志，不再参与判定）。</summary>
        public int LaunchedThisSession;

        /// <summary>「本次启动不再提醒」勾过一次就静到启动器关闭。</summary>
        public bool SuppressedThisSession;

        /// <summary>
        /// 要不要弹多开提醒：开关关掉不弹；本次已勾不再提醒不弹；
        /// 只有「确实探测到实例在跑」才弹——本次会话启动过几次不算依据。
        /// </summary>
        public bool ShouldWarn(bool warnEnabled, int runningCount)
        {
            if (!warnEnabled) return false;
            if (SuppressedThisSession) return false;
            return runningCount > 0;
        }

        public void OnLaunched()
        {
            LaunchedThisSession++;
        }
    }

    /// <summary>运行中实例列表（只在 UI 线程读写）。</summary>
    public class InstanceRegistry
    {
        private readonly List<RunningInstance> _items = new List<RunningInstance>();

        public int Count => _items.Count;

        public List<RunningInstance> Snapshot()
        {
            return _items.OrderBy(i => i.StartTime).ToList();
        }

        public void Replace(IEnumerable<RunningInstance> items)
        {
            _items.Clear();
            if (items != null) _items.AddRange(items.Where(i => i != null && i.Pid > 0));
        }

        public void Add(RunningInstance item)
        {
            if (item == null || item.Pid <= 0) return;
            _items.RemoveAll(i => i.Pid == item.Pid);
            _items.Add(item);
        }

        public bool RemovePid(int pid)
        {
            return _items.RemoveAll(i => i.Pid == pid) > 0;
        }

        public int Prune(Func<int, bool> alive)
        {
            if (alive == null) return 0;
            int removed = 0;
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (alive(_items[i].Pid)) continue;
                _items.RemoveAt(i);
                removed++;
            }
            return removed;
        }

        /// <summary>当前版本正在跑几个（按版本 id 精确比对）。</summary>
        public int CountFor(string versionId)
        {
            if (string.IsNullOrEmpty(versionId)) return _items.Count;
            return _items.Count(i => string.Equals(i.VersionId, versionId, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// 多开支持：用命令行标记 -Dxcraft.instance=&lt;版本id&gt; 认自己拉起的游戏进程（重启启动器后照样认得出），
    /// 并按运行中实例数分摊 Xmx。
    ///
    /// 判定「有实例在跑」三条同时成立：进程名是 java/javaw、命令行里有本启动器写的标记、
    /// 且 PID 不是启动器自己。WMI 读不到时按「没有实例」处理并记日志，不拦启动。
    /// </summary>
    public static class MultiInstance
    {
        public const string MarkerPrefix = "-Dxcraft.instance=";
        public const int MinXmxMb = 1024;

        /// <summary>本进程 PID（排除自身用；懒取值，自检里也可直接传别的 pid）。</summary>
        public static int SelfPid
        {
            get
            {
                try { return Process.GetCurrentProcess().Id; }
                catch { return 0; }
            }
        }

        /// <summary>
        /// 从一条完整命令行里抠出实例标记。三种写法都认：
        /// <c>-Dxcraft.instance=1.21.1</c>、<c>-Dxcraft.instance="My Pack"</c>、<c>"-Dxcraft.instance=My Pack"</c>
        /// （最后一种就是启动器自己拼命令行时给带空格版本 id 加引号的结果）。
        /// 标记必须自己是一个 token：前面只能是行首、空白或引号，避免从别的参数值里误抓。
        /// </summary>
        public static bool TryParseMarker(string commandLine, out string versionId)
        {
            versionId = null;
            if (string.IsNullOrEmpty(commandLine)) return false;

            int at = commandLine.IndexOf(MarkerPrefix, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return false;
            if (!IsTokenStart(commandLine, at)) return false;

            int start = at + MarkerPrefix.Length;
            if (start >= commandLine.Length) return false;

            // 整个 token 被引号包着：-"Dxcraft.instance=My Pack" 的形态
            bool tokenQuoted = at > 0 && commandLine[at - 1] == '"';
            if (tokenQuoted || commandLine[start] == '"')
            {
                if (commandLine[start] == '"') start++;          // -Dxcraft.instance="My Pack"
                int end = commandLine.IndexOf('"', start);
                if (end <= start) return false;
                versionId = commandLine.Substring(start, end - start);
                return !string.IsNullOrEmpty(versionId);
            }

            int stop = start;
            while (stop < commandLine.Length && !char.IsWhiteSpace(commandLine[stop]) && commandLine[stop] != '"')
                stop++;
            if (stop == start) return false;
            versionId = commandLine.Substring(start, stop - start);
            return !string.IsNullOrEmpty(versionId);
        }

        /// <summary>标记前面必须是行首、空白或引号，否则它是别的参数的一部分。</summary>
        private static bool IsTokenStart(string line, int at)
        {
            if (at <= 0) return true;
            char c = line[at - 1];
            return char.IsWhiteSpace(c) || c == '"';
        }

        /// <summary>进程名是不是 java / javaw（带不带 .exe、带不带目录都认）。</summary>
        public static bool IsJavaProcessName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.Trim().Trim('"');
            int slash = n.LastIndexOfAny(new[] { '\\', '/' });
            if (slash >= 0) n = n.Substring(slash + 1);
            return n.Equals("java.exe", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("java", StringComparison.OrdinalIgnoreCase)
                   || n.Equals("javaw", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>命令行第一个 token（通常是 exe 路径）。</summary>
        public static string ExeToken(string commandLine)
        {
            if (string.IsNullOrEmpty(commandLine)) return null;
            string s = commandLine.TrimStart();
            if (s.Length == 0) return null;
            if (s[0] == '"')
            {
                int close = s.IndexOf('"', 1);
                return close > 1 ? s.Substring(1, close - 1) : s.Trim('"');
            }
            int i = 0;
            while (i < s.Length && !char.IsWhiteSpace(s[i])) i++;
            return s.Substring(0, i);
        }

        /// <summary>
        /// 单条进程的判定：java/javaw + 带本启动器标记（给了版本 id 就必须一致）+ 不是启动器自己。
        /// </summary>
        public static bool IsGameProcess(ProcCommandLine p, int selfPid, string versionId)
        {
            if (p == null || p.Pid <= 0) return false;
            if (selfPid > 0 && p.Pid == selfPid) return false;

            if (!string.IsNullOrEmpty(p.Name))
            {
                if (!IsJavaProcessName(p.Name)) return false;
            }
            else
            {
                // 没有进程名就看命令行第一个 token；能读出一个非 java 的 exe 就不算
                string exe = ExeToken(p.CommandLine);
                if (!string.IsNullOrEmpty(exe)
                    && (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        || exe.EndsWith(".com", StringComparison.OrdinalIgnoreCase))
                    && !IsJavaProcessName(exe))
                    return false;
            }

            string marker;
            if (!TryParseMarker(p.CommandLine, out marker)) return false;
            if (!string.IsNullOrEmpty(versionId)
                && !string.Equals(marker, versionId, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        /// <summary>从命令行里读 -Xmx（支持 M / G / 纯数字），读不到返回 0。</summary>
        public static int ParseXmx(string commandLine)
        {
            if (string.IsNullOrEmpty(commandLine)) return 0;
            int at = commandLine.IndexOf("-Xmx", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return 0;

            int i = at + 4;
            long value = 0;
            int digits = 0;
            while (i < commandLine.Length && commandLine[i] >= '0' && commandLine[i] <= '9')
            {
                value = value * 10 + (commandLine[i] - '0');
                digits++;
                i++;
                if (digits > 9) break;
            }
            if (digits == 0) return 0;

            long mb;
            char unit = i < commandLine.Length ? char.ToLowerInvariant(commandLine[i]) : 'm';
            if (unit == 'g') mb = value * 1024;
            else if (unit == 'k') mb = value / 1024;
            else mb = value;

            if (mb <= 0 || mb > 1024 * 1024) return 0;
            return (int)mb;
        }

        /// <summary>把进程快照过一遍：任意版本、只有 java + 标记 + 非自身才算（统计/展示用）。</summary>
        public static List<RunningInstance> Classify(IEnumerable<ProcCommandLine> processes)
        {
            return Classify(processes, 0, null);
        }

        /// <summary>把进程快照过一遍：判定规则见 <see cref="IsGameProcess"/>。</summary>
        public static List<RunningInstance> Classify(IEnumerable<ProcCommandLine> processes, int selfPid,
            string versionId)
        {
            var list = new List<RunningInstance>();
            if (processes == null) return list;
            foreach (var p in processes)
            {
                if (!IsGameProcess(p, selfPid, versionId)) continue;
                string marker;
                TryParseMarker(p.CommandLine, out marker);
                list.Add(new RunningInstance
                {
                    Pid = p.Pid,
                    VersionId = marker,
                    StartTime = p.StartTime,
                    XmxMb = ParseXmx(p.CommandLine),
                    CommandLine = p.CommandLine
                });
            }
            return list;
        }

        /// <summary>WMI 读 java/javaw 的命令行；读不到（权限 / WMI 关掉）就返回空表，不抛。</summary>
        public static List<ProcCommandLine> ProbeJavaProcesses()
        {
            string error;
            return ProbeJavaProcesses(out error);
        }

        /// <summary>同上，顺带把失败原因带出去（判定按「没有实例」处理，但要能在日志里看到）。</summary>
        public static List<ProcCommandLine> ProbeJavaProcesses(out string error)
        {
            error = null;
            var list = new List<ProcCommandLine>();
            try
            {
                const string query =
                    "SELECT ProcessId, Name, CommandLine, CreationDate FROM Win32_Process " +
                    "WHERE Name = 'java.exe' OR Name = 'javaw.exe'";
                using (var searcher = new ManagementObjectSearcher(query))
                using (ManagementObjectCollection rows = searcher.Get())
                {
                    foreach (ManagementBaseObject row in rows)
                    {
                        try
                        {
                            object pidValue = row["ProcessId"];
                            if (pidValue == null) continue;
                            int pid = Convert.ToInt32(pidValue);
                            if (pid <= 0) continue;

                            var item = new ProcCommandLine
                            {
                                Pid = pid,
                                Name = row["Name"] as string,
                                CommandLine = row["CommandLine"] as string
                            };

                            string created = row["CreationDate"] as string;
                            if (!string.IsNullOrEmpty(created))
                            {
                                try { item.StartTime = ManagementDateTimeConverter.ToDateTime(created); }
                                catch { }
                            }
                            if (item.StartTime == DateTime.MinValue)
                            {
                                try { item.StartTime = Process.GetProcessById(pid).StartTime; }
                                catch { }
                            }

                            if (!string.IsNullOrEmpty(item.CommandLine)) list.Add(item);
                        }
                        catch
                        {
                            // 单个进程读不到就跳过
                        }
                        finally
                        {
                            row.Dispose();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            return list;
        }

        public static List<RunningInstance> Discover()
        {
            return Discover(0, null);
        }

        /// <summary>一次性：枚举 → 判定。每次都重新查 WMI，不复用上一次的结果。</summary>
        public static List<RunningInstance> Discover(int selfPid, string versionId)
        {
            string error;
            return Discover(selfPid, versionId, out error);
        }

        public static List<RunningInstance> Discover(int selfPid, string versionId, out string error)
        {
            return Classify(ProbeJavaProcesses(out error), selfPid, versionId);
        }

        /// <summary>重新查一个 PID 的命令行，确认它现在仍然满足判定条件（防 PID 复用留幽灵条目）。</summary>
        public static bool VerifyPid(int pid, int selfPid, string versionId)
        {
            if (pid <= 0) return false;
            if (selfPid > 0 && pid == selfPid) return false;
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT ProcessId, Name, CommandLine FROM Win32_Process WHERE ProcessId = " + pid))
                using (ManagementObjectCollection rows = searcher.Get())
                {
                    foreach (ManagementBaseObject row in rows)
                    {
                        try
                        {
                            var item = new ProcCommandLine
                            {
                                Pid = pid,
                                Name = row["Name"] as string,
                                CommandLine = row["CommandLine"] as string
                            };
                            return IsGameProcess(item, selfPid, versionId);
                        }
                        finally
                        {
                            row.Dispose();
                        }
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        public static bool IsAlive(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                using (var p = Process.GetProcessById(pid))
                    return !p.HasExited;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>刷新列表：探测到的为准；本地记着但探测漏掉的，只有进程还在且命令行仍带标记才留。</summary>
        public static int Sync(InstanceRegistry registry, IEnumerable<RunningInstance> discovered)
        {
            return Sync(registry, discovered, IsAlive, null);
        }

        public static int Sync(InstanceRegistry registry, IEnumerable<RunningInstance> discovered,
            Func<int, bool> alive)
        {
            return Sync(registry, discovered, alive, null);
        }

        /// <summary>
        /// 刷新列表。<paramref name="verify"/> 给定时，本地留存的条目必须重新校验通过（防 PID 被复用后留幽灵）。
        /// </summary>
        public static int Sync(InstanceRegistry registry, IEnumerable<RunningInstance> discovered,
            Func<int, bool> alive, Func<RunningInstance, bool> verify)
        {
            if (registry == null) return 0;
            if (alive == null) alive = IsAlive;

            var merged = new Dictionary<int, RunningInstance>();
            if (discovered != null)
                foreach (var item in discovered)
                    if (item != null && item.Pid > 0) merged[item.Pid] = item;

            foreach (var local in registry.Snapshot())
            {
                if (local.Pid <= 0) continue;
                if (merged.TryGetValue(local.Pid, out var found))
                {
                    if (local.Root != null && string.Equals(local.VersionId, found.VersionId, StringComparison.OrdinalIgnoreCase))
                    {
                        found.Root = local.Root;
                        if (local.XmxMb > 0) found.XmxMb = local.XmxMb;
                    }
                    continue;
                }
                if (!alive(local.Pid)) continue;
                if (verify != null && !verify(local)) continue;
                merged[local.Pid] = local;
            }

            registry.Replace(merged.Values);
            return registry.Count;
        }

        /// <summary>
        /// Xmx 分摊：floor((单实例 / (N+1)) / 4) × 4，低于 1024 按下限 1024（floored 记一笔）。
        /// 没有实例在跑（N ≤ 0）时不做除法，直接用完整单实例值。
        /// </summary>
        public static SharePlan Share(int singleXmxMb, int runningCount)
        {
            int single = singleXmxMb < MinXmxMb ? MinXmxMb : singleXmxMb;
            if (runningCount <= 0)
            {
                int full = single / 4 * 4;
                if (full < MinXmxMb) full = MinXmxMb;
                return new SharePlan
                {
                    Slots = 1,
                    SingleMb = single,
                    RawMb = single,
                    XmxMb = full,
                    Floored = false
                };
            }

            int slots = runningCount + 1;
            int raw = single / slots;                  // 整数除法即 floor
            long value = raw / 4 * 4;                  // 向下取整到 4 的倍数

            bool floored = false;
            if (value < MinXmxMb)
            {
                value = MinXmxMb;
                floored = true;
            }
            return new SharePlan
            {
                Slots = slots,
                SingleMb = single,
                RawMb = raw,
                XmxMb = (int)value,
                Floored = floored
            };
        }

        // ---------------------------------------------------------------- 判定日志

        /// <summary>日志文件序号：同一秒内连写多份也不互相覆盖。</summary>
        private static int _logSeq;

        /// <summary>
        /// 每次判定写一份 logs\multi-*.log：探测到哪些 java、各自命令行片段、谁被排除、为什么弹或不弹。
        /// 弹窗之前先落盘，事后能逐条核对。
        /// </summary>
        public static string WriteDecisionLog(string baseDir, int selfPid, string versionId,
            IEnumerable<ProcCommandLine> probed, IEnumerable<RunningInstance> verified,
            int sameVersionRunning, bool warn, string note)
        {
            return WriteDecisionLog(baseDir, selfPid, versionId, probed, verified, sameVersionRunning,
                warn, note, null);
        }

        /// <summary>
        /// 同上，<paramref name="displayLine"/> 非空时多写一节「显示值」——
        /// 参数栏刷新时用它把「扫到几个实例 / 各自 PID / 最终显示值」一次记全。
        /// </summary>
        public static string WriteDecisionLog(string baseDir, int selfPid, string versionId,
            IEnumerable<ProcCommandLine> probed, IEnumerable<RunningInstance> verified,
            int sameVersionRunning, bool warn, string note, string displayLine)
        {
            var sb = new StringBuilder();
            sb.AppendLine("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] 多开判定");
            if (!string.IsNullOrEmpty(note)) sb.AppendLine(note);
            sb.AppendLine("启动器自身 PID: " + selfPid + "（判定时排除）");
            sb.AppendLine("当前版本 id: " + (string.IsNullOrEmpty(versionId) ? "(未选)" : versionId));

            int total = 0;
            var accepted = new HashSet<int>();
            if (verified != null)
                foreach (var v in verified) accepted.Add(v.Pid);

            sb.AppendLine("--- WMI 探测到的 java/javaw ---");
            if (probed != null)
            {
                foreach (var p in probed)
                {
                    total++;
                    sb.AppendLine(string.Format("PID {0} | name={1} | {2} | 判定={3} | cmd={4}",
                        p.Pid,
                        string.IsNullOrEmpty(p.Name) ? "(未知)" : p.Name,
                        p.StartTime == DateTime.MinValue ? "时间未知" : p.StartTime.ToString("HH:mm:ss"),
                        accepted.Contains(p.Pid) ? "算实例" : "不算",
                        Clip(p.CommandLine, 400)));
                }
            }
            if (total == 0) sb.AppendLine("(没有 java/javaw 进程)");

            sb.AppendLine("--- 判定 ---");
            int count = 0;
            if (verified != null)
            {
                foreach (var v in verified)
                {
                    count++;
                    sb.AppendLine(string.Format("实例 {0}: PID {1} · {2} · cmd={3}",
                        count, v.Pid, v.Describe(), Clip(v.CommandLine, 400)));
                }
            }
            sb.AppendLine("实例总数: " + count + "，其中当前版本: " + sameVersionRunning
                          + " → " + (warn ? "弹多开提醒" : "不弹提醒"));

            if (!string.IsNullOrEmpty(displayLine))
            {
                sb.AppendLine("--- 显示值 ---");
                sb.AppendLine(displayLine);
            }

            string dir = Path.Combine(string.IsNullOrEmpty(baseDir) ? LaunchLog.Dir : Path.Combine(baseDir, "logs"));
            try
            {
                Directory.CreateDirectory(dir);
                int seq = System.Threading.Interlocked.Increment(ref _logSeq);
                string file = Path.Combine(dir, string.Format("multi-{0}-{1:00}.log",
                    DateTime.Now.ToString("yyyyMMdd-HHmmss"), seq % 100));
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
                return file;
            }
            catch
            {
                return null;
            }
        }

        private static string Clip(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "(空)";
            return text.Length <= max ? text : text.Substring(0, max) + "…";
        }
    }
}
