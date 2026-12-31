using System;

namespace XCraft.Core
{
    /// <summary>
    /// 原版下载镜像。自动模式由测速更新 <see cref="ActiveBase"/>，手动模式使用选定来源。
    /// </summary>
    public static class Mirror
    {
        public const string OfficialBaseValue = "https://launchermeta.mojang.com";
        public const string BmclapiBase = "https://bmclapi2.bangbang93.com";

        /// <summary>
        /// mod 生态镜像：CurseForge 的 API 与文件 CDN 都改走这里，
        /// 和 PCL 的 DlSourceModGet 同一套规则；下载源选「官方」时整个关掉。
        /// </summary>
        public const string ModMirrorBase = "https://mod.mcimirror.top";
        public const string CfApiOfficial = "https://api.curseforge.com/v1";
        public const string CfApiMirror = ModMirrorBase + "/curseforge/v1";

        /// <summary>mod 镜像开关，由配置写入；关掉就全走官方地址。</summary>
        public static volatile bool UseModMirror = true;

        /// <summary>CurseForge API 根地址（镜像 / 官方随开关切换）。</summary>
        public static string CfApi
        {
            get { return UseModMirror ? CfApiMirror : CfApiOfficial; }
        }

        /// <summary>
        /// 把 mod 文件 CDN 换成镜像地址（与 PCL 的 DlSourceModGet 一致）：
        /// edge / mediafilez / media.forgecdn.net 与 cdn.modrinth.com 换掉域名并保留路径。
        /// 其余域名（Mojang、GitHub、Adoptium、bmclapi）原样返回。
        /// API 域名不在这里处理——各模块自己带「镜像优先、官方兜底」。
        /// </summary>
        public static string ModUrl(string url)
        {
            if (!UseModMirror || string.IsNullOrEmpty(url)) return url;
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return url;
            string host = uri.Host.ToLowerInvariant();

            if (string.Equals(host, "forgecdn.net", StringComparison.Ordinal) ||
                host.EndsWith(".forgecdn.net", StringComparison.Ordinal) ||
                string.Equals(host, "cdn.modrinth.com", StringComparison.Ordinal))
                return ModMirrorBase + uri.PathAndQuery;

            return url;
        }

        /// <summary>当前实际使用的源（测速后由 SourceBench 设置）。</summary>
        public static volatile string ActiveBase = BmclapiBase;

        public static string Base
        {
            get
            {
                string value = ActiveBase;
                return string.IsNullOrEmpty(value) ? BmclapiBase : value.TrimEnd('/');
            }
        }

        public static bool IsOfficial
        {
            get { return string.Equals(Base, OfficialBaseValue, StringComparison.OrdinalIgnoreCase); }
        }

        public static string Manifest
        {
            get { return Base + "/mc/game/version_manifest_v2.json"; }
        }

        public static string VersionJson(string id)
        {
            return Base + "/version/" + Uri.EscapeDataString(id) + "/json";
        }

        public static string AssetIndex(string officialUrl)
        {
            if (IsOfficial || !Uri.TryCreate(officialUrl, UriKind.Absolute, out var uri)) return officialUrl;
            return Base + uri.PathAndQuery;
        }

        public static string ClientJar(string id)
        {
            return Base + "/version/" + Uri.EscapeDataString(id) + "/client";
        }

        public static string Library(string officialUrl)
        {
            try
            {
                if (IsOfficial) return officialUrl;
                return Base + "/libraries" + new Uri(officialUrl).AbsolutePath;
            }
            catch
            {
                return officialUrl;
            }
        }

        public static string Asset(string hash)
        {
            if (string.IsNullOrEmpty(hash) || hash.Length < 2) return Base + "/assets/" + hash;
            return Base + "/assets/" + hash.Substring(0, 2) + "/" + hash;
        }

        /// <summary>官方源地址（测速 / 兜底用）。</summary>
        public static string OfficialManifest
        {
            get { return OfficialBaseValue + "/mc/game/version_manifest_v2.json"; }
        }
    }
}
