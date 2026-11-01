using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
                xml = Downloader.GetString(metadataUrl);
            }
            catch (Exception) when (!string.IsNullOrEmpty(fallbackUrl))
            {
                xml = Downloader.GetString(fallbackUrl);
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

        public static List<string> FetchVersions(string metadataUrl, string gamePrefix, int take = 80)
        {
            var result = new List<string>();
            string xml = Downloader.GetString(metadataUrl);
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

        public static async Task RunInstallerAsync(string javaPath, string mcDir, string installerUrl,
            Action<string> log, Action<double, string> progress, CancellationToken ct)
        {
            string temp = Path.Combine(Path.GetTempPath(), "xc-installer-" + Guid.NewGuid().ToString("N") + ".jar");
            log("下载安装器：" + Path.GetFileName(installerUrl));
            await Downloader.DownloadAsync(installerUrl, temp, null, ct).ConfigureAwait(false);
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
                    ct.ThrowIfCancellationRequested();
                    tick += 500;
                    progress(Math.Min(90, 30 + tick / 600.0), "安装器运行中…");
                }

                if (process.ExitCode != 0)
                    throw new InvalidOperationException("安装器退出码 " + process.ExitCode + "，看上面的输出。");
            }

            try
            {
                File.Delete(temp);
            }
            catch
            {
            }

            progress(100, "完成");
        }
    }
}
