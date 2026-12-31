using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    /// <summary>
    /// 微软正版登录：device code 流程 → Xbox Live → XSTS → Minecraft Services。
    /// 默认 client_id 是 XCL 自己注册的 Azure 应用（非 PCL 的），已在 Mojang 走 AppID 白名单审批；
    /// 换别的应用要重新过白名单，否则 login_with_xbox 会返回 401 Invalid app registration。
    /// </summary>
    public static class MicrosoftAuth
    {
        public const string DefaultClientId = "b26fdc83-5f17-42f4-aab6-83c5018ceb7e";
        private const string Scope = "XboxLive.signin offline_access";
        private const string DeviceCodeUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode";
        private const string TokenUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";

        public class DeviceCodeInfo
        {
            public string DeviceCode { get; set; }
            public string UserCode { get; set; }
            public string VerificationUri { get; set; }
            public string VerificationUriComplete { get; set; }
            public string Message { get; set; }
            public int Interval { get; set; }
        }

        public static async Task<DeviceCodeInfo> StartAsync(string clientId, CancellationToken ct = default(CancellationToken))
        {
            string id = string.IsNullOrWhiteSpace(clientId) ? DefaultClientId : clientId.Trim();
            string text = await Downloader.PostFormAsync(DeviceCodeUrl,
                $"client_id={Uri.EscapeDataString(id)}&tenant=/consumers&scope={Uri.EscapeDataString(Scope)}", ct)
                .ConfigureAwait(false);

            var node = Json.ParseText(text);
            var info = new DeviceCodeInfo
            {
                DeviceCode = Json.GetStr(node, "device_code"),
                UserCode = Json.GetStr(node, "user_code"),
                VerificationUri = Json.GetStr(node, "verification_uri"),
                VerificationUriComplete = Json.GetStr(node, "verification_uri_complete"),
                Message = Json.GetStr(node, "message"),
                Interval = Math.Max(2, Json.Int(Json.Get(node, "interval"), 5))
            };
            if (string.IsNullOrEmpty(info.DeviceCode))
                throw new InvalidOperationException("微软没有返回设备码：" + text);
            return info;
        }

        /// <summary>轮询等待用户在网页上完成授权，然后换到 Minecraft 访问令牌。</summary>
        public static async Task<Account> WaitForLoginAsync(DeviceCodeInfo info, string clientId, Action<string> log,
            CancellationToken ct = default(CancellationToken))
        {
            string id = string.IsNullOrWhiteSpace(clientId) ? DefaultClientId : clientId.Trim();
            int interval = Math.Max(2, info.Interval);
            string accessToken = null;
            string refreshToken = null;

            for (int attempt = 0; attempt < 180; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(interval * 1000, ct).ConfigureAwait(false);

                var result = await Downloader.PostFormRawAsync(TokenUrl,
                    $"grant_type=urn:ietf:params:oauth:grant-type:device_code&client_id={Uri.EscapeDataString(id)}" +
                    $"&device_code={Uri.EscapeDataString(info.DeviceCode)}&scope={Uri.EscapeDataString(Scope)}", ct)
                    .ConfigureAwait(false);

                if (result.Item1 == 200)
                {
                    var node = Json.ParseText(result.Item2);
                    accessToken = Json.GetStr(node, "access_token");
                    refreshToken = Json.GetStr(node, "refresh_token");
                    break;
                }

                string body = result.Item2 ?? "";
                if (body.Contains("authorization_pending")) continue;
                if (body.Contains("slow_down"))
                {
                    interval += 5;
                    continue;
                }
                if (body.Contains("expired_token"))
                    throw new InvalidOperationException("设备码已过期，重新点一次登录。");
                if (body.Contains("authorization_declined"))
                    throw new InvalidOperationException("你在网页上拒绝了授权。");
                if (body.Contains("invalid_client"))
                    throw new InvalidOperationException(
                        "这个 client_id 不被微软接受（设置里的「微软 client_id」可能填错了）：" + body);
                throw new InvalidOperationException("微软令牌接口返回 " + result.Item1 + "：" + body);
            }

            if (string.IsNullOrEmpty(accessToken))
                throw new InvalidOperationException("等待超时，没等到授权。");

            return await TradeForMinecraftAsync(accessToken, refreshToken, log, ct, cacheSkin: true).ConfigureAwait(false);
        }

        private const string ProfileEndpoint = "https://api.minecraftservices.com/minecraft/profile";
        private static readonly HttpClient ProfileClient = new HttpClient(
            new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25) };

        private static HttpRequestMessage CreateProfileRequest(HttpMethod method, string path, string token)
        {
            var request = new HttpRequestMessage(method, ProfileEndpoint + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return request;
        }

        internal static HttpRequestMessage CreateSkinRequest(string token, byte[] png, bool slim)
        {
            var request = png == null
                ? CreateProfileRequest(HttpMethod.Delete, "/skins/active", token)
                : CreateProfileRequest(HttpMethod.Post, "/skins", token);
            if (png != null)
            {
                var body = new MultipartFormDataContent();
                body.Add(new StringContent(slim ? "slim" : "classic"), "variant");
                var skin = new ByteArrayContent(png);
                skin.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                body.Add(skin, "file", "skin.png");
                request.Content = body;
            }
            return request;
        }

        internal static async Task<HttpStatusCode> ChangeSkinAsync(Account account, byte[] png, bool slim)
        {
            if (account.Type != AccountType.Microsoft || string.IsNullOrWhiteSpace(account.AccessToken))
                throw new InvalidOperationException("请先登录 Minecraft Java 正版账户。");
            using (var request = CreateSkinRequest(account.AccessToken, png, slim))
            using (var response = await ProfileClient.SendAsync(request).ConfigureAwait(false))
                return response.StatusCode;
        }

        internal static HttpRequestMessage CreateCapeRequest(string token, Guid? capeId)
        {
            var request = CreateProfileRequest(capeId.HasValue ? HttpMethod.Put : HttpMethod.Delete, "/capes/active", token);
            if (capeId.HasValue)
                request.Content = new StringContent(Json.Ser.Serialize(new { capeId }), System.Text.Encoding.UTF8, "application/json");
            return request;
        }

        internal static async Task<HttpStatusCode> ChangeCapeAsync(Account account, Guid? capeId)
        {
            using (var request = CreateCapeRequest(account.AccessToken, capeId))
            using (var response = await ProfileClient.SendAsync(request).ConfigureAwait(false))
                return response.StatusCode;
        }

        internal static async Task<Tuple<HttpStatusCode, System.Collections.Generic.Dictionary<string, object>>> ReadProfileAsync(Account account)
        {
            using (var request = CreateProfileRequest(HttpMethod.Get, "", account.AccessToken))
            using (var response = await ProfileClient.SendAsync(request).ConfigureAwait(false))
            {
                var profile = response.IsSuccessStatusCode
                    ? Json.ParseText(await response.Content.ReadAsStringAsync().ConfigureAwait(false))
                    : null;
                return Tuple.Create(response.StatusCode, profile);
            }
        }

        /// <summary>用 refresh_token 续期。</summary>
        public static async Task<Account> RefreshAsync(Account account, string clientId, Action<string> log,
            CancellationToken ct = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(account.RefreshToken))
                throw new InvalidOperationException("没有 refresh_token，重新登录一次。");

            string id = string.IsNullOrWhiteSpace(clientId) ? DefaultClientId : clientId.Trim();
            string text = await Downloader.PostFormAsync(TokenUrl,
                $"client_id={Uri.EscapeDataString(id)}&grant_type=refresh_token" +
                $"&refresh_token={Uri.EscapeDataString(account.RefreshToken)}&scope={Uri.EscapeDataString(Scope)}", ct)
                .ConfigureAwait(false);
            var node = Json.ParseText(text);
            string access = Json.GetStr(node, "access_token");
            string refresh = Json.GetStr(node, "refresh_token") ?? account.RefreshToken;
            if (string.IsNullOrEmpty(access)) throw new InvalidOperationException("续期失败：" + text);

            var result = await TradeForMinecraftAsync(access, refresh, log, ct).ConfigureAwait(false);
            result.Id = account.Id;
            return result;
        }

        private static async Task<Account> TradeForMinecraftAsync(string msAccessToken, string refreshToken,
            Action<string> log, CancellationToken ct, bool cacheSkin = false)
        {
            log("微软授权成功，换 Xbox Live 令牌…");
            string xblJson = "{\"Properties\":{\"AuthMethod\":\"RPS\",\"SiteName\":\"user.auth.xboxlive.com\"," +
                             "\"RpsTicket\":\"d=" + msAccessToken + "\"},\"RelyingParty\":\"http://auth.xboxlive.com\",\"TokenType\":\"JWT\"}";

            string xblText;
            try
            {
                xblText = await Downloader.PostJsonAsync("https://user.auth.xboxlive.com/user/authenticate",
                    xblJson, null, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Xbox Live 认证失败（账号可能没有 Xbox 档案）：" + ex.Message);
            }

            var xbl = Json.ParseText(xblText);
            string xblToken = Json.GetStr(xbl, "Token");
            string uhs = Json.GetStr(xbl, "DisplayClaims.xui.0.uhs");
            if (string.IsNullOrEmpty(xblToken))
                throw new InvalidOperationException("Xbox Live 没有返回令牌：" + xblText);

            log("换 XSTS 令牌…");
            string xstsJson = "{\"Properties\":{\"SandboxId\":\"RETAIL\",\"UserTokens\":[\"" + xblToken + "\"]}," +
                              "\"RelyingParty\":\"rp://api.minecraftservices.com/\",\"TokenType\":\"JWT\"}";

            string xstsText;
            try
            {
                xstsText = await Downloader.PostJsonAsync("https://xsts.auth.xboxlive.com/xsts/authorize",
                    xstsJson, null, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "XSTS 授权失败（常见原因：账号未满 18、没加入 Xbox 家庭、或该账号没有 Minecraft）：" + ex.Message);
            }

            var xsts = Json.ParseText(xstsText);
            string xstsToken = Json.GetStr(xsts, "Token");
            string xstsUhs = Json.GetStr(xsts, "DisplayClaims.xui.0.uhs") ?? uhs;
            if (string.IsNullOrEmpty(xstsToken))
                throw new InvalidOperationException("XSTS 没有返回令牌：" + xstsText);

            log("登录 Minecraft 服务…");
            string loginJson = "{\"identityToken\":\"XBL3.0 x=" + xstsUhs + ";" + xstsToken + "\"}";

            string loginText;
            try
            {
                loginText = await Downloader.PostJsonAsync(
                    "https://api.minecraftservices.com/authentication/login_with_xbox", loginJson, null, ct)
                    .ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                // 401 的两个真实来源：① client_id 没进 Minecraft Services 的白名单
                // （Mojang 人工审批，与账号是否拥有 Java 版无关）；② 账号确实没有 Java 版。
                // 以前这里只提「没有 Java 版所有权」，把人带偏过。
                string detail = ex.Message ?? "";
                bool appNotRegistered = detail.IndexOf("Invalid app registration", StringComparison.OrdinalIgnoreCase) >= 0;
                throw new InvalidOperationException(
                    appNotRegistered
                        ? "Minecraft 登录被拒绝：当前使用的 client_id 未通过 Minecraft Services 白名单审批"
                          + "（这是 Mojang 对第三方启动器应用的人工审核，跟你的账号有没有 Java 版无关）。"
                          + "详情见 https://aka.ms/AppRegistration 。原始响应：" + detail
                        : "Minecraft 登录被拒绝（这一步出 401 可能是该账号没有 Java 版所有权，或 client_id 未过白名单）：" + detail);
            }

            var login = Json.ParseText(loginText);
            string mcToken = Json.GetStr(login, "access_token");
            int expiresIn = Json.Int(Json.Get(login, "expires_in"), 86400);
            if (string.IsNullOrEmpty(mcToken))
                throw new InvalidOperationException("Minecraft 登录失败：" + loginText);

            log("读取 Minecraft 档案…");
            string profileText;
            try
            {
                profileText = await Downloader.GetStringAsync(
                    "https://api.minecraftservices.com/minecraft/profile", mcToken, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    "读取档案失败（401 多半是这个账号没买 Java 版，或 token 属于别的应用）：" + ex.Message);
            }

            var profile = Json.ParseText(profileText);
            string name = Json.GetStr(profile, "name");
            string profileId = Json.GetStr(profile, "id");
            if (string.IsNullOrEmpty(name))
                throw new InvalidOperationException("这个账号没有 Minecraft Java 版档案（没买游戏？）");

            log("正版登录成功：" + name);
            long expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + expiresIn - 120;
            var account = new Account
            {
                Type = AccountType.Microsoft,
                Name = name,
                Uuid = profileId,
                AccessToken = mcToken,
                RefreshToken = refreshToken,
                ExpiresAt = expiresAt
            };
            if (cacheSkin)
            {
                log("正在缓存账户皮肤…");
                foreach (var skin in Json.GetArr(profile, "skins") ?? new object[0])
                {
                    var texture = Json.Obj(skin);
                    if (Json.GetStr(texture, "state") != "ACTIVE") continue;
                    await AccountAvatarLoader.CacheTextureAsync(account, Json.GetStr(texture, "url"),
                        Json.GetStr(texture, "variant") == "SLIM", ct).ConfigureAwait(false);
                    break;
                }
                if (string.IsNullOrEmpty(account.ProfileSkinPng))
                    await AccountAvatarLoader.LoadProfileAsync(account, ct).ConfigureAwait(false);
            }
            return account;
        }
    }
}
