using System;

namespace XCraft.Core
{
    /// <summary>
    /// BMCLAPI 镜像：原版下载默认走它，官方源只作兜底。
    /// <see cref="ActiveBase"/> 会被 <see cref="SourceBench"/> 按测速结果改写，
    /// 「自动选择最快源」关掉时保持默认的 BMCLAPI。
    /// </summary>
    public static class Mirror
    {
        public const string OfficialBaseValue = "https://launchermeta.mojang.com";
        public const string BmclapiBase = "https://bmclapi2.bangbang93.com";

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
            get { return Base.IndexOf("launchermeta", StringComparison.OrdinalIgnoreCase) >= 0; }
        }

        public static string Manifest
        {
            get { return Base + "/mc/game/version_manifest_v2.json"; }
        }

        public static string VersionJson(string id)
        {
            return Base + "/version/" + Uri.EscapeDataString(id) + "/json";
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
