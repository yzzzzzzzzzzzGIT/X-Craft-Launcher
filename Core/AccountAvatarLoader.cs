using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace XCraft.Core
{
    public sealed class LocalSkinEntry
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }

    internal sealed class SkinPreview
    {
        public BitmapSource Head { get; set; }
        public BitmapSource Texture { get; set; }
        public bool Slim { get; set; }
        public byte[] Png { get; set; }
    }

    internal static class AccountAvatarLoader
    {
        private const int MaxSkinBytes = 2 * 1024 * 1024;
        private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };
        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        private static SkinPreview _steve;
        private static SkinPreview _alex;

        private static string SkinDirectory => Path.Combine(Config.DataDirectory, "skins");

        public static string LocalPath(string id)
        {
            if (!Guid.TryParseExact(id, "N", out var guid)) return null;
            string name = guid.ToString("N") + ".png";
            string path = Path.Combine(SkinDirectory, name);
            string legacy = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "skins", name);
            Config.MoveLegacyFile(legacy, path);
            return !File.Exists(path) && File.Exists(legacy) ? legacy : path;
        }

        public static byte[] ReadLocal(string path)
        {
            using (var file = File.OpenRead(path))
            {
                if (file.Length > MaxSkinBytes) throw new InvalidDataException("皮肤文件不能超过 2 MB。");
                using (var data = new MemoryStream())
                {
                    file.CopyTo(data);
                    return data.ToArray();
                }
            }
        }

        public static LocalSkinEntry Import(string path, bool slim)
        {
            var data = ReadLocal(path);
            Decode(data, slim);
            var entry = new LocalSkinEntry { Id = Guid.NewGuid().ToString("N"), Name = Path.GetFileNameWithoutExtension(path) };
            Directory.CreateDirectory(SkinDirectory);
            File.WriteAllBytes(LocalPath(entry.Id), data);
            return entry;
        }

        public static SkinPreview Default(bool slim)
        {
            var cached = slim ? _alex : _steve;
            if (cached != null) return cached;
            string name = slim ? "alex" : "steve";
            using (var source = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Skins/" + name + ".png")).Stream)
            using (var bytes = new MemoryStream())
            {
                source.CopyTo(bytes);
                var result = Decode(bytes.ToArray(), slim);
                if (slim) _alex = result;
                else _steve = result;
                return result;
            }
        }

        public static SkinPreview Local(string id, bool slim)
        {
            string path = LocalPath(id);
            return path == null ? null : Decode(ReadLocal(path), slim);
        }

        public static SkinPreview CachedProfile(Account account)
        {
            string png = account.ProfileSkinPng;
            if (string.IsNullOrEmpty(png) || png.Length > ((MaxSkinBytes + 2) / 3) * 4) return null;
            try { return Decode(Convert.FromBase64String(png), account.ProfileSkinSlim); }
            catch (Exception ex) when (ex is FormatException || ex is IOException || ex is NotSupportedException)
            {
                return null;
            }
        }

        public static async Task<SkinPreview> LoadProfileAsync(Account account, CancellationToken token = default(CancellationToken))
        {
            if (account.Type == AccountType.Offline || !Guid.TryParse(account.Uuid, out var id)) return null;
            try
            {
                string endpoint = account.Type == AccountType.Authlib
                    ? account.SkinApiRoot.TrimEnd('/') + "/sessionserver"
                    : "https://sessionserver.mojang.com";
                string url = endpoint + "/session/minecraft/profile/" + id.ToString("N");
                using (var response = await Client.GetAsync(url, token).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) return null;
                    var profile = Json.ParseText(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    foreach (object property in Json.GetArr(profile, "properties") ?? new object[0])
                    {
                        var node = Json.Obj(property);
                        if (Json.GetStr(node, "name") != "textures") continue;
                        var textures = Json.ParseText(Encoding.UTF8.GetString(
                            Convert.FromBase64String(Json.GetStr(node, "value"))));
                        return await CacheTextureAsync(account, Json.GetStr(textures, "textures.SKIN.url"),
                            Json.GetStr(textures, "textures.SKIN.metadata.model") == "slim", token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // 已保存的皮肤或默认皮肤仍可使用。
            }
            return null;
        }

        internal static async Task<SkinPreview> CacheTextureAsync(Account account, string url, bool slim, CancellationToken token)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return null;
            if (account.Type == AccountType.Microsoft)
            {
                if (uri.Host != "textures.minecraft.net") return null;
                if (uri.Scheme == Uri.UriSchemeHttp)
                    uri = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
            }

            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(8));
                    using (var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxSkinBytes) return null;
                        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var data = new MemoryStream())
                        {
                            var buffer = new byte[8192];
                            int read;
                            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) != 0)
                            {
                                if (data.Length + read > MaxSkinBytes) return null;
                                data.Write(buffer, 0, read);
                            }
                            byte[] png = data.ToArray();
                            var preview = Decode(png, slim);
                            account.ProfileSkinPng = Convert.ToBase64String(png);
                            account.ProfileSkinSlim = slim;
                            return preview;
                        }
                    }
                }
            }
            catch (Exception) when (!token.IsCancellationRequested) { return null; }
        }

        internal static SkinPreview Decode(byte[] bytes, bool slim)
        {
            if (bytes.Length < 24 || !bytes.Take(8).SequenceEqual(PngSignature))
                throw new InvalidDataException("请选择 PNG 格式的 Minecraft 皮肤。");
            int width = ReadDimension(bytes, 16);
            int height = ReadDimension(bytes, 20);
            if (width < 64 || width > 512 || width % 64 != 0 || (height != width && height != width / 2))
                throw new InvalidDataException("皮肤尺寸应为 64×64、64×32 或它们的等比高清尺寸（最大 512 像素）。");

            using (var stream = new MemoryStream(bytes))
            {
                BitmapFrame skin;
                try { skin = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); }
                catch (System.Runtime.InteropServices.COMException ex)
                {
                    throw new InvalidDataException("PNG 图像无法解码。", ex);
                }
                int scale = width / 64;
                var source = new FormatConvertedBitmap(skin, PixelFormats.Pbgra32, null, 0);
                source.Freeze();
                return new SkinPreview { Head = RenderHead(source, scale), Texture = source, Slim = slim, Png = bytes };
            }
        }

        private static BitmapSource RenderHead(BitmapSource skin, int scale)
        {
            const int canvas = 64;
            const int face = 56;
            const int inset = (canvas - face) / 2;
            int size = 8 * scale;
            int stride = size * 4;
            var baseFace = new byte[size * stride];
            var overlay = new byte[size * stride];
            skin.CopyPixels(new Int32Rect(8 * scale, 8 * scale, size, size), baseFace, stride, 0);
            skin.CopyPixels(new Int32Rect(40 * scale, 8 * scale, size, size), overlay, stride, 0);
            var result = new byte[canvas * canvas * 4];
            for (int y = 0; y < canvas; y++)
            {
                for (int x = 0; x < canvas; x++)
                {
                    int destination = (y * canvas + x) * 4;
                    int upper = (y * size / canvas) * stride + (x * size / canvas) * 4;
                    Buffer.BlockCopy(overlay, upper, result, destination, 4);
                    if (x < inset || y < inset || x >= inset + face || y >= inset + face) continue;
                    int lower = ((y - inset) * size / face) * stride + ((x - inset) * size / face) * 4;
                    int alpha = 255 - overlay[upper + 3];
                    for (int component = 0; component < 4; component++)
                        result[destination + component] += (byte)((baseFace[lower + component] * alpha + 127) / 255);
                }
            }
            var head = BitmapSource.Create(canvas, canvas, 96, 96, PixelFormats.Pbgra32, null, result, canvas * 4);
            head.Freeze();
            return head;
        }

        private static int ReadDimension(byte[] bytes, int offset)
            => bytes[offset] << 24 | bytes[offset + 1] << 16 | bytes[offset + 2] << 8 | bytes[offset + 3];
    }
}
