using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    /// <summary>统一走一个 HttpClient：GET / POST / 带进度文件下载。</summary>
    public static class Downloader
    {
        private static readonly HttpClient Client = Create();

        private static HttpClient Create()
        {
            // Adoptium 的 /v3/binary/... 会 307 到 GitHub，再 302 到 release-assets CDN，
            // 必须显式允许自动跳转（默认是开的，这里写死免得被后来的手脚改掉）。
            var handler = new System.Net.Http.HttpClientHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 10,
                MaxConnectionsPerServer = 48,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("XCraftLauncher/1.0 (Minecraft Launcher)");
            return client;
        }

        public static string GetString(string url)
        {
            return Client.GetStringAsync(url).GetAwaiter().GetResult();
        }

        public static Task<string> GetStringAsync(string url)
        {
            return Client.GetStringAsync(url);
        }

        /// <summary>带自定义请求头（CurseForge 用 x-api-key）。</summary>
        public static string GetStringWithHeader(string url, string headerName, string headerValue)
        {
            return GetStringWithHeaderAsync(url, headerName, headerValue).GetAwaiter().GetResult();
        }

        public static async Task<string> GetStringWithHeaderAsync(string url, string headerName, string headerValue,
            CancellationToken token = default(CancellationToken))
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (!string.IsNullOrEmpty(headerName))
                    request.Headers.TryAddWithoutValidation(headerName, headerValue);
                using (var response = await Client.SendAsync(request, token).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}");
                    return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
        }

        public static async Task<string> GetStringAsync(string url, string bearer, CancellationToken ct = default(CancellationToken))
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (!string.IsNullOrEmpty(bearer))
                    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
                using (var response = await Client.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}：{text}");
                    return text;
                }
            }
        }

        public static async Task<string> PostAsync(string url, string body, string contentType,
            string bearer = null, CancellationToken ct = default(CancellationToken),
            string headerName = null, string headerValue = null)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, url))
            {
                request.Content = new StringContent(body ?? "", Encoding.UTF8, contentType);
                if (!string.IsNullOrEmpty(bearer))
                    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
                if (!string.IsNullOrEmpty(headerName))
                    request.Headers.TryAddWithoutValidation(headerName, headerValue);
                using (var response = await Client.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}：{text}");
                    return text;
                }
            }
        }

        public static Task<string> PostJsonAsync(string url, string json, string bearer = null, CancellationToken ct = default(CancellationToken))
        {
            return PostAsync(url, json, "application/json", bearer, ct);
        }

        public static Task<string> PostFormAsync(string url, string form, CancellationToken ct = default(CancellationToken))
        {
            return PostAsync(url, form, "application/x-www-form-urlencoded", null, ct);
        }

        /// <summary>返回原始状态码与响应体（OAuth 轮询要区分 400 + 错误码）。</summary>
        public static async Task<Tuple<int, string>> PostFormRawAsync(string url, string form, CancellationToken ct = default(CancellationToken))
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, url))
            {
                request.Content = new StringContent(form ?? "", Encoding.UTF8, "application/x-www-form-urlencoded");
                using (var response = await Client.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return Tuple.Create((int)response.StatusCode, text);
                }
            }
        }

        public static Task DownloadAsync(string url, string dest, Action<long, long> progress, CancellationToken ct)
        {
            return DownloadAsync(url, dest, progress, ct, null);
        }

        /// <summary>带日志版：把请求 URL、跳转后的最终 URL、状态码、体积都记下来。</summary>
        public static async Task DownloadAsync(string url, string dest, Action<long, long> progress, CancellationToken ct,
            Action<string> log)
        {
            // CurseForge 的文件 CDN 先试镜像，失败再回官方原链。
            string mirrored = Mirror.ModUrl(url);
            if (!string.Equals(mirrored, url, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await DownloadOnceAsync(mirrored, dest, progress, ct, log).ConfigureAwait(false);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    log?.Invoke("镜像下载失败，改走官方：" + ex.Message);
                }
            }
            await DownloadOnceAsync(url, dest, progress, ct, log).ConfigureAwait(false);
        }

        internal static async Task DownloadGameFileAsync(string url, string dest, long size, string sha1,
            Action<long> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            string staging = dest + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                bool segmented = size >= 8 * 1024 * 1024 && !string.IsNullOrEmpty(sha1);
                if (segmented)
                {
                    try
                    {
                        using (var file = File.Create(staging)) file.SetLength(size);
                        using (var segments = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            const int count = 4;
                            long received = 0;
                            var progressLock = new object();
                            async Task DownloadSegment(int index)
                            {
                                try
                                {
                                    await TransferGameFileAsync(url, staging, size, size * index / count,
                                        size * (index + 1) / count - 1,
                                        bytes =>
                                        {
                                            lock (progressLock) progress?.Invoke(received += bytes);
                                        },
                                        segments.Token).ConfigureAwait(false);
                                }
                                catch
                                {
                                    segments.Cancel();
                                    throw;
                                }
                            }

                            await Task.WhenAll(Enumerable.Range(0, count).Select(DownloadSegment)).ConfigureAwait(false);
                        }

                        if (!MatchesHash(staging, sha1)) throw new IOException("分段下载的文件校验失败。");
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        segmented = false;
                        progress?.Invoke(0);
                    }
                }

                if (!segmented)
                {
                    long received = 0;
                    await TransferGameFileAsync(url, staging, size, 0, null,
                        bytes => progress?.Invoke(received += bytes), ct).ConfigureAwait(false);
                    if (!MatchesHash(staging, sha1)) throw new IOException("下载文件校验失败。");
                }

                ct.ThrowIfCancellationRequested();
                if (File.Exists(dest)) File.Replace(staging, dest, null);
                else File.Move(staging, dest);
            }
            finally
            {
                try { File.Delete(staging); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal static bool MatchesHash(string path, string sha1)
            => string.IsNullOrEmpty(sha1) ||
                string.Equals(ModpackInstaller.Sha1Of(path), sha1, StringComparison.OrdinalIgnoreCase);

        private static async Task TransferGameFileAsync(string url, string staging, long size, long start, long? end,
            Action<int> received, CancellationToken ct)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (end.HasValue) request.Headers.Range = new RangeHeaderValue(start, end.Value);
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    using (var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                               .ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        var range = response.Content.Headers.ContentRange;
                        if (end.HasValue && (response.StatusCode != HttpStatusCode.PartialContent ||
                            range?.Unit != "bytes" || range.From != start || range.To != end || range.Length != size))
                            throw new IOException("下载源不支持所请求的文件分段。");

                        long expected = end.HasValue ? end.Value - start + 1 : size;
                        var buffer = new byte[expected > 0 && expected < 65536 ? (int)expected : 65536];
                        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var file = new FileStream(staging, end.HasValue ? FileMode.Open : FileMode.Create,
                                   FileAccess.Write, FileShare.Write, buffer.Length, true))
                        using (deadline.Token.Register(() => response.Dispose()))
                        {
                            file.Position = start;
                            long written = 0;
                            while (true)
                            {
                                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                                int length = await input.ReadAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false);
                                if (length == 0) break;
                                written += length;
                                if (expected > 0 && written > expected) throw new IOException("下载文件超过预期大小。");
                                await file.WriteAsync(buffer, 0, length, deadline.Token).ConfigureAwait(false);
                                received(length);
                            }
                            if (expected > 0 && written != expected) throw new IOException("下载文件大小不完整。");
                        }
                    }
                }
                catch (Exception) when (deadline.IsCancellationRequested)
                {
                    ct.ThrowIfCancellationRequested();
                    throw new IOException("下载源连续 15 秒未响应。");
                }
            }
        }

        private static async Task DownloadOnceAsync(string url, string dest, Action<long, long> progress,
            CancellationToken ct, Action<string> log)
        {
            string dir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using (var response = await Client
                       .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                       .ConfigureAwait(false))
            {
                long total = response.Content.Headers.ContentLength ?? -1;
                if (log != null)
                {
                    string finalUrl = response.RequestMessage == null || response.RequestMessage.RequestUri == null
                        ? url
                        : response.RequestMessage.RequestUri.GetLeftPart(UriPartial.Path);
                    log(string.Format("下载 {0} → {1}（状态 {2}，{3}）", url, finalUrl,
                        (int)response.StatusCode, total > 0 ? ExportResult.SizeText(total) : "体积未知"));
                }
                response.EnsureSuccessStatusCode();

                using (var file = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    var buffer = new byte[81920];
                    long done = 0;
                    int read;
                    while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                    {
                        await file.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                        done += read;
                        progress?.Invoke(done, total);
                    }
                }
            }
        }
    }
}
