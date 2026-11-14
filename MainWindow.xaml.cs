using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using XCraft.Core;
using WinForms = System.Windows.Forms;

namespace XCraft
{
    public partial class MainWindow : Window
    {
        private readonly Config _config = Config.Load();
        private readonly DispatcherTimer _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        private readonly Views.DownloadView _downloadView;
        private readonly Views.InstanceView _instanceView;
        private readonly InstanceRegistry _instances = new InstanceRegistry();
        private readonly MultiLaunchState _multiState = new MultiLaunchState();
        private DateTime _lastInstanceProbe = DateTime.MinValue;
        private List<ProcCommandLine> _lastProbed = new List<ProcCommandLine>();
        private string _lastProbeError;

        /// <summary>参数栏/启动/多开提醒共用的一份内存结论（唯一入口 MemoryDisplay）。</summary>
        private MemoryDisplayResult _display;
        private bool _suppressAccountEvent;
        private bool _suppressGameDirEvent;
        private bool _suppressMemoryEvent;
        private bool _suppressMirrorEvent;
        private bool _benchRunning;
        private bool _suppressNavEvent;
        private string _currentPage = "home";
        private bool _configApplied;
        private double _shotDelaySeconds = 8;

        public MainWindow()
        {
            InitializeComponent();

            TaskProgress.Shared.Changed += OnTaskProgress;
            Loaded += (s, e) => AppLog.Prune(14);

            _downloadView = new Views.DownloadView
            {
                GameDirProvider = () => _config.GameDir,
                GameDirsProvider = () => _config.GameDirs,
                CurseForgeKeyProvider = () => _config.CurseForgeApiKey,
                JavaPathProvider = () => (JavaCombo.SelectedItem as JavaEntry)?.Path,
                IsolationProvider = () => _config.VersionIsolation,
                SelectedVersionProvider = () => (VersionList.SelectedItem as GameVersion)?.Id ?? _config.SelectedVersion,
                Report = (message, isError) => Hint(message, isError),
                OnInstalled = RefreshVersions
            };
            DownloadHost.Content = _downloadView;

            _instanceView = new Views.InstanceView
            {
                GameDirProvider = () => _config.GameDir,
                VersionIdProvider = () => (VersionList.SelectedItem as GameVersion)?.Id ?? _config.SelectedVersion,
                IsolationProvider = () => _config.VersionIsolation,
                GameVersionProvider = () =>
                {
                    string loaderVersion;
                    string gameVersion;
                    InstanceExporter.DescribeLoader(_config.GameDir ?? "",
                        (VersionList.SelectedItem as GameVersion)?.Id ?? _config.SelectedVersion, out loaderVersion,
                        out gameVersion);
                    return gameVersion ?? (VersionList.SelectedItem as GameVersion)?.Id;
                },
                Report = (message, isError) => Hint(message, isError),
                CurseForgeKeyProvider = () => _config.CurseForgeApiKey,
                JavaPathProvider = () => (JavaCombo?.SelectedItem as JavaEntry)?.Path,
                OnJavaChanged = () => DetectJava()
            };
            InstanceHost.Content = _instanceView;

            _hintTimer.Tick += (s, e) =>
            {
                _hintTimer.Stop();
                SetHint("就绪");
            };
            Loaded += OnLoaded;
            // 切回窗口时重算一次：游戏可能在窗口失焦期间起来了 / 退出了
            Activated += (s, e) =>
            {
                // 兜底：无边框窗被最小化后再被激活（任务栏点一下），先真的还原回来
                if (WindowState == WindowState.Minimized)
                {
                    WindowState = WindowState.Normal;
                    Activate();
                }
                if (!_configApplied) return;
                RefreshMultiState(true);
                UpdateLaunchInfo();
            };
            Closing += (s, e) => SaveConfig();
        }

        private Account CurrentAccount => _config.SelectedAccount;

        /// <summary>
        /// WindowStyle=None + WindowChrome CaptionHeight=0 让 WPF 用 WS_POPUP 建窗，
        /// 缺 WS_MINIMIZEBOX / WS_MAXIMIZEBOX / WS_SYSMENU 时最小化后任务栏点不回来。
        /// 这里补上风格位，并挂一个 WM_SYSCOMMAND 钩子接 SC_RESTORE。
        /// </summary>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var helper = new System.Windows.Interop.WindowInteropHelper(this);
            IntPtr hwnd = helper.Handle;
            int style = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_STYLE);
            style |= NativeMethods.WS_MINIMIZEBOX | NativeMethods.WS_MAXIMIZEBOX | NativeMethods.WS_SYSMENU;
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_STYLE, style);

            System.Windows.Interop.HwndSource source = System.Windows.Interop.HwndSource.FromHwnd(hwnd);
            if (source != null) source.AddHook(WndProcRestore);
        }

        private IntPtr WndProcRestore(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_SYSCOMMAND)
            {
                int cmd = wParam.ToInt32() & 0xFFF0;
                if (cmd == NativeMethods.SC_RESTORE)
                {
                    if (WindowState == WindowState.Minimized)
                    {
                        WindowState = WindowState.Normal;
                        Activate();
                        handled = true;
                    }
                }
            }
            return IntPtr.Zero;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            ApplyConfig();
            RefreshVersions();
            DetectJava();
            FillAccounts();
            UpdateLaunchInfo();
            Hint("欢迎回来，选好版本点「启动游戏」就行。");

            // 调试用：--page=download / settings / about 直接进对应页
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (arg == "--page=download") ShowPage("download");
                else if (arg == "--page=instance") ShowPage("instance");
                else if (arg == "--page=online") ShowPage("online");
                else if (arg == "--page=settings") ShowPage("settings");
                else if (arg == "--page=about") ShowPage("about");
                else if (arg == "--page=home") ShowPage("home");
                else if (arg.StartsWith("--cat=") && _downloadView != null)
                    _downloadView.SelectCategory(arg.Substring(6));
                else if (arg.StartsWith("--loader=") && _downloadView != null)
                    _downloadView.SelectLoader(arg.Substring(9));
                else if (arg.StartsWith("--detail=") && _downloadView != null)
                    _downloadView.ShowDetailProbe(arg.Substring(9));
                else if (arg.StartsWith("--search=") && _downloadView != null)
                    _downloadView.DebugSearch(arg.Substring(9));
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
                    Dispatcher.BeginInvoke(new Action(() => AddAccount_Click(this, new RoutedEventArgs())));
                else if (arg.StartsWith("--shot="))
                {
                    string shotPath = arg.Substring(7).Trim('"');
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_shotDelaySeconds) };
                    timer.Tick += (s2, e2) =>
                    {
                        timer.Stop();
                        SaveShot(shotPath);
                    };
                    timer.Start();
                }
                else if (arg.StartsWith("--shotdelay="))
                {
                    double seconds;
                    if (double.TryParse(arg.Substring(12), out seconds) && seconds > 0) _shotDelaySeconds = seconds;
                }
                else if (arg.StartsWith("--shot-multi="))
                {
                    // 只渲染多开提醒对话框，不启动任何游戏
                    string shotPath = arg.Substring(13);
                    Dispatcher.BeginInvoke(new Action(() => RenderMultiShot(shotPath)),
                        DispatcherPriority.ApplicationIdle);
                }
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
            if (!error) _hintTimer.Start();
        }

        private void SetHint(string message, bool error = false)
        {
            HintText.Text = message;
            HintText.Foreground = (Brush)FindResource(error ? "DangerBrush" : "SubBrush");
            if (error) AppLog.Warn(message);
            else AppLog.Info(message);
        }

        // ---------------------------------------------------------------- 底部进度条

        /// <summary>底部进度条跟随 TaskProgress 的全局状态：只在耗时操作时出现，空闲整条隐藏。</summary>
        private void OnTaskProgress(TaskProgressSnapshot snapshot)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<TaskProgressSnapshot>(OnTaskProgress), snapshot);
                return;
            }
            if (TaskBar == null) return;

            if (snapshot == null || !snapshot.Visible)
            {
                TaskBar.Visibility = Visibility.Collapsed;
                TaskBarProgress.IsIndeterminate = true;
                TaskBarProgress.Value = 0;
                TaskBarText.Text = "";
                return;
            }

            TaskBar.Visibility = Visibility.Visible;
            TaskBarProgress.IsIndeterminate = snapshot.Indeterminate;
            if (!snapshot.Indeterminate) TaskBarProgress.Value = snapshot.Percent;
            string text = snapshot.Text;
            if (string.IsNullOrEmpty(text)) text = snapshot.Kind ?? "";
            TaskBarText.Text = text;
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

        private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Max_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (HomePage == null) return;
            if (_suppressNavEvent) return;
            ShowPage((sender as FrameworkElement)?.Tag as string ?? "home");
        }

        /// <summary>
        /// 页面切换的唯一入口：直接改可见性，再把导航按钮状态同步过去（同步期间屏蔽事件）。
        /// 这样既不吃 RadioButton 分组重排的时序，也不怕 --page= 被后续事件覆盖。
        /// </summary>
        private void ShowPage(string tag)
        {
            if (tag == null) tag = "home";
            _currentPage = tag;

            HomePage.Visibility = tag == "home" ? Visibility.Visible : Visibility.Collapsed;
            DownloadHost.Visibility = tag == "download" ? Visibility.Visible : Visibility.Collapsed;
            if (InstanceHost != null)
                InstanceHost.Visibility = tag == "instance" ? Visibility.Visible : Visibility.Collapsed;
            if (tag == "instance") _instanceView?.Refresh();
            if (OnlinePage != null)
                OnlinePage.Visibility = tag == "online" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPage.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
            AboutPage.Visibility = tag == "about" ? Visibility.Visible : Visibility.Collapsed;

            _suppressNavEvent = true;
            try
            {
                NavHome.IsChecked = tag == "home";
                NavInstance.IsChecked = tag == "instance";
                NavOnline.IsChecked = tag == "online";
                NavDownload.IsChecked = tag == "download";
                NavSettings.IsChecked = tag == "settings";
                NavAbout.IsChecked = tag == "about";
            }
            finally
            {
                _suppressNavEvent = false;
            }
            if (tag == "settings") UpdateLaunchInfo();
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
            _suppressGameDirEvent = true;
            try
            {
                GameDirCombo.ItemsSource = null;
                GameDirCombo.ItemsSource = _config.GameDirs;
                var current = _config.GameDirs.FirstOrDefault(d =>
                    string.Equals(d.Path, _config.GameDir, StringComparison.OrdinalIgnoreCase));
                GameDirCombo.SelectedItem = current ?? _config.GameDirs.FirstOrDefault();
            }
            finally
            {
                _suppressGameDirEvent = false;
            }

            IsolationBox.IsChecked = _config.VersionIsolation;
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

            _suppressMirrorEvent = true;
            try
            {
                if (AutoMirrorBox != null) AutoMirrorBox.IsChecked = _config.AutoSelectFastestSource;
                if (CustomMirrorBox != null) CustomMirrorBox.Text = _config.CustomMirrorBase ?? "";
                SyncMirrorRadios();
            }
            finally
            {
                _suppressMirrorEvent = false;
            }
            if (BenchText != null)
                BenchText.Text = string.IsNullOrEmpty(_config.LastBenchText) ? "还没测过" : _config.LastBenchText;

            ApplyMirrorFromConfig();

            _configApplied = true;
        }

        /// <summary>把单选的勾选状态跟 Config.MirrorKind 对齐。</summary>
        private void SyncMirrorRadios()
        {
            string kind = (_config.MirrorKind ?? "auto").ToLowerInvariant();
            if (MirrorAutoBox != null) MirrorAutoBox.IsChecked = kind == "auto";
            if (MirrorOfficialBox != null) MirrorOfficialBox.IsChecked = kind == "official";
            if (MirrorBmclBox != null) MirrorBmclBox.IsChecked = kind == "bmclapi";
            if (MirrorCustomBox != null) MirrorCustomBox.IsChecked = kind == "custom";
            if (CustomMirrorBox != null) CustomMirrorBox.IsEnabled = kind == "custom";
            if (AutoMirrorBox != null) AutoMirrorBox.IsEnabled = kind == "auto";
        }

        /// <summary>把配置里的源写进 Mirror；自动模式没缓存就在后台测一次。</summary>
        private void ApplyMirrorFromConfig()
        {
            string kind = (_config.MirrorKind ?? "auto").ToLowerInvariant();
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
            if (_config.AutoSelectFastestSource && SourceBench.TryGetCache(out cached) && cached?.FastestBase != null)
            {
                SourceBench.Apply(cached);
                if (BenchText != null) BenchText.Text = cached.Text;
                return;
            }
            Mirror.ActiveBase = Mirror.BmclapiBase;
            if (_config.AutoSelectFastestSource) EnsureBenchAsync();
        }

        /// <summary>后台测速：不卡 UI，测完把结果写进配置和界面。</summary>
        private void EnsureBenchAsync()
        {
            if (_benchRunning) return;
            _benchRunning = true;
            Task.Run(async () =>
            {
                try
                {
                    var result = await SourceBench.RunAsync(_config.CustomMirrorBase).ConfigureAwait(false);
                    Dispatcher.Invoke(() =>
                    {
                        _benchRunning = false;
                        if (_config.AutoSelectFastestSource) SourceBench.Apply(result);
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

        private void AutoMirror_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressMirrorEvent) return;
            _config.AutoSelectFastestSource = AutoMirrorBox.IsChecked == true;
            _config.Save();
            Hint(_config.AutoSelectFastestSource ? "自动选最快源已打开（缓存 30 分钟）。" : "自动选源已关，用当前选的源。");
            if (_config.AutoSelectFastestSource) EnsureBenchAsync();
        }

        private void MirrorKind_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressMirrorEvent) return;
            _config.MirrorKind = MirrorOfficialBox.IsChecked == true ? "official"
                : MirrorBmclBox.IsChecked == true ? "bmclapi"
                : MirrorCustomBox.IsChecked == true ? "custom"
                : "auto";
            _config.Save();
            _suppressMirrorEvent = true;
            try
            {
                if (CustomMirrorBox != null) CustomMirrorBox.IsEnabled = _config.MirrorKind == "custom";
                if (AutoMirrorBox != null) AutoMirrorBox.IsEnabled = _config.MirrorKind == "auto";
            }
            finally
            {
                _suppressMirrorEvent = false;
            }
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
                        if (_config.AutoSelectFastestSource) SourceBench.Apply(result);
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
                if (GameDirCombo.SelectedItem is GameDirEntry dir) _config.GameDir = dir.Path;
                _config.VersionIsolation = IsolationBox.IsChecked == true;
                _config.MaxMemoryMb = (int)MemorySlider.Value;
                _config.AutoMemory = AutoMemoryBox.IsChecked == true;
                _config.GcTuning = GcTuningBox.IsChecked == true;
                _config.MultiWarn = MultiWarnBox.IsChecked == true;
                _config.MemoryTierName = MemoryTuner.Key(TierLowBox.IsChecked == true ? MemoryTier.Low
                    : TierHighBox.IsChecked == true ? MemoryTier.High
                    : MemoryTuner.Parse(_config.MemoryTierName));
                _config.JvmArgs = JvmArgsBox.Text.Trim();
                _config.GameArgs = GameArgsBox.Text.Trim();
                if (JavaCombo.SelectedItem is JavaEntry java) _config.JavaPath = java.Path;
                if (VersionList.SelectedItem is GameVersion version) _config.SelectedVersion = version.Id;
            }
            _config.Save();
        }

        private static int ParseInt(string text, int fallback)
        {
            return int.TryParse((text ?? "").Trim(), out int value) && value > 0 ? value : fallback;
        }

        // ---------------------------------------------------------------- 账户

        private void FillAccounts()
        {
            _suppressAccountEvent = true;
            try
            {
                AccountBox.ItemsSource = null;
                AccountBox.ItemsSource = _config.Accounts;
                AccountBox.SelectedItem = CurrentAccount;
            }
            finally
            {
                _suppressAccountEvent = false;
            }
            UpdateAccountUi();
        }

        private void AccountBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressAccountEvent) return;
            var account = AccountBox.SelectedItem as Account;
            if (account == null) return;
            _config.SelectedAccountId = account.Id;
            _config.Save();
            UpdateAccountUi();
            Hint("已切换到 " + account.Display);
        }

        private void AddAccount_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new LoginWindow(CurrentAccount, _config.MicrosoftClientId) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Result == null) return;

            var account = dialog.Result;
            account.Id = Guid.NewGuid().ToString("N");
            _config.Accounts.Add(account);
            _config.SelectedAccountId = account.Id;
            _config.Save();
            FillAccounts();
            Hint("已添加账户：" + account.Display);
        }

        private void RemoveAccount_Click(object sender, RoutedEventArgs e)
        {
            var account = (sender as FrameworkElement)?.DataContext as Account;
            if (account == null) return;
            if (_config.Accounts.Count <= 1)
            {
                Hint("至少留一个账户。", true);
                return;
            }

            _config.Accounts.Remove(account);
            if (_config.SelectedAccountId == account.Id)
                _config.SelectedAccountId = _config.Accounts[0].Id;
            _config.Save();
            FillAccounts();
            Hint("已删除账户：" + account.Display);
        }

        private void UpdateAccountUi()
        {
            var account = CurrentAccount;
            if (account == null) return;
            AccountName.Text = account.Name;
            AccountTypeText.Text = account.TypeName;
            AccountInitial.Text = string.IsNullOrEmpty(account.Name)
                ? "?"
                : account.Name.Substring(0, 1).ToUpperInvariant();
            UpdateLaunchInfo();
        }

        // ---------------------------------------------------------------- 版本

        private void RefreshVersions()
        {
            string previous = (VersionList.SelectedItem as GameVersion)?.Id ?? _config.SelectedVersion;
            var versions = GameVersion.Scan(_config.GameDir);
            VersionList.ItemsSource = versions;

            if (versions.Count == 0)
            {
                VersionTitle.Text = "没有找到版本";
                VersionSub.Text = "去下载页装一个，或者把设置里的游戏目录指到 .minecraft";
                return;
            }

            VersionList.SelectedItem = versions.FirstOrDefault(v => v.Id == previous) ?? versions[0];
            Hint($"扫描到 {versions.Count} 个版本。");
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshVersions();
        }

        /// <summary>启动前完整性检查：缺库 / 缺 assets / 缺 jar 就提示并补下。</summary>
        private void CheckIntegrity_Click(object sender, RoutedEventArgs e)
        {
            if (!(VersionList.SelectedItem is GameVersion version))
            {
                Hint("先在左边选一个版本。", true);
                return;
            }
            if (CheckButton == null || !CheckButton.IsEnabled) return;

            CheckButton.IsEnabled = false;
            Hint("正在检查 " + version.Id + " 的完整性…");
            TaskProgress.Shared.Begin(TaskKind.Verify, "正在检查 " + version.Id + " 的完整性…");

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
                        TaskProgress.Shared.End();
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
                    {
                        TaskProgress.Shared.End();
                        return;
                    }

                    var answer = MessageBox.Show(
                        report.Summary + "\n\n要现在补下缺失的文件吗？\n（只拉缺的那几个，不动已有的）",
                        "完整性检查", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (answer != MessageBoxResult.Yes)
                    {
                        TaskProgress.Shared.End();
                        return;
                    }

                    Hint("开始补齐缺失文件…");
                    TaskProgress.Shared.Begin(TaskKind.Verify, "补齐缺失文件…");
                    Task.Run(() =>
                    {
                        try
                        {
                            int count = VersionIntegrity.RepairAsync(report, m => Hint(m),
                                (p, t) =>
                                {
                                    Hint(string.Format("{0:0}% {1}", p, t));
                                    TaskProgress.Shared.Update(p, string.Format("{0:0}% {1}", p, t));
                                }, CancellationToken.None)
                                .GetAwaiter().GetResult();
                            Dispatcher.Invoke(() =>
                            {
                                TaskProgress.Shared.End();
                                Hint($"补齐完成：{count}/{report.Jobs.Count} 个文件。");
                            });
                        }
                        catch (Exception ex)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                TaskProgress.Shared.End();
                                Hint("补齐失败：" + ex.Message, true);
                            });
                        }
                    });
                });
            });
        }

        private void VersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!(VersionList.SelectedItem is GameVersion version)) return;

            _config.SelectedVersion = version.Id;
            VersionTitle.Text = version.Id;
            VersionSub.Text = version.SubText;
            AutoSelectJava(version);
            UpdateLaunchInfo();
            _instanceView?.Refresh();
        }

        // ---------------------------------------------------------------- Java

        private void DetectJava()
        {
            string previous = (JavaCombo.SelectedItem as JavaEntry)?.Path ?? _config.JavaPath;
            List<JavaEntry> list;
            try
            {
                list = JavaFinder.FindAll(_config.GameDir);
            }
            catch (Exception ex)
            {
                Hint("检测 Java 出错：" + ex.Message, true);
                return;
            }

            JavaCombo.ItemsSource = list;
            if (list.Count == 0)
            {
                Hint("没检测到 Java：装一个 JRE/JDK 8+，或点「手动指定」。", true);
                UpdateLaunchInfo();
                return;
            }

            var match = list.FirstOrDefault(j => string.Equals(j.Path, previous, StringComparison.OrdinalIgnoreCase));
            JavaCombo.SelectedItem = match ?? list[0];
            AutoSelectJava(VersionList.SelectedItem as GameVersion);
            Hint($"检测到 {list.Count} 个 Java，已选 {((JavaEntry)JavaCombo.SelectedItem).Version}。");
            UpdateLaunchInfo();
        }

        /// <summary>按版本要求的 Java 大版本挑一个最接近的。</summary>
        private void AutoSelectJava(GameVersion version)
        {
            if (!(JavaCombo.ItemsSource is List<JavaEntry> list) || list.Count == 0) return;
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

            var entry = new JavaEntry { Path = dialog.FileName, Version = "手动指定" };
            var list = (JavaCombo.ItemsSource as List<JavaEntry>) ?? new List<JavaEntry>();
            list.Insert(0, entry);
            JavaCombo.ItemsSource = list;
            JavaCombo.SelectedIndex = 0;
            Hint("已手动指定 Java：" + dialog.FileName);
            UpdateLaunchInfo();
        }

        // ---------------------------------------------------------------- 目录

        private void GameDirCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressGameDirEvent) return;
            if (!(GameDirCombo.SelectedItem is GameDirEntry dir)) return;
            _config.GameDir = dir.Path;
            _config.Save();
            RefreshVersions();
            DetectJava();
            UpdateLaunchInfo();
        }

        private void AddGameDir_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new WinForms.FolderBrowserDialog { Description = "选择 .minecraft 目录" })
            {
                if (dialog.ShowDialog() != WinForms.DialogResult.OK) return;
                var entry = new GameDirEntry { Name = "自定义", Path = dialog.SelectedPath };
                _config.GameDirs.Add(entry);
                _config.GameDir = entry.Path;
                _config.Save();

                _suppressGameDirEvent = true;
                try
                {
                    GameDirCombo.ItemsSource = null;
                    GameDirCombo.ItemsSource = _config.GameDirs;
                    GameDirCombo.SelectedItem = entry;
                }
                finally
                {
                    _suppressGameDirEvent = false;
                }
                RefreshVersions();
                DetectJava();
                Hint("已添加游戏目录：" + entry.Path);
            }
        }

        private void OpenGameDir_Click(object sender, RoutedEventArgs e)
        {
            string dir = _config.GameDir;
            if (!Directory.Exists(dir))
            {
                Hint("目录不存在：" + dir, true);
                return;
            }
            Process.Start("explorer.exe", "\"" + dir + "\"");
        }

        // ---------------------------------------------------------------- 多开

        /// <summary>
        /// 刷新多开状态，返回「参数栏显示 / 实际启动」共用的那份内存结论。
        ///
        /// 探测失败（WMI 关掉、读不到命令行）按 0 个实例处理，不再沿用上一次的计数：
        /// 旧实现在探测失败时直接返回缓存的实例数，游戏退出后幽灵条目留着，参数栏就一直显示 ÷(N+1)。
        /// 1.2 秒内不重复探测（<paramref name="force"/> 绕过）；实例数或显示值变了才写 multi 日志。
        /// </summary>
        private MemoryDisplayResult RefreshMultiState(bool force = false)
        {
            if (!force && _display != null && (DateTime.UtcNow - _lastInstanceProbe).TotalMilliseconds < 1200)
                return _display;

            _lastInstanceProbe = DateTime.UtcNow;
            var probed = new List<ProcCommandLine>();
            string error = null;
            try
            {
                probed = MultiInstance.ProbeJavaProcesses(out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            _lastProbed = probed;
            _lastProbeError = error;
            if (!string.IsNullOrEmpty(error))
                Hint("枚举 java 进程失败（按没有实例处理，内存按单实例显示）：" + error, true);

            MemoryDisplayResult next = MemoryDisplay.Detect(_config, CurrentVersionId(),
                MultiInstance.SelfPid, probed, error);
            _instances.Replace(next.Instances);

            bool changed = _display == null
                           || _display.RunningCount != next.RunningCount
                           || _display.XmxMb != next.XmxMb;
            _display = next;
            if (changed)
                MemoryDisplay.WriteLog(AppDomain.CurrentDomain.BaseDirectory, CurrentVersionId(),
                    MultiInstance.SelfPid, next);
            return next;
        }

        /// <summary>当前选中的版本 id（没选就用配置里记住的）。</summary>
        private string CurrentVersionId()
        {
            var picked = VersionList?.SelectedItem as GameVersion;
            return picked != null ? picked.Id : _config.SelectedVersion;
        }

        private int RefreshRunningInstances(bool force = false)
        {
            return RefreshMultiState(force).RunningCount;
        }

        private static string TierText(Config cfg)
        {
            if (cfg == null || !cfg.AutoMemory) return "手动";
            return MemoryTuner.Name(MemoryTuner.Parse(cfg.MemoryTierName));
        }

        /// <summary>实例退出：从运行中列表移除，状态栏与主页跟着更新。</summary>
        private void OnGameExited(int pid, int code)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnGameExited(pid, code)));
                return;
            }
            if (pid > 0) _instances.RemovePid(pid);
            StartButton.IsEnabled = true;
            StatusText.Text = _instances.Count > 0 ? "运行中 · " + _instances.Count + " 个实例" : "";
            UpdateLaunchInfo(true);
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
                dialog = new Views.MultiWarnWindow(true, fake, share.Floored, share, TierText(_config))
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

        private void StartButton_Click(object sender, RoutedEventArgs e)
        {
            SaveConfig();
            _config.LastLaunchGameDir = _config.GameDir;
            _config.Save();

            if (!(VersionList.SelectedItem is GameVersion version))
            {
                Hint("先选一个版本。", true);
                return;
            }
            if (!(JavaCombo.SelectedItem is JavaEntry java))
            {
                Hint("先选一个 Java。", true);
                return;
            }
            if (!Directory.Exists(_config.GameDir))
            {
                Hint("游戏目录不存在：" + _config.GameDir, true);
                return;
            }

            StartButton.IsEnabled = false;
            StatusText.Text = "正在组装启动参数…";
            Hint("正在准备启动 " + version.Id + " …");
            TaskProgress.Shared.Begin(TaskKind.Launch, "正在准备启动 " + version.Id + " …");

            Task.Run(() =>
            {
                try
                {
                    var account = CurrentAccount;
                    if (account != null && account.Type == AccountType.Microsoft)
                    {
                        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        if (account.IsExpired(now) && !string.IsNullOrEmpty(account.RefreshToken))
                        {
                            Hint("正版令牌过期，正在续期…");
                            var refreshed = MicrosoftAuth.RefreshAsync(account.Clone(), _config.MicrosoftClientId,
                                m => Hint(m), CancellationToken.None).GetAwaiter().GetResult();
                            int index = _config.Accounts.FindIndex(a => a.Id == account.Id);
                            if (index >= 0) _config.Accounts[index] = refreshed;
                            _config.SelectedAccountId = refreshed.Id;
                            Dispatcher.Invoke(FillAccounts);
                            account = refreshed;
                        }
                    }

                    // 单实例推荐 Xmx：自动模式清完工作集再按档位算，手动模式用滑块值
                    int singleXmx;
                    if (_config.AutoMemory)
                    {
                        Hint("启动前清理内存（只释放工作集，不结束任何进程）…");
                        int totalMb, freeMb;
                        MemoryCleaner.GetMemoryMb(out totalMb, out freeMb);
                        CleanSummary clean = MemoryCleaner.ReleaseWorkingSets(null);
                        MemoryCleaner.GetMemoryMb(out totalMb, out freeMb);

                        MemoryPlan memPlan = MemoryTuner.Recommend(_config, freeMb, totalMb);
                        _config.Save();
                        singleXmx = memPlan.XmxMb;
                        Hint(string.Format("内存：释放 {0} MB，可用 {1}/{2} MB，{3}{4}。",
                            clean.ReleasedMb, freeMb, totalMb, memPlan.Note,
                            memPlan.Reused ? "（沿用上次结果）" : ""));
                    }
                    else
                    {
                        singleXmx = Math.Max(512, _config.MaxMemoryMb);
                    }

                    Dispatcher.Invoke(new Action(() => UpdateLaunchInfo()));

                    // 多开确认 + 内存分摊：对话框必须回 UI 线程做
                    int running = 0;
                    int sameVersion = 0;
                    SharePlan share = null;
                    int xmxUsed = singleXmx;
                    string blocked = null;
                    string verdictLog = null;
                    Dispatcher.Invoke(new Action(() =>
                    {
                        // 判定前重新枚举一次，不复用主页那次探测的结果
                        running = RefreshRunningInstances(true);
                        sameVersion = _instances.CountFor(version.Id);
                        // 启动值与参数栏显示走同一个入口，绝不两处各算一遍
                        MemoryDisplayResult launch = MemoryDisplay.Resolve(singleXmx, running);
                        share = launch.Plan;
                        xmxUsed = launch.XmxMb;

                        // 只有「确实有本版本实例在跑」才提醒；本次会话启动过几次不算依据
                        bool warn = _multiState.ShouldWarn(_config.MultiWarn, sameVersion);
                        bool capacity = share.Floored;

                        string note = string.Format(
                            "判定依据：共 {0} 个实例在跑（其中 {1} 个是本版本），单实例 {2} MB → 本次 -Xmx{3} MB。",
                            running, sameVersion, share.SingleMb, xmxUsed);
                        verdictLog = MultiInstance.WriteDecisionLog(AppDomain.CurrentDomain.BaseDirectory,
                            MultiInstance.SelfPid, version.Id, _lastProbed, _instances.Snapshot(),
                            sameVersion, warn, note);

                        if (!warn && !capacity) return;

                        // 主窗最小化时 Owner 也是隐藏的，CenterOwner 对话框会跟着看不见，先还原
                        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;

                        var dialog = new Views.MultiWarnWindow(warn, _instances.Snapshot(), capacity, share,
                            TierText(_config)) { Owner = this };
                        if (dialog.ShowDialog() != true)
                        {
                            blocked = "已取消这次启动。";
                            return;
                        }
                        if (dialog.DontRemindThisSession) _multiState.SuppressedThisSession = true;
                    }));

                    if (blocked != null)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            StatusText.Text = "";
                            StartButton.IsEnabled = true;
                            TaskProgress.Shared.End();
                            Hint(blocked, true);
                        });
                        return;
                    }

                    if (running > 0)
                        Hint(string.Format("多开：已有 {0} 个实例在跑，本次 -Xmx{1} MB（{2}）",
                            running, xmxUsed, share.Describe()));
                    else if (!string.IsNullOrEmpty(verdictLog))
                        Hint("没有实例在跑，按完整单实例值启动（判定依据见 " + Path.GetFileName(verdictLog) + "）。");

                    var plan = Launcher.Build(_config, version, java.Path, account, m => Hint(m),
                        xmxUsed, java.Major, _config.GcTuning);

                    int[] pid = { 0 };
                    Process process = Launcher.Start(plan, m => Hint(m), code => OnGameExited(pid[0], code));
                    pid[0] = process.Id;
                    _multiState.OnLaunched();

                    int startedId = process.Id;
                    Dispatcher.Invoke(() =>
                    {
                        _instances.Add(new RunningInstance
                        {
                            Pid = startedId,
                            VersionId = version.Id,
                            StartTime = DateTime.Now,
                            XmxMb = xmxUsed
                        });
                        StatusText.Text = "运行中 · " + _instances.Count + " 个实例";
                        StartButton.IsEnabled = true;
                        TaskProgress.Shared.End();
                        // 实例数变了：显示值跟着重算（1 个在跑 → ÷2）
                        _display = MemoryDisplay.Resolve(_config, _instances.Count);
                        UpdateLaunchInfo();
                        Hint(string.Format("游戏已启动（{0} 个实例在跑，本实例 {1} MB）。", _instances.Count, xmxUsed));
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() =>
                    {
                        StatusText.Text = "";
                        StartButton.IsEnabled = true;
                        TaskProgress.Shared.End();
                        Hint("启动失败：" + ex.Message, true);
                    });
                }
            });
        }

        // ---------------------------------------------------------------- 杂项

        private void MemorySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (MemoryText != null) MemoryText.Text = (int)e.NewValue + " MB";
            UpdateLaunchInfo();
        }

        /// <summary>
        /// 刷新右侧参数栏 / 主页底部那行启动信息。内存值只从 <see cref="MemoryDisplay"/> 取，
        /// 显示与启动是同一个数；<paramref name="recheck"/> 时强制重新探测实例。
        /// </summary>
        private void UpdateLaunchInfo(bool recheck = false)
        {
            if (LaunchInfo == null) return;
            var java = JavaCombo?.SelectedItem as JavaEntry;

            MemoryDisplayResult display = RefreshMultiState(recheck);
            if (display == null) display = MemoryDisplay.Resolve(_config, 0);
            int running = display.RunningCount;

            if (JavaInfo != null)
                JavaInfo.Text = "Java：" + (java == null ? "未检测" : java.Version + "（" + java.Major + "）");
            if (MemoryInfo != null)
                MemoryInfo.Text = "内存：" + display.Text;

            string player = CurrentAccount?.Name ?? "Steve";
            LaunchInfo.Text = $"玩家 {player} · {(java == null ? "未选 Java" : "Java " + java.Major)} · {display.Text}";

            if (GameDirInfo != null)
                GameDirInfo.Text = "目录：" + _config.GameDir;
            if (IsolationInfo != null)
                IsolationInfo.Text = "版本隔离：" + (_config.VersionIsolation ? "开" : "关");
            if (RunningInfo != null)
            {
                if (running > 0)
                {
                    var ids = display.Instances.Select(i => i.VersionId).ToList();
                    RunningInfo.Text = "多开：" + running + " 个实例在跑（" + string.Join("、", ids.ToArray())
                                       + "）→ 内存按 " + display.Slots + " 份分摊";
                    RunningInfo.Visibility = Visibility.Visible;
                }
                else
                {
                    RunningInfo.Text = string.IsNullOrEmpty(display.ProbeError)
                        ? "多开：没有实例在跑，内存按单实例值"
                        : "多开：实例探测失败，按没有实例处理";
                    RunningInfo.Visibility = Visibility.Visible;
                }
            }
        }
    }
}
