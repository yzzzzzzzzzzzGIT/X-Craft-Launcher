using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace XCraft.Themes
{
    public static class SearchThumbnail
    {
        private static readonly HttpClient Client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(6),
            MaxResponseContentBufferSize = 512 * 1024
        };
        private static readonly SemaphoreSlim Workers = new SemaphoreSlim(5);
        // 此缓存只在 WPF 的 UI 线程访问，下载和解码在线程池继续。
        private static readonly Dictionary<string, Task<ImageSource>> Cache = new Dictionary<string, Task<ImageSource>>();
        private static readonly Queue<string> CacheOrder = new Queue<string>();

        public static readonly DependencyProperty UrlProperty = DependencyProperty.RegisterAttached(
            "Url", typeof(string), typeof(SearchThumbnail), new PropertyMetadata(null, OnUrlChanged));

        public static void SetUrl(Image image, string value) => image.SetValue(UrlProperty, value);
        public static string GetUrl(Image image) => (string)image.GetValue(UrlProperty);

        private static void OnUrlChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var image = (Image)sender;
            image.Loaded -= OnLoaded;
            image.Source = null;
            if (!(e.NewValue is string url) || string.IsNullOrWhiteSpace(url)) return;
            image.Loaded += OnLoaded;
            if (image.IsLoaded) Load(image, url);
        }

        private static void OnLoaded(object sender, RoutedEventArgs e)
        {
            var image = (Image)sender;
            Load(image, GetUrl(image));
        }

        private static async void Load(Image image, string url)
        {
            if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                return;

            if (!Cache.TryGetValue(url, out var pending))
            {
                pending = FetchAsync(uri);
                Cache.Add(url, pending);
                CacheOrder.Enqueue(url);
                if (CacheOrder.Count > 160) Cache.Remove(CacheOrder.Dequeue());
            }

            ImageSource source = await pending;
            if (image.IsLoaded && GetUrl(image) == url) image.Source = source;
        }

        private static async Task<ImageSource> FetchAsync(Uri uri)
        {
            await Workers.WaitAsync().ConfigureAwait(false);
            try
            {
                byte[] data = await Client.GetByteArrayAsync(uri).ConfigureAwait(false);
                using (var stream = new MemoryStream(data, false))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 80;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
            catch (Exception)
            {
                // 缩略图加载失败时保留列表图标。
                return null;
            }
            finally
            {
                Workers.Release();
            }
        }
    }
}
