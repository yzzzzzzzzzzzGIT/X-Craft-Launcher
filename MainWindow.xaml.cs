using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using XCraft.Core;
using XCraft.Themes;
using XCraft.Views;
using WinForms = System.Windows.Forms;

namespace XCraft
{
    public partial class MainWindow : Window
    {
        private static readonly string[] NavigationOrder =
            { "home", "instance", "download", "online", "experimental", "settings", "more", "account" };

        private readonly Config _config = Config.Load();
        private DownloadView _mapDownloadView;
        private Account _guestAccount;
        private readonly DispatcherTimer _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        private readonly TerracottaBroker _terracotta = new TerracottaBroker();
        private readonly CancellationTokenSource _terracottaLifetime = new CancellationTokenSource();
        private WebView2CompositionControl _terracottaWeb;
        private Uri _terracottaLobby;
        private bool _terracottaLoading;
        private readonly Views.DownloadView _downloadView;
        private readonly Views.InstanceView _instanceView;
        private readonly InstanceRegistry _instances = new InstanceRegistry();
        private readonly MultiLaunchState _multiState = new MultiLaunchState();
        private DateTime _lastInstanceProbe = DateTime.MinValue;
        private int _probeGeneration;
        private int _versionGeneration;
        private int _javaGeneration;
        private bool _scanningVersions;
        private bool _detectingJava;
        private int _hiddenForGamePid;
        private bool _closeWhenHiddenGameExits;
        private bool _launching;
        private bool _changingInstance;
        private CancellationTokenSource _launchCancellation;
        private string _launchStage;
        private GameVersion _launchVersion;
        private int _launchMemoryMb;
        private int _cancelledGamePid;
        private readonly Views.AccountView _accountView;
        private List<GameVersion> _availableInstances = new List<GameVersion>();
        private GameVersion SelectedInstance => VersionList.SelectedItem as GameVersion;
        private bool SelectedIsolation => _config.IsolateInstance(SelectedInstance);
        private bool _suppressMemoryEvent;
        private bool _suppressMirrorEvent;
        private bool _benchRunning;
        private bool _suppressNavEvent;
        private string _currentPage = "home";
        private bool _configApplied;
        private readonly Dictionary<string, ResourceDictionary> _palettes = new Dictionary<string, ResourceDictionary>();

        public MainWindow()
        {
            Motion.ReduceMotion = _config.ReduceMotion;
            _config.Theme = NormalizeAppearanceTheme(_config.Theme);
            _palettes["Twilight"] = Application.Current.Resources.MergedDictionaries[0];
            LoadPalette(_config.Theme);
            InitializeComponent();
            ((Panel)AboutPage.Parent).Children.Remove(AboutPage);
            ((Panel)ExperimentalPreferences.Parent).Children.Remove(ExperimentalPreferences);
            ExperimentalPreferences.Visibility = Visibility.Visible;
            _brightnessSaveTimer.Tick += SaveInterfaceBrightness;
            AboutVersion.Text = "版本 " + typeof(MainWindow).Assembly.GetName().Version.ToString(3);
            var workArea = SystemParameters.WorkArea;
            Width = Math.Max(MinWidth, Math.Round(workArea.Width * 0.655));
            Height = Math.Max(MinHeight, Math.Round(workArea.Height * 0.70));
            StateChanged += OnWindowStateChanged;

            _downloadView = CreateDownloadView();
            _downloadView.HideMapCategory();

            _instanceView = new Views.InstanceView
            {
                GameDirProvider = () => _config.GameDir,
                VersionIdProvider = () => SelectedInstance?.Id,
                SelectedInstanceProvider = () => SelectedInstance,
                IsolationProvider = () => SelectedIsolation,
                PreferencesProvider = version => _config.ForInstance(version.Root, version.Id),
                SavePreferences = SaveInstancePreferences,
                ReplaceLoader = ReplaceInstanceLoaderAsync,
                OpenAiSettings = () =>
                {
                    ShowPage("settings");
                    SourceSection.IsChecked = true;
                },
                CheckInstance = () => CheckIntegrity_Click(null, null),
                AiConfigProvider = () => Tuple.Create(_config.CrashAiEndpoint, _config.ReadCrashAiKey(), _config.CrashAiModel),
                GameVersionProvider = () => SelectedInstance?.MinecraftVersion,
                LoaderProvider = () => SelectedInstance?.Loader,
                Report = (message, isError) => Hint(message, isError),
                CurseForgeKeyProvider = () => CurseForge.DefaultApiKey,
                OpenDownload = (category, world) =>
                {
                    ShowPage("download");
                    _downloadView.SelectCategory(category, world, SelectedInstance);
                }
            };

            _accountView = new Views.AccountView(_config)
            {
                Report = (message, error) => Hint(message, error)
            };
            _accountView.AccountChanged += UpdateAccountUi;
            _accountView.AvatarChanged += avatar => AccountAvatar.Source = avatar;

            _hintTimer.Tick += (s, e) =>
            {
                _hintTimer.Stop();
                Notification.Visibility = Visibility.Collapsed;
            };
            Loaded += OnLoaded;
            Closing += (s, e) => SaveConfig();
            IsVisibleChanged += (s, e) => SyncAppearancePlayback();
            var memoryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            memoryTimer.Tick += (s, e) =>
            {
                if (IsVisible) UpdateAutomaticTheme();
                if (IsVisible && (_currentPage == "home" || _currentPage == "settings")) UpdateLaunchInfo();
            };
            memoryTimer.Start();
            Closed += (s, e) => memoryTimer.Stop();
            Closed += (s, e) =>
            {
                _brightnessSaveTimer.Stop();
                CloseBackdropVideo();
                ClosePageBannerVideo(BannerImage);
                ClosePageBannerVideo(AboutBannerImage);
                _terracottaLifetime.Cancel();
                try { DisposeTerracottaWeb(); }
                finally { _terracotta.Dispose(); }
            };
        }

        private Account CurrentAccount => _config.SelectedAccount;

        private bool InstallationInProgress =>
            _downloadView.InstallationInProgress || _mapDownloadView?.InstallationInProgress == true;

        private DownloadView CreateDownloadView() => new DownloadView
        {
            GameDirProvider = () => _config.GameDir,
            GameDirsProvider = () => _config.GameDirs,
            CurseForgeKeyProvider = () => CurseForge.DefaultApiKey,
            JavaPathProvider = () => (JavaCombo.SelectedItem as JavaEntry)?.Path,
            GameJavaProvider = PickGameJava,
            IsolationProvider = _config.IsolateInstance,
            NewIsolationProvider = _config.ShouldIsolateNew,
            RecordInstallIsolation = RecordInstalledIsolation,
            CanInstall = () => !_changingInstance && !InstallationInProgress,
            InstancesProvider = () => _availableInstances,
            SelectedInstanceProvider = () => SelectedInstance,
            Report = (message, isError) => Hint(message, isError),
            FavoritesProvider = () => _config.ResourceFavorites ?? (_config.ResourceFavorites = new List<ResourceFavorite>()),
            SaveFavorites = () => _config.Save(),
            OnJavaChanged = DetectJava,
            OnInstalled = RefreshVersions
        };

        private DownloadView CreateMapDownloadView()
        {
            if (_mapDownloadView != null) return _mapDownloadView;
            _mapDownloadView = CreateDownloadView();
            _mapDownloadView.UseMapCategory();
            return _mapDownloadView;
        }

        private void GuestMode_Changed(object sender, RoutedEventArgs e)
        {
            if (((CheckBox)sender).IsChecked == true)
            {
                if (_guestAccount == null)
                    _guestAccount = new Account { Name = "Guest_" + Guid.NewGuid().ToString("N").Substring(0, 8) };
                Hint("本次会话将以 " + _guestAccount.Name + " 启动游戏。", false);
            }
            else Hint("游戏启动将使用当前账户。", false);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            ApplyConfig();
            RefreshVersions();
            DetectJava();
            _accountView.Refresh();
            UpdateLaunchInfo();
            UpdateNavIndicator(false);

            // 调试用：--page=download / settings / about 直接进对应页
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (arg == "--page=download") ShowPage("download");
                else if (arg == "--page=instance") ShowPage("instance");
                else if (arg == "--page=online") ShowPage("online");
                else if (arg == "--page=more") ShowPage("more");
                else if (arg == "--page=experimental") ShowPage("experimental");
                else if (arg == "--page=settings") ShowPage("settings");
                else if (arg == "--page=account") ShowPage("account");
                else if (arg == "--page=about") ShowPage("about");
                else if (arg == "--page=home") ShowPage("home");
                else if (arg.StartsWith("--cat=") && _downloadView != null)
                    _downloadView.SelectCategory(arg.Substring(6));
                else if (arg.StartsWith("--loader=") && _downloadView != null)
                    _downloadView.SelectLoader(arg.Substring(9));
                else if (arg.StartsWith("--detail=") && _downloadView != null)
                    _downloadView.ShowDetailProbe(arg.Substring(9));
                else if (arg.StartsWith("--scroll="))
                {
                    double offset;
                    if (double.TryParse(arg.Substring(9), out offset))
                    {
                        var scrollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                        scrollTimer.Tick += (s3, e3) =>
                        {
                            scrollTimer.Stop();
                            UpdateLayout();
                            SettingsPage.UpdateLayout();
                            SettingsPage.ScrollToVerticalOffset(offset);
                            _instanceView?.ScrollTo(offset);
                        };
                        scrollTimer.Start();
                    }
                }
                else if (arg == "--login")
                    Dispatcher.BeginInvoke(new Action(() => { ShowPage("account"); _accountView.AddAccount(); }));
                else if (arg.StartsWith("--shot="))
                {
                    string shotPath = arg.Substring(7).Trim('"');
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                    timer.Tick += (s2, e2) =>
                    {
                        timer.Stop();
                        SaveShot(shotPath);
                    };
                    timer.Start();
                }
                else if (arg.StartsWith("--shot-multi="))
                {
                    // 只渲染多开提醒对话框，不启动任何游戏
                    string shotPath = arg.Substring(13);
                    Dispatcher.BeginInvoke(new Action(() => RenderMultiShot(shotPath)),
                        DispatcherPriority.ApplicationIdle);
                }
            }

            if (_currentPage == "home")
            {
                Motion.Enter(HomeBanner, y: 9, duration: 225);
                Motion.Enter(HomeDetails, y: 15, duration: 270);
            }
        }

        /// <summary>调试：把当前窗口渲染成 PNG（不依赖屏幕抓取，用来确认 WPF 真的画出了内容）。</summary>
        private void SaveShot(string path)
        {
            try
            {
                UpdateLayout();
                var bitmap = new RenderTargetBitmap(
                    (int)Math.Max(1, ActualWidth), (int)Math.Max(1, ActualHeight), 96, 96,
                    PixelFormats.Pbgra32);
                bitmap.Render(this);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(path))
                    encoder.Save(stream);
            }
            catch (Exception ex)
            {
                File.WriteAllText(path + ".error.txt", ex.ToString());
            }
        }

        // ---------------------------------------------------------------- 提示

        private void Hint(string message, bool error = false)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => Hint(message, error)));
                return;
            }
            SetHint(message, error);
            _hintTimer.Stop();
            _hintTimer.Start();
        }

        private void SetHint(string message, bool error = false)
        {
            Notification.Visibility = Visibility.Visible;
            HintText.Text = message;
            HintText.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerBrush" : "SubBrush");

        }

        // ---------------------------------------------------------------- 外观

        private void LoadPalette(string theme)
        {
            string baseTheme = IsLightTheme(theme) ? "Coast" : "Twilight";
            if (!_palettes.TryGetValue(baseTheme, out var palette))
            {
                palette = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Themes/" + baseTheme + ".xaml", UriKind.Absolute)
                };
                _palettes.Add(baseTheme, palette);
            }
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            if (_glassPalette != null) dictionaries.Remove(_glassPalette);
            if (dictionaries[0] != palette) dictionaries[0] = palette;
            _glassPalette = IsLiquidTheme(theme)
                ? LiquidGlass.CreatePalette(IsLightTheme(theme), _config.ReduceGlassTransparency) : null;
            if (_glassPalette != null) dictionaries.Add(_glassPalette);
        }

        private void UpdateThemeUi()
        {
            bool coast = IsLightTheme(_config.Theme);
            bool liquid = IsLiquidTheme(_config.Theme);
            ThemeIcon.Data = (Geometry)FindResource(coast ? "SunIcon" : "MoonIcon");
            ThemeButton.ToolTip = "切换主题";
            GetThemeOption(coast, liquid).IsChecked = true;
            UpdateInterfaceBrightness();
            ApplyBackdropMaterial();
            ApplyGlassControls(coast, liquid);
            UpdateBackdropFrame();
        }

        private void ThemeButton_Click(object sender, RoutedEventArgs e)
        {
            GetThemeOption(!IsLightTheme(_config.Theme), IsLiquidTheme(_config.Theme)).IsChecked = true;
        }

        private void ThemeOption_Checked(object sender, RoutedEventArgs e)
        {
            if (!_configApplied) return;
            string theme = (string)((RadioButton)sender).Tag;
            if (theme == _config.Theme) return;
            ThemeModeBox.SelectedIndex = 0;
            ApplyTheme(theme);
        }

        private void ApplyTheme(string theme)
        {
            if (theme == _config.Theme) return;
            Motion.FadeBackdrop(PreviousBanner, BannerImage.Background);
            LoadPalette(theme);
            _config.Theme = theme;
            UpdateThemeUi();
            _config.Save();
            _ = ApplyTerracottaThemeAsync();
        }

        private void SettingsSection_Checked(object sender, RoutedEventArgs e)
        {
            if (SettingsPage == null || !SettingsPage.IsVisible) return;
            SettingsPage.ScrollToTop();
            Motion.Enter(SettingsPage);
        }

        private void Motion_Changed(object sender, RoutedEventArgs e)
        {
            if (!_configApplied) return;
            Motion.ReduceMotion = _config.ReduceMotion = ReduceMotionBox.IsChecked == true;
            if (Motion.ReduceMotion)
            {
                Motion.StopEnter(SettingsHost);
                Motion.StopEnter(SettingsPage);
                Motion.StopEnter(PageTitle);
                UpdateNavIndicator(false);
            }
            _config.Save();
        }

        // ---------------------------------------------------------------- 窗口

        private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                return;
            }
            try
            {
                DragMove();
            }
            catch
            {
            }
        }

        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void OnWindowStateChanged(object sender, EventArgs e)
        {
            bool maximized = WindowState == WindowState.Maximized;
            MaxButton.ToolTip = maximized ? "还原" : "最大化";
            MaxIcon.Data = Geometry.Parse(maximized ? "M1 4 H9 V12 H1 Z M4 3 V1 H12 V9 H10" : "M1 1 H11 V11 H1 Z");
            WindowFrame.Padding = new Thickness(maximized ? SystemParameters.WindowResizeBorderThickness.Left : 0);
            UpdateBackdropFrame();
            SyncAppearancePlayback();
        }

        private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Max_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (HomePage == null) return;
            if (_suppressNavEvent) return;
            ShowPage((sender as FrameworkElement)?.Tag as string ?? "home");
        }

        private void Shell_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateBackdropClip();
            UpdateNavIndicator(false);
        }

        private void UpdateNavIndicator(bool animate)
        {
            if (NavIndicator == null || !ShellLayout.IsVisible) return;
            var selected = new[] { NavHome, NavInstance, NavDownload, NavOnline, NavExperimental, NavSettings, NavMore }
                .FirstOrDefault(button => button?.IsChecked == true);
            if (selected == null)
            {
                NavIndicator.Visibility = Visibility.Collapsed;
                return;
            }
            if (selected.ActualHeight <= 0) return;

            double center = selected.TranslatePoint(new Point(0, selected.ActualHeight / 2), ShellLayout).Y;
            bool alreadyVisible = NavIndicator.Visibility == Visibility.Visible;
            Motion.MoveVertical((TranslateTransform)NavIndicator.RenderTransform,
                center - NavIndicator.Height / 2, animate && alreadyVisible);
            NavIndicator.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// 页面切换的唯一入口：直接改可见性，再把导航按钮状态同步过去（同步期间屏蔽事件）。
        /// 这样既不吃 RadioButton 分组重排的时序，也不怕 --page= 被后续事件覆盖。
        /// </summary>
        private void ShowPage(string tag)
        {
            bool showCredits = tag == "about";
            if (showCredits) tag = "more";
            if (tag == null) tag = "home";
            if (_currentPage == "settings" && tag != "settings") SaveConfig();
            bool changed = _currentPage != tag;
            bool forward = Array.IndexOf(NavigationOrder, tag) > Array.IndexOf(NavigationOrder, _currentPage);
            _currentPage = tag;

            FrameworkElement page;
            switch (tag)
            {
                case "instance":
                    if (InstanceHost.Content == null) InstanceHost.Content = _instanceView;
                    _instanceView.Refresh();
                    page = InstanceHost;
                    PageTitle.Text = "实例管理";
                    break;
                case "download":
                    if (DownloadHost.Content == null) DownloadHost.Content = _downloadView;
                    _downloadView.FillTargetDirs();
                    _downloadView.RefreshTarget();
                    page = DownloadHost;
                    PageTitle.Text = "下载中心";
                    break;
                case "online": page = OnlinePage; PageTitle.Text = "联机"; break;
                case "more":
                    if (MoreHost.Content == null)
                        MoreHost.Content = new AdditionalFeaturesView(this, _config, () => SelectedInstance, HasRunningInstance,
                            AboutPage, ExperimentalPreferences, CreateMapDownloadView, false);
                    if (showCredits) ((AdditionalFeaturesView)MoreHost.Content).SelectTab("关于与致谢");
                    ((AdditionalFeaturesView)MoreHost.Content).Refresh();
                    page = MoreHost;
                    PageTitle.Text = "更多";
                    break;
                case "experimental":
                    if (ExperimentalHost.Content == null)
                        ExperimentalHost.Content = new AdditionalFeaturesView(this, _config, () => SelectedInstance, HasRunningInstance,
                            AboutPage, ExperimentalPreferences, CreateMapDownloadView, true);
                    ((AdditionalFeaturesView)ExperimentalHost.Content).Refresh();
                    page = ExperimentalHost;
                    PageTitle.Text = "实验性功能";
                    break;
                case "account":
                    if (AccountHost.Content == null) AccountHost.Content = _accountView;
                    page = AccountHost;
                    PageTitle.Text = "账户";
                    break;
                case "settings": page = SettingsHost; PageTitle.Text = "设置"; break;
                default: page = HomePage; PageTitle.Text = "欢迎回来，" + CurrentAccount?.Name; break;
            }

            foreach (var view in new FrameworkElement[]
                { HomePage, InstanceHost, DownloadHost, OnlinePage, MoreHost, ExperimentalHost, SettingsHost, AccountHost })
            {
                if (view != page) Motion.StopEnter(view);
                view.Visibility = view == page ? Visibility.Visible : Visibility.Collapsed;
            }
            if (changed)
            {
                Motion.Enter(page, x: forward ? 17 : -17, y: 0, duration: 230);
                Motion.Enter(PageTitle, y: 4, duration: 175);
            }

            _suppressNavEvent = true;
            try
            {
                NavHome.IsChecked = tag == "home";
                NavInstance.IsChecked = tag == "instance";
                NavOnline.IsChecked = tag == "online";
                NavDownload.IsChecked = tag == "download";
                NavMore.IsChecked = tag == "more";
                NavExperimental.IsChecked = tag == "experimental";
                NavSettings.IsChecked = tag == "settings";
            }
            finally
            {
                _suppressNavEvent = false;
            }
            SidebarAccountButton.Tag = tag == "account";
            if (changed) UpdateNavIndicator(true);
            if (tag == "online" && TerracottaStatusPanel.Visibility == Visibility.Visible)
                _ = OpenTerracottaAsync();
            if (tag == "settings" || tag == "home") UpdateLaunchInfo();
        }

        private void DownloadGame_Click(object sender, RoutedEventArgs e)
        {
            ShowPage("download");
            _downloadView.SelectCategory("vanilla");
        }

        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            GameSection.IsChecked = true;
            SettingsPage.ScrollToTop();
            ShowPage("settings");
        }

        private async void ReloadTerracotta_Click(object sender, RoutedEventArgs e) => await OpenTerracottaAsync();

        private void OpenTerracottaBrowser_Click(object sender, RoutedEventArgs e)
        {
            if (_terracottaLobby != null) OpenExternalLink(_terracottaLobby);
        }

        private async Task OpenTerracottaAsync()
        {
            if (_terracottaLoading) return;
            _terracottaLoading = true;
            ReloadTerracottaButton.IsEnabled = false;
            OpenTerracottaBrowserButton.IsEnabled = false;
            TerracottaStatusPanel.Visibility = Visibility.Visible;
            TerracottaStatus.Text = "正在启动陶瓦联机…";
            var token = _terracottaLifetime.Token;
            try
            {
                DisposeTerracottaWeb();
                _terracottaLobby = null;
                _terracottaLobby = await _terracotta.StartAsync(token);
                token.ThrowIfCancellationRequested();
                OpenTerracottaBrowserButton.IsEnabled = true;

                EmbeddedWebView.EnsureLoader();
                var web = new WebView2CompositionControl
                {
                    CreationProperties = new CoreWebView2CreationProperties
                    {
                        UserDataFolder = Path.Combine(Config.DataDirectory, "Terracotta.WebView2")
                    }
                };
                _terracottaWeb = web;
                TerracottaWebHost.Content = web;
                await web.EnsureCoreWebView2Async();
                token.ThrowIfCancellationRequested();

                var core = web.CoreWebView2;
                core.Settings.IsWebMessageEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                core.NavigationStarting += (s, e) =>
                {
                    if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out Uri target)) { e.Cancel = true; return; }
                    if (IsTerracottaOrigin(target)) return;
                    e.Cancel = true;
                    if (e.IsUserInitiated) OpenExternalLink(target);
                };
                core.NewWindowRequested += (s, e) =>
                {
                    e.Handled = true;
                    if (e.IsUserInitiated && Uri.TryCreate(e.Uri, UriKind.Absolute, out Uri target))
                        OpenExternalLink(target);
                };
                core.DOMContentLoaded += async (s, e) => await ApplyTerracottaThemeAsync();
                core.NavigationCompleted += (s, e) =>
                {
                    if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                    TerracottaStatusPanel.Visibility = e.IsSuccess ? Visibility.Collapsed : Visibility.Visible;
                    if (!e.IsSuccess) TerracottaStatus.Text = "陶瓦大厅加载失败，请重新加载或在浏览器打开。";
                };
                core.ProcessFailed += (s, e) =>
                {
                    if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.BrowserProcessExited
                        && e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited) return;
                    TerracottaStatusPanel.Visibility = Visibility.Visible;
                    TerracottaStatus.Text = "陶瓦大厅已断开，请重新加载或在浏览器打开。";
                };
                core.Navigate(_terracottaLobby.AbsoluteUri);
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch (WebView2RuntimeNotFoundException)
            {
                DisposeTerracottaWeb();
                TerracottaStatus.Text = "此电脑缺少 Microsoft Edge WebView2 运行时，可在浏览器打开陶瓦大厅。";
            }
            catch (Exception ex)
            {
                DisposeTerracottaWeb();
                TerracottaStatus.Text = "无法打开陶瓦大厅：" + ex.Message;
            }
            finally
            {
                _terracottaLoading = false;
                if (!token.IsCancellationRequested) ReloadTerracottaButton.IsEnabled = true;
            }
        }

        private bool IsTerracottaOrigin(Uri uri) => _terracottaLobby != null
            && uri.Scheme == _terracottaLobby.Scheme && uri.Host == _terracottaLobby.Host && uri.Port == _terracottaLobby.Port;

        private async Task ApplyTerracottaThemeAsync()
        {
            var core = _terracottaWeb?.CoreWebView2;
            if (core == null || !Uri.TryCreate(core.Source, UriKind.Absolute, out Uri source) || !IsTerracottaOrigin(source))
                return;

            string background = TerracottaCssColor("BgBrush");
            string text = TerracottaCssColor("TextBrush");
            string accent = TerracottaCssColor("AccentBrush");
            string card = TerracottaCssColor("CardBrush");
            string input = TerracottaCssColor("InputBrush");
            string line = TerracottaCssColor("InputLineBrush");
            string secondary = TerracottaCssColor("SubBrush");
            string scheme = IsLightTheme(_config.Theme) ? "light" : "dark";
            string css = "html, body { background: " + background + " !important; color: " + text
                + "; color-scheme: " + scheme + "; }"
                + "#page-title { background: none; color: " + accent + "; }"
                + ".loading-text, .input-title, .result-title, .community-link h3, .qq-url { color: " + accent + "; }"
                + ".loading-view, .result-view, .input-view, .community-link { background: " + card + "; }"
                + ".input-field, .invite-code { color: " + text + "; background: " + input + "; border-color: " + line + "; }"
                + ".input-field::placeholder { color: " + secondary + "; }";
            try
            {
                await core.ExecuteScriptAsync("(() => { const id = 'xcraft-theme';"
                    + "let style = document.getElementById(id);"
                    + "if (!style) { style = document.createElement('style'); style.id = id; document.head.append(style); }"
                    + "style.textContent = " + Json.Ser.Serialize(css) + "; })()");
            }
            catch (InvalidOperationException) { }
            catch (System.Runtime.InteropServices.COMException) { }
        }

        private string TerracottaCssColor(string key)
        {
            var palette = _palettes[IsLightTheme(_config.Theme) ? "Coast" : "Twilight"];
            var color = ((SolidColorBrush)palette[key]).Color;
            return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        }

        private void AboutLink_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            OpenExternalLink(new Uri((string)button.Tag));
        }

        private void OpenExternalLink(Uri uri)
        {
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception ex) { Hint("无法打开浏览器：" + ex.Message, true); }
        }

        private void DisposeTerracottaWeb()
        {
            _terracottaWeb?.Dispose();
            _terracottaWeb = null;
            TerracottaWebHost.Content = null;
        }

        private void InstallJava_Click(object sender, RoutedEventArgs e)
        {
            ShowPage("download");
            _downloadView.SelectCategory("java");
        }

        // ---------------------------------------------------------------- 配置

        private void ApplyConfig()
        {
            try
            {
                ApplyConfigCore();
            }
            catch (Exception ex)
            {
                try
                {
                    File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "applyconfig-error.txt"),
                        ex.ToString());
                }
                catch
                {
                }
            }
        }

        private void ApplyConfigCore()
        {
            ReduceGlassBox.IsChecked = _config.ReduceGlassTransparency;
            UpdateThemeUi();
            ThemeModeBox.SelectedIndex = Math.Max(0, Math.Min(2, _config.ThemeMode));
            UpdateAutomaticTheme();
            RestoreBackdrop();
            RestorePageBanners();
            ReduceMotionBox.IsChecked = _config.ReduceMotion;
            SmoothScrollBox.IsChecked = _config.SmoothScroll;
            BannerArtworkBox.IsChecked = _config.ShowBannerArtwork;
            ApplyAppearance();
            GameWindowMode.SelectedIndex = Math.Max(0, Math.Min(4, _config.GameWindowMode));
            LauncherVisibility.SelectedIndex = Math.Max(0, Math.Min(4, _config.LauncherVisibility));
            GamePriority.SelectedIndex = PriorityIndex(_config.GamePriority);
            AnimationSpeedBox.SelectedIndex = Math.Max(0, Math.Min(2, _config.AnimationSpeed));
            PageTransitionsBox.IsChecked = _config.AnimatePageTransitions;
            GameWidthBox.Text = _config.WindowWidth.ToString();
            GameHeightBox.Text = _config.WindowHeight.ToString();
            AutoJavaBox.IsChecked = _config.AutoJava;
            CreateLauncherGameDirBox.IsChecked = _config.CreateLauncherGameDirOnStartup;
            OptimizeMemoryBox.IsChecked = _config.OptimizeMemory;
            CrashAiEndpointBox.Text = _config.CrashAiEndpoint;
            CrashAiKeyBox.Password = _config.ReadCrashAiKey();
            CrashAiModelBox.Text = _config.CrashAiModel;

            DefaultIsolationBox.SelectedIndex = Math.Max(0, Math.Min(4, _config.NewIsolationMode));
            WindowTitleBox.Text = _config.WindowTitle;
            MemorySlider.Value = Math.Max(MemorySlider.Minimum, Math.Min(MemorySlider.Maximum, _config.MaxMemoryMb));
            MemoryText.Text = (int)MemorySlider.Value + " MB";
            JvmArgsBox.Text = _config.JvmArgs;
            GameArgsBox.Text = _config.GameArgs;

            _suppressMemoryEvent = true;
            try
            {
                AutoMemoryBox.IsChecked = _config.AutoMemory;
                GcTuningBox.IsChecked = _config.GcTuning;
                MultiWarnBox.IsChecked = _config.MultiWarn;
                var tier = MemoryTuner.Parse(_config.MemoryTierName);
                TierLowBox.IsChecked = tier == MemoryTier.Low;
                TierMediumBox.IsChecked = tier == MemoryTier.Medium;
                TierHighBox.IsChecked = tier == MemoryTier.High;
            }
            finally
            {
                _suppressMemoryEvent = false;
            }
            ApplyMemoryUiState();

            int totalMb, freeMb;
            MemoryCleaner.GetMemoryMb(out totalMb, out freeMb);
            if (MemoryFreeText != null)
                MemoryFreeText.Text = string.Format("可用 {0} MB / {1} MB", freeMb, totalMb);

            _config.MirrorKind = (_config.MirrorKind ?? "").ToLowerInvariant();
            if (_config.MirrorKind != "official" && _config.MirrorKind != "bmclapi" && _config.MirrorKind != "custom")
                _config.MirrorKind = "auto";
            _suppressMirrorEvent = true;
            try
            {
                if (CustomMirrorBox != null) CustomMirrorBox.Text = _config.CustomMirrorBase ?? "";
                SyncMirrorRadios();
            }
            finally
            {
                _suppressMirrorEvent = false;
            }
            if (BenchText != null)
                BenchText.Text = string.IsNullOrEmpty(_config.LastBenchText) ? "暂无测速记录" : _config.LastBenchText;

            ApplyMirrorFromConfig();

            _configApplied = true;
        }

        private void Appearance_Changed(object sender, RoutedEventArgs e)
        {
            if (!_configApplied) return;
            _config.AnimationSpeed = AnimationSpeedBox.SelectedIndex;
            _config.AnimatePageTransitions = PageTransitionsBox.IsChecked == true;
            _config.SmoothScroll = SmoothScrollBox.IsChecked == true;
            _config.ShowBannerArtwork = BannerArtworkBox.IsChecked == true;
            ApplyAppearance();
            _config.Save();
        }

        private void ApplyAppearance()
        {
            Motion.DurationScale = _config.AnimationSpeed == 0 ? 1.5 : _config.AnimationSpeed == 2 ? 0.65 : 1;
            Motion.AnimatePageTransitions = _config.AnimatePageTransitions;
            Motion.SetSmoothScroll(this, _config.SmoothScroll);
            BannerImage.Visibility = PreviousBanner.Visibility = _config.ShowBannerArtwork
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SyncMirrorRadios()
        {
            string kind = _config.MirrorKind ?? "auto";
            if (MirrorAutoBox != null) MirrorAutoBox.IsChecked = kind == "auto";
            if (MirrorOfficialBox != null) MirrorOfficialBox.IsChecked = kind == "official";
            if (MirrorBmclBox != null) MirrorBmclBox.IsChecked = kind == "bmclapi";
            if (MirrorCustomBox != null) MirrorCustomBox.IsChecked = kind == "custom";
            if (CustomMirrorBox != null) CustomMirrorBox.IsEnabled = kind == "custom";
        }

        /// <summary>把配置里的源写进 Mirror；自动模式没缓存就在后台测一次。</summary>
        private void ApplyMirrorFromConfig()
        {
            string kind = _config.MirrorKind ?? "auto";
            if (kind == "official")
            {
                Mirror.ActiveBase = Mirror.OfficialBaseValue;
                return;
            }
            if (kind == "bmclapi")
            {
                Mirror.ActiveBase = Mirror.BmclapiBase;
                return;
            }
            if (kind == "custom")
            {
                string custom = SourceBench.Normalize(_config.CustomMirrorBase);
                if (!string.IsNullOrEmpty(custom))
                {
                    Mirror.ActiveBase = custom;
                    return;
                }
            }

            // auto
            BenchResult cached;
            if (SourceBench.TryGetCache(out cached) && cached?.FastestBase != null &&
                string.Equals(cached.CustomBase, SourceBench.Normalize(_config.CustomMirrorBase), StringComparison.OrdinalIgnoreCase))
            {
                SourceBench.Apply(cached);
                if (BenchText != null) BenchText.Text = cached.Text;
                return;
            }
            Mirror.ActiveBase = Mirror.BmclapiBase;
            if (kind == "auto") EnsureBenchAsync();
        }

        /// <summary>后台测速：不卡 UI，测完把结果写进配置和界面。</summary>
        private void EnsureBenchAsync()
        {
            if (_benchRunning) return;
            _benchRunning = true;
            string custom = _config.CustomMirrorBase;
            Task.Run(async () =>
            {
                try
                {
                    var result = await SourceBench.RunAsync(custom).ConfigureAwait(false);
                    Dispatcher.Invoke(() =>
                    {
                        _benchRunning = false;
                        if (_config.MirrorKind == "auto")
                        {
                            if (!string.Equals(custom, _config.CustomMirrorBase, StringComparison.OrdinalIgnoreCase))
                            {
                                EnsureBenchAsync();
                                return;
                            }
                            SourceBench.Apply(result);
                        }
                        _config.LastBenchText = result.Text;
                        _config.LastBenchAt = result.At.ToString("yyyy-MM-dd HH:mm:ss");
                        _config.Save();
                        if (BenchText != null) BenchText.Text = result.Text;
                        if (_configApplied && !string.IsNullOrEmpty(result.FastestName))
                            Hint("最快下载源：" + result.FastestName);
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() =>
                    {
                        _benchRunning = false;
                        if (BenchText != null) BenchText.Text = "测速失败：" + ex.Message;
                    });
                }
            });
        }

        private void MirrorKind_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressMirrorEvent || !_configApplied) return;
            _config.MirrorKind = MirrorOfficialBox.IsChecked == true ? "official"
                : MirrorBmclBox.IsChecked == true ? "bmclapi"
                : MirrorCustomBox.IsChecked == true ? "custom"
                : "auto";
            _config.Save();
            SyncMirrorRadios();
            ApplyMirrorFromConfig();
            Hint("下载源：" + Mirror.Base);
        }

        private void CustomMirror_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitCustomMirror();
        }

        private void CustomMirror_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter) CommitCustomMirror();
        }

        private void CommitCustomMirror()
        {
            if (_suppressMirrorEvent || CustomMirrorBox == null) return;
            _config.CustomMirrorBase = CustomMirrorBox.Text ?? "";
            _config.Save();
            if (string.Equals(_config.MirrorKind, "custom", StringComparison.OrdinalIgnoreCase))
            {
                ApplyMirrorFromConfig();
                Hint("自定义镜像：" + Mirror.Base);
            }
        }

        private void Bench_Click(object sender, RoutedEventArgs e)
        {
            if (_benchRunning) return;
            _benchRunning = true;
            if (BenchButton != null) BenchButton.IsEnabled = false;
            if (BenchText != null) BenchText.Text = "正在测速（3 个源并发，各 3 次，3 秒超时）…";

            string customBase = CustomMirrorBox?.Text ?? _config.CustomMirrorBase;
            Task.Run(async () =>
            {
                try
                {
                    var result = await SourceBench.RunAsync(customBase, SourceBench.Rounds, SourceBench.TimeoutMs,
                        measure => Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (BenchText != null) BenchText.Text = "测速中… " + measure.Text;
                        }))).ConfigureAwait(false);

                    Dispatcher.Invoke(() =>
                    {
                        _benchRunning = false;
                        if (BenchButton != null) BenchButton.IsEnabled = true;
                        _config.CustomMirrorBase = customBase ?? "";
                        _config.LastBenchText = result.Text;
                        _config.LastBenchAt = result.At.ToString("yyyy-MM-dd HH:mm:ss");
                        if (_config.MirrorKind == "auto") SourceBench.Apply(result);
                        else ApplyMirrorFromConfig();
                        _config.Save();
                        if (BenchText != null) BenchText.Text = result.Text;
                        Hint(string.IsNullOrEmpty(result.FastestName)
                            ? "三个源都连不上，暂时还走原来的源。"
                            : "测得最快：" + result.FastestName + "（" + result.Fastest.MedianMs + " ms）");
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() =>
                    {
                        _benchRunning = false;
                        if (BenchButton != null) BenchButton.IsEnabled = true;
                        if (BenchText != null) BenchText.Text = "测速失败：" + ex.Message;
                    });
                }
            });
        }

        /// <summary>自动模式下档位可选、滑块灰掉；手动模式反过来。</summary>
        private void ApplyMemoryUiState()
        {
            bool auto = _config.AutoMemory;
            if (MemorySlider != null) MemorySlider.IsEnabled = !auto;
            if (TierLowBox != null) TierLowBox.IsEnabled = auto;
            if (TierMediumBox != null) TierMediumBox.IsEnabled = auto;
            if (TierHighBox != null) TierHighBox.IsEnabled = auto;
            if (MemoryText != null) MemoryText.Opacity = auto ? 0.45 : 1.0;
            if (CleanMemoryButton != null) CleanMemoryButton.IsEnabled = true;
        }

        private void AutoMemory_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressMemoryEvent) return;
            _config.AutoMemory = AutoMemoryBox.IsChecked == true;
            _config.Save();
            ApplyMemoryUiState();
            UpdateLaunchInfo();
        }

        private void MemoryTier_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressMemoryEvent) return;
            var tier = TierLowBox.IsChecked == true ? MemoryTier.Low
                : TierHighBox.IsChecked == true ? MemoryTier.High
                : MemoryTier.Medium;
            _config.MemoryTierName = MemoryTuner.Key(tier);
            _config.Save();
            UpdateLaunchInfo();
            Hint("内存档位改成 " + MemoryTuner.Name(tier) + "（×" + MemoryTuner.Factor(tier).ToString("0.0")
                 + "），下次启动按清理后的空闲内存重算。");
        }

        private void CreateLauncherGameDir_Changed(object sender, RoutedEventArgs e)
        {
            if (!_configApplied) return;
            _config.CreateLauncherGameDirOnStartup = CreateLauncherGameDirBox.IsChecked == true;
            _config.Save();
        }

        private void GcTuning_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressMemoryEvent) return;
            _config.GcTuning = GcTuningBox.IsChecked == true;
            _config.Save();
            UpdateLaunchInfo();
        }

        /// <summary>多开警告开关：只影响要不要弹提醒，内存分摊照做。</summary>
        private void MultiWarn_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressMemoryEvent) return;
            _config.MultiWarn = MultiWarnBox.IsChecked == true;
            _config.Save();
            Hint(_config.MultiWarn ? "多开警告已打开。" : "多开警告已关闭（内存仍按实例数分摊）。");
        }

        /// <summary>手动清理一次：只清工作集，回报释放量。</summary>
        private void CleanMemory_Click(object sender, RoutedEventArgs e)
        {
            if (CleanMemoryButton != null) CleanMemoryButton.IsEnabled = false;
            Hint("正在清理各进程工作集（不会结束任何进程）…");
            Task.Run(() =>
            {
                int totalMb, freeMb;
                MemoryCleaner.GetMemoryMb(out totalMb, out freeMb);
                int before = freeMb;
                CleanSummary summary = MemoryCleaner.ReleaseWorkingSets(null);
                MemoryCleaner.GetMemoryMb(out totalMb, out freeMb);
                Dispatcher.Invoke(() =>
                {
                    if (CleanMemoryButton != null) CleanMemoryButton.IsEnabled = true;
                    if (MemoryFreeText != null)
                        MemoryFreeText.Text = string.Format("可用 {0} MB / {1} MB · 本次释放 {2} MB",
                            freeMb, totalMb, summary.ReleasedMb);
                    Hint(string.Format("清理完成：{0} 个进程，释放约 {1} MB，可用 {2} → {3} MB。",
                        summary.Cleaned, summary.ReleasedMb, before, freeMb));
                });
            });
        }

        private void SaveConfig()
        {
            // 界面值只在 ApplyConfig 成功跑过之后才可信；否则会把控件初值写进配置
            if (_configApplied)
            {
                TryStoreAiSettings();
                _config.DefaultIsolationMode = Math.Max(0, DefaultIsolationBox.SelectedIndex);
                _config.WindowTitle = WindowTitleBox.Text.Trim();
                _config.MaxMemoryMb = (int)MemorySlider.Value;
                _config.AutoMemory = AutoMemoryBox.IsChecked == true;
                _config.GcTuning = GcTuningBox.IsChecked == true;
                _config.MultiWarn = MultiWarnBox.IsChecked == true;
                _config.MemoryTierName = MemoryTuner.Key(TierLowBox.IsChecked == true ? MemoryTier.Low
                    : TierHighBox.IsChecked == true ? MemoryTier.High
                    : MemoryTuner.Parse(_config.MemoryTierName));
                _config.OptimizeMemory = OptimizeMemoryBox.IsChecked == true;
                _config.GameWindowMode = GameWindowMode.SelectedIndex;
                _config.LauncherVisibility = LauncherVisibility.SelectedIndex;
                _config.GamePriority = PriorityValue(GamePriority.SelectedIndex);
                _config.WindowWidth = Math.Min(16384, ParseInt(GameWidthBox.Text, _config.WindowWidth));
                _config.WindowHeight = Math.Min(16384, ParseInt(GameHeightBox.Text, _config.WindowHeight));
                _config.JvmArgs = JvmArgsBox.Text.Trim();
                _config.GameArgs = GameArgsBox.Text.Trim();
                if (JavaCombo.SelectedItem is JavaEntry java) _config.JavaPath = java.Path;
                if (VersionList.SelectedItem is GameVersion version) _config.SelectedVersion = version.Id;
            }
            _config.Save();
        }

        // 保存值兼容原配置：0 中、1 高、2 低。
        internal static int PriorityIndex(int value) => value == 2 ? 0 : value == 1 ? 2 : 1;
        internal static int PriorityValue(int index) => index == 0 ? 2 : index == 2 ? 1 : 0;

        private static int ParseInt(string text, int fallback)
        {
            return int.TryParse((text ?? "").Trim(), out int value) && value > 0 ? value : fallback;
        }

        // ---------------------------------------------------------------- 账户

        private void AccountSettings_Click(object sender, RoutedEventArgs e) => ShowPage("account");

        private void ManageSelected_Click(object sender, RoutedEventArgs e) => ShowPage("instance");

        private bool TryStoreAiSettings()
        {
            try
            {
                _config.SetCrashAiKey(CrashAiKeyBox.Password.Trim());
                _config.CrashAiEndpoint = CrashAiEndpointBox.Text.Trim();
                _config.CrashAiModel = CrashAiModelBox.Text.Trim();
                return true;
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                Hint("Windows 无法保护 AI API Key，设置未保存。", true);
                return false;
            }
        }

        private void SaveAi_Click(object sender, RoutedEventArgs e)
        {
            if (!TryStoreAiSettings()) return;
            bool saved = _config.TrySave();
            Hint(saved ? "已保存 AI 设置。" : "无法写入 AI 设置。", !saved);
        }

        private void UpdateAccountUi()
        {
            var account = CurrentAccount;
            if (account == null) return;
            AccountName.Text = account.Name;
            AccountName.ToolTip = account.Display;
            AccountTypeText.Text = account.TypeName;
            if (_currentPage == "home") PageTitle.Text = "欢迎回来，" + account.Name;
            UpdateLaunchInfo();
        }

        // ---------------------------------------------------------------- 版本

        // 版本目录可能包含几百个 JSON。后台读取，只有最新目录的结果可以提交到界面。
        private void RefreshVersions() => _ = ScanVersionsAsync(false);

        private async Task ScanVersionsAsync(bool showResult)
        {
            int generation = ++_versionGeneration;
            var directories = _config.GameDirs.ToArray();
            var preferredRoot = _config.GameDir;
            var preferredId = _config.SelectedVersion;
            _scanningVersions = true;
            RefreshButton.IsEnabled = false;
            EmptyVersionText.Text = "正在查找版本…";
            UpdateStartButton();
            try
            {
                var results = await Task.Run(() =>
                {
                    var versions = new List<GameVersion>();
                    var failed = new List<string>();
                    foreach (var directory in directories)
                    {
                        try
                        {
                            foreach (var version in GameVersion.Scan(directory.Path))
                            {
                                version.RootLabel = directory.ToString();
                                version.RootGroup = directory;
                                versions.Add(version);
                            }
                        }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                        {
                            failed.Add(directory.Name);
                        }
                    }
                    return Tuple.Create(versions, failed);
                });
                if (generation != _versionGeneration) return;
                var previousRoot = SelectedInstance?.Root ?? preferredRoot;
                var previous = SelectedInstance?.Id ?? preferredId;
                _availableInstances = results.Item1;
                foreach (var version in _availableInstances)
                {
                    var preferences = _config.ForInstance(version.Root, version.Id);
                    version.CustomName = preferences?.Name;
                    version.CustomIcon = preferences?.Icon;
                }

                var view = new ListCollectionView(_availableInstances);
                var directoryGroups = new PropertyGroupDescription(nameof(GameVersion.RootGroup));
                foreach (var directory in directories) directoryGroups.GroupNames.Add(directory);
                view.GroupDescriptions.Add(directoryGroups);
                VersionList.ItemsSource = view;
                VersionList.SelectedItem = _availableInstances.FirstOrDefault(v => v.Id == previous
                    && string.Equals(v.Root, previousRoot, StringComparison.OrdinalIgnoreCase))
                    ?? _availableInstances.FirstOrDefault();
                _downloadView.RefreshTarget();
                EmptyVersionText.Text = "游戏目录中还没有实例";
                if (results.Item2.Count > 0) Hint("无法读取游戏目录：" + string.Join("、", results.Item2), true);
                else if (showResult) Hint($"已刷新，共 {_availableInstances.Count} 个游戏版本。");
            }
            catch (Exception ex)
            {
                if (generation != _versionGeneration) return;
                EmptyVersionText.Text = "无法读取游戏目录";
                Hint("扫描版本失败：" + ex.Message, true);
            }
            finally
            {
                if (generation == _versionGeneration)
                {
                    _scanningVersions = false;
                    RefreshButton.IsEnabled = true;
                    bool empty = VersionList.SelectedItem == null;
                    EmptyVersions.Visibility = _config.GameDirs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    if (empty)
                    {
                        _config.SelectedVersion = "";
                        VersionTitle.Text = "开始冒险";
                        VersionSub.Text = "下载游戏，或选择已有的游戏目录";
                    }
                    if (_currentPage == "instance") _instanceView.Refresh();
                    UpdateStartButton();
                }
            }
        }

        private void UpdateStartButton()
        {
            bool empty = VersionList.SelectedItem == null;
            bool scanning = empty && _scanningVersions;
            StartButton.IsEnabled = _launching ? !_launchCancellation.IsCancellationRequested
                : !_changingInstance && !scanning && (empty || !_detectingJava);
            StartText.Text = _launching ? (_launchCancellation.IsCancellationRequested ? "停止中…" : "停止") : scanning ? "查找版本…" : empty ? "下载游戏"
                : _detectingJava ? "检测 Java…" : _instances.Count > 0 ? "多开游戏" : "启动游戏";
            StartIcon.Data = _launching ? Geometry.Parse("M 0,0 H 16 V 16 H 0 Z")
                : (Geometry)FindResource(empty ? "DownloadIcon" : "PlayIcon");
            StartIcon.Fill = empty && !_launching ? null : Brushes.White;
            StartIcon.Stroke = empty ? Brushes.White : null;
            StartIcon.StrokeThickness = empty ? 1.8 : 0;
            CheckButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            Hint("正在刷新游戏版本…");
            _ = ScanVersionsAsync(true);
        }

        /// <summary>启动前完整性检查：缺库 / 缺 assets / 缺 jar 就提示并补下。</summary>
        private void CheckIntegrity_Click(object sender, RoutedEventArgs e)
        {
            if (!(VersionList.SelectedItem is GameVersion version))
            {
                Hint("请先选择游戏版本。", true);
                return;
            }
            if (CheckButton == null || !CheckButton.IsEnabled || _changingInstance || _launching) return;

            CheckButton.IsEnabled = false;
            Hint("正在检查 " + version.Id + " 的完整性…");

            string mcDir = _config.GameDir;
            Task.Run(() =>
            {
                IntegrityReport report;
                VersionState state;
                string detail;
                try
                {
                    report = VersionIntegrity.Check(mcDir, version.Id);
                    state = VersionIntegrity.CheckUpdate(mcDir, version.Id, out detail);
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() =>
                    {
                        CheckButton.IsEnabled = true;
                        Hint("检查失败：" + ex.Message, true);
                    });
                    return;
                }

                Dispatcher.Invoke(() =>
                {
                    CheckButton.IsEnabled = true;
                    string update = state == VersionState.Current ? "官方一致"
                        : state == VersionState.Outdated ? "需要重装（" + detail + "）"
                        : "不参与比对（" + detail + "）";
                    Hint($"{version.Id}：{report.Summary}；版本比对：{update}", !report.Ok);

                    if (report.Ok)
                        return;

                    if (!Views.ConfirmWindow.Ask(this, "补齐游戏文件",
                        version.Id + "\n" + report.Summary + "\n\n只下载缺失的文件，保留已有文件。", "补齐文件")) return;

                    Hint("开始补齐缺失文件…");
                    Task.Run(() =>
                    {
                        try
                        {
                            int count = VersionIntegrity.RepairAsync(report, m => Hint(m),
                                (p, t) => Hint(string.Format("{0:0}% {1}", p, t)), CancellationToken.None)
                                .GetAwaiter().GetResult();
                            Dispatcher.Invoke(() => Hint($"补齐完成：{count}/{report.Jobs.Count} 个文件。"));
                        }
                        catch (Exception ex)
                        {
                            Dispatcher.Invoke(() => Hint("补齐失败：" + ex.Message, true));
                        }
                    });
                });
            });
        }

        private void VersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!(VersionList.SelectedItem is GameVersion version)) return;

            if (version.RootGroup != null) version.RootGroup.IsExpanded = true;
            _config.GameDir = version.Root;
            _config.SelectedVersion = version.Id;
            VersionTitle.Text = version.DisplayName;
            VersionTitle.FontSize = version.DisplayName.Length > 23 ? 21 : version.DisplayName.Length > 15 ? 25 : 29;
            VersionSub.Text = version.SubText;
            if (!_scanningVersions) _config.Save();
            if (_currentPage == "instance") _instanceView.Refresh();
            if (!_scanningVersions) Motion.Enter(VersionTitle);
            AutoSelectJava(version);
            UpdateLaunchInfo();
            UpdateStartButton();
        }

        // ---------------------------------------------------------------- Java

        private async void DetectJava()
        {
            int generation = ++_javaGeneration;
            string folder = _config.GameDir;
            string previous = (JavaCombo.SelectedItem as JavaEntry)?.Path ?? _config.JavaPath;
            bool rescan = _detectingJava;
            _detectingJava = true;
            DetectButton.IsEnabled = JavaCombo.IsEnabled = false;
            DetectButton.Content = "检测中…";
            UpdateStartButton();
            UpdateLaunchInfo();
            try
            {
                if (rescan)
                {
                    // 快速切换目录时合并重复的 java -version 探测。
                    await Task.Delay(150);
                    if (generation != _javaGeneration) return;
                }
                var list = await Task.Run(() => JavaFinder.FindAll(folder));
                if (generation != _javaGeneration) return;
                if (!_config.AutoJava && File.Exists(previous) &&
                    !list.Any(java => string.Equals(java.Path, previous, StringComparison.OrdinalIgnoreCase)))
                    list.Insert(0, new JavaEntry { Path = previous, Version = "手动指定" });
                JavaCombo.ItemsSource = list;
                if (list.Count == 0)
                {
                    Hint("未检测到 Java。可在下载中心安装，或在设置中手动指定。");
                    return;
                }

                var match = list.FirstOrDefault(j => string.Equals(j.Path, previous, StringComparison.OrdinalIgnoreCase));
                JavaCombo.SelectedItem = match ?? list[0];
                AutoSelectJava(VersionList.SelectedItem as GameVersion);
            }
            catch (Exception ex)
            {
                if (generation == _javaGeneration) Hint("检测 Java 出错：" + ex.Message, true);
            }
            finally
            {
                if (generation == _javaGeneration) EndJavaDetection();
            }
        }

        private void EndJavaDetection()
        {
            _detectingJava = false;
            DetectButton.IsEnabled = JavaCombo.IsEnabled = true;
            DetectButton.Content = "重新检测";
            UpdateStartButton();
            UpdateLaunchInfo();
        }

        private void Java_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_detectingJava && _configApplied)
            {
                if (!_config.AutoJava && JavaCombo.SelectedItem is JavaEntry selected)
                {
                    _config.JavaPath = selected.Path;
                    _config.Save();
                }
                UpdateLaunchInfo();
            }
        }

        private void AutoJava_Changed(object sender, RoutedEventArgs e)
        {
            if (!_configApplied) return;
            _config.AutoJava = AutoJavaBox.IsChecked == true;
            AutoSelectJava(VersionList.SelectedItem as GameVersion);
            SaveConfig();
        }

        /// <summary>按版本要求的 Java 大版本挑一个最接近的。</summary>
        private string PickGameJava(int required)
        {
            var choice = JavaCombo.SelectedItem as JavaEntry;
            if (_config.AutoJava && JavaCombo.ItemsSource is List<JavaEntry> list)
                return JdkInstaller.Choose(list, required, out _)?.Path ?? choice?.Path;
            return choice?.Path;
        }

        private void AutoSelectJava(GameVersion version)
        {
            if (!_config.AutoJava || !(JavaCombo.ItemsSource is List<JavaEntry> list) || list.Count == 0) return;
            int required = version?.JavaMajor ?? 0;
            JavaEntry pick = null;
            if (required > 0)
                pick = list.FirstOrDefault(j => j.Major == required)
                       ?? list.Where(j => j.Major >= required).OrderBy(j => j.Major).FirstOrDefault();
            pick = pick ?? list[0];
            if (!ReferenceEquals(JavaCombo.SelectedItem, pick)) JavaCombo.SelectedItem = pick;
        }

        private void DetectJava_Click(object sender, RoutedEventArgs e)
        {
            DetectJava();
        }

        private void BrowseJava_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new WinForms.OpenFileDialog
            {
                Title = "选择 javaw.exe",
                Filter = "Java 可执行文件|javaw.exe;java.exe|所有文件|*.*"
            };
            if (dialog.ShowDialog() != WinForms.DialogResult.OK) return;

            ++_javaGeneration; // 手动选择的结果优先于仍在进行的自动探测。
            _config.AutoJava = false;
            AutoJavaBox.IsChecked = false;
            var entry = new JavaEntry { Path = dialog.FileName, Version = "手动指定" };
            var list = JavaCombo.Items.OfType<JavaEntry>()
                .Where(j => !string.Equals(j.Path, entry.Path, StringComparison.OrdinalIgnoreCase)).ToList();
            list.Insert(0, entry);
            JavaCombo.ItemsSource = list;
            JavaCombo.SelectedIndex = 0;
            EndJavaDetection();
            SaveConfig();
            Hint("已手动指定 Java：" + dialog.FileName);
        }

        // ---------------------------------------------------------------- 目录

        private void HomeLaunchPane_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (HomeBanner != null)
                HomeBanner.Height = Math.Max(205, Math.Min(e.NewSize.Width - 4,
                    Math.Min(e.NewSize.Height * 0.54, e.NewSize.Height - 267)));
        }

        private void RecordInstalledIsolation(string root, string id, bool isolation)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => RecordInstalledIsolation(root, id, isolation));
                return;
            }

            string key = Path.Combine(root, "versions", id);
            var previous = _config.ForInstance(root, id);
            if (previous?.Isolation != null) return;
            var settings = previous?.Copy() ?? new InstancePreferences();
            settings.Isolation = isolation;
            _config.InstanceOverrides[key] = settings;
            if (_config.TrySave()) return;
            if (previous == null) _config.InstanceOverrides.Remove(key);
            else _config.InstanceOverrides[key] = previous;
            Hint("版本已安装，但无法保存隔离设置。", true);
        }

        private void AddGameDir_Click(object sender, RoutedEventArgs e)
        {
            string selected;
            try
            {
                selected = Views.FolderPicker.Show(this, "选择 Minecraft 文件夹");
            }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                Hint("无法打开文件夹选择窗口：" + ex.Message, true);
                return;
            }
            if (selected == null) return;
            AddGameRoot(selected);
        }

        private void AddGameRoot(string selectedPath)
        {
            string path = Path.GetFullPath(selectedPath);
            if (!Directory.Exists(path))
            {
                Hint("选择的游戏目录已不存在。", true);
                return;
            }
            var existing = _config.GameDirs.FirstOrDefault(d => string.Equals(
                d.Path.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.IsExpanded = true;
                RefreshVersions();
                Hint("此目录已在列表中。");
                return;
            }
            bool builtIn = string.Equals(path, Config.PrimaryGameDir, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, Config.DefaultGameDir(), StringComparison.OrdinalIgnoreCase);
            var entry = new GameDirEntry { Name = Path.GetFileName(path.TrimEnd('\\', '/')), Path = path, IsBuiltIn = builtIn };
            if (string.IsNullOrEmpty(entry.Name)) entry.Name = "自定义";
            var hidden = _config.RemovedBuiltInGameDirs.FirstOrDefault(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (hidden != null) _config.RemovedBuiltInGameDirs.Remove(hidden);
            string currentRoot = _config.GameDir;
            _config.GameDirs.Add(entry);
            if (string.IsNullOrEmpty(currentRoot)) _config.GameDir = path;
            if (!_config.TrySave())
            {
                _config.GameDir = currentRoot;
                _config.GameDirs.Remove(entry);
                if (hidden != null) _config.RemovedBuiltInGameDirs.Add(hidden);
                Hint("无法保存游戏目录。", true);
                return;
            }
            _downloadView.FillTargetDirs();
            RefreshVersions();
            Hint("已添加游戏目录：" + entry.Path);
        }

        private void OpenRoot_Click(object sender, RoutedEventArgs e)
            => OpenDirectory(((sender as FrameworkElement)?.Tag as GameDirEntry)?.Path);

        private void RemoveRoot_Click(object sender, RoutedEventArgs e)
            => RemoveGameRoot((sender as FrameworkElement)?.Tag as GameDirEntry);

        private void RenameRoot_Click(object sender, RoutedEventArgs e)
        {
            var entry = (sender as FrameworkElement)?.Tag as GameDirEntry;
            if (entry == null) return;
            string name = Views.ConfirmWindow.AskName(this, "更改游戏目录名称", entry.Path, entry.Name);
            if (string.IsNullOrWhiteSpace(name) || name == entry.Name) return;
            string previous = entry.Name;
            entry.Name = name;
            if (!_config.TrySave())
            {
                entry.Name = previous;
                Hint("无法保存目录名称。", true);
                return;
            }
            _downloadView.FillTargetDirs();
            RefreshVersions();
        }

        private void RemoveGameRoot(GameDirEntry entry)
        {
            if (entry == null) return;
            int index = _config.GameDirs.IndexOf(entry);
            if (index < 0) return;
            string previousRoot = _config.GameDir;
            _config.GameDirs.RemoveAt(index);
            if (entry.IsBuiltIn) _config.RemovedBuiltInGameDirs.Add(entry.Path);
            if (string.Equals(previousRoot, entry.Path, StringComparison.OrdinalIgnoreCase))
                _config.GameDir = _config.GameDirs.FirstOrDefault()?.Path ?? "";
            if (!_config.TrySave())
            {
                _config.GameDirs.Insert(index, entry);
                if (entry.IsBuiltIn) _config.RemovedBuiltInGameDirs.Remove(entry.Path);
                _config.GameDir = previousRoot;
                Hint("无法移除游戏目录。", true);
                return;
            }
            Hint("已从列表移除「" + entry.Name + "」。");
            _downloadView.FillTargetDirs();
            RefreshVersions();
        }

        private void OpenGameDir_Click(object sender, RoutedEventArgs e)
            => OpenDirectory(SelectedInstance == null ? _config.GameDir : InstanceFolder(SelectedInstance));

        private string InstanceFolder(GameVersion version) => InstanceExporter.InstanceDir(version.Root, version.Id,
            _config.IsolateInstance(version));

        private static bool IsImportFile(string path) => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

        private void Files_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop, false)) return;
            e.Handled = true;
            e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0
                && e.Data.GetData(DataFormats.FileDrop, false) is string[] paths && paths.Any(IsImportFile)
                && !InstallationInProgress && !_changingInstance
                ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private void Files_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop, false)) return;
            e.Handled = true;
            if (e.Data.GetData(DataFormats.FileDrop, false) is string[] paths)
                QueueLocalImports(paths);
        }

        private void ImportLocalFiles_Click(object sender, RoutedEventArgs e)
        {
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择要安装的文件",
                Filter = "Minecraft 文件|*.jar;*.zip|模组|*.jar|ZIP 压缩包|*.zip",
                Multiselect = true
            };
            if (picker.ShowDialog(this) == true) QueueLocalImports(picker.FileNames);
        }

        private void QueueLocalImports(IEnumerable<string> paths)
        {
            if (InstallationInProgress || _changingInstance || _launching)
            {
                Hint("请等待当前的安装或实例操作结束。", true);
                return;
            }

            var selected = SelectedInstance;
            string instanceDir = selected == null ? null : InstanceFolder(selected);
            string gameDir = selected?.Root ?? _config.GameDir;
            var items = new List<(string Path, string Category, string Target)>();
            var worlds = new List<InstanceResources.Entry>();
            try { worlds = InstanceResources.Worlds(instanceDir); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            bool missingInstance = false;
            foreach (string path in paths.Where(IsImportFile).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                {
                    if (instanceDir == null) missingInstance = true;
                    else items.Add((path, "mod", instanceDir));
                    continue;
                }

                string category = Views.ConfirmWindow.AskArchiveType(this, Path.GetFileName(path),
                    selected?.DisplayName, gameDir, worlds, out var world);
                if (category == null) continue;
                string target = category == "modpack" ? gameDir : InstanceResources.DirectoryFor(instanceDir, category, world);
                if (target == null)
                {
                    Hint("目标存档已不存在，无法安装：" + Path.GetFileName(path), true);
                    continue;
                }
                items.Add((path, category, target));
            }

            if (missingInstance) Hint("请先在主页选择要安装模组的实例。", true);
            if (items.Count == 0) return;
            if (items.Any(item => item.Category == "modpack")) ShowPage("download");
            _downloadView.InstallLocalFiles(items);
        }

        private void OpenInstance_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is GameVersion version) OpenDirectory(InstanceFolder(version));
        }

        private void ModifyInstance_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is GameVersion version)) return;
            VersionList.SelectedItem = version;
            ShowPage("instance");
            _instanceView.ShowModify();
        }

        private async void RemoveInstance_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is GameVersion version) || _changingInstance || _launching || !CheckButton.IsEnabled) return;
            if (InstallationInProgress)
            {
                Hint("请等待下载中心的安装结束再移除实例。", true);
                return;
            }
            if (!Views.ConfirmWindow.Ask(this, "移除实例", "将 " + version.DisplayName +
                " 的版本文件夹移到回收站？该文件夹中的独立存档和模组也会一起移动。", "移到回收站", true)) return;
            if (HasRunningInstance(version))
            {
                Hint("请先退出正在运行的实例。", true);
                return;
            }
            _changingInstance = true;
            UpdateStartButton();
            try
            {
                await Task.Run(() =>
                {
                    EnsureInstanceCanChange(version);
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(version.DirPath,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                });
                _config.InstanceOverrides.Remove(version.DirPath);
                _config.Save();
                await ScanVersionsAsync(false);
                Hint("已移除实例 " + version.DisplayName + "。");
            }
            catch (Exception ex) { Hint("无法移除实例：" + ex.Message, true); }
            finally
            {
                _changingInstance = false;
                UpdateStartButton();
            }
        }

        private async Task ReplaceInstanceLoaderAsync(GameVersion version, LoaderKind kind, string loaderVersion,
            Action<string> status, CancellationToken token)
        {
            if (_changingInstance || _launching || !CheckButton.IsEnabled || InstallationInProgress)
                throw new InvalidOperationException("请等待当前实例操作结束。");

            if (HasRunningInstance(version)) throw new InvalidOperationException("请先退出正在运行的实例。");
            _changingInstance = true;
            bool isolation = _config.IsolateInstance(version);
            var preferences = _config.ForInstance(version.Root, version.Id);
            var javaEntries = JavaCombo.Items.OfType<JavaEntry>().ToList();
            string javaPath = preferences?.JavaPath;
            string defaultJava = (JavaCombo.SelectedItem as JavaEntry)?.Path;
            UpdateStartButton();
            try
            {
                await Task.Run(async () =>
                {
                    EnsureInstanceCanChange(version);
                    var remote = MergedInstaller.FindBaseVersion(version);
                    if (kind == LoaderKind.Forge || kind == LoaderKind.NeoForge)
                    {
                        int major = version.JavaMajor ?? JdkInstaller.RequiredMajor(remote.Id);
                        if (string.IsNullOrEmpty(javaPath))
                            javaPath = javaEntries.FirstOrDefault(j => j.Major == major)?.Path ?? defaultJava;
                        if (!File.Exists(javaPath))
                            throw new InvalidOperationException("请先在设置中选择可用的 Java。");
                    }
                    await MergedInstaller.ReplaceLoaderAsync(version, remote, kind, loaderVersion, javaPath, status, token);
                }, token);
                bool defaultIsolation = _config.ShouldIsolateNew(kind != LoaderKind.None,
                    GameVersion.IsPreview(version.Type, version.MinecraftVersion));
                if (isolation != defaultIsolation) RecordInstalledIsolation(version.Root, version.Id, isolation);
                await ScanVersionsAsync(false);
            }
            finally
            {
                _changingInstance = false;
                UpdateStartButton();
            }
        }

        private bool HasRunningInstance(GameVersion version) => _instances.Snapshot().Any(instance =>
            string.Equals(instance.VersionId, version.Id, StringComparison.OrdinalIgnoreCase) &&
            (instance.Root == null || string.Equals(instance.Root, version.Root, StringComparison.OrdinalIgnoreCase)) &&
            MultiInstance.IsAlive(instance.Pid));

        private static void EnsureInstanceCanChange(GameVersion version)
        {
            if (MultiInstance.Discover().Any(i => string.Equals(i.VersionId, version.Id, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("请先退出正在运行的实例。");
            if (GameVersion.Scan(version.Root).Any(v => v.Id != version.Id &&
                string.Equals(v.InheritsFrom, version.Id, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("此版本被其他实例继承，请先处理依赖它的实例。");
        }

        private void OpenDirectory(string dir)
        {
            if (!Directory.Exists(dir))
            {
                Hint("目录不存在：" + dir, true);
                return;
            }
            Process.Start("explorer.exe", "\"" + dir + "\"");
        }

        private bool SaveInstancePreferences(GameVersion version, InstancePreferences preferences)
        {
            string key = Path.Combine(version.Root, "versions", version.Id);
            var previous = _config.ForInstance(version.Root, version.Id);
            _config.InstanceOverrides[key] = preferences;
            if (!_config.TrySave())
            {
                if (previous == null) _config.InstanceOverrides.Remove(key);
                else _config.InstanceOverrides[key] = previous;
                return false;
            }
            version.CustomName = preferences.Name;
            version.CustomIcon = preferences.Icon;
            VersionTitle.Text = version.DisplayName;
            UpdateLaunchInfo();
            return true;
        }

        // ---------------------------------------------------------------- 多开

        // WMI 枚举留在后台，实例注册表只在 UI 线程合并。启动前会另取一次最新快照。
        private async void RefreshRunningInstances()
        {
            if ((DateTime.UtcNow - _lastInstanceProbe).TotalMilliseconds < 1500) return;
            int generation = ++_probeGeneration;
            _lastInstanceProbe = DateTime.UtcNow;
            try
            {
                var found = await Task.Run(() => MultiInstance.Discover());
                if (generation != _probeGeneration) return;
                _lastInstanceProbe = DateTime.UtcNow;
                int previous = _instances.Count;
                if (MultiInstance.Sync(_instances, found) != previous)
                {
                    UpdateStartButton();
                    UpdateLaunchInfo();
                }
            }
            catch (Exception ex)
            {
                if (generation == _probeGeneration) Hint("枚举运行中实例失败：" + ex.Message, true);
            }
        }

        private string TierText(InstancePreferences preferences)
        {
            if (preferences?.MemoryMb != null) return "手动";
            if (!string.IsNullOrEmpty(preferences?.MemoryTierName))
                return MemoryTuner.Name(MemoryTuner.Parse(preferences.MemoryTierName));
            return _config.AutoMemory ? MemoryTuner.Name(MemoryTuner.Parse(_config.MemoryTierName)) : "手动";
        }

        private int PlannedMemory(InstancePreferences preferences, int free, int total)
        {
            if (preferences?.MemoryMb is int manual) return manual;
            string tier = preferences?.MemoryTierName;
            if (_config.AutoMemory || !string.IsNullOrEmpty(tier))
                return MemoryTuner.Preview(_config, free, total, string.IsNullOrEmpty(tier) ? null : tier).XmxMb;
            return Math.Max(512, _config.MaxMemoryMb);
        }

        private void OnGameExited(int pid, int code)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnGameExited(pid, code)));
                return;
            }
            if (pid > 0) _instances.RemovePid(pid);
            if (_hiddenForGamePid != 0 && _hiddenForGamePid == pid)
            {
                _hiddenForGamePid = 0;
                if (_closeWhenHiddenGameExits)
                {
                    Close();
                    return;
                }
                Show();
            }
            ++_probeGeneration;
            UpdateStartButton();
            UpdateLaunchInfo();
            if (_cancelledGamePid == pid)
            {
                _cancelledGamePid = 0;
                Hint("已停止启动。");
                return;
            }
            Hint(code == 0 ? "一个实例已正常退出。" : "一个实例退出了，退出码 " + code, code != 0);
        }

        /// <summary>调试：不启动游戏，只把多开提醒对话框渲染成 PNG（--shot-multi=路径）。</summary>
        private void RenderMultiShot(string path)
        {
            Views.MultiWarnWindow dialog = null;
            try
            {
                var now = DateTime.Now;
                var fake = new List<RunningInstance>
                {
                    new RunningInstance { Pid = 4120, VersionId = "1.21.1-Fabric", StartTime = now.AddMinutes(-23), XmxMb = 3072 },
                    new RunningInstance { Pid = 6028, VersionId = "1.20.1-Forge", StartTime = now.AddMinutes(-7), XmxMb = 2048 }
                };
                SharePlan share = MultiInstance.Share(2048, fake.Count);
                dialog = new Views.MultiWarnWindow(true, fake, share.Floored, share, TierText(null))
                {
                    Owner = this,
                    ShowActivated = false
                };
                dialog.Show();
                dialog.UpdateLayout();
                dialog.RenderTo(path);
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
            }
            finally
            {
                if (dialog != null)
                {
                    try { dialog.Close(); } catch { }
                }
            }
        }

        // ---------------------------------------------------------------- 启动

        private async void StartButton_Click(object sender, RoutedEventArgs e)
        {
            if (_launching)
            {
                _launchCancellation.Cancel();
                SetLaunchStage("退出中");
                UpdateStartButton();
                return;
            }
            if (_changingInstance || (_scanningVersions && SelectedInstance == null)) return;
            var version = SelectedInstance;
            if (version == null)
            {
                DownloadGame_Click(sender, e);
                return;
            }

            var preferences = _config.ForInstance(version.Root, version.Id);
            var java = JavaCombo.SelectedItem as JavaEntry;
            string instanceJava = preferences?.JavaPath;
            if (java == null && string.IsNullOrEmpty(instanceJava))
            {
                OpenSettings_Click(sender, e);
                Hint("请重新检测 Java 或手动指定 Java 路径。", true);
                return;
            }
            if (!Directory.Exists(version.Root))
            {
                Hint("游戏目录不存在：" + version.Root, true);
                return;
            }

            _config.LastLaunchGameDir = version.Root;
            SaveConfig();
            _launching = true;
            _launchVersion = version;
            _launchCancellation = new CancellationTokenSource();
            var token = _launchCancellation.Token;
            UpdateStartButton();
            SetLaunchStage("启动中 · 准备运行环境");
            int launcherWidth = (int)ActualWidth;
            int launcherHeight = (int)ActualHeight;
            int visibility = preferences?.LauncherVisibility ?? _config.LauncherVisibility;
            var account = (GuestModeBox.IsChecked == true ? _guestAccount : CurrentAccount)?.Clone();
            Process process = null;
            try
            {
                if (!string.IsNullOrEmpty(instanceJava))
                {
                    java = await Task.Run(() =>
                    {
                        if (!File.Exists(instanceJava)) throw new FileNotFoundException("实例指定的 Java 已不存在：" + instanceJava);
                        string javaVersion = JavaFinder.ProbeVersion(instanceJava, out int major);
                        return new JavaEntry { Path = instanceJava, Version = javaVersion, Major = major };
                    });
                }
                token.ThrowIfCancellationRequested();
                if (account?.Type == AccountType.Microsoft && account.IsExpired(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                    && !string.IsNullOrEmpty(account.RefreshToken))
                {
                    SetLaunchStage("启动中 · 账号登录");
                    var refreshed = await MicrosoftAuth.RefreshAsync(account.Clone(), _config.MicrosoftClientId, AppLog.Info, token);
                    token.ThrowIfCancellationRequested();
                    int index = _config.Accounts.FindIndex(a => a.Id == refreshed.Id);
                    if (index >= 0)
                    {
                        var previous = _config.Accounts[index];
                        refreshed.LocalSkinId = previous.LocalSkinId;
                        refreshed.SlimSkin = previous.SlimSkin;
                        refreshed.ProfileSkinPng = previous.ProfileSkinPng;
                        refreshed.ProfileSkinSlim = previous.ProfileSkinSlim;
                        _config.Accounts[index] = refreshed;
                        _config.Save();
                        _accountView.Refresh();
                    }
                    account = refreshed;
                }

                SetLaunchStage("启动中 · 分配内存");
                int singleXmx = await Task.Run(() =>
                {
                    if (preferences?.OptimizeMemory ?? _config.OptimizeMemory) MemoryCleaner.ReleaseWorkingSets(null);
                    MemoryCleaner.GetMemoryMb(out int total, out int free);
                    return PlannedMemory(preferences, free, total);
                }, token);
                var runningNow = await Task.Run(() => MultiInstance.Discover(), token);
                token.ThrowIfCancellationRequested();
                ++_probeGeneration;
                _lastInstanceProbe = DateTime.UtcNow;
                MultiInstance.Sync(_instances, runningNow);
                int running = _instances.Count;
                var share = MultiInstance.Share(singleXmx, running);
                bool warn = _multiState.ShouldWarn(preferences?.MultiWarn ?? _config.MultiWarn, running);
                if (warn || share.Floored)
                {
                    var dialog = new Views.MultiWarnWindow(warn, _instances.Snapshot(), share.Floored, share,
                        TierText(preferences)) { Owner = this };
                    if (dialog.ShowDialog() != true) return;
                    if (dialog.DontRemindThisSession) _multiState.SuppressedThisSession = true;
                }

                SetLaunchStage("启动中 · 组装启动参数");
                _launchMemoryMb = share.XmxMb;
                UpdateLaunchInfo();
                var plan = await Task.Run(() =>
                {
                    return Launcher.Build(_config, version, java.Path, account, AppLog.Info, share.XmxMb,
                        java.Major, preferences?.GcTuning ?? _config.GcTuning, false, launcherWidth, launcherHeight);
                }, token);
                token.ThrowIfCancellationRequested();
                int xmxUsed = MultiInstance.ParseXmx(plan.Args.LastOrDefault(arg => arg.StartsWith("-Xmx", StringComparison.OrdinalIgnoreCase)));
                _launchMemoryMb = xmxUsed > 0 ? xmxUsed : share.XmxMb;
                UpdateLaunchInfo();
                SetLaunchStage("启动中 · 启动进程");
                process = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    Launcher.AttachOfflineSkin(plan, account, AppLog.Info);
                    if (token.IsCancellationRequested)
                    {
                        plan.OfflineSkin?.Dispose();
                        token.ThrowIfCancellationRequested();
                    }
                    return Launcher.Start(plan, AppLog.Info, OnGameExited);
                }, token);
                int startedId = process.Id;
                _multiState.OnLaunched();
                int priority = preferences?.GamePriority ?? _config.GamePriority;
                if (priority != 0 && !process.HasExited)
                {
                    try { process.PriorityClass = priority == 1 ? ProcessPriorityClass.AboveNormal : ProcessPriorityClass.BelowNormal; }
                    catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
                    {
                        AppLog.Warn("设置游戏优先级失败：" + ex.Message);
                    }
                }
                if (!token.IsCancellationRequested) SetLaunchStage("启动中 · 等待游戏窗口出现");
                while (!process.HasExited)
                {
                    token.ThrowIfCancellationRequested();
                    process.Refresh();
                    if (!process.HasExited && process.MainWindowHandle != IntPtr.Zero) break;
                    await Task.Delay(350, token);
                }
                token.ThrowIfCancellationRequested();
                if (process.HasExited) return;
                _instances.Add(new RunningInstance
                {
                    Pid = startedId, VersionId = version.Id, Root = version.Root, StartTime = DateTime.Now, XmxMb = _launchMemoryMb
                });
                if (visibility == 1) WindowState = WindowState.Minimized;
                if (visibility == 4 && plan.OfflineSkin == null)
                {
                    Close();
                    return;
                }
                if (visibility >= 2)
                {
                    _hiddenForGamePid = startedId;
                    _closeWhenHiddenGameExits = visibility >= 3;
                    Hide();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (process != null)
                {
                    try
                    {
                        if (!process.HasExited) _cancelledGamePid = process.Id;
                        await Task.Run(() =>
                        {
                            if (process.HasExited) return;
                            process.Kill();
                            process.WaitForExit();
                        });
                    }
                    catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
                    {
                        if (!process.HasExited) Hint("无法停止游戏进程：" + ex.Message, true);
                    }
                }
            }
            catch (Exception ex) { Hint("启动失败：" + ex.Message, true); }
            finally
            {
                _launching = false;
                _launchStage = null;
                _launchVersion = null;
                _launchMemoryMb = 0;
                _launchCancellation.Dispose();
                _launchCancellation = null;
                UpdateStartButton();
                UpdateLaunchInfo();
            }
        }

        private void SetLaunchStage(string stage)
        {
            _launchStage = stage;
            UpdateLaunchStatus();
        }

        private void UpdateLaunchStatus()
        {
            int running = _instances.Count;
            StatusText.Text = _launchStage ?? (running > 1 ? "多开 · " + running + " 个实例"
                : running == 1 ? "就绪 · 游戏运行中" : "就绪");
            StatusText.ToolTip = running > 0 ? string.Join("、", _instances.Snapshot().Select(i => i.Describe())) : null;
            HintDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, _launching || running > 1 ? "AccentBrush" : "SuccessBrush");
        }

        // ---------------------------------------------------------------- 杂项

        private void MemorySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (MemoryText != null) MemoryText.Text = (int)e.NewValue + " MB";
            if (!_configApplied) return;
            _config.MaxMemoryMb = (int)e.NewValue;
            UpdateLaunchInfo();
        }

        private void UpdateLaunchInfo()
        {
            if (!_configApplied) return;
            var java = JavaCombo?.SelectedItem as JavaEntry;

            MemoryCleaner.GetMemoryMb(out int totalMb, out int freeMb);
            var selected = SelectedInstance;
            var preferences = _config.ForInstance(selected?.Root, selected?.Id);
            RefreshRunningInstances();
            int running = _instances.Count;
            int memory = PlannedMemory(preferences, freeMb, totalMb);
            var share = MultiInstance.Share(memory, running);
            int shown = share.XmxMb;
            string tag = running > 0 ? "下次启动 · 多开 " + share.Slots + " 份" : TierText(preferences);
            var lastRun = selected == null ? null : _instances.Snapshot().LastOrDefault(i =>
                i.XmxMb > 0 && string.Equals(i.VersionId, selected.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(i.Root, selected.Root, StringComparison.OrdinalIgnoreCase));
            if (lastRun != null)
            {
                shown = lastRun.XmxMb;
                tag = "运行中 · 下次 " + share.XmxMb.ToString("N0") + " MB";
            }
            if (selected != null && _launchMemoryMb > 0 &&
                string.Equals(_launchVersion?.DirPath, selected.DirPath, StringComparison.OrdinalIgnoreCase))
            {
                shown = _launchMemoryMb;
                tag = "本次启动";
            }
            string instanceJava = preferences?.JavaPath;
            if (_config.AutoMemory)
                MemoryText.Text = MultiInstance.Share(PlannedMemory(null, freeMb, totalMb), running).XmxMb.ToString("N0") + " MB";
            JavaInfo.Text = !string.IsNullOrEmpty(instanceJava) ? "实例指定" : _detectingJava ? "检测中…" : java == null ? "未检测到" : java.Version;
            JavaInfo.ToolTip = string.IsNullOrEmpty(instanceJava) ? java?.Display : instanceJava;
            MemoryInfo.Text = shown.ToString("N0") + " MB";
            MemoryInfo.ToolTip = tag;
            MemoryBar.Maximum = Math.Max(1, totalMb);
            MemoryBar.Value = shown;
            MemoryBar.Visibility = totalMb > 0 ? Visibility.Visible : Visibility.Collapsed;
            MemoryNote.Text = tag + (totalMb > 0 ? "    /    物理内存 " + (totalMb / 1024.0).ToString("0.#") + " GB" : "");
            string folder = selected == null ? _config.GameDir ?? "" : InstanceFolder(selected);
            GameDirInfo.Text = string.Equals(folder, Config.PrimaryGameDir, StringComparison.OrdinalIgnoreCase)
                ? "主目录 · .minecraft"
                : folder.Length > 22 ? "…\\" + Path.GetFileName(folder.TrimEnd('\\', '/')) : folder;
            GameDirInfo.ToolTip = folder;
            IsolationInfo.Text = SelectedIsolation ? "已开启" : "已关闭";
            IsolationInfo.SetResourceReference(TextBlock.ForegroundProperty, SelectedIsolation ? "SuccessBrush" : "SubBrush");
            UpdateLaunchStatus();
        }
    }
}
