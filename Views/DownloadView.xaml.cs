using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using XCraft.Core;
using XCraft.Themes;

namespace XCraft.Views
{
    public class LoaderOption
    {
        public LoaderKind Kind { get; set; }
        public string Name { get; set; }
        public override string ToString() => Name;
    }

    public partial class DownloadView : UserControl
    {
        public Func<string> GameDirProvider { get; set; }
        public Func<string> JavaPathProvider { get; set; }
        public Func<int, string> GameJavaProvider { get; set; }
        public Func<List<GameDirEntry>> GameDirsProvider { get; set; }
        public Func<string> CurseForgeKeyProvider { get; set; }
        public Func<GameVersion, bool> IsolationProvider { get; set; }
        public Func<bool, bool, bool> NewIsolationProvider { get; set; }
        public Action<string, string, bool> RecordInstallIsolation { get; set; }

        private bool IsolateNew(bool modded, bool preview) =>
            NewIsolationProvider?.Invoke(modded, preview) ?? IsolationProvider?.Invoke(null) ?? false;
        public Func<List<GameVersion>> InstancesProvider { get; set; }
        public Func<GameVersion> SelectedInstanceProvider { get; set; }
        public Action<string, bool> Report { get; set; }
        public Action OnInstalled { get; set; }
        public Action OnJavaChanged { get; set; }
        internal Func<List<ResourceFavorite>> FavoritesProvider { get; set; }
        internal Action SaveFavorites { get; set; }

        private List<OptiFineVersion> _optiFineVersions;
        private OptiFineVersion _selectedOptiFine;
        private Task<List<OptiFineVersion>> _optiFineRequest;
        private int _optiFineGeneration;
        private List<JavaEntry> _localJava = new List<JavaEntry>();

        private readonly List<RemoteVersion> _manifest = new List<RemoteVersion>();
        private const int SearchPageSize = 24;
        private readonly ObservableCollection<object> _searchResults = new ObservableCollection<object>();
        private readonly HashSet<string> _resultIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly DispatcherTimer _searchDelay = new DispatcherTimer();
        private CancellationTokenSource _pageRequest;
        private int? _nextOffset;
        private bool _pageFailed;
        private bool _loadingManifest;
        private bool _fillingFilters;
        private const string AnyGame = "不限版本";
        private const string AnyLoader = "不限加载器";
        private string ResourceGame => ResourceGameBox.SelectedItem is string game && game != AnyGame ? game : null;
        private UiProgress<Tuple<double, string>> _progress;
        private bool _manifestReady;
        private bool _busy;
        public bool InstallationInProgress => _busy;
        public Func<bool> CanInstall { get; set; }
        private CancellationTokenSource _cts;
        private string _category = "vanilla";
        private int _loaderGeneration;
        private int _worldGeneration;
        private string _preferredDataWorld;
        private int _sourceBeforeWorld;

        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            { "vanilla", "游戏本体" }, { "modpack", "整合包" }, { "mod", "模组" },
            { "resourcepack", "资源包" }, { "shader", "光影" }, { "datapack", "数据包" }, { "world", "地图" }
        };

        public DownloadView()
        {
            InitializeComponent();
            SearchList.ItemsSource = _searchResults;
            _searchDelay.Tick += (s, e) =>
            {
                _searchDelay.Stop();
                _ = LoadSearchPageAsync();
            };
            IsVisibleChanged += (s, e) =>
            {
                if (IsVisible && IsResourceCategory && _pageRequest == null && !_pageFailed && _searchResults.Count == 0)
                    QueueSearch();
            };
            VanillaFilter.ItemsSource = new[] { "全部", "正式版", "快照" };
            VanillaFilter.SelectedIndex = 1;
            SourceBox.ItemsSource = new[] { "Modrinth", "CurseForge" };
            SourceBox.SelectedIndex = 0;
            ResourceGameBox.ItemsSource = new[] { AnyGame };
            ResourceGameBox.SelectedIndex = 0;
            ResourceLoaderBox.ItemsSource = new[] { AnyLoader, "Fabric", "Forge", "NeoForge", "Quilt" };
            ResourceLoaderBox.SelectedIndex = 0;
            LoaderKindBox.ItemsSource = new[]
            {
                new LoaderOption { Kind = LoaderKind.None, Name = "原版（不装加载器）" },
                new LoaderOption { Kind = LoaderKind.Fabric, Name = "Fabric" },
                new LoaderOption { Kind = LoaderKind.Forge, Name = "Forge" },
                new LoaderOption { Kind = LoaderKind.NeoForge, Name = "NeoForge" }
            };
            LoaderKindBox.SelectedIndex = 0;
            LoaderTip.Text = "原版只安装官方游戏文件。需要模组时，请选择对应的加载器。";
            Loaded += (s, e) =>
            {
                if (TargetDirBox.Items.Count == 0) FillTargetDirs();
                if (!_manifestReady) _ = LoadManifestAsync();
            };
        }

        /// <summary>安装目标默认跟随当前游戏目录。</summary>
        internal void HideMapCategory() =>
            CategoryList.Items.Remove(CategoryList.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "world")));

        internal void UseMapCategory()
        {
            CategoryBar.Visibility = Visibility.Collapsed;
            SelectCategory("world");
            FillTargetDirs();
        }

        public void FillTargetDirs()
        {
            var dirs = GameDirsProvider?.Invoke();
            if (dirs == null || dirs.Count == 0)
            {
                TargetDirBox.ItemsSource = null;
                PackDirectoryBox.ItemsSource = null;
                return;
            }

            string preferred = (TargetDirBox.SelectedItem as GameDirEntry)?.Path ?? GameDirProvider?.Invoke();
            TargetDirBox.ItemsSource = null;
            TargetDirBox.ItemsSource = dirs;
            TargetDirBox.SelectedItem = dirs.FirstOrDefault(d =>
                string.Equals(d.Path, preferred, StringComparison.OrdinalIgnoreCase)) ?? dirs[0];
            var packPath = (PackDirectoryBox.SelectedItem as GameDirEntry)?.Path ?? GameDirProvider?.Invoke();
            PackDirectoryBox.ItemsSource = null;
            PackDirectoryBox.ItemsSource = dirs;
            PackDirectoryBox.SelectedItem = dirs.FirstOrDefault(d =>
                string.Equals(d.Path, packPath, StringComparison.OrdinalIgnoreCase)) ?? dirs[0];
        }

        /// <summary>供调试直接选加载器类型。</summary>
        public void SelectLoader(string kindName)
        {
            LoaderKind kind;
            if (!Enum.TryParse(kindName, true, out kind)) return;
            foreach (object item in LoaderKindBox.Items)
            {
                var option = item as LoaderOption;
                if (option != null && option.Kind == kind)
                {
                    LoaderKindBox.SelectedItem = option;
                    return;
                }
            }
        }

        /// <summary>供外部/调试直接切分类。</summary>
        public void SelectCategory(string tag, string world = null, GameVersion instance = null)
        {
            foreach (object item in CategoryList.Items)
            {
                if (item is ListBoxItem li && string.Equals(li.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                {
                    CategoryList.SelectedItem = li;
                    if (_category == "mod" && _manifestReady) SelectInstalledGame();
                    if (instance != null)
                    {
                        RefreshTarget();
                        var match = DetailInstanceBox.Items.OfType<GameVersion>().FirstOrDefault(v =>
                            v.Id == instance.Id && string.Equals(v.Root, instance.Root, StringComparison.OrdinalIgnoreCase));
                        if (match != null) DetailInstanceBox.SelectedItem = match;
                    }
                    if (_category == "datapack" && world != null)
                    {
                        _preferredDataWorld = world;
                        RefreshWorldTargets(world);
                    }
                    return;
                }
            }
        }

        // ---------------------------------------------------------------- 数据

        private void RefreshManifest_Click(object sender, RoutedEventArgs e) => _ = LoadManifestAsync();

        private async Task LoadManifestAsync()
        {
            if (_loadingManifest) return;
            _loadingManifest = true;
            ManifestRefreshButton.IsEnabled = false;
            ManifestMessage.Text = "正在获取版本列表…";
            RetryButton.Visibility = Visibility.Collapsed;
            if (!_busy && _category == "vanilla") TaskText.Text = "正在获取官方版本列表…";
            try
            {
                var list = await Task.Run(() => GameDownloader.FetchVersions());
                if (list.Count == 0) throw new InvalidOperationException("官方版本列表为空。");
                _manifest.Clear();
                _manifest.AddRange(list);
                _manifestReady = true;
                FillVanilla();
                FillResourceGames();
            }
            catch (Exception ex)
            {
                if (!_manifestReady)
                {
                    ManifestMessage.Text = "暂时无法获取官方版本列表";
                    RetryButton.Visibility = Visibility.Visible;
                }
                if (!_busy && _category == "vanilla") TaskText.Text = "获取失败，请检查网络或下载源。";
                Report?.Invoke("获取版本列表失败：" + ex.Message, true);
            }
            finally
            {
                _loadingManifest = false;
                ManifestRefreshButton.IsEnabled = true;
            }
        }

        private void VersionSearch_Changed(object sender, TextChangedEventArgs e)
        {
            if (VersionPlaceholder != null)
                VersionPlaceholder.Visibility = VersionSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_manifestReady) FillVanilla();
        }

        private void FillVanilla()
        {
            int mode = VanillaFilter.SelectedIndex;
            string term = VersionSearch.Text.Trim();
            IEnumerable<RemoteVersion> source = _manifest;
            if (mode == 1) source = source.Where(v => v.Type == "release");
            else if (mode == 2) source = source.Where(v => v.Type == "snapshot");
            if (term.Length > 0) source = source.Where(v => v.Id.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
            var list = source.ToList();
            string keep = (RemoteList.SelectedItem as RemoteVersion)?.Id;
            RemoteList.ItemsSource = list;
            RemoteList.SelectedItem = list.FirstOrDefault(v => string.Equals(v.Id, term, StringComparison.OrdinalIgnoreCase))
                ?? list.FirstOrDefault(v => v.Id == keep) ?? list.FirstOrDefault();
            if (RemoteList.SelectedItem != null) RemoteList.ScrollIntoView(RemoteList.SelectedItem);
            ManifestEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ManifestMessage.Text = "没有匹配的版本，请调整筛选条件。";
            RetryButton.Visibility = Visibility.Collapsed;
            if (!_busy && _category == "vanilla") TaskText.Text = $"共 {list.Count} 个版本";
            UpdateActionState();
        }

        private void FillResourceGames()
        {
            var releases = _manifest.Where(v => v.Type == "release").Select(v => v.Id).ToList();
            string keep = ResourceGameBox.SelectedItem as string;
            bool firstLoad = ResourceGameBox.Items.Count <= 1;
            releases.Insert(0, AnyGame);

            _fillingFilters = true;
            try
            {
                ResourceGameBox.ItemsSource = releases;
                ResourceGameBox.SelectedItem = releases.Contains(keep) ? keep : AnyGame;
            }
            finally
            {
                _fillingFilters = false;
            }
            if (!firstLoad && _category != "vanilla" && keep != ResourceGameBox.SelectedItem as string)
                ResetSearch();
        }

        private void SelectInstalledGame()
        {
            string id = SelectedInstanceProvider?.Invoke()?.MinecraftVersion;
            if (string.IsNullOrEmpty(id)) return;
            string game = ResourceGameBox.Items.OfType<string>().FirstOrDefault(version =>
                id.Equals(version, StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith(version + "-", StringComparison.OrdinalIgnoreCase));
            if (game != null) ResourceGameBox.SelectedItem = game;
        }

        private void VanillaFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_manifestReady) return;
            FillVanilla();
        }

        private void RemoteList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_manifestReady) return;
            _ = RefreshLoadersAsync();
        }

        private void LoaderKind_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // 安装本体时顺带设置模组筛选，反向筛选不改变已经选好的安装方案。
            if (LoaderKindBox.SelectedItem is LoaderOption option)
                ResourceLoaderBox.SelectedItem = option.Kind == LoaderKind.None ? AnyLoader : option.Name;
            if (!_manifestReady) return;
            _ = RefreshLoadersAsync();
        }

        /// <summary>只列出与该游戏版本兼容的加载器版本。</summary>
        private async Task RefreshLoadersAsync()
        {
            int generation = ++_loaderGeneration;
            var remote = RemoteList.SelectedItem as RemoteVersion;
            var option = LoaderKindBox.SelectedItem as LoaderOption;
            InstallTitle.Text = remote == null ? "请选择游戏版本" : "Minecraft " + remote.Id;
            InstallSubtitle.Text = remote?.SubText ?? "Minecraft Java 版";
            OptiFineOptions.Visibility = remote != null && option?.Kind == LoaderKind.Forge
                ? Visibility.Visible : Visibility.Collapsed;
            OptiFineBox.IsChecked = false;
            OptiFineBox.IsEnabled = false;
            LoaderVersionBox.IsEnabled = false;
            LoaderVersionBox.ItemsSource = null;
            LoaderPlaceholder.Visibility = Visibility.Visible;
            LoaderPlaceholder.Text = "无需选择";
            UpdateActionState();
            if (remote == null || option == null)
            {
                LoaderTip.Text = "";
                return;
            }
            if (option.Kind == LoaderKind.None)
            {
                LoaderTip.Text = "原版只安装官方游戏文件。需要模组时，请选择对应的加载器。";
                return;
            }

            LoaderPlaceholder.Text = "查询中…";
            LoaderTip.Text = $"正在查询 {remote.Id} 支持的 {option.Name} 版本…";
            // 快速输入版本号或按方向键时，只查询最后一次选择。
            await Task.Delay(180);
            if (generation != _loaderGeneration) return;
            List<LoaderResolver.LoaderVersionOption> versions;
            try
            {
                versions = await Task.Run(() => LoaderResolver.FetchOptions(option.Kind, remote.Id));
            }
            catch (Exception ex)
            {
                if (generation != _loaderGeneration) return;
                LoaderPlaceholder.Text = "查询失败";
                LoaderTip.Text = "查询失败：" + ex.Message;
                return;
            }
            if (generation != _loaderGeneration) return;

            LoaderVersionBox.ItemsSource = versions;
            LoaderVersionBox.IsEnabled = versions.Count > 0;
            if (versions.Count > 0)
            {
                var recommended = versions.FirstOrDefault(v => v.IsRecommended) ?? versions[0];
                LoaderVersionBox.SelectedItem = recommended;
                LoaderTip.Text = $"{remote.Id} 可用的 {option.Name} 版本：{versions.Count} 个，" +
                                 $"推荐 {recommended.Version}（正式版）。";
            }
            else
            {
                LoaderPlaceholder.Text = "暂无可用版本";
                LoaderTip.Text = option.Kind == LoaderKind.NeoForge
                    ? $"{remote.Id} 没有可用的 NeoForge（NeoForge 只支持 1.20.2 及以后）。"
                    : $"{remote.Id} 没有可用的 {option.Name} 版本，换个游戏版本或换个加载器。";
            }
        }

        private void LoaderVersion_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LoaderPlaceholder == null) return;
            LoaderPlaceholder.Visibility = LoaderVersionBox.SelectedItem == null ? Visibility.Visible : Visibility.Collapsed;
            OptiFineBox.IsEnabled = (LoaderKindBox.SelectedItem as LoaderOption)?.Kind == LoaderKind.Forge &&
                LoaderVersionBox.SelectedItem != null;
            _ = RefreshOptiFineAsync();
            UpdateActionState();
        }

        private void OptiFine_Changed(object sender, RoutedEventArgs e)
            => _ = RefreshOptiFineAsync(OptiFineBox.IsChecked == true);

        private async Task RefreshOptiFineAsync(bool chooseCompatibleForge = false)
        {
            if (OptiFineHint == null) return;
            int generation = ++_optiFineGeneration;
            _selectedOptiFine = null;
            OptiFineHint.Text = "";
            UpdateActionState();
            if (OptiFineBox.IsChecked != true || RemoteList.SelectedItem is not RemoteVersion remote ||
                LoaderVersionBox.SelectedItem is not LoaderResolver.LoaderVersionOption forge) return;

            OptiFineHint.Text = "正在查询兼容版本…";
            try
            {
                if (_optiFineVersions == null)
                {
                    if (_optiFineRequest == null) _optiFineRequest = Task.Run(() => OptiFine.FetchList());
                    var request = _optiFineRequest;
                    try { _optiFineVersions = await request; }
                    finally { if (_optiFineRequest == request) _optiFineRequest = null; }
                }
                if (generation != _optiFineGeneration) return;
                var versions = OptiFine.FilterForGame(_optiFineVersions, remote.Id)
                    .OrderBy(version => version.IsPreview)
                    .ThenByDescending(version => version.Patch, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _selectedOptiFine = versions.FirstOrDefault(version => OptiFine.FitsForge(version, forge.Version));
                if (_selectedOptiFine == null && chooseCompatibleForge)
                {
                    var forgeOptions = LoaderVersionBox.Items.OfType<LoaderResolver.LoaderVersionOption>();
                    var compatible = versions.Select(version =>
                            forgeOptions.FirstOrDefault(candidate => OptiFine.FitsForge(version, candidate.Version)))
                        .FirstOrDefault(candidate => candidate != null);
                    if (compatible != null)
                    {
                        LoaderVersionBox.SelectedItem = compatible;
                        Report?.Invoke("已选择与 OptiFine 兼容的 Forge " + compatible.Version + "。", false);
                        return;
                    }
                }

                OptiFineHint.Text = _selectedOptiFine?.DisplayName ??
                    "当前 Forge 没有兼容的 OptiFine，可重新勾选以自动匹配。";
            }
            catch (Exception ex)
            {
                if (generation == _optiFineGeneration) OptiFineHint.Text = "查询失败，可重新勾选重试。" + ex.Message;
            }
            finally
            {
                if (generation == _optiFineGeneration) UpdateActionState();
            }
        }

        private bool IsResourceCategory => _category != "vanilla" && _category != "java";

        private void UpdateActionState()
        {
            if (ActionButton == null) return;
            bool vanilla = _category == "vanilla";
            var loader = LoaderKindBox.SelectedItem as LoaderOption;
            bool available = vanilla
                ? RemoteList.SelectedItem != null && (loader?.Kind == LoaderKind.None || LoaderVersionBox.SelectedItem != null)
                : _category == "java" ? SelectedJavaMajor > 0 && JavaDistributionAvailable && InstalledJava == null
                : SearchList.SelectedItem != null;
            if (vanilla && OptiFineBox.IsChecked == true) available &= _selectedOptiFine != null;
            bool java = _category == "java";
            ImportPackButton.IsEnabled = !_busy;
            ActionButton.IsEnabled = !_busy && vanilla && available;
            ActionButton.Visibility = vanilla ? Visibility.Visible : Visibility.Collapsed;
            JavaDownloadButton.IsEnabled = java && !_busy && available;
            TaskFooter.Visibility = vanilla || _busy ? Visibility.Visible : Visibility.Collapsed;
            bool targetReady = _category == "modpack" || (DetailInstance != null
                && (_category != "datapack" || DataWorldBox?.SelectedItem != null));
            if (DetailDownloadButton != null)
                DetailDownloadButton.IsEnabled = !_busy && targetReady && DetailVersionBox.SelectedItem != null;
            if (ProjectPageButton != null)
                ProjectPageButton.IsEnabled = _detail != null || _cfDetail != null;
            if (FavoriteButton != null)
            {
                string url = DetailProjectUrl();
                FavoriteButton.IsEnabled = url != null && FavoritesProvider != null;
                FavoriteButton.Content = FavoritesProvider?.Invoke().Any(item => item.Url == url) == true ? "取消收藏" : "收藏";
            }
        }

        // ---------------------------------------------------------------- 分类

        private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CategoryList == null || VanillaPanel == null || ActionButton == null) return;
            bool wasWorld = _category == "world";
            _category = (CategoryList.SelectedItem as ListBoxItem)?.Tag as string ?? "vanilla";
            if (_category == "world" && !wasWorld)
            {
                _sourceBeforeWorld = SourceBox.SelectedIndex;
                SourceBox.SelectedIndex = 1;
                SourceBox.IsEnabled = false;
            }
            else if (wasWorld && _category != "world")
            {
                SourceBox.IsEnabled = true;
                SourceBox.SelectedIndex = _sourceBeforeWorld;
            }
            bool vanilla = _category == "vanilla";
            VanillaPanel.Visibility = vanilla ? Visibility.Visible : Visibility.Collapsed;
            ResourcePanel.Visibility = IsResourceCategory ? Visibility.Visible : Visibility.Collapsed;
            JavaPanel.Visibility = _category == "java" ? Visibility.Visible : Visibility.Collapsed;
            GameTargetRow.Visibility = vanilla ? Visibility.Visible : Visibility.Collapsed;
            TaskText.Text = "";
            if (_category == "java")
            {
                _ = RefreshJavaAsync();
            }
            ImportPackButton.Visibility = PackDirectoryBox.Visibility = _category == "modpack" ? Visibility.Visible : Visibility.Collapsed;
            ResourceLoaderBox.Visibility = _category == "mod" ? Visibility.Visible : Visibility.Collapsed;
            ResetSearch();
            RefreshTarget();
            if (vanilla)
                TaskText.Text = _manifestReady ? $"共 {RemoteList.Items.Count} 个版本" : ManifestMessage.Text;
            Motion.Enter(vanilla ? (FrameworkElement)VanillaPanel : IsResourceCategory ? ResourcePanel : JavaPanel);
        }

        private void ResourceFilter_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_fillingFilters && IsResourceCategory) ResetSearch();
        }

        public void RefreshResourceSearch()
        {
            if (IsResourceCategory) ResetSearch();
        }

        private void ResetSearch(int delay = 1)
        {
            if (SearchFooter == null) return;
            _searchDelay.Stop();
            var previous = _pageRequest;
            _pageRequest = null;
            previous?.Cancel();
            _nextOffset = null;
            _pageFailed = false;
            _resultIds.Clear();
            _searchResults.Clear();
            HideDetail();
            SearchEmpty.Visibility = Visibility.Visible;
            SearchFooter.Text = "";
            RetrySearchPage.Visibility = Visibility.Collapsed;
            if (!IsResourceCategory) return;

            string name = Names[_category];
            string source = SourceBox.SelectedItem as string ?? "Modrinth";

            ResourceTitle.Text = "查找" + name;
            ResourceDescription.Text = _category == "modpack" ? "可直接搜索整合包，或导入本地 .mrpack 和 .zip 文件。"
                : _category == "world" ? "从 CurseForge 下载 Java 版地图到所选实例的存档目录。"
                : "点击项目，在右侧选择安装目标和资源版本。";
            SearchPrompt.Text = "正在搜索 " + source + "…";
            UpdateTargetHint();
            QueueSearch(delay);
        }

        private void QueueSearch(int delay = 1)
        {
            _nextOffset = 0;
            _searchDelay.Stop();
            _searchDelay.Interval = TimeSpan.FromMilliseconds(delay);
            _searchDelay.Start();
        }

        private void TargetDir_Changed(object sender, SelectionChangedEventArgs e) => UpdateActionState();

        private GameVersion DetailInstance => DetailInstanceBox?.SelectedItem as GameVersion;
        private bool _fillingInstances;

        private void DetailInstance_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_fillingInstances || DetailTargetHint == null) return;
            if (_category == "datapack") RefreshWorldTargets();
            else UpdateTargetHint();
            if (_detail != null) FillModrinthVersions(_detail);
            if (_cfDetail != null) _ = FillCurseForgeVersionsAsync(_cfDetail);
            UpdateActionState();
        }

        private void DataWorld_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (DataWorldBox.SelectedValue is string world) _preferredDataWorld = world;
            UpdateTargetHint();
            UpdateActionState();
        }

        public void RefreshTarget()
        {
            if (DetailInstanceBox == null || DataWorldTarget == null) return;
            DataWorldTarget.Visibility = _category == "datapack" ? Visibility.Visible : Visibility.Collapsed;
            DetailInstanceTarget.Visibility = _category == "modpack" ? Visibility.Collapsed : Visibility.Visible;
            var keep = DetailInstance ?? SelectedInstanceProvider?.Invoke();
            var instances = InstancesProvider?.Invoke();
            if (!ReferenceEquals(instances, DetailInstanceBox.ItemsSource))
            {
                _fillingInstances = true;
                try
                {
                    DetailInstanceBox.ItemsSource = instances;
                    DetailInstanceBox.SelectedItem = instances?.FirstOrDefault(v => v.Id == keep?.Id &&
                        string.Equals(v.Root, keep.Root, StringComparison.OrdinalIgnoreCase))
                        ?? instances?.FirstOrDefault();
                }
                finally
                {
                    _fillingInstances = false;
                }
                if (DetailPanel.Visibility == Visibility.Visible) DetailInstance_Changed(this, null);
            }
            UpdateTargetHint();
            UpdateActionState();
        }

        private async void RefreshWorldTargets(string preferred = null)
        {
            int generation = ++_worldGeneration;
            var instance = DetailInstance;
            string instanceDir = instance == null ? null : InstanceExporter.InstanceDir(instance.Root, instance.Id,
                IsolationProvider?.Invoke(instance) ?? false);
            string keep = preferred ?? _preferredDataWorld;
            DataWorldBox.ItemsSource = null;
            UpdateTargetHint();
            UpdateActionState();
            try
            {
                var worlds = await Task.Run(() => InstanceResources.Worlds(instanceDir));
                if (generation != _worldGeneration || _category != "datapack") return;
                DataWorldBox.ItemsSource = worlds;
                DataWorldBox.SelectedItem = worlds.FirstOrDefault(w => w.Path == keep) ??
                    (worlds.Count == 1 ? worlds[0] : null);
                UpdateTargetHint();
                UpdateActionState();
            }
            catch (Exception ex)
            {
                if (generation == _worldGeneration && _category == "datapack")
                    DetailTargetHint.Text = "无法读取世界：" + ex.Message;
            }
        }

        private string ResourceDirectory(GameVersion instance)
        {
            if (instance == null) return null;
            bool isolation = IsolationProvider?.Invoke(instance) ?? false;
            if (_category == "world")
                return Path.Combine(InstanceExporter.InstanceDir(instance.Root, instance.Id, isolation), "saves");
            if (_category != "datapack") return ModInstaller.TargetDir(instance.Root, _category, isolation, instance.Id);
            return InstanceResources.DirectoryFor(InstanceExporter.InstanceDir(instance.Root, instance.Id, isolation),
                _category, DataWorldBox.SelectedItem as InstanceResources.Entry);
        }

        public void UpdateTargetHint()
        {
            if (DetailTargetHint == null || !IsResourceCategory) return;
            string dir = ResourceDirectory(DetailInstance);
            DetailTargetHint.Text = _category == "modpack" ? "安装后会创建新实例。"
                : DetailInstance == null ? "请先安装一个游戏实例。"
                : dir == null ? "请选择实例中的一个世界。" : dir;
        }

        // ---------------------------------------------------------------- 资源搜索

        private string CurrentProjectType => _category == "vanilla" ? null : _category;

        private string CurrentLoaderName => _category == "mod" && ResourceLoaderBox.SelectedItem is string name
            && name != AnyLoader ? name.ToLowerInvariant() : null;

        private void SearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            Search_Click(sender, e);
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_category != "vanilla") ResetSearch(230);
        }

        private void Search_Click(object sender, RoutedEventArgs e) => ResetSearch();

        private void RetrySearchPage_Click(object sender, RoutedEventArgs e) => _ = LoadSearchPageAsync();

        private void SearchList_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.VerticalChange > 0 && e.ExtentHeight - e.ViewportHeight - e.VerticalOffset <= 150 && !_pageFailed)
                _ = LoadSearchPageAsync();
        }

        private void SearchList_MouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (e.Delta < 0 && !_pageFailed &&
                SearchList.Template.FindName("ListScroll", SearchList) is ScrollViewer viewer &&
                viewer.ScrollableHeight - viewer.VerticalOffset <= 8)
                _ = LoadSearchPageAsync();
        }

        private async Task LoadSearchPageAsync()
        {
            if (!_nextOffset.HasValue || _pageRequest != null || !IsVisible) return;
            string type = CurrentProjectType;
            if (string.IsNullOrEmpty(type)) return;

            int offset = _nextOffset.Value;
            string query = ZhNames.SearchTerm(SearchBox.Text.Trim());
            string game = ResourceGame;
            string loader = CurrentLoaderName;
            string source = SourceBox.SelectedItem as string ?? "Modrinth";

            using (var request = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
            {
                _pageRequest = request;
                _pageFailed = false;
                RetrySearchPage.Visibility = Visibility.Collapsed;
                SearchFooter.Text = offset == 0 ? "正在加载首批结果…" : "正在加载更多…";
                try
                {
                    if (source == "CurseForge")
                    {
                        var page = await CurseForge.SearchPageAsync(CurseForgeKeyProvider?.Invoke(), query,
                            type, game, loader, offset, SearchPageSize, request.Token);
                        if (_pageRequest != request) return;
                        AppendResults(page, item => item.Id.ToString());
                    }
                    else
                    {
                        var page = await Modrinth.SearchPageAsync(query, type, game, loader, offset,
                            SearchPageSize, request.Token);
                        if (_pageRequest != request) return;
                        AppendResults(page, item => item.Id);
                    }

                    SearchEmpty.Visibility = _searchResults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    SearchPrompt.Text = "没有匹配的资源，试试其他关键词或版本。";
                    SearchFooter.Text = $"已加载 {_searchResults.Count} 项" +
                        (_nextOffset.HasValue ? " · 下滑加载更多" : " · 已到底");
                }
                catch (Exception ex)
                {
                    if (_pageRequest != request) return;
                    _pageFailed = true;
                    SearchPrompt.Text = "搜索失败，请检查下载源后重试。";
                    SearchFooter.Text = ex is OperationCanceledException ? "请求超时，请重试。" : ex.Message;
                    RetrySearchPage.Visibility = Visibility.Visible;
                }
                finally
                {
                    if (_pageRequest == request) _pageRequest = null;
                }
            }
        }

        private void AppendResults<T>(ResourcePage<T> page, Func<T, string> getId)
        {
            _nextOffset = page.NextOffset;
            foreach (T item in page.Items)
            {
                if (_resultIds.Add(getId(item))) _searchResults.Add(item);
            }
        }

        // ------------------------------------------------------------ 项目详情

        private ModrinthDetail _detail;
        private CurseForge.CfProject _cfDetail;
        private int _fileGeneration;
        private int _detailGeneration;

        private async void SearchList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateActionState();
            if (SearchList?.SelectedItem is ModrinthProject project)
                await LoadDetailAsync(project);
            else if (SearchList?.SelectedItem is CurseForge.CfProject cfProject)
            {
                OpenDetail(cfProject.DisplayName, cfProject.DisplayDescription, cfProject.DownloadsText, cfProject.IconUrl);
                _cfDetail = cfProject;
                DetailAuthor.Text = cfProject.Author;
                await FillCurseForgeVersionsAsync(cfProject);
            }
            else HideDetail();
        }

        /// <summary>调试：跳过搜索直接把某个项目塞进详情面板（截图用）。</summary>
        public void ShowDetailProbe(string projectId)
        {
            if (string.IsNullOrEmpty(projectId)) return;
            var probe = new ModrinthProject { Id = projectId, Title = projectId, Description = "加载中…" };
            _ = LoadDetailAsync(probe);
        }

        private void HideDetail()
        {
            _detail = null;
            _cfDetail = null;
            ++_detailGeneration;
            ++_fileGeneration;
            if (DetailPanel != null)
            {
                Motion.StopEnter(DetailPanel);
                DetailPanel.Visibility = Visibility.Collapsed;
                DetailColumn.MinWidth = 0;
                DetailColumn.Width = new GridLength(0);
            }
            UpdateActionState();
        }

        private void CloseDetail_Click(object sender, RoutedEventArgs e)
        {
            if (SearchList.SelectedItem != null) SearchList.UnselectAll();
            else HideDetail();
            SearchList.Focus();
        }

        private void OpenDetail(string name, string description, string downloads, string icon)
        {
            ++_detailGeneration;
            ++_fileGeneration;
            DetailScroll.ScrollToTop();
            _detail = null;
            _cfDetail = null;
            bool opening = DetailPanel.Visibility != Visibility.Visible;
            DetailColumn.Width = new GridLength(9, GridUnitType.Star);
            DetailColumn.MinWidth = 314;
            DetailPanel.Visibility = Visibility.Visible;
            if (opening) Motion.Enter(DetailPanel, x: 12, y: 0, duration: 185);
            DetailTitle.Text = name;
            DetailAuthor.Text = "加载中…";
            DetailDesc.Text = description;
            DetailStats.Text = downloads + " 次下载";
            DetailTags.Text = "";
            DetailLoaders.Text = "";
            DetailVersions.Text = "";
            DetailLatest.Text = "";
            DetailLinks.Text = "";
            DetailStatus.Text = "正在获取项目详情…";
            SearchThumbnail.SetUrl(DetailIcon, icon);
            DetailVersionBox.ItemsSource = null;
            DetailVersionInfo.Text = "";
            RefreshTarget();
            if (_category == "datapack") RefreshWorldTargets();
            UpdateActionState();

        }

        private async Task LoadDetailAsync(ModrinthProject project)
        {
            if (DetailPanel == null || project == null) return;
            OpenDetail(project.DisplayName, project.DisplayDescription, project.DownloadsText, project.IconUrl);
            int generation = _detailGeneration;

            try
            {
                await Task.Delay(125);
                if (generation != _detailGeneration) return;
                var detail = await ModrinthDetails.GetAsync(project.Id);
                if (generation != _detailGeneration) return;
                if (detail == null)
                {
                    DetailStatus.Text = "没取到项目详情。";
                    return;
                }
                _detail = detail;
                ApplyDetail(detail);
            }
            catch (Exception ex)
            {
                if (generation != _detailGeneration) return;
                DetailStatus.Text = "取详情失败：" + ex.Message;
            }
        }

        private void ApplyDetail(ModrinthDetail detail)
        {
            DetailTitle.Text = ZhNames.DisplayName(detail.Slug, detail.Title);
            DetailAuthor.Text = detail.AuthorText + "  ·  " + detail.TypeText;
            DetailStats.Text = detail.DownloadsText + " 次下载  ·  " + detail.FollowersText;
            DetailDesc.Text = ZhNames.Lookup(detail.Slug, detail.Title)?.DescZh ?? detail.Description;
            DetailTags.Text = detail.TagsText;
            DetailLoaders.Text = "加载器：" + detail.LoadersText;
            DetailVersions.Text = "游戏版本：" + detail.GameVersionsText;
            DetailLatest.Text = detail.LatestText + "  ·  " + detail.VersionsText;
            DetailLinks.Text = detail.LinksText;

            FillModrinthVersions(detail);
            if (!string.IsNullOrEmpty(detail.IconUrl)) SearchThumbnail.SetUrl(DetailIcon, detail.IconUrl);
        }

        private string DetailGame => _category == "modpack" ? ResourceGame : DetailInstance?.MinecraftVersion;
        private string DetailLoader => _category == "mod" ? DetailInstance?.Loader : null;
        private bool MissingModLoader => _category == "mod" && DetailInstance != null && string.IsNullOrEmpty(DetailLoader);

        private void FillModrinthVersions(ModrinthDetail detail)
        {
            string game = DetailGame;
            string loader = DetailLoader;
            var versions = MissingModLoader ? new List<ModVersion>() : detail.Versions.Where(v =>
                (string.IsNullOrEmpty(game) || Matches(v.GameVersions, game)) &&
                (string.IsNullOrEmpty(loader) || Matches(v.Loaders, loader))).ToList();
            var selected = DetailVersionBox.SelectedItem as ModVersion;
            DetailVersionBox.DisplayMemberPath = "VersionNumber";
            DetailVersionBox.ItemsSource = versions;
            DetailVersionBox.SelectedItem = versions.FirstOrDefault(v => v.Id == selected?.Id) ?? versions.FirstOrDefault();
            ShowFileCount(versions.Count);
        }

        private static bool Matches(string values, string token)
            => (values ?? "").Split(',').Any(value => string.Equals(value.Trim(), token, StringComparison.OrdinalIgnoreCase));

        private async Task FillCurseForgeVersionsAsync(CurseForge.CfProject project)
        {
            int generation = ++_fileGeneration;
            string game = DetailGame;
            string loader = DetailLoader;
            DetailVersionBox.ItemsSource = null;
            DetailVersionBox.DisplayMemberPath = "";
            DetailStatus.Text = "正在获取 CurseForge 文件…";
            UpdateActionState();
            if (MissingModLoader)
            {
                ShowFileCount(0);
                return;
            }
            try
            {
                string key = CurseForgeKeyProvider?.Invoke();
                var files = await Task.Run(() => CurseForge.ListFiles(key, project.Id, game, loader));
                if (generation != _fileGeneration) return;
                CurseForge.CacheFiles(project.Id, files);
                DetailVersionBox.ItemsSource = files;
                if (files.Count > 0) DetailVersionBox.SelectedIndex = 0;
                ShowFileCount(files.Count);
            }
            catch (Exception ex)
            {
                if (generation == _fileGeneration) DetailStatus.Text = "取文件列表失败：" + ex.Message;
            }
        }

        private void ShowFileCount(int count)
        {
            DetailStatus.Text = MissingModLoader ? "这个实例没有安装模组加载器。"
                : count == 0 ? "没有与当前实例或筛选条件匹配的版本。" : $"可选 {count} 个版本";
            UpdateActionState();
        }

        private void DetailVersionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DetailVersionInfo == null) return;
            object selected = DetailVersionBox.SelectedItem;
            DetailVersionInfo.Text = selected is ModVersion version
                ? string.Join("  ·  ", version.GameVersions, ModrinthDetail.DisplayLoader(version.Loaders ?? ""),
                    ExportResult.SizeText(version.Size))
                : selected is CurseForge.CfFile file
                    ? string.Join(", ", file.GameVersions) + "  ·  " + ExportResult.SizeText(file.FileLength) : "";
            UpdateActionState();
        }

        private void DetailDownload_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            bool pack = _category == "modpack";
            var instance = DetailInstance;
            string mcDir = pack ? (PackDirectoryBox.SelectedItem as GameDirEntry)?.Path : instance?.Root;
            string targetDir = pack ? null : ResourceDirectory(instance);
            if (string.IsNullOrWhiteSpace(mcDir) || (!pack && targetDir == null)) return;

            string category = _category;
            string game = DetailGame;
            string loader = DetailLoader;
            string key = CurseForgeKeyProvider?.Invoke();
            string java = JavaPathProvider?.Invoke();
            bool isolation = IsolationProvider?.Invoke(pack ? null : instance) ?? false;
            var cf = _cfDetail;
            var cfFile = DetailVersionBox.SelectedItem as CurseForge.CfFile;
            var version = DetailVersionBox.SelectedItem as ModVersion;
            if (cfFile == null && version == null) return;
            string title = cf?.DisplayName ?? _detail?.Title ?? "资源";
            if (category == "world")
            {
                if (cf == null || cfFile == null) return;
                RunTask("安装地图 " + title, async token =>
                {
                    string folder = Path.Combine(Path.GetTempPath(), "xcl-world-download-" + Guid.NewGuid().ToString("N"));
                    string archive = null;
                    try
                    {
                        archive = await CurseForge.DownloadFileAsync(key, cf.Id, cfFile.Id, cfFile.FileName, folder,
                            (p, t) => Progress(p * .9, t), token).ConfigureAwait(false);
                        string name = ModpackInstaller.SanitizeName(Path.GetFileNameWithoutExtension(cfFile.FileName)) ?? "地图";
                        WorldBackup.Import(archive, targetDir, name, token);
                        Report?.Invoke("地图已安装到 " + Path.Combine(targetDir, name), false);
                    }
                    finally
                    {
                        TryDeleteDownloadedPack(archive);
                        try { if (Directory.Exists(folder)) Directory.Delete(folder); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }, false);
                return;
            }
            if (!pack && cf == null)
            {
                var file = ModInstaller.FromVersion(version, title, targetDir);
                if (file == null) return;
                RunTask("下载 " + title, async token =>
                {
                    var result = await ModInstaller.InstallAsync(category, new[] { file }, mcDir, game, loader, isolation,
                        instance.Id, false, Progress, m => Report?.Invoke(m, false), token, targetDir).ConfigureAwait(false);
                    if (result.Downloaded + result.Skipped == 0 && result.Warnings.Count > 0)
                        throw new IOException(result.Text);
                    Report?.Invoke(result.Text, result.Warnings.Count > 0);
                }, false);
                return;
            }

            RunTask((pack ? "安装整合包 " : "下载 ") + title, async token =>
            {
                string staging = pack ? Path.Combine(Path.GetTempPath(), "xcl-pack-" + Guid.NewGuid().ToString("N")) : targetDir;
                string path = null;
                try
                {
                    path = cf != null
                        ? await CurseForge.DownloadFileAsync(key, cf.Id, cfFile.Id, cfFile.FileName,
                            staging, (p, t) => Progress(pack ? p * 0.1 : p, t), token).ConfigureAwait(false)
                        : await ModrinthDetails.DownloadVersionAsync(version, staging,
                            (p, t) => Progress(p * 0.1, t), token).ConfigureAwait(false);
                    if (pack)
                        await InstallDownloadedPackAsync(path, title, mcDir, java, key, token).ConfigureAwait(false);
                    else Report?.Invoke("已保存：" + path, false);
                }
                finally
                {
                    if (pack)
                    {
                        TryDeleteDownloadedPack(path);
                        try { if (Directory.Exists(staging)) Directory.Delete(staging); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }, pack);
        }

        private string DetailProjectUrl()
        {
            var detail = _detail;
            if (detail != null)
                return "https://modrinth.com/" + Uri.EscapeDataString(detail.ProjectType ?? "mod") + "/" +
                    Uri.EscapeDataString(string.IsNullOrEmpty(detail.Slug) ? detail.Id ?? "" : detail.Slug);
            if (_cfDetail != null)
                return "https://www.curseforge.com/minecraft/" + (_category == "mod" ? "mc-mods"
                    : _category == "modpack" ? "modpacks" : _category == "resourcepack" ? "texture-packs"
                    : _category == "shader" ? "shaders" : _category == "world" ? "worlds" : "data-packs") +
                    "/" + Uri.EscapeDataString(_cfDetail.Slug ?? "");
            return null;
        }

        private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
        {
            string url = DetailProjectUrl();
            var favorites = FavoritesProvider?.Invoke();
            if (url == null || favorites == null) return;
            bool added = favorites.RemoveAll(item => item.Url == url) == 0;
            if (added) favorites.Add(new ResourceFavorite { Url = url, Title = DetailTitle.Text });
            SaveFavorites?.Invoke();
            UpdateActionState();
            Report?.Invoke(added ? "已收藏，可在「实验性功能 → 收藏」查看。" : "已取消收藏。", false);
        }

        private void DetailOpenPage_Click(object sender, RoutedEventArgs e)
        {
            string url = DetailProjectUrl();
            if (string.IsNullOrEmpty(url))
            {
                Report?.Invoke("还没有选中项目。", true);
                return;
            }
            try
            {
                System.Diagnostics.Process.Start(url);
            }
            catch (Exception ex)
            {
                Report?.Invoke("打开项目页失败：" + ex.Message, true);
            }
        }

        private async Task InstallDownloadedPackAsync(string path, string name, string gameDir,
            string java, string key, CancellationToken token, bool localImport = false)
        {
            var info = await Task.Run(() => ModpackInstaller.Analyze(path), token).ConfigureAwait(false);
            Report?.Invoke("识别为 " + info.KindName + "：" + info.Summary, false);
            bool isolation = IsolatePack(info);
            string instanceName = string.IsNullOrEmpty(info.Name) ? name : info.Name;
            if (localImport && info.Kind != ModpackKind.PlainClient)
            {
                string baseName = ModpackInstaller.SanitizeName(instanceName);
                if (string.IsNullOrEmpty(baseName)) baseName = "Modpack";
                instanceName = baseName;
                string versionsDir = Path.Combine(gameDir, "versions");
                for (int suffix = 2; Directory.Exists(Path.Combine(versionsDir, instanceName)); suffix++)
                {
                    string ending = " (" + suffix + ")";
                    instanceName = baseName.Substring(0, Math.Min(baseName.Length, 60 - ending.Length)).TrimEnd() + ending;
                }
            }
            var result = await ModpackInstaller.InstallAsync(path, info, gameDir,
                instanceName, isolation, java, message => Report?.Invoke(message, false), (p, t) => Progress(p, t),
                token, null, key, overwriteClientFiles: !localImport).ConfigureAwait(false);
            RecordInstallIsolation?.Invoke(gameDir, result.VersionId, isolation);
            foreach (string warning in result.Warnings) Report?.Invoke("提示：" + warning, false);
            Report?.Invoke($"整合包已装成版本「{result.VersionId}」，回主页就能选它启动。", false);
        }

        private bool IsolatePack(ModpackInfo pack)
        {
            string id = pack.GameVersion ?? "";
            bool preview = id.Contains("-pre") || id.Contains("-rc") ||
                System.Text.RegularExpressions.Regex.IsMatch(id, @"^\d{2}w\d{2}") || GameVersion.IsPreview("release", id);
            return IsolateNew(pack.Loader != LoaderKind.None, preview);
        }

        internal void InstallLocalFiles(IReadOnlyList<(string Path, string Category, string Target)> files)
        {
            string java = JavaPathProvider?.Invoke();
            string key = CurseForgeKeyProvider?.Invoke();
            RunTask("导入 " + files.Count + " 个文件", async token =>
            {
                var failures = new List<string>();
                for (int i = 0; i < files.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var file = files[i];
                    string name = Path.GetFileName(file.Path);
                    Progress(i * 100.0 / files.Count, "导入 " + name);
                    try
                    {
                        if (file.Category == "modpack")
                            await InstallDownloadedPackAsync(file.Path, Path.GetFileNameWithoutExtension(name),
                                file.Target, java, key, token, localImport: true);
                        else
                            await Task.Run(() =>
                            {
                                if (file.Category == "mod") InstanceResources.ImportMod(file.Path, file.Target);
                                else InstanceResources.ImportZip(file.Path, file.Target, file.Category);
                            }, token);
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        failures.Add(name + "（" + ex.Message + "）");
                    }
                }
                if (failures.Count > 0)
                {
                    OnInstalled?.Invoke();
                    int installed = files.Count - failures.Count;
                    throw new IOException("已安装 " + installed + " 个。未安装：" + string.Join("；", failures));
                }
            });
        }

        private static void TryDeleteDownloadedPack(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void ImportPack_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                Report?.Invoke("还有任务在跑，等它结束。", true);
                return;
            }

            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择整合包（.mrpack 或 .zip）",
                Filter = "整合包|*.mrpack;*.zip|Modrinth 整合包|*.mrpack|压缩包|*.zip|所有文件|*.*"
            };
            if (dialog.ShowDialog() != true) return;

            string mcDir = (PackDirectoryBox.SelectedItem as GameDirEntry)?.Path ?? GameDirProvider?.Invoke();
            if (string.IsNullOrEmpty(mcDir))
            {
                Report?.Invoke("游戏目录还没设。", true);
                return;
            }

            string javaPath = JavaPathProvider?.Invoke();
            string key = CurseForgeKeyProvider?.Invoke();

            RunTask("导入整合包 " + System.IO.Path.GetFileName(dialog.FileName), async token =>
            {
                var info = await Task.Run(() => ModpackInstaller.Analyze(dialog.FileName), token)
                    .ConfigureAwait(false);
                Report?.Invoke("识别为 " + info.KindName + "：" + info.Summary, false);

                bool isolation = IsolatePack(info);
                var result = await ModpackInstaller.InstallAsync(dialog.FileName, info, mcDir, info.Name,
                    isolation, javaPath,
                    m => Report?.Invoke(m, false),
                    (p, t) => Progress(p, t), token, null, key).ConfigureAwait(false);

                RecordInstallIsolation?.Invoke(mcDir, result.VersionId, isolation);
                foreach (string warning in result.Warnings)
                    Report?.Invoke("提示：" + warning, false);

                if (!isolation)
                    Report?.Invoke("版本隔离关着：整合包文件装进了 .minecraft 根目录，多个整合包会互相覆盖，建议去设置页打开版本隔离。", true);
                else
                    Report?.Invoke($"整合包已装成版本「{result.VersionId}」，回主页就能选它启动。", false);
            });
        }

        // ---------------------------------------------------------------- 任务

        private int SelectedJavaMajor => int.TryParse((JavaMajorCombo?.SelectedItem as ComboBoxItem)?.Tag as string,
            out int major) ? major : 0;

        private string SelectedJavaDistribution => (JavaDistributionCombo?.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";

        private bool JavaDistributionAvailable => SelectedJavaDistribution != "mojang" || SelectedJavaMajor != 11;

        private JavaEntry InstalledJava
        {
            get
            {
                int major = SelectedJavaMajor;
                string distribution = SelectedJavaDistribution;
                if (distribution == "auto") return _localJava.FirstOrDefault(java => java.Major == major);
                string home = JdkInstaller.JavaHomeFor(major, distribution);
                return _localJava.FirstOrDefault(java => string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(java.Path)),
                    home, StringComparison.OrdinalIgnoreCase));
            }
        }

        private void JavaMajor_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (JavaStatus != null) UpdateJavaStatus();
        }

        private async Task RefreshJavaAsync()
        {
            _localJava = await Task.Run(() => JdkInstaller.ListLocal());
            UpdateJavaStatus();
        }

        private void UpdateJavaStatus()
        {
            var installed = InstalledJava;
            JavaStatus.Text = !JavaDistributionAvailable ? "Mojang 没有提供 Java 11 运行时。请选择其他发行版。"
                : installed == null ? "安装后可在启动设置中选择此 Java。" : "已安装 · " + installed.Path;
            UpdateActionState();
        }

        private void ActionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_category == "java")
            {
                int major = SelectedJavaMajor;
                string distribution = SelectedJavaDistribution;
                if (_busy || major == 0 || !JavaDistributionAvailable || InstalledJava != null) return;
                RunTask("下载 Java " + major, async token =>
                {
                    var result = await Task.Run(() => JdkInstaller.InstallDistributionAsync(major, distribution,
                        percent => Progress(percent, "Java " + major), message => Report?.Invoke(message, false), token), token);
                    if (!result.Ok) throw new IOException(result.Message);
                    await RefreshJavaAsync();
                    OnJavaChanged?.Invoke();
                }, false);
                return;
            }
            if (IsResourceCategory) return;
            if (_busy)
            {
                Report?.Invoke("还有任务在跑，等它结束。", true);
                return;
            }

            string mcDir = (TargetDirBox.SelectedItem as GameDirEntry)?.Path ?? GameDirProvider?.Invoke();
            if (string.IsNullOrEmpty(mcDir))
            {
                Report?.Invoke("游戏目录还没设。", true);
                return;
            }

            var remote = RemoteList.SelectedItem as RemoteVersion;
            if (remote == null)
            {
                Report?.Invoke("先选一个游戏版本。", true);
                return;
            }

            var option = LoaderKindBox.SelectedItem as LoaderOption ?? new LoaderOption { Kind = LoaderKind.None, Name = "原版" };
            string loaderVersion = null;
            if (option.Kind != LoaderKind.None)
            {
                var selected = LoaderVersionBox.SelectedItem as LoaderResolver.LoaderVersionOption;
                loaderVersion = selected?.Version;
                if (string.IsNullOrEmpty(loaderVersion))
                {
                    Report?.Invoke($"{remote.Id} 没有可用的 {option.Name} 版本，换一个。", true);
                    return;
                }
            }

            string javaPath = GameJavaProvider?.Invoke(JdkInstaller.RequiredMajor(remote.Id)) ?? JavaPathProvider?.Invoke();
            if (option.Kind == LoaderKind.Forge || option.Kind == LoaderKind.NeoForge)
            {
                if (string.IsNullOrEmpty(javaPath))
                {
                    Report?.Invoke("装 Forge/NeoForge 需要 Java，先去设置页指定。", true);
                    return;
                }
            }

            string title = option.Kind == LoaderKind.None
                ? $"安装原版 {remote.Id}"
                : $"安装 {remote.Id} + {option.Name} {loaderVersion}";

            var optiFine = OptiFineBox.IsChecked == true ? _selectedOptiFine : null;
            bool isolation = IsolateNew(option.Kind != LoaderKind.None, GameVersion.IsPreview(remote.Type, remote.Id));
            if (OptiFineBox.IsChecked == true && (option.Kind != LoaderKind.Forge || optiFine == null)) return;
            if (optiFine != null) title += " + OptiFine";
            RunTask(title, async token =>
            {
                string id = await Task.Run(() => MergedInstaller.InstallAsync(mcDir, remote, option.Kind,
                    loaderVersion, javaPath, m => Report?.Invoke(m, false), Progress, token,
                    optiFine: optiFine, isolation: isolation), token).ConfigureAwait(false);
                RecordInstallIsolation?.Invoke(mcDir, id, isolation);
            });
        }

        private async void RunTask(string title, Func<CancellationToken, Task> work, bool refreshInstances = true)
        {
            if (_busy) return;
            if (CanInstall?.Invoke() == false)
            {
                Report?.Invoke("请等待当前实例操作结束再安装。", true);
                return;
            }
            _busy = true;
            _cts = new CancellationTokenSource();
            UpdateActionState();
            CancelButton.IsEnabled = true;
            CancelButton.Visibility = TaskProgress.Visibility = ActiveTaskText.Visibility = Visibility.Visible;
            TaskProgress.Value = 0;
            ActiveTaskText.Text = title + "…";
            _progress = new UiProgress<Tuple<double, string>>(ShowProgress);
            try
            {
                await work(_cts.Token);
                Report?.Invoke(title + " 完成。", false);
                if (refreshInstances) OnInstalled?.Invoke();
            }
            catch (OperationCanceledException)
            {
                Report?.Invoke("已取消。", false);
            }
            catch (Exception ex)
            {
                Report?.Invoke(title + " 失败：" + ex.Message, true);
            }
            finally
            {
                _busy = false;
                _progress.Dispose();
                _progress = null;
                CancelButton.Visibility = TaskProgress.Visibility = ActiveTaskText.Visibility = Visibility.Collapsed;
                _cts.Dispose();
                _cts = null;
                UpdateActionState();
                if (_category == "vanilla") TaskText.Text = $"共 {RemoteList.Items.Count} 个版本";
                else if (IsResourceCategory) UpdateTargetHint();
                else TaskText.Text = "";
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            CancelButton.IsEnabled = false;
            ActiveTaskText.Text = "正在取消…";
            _cts?.Cancel();
        }

        private void Progress(double percent, string text)
        {
            _progress?.Report(Tuple.Create(percent, text));
        }

        private void ShowProgress(Tuple<double, string> update)
        {
            if (_cts == null || _cts.IsCancellationRequested) return;
            double percent = update.Item1;
            TaskProgress.Value = double.IsNaN(percent) || double.IsInfinity(percent) ? 0 : percent;
            string message = update.Item2 ?? "";
            ActiveTaskText.Text = message.Contains("%") ? message : $"{TaskProgress.Value:0}%   {message}";
        }
    }
}
