using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    public class JdkPackage
    {
        public string Vendor { get; set; }
        public int Major { get; set; }
        public string Name { get; set; }
        public string Url { get; set; }
        public long Size { get; set; }
        public string FileName { get; set; }
        public string Component { get; set; }

        public string Text => string.Format("{0} {1}（{2}，{3}）", Vendor, Name,
            Major > 0 ? "Java " + Major : "?", ExportResult.SizeText(Size));

        public override string ToString() => Text;
    }

    public class JdkInstallResult
    {
        public bool Ok;
        public string JavaPath;
        public string Directory;
        public string Message;
    }

    /// <summary>
    /// Java 大版本要求 + 自动下载（Adoptium 优先，Mojang 官方运行时兜底）。
    /// 对应 PCL 的 <c>JavaDownloadInfo</c> / <c>GetJavaRequirement</c>（ModJava.cs:291）与
    /// <c>CreateJavaDownloadLoader</c>（ModJava.cs:940），下载到
    /// <c>&lt;启动器目录&gt;\runtime\jdk&lt;大版本&gt;\</c>。
    /// </summary>
    public static class JdkInstaller
    {
        private const string AdoptiumApi = "https://api.adoptium.net/v3/assets/latest";
        private const string AdoptiumBinary = "https://api.adoptium.net/v3/binary/latest";
        private const string MojangRuntime = "https://launchermeta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json";
        private const string ZuluPackages = "https://api.azul.com/metadata/v1/zulu/packages/";
        private static readonly object InstallDirectoryLock = new object();

        private static readonly Dictionary<string, int> MojangComponents = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "jre-legacy", 8 },
            { "java-runtime-alpha", 16 },
            { "java-runtime-beta", 17 },
            { "java-runtime-gamma", 17 },
            { "java-runtime-delta", 21 },
            { "java-runtime-epsilon", 25 }
        };

        /// <summary>Adoptium 直链：不管 assets 接口给不给，这条永远能拿到该大版本的 GA zip（会 302 到 GitHub）。</summary>
        public static string DirectUrl(int major)
        {
            return string.Format("{0}/{1}/ga/windows/x64/jdk/hotspot/normal/eclipse", AdoptiumBinary, major);
        }

        public static string RuntimeRoot => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runtime");

        public static string JavaHomeFor(int major) => Path.Combine(RuntimeRoot, "jdk" + major);

        internal static string JavaHomeFor(int major, string distribution)
        {
            string home = JavaHomeFor(major);
            switch (distribution)
            {
                case "temurin": return home + "-temurin";
                case "zulu": return home + "-zulu";
                case "mojang": return home + "-mojang";
                default: return home;
            }
        }

        // ------------------------------------------------------------ 版本要求

        /// <summary>
        /// 该游戏版本需要哪个 Java 大版本（照 PCL 的分档：1.20.5+ → 21，1.18–1.20.4 → 17，1.17 → 16，更老 → 8）。
        /// 1.21.x 官方只要求 Java 21，不往 25 上指；25 只在界面上手动选。
        /// </summary>
        public static int RequiredMajor(string mcVersion)
        {
            int major, minor, patch;
            if (!ParseMc(mcVersion, out major, out minor, out patch)) return 8;
            if (major >= 26) return 25;
            if (major > 1) return 21;
            if (minor >= 21) return 21;
            if (minor == 20 && patch >= 5) return 21;
            if (minor >= 18) return 17;
            if (minor == 17) return 16;
            return 8;
        }

        public static bool ParseMc(string version, out int major, out int minor, out int patch)
        {
            major = minor = patch = 0;
            if (string.IsNullOrEmpty(version)) return false;
            string text = version.Trim();
            if (text.StartsWith("1.", StringComparison.Ordinal)) { }
            string[] parts = text.Split('.', '-', '_');
            if (parts.Length < 2) return false;
            if (!int.TryParse(parts[0], out major)) return false;
            if (!int.TryParse(new string(parts[1].TakeWhile(char.IsDigit).ToArray()), out minor)) return false;
            if (parts.Length > 2) int.TryParse(new string(parts[2].TakeWhile(char.IsDigit).ToArray()), out patch);
            return major > 0;
        }

        /// <summary>本地有没有够用的 Java：先找完全等于要求的大版本，再找最小的更大版本。</summary>
        public static JavaEntry Choose(IEnumerable<JavaEntry> list, int required, out bool tooOld)
        {
            tooOld = false;
            if (list == null) return null;
            var available = list.Where(j => j != null).ToList();
            if (available.Count == 0) return null;

            JavaEntry exact = available.FirstOrDefault(j => j.Major == required);
            if (exact != null) return exact;

            JavaEntry newer = available.Where(j => j.Major > required).OrderBy(j => j.Major).FirstOrDefault();
            if (newer != null) return newer;

            tooOld = available.All(j => j.Major > 0 && j.Major < required);
            return available.OrderByDescending(j => j.Major).FirstOrDefault();
        }

        public static string FindJavaExe(string javaHome)
        {
            if (string.IsNullOrEmpty(javaHome)) return null;
            foreach (string name in new[] { "javaw.exe", "java.exe" })
            {
                string path = Path.Combine(javaHome, "bin", name);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        // ------------------------------------------------------------ 列表

        public static List<JdkPackage> ListAdoptium(int major)
        {
            string url = string.Format("{0}/{1}/hotspot?os=windows&architecture=x64&image_type=jdk&page_size=5",
                AdoptiumApi, major);
            var list = new List<JdkPackage>();
            string text;
            try
            {
                // Adoptium 前面的 WAF 对没有 Accept 的客户端不一定放行，显式要 JSON
                text = Downloader.GetStringWithHeader(url, "Accept", "application/json");
            }
            catch
            {
                // 接口不通就交给直链 / Mojang 兜底，不在这里炸
                return list;
            }
            var array = Json.Arr(Json.Ser.DeserializeObject(text));
            if (array == null) return list;

            foreach (object raw in array)
            {
                var node = Json.Obj(raw);
                if (node == null) continue;
                string link = Json.GetStr(node, "binary.package.link");
                string name = Json.GetStr(node, "binary.package.name");
                if (string.IsNullOrEmpty(link)) continue;

                list.Add(new JdkPackage
                {
                    Vendor = "Adoptium",
                    Major = Json.Int(Json.Get(node, "version.major"), major),
                    Name = Json.GetStr(node, "release_name") ?? name,
                    Url = link,
                    Size = Json.Long(Json.Get(node, "binary.package.size")),
                    FileName = name ?? Path.GetFileName(new Uri(link).AbsolutePath),
                    Component = "Temurin JDK"
                });
            }
            return list;
        }

        /// <summary>Mojang 官方 java-runtime 组件（只列 windows-x64），供 Adoptium 拉不动时兜底。</summary>
        public static List<JdkPackage> ListMojang()
        {
            string text = Downloader.GetString(MojangRuntime);
            var root = Json.ParseText(text);
            var platforms = Json.GetObj(root, "windows-x64");
            var list = new List<JdkPackage>();
            if (platforms == null) return list;

            foreach (var pair in platforms)
            {
                int major;
                if (!MojangComponents.TryGetValue(pair.Key, out major)) continue;
                var versions = Json.Arr(pair.Value);
                if (versions == null || versions.Length == 0) continue;

                var first = Json.Obj(versions[0]);
                string manifest = Json.GetStr(first, "manifest.url");
                if (string.IsNullOrEmpty(manifest)) continue;

                list.Add(new JdkPackage
                {
                    Vendor = "Mojang",
                    Major = major,
                    Name = Json.GetStr(first, "version.name") ?? pair.Key,
                    Url = manifest,
                    Size = Json.Long(Json.Get(first, "manifest.size")),
                    FileName = pair.Key,
                    Component = pair.Key
                });
            }
            return list.OrderBy(p => p.Major).ToList();
        }

        // ------------------------------------------------------------ 安装

        internal static JdkPackage FindZulu(int major)
        {
            string url = ZuluPackages + "?java_version=" + major + "&os=windows&arch=x86_64&archive_type=zip"
                + "&java_package_type=jdk&javafx_bundled=false&release_status=ga&availability_types=CA&latest=true";
            string response = Downloader.GetStringWithHeader(url, "Accept", "application/json");
            var packages = Json.Arr(Json.Ser.DeserializeObject(response)) ?? Array.Empty<object>();
            foreach (object item in packages)
            {
                var node = Json.Obj(item);
                string name = Json.GetStr(node, "name");
                string link = Json.GetStr(node, "download_url");
                if (name == null || !name.Contains("-ca-jdk") || !name.EndsWith("-win_x64.zip", StringComparison.Ordinal)
                    || !Uri.TryCreate(link, UriKind.Absolute, out Uri uri)
                    || uri.Scheme != Uri.UriSchemeHttps || uri.Host != "cdn.azul.com") continue;

                return new JdkPackage { Vendor = "Azul Zulu", Major = major, Name = name, Url = link, FileName = name };
            }
            return null;
        }

        internal static async Task<JdkInstallResult> InstallDistributionAsync(int major, string distribution,
            Action<double> progress, Action<string> log, CancellationToken ct)
        {
            if (distribution == "auto") return await InstallBestAsync(major, progress, log, ct).ConfigureAwait(false);

            JdkPackage package;
            switch (distribution)
            {
                case "temurin":
                    package = TemurinDirectPackage(major);
                    break;
                case "zulu":
                    package = FindZulu(major);
                    break;
                case "mojang":
                    package = ListMojang().FirstOrDefault(p => p.Major == major);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(distribution));
            }
            ct.ThrowIfCancellationRequested();
            if (package == null)
                return new JdkInstallResult { Message = "此发行版没有 Java " + major + " 的 Windows x64 下载包。" };

            string target = JavaHomeFor(major, distribution);
            return await InstallIntoAsync(package, target, progress, log, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// 某个大版本的候选包，按优先级：Adoptium assets 接口 → Adoptium 直链 → Mojang 官方运行时。
        /// Adoptium 的 assets 接口对 Java 25 正常返回（release jdk-25.0.5+8）；直链再保一层底，
        /// 因为它只依赖 v3/binary 这一个端点；Mojang 清单里有 java-runtime-epsilon(25) 就排最后。
        /// </summary>
        public static List<JdkPackage> Candidates(int major)
        {
            var result = new List<JdkPackage>();
            try
            {
                result.AddRange(ListAdoptium(major));
            }
            catch
            {
            }

            result.Add(TemurinDirectPackage(major));

            try
            {
                foreach (JdkPackage package in ListMojang())
                {
                    if (package.Major == major) result.Add(package);
                }
            }
            catch
            {
            }
            return result;
        }

        private static JdkPackage TemurinDirectPackage(int major) => new JdkPackage
        {
            Vendor = "Adoptium",
            Major = major,
            Name = "Temurin JDK " + major + " GA（直链）",
            Url = DirectUrl(major),
            FileName = "TemurinJDK" + major + ".zip",
            Component = "temurin-jdk" + major
        };

        /// <summary>依次试候选源，第一个成功的算数；全失败时把每条的原因拼出来。</summary>
        public static async Task<JdkInstallResult> InstallBestAsync(int major, Action<double> progress,
            Action<string> log, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string installed = FindJavaExe(JavaHomeFor(major));
            if (installed != null)
            {
                progress?.Invoke(100);
                return new JdkInstallResult { Ok = true, JavaPath = installed, Directory = JavaHomeFor(major),
                    Message = "已安装 Java " + major };
            }
            List<JdkPackage> candidates = Candidates(major);
            var failures = new List<string>();
            foreach (JdkPackage package in candidates)
            {
                ct.ThrowIfCancellationRequested();
                log?.Invoke("尝试 " + package.Vendor + "：" + package.Url);
                JdkInstallResult result = await InstallAsync(package, progress, log, ct).ConfigureAwait(false);
                if (result != null && result.Ok) return result;

                string message = result == null ? "没有返回结果" : result.Message;
                failures.Add(package.Vendor + " " + package.Url + " → " + message);
                log?.Invoke("这条不通：" + message + "，换下一个源");
            }
            return new JdkInstallResult
            {
                Ok = false,
                Message = "Java " + major + " 所有源都失败：" + string.Join("；", failures)
            };
        }

        public static Task<JdkInstallResult> InstallAsync(JdkPackage package, Action<double> progress,
            Action<string> log, CancellationToken ct)
        {
            if (package == null || string.IsNullOrEmpty(package.Url))
                return Task.FromResult(new JdkInstallResult { Ok = false, Message = "没有可下载的 Java 包" });
            return InstallIntoAsync(package, JavaHomeFor(package.Major), progress, log, ct);
        }

        private static Task<JdkInstallResult> InstallIntoAsync(JdkPackage package, string target, Action<double> progress,
            Action<string> log, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string existing = FindJavaExe(target);
            if (existing != null)
                return Task.FromResult(new JdkInstallResult { Ok = true, JavaPath = existing, Directory = target,
                    Message = "已安装到 " + target });
            if (string.Equals(package.Vendor, "Mojang", StringComparison.OrdinalIgnoreCase))
                return InstallMojangAsync(package, target, progress, log, ct);
            return InstallZipAsync(package, target, progress, log, ct);
        }

        private static async Task<JdkInstallResult> InstallZipAsync(JdkPackage package, string target, Action<double> progress,
            Action<string> log, CancellationToken ct)
        {
            string temp = Path.Combine(RuntimeRoot, "download", Guid.NewGuid().ToString("N") + ".zip");
            string staging = Path.Combine(RuntimeRoot, "download", Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(temp));
                log?.Invoke("下载 " + package.Text);

                double lastReport = -1;
                await Downloader.DownloadAsync(package.Url, temp, (done, total) =>
                {
                    if (total <= 0) return;
                    double percent = done * 100.0 / total;
                    if (percent - lastReport >= 2)
                    {
                        lastReport = percent;
                        progress?.Invoke(percent * 0.9);
                    }
                }, ct, log).ConfigureAwait(false);

                progress?.Invoke(92);
                log?.Invoke("解压到 " + target);

                // 服务器返回错误页（HTML/登录页）时的报错要说人话，别只丢一句 Zip 损坏
                byte[] head = new byte[4];
                using (var probe = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int read = probe.Read(head, 0, 4);
                    bool isZip = read == 4 && head[0] == 0x50 && head[1] == 0x4B;
                    if (!isZip)
                        return new JdkInstallResult
                        {
                            Ok = false,
                            Message = "下载回来的不是 zip（可能是重定向到了错误页 / 限流页）：" + temp
                        };
                }

                ct.ThrowIfCancellationRequested();
                ZipFile.ExtractToDirectory(temp, staging);
                ct.ThrowIfCancellationRequested();
                string root = PickJdkRoot(staging);
                if (FindJavaExe(root) == null) throw new IOException("Java 压缩包缺少 bin\\javaw.exe。");
                PublishRuntime(root, target);
                string javaw = FindJavaExe(target);
                progress?.Invoke(100);
                log?.Invoke("完成：" + (javaw ?? target));

                return new JdkInstallResult
                {
                    Ok = javaw != null,
                    JavaPath = javaw,
                    Directory = target,
                    Message = javaw != null ? "已安装到 " + target : "解压完成但找不到 bin\\javaw.exe"
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new JdkInstallResult { Ok = false, Message = "下载 / 解压失败：" + ex.Message };
            }
            finally
            {
                SafeDelete(staging);
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static async Task<JdkInstallResult> InstallMojangAsync(JdkPackage package, string target, Action<double> progress,
            Action<string> log, CancellationToken ct)
        {
            string staging = Path.Combine(RuntimeRoot, "download", Guid.NewGuid().ToString("N"));
            try
            {
                var root = Json.ParseText(Downloader.GetString(package.Url));
                var files = Json.GetObj(root, "files");
                if (files == null) return new JdkInstallResult { Ok = false, Message = "Mojang 运行时清单为空" };

                Directory.CreateDirectory(staging);

                var work = new List<KeyValuePair<string, string>>();
                foreach (var pair in files)
                {
                    var node = Json.Obj(pair.Value);
                    string url = Json.GetStr(node, "downloads.raw.url");
                    if (string.IsNullOrEmpty(url)) continue;
                    work.Add(new KeyValuePair<string, string>(pair.Key, url));
                }

                int done = 0;
                foreach (var item in work)
                {
                    ct.ThrowIfCancellationRequested();
                    string dest = Path.Combine(staging, item.Key.Replace('/', '\\'));
                    await Downloader.DownloadAsync(item.Value, dest, null, ct).ConfigureAwait(false);
                    done++;
                    progress?.Invoke(done * 100.0 / work.Count);
                }

                ct.ThrowIfCancellationRequested();
                if (FindJavaExe(staging) == null) throw new IOException("Java 运行时缺少 bin\\javaw.exe。");
                PublishRuntime(staging, target);
                string javaw = FindJavaExe(target);
                log?.Invoke(string.Format("Mojang 运行时 {0}：{1} 个文件 → {2}", package.Name, work.Count, target));
                return new JdkInstallResult
                {
                    Ok = javaw != null,
                    JavaPath = javaw,
                    Directory = target,
                    Message = javaw != null ? "已安装 Mojang 运行时 " + package.Name : "清单下载完成但找不到 javaw.exe"
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new JdkInstallResult { Ok = false, Message = "Mojang 运行时下载失败：" + ex.Message };
            }
            finally
            {
                SafeDelete(staging);
            }
        }

        private static void PublishRuntime(string staging, string target)
        {
            lock (InstallDirectoryLock)
            {
                if (FindJavaExe(target) != null) return;
                if (Directory.Exists(target)) Directory.Delete(target, true);
                Directory.Move(staging, target);
            }
        }

        private static string PickJdkRoot(string staging)
        {
            string[] dirs = Directory.GetDirectories(staging);
            if (dirs.Length == 1 && Directory.Exists(Path.Combine(dirs[0], "bin"))) return dirs[0];
            if (Directory.Exists(Path.Combine(staging, "bin"))) return staging;
            foreach (string dir in dirs)
                if (Directory.Exists(Path.Combine(dir, "bin"))) return dir;
            return staging;
        }

        private static void SafeDelete(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch
            {
            }
        }

        // ------------------------------------------------------------ 诊断

        /// <summary>命令行装一次，给自动验证用：结果写 &lt;启动器目录&gt;\logs\jdkinstall.log。</summary>
        public static int InstallCli(int major)
        {
            var log = new List<string>();
            var sb = new StringBuilder();
            try
            {
                JdkInstallResult result = InstallBestAsync(major, p => { }, m => log.Add(m), CancellationToken.None)
                    .GetAwaiter().GetResult();
                sb.AppendLine("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] Java " + major + " 安装");
                sb.AppendLine("结果：" + (result.Ok ? "成功" : "失败"));
                sb.AppendLine("java：" + (result.JavaPath ?? "-"));
                sb.AppendLine("目录：" + (result.Directory ?? "-"));
                sb.AppendLine("消息：" + result.Message);
                sb.AppendLine("--- 过程 ---");
                foreach (string line in log) sb.AppendLine(line);
                WriteLog("jdkinstall.log", sb.ToString());
                return result.Ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                sb.AppendLine("失败：" + ex.GetType().Name + "：" + ex.Message);
                WriteLog("jdkinstall.log", sb.ToString());
                return 1;
            }
        }

        private static void WriteLog(string name, string text)
        {
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, name), text, new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        /// <summary>
        /// 抓实际的请求 URL 与响应码：assets 接口、直链（会 302 到 GitHub）、Mojang 清单各探一次，
        /// 结果写到 &lt;启动器目录&gt;\logs\jdkcheck.log。只读响应头，不落地大文件。
        /// </summary>
        public static int Probe(int major)
        {
            var lines = new List<string>();
            lines.Add("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] Java " + major + " 下载链路探测");
            lines.Add(ProbeUrl("Adoptium assets 接口",
                string.Format("{0}/{1}/hotspot?os=windows&architecture=x64&image_type=jdk&page_size=5", AdoptiumApi, major)));

            try
            {
                List<JdkPackage> list = ListAdoptium(major);
                lines.Add("  ListAdoptium(" + major + ") → " + list.Count + " 个包");
                foreach (JdkPackage package in list)
                    lines.Add("    " + package.Name + " · Java " + package.Major + " · " + package.Url);
            }
            catch (Exception ex)
            {
                lines.Add("  ListAdoptium 抛异常：" + ex.GetType().Name + "：" + ex.Message);
            }

            lines.Add(ProbeUrl("Adoptium 直链（GA zip）", DirectUrl(major)));

            try
            {
                List<JdkPackage> mojang = ListMojang();
                lines.Add("Mojang 组件：" + string.Join("、",
                    mojang.Select(c => c.Component + "=Java" + c.Major + "(" + c.Name + ")")));
            }
            catch (Exception ex)
            {
                lines.Add("  ListMojang 失败：" + ex.GetType().Name + "：" + ex.Message);
            }

            lines.Add("候选源顺序：" + string.Join(" → ",
                Candidates(major).Select(c => c.Vendor + "/" + c.Component)));

            string text = string.Join(Environment.NewLine, lines) + Environment.NewLine;
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "jdkcheck.log"), text, new UTF8Encoding(false));
            }
            catch
            {
            }
            return 0;
        }

        private static string ProbeUrl(string label, string url)
        {
            var sb = new StringBuilder();
            sb.AppendLine(label + "：GET " + url);
            try
            {
                using (var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 10 })
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) })
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("XCraftLauncher/1.0 (Minecraft Launcher)");
                    client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, */*");
                    using (var response = client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead)
                               .GetAwaiter().GetResult())
                    {
                        sb.AppendLine("  状态：" + (int)response.StatusCode + " " + response.ReasonPhrase);
                        sb.AppendLine("  最终 URL：" + (response.RequestMessage == null || response.RequestMessage.RequestUri == null
                            ? "?"
                            : response.RequestMessage.RequestUri.ToString()));
                        sb.AppendLine("  Content-Length：" + (response.Content.Headers.ContentLength ?? -1)
                                      + "，Content-Type：" + response.Content.Headers.ContentType);
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  失败：" + ex.GetType().Name + "：" + ex.Message);
                if (ex.InnerException != null)
                    sb.AppendLine("  内层：" + ex.InnerException.GetType().Name + "：" + ex.InnerException.Message);
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>本机已经下好的 Java（&lt;启动器&gt;\runtime 下）。</summary>
        public static List<JavaEntry> ListLocal()
        {
            var list = new List<JavaEntry>();
            if (!Directory.Exists(RuntimeRoot)) return list;
            try
            {
                foreach (string directory in Directory.GetDirectories(RuntimeRoot, "jdk*"))
                {
                    string folder = Path.GetFileName(directory);
                    string[] parts = folder.Substring(3).Split(new[] { '-' }, 2);
                    if (!int.TryParse(parts[0], out int major)) continue;
                    string label = parts.Length == 1 ? "内置 " + folder
                        : parts[1] == "temurin" ? "Eclipse Temurin"
                        : parts[1] == "zulu" ? "Azul Zulu"
                        : parts[1] == "mojang" ? "Mojang" : null;
                    if (label == null) continue;
                    string exe = FindJavaExe(directory);
                    if (exe != null) list.Add(new JavaEntry { Path = exe, Version = label, Major = major });
                }
            }
            catch
            {
            }
            return list;
        }
    }
}
