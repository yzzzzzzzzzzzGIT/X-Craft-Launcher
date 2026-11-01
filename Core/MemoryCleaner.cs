using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace XCraft.Core
{
    /// <summary>单个进程的清理前后采样，供汇总与测试使用。</summary>
    public class ProcSample
    {
        public int Pid;
        public string Name = "";
        public long BeforeBytes;
        public long AfterBytes;
        public bool Cleaned;
    }

    public class CleanSummary
    {
        /// <summary>参与汇总的进程数。</summary>
        public int Processes;

        /// <summary>成功清掉工作集的进程数。</summary>
        public int Cleaned;

        /// <summary>打不开 / 无权 / 系统进程，一律跳过。</summary>
        public int Skipped;

        /// <summary>释放量（MB，正的差值累加后取整）。</summary>
        public long ReleasedMb;
    }

    /// <summary>
    /// 启动前内存清理：只对每个进程调用 SetProcessWorkingSetSize(-1,-1)（等价 EmptyWorkingSet），
    /// 强行把工作集里的页换出去，由系统按需重读。
    /// 红线：不碰待机列表（EmptyStandbyList）、不改注册表、不调 SetSystemFileCacheSize、
    /// 不结束任何进程、不提权——本类只导出两个 kernel32 调用，别的都碰不到。
    /// </summary>
    public static class MemoryCleaner
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        // 只申请「查询 + 调工作集配额」两个权限，绝不带 PROCESS_TERMINATE
        private const uint ProcessQueryInformation = 0x0400;
        private const uint ProcessSetQuota = 0x0100;
        private const long OneMb = 1024L * 1024L;

        /// <summary>物理内存总量与当前可用量（MB）。</summary>
        public static void GetMemoryMb(out int totalMb, out int freeMb)
        {
            totalMb = 0;
            freeMb = 0;
            try
            {
                var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
                if (!GlobalMemoryStatusEx(ref status)) return;
                totalMb = (int)(status.ullTotalPhys / OneMb);
                freeMb = (int)(status.ullAvailPhys / OneMb);
            }
            catch
            {
                // 读不到就交给调用方兜底
            }
        }

        public static int TotalMb()
        {
            int total, free;
            GetMemoryMb(out total, out free);
            return total;
        }

        public static int FreeMb()
        {
            int total, free;
            GetMemoryMb(out total, out free);
            return free;
        }

        /// <summary>
        /// 遍历全部进程清工作集。跳过 4 号以下的系统进程和启动器自己（清了界面要重绘一遍，不值当）。
        /// 打不开的进程直接跳过，绝不留任何结束/提权的路径。
        /// </summary>
        public static CleanSummary ReleaseWorkingSets(Action<string> log)
        {
            int totalBefore, freeBefore;
            GetMemoryMb(out totalBefore, out freeBefore);

            var samples = new List<ProcSample>();
            Process[] all;
            try
            {
                all = Process.GetProcesses();
            }
            catch
            {
                return new CleanSummary();
            }

            int self = 0;
            try { self = Process.GetCurrentProcess().Id; } catch { }
            int skipped = 0;

            foreach (Process process in all)
            {
                if (process == null) continue;
                try
                {
                    int pid = process.Id;
                    if (pid <= 4 || pid == self)
                    {
                        skipped++;
                        continue;
                    }

                    long before;
                    try { before = process.WorkingSet64; }
                    catch { skipped++; continue; }

                    string name = "";
                    try { name = process.ProcessName; } catch { name = "?"; }

                    bool ok = false;
                    IntPtr handle = IntPtr.Zero;
                    try
                    {
                        handle = OpenProcess(ProcessQueryInformation | ProcessSetQuota, false, pid);
                        if (handle != IntPtr.Zero)
                            ok = SetProcessWorkingSetSize(handle, (IntPtr)(-1), (IntPtr)(-1));
                    }
                    catch
                    {
                        ok = false;
                    }
                    finally
                    {
                        if (handle != IntPtr.Zero) CloseHandle(handle);
                    }

                    if (!ok)
                    {
                        skipped++;
                        continue;
                    }

                    long after = before;
                    try { after = process.WorkingSet64; } catch { }
                    samples.Add(new ProcSample
                    {
                        Pid = pid,
                        Name = name,
                        BeforeBytes = before,
                        AfterBytes = after,
                        Cleaned = true
                    });
                }
                finally
                {
                    try { process.Dispose(); } catch { }
                }
            }

            CleanSummary summary = Summarize(samples);
            summary.Skipped = skipped;

            // 工作集是被异步换出去的，逐进程的 WorkingSet64 往往来不及更新；
            // 用系统可用内存的前后差兜底，取两者更大的那个当释放量。
            int totalAfter, freeAfter;
            GetMemoryMb(out totalAfter, out freeAfter);
            long systemDelta = freeAfter - freeBefore;
            if (systemDelta > summary.ReleasedMb) summary.ReleasedMb = systemDelta;

            if (log != null)
                log(string.Format("清理内存：成功 {0} 个进程，跳过 {1} 个，释放约 {2} MB（可用 {3} → {4} MB；只清工作集，未结束任何进程）。",
                    summary.Cleaned, summary.Skipped, summary.ReleasedMb, freeBefore, freeAfter));
            return summary;
        }

        /// <summary>纯汇总：只累计 before &gt; after 的正差值。测试拿假进程列表跑这一层，不真清。</summary>
        public static CleanSummary Summarize(IList<ProcSample> samples)
        {
            var summary = new CleanSummary();
            if (samples == null) return summary;

            long bytes = 0;
            foreach (ProcSample sample in samples)
            {
                if (sample == null) continue;
                summary.Processes++;
                if (!sample.Cleaned)
                {
                    summary.Skipped++;
                    continue;
                }
                summary.Cleaned++;
                long delta = sample.BeforeBytes - sample.AfterBytes;
                if (delta > 0) bytes += delta;
            }
            summary.ReleasedMb = bytes / OneMb;
            return summary;
        }
    }
}
