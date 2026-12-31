using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    /// <summary>Forge / NeoForge：拉官方 installer 并跑 --installClient。</summary>
    public static class ForgeInstaller
    {
        public const string ForgeMetadata = "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml";
        public const string ForgeBase = "https://maven.minecraftforge.net/net/minecraftforge/forge/";
        public const string ForgeBaseMirror = Mirror.BmclapiBase + "/maven/net/minecraftforge/forge/";
        public const string NeoForgeMetadata = "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml";
        public const string NeoForgeBase = "https://maven.neoforged.net/releases/net/neoforged/neoforge/";
        // 官方 maven 在某些网络下连不上，走 BMCLAPI 镜像
        public const string NeoForgeMetadataMirror = "https://bmclapi2.bangbang93.com/maven/net/neoforged/neoforge/maven-metadata.xml";
        public const string NeoForgeBaseMirror = "https://bmclapi2.bangbang93.com/maven/net/neoforged/neoforge/";

        /// <summary>拉 maven-metadata 里的全部版本，最新在前，不做过滤；主地址失败自动用镜像。</summary>
        public static List<string> FetchAllVersions(string metadataUrl, string fallbackUrl = null)
        {
            string xml;
            try
            {
                xml = FetchMetadata(metadataUrl);
            }
            catch (Exception) when (!string.IsNullOrEmpty(fallbackUrl))
            {
                xml = FetchMetadata(fallbackUrl);
            }

            var result = new List<string>();
            foreach (Match m in Regex.Matches(xml, "<version>([^<]+)</version>"))
            {
                string version = m.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(version)) result.Add(version);
            }
            result.Reverse();
            return result;
        }

        public static List<string> FetchForgeVersions(string game)
        {
            List<string> Official() => FetchAllVersions(ForgeMetadata)
                .Where(version => version.StartsWith(game + "-", StringComparison.OrdinalIgnoreCase)).ToList();

            List<string> Mirrored()
            {
                string url = Mirror.BmclapiBase + "/forge/minecraft/" + Uri.EscapeDataString(game.Replace("-", "_"));
                var entries = Json.Arr(Json.Ser.DeserializeObject(FetchMetadata(url))) ?? Array.Empty<object>();
                return entries.Select(Json.Obj)
                    .Where(entry => (Json.GetArr(entry, "files") ?? Array.Empty<object>()).Any(file =>
                        Json.GetStr(file, "category") == "installer" && Json.GetStr(file, "format") == "jar"))
                    .OrderByDescending(entry => Json.Long(Json.Get(entry, "build")))
                    .Select(entry =>
                    {
                        string version = Json.GetStr(entry, "version");
                        string branch = Json.GetStr(entry, "branch");
                        return string.IsNullOrEmpty(version) ? null
                            : game + "-" + version + (string.IsNullOrEmpty(branch) ? "" : "-" + branch);
                    })
                    .Where(version => version != null)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            try
            {
                var primary = Mirror.IsOfficial ? Official() : Mirrored();
                if (primary.Count > 0) return primary;
            }
            catch (Exception) { }

            return Mirror.IsOfficial ? Mirrored() : Official();
        }

        private static string FetchMetadata(string url)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7)))
                return Downloader.GetStringAsync(url, null, timeout.Token).GetAwaiter().GetResult();
        }

        public static List<string> FetchVersions(string metadataUrl, string gamePrefix, int take = 80)
        {
            var result = new List<string>();
            string xml = FetchMetadata(metadataUrl);
            foreach (Match m in Regex.Matches(xml, "<version>([^<]+)</version>"))
            {
                string version = m.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(gamePrefix) &&
                    !version.StartsWith(gamePrefix + "-", StringComparison.OrdinalIgnoreCase))
                    continue;
                result.Add(version);
            }
            result.Reverse();
            if (result.Count > take) result = result.GetRange(0, take);
            return result;
        }

        public static string InstallerUrl(string baseUrl, string version, string artifact)
        {
            return $"{baseUrl}{version}/{artifact}-{version}-installer.jar";
        }

        internal static Task RunLoaderInstallerAsync(LoaderKind kind, string loaderVersion, string javaPath,
            string mcDir, Action<string> log, Action<double, string> progress, CancellationToken ct)
        {
            bool forge = kind == LoaderKind.Forge;
            string artifact = forge ? "forge" : "neoforge";
            string official = InstallerUrl(forge ? ForgeBase : NeoForgeBase, loaderVersion, artifact);
            string mirror = InstallerUrl(forge ? ForgeBaseMirror : NeoForgeBaseMirror, loaderVersion, artifact);
            bool useOfficial = Mirror.IsOfficial;
            return RunInstallerAsync(javaPath, mcDir, useOfficial ? official : mirror, log, progress, ct,
                useOfficial ? mirror : official);
        }

        public static async Task RunInstallerAsync(string javaPath, string mcDir, string installerUrl,
            Action<string> log, Action<double, string> progress, CancellationToken ct, string fallbackUrl = null)
        {
            string temp = Path.Combine(Path.GetTempPath(), "xc-installer-" + Guid.NewGuid().ToString("N") + ".jar");
            try
            {
                log("下载安装器：" + Path.GetFileName(installerUrl));
                try
                {
                    await Downloader.DownloadGameFileAsync(installerUrl, temp, 0, null, null, ct).ConfigureAwait(false);
                }
                catch (Exception) when (!ct.IsCancellationRequested && !string.IsNullOrEmpty(fallbackUrl))
                {
                    log("安装器下载源不可用，正在切换来源。");
                    await Downloader.DownloadGameFileAsync(fallbackUrl, temp, 0, null, null, ct).ConfigureAwait(false);
                }
                ct.ThrowIfCancellationRequested();
                // 官方 Forge 安装器需要已有的启动器资料文件，新游戏目录可以从空资料开始。
                string profiles = Path.Combine(mcDir, "launcher_profiles.json");
                if (!File.Exists(profiles))
                {
                    using (var file = new FileStream(profiles, FileMode.CreateNew))
                    using (var writer = new StreamWriter(file)) writer.Write("{\"profiles\":{}}");
                }
                progress(30, "安装器已就绪");

                var psi = new ProcessStartInfo
                {
                    FileName = javaPath,
                    Arguments = $"-jar \"{temp}\" --installClient \"{mcDir}\"",
                    WorkingDirectory = mcDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    StandardErrorEncoding = System.Text.Encoding.UTF8
                };

                using (var process = new Process { StartInfo = psi })
                {
                    process.OutputDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data.Trim()); };
                    process.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data.Trim()); };
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();

                    int tick = 0;
                    while (!process.WaitForExit(500))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            if (!process.HasExited)
                            {
                                try { process.Kill(); }
                                catch (InvalidOperationException) when (process.HasExited) { }
                            }
                            process.WaitForExit();
                            ct.ThrowIfCancellationRequested();
                        }
                        tick += 500;
                        progress(Math.Min(90, 30 + tick / 600.0), "安装器运行中…");
                    }

                    ct.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0)
                        throw new InvalidOperationException("安装器退出码 " + process.ExitCode + "，看上面的输出。");
                }
            }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            progress(100, "完成");
        }
    }
}
