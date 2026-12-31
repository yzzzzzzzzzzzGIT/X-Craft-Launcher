using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace XCraft.Core
{
    internal sealed class BedrockEdition
    {
        public string Family { get; set; }
        public string Application { get; set; }
        public string Version { get; set; }
        public string Channel => Family.StartsWith("Microsoft.MinecraftWindowsBeta_", StringComparison.OrdinalIgnoreCase)
            ? "Preview" : "正式版";
        public string Label => Channel + " · " + Version;
    }

    internal sealed class BedrockInstallerPackage
    {
        public string Path { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Architecture { get; set; }
        public bool Bundle { get; set; }
        public string Publisher { get; set; }
        public string Label => (Name == "Microsoft.MinecraftWindowsBeta" ? "Preview" : "正式版") +
            " · " + Version + " · " + Architecture;
    }

    internal sealed class BedrockVersionNote
    {
        public string Title { get; set; }
        public string Url { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
    }

    internal static class BedrockLibrary
    {
        internal const string StoreUri = "ms-windows-store://search/?query=Minecraft%20for%20Windows";
        internal const string PreviewGuide = "https://help.minecraft.net/hc/en-us/articles/360040841471-How-Do-I-Join-and-Leave-the-Minecraft-Beta";
        internal const string Marketplace = "https://www.minecraft.net/zh-hans/marketplace";
        internal const string Community = "https://www.curseforge.com/minecraft-bedrock";
        internal static string DownloadDirectory => Path.Combine(Config.DataDirectory, "Bedrock", "Resources");
        internal static string InstallerDirectory => Path.Combine(Config.DataDirectory, "Bedrock", "Installers");
        private const string NotesRoot = "https://feedback.minecraft.net/api/v2/help_center/en-us/sections/";
        private static readonly HttpClient Packages = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        private static readonly SemaphoreSlim Deployment = new SemaphoreSlim(1, 1);
        internal static readonly HashSet<string> PackageExtensions =
            new HashSet<string>(new[] { ".appx", ".appxbundle", ".msix", ".msixbundle" }, StringComparer.OrdinalIgnoreCase);
        internal static readonly HashSet<string> ResourceExtensions =
            new HashSet<string>(new[] { ".mcpack", ".mcaddon", ".mcworld", ".mctemplate" }, StringComparer.OrdinalIgnoreCase);

        internal static async Task<List<BedrockEdition>> DiscoverAsync()
        {
            const string script = @"
$ErrorActionPreference = 'SilentlyContinue'
$items = @(Get-AppxPackage | Where-Object { $_.Name -in 'Microsoft.MinecraftUWP','Microsoft.MinecraftWindowsBeta' } | ForEach-Object {
    $manifest = Get-AppxPackageManifest -Package $_.PackageFullName
    $application = @($manifest.Package.Applications.Application) | Select-Object -First 1
    if ($application.Id) {
        [pscustomobject]@{ Family=[string]$_.PackageFamilyName; Application=[string]$application.Id; Version=[string]$_.Version }
    }
})
ConvertTo-Json -InputObject $items -Compress";
            var start = PowerShell(script);
            return await Task.Run(async () =>
            {
                using (var process = Process.Start(start))
                {
                    if (process == null) throw new InvalidOperationException("无法检测 Windows 应用包。");
                    var output = process.StandardOutput.ReadToEndAsync();
                    if (!process.WaitForExit(12000))
                    {
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        throw new TimeoutException("检测基岩版安装超时。");
                    }
                    string text = await output.ConfigureAwait(false);
                    if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(text))
                        throw new InvalidOperationException("Windows 未返回可用的应用包列表。");
                    return ParsePackages(text);
                }
            }).ConfigureAwait(false);
        }

        internal static List<BedrockEdition> ParsePackages(string text)
        {
            var editions = Json.Ser.Deserialize<List<BedrockEdition>>(text) ?? new List<BedrockEdition>();
            return editions.Where(edition => edition?.Family != null &&
                (edition.Family.StartsWith("Microsoft.MinecraftUWP_", StringComparison.OrdinalIgnoreCase) ||
                    edition.Family.StartsWith("Microsoft.MinecraftWindowsBeta_", StringComparison.OrdinalIgnoreCase)) &&
                IsApplicationPart(edition.Family) && IsApplicationPart(edition.Application) &&
                Version.TryParse(edition.Version, out _)).ToList();
        }

        private static bool IsApplicationPart(string value) =>
            !string.IsNullOrEmpty(value) && value.All(c => c < 128 && (char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-'));

        internal static void Launch(BedrockEdition edition)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + edition.Family + "!" + edition.Application)
            { UseShellExecute = true })?.Dispose();
        }

        internal static BedrockInstallerPackage ReadInstaller(string path)
        {
            if (!PackageExtensions.Contains(Path.GetExtension(path))) throw new InvalidDataException("请选择 Windows 应用安装包。");
            using (var zip = ZipFile.OpenRead(path))
            {
                var manifest = zip.Entries.FirstOrDefault(entry =>
                    string.Equals(entry.FullName, "AppxManifest.xml", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entry.FullName, "AppxMetadata/AppxBundleManifest.xml", StringComparison.OrdinalIgnoreCase));
                if (manifest == null || manifest.Length > 1024 * 1024) throw new InvalidDataException("没有可读取的应用包清单。");
                using (var reader = XmlReader.Create(manifest.Open(), new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true, MaxCharactersInDocument = 1024 * 1024 }))
                {
                    var root = XDocument.Load(reader).Root;
                    var identity = root?.Elements().FirstOrDefault(element => element.Name.LocalName == "Identity");
                    string name = (string)identity?.Attribute("Name"), version = (string)identity?.Attribute("Version");
                    if ((name != "Microsoft.MinecraftUWP" && name != "Microsoft.MinecraftWindowsBeta") ||
                        !Version.TryParse(version, out _))
                        throw new InvalidDataException("此应用包不是可识别的 Minecraft 正式版或 Preview。");
                    return new BedrockInstallerPackage
                    {
                        Path = path, Name = name, Version = version,
                        Architecture = (string)identity.Attribute("ProcessorArchitecture") ?? "应用包集合",
                        Bundle = manifest.FullName.EndsWith("AppxBundleManifest.xml", StringComparison.OrdinalIgnoreCase),
                        Publisher = (string)identity.Attribute("Publisher") ?? ""
                    };
                }
            }
        }

        internal static async Task<ResourcePage<BedrockVersionNote>> ReadHistoryAsync(bool preview, int page, CancellationToken token)
        {
            if (page < 1 || page > 100) throw new ArgumentOutOfRangeException(nameof(page));
            string section = preview ? "360001185332" : "360001186971";
            string url = NotesRoot + section + "/articles.json?per_page=30&page=" + page;
            string text = await Downloader.GetStringAsync(url, null, token).ConfigureAwait(false);
            return ParseHistory(text, preview, page);
        }

        internal static ResourcePage<BedrockVersionNote> ParseHistory(string text, bool preview, int page)
        {
            var document = Json.ParseText(text);
            var result = new ResourcePage<BedrockVersionNote>();
            foreach (var item in Json.GetArr(document, "articles") ?? Array.Empty<object>())
            {
                string title = Json.GetStr(item, "title");
                if (string.IsNullOrWhiteSpace(title)) continue;
                bool valid = preview
                    ? title.IndexOf("Preview", StringComparison.OrdinalIgnoreCase) >= 0 || title.IndexOf("Beta", StringComparison.OrdinalIgnoreCase) >= 0
                    : title.IndexOf("Bedrock", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!valid || !Uri.TryCreate(Json.GetStr(item, "html_url"), UriKind.Absolute, out var link) ||
                    link.Scheme != Uri.UriSchemeHttps || link.Host != "feedback.minecraft.net" ||
                    !link.AbsolutePath.StartsWith("/hc/en-us/articles/", StringComparison.Ordinal)) continue;
                DateTimeOffset.TryParse(Json.GetStr(item, "created_at"), out var created);
                result.Items.Add(new BedrockVersionNote { Title = title, Url = link.AbsoluteUri, CreatedAt = created });
            }
            if (!string.IsNullOrEmpty(Json.GetStr(document, "next_page")) && page < 100) result.NextOffset = page + 1;
            return result;
        }

        internal static bool IsStoreDownload(Uri uri) => uri != null && uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
            uri.UserInfo.Length == 0 && uri.IsDefaultPort &&
            uri.Host.EndsWith(".delivery.mp.microsoft.com", StringComparison.OrdinalIgnoreCase);

        internal static bool IsHistoricalDelivery(Uri uri) => uri != null && uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttp &&
            uri.UserInfo.Length == 0 && uri.IsDefaultPort && (uri.Host == "tlu.dl.delivery.mp.microsoft.com" ||
                uri.Host == "dl.delivery.mp.microsoft.com");

        internal static async Task<BedrockInstallerPackage> DownloadInstallerAsync(Uri uri, IProgress<long> progress,
            CancellationToken token, BedrockHistoricalPackage expected = null)
        {
            if (!IsStoreDownload(uri) && (expected == null || !IsHistoricalDelivery(uri) ||
                expected.Sha256?.Length != 64 || !expected.Sha256.All(Uri.IsHexDigit)))
                throw new ArgumentException("请输入 Microsoft Store 内容分发域的 HTTPS 安装包地址。");
            string extension = Path.GetExtension(uri.AbsolutePath);
            if (string.IsNullOrEmpty(extension)) extension = expected == null ? ".msix" : ".appx";
            if (!PackageExtensions.Contains(extension)) throw new ArgumentException("此链接的文件类型不是 Windows 应用安装包。");
            Directory.CreateDirectory(InstallerDirectory);
            string temporary = Path.Combine(InstallerDirectory, "pending-" + Guid.NewGuid().ToString("N") + extension);
            const long maxBytes = 3L * 1024 * 1024 * 1024;
            try
            {
                using (var response = await Packages.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength > maxBytes)
                        throw new InvalidDataException("安装包超过 3 GiB。");
                    if (expected != null && response.Content.Headers.ContentLength is long size && size != expected.Size)
                        throw new InvalidDataException("下载大小与目录中的历史安装包不一致。");
                    using (var download = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                    {
                        var buffer = new byte[65536];
                        long downloaded = 0, nextReport = 0;
                        int read;
                        while ((read = await download.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
                        {
                            downloaded += read;
                            if (downloaded > maxBytes) throw new InvalidDataException("安装包超过 3 GiB。");
                            await output.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                            if (downloaded >= nextReport)
                            {
                                progress?.Report(downloaded);
                                nextReport = downloaded + 1024 * 1024;
                            }
                        }
                    }
                }
                token.ThrowIfCancellationRequested();
                if (expected != null) CheckHistoricalBytes(temporary, expected);
                var package = ReadInstaller(temporary);
                if (expected != null && (package.Name != "Microsoft.MinecraftUWP" ||
                    !Equals(Version.Parse(package.Version), expected.PackageVersion) ||
                    !string.Equals(package.Architecture, expected.Architecture, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("安装包身份、版本或架构与所选历史版本不符。");
                if (package.Bundle && !extension.EndsWith("bundle", StringComparison.OrdinalIgnoreCase)) extension += "bundle";
                string extensionName = string.Equals(package.Name, "Microsoft.MinecraftWindowsBeta", StringComparison.Ordinal)
                    ? "MinecraftPreview-" : "MinecraftBedrock-";
                string target = Path.Combine(InstallerDirectory, extensionName + package.Version + "-" + Guid.NewGuid().ToString("N") + extension);
                File.Move(temporary, target);
                package.Path = target;
                return package;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static void CheckHistoricalBytes(string path, BedrockHistoricalPackage expected)
        {
            if (new FileInfo(path).Length != expected.Size)
                throw new InvalidDataException("安装包大小与所选历史版本不符。");
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
            {
                string digest = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                if (!string.Equals(expected.Sha256, digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包校验未通过。");
            }
        }

        internal static void RequireInstallable(BedrockInstallerPackage package)
        {
            if (!package.Publisher.Split(',').Any(part =>
                string.Equals(part.Trim(), "CN=Microsoft Corporation", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("应用包清单的发布者不是 Microsoft Corporation。");
            using (var archive = ZipFile.OpenRead(package.Path))
            {
                if (!archive.Entries.Any(entry => string.Equals(entry.FullName, "AppxSignature.p7x", StringComparison.OrdinalIgnoreCase) &&
                    entry.Length > 0)) throw new InvalidDataException("此安装包不包含 AppX 签名。");
            }
        }

        internal static async Task InstallAsync(string path, bool downgrade, IReadOnlyList<string> dependencies = null)
        {
            var package = ReadInstaller(path);
            RequireInstallable(package);
            var frameworks = (dependencies ?? Array.Empty<string>()).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (frameworks.Length > 12 || frameworks.Any(file => !File.Exists(file) ||
                !PackageExtensions.Contains(Path.GetExtension(file))))
                throw new ArgumentException("依赖必须是本机已有的 AppX、MSIX 或应用包集合，最多 12 个。");
            const string script = @"
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
try {
    $options = @{ Path = $env:XCRAFT_BEDROCK_INSTALLER }
    if ($env:XCRAFT_BEDROCK_DOWNGRADE -eq '1') { $options.ForceUpdateFromAnyVersion = $true }
    if ($env:XCRAFT_BEDROCK_DEPENDENCIES) {
        $frameworks = @(ConvertFrom-Json $env:XCRAFT_BEDROCK_DEPENDENCIES)
        if ($frameworks.Count) { $options.DependencyPath = [string[]]$frameworks }
    }
    Add-AppxPackage @options
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}";
            var start = PowerShell(script);
            start.RedirectStandardError = true;
            start.StandardErrorEncoding = Encoding.UTF8;
            start.EnvironmentVariables["XCRAFT_BEDROCK_INSTALLER"] = package.Path;
            start.EnvironmentVariables["XCRAFT_BEDROCK_DOWNGRADE"] = downgrade ? "1" : "0";
            start.EnvironmentVariables["XCRAFT_BEDROCK_DEPENDENCIES"] = Json.Ser.Serialize(frameworks);
            if (!await Deployment.WaitAsync(0).ConfigureAwait(false))
                throw new InvalidOperationException("已有基岩版安装操作正在进行。");
            try
            {
                await Task.Run(async () =>
                {
                    using (var process = Process.Start(start))
                    {
                        if (process == null) throw new InvalidOperationException("未能启动 Windows 应用包部署。");
                        var output = process.StandardOutput.ReadToEndAsync();
                        var error = process.StandardError.ReadToEndAsync();
                        process.WaitForExit();
                        await output.ConfigureAwait(false);
                        string detail = (await error.ConfigureAwait(false)).Trim();
                        if (process.ExitCode != 0)
                            throw new IOException(detail.Length == 0 ? "Windows 未完成签名应用包部署。" : detail);
                    }
                }).ConfigureAwait(false);
            }
            finally { Deployment.Release(); }
        }

        private static ProcessStartInfo PowerShell(string script)
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string directory = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32";
            string executable = Path.Combine(windows, directory, @"WindowsPowerShell\v1.0\powershell.exe");
            return new ProcessStartInfo(executable, "-NoProfile -NonInteractive -EncodedCommand " +
                Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
            };
        }
    }
}
