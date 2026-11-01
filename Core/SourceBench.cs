using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    public class SourceEndpoint
    {
        public string Name;
        public string Base;
        /// <summary>official / bmclapi / custom</summary>
        public string Kind;

        public string ProbeUrl => Base.TrimEnd('/') + "/mc/game/version_manifest_v2.json";

        public override string ToString() => Name + "  ·  " + Base;
    }

    public class SourceMeasure
    {
        public SourceEndpoint Source;
        public bool Ok;
        public int MedianMs = -1;
        public readonly List<int> Samples = new List<int>();
        public string Error;

        public string Text
        {
            get
            {
                if (Source == null) return "?";
                if (!Ok) return Source.Name + " 不可用" + (string.IsNullOrEmpty(Error) ? "" : "（" + Error + "）");
                return string.Format("{0} {1} ms（{2}）", Source.Name, MedianMs,
                    string.Join(" / ", Samples.Select(s => s.ToString())));
            }
        }
    }

    public class BenchResult
    {
        public readonly List<SourceMeasure> Items = new List<SourceMeasure>();
        public string FastestBase;
        public string FastestName;
        public DateTime At = DateTime.Now;
        public string CustomBase;

        public SourceMeasure Fastest =>
            Items.FirstOrDefault(i => i.Ok && string.Equals(i.Source?.Base, FastestBase, StringComparison.OrdinalIgnoreCase));

        public string Text
        {
            get
            {
                if (Items.Count == 0) return "还没有测速结果";
                var parts = Items.Select(i => i.Text).ToList();
                if (!string.IsNullOrEmpty(FastestName))
                    parts.Add("最快：" + FastestName);
                else
                    parts.Add("三个源都连不上");
                return string.Join("；", parts);
            }
        }

        public IEnumerable<string> Order
        {
            get
            {
                foreach (var item in Items.Where(i => i.Ok).OrderBy(i => i.MedianMs))
                    yield return item.Source.Base;
                foreach (var item in Items.Where(i => !i.Ok))
                    yield return item.Source.Base;
            }
        }
    }

    /// <summary>
    /// 下载源测速：官方 / BMCLAPI / 自定义镜像，各测 3 次取中位数，3 秒超时，三个源并发。
    /// 结果按 30 分钟缓存；「自动选最快源」把它们排好后写进 <see cref="Mirror.ActiveBase"/>，
    /// 失败时 <see cref="NextFallback"/> 顺着同一份排序换下一个。
    /// </summary>
    public static class SourceBench
    {
        public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(30);
        public const int Rounds = 3;
        public const int TimeoutMs = 3000;

        private static readonly object Gate = new object();
        private static BenchResult _cache;

        public static List<SourceEndpoint> BuildSources(string customBase)
        {
            var list = new List<SourceEndpoint>
            {
                new SourceEndpoint { Name = "官方源", Base = Mirror.OfficialBaseValue, Kind = "official" },
                new SourceEndpoint { Name = "BMCLAPI", Base = Mirror.BmclapiBase, Kind = "bmclapi" }
            };
            string custom = Normalize(customBase);
            if (!string.IsNullOrEmpty(custom))
                list.Add(new SourceEndpoint { Name = "自定义镜像", Base = custom, Kind = "custom" });
            return list;
        }

        public static string Normalize(string baseUrl)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) return null;
            string value = baseUrl.Trim().TrimEnd('/');
            if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                value = "https://" + value;
            return value;
        }

        /// <summary>中位数：偶数个取偏小的那个（3 次正好是中间那次）。</summary>
        public static int Median(IList<int> samples)
        {
            if (samples == null || samples.Count == 0) return -1;
            var sorted = samples.OrderBy(v => v).ToList();
            return sorted[(sorted.Count - 1) / 2];
        }

        public static bool IsCacheFresh(DateTime at, DateTime now)
        {
            if (at == default(DateTime)) return false;
            var age = now - at;
            return age >= TimeSpan.Zero && age < Ttl;
        }

        public static BenchResult Last
        {
            get { lock (Gate) return _cache; }
        }

        public static bool TryGetCache(out BenchResult result)
        {
            lock (Gate)
            {
                result = _cache;
                if (result == null) return false;
                return IsCacheFresh(result.At, DateTime.Now);
            }
        }

        public static void Invalidate()
        {
            lock (Gate) _cache = null;
        }

        public static void Store(BenchResult result)
        {
            lock (Gate) _cache = result;
        }

        public static async Task<SourceMeasure> MeasureAsync(SourceEndpoint source, int rounds, int timeoutMs,
            CancellationToken ct)
        {
            var measure = new SourceMeasure { Source = source };
            for (int i = 0; i < rounds; i++)
            {
                ct.ThrowIfCancellationRequested();
                var sw = Stopwatch.StartNew();
                try
                {
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        cts.CancelAfter(timeoutMs);
                        await Downloader.GetStringAsync(source.ProbeUrl, null, cts.Token).ConfigureAwait(false);
                    }
                    sw.Stop();
                    measure.Samples.Add((int)sw.ElapsedMilliseconds);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    measure.Error = "超时 " + timeoutMs + " ms";
                }
                catch (Exception ex)
                {
                    measure.Error = ex.GetType().Name;
                }
            }

            measure.Ok = measure.Samples.Count > 0;
            if (measure.Ok)
            {
                measure.MedianMs = Median(measure.Samples);
                measure.Error = null;
            }
            return measure;
        }

        public static async Task<BenchResult> RunAsync(string customBase, int rounds = Rounds,
            int timeoutMs = TimeoutMs, Action<SourceMeasure> onMeasured = null, CancellationToken ct = default(CancellationToken))
        {
            var sources = BuildSources(customBase);
            var tasks = sources.Select(async source =>
            {
                var measure = await MeasureAsync(source, rounds, timeoutMs, ct).ConfigureAwait(false);
                onMeasured?.Invoke(measure);
                return measure;
            }).ToArray();

            var measures = (await Task.WhenAll(tasks).ConfigureAwait(false)).ToList();

            var result = new BenchResult
            {
                At = DateTime.Now,
                CustomBase = Normalize(customBase)
            };
            result.Items.AddRange(measures);

            var fastest = measures.Where(m => m.Ok).OrderBy(m => m.MedianMs).FirstOrDefault();
            if (fastest != null)
            {
                result.FastestBase = fastest.Source.Base;
                result.FastestName = fastest.Source.Name;
            }

            Store(result);
            return result;
        }

        /// <summary>把结果落到 <see cref="Mirror.ActiveBase"/>；返回生效的 Base。</summary>
        public static string Apply(BenchResult result, string preferredKind = null)
        {
            if (result == null) return Mirror.ActiveBase;
            string target = null;
            if (!string.IsNullOrEmpty(preferredKind))
            {
                var pick = result.Items.FirstOrDefault(i => i.Ok &&
                    string.Equals(i.Source.Kind, preferredKind, StringComparison.OrdinalIgnoreCase));
                if (pick != null) target = pick.Source.Base;
            }
            if (string.IsNullOrEmpty(target)) target = result.FastestBase;
            if (!string.IsNullOrEmpty(target)) Mirror.ActiveBase = target;
            return Mirror.ActiveBase;
        }

        /// <summary>当前源失败时换下一个可用源，返回新 Base（没有下一个就原样返回）。</summary>
        public static string NextFallback(string failedBase)
        {
            var result = Last;
            if (result == null) return Mirror.ActiveBase;
            string current = Normalize(failedBase) ?? Mirror.ActiveBase;
            var order = result.Order.Select(Normalize).Where(b => !string.IsNullOrEmpty(b)).ToList();
            int index = order.FindIndex(b => string.Equals(b, current, StringComparison.OrdinalIgnoreCase));
            if (index < 0 || order.Count <= 1) return Mirror.ActiveBase;

            string next = order[(index + 1) % order.Count];
            if (string.Equals(next, current, StringComparison.OrdinalIgnoreCase)) return Mirror.ActiveBase;
            Mirror.ActiveBase = next;
            return next;
        }
    }
}
