using System;
using System.Collections.Generic;

namespace XCraft.Core
{
    /// <summary>内存档位：低 0.3 / 中 0.5 / 高 0.8。</summary>
    public enum MemoryTier
    {
        Low = 0,
        Medium = 1,
        High = 2
    }

    /// <summary>一次内存计算的结论：交给 JVM 的 Xmx，以及它是怎么来的。</summary>
    public class MemoryPlan
    {
        public int XmxMb;
        public MemoryTier Tier;
        public int FreeMb;
        public int TotalMb;

        /// <summary>命中配置里的上次结果，这次没有重算。</summary>
        public bool Reused;

        /// <summary>系数算出来不足下限（或超过空闲本身），走了兜底。</summary>
        public bool Floored;

        public string Note;
    }

    /// <summary>
    /// 自动最大内存：xmx = floor(清理后空闲 × 档位系数)，向下取整到 4 的倍数，
    /// 不足 1024 取 1024，且不超过空闲本身。物理内存或档位变动才重算，否则复用上次结果。
    /// </summary>
    public static class MemoryTuner
    {
        public const int MinXmxMb = 1024;

        public static double Factor(MemoryTier tier)
        {
            switch (tier)
            {
                case MemoryTier.Low: return 0.3;
                case MemoryTier.High: return 0.8;
                default: return 0.5;
            }
        }

        public static string Key(MemoryTier tier)
        {
            if (tier == MemoryTier.Low) return "low";
            if (tier == MemoryTier.High) return "high";
            return "medium";
        }

        public static string Name(MemoryTier tier)
        {
            if (tier == MemoryTier.Low) return "低档";
            if (tier == MemoryTier.High) return "高档";
            return "中档";
        }

        public static MemoryTier Parse(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return MemoryTier.Medium;
            switch (key.Trim().ToLowerInvariant())
            {
                case "low":
                case "低":
                case "低档":
                    return MemoryTier.Low;
                case "high":
                case "高":
                case "高档":
                    return MemoryTier.High;
                default:
                    return MemoryTier.Medium;
            }
        }

        /// <summary>核心公式。floored 表示走了下限/上限兜底。</summary>
        public static int XmxFromFree(int freeMb, MemoryTier tier, out bool floored)
        {
            floored = false;
            if (freeMb <= 0) return MinXmxMb;

            long value = (long)Math.Floor(freeMb * Factor(tier));
            value = value / 4 * 4;                        // 向下取整到 4 的倍数

            if (value < MinXmxMb)
            {
                value = MinXmxMb;                         // 空闲太少时按下限兜底
                floored = true;
            }
            if (value > freeMb)
            {
                value = freeMb;                           // 上限不超过空闲本身
                floored = true;
            }
            return (int)value;
        }

        public static int XmxFromFree(int freeMb, MemoryTier tier)
        {
            return XmxFromFree(freeMb, tier, out _);
        }

        /// <summary>只算不写：主页在还没启动过时用它显示预计值。</summary>
        public static MemoryPlan Preview(Config cfg, int freeMb, int totalMb, string instanceTier = null)
        {
            var tier = Parse(instanceTier ?? cfg?.MemoryTierName);
            bool floored;
            var plan = new MemoryPlan
            {
                Tier = tier,
                FreeMb = freeMb,
                TotalMb = totalMb,
                XmxMb = XmxFromFree(freeMb, tier, out floored),
                Floored = floored
            };
            plan.Note = Describe(plan);
            return plan;
        }

        /// <summary>带配置缓存：物理内存和档位都没变就用上次算的值，否则重算并写回配置。</summary>
        public static MemoryPlan Recommend(Config cfg, int freeMb, int totalMb)
        {
            var plan = Preview(cfg, freeMb, totalMb);

            bool cacheValid = cfg != null && cfg.CachedXmxMb > 0
                && string.Equals(cfg.CachedXmxTier, Key(plan.Tier), StringComparison.OrdinalIgnoreCase)
                && cfg.CachedXmxTotalMb == totalMb;

            if (cacheValid)
            {
                plan.XmxMb = cfg.CachedXmxMb;
                plan.Reused = true;
                plan.Note = "沿用上次结果（物理内存与档位未变）";
                return plan;
            }

            if (cfg != null)
            {
                cfg.CachedXmxMb = plan.XmxMb;
                cfg.CachedXmxTier = Key(plan.Tier);
                cfg.CachedXmxTotalMb = totalMb;
            }
            return plan;
        }

        /// <summary>配置里的缓存是否还能用（档位与物理内存都没变）。</summary>
        public static bool HasValidCache(Config cfg, int totalMb)
        {
            return cfg != null && cfg.CachedXmxMb > 0
                && string.Equals(cfg.CachedXmxTier, Key(Parse(cfg.MemoryTierName)), StringComparison.OrdinalIgnoreCase)
                && cfg.CachedXmxTotalMb == totalMb;
        }

        /// <summary>最终生效值：自动用上次算的，手动用滑块。</summary>
        public static int EffectiveXmx(Config cfg)
        {
            if (cfg == null) return 4096;
            if (cfg.AutoMemory && cfg.CachedXmxMb > 0) return cfg.CachedXmxMb;
            return Math.Max(512, cfg.MaxMemoryMb);
        }

        /// <summary>「自动·中档」/「手动」。</summary>
        public static string DisplayTag(Config cfg)
        {
            if (cfg == null || !cfg.AutoMemory) return "手动";
            return "自动·" + Name(Parse(cfg.MemoryTierName));
        }

        public static string Describe(MemoryPlan plan)
        {
            if (plan == null) return "";
            string tag = Name(plan.Tier) + " ×" + Factor(plan.Tier).ToString("0.0");
            if (!plan.Floored)
                return "空闲 " + plan.FreeMb + " MB × " + tag + " = " + plan.XmxMb + " MB";
            if (plan.FreeMb < MinXmxMb)
                return "空闲只有 " + plan.FreeMb + " MB，按上限取 " + plan.XmxMb + " MB";
            return "空闲偏少（" + plan.FreeMb + " MB），按 " + MinXmxMb + " MB 下限";
        }

        /// <summary>
        /// Java 8 与 17+ 两套 GC 参数；9–16 沿用 8 那套（G1 自 9 起本来就是默认）。
        /// 只用 product 级开关：G1NewSizePercent / G1MaxNewSizePercent 在 JDK 17–25 仍属实验参数，
        /// 不加 -XX:+UnlockExperimentalVMOptions 直接传，JVM 会拒绝启动并弹
        /// 「Error: VM option 'G1NewSizePercent' is experimental」「Could not create the Java Virtual Machine」。
        /// </summary>
        public static List<string> GcArgs(int javaMajor)
        {
            var args = new List<string> { "-XX:+UseG1GC" };
            args.Add("-XX:MaxGCPauseMillis=50");
            if (javaMajor >= 17)
            {
                args.Add("-XX:+ParallelRefProcEnabled");
                args.Add("-XX:+DisableExplicitGC");
                args.Add("-XX:G1ReservePercent=20");
            }
            return args;
        }

        /// <summary>32 位 JVM 的堆上限（受 2–3G 用户态地址空间限制，实践值 1.5G）。</summary>
        public const int MaxXmx32BitMb = 1536;

        /// <summary>把 -Xmx 收到 JVM 能吃下的范围：非正数兜底、32 位压到 1.5G。</summary>
        public static int ClampXmx(int xmxMb, bool java32Bit)
        {
            int value = xmxMb > 0 ? xmxMb : MinXmxMb;
            if (java32Bit && value > MaxXmx32BitMb) value = MaxXmx32BitMb;
            return Math.Max(256, value);
        }

        /// <summary>-Xmx / -Xms，按需追加 GC 参数。</summary>
        public static List<string> MemoryArgs(int xmxMb, int javaMajor, bool gcTuning)
        {
            int xmx = Math.Max(512, xmxMb);
            int xms = Math.Max(256, xmx / 2);
            var args = new List<string> { "-Xmx" + xmx + "M", "-Xms" + xms + "M" };
            if (gcTuning) args.AddRange(GcArgs(javaMajor));
            return args;
        }
    }
}
