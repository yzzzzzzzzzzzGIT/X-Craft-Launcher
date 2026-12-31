using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using XCraft.Themes;

namespace XCraft
{
    public partial class MainWindow
    {
        private const string ImageFilter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|所有文件|*.*";
        private const string VideoFilter = "视频|*.mp4;*.m4v;*.wmv;*.avi;*.mov;*.webm;*.mkv|所有文件|*.*";
        private ResourceDictionary _glassPalette;
        private FrostedBackdropEffect _diffusion;
        private readonly BlurEffect _frost = new BlurEffect { Radius = 12, RenderingBias = RenderingBias.Performance };
        private MediaElement _backdropVideo;
        private MediaPlayer _homeBannerVideo;
        private MediaPlayer _aboutBannerVideo;
        private ImageBrush _backdropImage;
        private bool _syncingBrightness;
        private readonly DispatcherTimer _brightnessSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };

        private static string NormalizeAppearanceTheme(string theme)
        {
            switch (theme)
            {
                case "Coast":
                case "TwilightGlass":
                case "CoastGlass":
                    return theme;
                default:
                    return "Twilight";
            }
        }

        private static bool IsLightTheme(string theme) => theme == "Coast" || theme == "CoastGlass";
        private static bool IsLiquidTheme(string theme) => theme == "TwilightGlass" || theme == "CoastGlass";

        private RadioButton GetThemeOption(bool light, bool liquid)
        {
            if (liquid) return light ? CoastGlassOption : TwilightGlassOption;
            return light ? CoastOption : TwilightOption;
        }

        private void ThemeMode_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_configApplied || ThemeModeBox.SelectedIndex < 0) return;
            _config.ThemeMode = ThemeModeBox.SelectedIndex;
            UpdateAutomaticTheme();
            _config.Save();
        }

        private void UpdateAutomaticTheme()
        {
            bool light;
            switch (_config.ThemeMode)
            {
                case 1:
                    try
                    {
                        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                        {
                            if (!(key?.GetValue("AppsUseLightTheme") is int preference)) return;
                            light = preference != 0;
                        }
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException)
                    {
                        return;
                    }
                    break;
                case 2:
                    int hour = DateTime.Now.Hour;
                    light = hour >= 8 && hour < 19;
                    break;
                default: return;
            }
            ApplyTheme((string)GetThemeOption(light, IsLiquidTheme(_config.Theme)).Tag);
        }

        private void UpdateInterfaceBrightness()
        {
            bool light = IsLightTheme(_config.Theme);
            int value = light ? _config.LightAppearanceBrightness : _config.DarkAppearanceBrightness;
            double minimum = light ? 1 : InterfaceBrightnessSlider.Minimum;
            double maximum = light ? InterfaceBrightnessSlider.Maximum : InterfaceBrightnessSlider.Maximum - 1;
            _syncingBrightness = true;
            InterfaceBrightnessSlider.Value = Math.Max(minimum, Math.Min(maximum, value));
            _syncingBrightness = false;
            PaintInterfaceBrightness();
        }

        private void InterfaceBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_configApplied || _syncingBrightness) return;
            int value = (int)e.NewValue;
            bool light = IsLightTheme(_config.Theme);
            bool nextLight = value == InterfaceBrightnessSlider.Maximum || (light && value > 0);
            if (nextLight) _config.LightAppearanceBrightness = value;
            else _config.DarkAppearanceBrightness = value;
            if (nextLight != light)
            {
                GetThemeOption(nextLight, IsLiquidTheme(_config.Theme)).IsChecked = true;
                return;
            }
            PaintInterfaceBrightness();
            _brightnessSaveTimer.Stop();
            _brightnessSaveTimer.Start();
        }

        private void SaveInterfaceBrightness(object sender, EventArgs e)
        {
            _brightnessSaveTimer.Stop();
            _config.Save();
        }

        private void PaintInterfaceBrightness()
        {
            int value = (int)InterfaceBrightnessSlider.Value;
            InterfaceBrightnessValue.Text = value + "%";
            bool light = IsLightTheme(_config.Theme);
            double level = value / InterfaceBrightnessSlider.Maximum;
            InterfaceBrightnessLayer.Background = light ? Brushes.Black : Brushes.White;
            InterfaceBrightnessLayer.Opacity = light ? (1 - level) * 0.30 : level * 0.22;
        }

        private void ReduceGlass_Changed(object sender, RoutedEventArgs e)
        {
            if (!_configApplied) return;
            _config.ReduceGlassTransparency = ReduceGlassBox.IsChecked == true;
            LoadPalette(_config.Theme);
            _config.Save();
        }

        private void ApplyBackdropMaterial()
        {
            bool liquid = IsLiquidTheme(_config.Theme);
            bool light = IsLightTheme(_config.Theme);
            if (liquid)
            {
                if (_diffusion == null) _diffusion = new FrostedBackdropEffect();
                _diffusion.Resize(BackdropDiffusion.ActualWidth, BackdropDiffusion.ActualHeight);
            }
            BackdropDiffusion.Effect = liquid ? _diffusion : null;
            BackdropFrost.Effect = liquid ? _frost : null;
            BackdropArtwork.Visibility = liquid || _backdropImage != null ? Visibility.Visible : Visibility.Collapsed;
            if (liquid || _backdropImage != null || _backdropVideo != null)
                BackdropThemeLayer.Background = new SolidColorBrush(light
                    ? Color.FromArgb(0x94, 234, 249, 248)
                    : Color.FromArgb(0x9F, 15, 12, 30));
            else
                BackdropThemeLayer.Background = null;
        }

        private void BackdropDiffusion_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (BackdropDiffusion.Effect != null) _diffusion.Resize(e.NewSize.Width, e.NewSize.Height);
        }

        private void ApplyGlassControls(bool light, bool liquid)
        {
            SidebarFrame.Resources = liquid ? LiquidGlass.NavigationPalette(light) : new ResourceDictionary();
            WindowFrame.SetResourceReference(Border.BorderBrushProperty, liquid ? "CardLineBrush" : "LineBrush");
            ThemeButton.Width = ThemeButton.Height = liquid ? 38 : double.NaN;
            FolderButton.Width = liquid ? FolderButton.Height : 44;
            foreach (Button button in new[] { ThemeButton, StartButton, FolderButton, ManageButton, CheckButton, ImportButton })
            {
                if (liquid) button.SetResourceReference(Control.TemplateProperty, "GlassButtonTemplate");
                else button.ClearValue(Control.TemplateProperty);
            }
        }

        private void UpdateBackdropFrame()
        {
            double radius = WindowState == WindowState.Maximized ? 0 : IsLiquidTheme(_config.Theme) ? 12 : 6;
            WindowFrame.CornerRadius = new CornerRadius(radius);
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            chrome.CornerRadius = WindowFrame.CornerRadius;
            UpdateBackdropClip();
        }

        private void UpdateBackdropClip()
        {
            double radius = WindowFrame.CornerRadius.TopLeft;
            ShellLayout.Clip = radius == 0 ? null : new RectangleGeometry(
                new Rect(0, 0, ShellLayout.ActualWidth, ShellLayout.ActualHeight), radius, radius);
        }

        private void RestoreBackdrop()
        {
            if (!string.IsNullOrWhiteSpace(_config.BackgroundVideoPath))
            {
                if (!TryApplyBackdrop(_config.BackgroundVideoPath, true))
                    ReportBackdropFailure("找不到背景视频，已显示默认背景。");
            }
            else if (!string.IsNullOrWhiteSpace(_config.BackgroundImagePath))
            {
                if (!TryApplyBackdrop(_config.BackgroundImagePath, false))
                    ReportBackdropFailure("无法读取背景图片，已显示默认背景。");
            }
            else UpdateBackdropFileName();
        }

        private void ChooseBackdropImage_Click(object sender, RoutedEventArgs e) => ChooseBackdrop(false);

        private void ChooseBackdropVideo_Click(object sender, RoutedEventArgs e) => ChooseBackdrop(true);

        private void ChooseBackdrop(bool video)
        {
            var picker = new OpenFileDialog
            {
                Title = video ? "选择背景视频" : "选择背景图片",
                Filter = video ? VideoFilter : ImageFilter,
                CheckFileExists = true
            };
            if (picker.ShowDialog(this) != true) return;
            if (!TryApplyBackdrop(picker.FileName, video))
            {
                Hint(video ? "无法读取背景视频。" : "无法读取背景图片。", true);
                return;
            }
            if (!video) SaveBackdropPath(picker.FileName, false);
        }

        private bool TryApplyBackdrop(string path, bool video)
        {
            if (video)
            {
                if (!TryGetVideoSource(path, out var source)) return false;
                StartBackdropVideo(source, path);
                return true;
            }

            var image = LoadAppearanceImage(path);
            if (image == null) return false;
            CloseBackdropVideo();
            _backdropImage = image;
            BackdropArtwork.Background = image;
            ApplyBackdropMaterial();
            return true;
        }

        private static ImageBrush LoadAppearanceImage(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                using (var stream = File.OpenRead(path))
                {
                    var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                    int width = frame.PixelWidth;
                    int height = frame.PixelHeight;
                    stream.Position = 0;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    if (width >= height) image.DecodePixelWidth = Math.Min(2560, width);
                    else image.DecodePixelHeight = Math.Min(2560, height);
                    image.EndInit();
                    var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                    brush.Freeze();
                    return brush;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is NotSupportedException || ex is ArgumentException || ex is InvalidOperationException || ex is FormatException ||
                ex is System.Runtime.InteropServices.COMException)
            {
                return null;
            }
        }

        private void RestorePageBanners()
        {
            RestorePageBanner(false);
            RestorePageBanner(true);
        }

        private void RestorePageBanner(bool about, string failedVideoPath = null)
        {
            string videoPath = about ? _config.AboutBannerVideoPath : _config.HomeBannerVideoPath;
            if (!string.IsNullOrEmpty(videoPath) &&
                !string.Equals(videoPath, failedVideoPath, StringComparison.OrdinalIgnoreCase) &&
                TryStartPageBannerVideo(about, videoPath, false)) return;

            string imagePath = about ? _config.AboutBannerImagePath : _config.HomeBannerImagePath;
            var image = LoadAppearanceImage(imagePath);
            ApplyPageBanner(about, image == null && !string.IsNullOrEmpty(videoPath) ? videoPath : imagePath, image);
        }

        private void ChoosePageBanner_Click(object sender, RoutedEventArgs e) =>
            ChoosePageBanner(Equals(((Button)sender).Tag, "about"), false);

        private void ChoosePageBannerVideo_Click(object sender, RoutedEventArgs e) =>
            ChoosePageBanner(Equals(((Button)sender).Tag, "about"), true);

        private void ChoosePageBanner(bool about, bool video)
        {
            var picker = new OpenFileDialog
            {
                Title = (about ? "选择关于页横幅" : "选择主页横幅") + (video ? "视频" : "图片"),
                Filter = video ? VideoFilter : ImageFilter,
                CheckFileExists = true
            };
            if (picker.ShowDialog(this) != true) return;
            if (video)
            {
                if (!TryStartPageBannerVideo(about, picker.FileName, true))
                    Hint("无法读取所选横幅视频。", true);
                return;
            }

            var image = LoadAppearanceImage(picker.FileName);
            if (image == null)
            {
                Hint("无法读取所选横幅图片。", true);
                return;
            }

            SavePageBanner(about, picker.FileName, image);
        }

        private void ResetPageBanner_Click(object sender, RoutedEventArgs e) =>
            SavePageBanner(Equals(((Button)sender).Tag, "about"), "", null);

        private void SavePageBanner(bool about, string path, ImageBrush image)
        {
            ClosePageBannerVideo(about ? AboutBannerImage : BannerImage);
            SetPageBannerPaths(about, path, "");
            ApplyPageBanner(about, path, image);
            SavePageBannerPreferences(!about && image != null);
        }

        private void SavePageBannerPreferences(bool enableHomeBanner)
        {
            if (enableHomeBanner && BannerArtworkBox.IsChecked != true)
                BannerArtworkBox.IsChecked = true;
            else
                _config.Save();
        }

        private void SetPageBannerPaths(bool about, string imagePath, string videoPath)
        {
            if (about)
            {
                _config.AboutBannerImagePath = imagePath;
                _config.AboutBannerVideoPath = videoPath;
            }
            else
            {
                _config.HomeBannerImagePath = imagePath;
                _config.HomeBannerVideoPath = videoPath;
            }
        }

        private void ApplyPageBanner(bool about, string path, ImageBrush image)
        {
            var banner = about ? AboutBannerImage : BannerImage;
            if (image != null) banner.Background = image;
            else banner.SetResourceReference(Border.BackgroundProperty, about ? "PanoramaBrush" : "LaunchBackdrop");

            string status = string.IsNullOrWhiteSpace(path) ? "默认图片" : "默认图片（所选文件不可用）";
            SetPageBannerStatus(about, path, image != null ? Path.GetFileName(path) : status);
        }

        private void SetPageBannerStatus(bool about, string path, string status)
        {
            var fileName = about ? AboutBannerFileName : HomeBannerFileName;
            var reset = about ? ResetAboutBannerButton : ResetHomeBannerButton;
            reset.IsEnabled = !string.IsNullOrWhiteSpace(path);
            fileName.ToolTip = reset.IsEnabled ? path : null;
            fileName.Text = status;
        }

        private bool TryStartPageBannerVideo(bool about, string path, bool selectedByUser)
        {
            if (!TryGetVideoSource(path, out var source)) return false;
            var banner = about ? AboutBannerImage : BannerImage;
            ClosePageBannerVideo(banner);
            var player = new MediaPlayer { IsMuted = true, Volume = 0 };
            if (about) _aboutBannerVideo = player;
            else _homeBannerVideo = player;

            player.MediaOpened += (s, e) =>
            {
                if (GetPageBannerVideo(banner) != player) return;
                if (player.NaturalVideoWidth == 0 || player.NaturalVideoHeight == 0)
                {
                    FailPageBannerVideo(about, banner, path);
                    return;
                }
                banner.Background = new DrawingBrush(new VideoDrawing
                {
                    Player = player,
                    Rect = new Rect(0, 0, player.NaturalVideoWidth, player.NaturalVideoHeight)
                }) { Stretch = Stretch.UniformToFill };
                SetPageBannerStatus(about, path, Path.GetFileName(path));
                if (selectedByUser)
                {
                    SetPageBannerPaths(about, "", path);
                    SavePageBannerPreferences(!about);
                }
                SyncPageBannerPlayback(banner);
            };
            player.MediaEnded += (s, e) =>
            {
                if (GetPageBannerVideo(banner) != player) return;
                player.Position = TimeSpan.Zero;
                SyncPageBannerPlayback(banner);
            };
            player.MediaFailed += (s, e) =>
            {
                if (GetPageBannerVideo(banner) == player) FailPageBannerVideo(about, banner, path);
            };

            SetPageBannerStatus(about, path, "正在打开 " + Path.GetFileName(path));
            player.Open(source);
            player.Play();
            return true;
        }

        private void FailPageBannerVideo(bool about, Border banner, string path)
        {
            ClosePageBannerVideo(banner);
            RestorePageBanner(about, path);
            Hint("无法播放所选横幅视频。", true);
        }

        private static bool TryGetVideoSource(string path, out Uri source)
        {
            source = null;
            return Path.IsPathRooted(path) && File.Exists(path) &&
                Uri.TryCreate(path, UriKind.Absolute, out source) && source.IsFile;
        }

        private MediaElement CreateAppearanceVideo(Uri source, Action<MediaElement> opened, Action<MediaElement> failed)
        {
            var video = new MediaElement
            {
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Close,
                Stretch = Stretch.UniformToFill,
                IsHitTestVisible = false,
                IsMuted = true,
                Volume = 0,
                Source = source
            };
            video.MediaOpened += (s, e) =>
            {
                if (video.NaturalVideoWidth == 0 || video.NaturalVideoHeight == 0)
                {
                    failed(video);
                    return;
                }
                opened(video);
                if (video.IsLoaded) SyncMediaPlayback(video);
            };
            video.MediaEnded += (s, e) =>
            {
                if (!video.IsLoaded) return;
                video.Position = TimeSpan.Zero;
                SyncMediaPlayback(video);
            };
            video.MediaFailed += (s, e) =>
            {
                failed(video);
            };
            return video;
        }

        private MediaPlayer GetPageBannerVideo(Border banner) => banner == AboutBannerImage ? _aboutBannerVideo : _homeBannerVideo;

        private void PageBanner_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
            SyncPageBannerPlayback((Border)sender);

        private void SyncPageBannerPlayback(Border banner)
        {
            var video = GetPageBannerVideo(banner);
            if (video == null || video.NaturalVideoWidth == 0) return;
            if (IsVisible && banner.IsVisible && WindowState != WindowState.Minimized) video.Play();
            else video.Pause();
        }

        private void ClosePageBannerVideo(Border banner)
        {
            var video = GetPageBannerVideo(banner);
            if (video == null) return;
            bool about = banner == AboutBannerImage;
            if (about) _aboutBannerVideo = null;
            else _homeBannerVideo = null;
            banner.SetResourceReference(Border.BackgroundProperty, about ? "PanoramaBrush" : "LaunchBackdrop");
            video.Close();
        }

        private void StartBackdropVideo(Uri source, string path)
        {
            CloseBackdropVideo();
            _backdropImage = null;
            BackdropArtwork.SetResourceReference(Border.BackgroundProperty, "PanoramaBrush");
            var video = CreateAppearanceVideo(source, player =>
            {
                if (_backdropVideo == player) SaveBackdropPath(path, true);
            }, player =>
            {
                if (_backdropVideo == player) HandleBackdropVideoFailure(path);
            });
            _backdropVideo = video;
            BackdropMedia.Children.Add(video);
            ApplyBackdropMaterial();
            BackdropFileName.Text = "正在打开 " + Path.GetFileName(path);
            ResetBackdropButton.IsEnabled = true;
            video.Play();
        }

        private void SyncAppearancePlayback()
        {
            SyncMediaPlayback(_backdropVideo);
            SyncPageBannerPlayback(BannerImage);
            SyncPageBannerPlayback(AboutBannerImage);
        }

        private void SyncMediaPlayback(MediaElement video)
        {
            if (video == null) return;
            if (IsVisible && video.IsVisible && WindowState != WindowState.Minimized) video.Play();
            else video.Pause();
        }

        private void CloseBackdropVideo()
        {
            var video = _backdropVideo;
            if (video == null) return;
            _backdropVideo = null;
            video.Close();
            BackdropMedia.Children.Remove(video);
        }

        private void HandleBackdropVideoFailure(string failedPath)
        {
            CloseBackdropVideo();
            string previousVideo = _config.BackgroundVideoPath;
            if (!string.IsNullOrEmpty(previousVideo) && !string.Equals(previousVideo, failedPath, StringComparison.OrdinalIgnoreCase) &&
                TryApplyBackdrop(previousVideo, true))
            {
                Hint("无法播放所选视频，正在恢复之前的背景视频。", true);
                return;
            }
            if (!string.IsNullOrEmpty(_config.BackgroundImagePath) &&
                TryApplyBackdrop(_config.BackgroundImagePath, false))
            {
                ReportBackdropFailure("无法播放背景视频，已恢复之前的背景图片。");
                return;
            }
            ApplyBackdropMaterial();
            ReportBackdropFailure("无法播放背景视频，已显示默认背景。请检查 Windows 是否支持该格式。");
        }

        private void ReportBackdropFailure(string message)
        {
            UpdateBackdropFileName();
            if (_backdropImage == null)
            {
                BackdropFileName.Text = "默认背景（所选文件不可用）";
                ResetBackdropButton.IsEnabled = true;
            }
            Hint(message, true);
        }

        private void ResetBackdrop_Click(object sender, RoutedEventArgs e)
        {
            CloseBackdropVideo();
            _backdropImage = null;
            BackdropArtwork.SetResourceReference(Border.BackgroundProperty, "PanoramaBrush");
            ApplyBackdropMaterial();
            SaveBackdropPath("", false);
        }

        private void SaveBackdropPath(string path, bool video)
        {
            string imagePath = video ? "" : path;
            string videoPath = video ? path : "";
            if (_config.BackgroundImagePath != imagePath || _config.BackgroundVideoPath != videoPath)
            {
                _config.BackgroundImagePath = imagePath;
                _config.BackgroundVideoPath = videoPath;
                _config.Save();
            }
            UpdateBackdropFileName();
        }

        private void UpdateBackdropFileName()
        {
            string path = _backdropImage != null ? _config.BackgroundImagePath : _config.BackgroundVideoPath;
            bool custom = !string.IsNullOrEmpty(path);
            ResetBackdropButton.IsEnabled = custom;
            BackdropFileName.Text = custom ? Path.GetFileName(path) : "默认背景";
            BackdropFileName.ToolTip = custom ? path : null;
        }
    }
}
