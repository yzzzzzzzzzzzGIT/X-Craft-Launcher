using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    public enum LoaderKind
    {
        None = 0,
        Fabric = 1,
        Forge = 2,
        NeoForge = 3
    }

    /// <summary>按游戏版本筛选出「真的能用」的加载器版本，并负责装完原版后接着装。</summary>
    public static class LoaderResolver
    {
        public static string DisplayName(LoaderKind kind)
        {
            switch (kind)
            {
                case LoaderKind.Fabric: return "Fabric";
                case LoaderKind.Forge: return "Forge";
                case LoaderKind.NeoForge: return "NeoForge";
                default: return "原版";
            }
        }

        /// <summary>NeoForge 版本号规则：1.20.2 → 20.2.x，1.21.1 → 21.1.x。</summary>
        public static string NeoForgePrefix(string mcVersion)
        {
            string[] parts = (mcVersion ?? "").Split('.');
            if (parts.Length < 2 || parts[0] != "1") return null;
            int minor;
            if (!int.TryParse(parts[1], out minor)) return null;

            int patch = parts.Length > 2 ? ParseInt(parts[2]) : 0;
            if (minor < 20 || (minor == 20 && patch < 2)) return null; // 1.20.2 起才有 NeoForge
            return minor + "." + patch + ".";
        }

        private static int ParseInt(string text)
        {
            int value;
            return int.TryParse(text, out value) ? value : 0;
        }

        public class LoaderVersionOption
        {
            public string Version { get; set; }
            public bool IsRecommended { get; set; }
            public override string ToString() => Version;
        }

        /// <summary>返回带「推荐」标记的加载器版本列表：Fabric 取稳定版，Forge/NeoForge 取最新正式版。</summary>
        public static List<LoaderVersionOption> FetchOptions(LoaderKind kind, string mcVersion)
        {
            var result = new List<LoaderVersionOption>();
            try
            {
                if (kind == LoaderKind.Fabric)
                {
                    var loaders = FabricInstaller.FetchLoaders(mcVersion);
                    bool marked = false;
                    foreach (var loader in loaders)
                    {
                        bool recommended = !marked && loader.Stable;
                        if (recommended) marked = true;
                        result.Add(new LoaderVersionOption { Version = loader.Version, IsRecommended = recommended });
                    }
                    if (!marked && result.Count > 0) result[0].IsRecommended = true;
                    return result;
                }

                List<string> versions;
                if (kind == LoaderKind.Forge)
                {
                    versions = ForgeInstaller.FetchAllVersions(ForgeInstaller.ForgeMetadata)
                        .Where(v => v.StartsWith(mcVersion + "-", StringComparison.OrdinalIgnoreCase)).ToList();
                }
                else
                {
                    string prefix = NeoForgePrefix(mcVersion);
                    versions = prefix == null
                        ? new List<string>()
                        : ForgeInstaller.FetchAllVersions(ForgeInstaller.NeoForgeMetadata, ForgeInstaller.NeoForgeMetadataMirror)
                            .Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
                }

                bool recommendedMarked = false;
                foreach (string version in versions)
                {
                    bool prerelease = version.IndexOf("-beta", StringComparison.OrdinalIgnoreCase) >= 0
                                   || version.IndexOf("-alpha", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool recommended = !recommendedMarked && !prerelease;
                    if (recommended) recommendedMarked = true;
                    result.Add(new LoaderVersionOption { Version = version, IsRecommended = recommended });
                }
                if (!recommendedMarked && result.Count > 0) result[0].IsRecommended = true;
            }
            catch
            {
                // 网络失败就返回空，UI 会提示没有可用版本
            }
            return result;
        }

        public static List<string> Fetch(LoaderKind kind, string mcVersion)
        {
            var list = new List<string>();
            try
            {
                switch (kind)
                {
                    case LoaderKind.Fabric:
                        list.AddRange(FabricInstaller.FetchLoaders(mcVersion).Select(l => l.Version));
                        break;

                    case LoaderKind.Forge:
                        list.AddRange(ForgeInstaller.FetchAllVersions(ForgeInstaller.ForgeMetadata)
                            .Where(v => v.StartsWith(mcVersion + "-", StringComparison.OrdinalIgnoreCase)));
                        break;

                    case LoaderKind.NeoForge:
                        string prefix = NeoForgePrefix(mcVersion);
                        if (prefix != null)
                            list.AddRange(ForgeInstaller.FetchAllVersions(
                                    ForgeInstaller.NeoForgeMetadata, ForgeInstaller.NeoForgeMetadataMirror)
                                .Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
                        break;
                }
            }
            catch
            {
                // 网络/接口不支持就当没有可用版本
            }
            return list;
        }

        public static async Task<string> InstallAsync(LoaderKind kind, string mcVersion, string loaderVersion,
            string mcDir, string javaPath, Action<string> log, Action<double, string> progress, CancellationToken ct)
        {
            if (kind == LoaderKind.None) return null;

            if (kind == LoaderKind.Fabric)
                return await FabricInstaller.InstallAsync(mcDir, mcVersion, loaderVersion,
                    log, progress, ct).ConfigureAwait(false);

            if (string.IsNullOrEmpty(javaPath) || !File.Exists(javaPath))
                throw new InvalidOperationException("装 Forge/NeoForge 需要 Java，先去设置页指定。");

            string url = kind == LoaderKind.Forge
                ? ForgeInstaller.InstallerUrl(ForgeInstaller.ForgeBase, loaderVersion, "forge")
                : ForgeInstaller.InstallerUrl(ForgeInstaller.NeoForgeBase, loaderVersion, "neoforge");

            try
            {
                await ForgeInstaller.RunInstallerAsync(javaPath, mcDir, url, log, progress, ct).ConfigureAwait(false);
            }
            catch (Exception) when (kind == LoaderKind.NeoForge)
            {
                log("官方 maven 连不上，改用 BMCLAPI 镜像。");
                string mirror = ForgeInstaller.InstallerUrl(ForgeInstaller.NeoForgeBaseMirror, loaderVersion, "neoforge");
                await ForgeInstaller.RunInstallerAsync(javaPath, mcDir, mirror, log, progress, ct).ConfigureAwait(false);
            }
            return loaderVersion;
        }
    }
}
