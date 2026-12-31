using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.VisualBasic.FileIO;
using XCraft.Core;
using XCraft.Themes;
using WinForms = System.Windows.Forms;

namespace XCraft.Views
{
    public partial class InstanceView : UserControl
    {
        public Func<GameVersion> SelectedInstanceProvider { get; set; }
        public Func<GameVersion, InstancePreferences> PreferencesProvider { get; set; }
        public Func<GameVersion, InstancePreferences, bool> SavePreferences { get; set; }
        public Action CheckInstance { get; set; }
        public Func<GameVersion, LoaderKind, string, Action<string>, CancellationToken, Task> ReplaceLoader { get; set; }
        private CancellationTokenSource _loaderReplacement;
        private int _loaderLookupGeneration;
        private bool _loadingLoaderVersions;
        public Action OpenAiSettings { get; set; }
        public Func<Tuple<string, string, string>> AiConfigProvider { get; set; }

        public Func<string> GameDirProvider { get; set; }
        public Func<string> VersionIdProvider { get; set; }
        public Func<bool> IsolationProvider { get; set; }
        public Func<string> GameVersionProvider { get; set; }
        public Func<string> LoaderProvider { get; set; }
        public Func<string> CurseForgeKeyProvider { get; set; }
        public Action<string, bool> Report { get; set; }
        public Action<string, string> OpenDownload { get; set; }

        private List<InstalledMod> _mods = new List<InstalledMod>();
        private bool _busy;
        private bool _analyzingCrash;
        private bool _scanningMods;
        private int _scanGeneration;
        private string _lastInstance;
        private string _customIconPath;
        private int _resourceGeneration;
        private bool _fillingWorlds;
        private bool _changingResources;
        private string _resourceDirectory;

        public InstanceView()
        {
            InitializeComponent();
            ExportFormat_Changed(this, null);
        }

        public void ShowModify()
        {
            ModifySection.IsChecked = true;
            ScrollTo(0);
        }

        public void ScrollTo(double offset)
        {
            if (MainScroll == null) return;
            UpdateLayout();
            MainScroll.UpdateLayout();
            MainScroll.ScrollToVerticalOffset(offset);
        }


        private void Section_Checked(object sender, RoutedEventArgs e)
        {
            if (MainScroll == null) return;
            UpdateSubtitle();
            if (ModsSection.IsChecked == true) RefreshMods();
            if (ModifySection.IsChecked == true) _ = RefreshReplacementVersionsAsync();
            RefreshLocalResources();
            if (!InstanceBody.IsVisible) return;
            MainScroll.ScrollToTop();
            Motion.Enter(InstanceBody);
        }

        private string GameDir => GameDirProvider?.Invoke() ?? "";
        private string VersionId => VersionIdProvider?.Invoke() ?? "";
        private bool Isolation => IsolationProvider == null || IsolationProvider();
        private string InstanceDir => InstanceExporter.InstanceDir(GameDir, VersionId, Isolation);
        private string ModsDir => ModScanner.ModsDir(InstanceDir);

        public void Refresh()
        {
            var selected = SelectedInstanceProvider?.Invoke();
            string instance = selected?.DirPath + "|" + InstanceDir + "|" + LoaderProvider?.Invoke();
            if (_lastInstance != instance)
            {
                _lastInstance = instance;
                LoadPreferences();
                if (ModifySection.IsChecked == true) _ = RefreshReplacementVersionsAsync();
                CrashOutput.Clear();
                ExportStatus.Text = "";
            }
            else if (_busy) return;

            UpdateSubtitle();
            if (ModsSection.IsChecked == true) RefreshMods();
            RefreshLocalResources();
        }

        private void Say(string message, bool error = false) => Report?.Invoke(message, error);

        // 异步任务运行时仍允许换页和切换实例。上一个实例的进度不能覆盖当前页面。
        private async Task RunOperationAsync(TextBlock status, string title, Func<Action<string>, Task<string>> work)
        {
            if (_busy) return;
            string instance = _lastInstance;
            bool IsCurrent() => instance == _lastInstance;
            _busy = true;
            UpdateActions();
            status.Text = "正在" + title + "…";
            try
            {
                using (var progress = new UiProgress<string>(text =>
                {
                    if (IsCurrent()) status.Text = text;
                }))
                {
                    string result = await work(progress.Report);
                    if (IsCurrent() && result != null) status.Text = result;
                }
            }
            catch (Exception ex)
            {
                string error = title + "失败：" + ex.Message;
                if (IsCurrent()) status.Text = error;
                Say(error, true);
            }
            finally
            {
                _busy = false;
                UpdateActions();
            }
        }

        private void UpdateActions()
        {
            bool selected = !string.IsNullOrEmpty(VersionId);
            ModRefreshButton.IsEnabled = !_busy && !_scanningMods;
            ModActions.IsEnabled = ModRefreshButton.IsEnabled && _mods.Count > 0;
            ExportControls.IsEnabled = !_busy && selected;
        }

        private void UpdateSubtitle()
        {
            bool empty = string.IsNullOrEmpty(VersionId);
            var version = SelectedInstanceProvider?.Invoke();
            InstanceTitle.Text = empty ? "尚未选择游戏版本" : version?.DisplayName ?? VersionId;
            InstanceIcon.Source = new BitmapImage(new Uri(version?.IconPath ?? GameVersion.IconFor(null)));
            GetModsButton.Visibility = ModsSection.IsChecked == true || ResourceCategory != null
                ? Visibility.Visible : Visibility.Collapsed;
            InstanceSub.Text = empty ? "在主页选择一个已安装的版本，或前往下载中心。"
                : (Isolation ? "版本隔离" : "共用目录") + "   ·   " + InstanceDir;
            GetModsLabel.Text = empty && (ResourceCategory == null || Isolation)
                ? "下载游戏" : "下载" + (ResourceCategory == null ? "模组" : LocalResourceName);
            SetupControls.IsEnabled = ModifyControls.IsEnabled = !empty;
            UpdateActions();
            if (empty) ExportStatus.Text = "请先在主页选择要导出的游戏版本。";
        }

        private void LoadPreferences()
        {
            var version = SelectedInstanceProvider?.Invoke();
            var preferences = version == null ? null : PreferencesProvider?.Invoke(version);
            InstanceIsolationBox.SelectedIndex = preferences?.Isolation == true ? 1 : preferences?.Isolation == false ? 2 : 0;
            InstanceMemoryMode.SelectedIndex = preferences?.MemoryMb != null ? 4
                : string.IsNullOrEmpty(preferences?.MemoryTierName) ? 0 : 1 + (int)MemoryTuner.Parse(preferences.MemoryTierName);
            InstanceMemorySlider.Value = preferences?.MemoryMb ?? 4096;
            InstanceWindowMode.SelectedIndex = (preferences?.GameWindowMode ?? -1) + 1;
            InstanceWidthBox.Text = preferences?.WindowWidth?.ToString() ?? "";
            InstanceHeightBox.Text = preferences?.WindowHeight?.ToString() ?? "";
            InstanceVisibility.SelectedIndex = (preferences?.LauncherVisibility ?? -1) + 1;
            InstancePriority.SelectedIndex = preferences?.GamePriority is int priority ? MainWindow.PriorityIndex(priority) + 1 : 0;
            InstanceOptimize.SelectedIndex = BooleanIndex(preferences?.OptimizeMemory);
            InstanceGc.SelectedIndex = BooleanIndex(preferences?.GcTuning);
            InstanceMultiWarn.SelectedIndex = BooleanIndex(preferences?.MultiWarn);
            InstanceJvmBox.Text = preferences?.JvmArgs ?? "";
            InstanceArgsBox.Text = preferences?.GameArgs ?? "";
            InstanceNameBox.Text = preferences?.Name ?? "";
            InstanceJavaBox.Text = preferences?.JavaPath ?? "";
            InstanceWindowTitleBox.Text = preferences?.WindowTitle ?? "";
            string icon = preferences?.Icon ?? "";
            _customIconPath = Path.IsPathRooted(icon) ? icon : null;
            InstanceIconBox.SelectedValue = _customIconPath == null ? icon : "custom";
            InstanceVersionInfo.Text = version == null ? "" : version.Id + "  ·  " + version.SubText;
            ExportName.Text = version?.DisplayName ?? "";
            ExportVersion.Text = "1.0.0";
        }

        private void SaveInstanceSetup_Click(object sender, RoutedEventArgs e)
        {
            var version = SelectedInstanceProvider?.Invoke();
            if (version == null) return;
            int? width = ReadDimension(InstanceWidthBox.Text);
            int? height = ReadDimension(InstanceHeightBox.Text);
            if (InstanceWindowMode.SelectedIndex == 2 &&
                ((!string.IsNullOrWhiteSpace(InstanceWidthBox.Text) && width == null) ||
                 (!string.IsNullOrWhiteSpace(InstanceHeightBox.Text) && height == null)))
            {
                Say("窗口宽度和高度需要为 1 至 16384，留空时跟随默认设置。", true);
                return;
            }

            string java = InstanceJavaBox.Text.Trim();
            if (java.Length > 0 && (!File.Exists(java) ||
                !new[] { "java.exe", "javaw.exe" }.Contains(Path.GetFileName(java), StringComparer.OrdinalIgnoreCase)))
            {
                Say("请选择有效的 java.exe 或 javaw.exe，或留空使用全局设置。", true);
                return;
            }

            var preferences = PreferencesProvider?.Invoke(version)?.Copy() ?? new InstancePreferences();
            preferences.Isolation = InstanceIsolationBox.SelectedIndex <= 0 ? (bool?)null : InstanceIsolationBox.SelectedIndex == 1;
            int mode = InstanceMemoryMode.SelectedIndex;
            preferences.MemoryMb = mode == 4 ? (int?)InstanceMemorySlider.Value : null;
            preferences.MemoryTierName = mode >= 1 && mode <= 3 ? MemoryTuner.Key((MemoryTier)(mode - 1)) : "";
            preferences.GameWindowMode = InstanceWindowMode.SelectedIndex > 0 ? (int?)(InstanceWindowMode.SelectedIndex - 1) : null;
            preferences.WindowWidth = width;
            preferences.WindowHeight = height;
            preferences.LauncherVisibility = InstanceVisibility.SelectedIndex > 0 ? (int?)(InstanceVisibility.SelectedIndex - 1) : null;
            preferences.GamePriority = InstancePriority.SelectedIndex > 0 ? (int?)MainWindow.PriorityValue(InstancePriority.SelectedIndex - 1) : null;
            preferences.OptimizeMemory = BooleanValue(InstanceOptimize);
            preferences.GcTuning = BooleanValue(InstanceGc);
            preferences.MultiWarn = BooleanValue(InstanceMultiWarn);
            preferences.JavaPath = java;
            preferences.WindowTitle = InstanceWindowTitleBox.Text.Trim();
            preferences.JvmArgs = InstanceJvmBox.Text.Trim();
            preferences.GameArgs = InstanceArgsBox.Text.Trim();
            bool saved = SavePreferences?.Invoke(version, preferences) == true;
            if (saved) Refresh();
            Say(saved ? "已保存实例启动设置。" : "无法写入实例启动设置。", !saved);
        }

        private void RenameInstance_Click(object sender, RoutedEventArgs e)
        {
            var version = SelectedInstanceProvider?.Invoke();
            if (version == null) return;
            var preferences = PreferencesProvider?.Invoke(version)?.Copy() ?? new InstancePreferences();
            preferences.Name = InstanceNameBox.Text.Trim();
            preferences.Icon = InstanceIconBox.SelectedValue as string ?? "";
            if (preferences.Icon == "custom")
            {
                if (!File.Exists(_customIconPath))
                {
                    Say("请先选择自定义图标。", true);
                    return;
                }
                preferences.Icon = _customIconPath;
            }
            bool saved = SavePreferences?.Invoke(version, preferences) == true;
            if (saved)
            {
                ExportName.Text = version.DisplayName;
                UpdateSubtitle();
            }
            Say(saved ? "已保存实例个性化设置。" : "无法保存实例个性化设置。", !saved);
        }

        private void BrowseInstanceJava_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "指定实例使用的 Java", Filter = "Java|java.exe;javaw.exe" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) InstanceJavaBox.Text = dialog.FileName;
        }

        private void ResetInstanceSetup_Click(object sender, RoutedEventArgs e)
        {
            InstanceIsolationBox.SelectedIndex = 0;
            InstanceWindowTitleBox.Clear();
            InstanceJavaBox.Clear();
            InstanceMemoryMode.SelectedIndex = InstanceWindowMode.SelectedIndex = InstanceVisibility.SelectedIndex = 0;
            InstancePriority.SelectedIndex = InstanceOptimize.SelectedIndex = InstanceGc.SelectedIndex = InstanceMultiWarn.SelectedIndex = 0;
            InstanceWidthBox.Clear();
            InstanceHeightBox.Clear();
            InstanceJvmBox.Clear();
            InstanceArgsBox.Clear();
        }

        private static int? ReadDimension(string text) =>
            int.TryParse(text, out int value) && value > 0 && value <= 16384 ? (int?)value : null;

        private static int BooleanIndex(bool? value) => value == true ? 1 : value == false ? 2 : 0;

        private static bool? BooleanValue(ComboBox box) => box.SelectedIndex < 1 ? (bool?)null : box.SelectedIndex == 1;

        private void InstanceMemoryMode_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (InstanceMemoryManual != null)
                InstanceMemoryManual.Visibility = InstanceMemoryMode.SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
        }

        private LoaderKind SelectedReplacement => (LoaderKind)Math.Max(0, ReplacementKind.SelectedIndex);

        private async void ReplacementKind_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (LoaderStatus != null) await RefreshReplacementVersionsAsync();
        }

        private void ReplacementVersion_Changed(object sender, SelectionChangedEventArgs e) => UpdateLoaderActions();

        private void UpdateLoaderActions()
        {
            if (ReplaceLoaderButton == null) return;
            bool busy = _loaderReplacement != null;
            ReplacementKind.IsEnabled = !busy;
            ReplacementVersion.IsEnabled = !busy && !_loadingLoaderVersions && ReplacementVersion.Items.Count > 0;
            ReplaceLoaderButton.IsEnabled = !busy && !_loadingLoaderVersions && SelectedInstanceProvider?.Invoke() != null &&
                (SelectedReplacement == LoaderKind.None || ReplacementVersion.SelectedItem != null);
        }

        private async Task RefreshReplacementVersionsAsync()
        {
            if (_loaderReplacement != null) return;
            var version = SelectedInstanceProvider?.Invoke();
            var kind = SelectedReplacement;
            int generation = ++_loaderLookupGeneration;
            _loadingLoaderVersions = version != null && kind != LoaderKind.None;
            ReplacementVersion.ItemsSource = null;
            UpdateLoaderActions();
            LoaderStatus.Text = _loadingLoaderVersions ? "正在读取可用加载器版本…" : "";
            if (!_loadingLoaderVersions) return;

            try
            {
                var options = await Task.Run(() =>
                {
                    var remote = MergedInstaller.FindBaseVersion(version);
                    return LoaderResolver.FetchOptions(kind, remote.Id);
                });
                if (generation != _loaderLookupGeneration) return;
                ReplacementVersion.ItemsSource = options;
                ReplacementVersion.SelectedItem = options.FirstOrDefault(item => item.IsRecommended) ?? options.FirstOrDefault();
                LoaderStatus.Text = options.Count == 0 ? "当前 Minecraft 版本没有可用的加载器版本。" : "";
            }
            catch (Exception ex)
            {
                if (generation == _loaderLookupGeneration) LoaderStatus.Text = "读取加载器失败：" + ex.Message;
            }
            finally
            {
                if (generation == _loaderLookupGeneration)
                {
                    _loadingLoaderVersions = false;
                    UpdateLoaderActions();
                }
            }
        }

        private async void ReplaceLoader_Click(object sender, RoutedEventArgs e)
        {
            var version = SelectedInstanceProvider?.Invoke();
            var kind = SelectedReplacement;
            var option = ReplacementVersion.SelectedItem as LoaderResolver.LoaderVersionOption;
            if (version == null || ReplaceLoader == null || _loaderReplacement != null ||
                (kind != LoaderKind.None && option == null)) return;
            string name = LoaderResolver.DisplayName(kind) + (option == null ? "" : " " + option.Version);
            if (!ConfirmWindow.Ask(Window.GetWindow(this), "更换加载器",
                "将 " + version.DisplayName + " 更换为 " + name + "？原有模组会保留，请在启动前检查兼容性。", "更换")) return;

            _loaderReplacement = new CancellationTokenSource();
            CancelReplacement.Visibility = Visibility.Visible;
            CancelReplacement.IsEnabled = true;
            UpdateLoaderActions();
            try
            {
                using (var progress = new UiProgress<string>(message => LoaderStatus.Text = message))
                    await ReplaceLoader(version, kind, option?.Version, progress.Report, _loaderReplacement.Token);
                LoaderStatus.Text = "加载器已更换为 " + name + "。";
                Say(LoaderStatus.Text);
            }
            catch (OperationCanceledException) { LoaderStatus.Text = "已取消更换。"; }
            catch (Exception ex)
            {
                LoaderStatus.Text = "无法更换加载器：" + ex.Message;
                Say(LoaderStatus.Text, true);
            }
            finally
            {
                _loaderReplacement.Dispose();
                _loaderReplacement = null;
                CancelReplacement.Visibility = Visibility.Collapsed;
                UpdateLoaderActions();
            }
        }

        private void CancelReplacement_Click(object sender, RoutedEventArgs e)
        {
            CancelReplacement.IsEnabled = false;
            _loaderReplacement?.Cancel();
        }

        private void BrowseInstanceIcon_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "选择实例图标", Filter = "PNG 图标|*.png" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                var bitmap = BitmapFrame.Create(new Uri(dialog.FileName), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (bitmap.PixelWidth > 1024 || bitmap.PixelHeight > 1024)
                    throw new InvalidDataException("图标尺寸最多为 1024 × 1024 像素。");
                _customIconPath = dialog.FileName;
                InstanceIconBox.SelectedValue = "custom";
            }
            catch (Exception ex)
            {
                Say("无法读取图标：" + ex.Message, true);
            }
        }

        private void OpenInstanceFolder_Click(object sender, RoutedEventArgs e)
        {
            string tag = (sender as FrameworkElement)?.Tag as string;
            string folder = tag == "version" ? SelectedInstanceProvider?.Invoke()?.DirPath
                : tag == "mods" || tag == "saves" ? Path.Combine(InstanceDir, tag)
                : Directory.Exists(InstanceDir) ? InstanceDir : SelectedInstanceProvider?.Invoke()?.DirPath;
            if (!Directory.Exists(folder))
            {
                Say("实例目录不存在。", true);
                return;
            }
            System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\"");
        }

        private void CheckInstance_Click(object sender, RoutedEventArgs e) => CheckInstance?.Invoke();
        private void OpenAiSettings_Click(object sender, RoutedEventArgs e) => OpenAiSettings?.Invoke();

        private void GetMods_Click(object sender, RoutedEventArgs e)
            => OpenDownload?.Invoke(string.IsNullOrEmpty(VersionId) && (ResourceCategory == null || Isolation)
                    ? "vanilla" : ResourceCategory ?? "mod",
                ResourceCategory == "datapack" ? WorldBox.SelectedValue as string : null);

        private string ResourceCategory => ResourcePackSection.IsChecked == true ? "resourcepack" :
            DataPackSection.IsChecked == true ? "datapack" : ShaderSection.IsChecked == true ? "shader" : null;

        private string LocalResourceName => ResourceCategory == "datapack" ? "数据包" :
            ResourceCategory == "shader" ? "光影" : "资源包";

        private async void RefreshLocalResources(bool refreshWorlds = true)
        {
            string category = ResourceCategory;
            int generation = ++_resourceGeneration;
            LocalResourcePanel.Visibility = category == null ? Visibility.Collapsed : Visibility.Visible;
            if (category == null) return;

            bool isWorld = category == "datapack";
            string instance = Isolation && string.IsNullOrEmpty(VersionId) ? null : InstanceDir;
            LocalResourceTitle.Text = isWorld ? "世界数据包" : "本地" + LocalResourceName;
            WorldPicker.Visibility = isWorld ? Visibility.Visible : Visibility.Collapsed;
            WorldBox.IsEnabled = !refreshWorlds;
            _resourceDirectory = null;
            LocalResourceList.ItemsSource = null;
            UpdateResourceActions();
            LocalResourceStatus.Text = "";
            LocalResourceCount.Text = "";
            EmptyResources.Visibility = Visibility.Visible;
            EmptyResourceLabel.Text = "正在读取…";
            try
            {
                if (isWorld && refreshWorlds)
                {
                    string previous = WorldBox.SelectedValue as string;
                    var worlds = await Task.Run(() => InstanceResources.Worlds(instance));
                    if (generation != _resourceGeneration) return;
                    _fillingWorlds = true;
                    try
                    {
                        WorldBox.ItemsSource = worlds;
                        WorldBox.SelectedItem = worlds.FirstOrDefault(w => w.Path == previous) ?? worlds.FirstOrDefault();
                    }
                    finally
                    {
                        _fillingWorlds = false;
                    }
                }

                string directory = InstanceResources.DirectoryFor(instance, category, WorldBox.SelectedItem as InstanceResources.Entry);
                var entries = await Task.Run(() => InstanceResources.List(directory, category));
                if (generation != _resourceGeneration) return;
                _resourceDirectory = directory;
                LocalResourceList.ItemsSource = entries;
                LocalResourceCount.Text = $"{entries.Count} 项";
                LocalResourceStatus.Text = directory ?? "";
                EmptyResources.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                EmptyResourceLabel.Text = instance == null ? "请先在主页选择游戏版本。" :
                    directory == null ? "当前实例没有可管理的世界。进游戏创建世界后可在这里刷新。" :
                    "目录中还没有" + LocalResourceName + "。";
            }
            catch (Exception ex)
            {
                if (generation == _resourceGeneration) EmptyResourceLabel.Text = "无法读取资源：" + ex.Message;
            }
            finally
            {
                if (generation == _resourceGeneration)
                {
                    WorldBox.IsEnabled = true;
                    UpdateResourceActions();
                }
            }
        }

        private void World_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_fillingWorlds && ResourceCategory == "datapack") RefreshLocalResources(false);
        }

        private void ResourceRefresh_Click(object sender, RoutedEventArgs e) => RefreshLocalResources();
        private void LocalResourceList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateResourceActions();

        private void UpdateResourceActions()
        {
            LocalResourceActions.IsEnabled = !_changingResources && _resourceDirectory != null;
            var selected = LocalResourceList.SelectedItems.Cast<InstanceResources.Entry>().ToList();
            ResourceDeleteButton.IsEnabled = selected.Count > 0;
            ResourceEnableButton.IsEnabled = selected.Any(item => !item.Enabled);
            ResourceDisableButton.IsEnabled = selected.Any(item => item.Enabled);
        }

        private async void ResourceEnable_Click(object sender, RoutedEventArgs e) => await ToggleResourcesAsync(true);
        private async void ResourceDisable_Click(object sender, RoutedEventArgs e) => await ToggleResourcesAsync(false);

        private Task ToggleResourcesAsync(bool enabled)
        {
            string directory = _resourceDirectory;
            if (directory == null) return Task.CompletedTask;
            var items = LocalResourceList.SelectedItems.Cast<InstanceResources.Entry>()
                .Where(entry => entry.Enabled != enabled).ToList();
            return ChangeResourcesAsync(enabled ? "启用" : "禁用", items,
                entry => InstanceResources.SetEnabled(directory, entry, enabled), entry => entry.Name);
        }

        private async void ResourceImport_Click(object sender, RoutedEventArgs e)
        {
            string directory = _resourceDirectory;
            string category = ResourceCategory;
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "资源包文件 (*.zip)|*.zip", Multiselect = true };
            if (directory == null || dialog.ShowDialog(Window.GetWindow(this)) != true) return;

            await ChangeResourcesAsync("导入", dialog.FileNames, file => InstanceResources.ImportZip(file, directory, category), Path.GetFileName);
        }

        private void ResourceOpen_Click(object sender, RoutedEventArgs e)
        {
            if (_resourceDirectory == null) return;
            try
            {
                Directory.CreateDirectory(_resourceDirectory);
                System.Diagnostics.Process.Start("explorer.exe", "\"" + _resourceDirectory + "\"");
            }
            catch (Exception ex)
            {
                Say("无法打开目录：" + ex.Message, true);
            }
        }

        private async void ResourceDelete_Click(object sender, RoutedEventArgs e)
        {
            var selected = LocalResourceList.SelectedItems.Cast<InstanceResources.Entry>().ToList();
            if (selected.Count == 0 || !ConfirmWindow.Ask(Window.GetWindow(this), "移到回收站",
                $"将选中的 {selected.Count} 项资源移到回收站？", "移到回收站", true)) return;

            await ChangeResourcesAsync("移到回收站", selected, entry =>
            {
                if (entry.IsDirectory) FileSystem.DeleteDirectory(entry.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                else FileSystem.DeleteFile(entry.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            }, entry => entry.Name);
        }

        private async Task ChangeResourcesAsync<T>(string action, IEnumerable<T> items, Action<T> change, Func<T, string> name)
        {
            if (_changingResources) return;
            _changingResources = true;
            UpdateResourceActions();
            try
            {
                var results = await Task.Run(() =>
                {
                    int done = 0;
                    var errors = new List<string>();
                    foreach (T item in items)
                    {
                        try { change(item); done++; }
                        catch (Exception ex) { errors.Add(name(item) + "：" + ex.Message); }
                    }
                    return Tuple.Create(done, errors);
                });
                Say(action + $"完成 {results.Item1} 项" + (results.Item2.Count == 0 ? "。" :
                    $"，失败 {results.Item2.Count} 项。{results.Item2[0]}"), results.Item2.Count > 0);
            }
            finally
            {
                _changingResources = false;
                RefreshLocalResources();
                UpdateResourceActions();
            }
        }

        // ------------------------------------------------------------ 模组

        private async void RefreshMods()
        {
            int generation = ++_scanGeneration;
            string directory = ModsDir;
            bool needsVersion = Isolation && string.IsNullOrEmpty(VersionId);
            _scanningMods = true;
            UpdateActions();
            ModCount.Text = "";
            EmptyMods.Visibility = Visibility.Visible;
            EmptyModLabel.Text = "正在读取模组…";
            ModStatus.Text = "";
            ModList.ItemsSource = null;
            _mods = new List<InstalledMod>();
            try
            {
                var mods = needsVersion ? new List<InstalledMod>() : await Task.Run(() => ModScanner.Scan(directory));
                if (generation != _scanGeneration) return;
                _mods = mods;
                ModList.ItemsSource = _mods;
                int enabled = _mods.Count(m => m.Enabled);
                ModCount.Text = $"共 {_mods.Count} 个   ·   已启用 {enabled} 个";
                EmptyMods.Visibility = mods.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                EmptyModLabel.Text = needsVersion ? "请先选择游戏版本" : "此实例还没有安装模组";
                ModStatus.Text = needsVersion ? "选择版本后即可管理模组。" : directory;
                UpdateAllButton.IsEnabled = false;
            }
            catch (Exception ex)
            {
                if (generation != _scanGeneration) return;
                EmptyModLabel.Text = "无法读取模组";
                ModStatus.Text = ex.Message;
            }
            finally
            {
                if (generation == _scanGeneration)
                {
                    _scanningMods = false;
                    UpdateActions();
                }
            }
        }

        private void ModList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SelectionActions != null) SelectionActions.IsEnabled = ModList.SelectedItems.Count > 0;
        }

        private void ModRefresh_Click(object sender, RoutedEventArgs e)
        {
            if (!_busy) RefreshMods();
        }

        private List<InstalledMod> Selected()
        {
            var list = ModList.SelectedItems.OfType<InstalledMod>().ToList();
            if (list.Count == 0 && ModList.SelectedItem is InstalledMod single) list.Add(single);
            return list;
        }

        private void ToggleSelected(bool enable)
        {
            if (_busy) return;
            var targets = Selected();
            if (targets.Count == 0)
            {
                Say("先在列表里选一个模组。", true);
                return;
            }

            int ok = 0;
            foreach (InstalledMod mod in targets)
            {
                string path;
                if (ModScanner.SetEnabled(mod, enable, out path)) ok++;
            }
            RefreshMods();
            Say(string.Format("{0} {1}/{2} 个。", enable ? "已启用" : "已禁用", ok, targets.Count), ok != targets.Count);
        }

        private void ModEnable_Click(object sender, RoutedEventArgs e) => ToggleSelected(true);

        private void ModDisable_Click(object sender, RoutedEventArgs e) => ToggleSelected(false);

        private void ModDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var targets = Selected();
            if (targets.Count == 0)
            {
                Say("先在列表里选一个模组。", true);
                return;
            }

            string files = string.Join("\n", targets.Take(6).Select(m => m.FileName));
            if (targets.Count > 6) files += "\n另有 " + (targets.Count - 6) + " 个文件";
            if (!ConfirmWindow.Ask(Window.GetWindow(this), "删除模组",
                $"将永久删除以下 {targets.Count} 个模组文件，无法从回收站恢复。\n\n" + files, "永久删除", true)) return;

            int ok = targets.Count(m => ModScanner.Delete(m));
            RefreshMods();
            Say("已删除 " + ok + " 个模组。", ok != targets.Count);
        }

        private async void ModCheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_mods.Count == 0) return;
            var mods = _mods;
            await RunOperationAsync(ModStatus, "检查模组更新", async progress =>
            {
                string gameVersion = GameVersionProvider?.Invoke();
                string loader = ModLoaderKey();
                var summary = await Task.Run(() => ModScanner.CheckUpdates(mods, gameVersion, loader, progress));
                if (!ReferenceEquals(mods, _mods)) return null;
                ModList.Items.Refresh();
                UpdateAllButton.IsEnabled = mods.Any(m => m.UpdateAvailable);
                Say(summary.Text);
                return summary.Text + (summary.Lines.Count > 0 ? " · " + string.Join("，", summary.Lines.Take(4)) : "");
            });
        }

        private async void ModApplyUpdate_Click(object sender, RoutedEventArgs e)
        {
            var targets = _mods.Where(m => m.UpdateAvailable).ToList();
            if (targets.Count == 0) return;
            string modsDir = ModsDir;
            var mods = _mods;
            await RunOperationAsync(ModStatus, $"更新 {targets.Count} 个模组", async progress =>
            {
                int done = await Task.Run(() => ModScanner.ApplyUpdatesAsync(targets, modsDir, null, progress, CancellationToken.None));
                if (ReferenceEquals(mods, _mods)) RefreshMods();
                Say($"更新完成，共 {done}/{targets.Count} 个模组。", done != targets.Count);
                return null;
            });
        }

        private string ModLoaderKey()
        {
            string loader = LoaderProvider?.Invoke();
            if (!string.IsNullOrEmpty(loader)) return loader;

            string version;
            string game;
            string name = InstanceExporter.DescribeLoader(GameDir, VersionId, out version, out game);
            switch (name)
            {
                case "Fabric": return "fabric";
                case "Quilt": return "quilt";
                case "Forge": return "forge";
                case "NeoForge": return "neoforge";
                default: return null;
            }
        }

        // ------------------------------------------------------------ 导出

        private PackFormat CurrentFormat
        {
            get
            {
                string tag = (ExportFormatBox?.SelectedItem as ComboBoxItem)?.Tag as string ?? "zip";
                switch (tag)
                {
                    case "mrpack": return PackFormat.Mrpack;
                    case "cf": return PackFormat.CurseForgeZip;
                    default: return PackFormat.Zip;
                }
            }
        }

        private void ExportFormat_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (ExportFormatHint == null) return;
            switch (CurrentFormat)
            {
                case PackFormat.Mrpack:
                    ExportFormatHint.Text = "mods 按 sha1 去 Modrinth 反查，查到的只写链接（不进包），其余进 overrides/";
                    break;
                case PackFormat.CurseForgeZip:
                    ExportFormatHint.Text = "mods 按 murmur2 指纹去 CurseForge 反查，查不到的进 overrides/";
                    break;
                default:
                    ExportFormatHint.Text = "离线打包，安装时解压即可。";
                    break;
            }
        }

        private async void Export_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (string.IsNullOrEmpty(VersionId))
            {
                Say("先在主页选一个版本。", true);
                return;
            }
            if (!Directory.Exists(InstanceDir))
            {
                Say("实例目录不存在：" + InstanceDir, true);
                return;
            }

            PackFormat format = CurrentFormat;
            string exportName = string.IsNullOrWhiteSpace(ExportName.Text) ? VersionId : ExportName.Text.Trim();
            string safeName = string.Join("_", exportName.Split(Path.GetInvalidFileNameChars())).TrimEnd('.', ' ');
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "instance";
            string filter;
            string extension;
            switch (format)
            {
                case PackFormat.Mrpack:
                    filter = "Modrinth 整合包|*.mrpack";
                    extension = ".mrpack";
                    break;
                case PackFormat.CurseForgeZip:
                    filter = "CurseForge 整合包|*.zip";
                    extension = "-curseforge.zip";
                    break;
                default:
                    filter = "zip 压缩包|*.zip";
                    extension = "-export.zip";
                    break;
            }

            using (var dialog = new WinForms.SaveFileDialog
                   {
                       Title = "导出实例",
                       Filter = filter,
                       FileName = safeName + extension
                   })
            {
                if (dialog.ShowDialog() != WinForms.DialogResult.OK) return;

                var options = new ExportOptions
                {
                    PackName = exportName,
                    PackVersion = ExportVersion.Text.Trim(),
                    IncludeMods = ExpMods.IsChecked == true,
                    IncludeOptions = ExpOptions.IsChecked == true,
                    IncludeSaves = ExpSaves.IsChecked == true,
                    IncludeResourcePacks = ExpResourcePacks.IsChecked == true,
                    IncludeShaderPacks = ExpShaderPacks.IsChecked == true,
                    IncludeScreenshots = ExpScreenshots.IsChecked == true,
                    IncludeConfig = ExpConfig.IsChecked == true,
                    IncludeLogs = ExpLogs.IsChecked == true
                };

                string mcDir = GameDir;
                string versionId = VersionId;
                bool isolation = Isolation;
                string zipPath = dialog.FileName;
                string apiKey = CurseForgeKeyProvider?.Invoke() ?? "";

                await RunOperationAsync(ExportStatus, "导出实例", async progress =>
                {
                    var result = await Task.Run(() =>
                    {
                        if (format != PackFormat.Zip)
                            return PackExporter.Export(mcDir, versionId, isolation, zipPath, format, options, apiKey, progress);

                        var plain = InstanceExporter.Export(mcDir, versionId, isolation, zipPath, options, progress);
                        var pack = new PackExportResult
                        {
                            Path = plain.Path,
                            Format = PackFormat.Zip,
                            Entries = plain.EntryCount,
                            Bytes = plain.TotalBytes,
                            Overrides = plain.EntryCount
                        };
                        pack.Warnings.AddRange(plain.Warnings);
                        return pack;
                    });
                    Say($"导出完成，{result.FormatName}（{result.Entries} 项）→ {zipPath}");
                    return result.Text;
                });
            }
        }

        // ------------------------------------------------------------ 崩溃分析
        private void CrashFullscreen_Click(object sender, RoutedEventArgs e)
        {
            var window = new Window
            {
                Owner = Window.GetWindow(this),
                Title = "崩溃分析结果",
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                WindowState = WindowState.Maximized,
                ShowInTaskbar = false
            };
            window.SetResourceReference(BackgroundProperty, "BgBrush");
            var panel = new DockPanel { Margin = new Thickness(20) };
            var close = new Button
            {
                Content = "退出全屏（Esc）",
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 0, 12),
                IsCancel = true
            };
            DockPanel.SetDock(close, Dock.Top);
            panel.Children.Add(close);
            var output = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalContentAlignment = VerticalAlignment.Top,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = CrashOutput.FontFamily,
                FontSize = CrashOutput.FontSize,
                Padding = CrashOutput.Padding
            };
            System.Windows.Automation.AutomationProperties.SetName(output, window.Title);
            output.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(TextBox.Text))
            {
                Source = CrashOutput,
                Mode = System.Windows.Data.BindingMode.OneWay
            });
            panel.Children.Add(output);
            window.Content = panel;
            window.Loaded += (s, args) => output.Focus();
            window.ShowDialog();
        }


        private async void CrashAnalyze_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            if (string.IsNullOrEmpty(VersionId))
            {
                Say("请先选择需要分析的实例。", true);
                return;
            }
            bool useAi = Equals(button.Tag, "ai");
            if (_analyzingCrash) return;
            var ai = useAi ? AiConfigProvider?.Invoke() : null;
            Uri endpoint = null;
            if (useAi)
            {
                try
                {
                    endpoint = CrashAi.Endpoint(ai?.Item1);
                    if (string.IsNullOrWhiteSpace(ai?.Item3))
                        throw new InvalidOperationException("请在下载与资源设置中填写模型名称。");
                }
                catch (InvalidOperationException ex)
                {
                    CrashOutput.Text = ex.Message;
                    return;
                }
                if (!ConfirmWindow.Ask(Window.GetWindow(this), "发送日志片段",
                    "将经过筛选和脱敏的日志片段发送至 " + endpoint.GetLeftPart(UriPartial.Authority) + " 进行 AI 分析。", "发送并分析")) return;
            }
            _analyzingCrash = true;
            button.IsEnabled = false;
            CrashOutput.Text = "正在读取日志…";
            string instance = InstanceDir;
            string mcDir = useAi && Isolation ? instance : GameDir;
            string requested = _lastInstance;
            try
            {
                var analysis = await Task.Run(() => CrashAnalyzer.Analyze(instance, mcDir));
                if (_lastInstance != requested) return;
                CrashOutput.Text = analysis.Text;
                if (useAi && analysis.HasSource)
                {
                    CrashOutput.AppendText("\n正在等待 AI 分析…");
                    try
                    {
                        string answer = await CrashAi.AnalyzeAsync(ai, analysis);
                        if (_lastInstance == requested) CrashOutput.Text = analysis.Text + "\nAI 分析\n" + answer;
                    }
                    catch (Exception ex)
                    {
                        if (_lastInstance == requested) CrashOutput.Text = analysis.Text + "\nAI 分析失败：" + ex.Message;
                        return;
                    }
                }
                if (_lastInstance != requested) return;
                Say(analysis.HasSource ? "分析结果：" + analysis.TopTitle : "未找到崩溃日志。", !analysis.HasSource);
            }
            catch (Exception ex)
            {
                if (_lastInstance != requested) return;
                CrashOutput.Text = "分析失败：" + ex.Message;
                Say("崩溃分析失败：" + ex.Message, true);
            }
            finally
            {
                _analyzingCrash = false;
                button.IsEnabled = true;
            }
        }

    }
}
