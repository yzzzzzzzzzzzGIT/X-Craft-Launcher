using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    /// <summary>皮肤站（Yggdrasil / authlib-injector）登录。</summary>
    public static class SkinSiteAuth
    {
        public const string DefaultApiRoot = "https://littleskin.cn/api/yggdrasil";
        private const string InjectorLatest = "https://authlib-injector.yushi.moe/artifact/latest.json";
        private const string InjectorMirror = "https://bmclapi2.bangbang93.com/mirrors/authlib-injector/artifact/latest.json";

        /// <summary>把用户填的地址规范成 API 根：https://xxx/api/yggdrasil。</summary>
        public static string Normalize(string apiRoot)
        {
            string root = (apiRoot ?? "").Trim();
            if (root.Length == 0) return DefaultApiRoot;
            if (!root.StartsWith("http", StringComparison.OrdinalIgnoreCase)) root = "https://" + root;
            root = root.TrimEnd('/');
            if (root.EndsWith("/authserver", StringComparison.OrdinalIgnoreCase))
                root = root.Substring(0, root.Length - "/authserver".Length);
            if (root.EndsWith("/api", StringComparison.OrdinalIgnoreCase))
                root += "/yggdrasil";
            if (!root.EndsWith("/yggdrasil", StringComparison.OrdinalIgnoreCase))
                root += "/api/yggdrasil";
            return root;
        }

        public static async Task<Account> LoginAsync(string apiRoot, string user, string password,
            CancellationToken ct = default(CancellationToken))
        {
            string root = Normalize(apiRoot);
            string clientToken = Guid.NewGuid().ToString("N");
            string body = "{\"username\":" + Json.Ser.Serialize(user) +
                          ",\"password\":" + Json.Ser.Serialize(password) +
                          ",\"clientToken\":\"" + clientToken + "\"" +
                          ",\"agent\":{\"name\":\"Minecraft\",\"version\":1},\"requestUser\":false}";

            string text;
            try
            {
                text = await Downloader.PostJsonAsync(root + "/authserver/authenticate", body, null, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("皮肤站登录失败：" + ex.Message);
            }

            var node = Json.ParseText(text);
            string accessToken = Json.GetStr(node, "accessToken");
            string name = Json.GetStr(node, "selectedProfile.name");
            string id = Json.GetStr(node, "selectedProfile.id");
            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(name))
                throw new InvalidOperationException("皮肤站没有返回角色：" +
                    (Json.GetStr(node, "errorMessage") ?? text));

            string serverName = await TryGetServerNameAsync(root, ct).ConfigureAwait(false);
            return new Account
            {
                Type = AccountType.Authlib,
                Name = name,
                Uuid = id,
                AccessToken = accessToken,
                SkinApiRoot = root,
                SkinApiName = serverName
            };
        }

        public static async Task<string> TryGetServerNameAsync(string apiRoot, CancellationToken ct)
        {
            try
            {
                string text = await Downloader.GetStringAsync(apiRoot, null, ct).ConfigureAwait(false);
                var node = Json.ParseText(text);
                string name = Json.GetStr(node, "meta.serverName");
                return string.IsNullOrEmpty(name) ? new Uri(apiRoot).Host : name;
            }
            catch
            {
                try { return new Uri(apiRoot).Host; } catch { return "皮肤站"; }
            }
        }

        /// <summary>确保 authlib-injector.jar 存在，返回路径。</summary>
        public static async Task<string> EnsureInjectorAsync(string targetPath, Action<string> log,
            CancellationToken ct = default(CancellationToken))
        {
            if (System.IO.File.Exists(targetPath) && new System.IO.FileInfo(targetPath).Length > 10000)
                return targetPath;

            log("下载 authlib-injector…");
            string json = null;
            try
            {
                json = await Downloader.GetStringAsync(InjectorLatest, null, ct).ConfigureAwait(false);
            }
            catch
            {
                json = await Downloader.GetStringAsync(InjectorMirror, null, ct).ConfigureAwait(false);
            }

            var node = Json.ParseText(json);
            string url = Json.GetStr(node, "download_url");
            if (string.IsNullOrEmpty(url)) throw new InvalidOperationException("拿不到 authlib-injector 下载地址");

            try
            {
                await Downloader.DownloadAsync(url, targetPath, null, ct).ConfigureAwait(false);
            }
            catch
            {
                string mirror = url.Replace("authlib-injector.yushi.moe", "bmclapi2.bangbang93.com/mirrors/authlib-injector");
                await Downloader.DownloadAsync(mirror, targetPath, null, ct).ConfigureAwait(false);
            }
            return targetPath;
        }

        /// <summary>把服务器元数据预取成 base64，塞给 -Dauthlibinjector.yggdrasil.prefetched。</summary>
        public static async Task<string> PrefetchAsync(string apiRoot, CancellationToken ct = default(CancellationToken))
        {
            string text = await Downloader.GetStringAsync(apiRoot, null, ct).ConfigureAwait(false);
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        }
    }
}
