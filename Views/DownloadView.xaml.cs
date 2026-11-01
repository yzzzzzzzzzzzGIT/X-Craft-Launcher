using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using XCraft.Core;

namespace XCraft.Views
{
    public class LoaderOption
    {
        public LoaderKind Kind { get; set; }
        public string Name { get; set; }
        public override string ToString() => Name;
    }

    /// <summary>Mod 的加载器下拉项（值给 API 用，名字给用户看）。</summary>
    public class ModLoaderOption
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public override string ToString() => Name;
    }

    public partial class DownloadView : UserControl
    {
        public Func<string> GameDirProvider { get; set; }
        public Func<string> JavaPathProvider { get; set; }
        public Func<List<GameDirEntry>> GameDirsProvider { get; set; }
        public Func<string> CurseForgeKeyProvider { get; set; }
        public Func<bool> IsolationProvider { get; set; }
        public Func<string> SelectedVersionProvider { get; set; }
        public Action<string, bool> Report { get; set; }
        public Action OnInstalled { get; set; }

        private readonly List<RemoteVersion> _manifest = new List<RemoteVersion>();
        private List<ResourceRow> _rows = new List<ResourceRow>();
        private bool _manifestReady;
        private bool _busy;
        private CancellationTokenSource _cts;
        private string _category = "vanilla";
        private int _loaderGeneration;
        private int _searchGeneration;

        // 详情面板：当前选中的来源 + 合并进来的全部来源
        private ModrinthDetail _detail;
        private ResourceEntry _detailEntry;
        private List<ResourceEntry> _detailEntries = new List<ResourceEntry>();
        private string _detailRequest;
        private bool _suppressDetailSource;

        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            { "vanilla", "游戏本体" }, { "modpack", "整合包" }, { "mod", "Mod" },
            { "resourcepack", "资源包" }, { "shader", "光影" }, { "datapack", "数据包" }
        };

        private static readonly string[] FallbackGameVersions =
        {
            "1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.4", "1.19.2", "1.18.2", "1.16.5", "1.12.2"
        };

        public DownloadView()
        {
            InitializeComponent();

            VanillaFilter.ItemsSource = new[] { "全部", "正式版", "快照" };
            VanillaFilter.SelectedIndex = 1;

            SourceBox.ItemsSource = ResourceCatalog.SourceLabels;
            SourceBox.SelectedIndex = 0;

            ModLoaderBox.ItemsSource = new[]
            {
                new ModLoaderOption { Key = "fabric", Name = "Fabric" },
                new ModLoaderOption { Key = "forge", Name = "Forge" },
                new ModLoaderOption { Key = "neoforge", Name = "NeoForge" },
                new ModLoaderOption { Key = "quilt", Name = "Quilt" }
            };
            ModLoaderBox.SelectedIndex = 0;

            LoaderKindBox.ItemsSource = new[]
            {
                new LoaderOption { Kind = LoaderKind.None, Name = "原版（不装加载器）" },
                new LoaderOption { Kind = LoaderKind.Fabric, Name = "Fabric" },
                new LoaderOption { Kind = LoaderKind.Forge, Name = "Forge" },
                new LoaderOption { Kind = LoaderKind.NeoForge, Name = "NeoForge" }
            };
            LoaderKindBox.SelectedIndex = 0;

            ResourceGameBox.ItemsSource = FallbackGameVersions;
            ResourceGameBox.SelectedIndex = 0;

            Loaded += (s, e) =>
            {
                FillTargetDirs();
                if (!_manifestReady) _ = LoadManifestAsync();
                ApplyCategoryLayout();
            };
        }

        /// <summary>安装目标目录：默认选上次启动用的目录。</summary>
        public void FillTargetDirs()
        {
            var dirs = GameDirsProvider?.Invoke();
            if (dirs == null || dirs.Count == 0) return;

            string preferred = GameDirProvider?.Invoke();
            TargetDirBox.ItemsSource = null;
            TargetDirBox.ItemsSource = dirs;
            TargetDirBox.SelectedItem = dirs.FirstOrDefault(d =>
                string.Equals(d.Path, preferred, StringComparison.OrdinalIgnoreCase)) ?? dirs[0];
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
        public void SelectCategory(string tag)
        {
            foreach (object item in CategoryList.Items)
            {
                if (item is ListBoxItem li && string.Equals(li.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                {
                    CategoryList.SelectedItem = li;
                    return;
                }
            }
        }

        /// <summary>调试：直接跑一次搜索（截图 / 冒烟用）。</summary>
        public void DebugSearch(string query)
        {
            if (SearchBox != null) SearchBox.Text = query ?? "";
            Search_Click(null, null);
        }

        // ---------------------------------------------------------------- 数据

        private async Task LoadManifestAsync()
        {
            TaskText.Text = "正在获取 Mojang 版本列表…";
            try
            {
                var list = await Task.Run(() => GameDownloader.FetchVersions());
                Dispatcher.Invoke(() =>
                {
                    _manifest.Clear();
                    _manifest.AddRange(list);
                    _manifestReady = true;
                    FillVanilla();
                    FillResourceGames();
                    TaskText.Text = $"已载入 {_manifest.Count} 个官方版本";
                });
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => Report?.Invoke("获取版本列表失败：" + ex.Message, true));
            }
        }

        private void FillVanilla()
        {
            int mode = VanillaFilter?.SelectedIndex ?? 0;
            IEnumerable<RemoteVersion> source = _manifest;
            if (mode == 1) source = _manifest.Where(v => v.Type == "release");
            else if (mode == 2) source = _manifest.Where(v => v.Type == "snapshot");
            var list = source.ToList();
            string keep = (RemoteList.SelectedItem as RemoteVersion)?.Id;
            RemoteList.ItemsSource = list;
            var pick = list.FirstOrDefault(v => v.Id == keep) ?? list.FirstOrDefault();
            if (pick != null) RemoteList.SelectedItem = pick;
            TaskText.Text = $"{list.Count} 个版本";
        }

        private void FillResourceGames()
        {
            var releases = _manifest.Where(v => v.Type == "release").Select(v => v.Id).ToList();
            if (releases.Count == 0) return;
            string keep = ResourceGameBox.SelectedItem as string;
            ResourceGameBox.ItemsSource = releases;
            ResourceGameBox.SelectedItem = releases.Contains(keep) ? keep : releases[0];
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
            if (!_manifestReady) return;
            _ = RefreshLoadersAsync();
        }

        /// <summary>只列出与该游戏版本兼容的加载器版本。</summary>
        private async Task RefreshLoadersAsync()
        {
            int generation = ++_loaderGeneration;
            var remote = RemoteList.SelectedItem as RemoteVersion;
            var option = LoaderKindBox.SelectedItem as LoaderOption;
            if (remote == null || option == null) return;

            if (option.Kind == LoaderKind.None)
            {
                LoaderVersionBox.ItemsSource = null;
                LoaderVersionBox.IsEnabled = false;
                LoaderTip.Text = "原版：只装 Mojang 官方文件，不带任何模组加载器。";
                return;
            }

            LoaderVersionBox.IsEnabled = false;
            LoaderVersionBox.ItemsSource = null;
            LoaderTip.Text = $"正在查 {remote.Id} 支持的 {option.Name} 版本…";

            List<LoaderResolver.LoaderVersionOption> versions;
            try
            {
                versions = await Task.Run(() => LoaderResolver.FetchOptions(option.Kind, remote.Id));
            }
            catch (Exception ex)
            {
                versions = new List<LoaderResolver.LoaderVersionOption>();
                if (generation == _loaderGeneration) LoaderTip.Text = "查询失败：" + ex.Message;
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
                LoaderTip.Text = option.Kind == LoaderKind.NeoForge
                    ? $"{remote.Id} 没有可用的 NeoForge（NeoForge 只支持 1.20.2 及以后）。"
                    : $"{remote.Id} 没有可用的 {option.Name} 版本，换个游戏版本或换个加载器。";
            }
        }

        // ---------------------------------------------------------------- 分类

        private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CategoryList == null || VanillaPanel == null) return;
            _category = (CategoryList.SelectedItem as ListBoxItem)?.Tag as string ?? "vanilla";

            VanillaPanel.Visibility = _category == "vanilla" ? Visibility.Visible : Visibility.Collapsed;
            ComingPanel.Visibility = _category == "vanilla" ? Visibility.Collapsed : Visibility.Visible;

            ActionButton.Content = "下载并安装";
            if (ImportPackButton != null)
                ImportPackButton.Visibility = _category == "modpack" ? Visibility.Visible : Visibility.Collapsed;

            if (_manifestReady && _category == "vanilla") FillVanilla();

            if (_category == "vanilla")
            {
                DownloadHint.Text = "选游戏版本，再选加载器，一次装好";
                return;
            }

            ApplyCategoryLayout();
            ComingTitle.Text = Names.TryGetValue(_category, out var name) ? name : "该分类";
            ComingDesc.Text = _category == "modpack"
                ? "搜 Modrinth / CurseForge 整合包，或点「导入整合包…」选本地的 .mrpack / zip（含 overrides 与模组清单）。"
                : "从多个来源合并搜索，下载到对应的游戏目录子文件夹（mods / resourcepacks / shaderpacks / datapacks）；可按住 Ctrl 多选，前置依赖自动补齐。";
            SearchList.ItemsSource = null;
            _rows = new List<ResourceRow>();
            HideDetail();
            TaskText.Text = "";
            UpdateTargetHint();
        }

        /// <summary>按分类决定「游戏版本 / 加载器」两个下拉要不要出现。</summary>
        private void ApplyCategoryLayout()
        {
            bool needVersion = ResourceCatalog.NeedsGameVersion(_category);
            bool needLoader = ResourceCatalog.NeedsLoader(_category);

            if (GameLabel != null) GameLabel.Visibility = needVersion ? Visibility.Visible : Visibility.Collapsed;
            if (ResourceGameBox != null) ResourceGameBox.Visibility = needVersion ? Visibility.Visible : Visibility.Collapsed;
            if (ModLoaderLabel != null) ModLoaderLabel.Visibility = needLoader ? Visibility.Visible : Visibility.Collapsed;
            if (ModLoaderBox != null) ModLoaderBox.Visibility = needLoader ? Visibility.Visible : Visibility.Collapsed;

            if (FilterHint == null) return;
            if (_category == "vanilla")
            {
                FilterHint.Visibility = Visibility.Collapsed;
                return;
            }
            FilterHint.Visibility = Visibility.Visible;
            FilterHint.Text = needVersion
                ? "Mod 需要选游戏版本 + 加载器：只列出该组合下真实可用的文件。"
                : "这类资源不用选游戏版本：直接列出全部可用项，下载时用资源自带的目标版本。";
        }

        /// <summary>底部提示：这批文件会落到哪个目录。</summary>
        private void UpdateTargetHint()
        {
            if (TaskText == null || _category == "vanilla") return;
            string mcDir = (TargetDirBox.SelectedItem as GameDirEntry)?.Path ?? GameDirProvider?.Invoke();
            if (string.IsNullOrEmpty(mcDir)) return;
            bool isolation = IsolationProvider?.Invoke() ?? false;
            string version = SelectedVersionProvider?.Invoke();
            string dir = ModInstaller.TargetDir(mcDir, _category, isolation, version);
            if (isolation && string.IsNullOrEmpty(version))
                TaskText.Text = "版本隔离开着但没选版本：会装到 " + dir + "（先回主页选个版本更稳）";
            else
                TaskText.Text = "安装目标：" + dir;
        }

        // ---------------------------------------------------------------- 搜索

        private static readonly Dictionary<string, string> ProjectTypes = new Dictionary<string, string>
        {
            { "modpack", "modpack" }, { "mod", "mod" }, { "resourcepack", "resourcepack" },
            { "shader", "shader" }, { "datapack", "datapack" }
        };

        private string CurrentProjectType
        {
            get { return ProjectTypes.ContainsKey(_category) ? ProjectTypes[_category] : null; }
        }

        private string CurrentLoaderName
        {
            get
            {
                var option = LoaderKindBox.SelectedItem as LoaderOption;
                if (option == null) return null;
                switch (option.Kind)
                {
                    case LoaderKind.Fabric: return "fabric";
                    case LoaderKind.Forge: return "forge";
                    case LoaderKind.NeoForge: return "neoforge";
                    default: return null;
                }
            }
        }

        private string SelectedModLoader
        {
            get { return (ModLoaderBox.SelectedItem as ModLoaderOption)?.Key; }
        }

        private void SearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter) Search_Click(sender, e);
        }

        private class SearchOutcome
        {
            public List<ResourceRow> Rows = new List<ResourceRow>();
            public readonly List<string> Notes = new List<string>();
        }

        private async void Search_Click(object sender, RoutedEventArgs e)
        {
            string type = CurrentProjectType;
            if (string.IsNullOrEmpty(type)) return;

            string query = (SearchBox.Text ?? "").Trim();
            string source = SourceBox.SelectedItem as string ?? ResourceCatalog.SourceAll;
            bool needVersion = ResourceCatalog.NeedsGameVersion(_category);
            string game = needVersion ? ResourceGameBox.SelectedItem as string : null;
            string loader = needVersion ? SelectedModLoader : null;
            string key = CurseForgeKeyProvider?.Invoke();

            SearchList.ItemsSource = null;
            _rows = new List<ResourceRow>();
            HideDetail();
            TaskText.Text = "正在搜索 " + source + "…";
            AppLog.Info($"搜索开始：{source} / {type} / {game ?? "不限版本"} / {loader ?? "不限加载器"} / 关键词「{query}」");

            try
            {
                int generation = ++_searchGeneration;
                SearchOutcome outcome = await Task.Run(
                    () => SearchAndMerge(query, type, game, loader, source, key));
                if (generation != _searchGeneration) return;

                _rows = outcome.Rows;
                BindRows();
                string text = DescribeRows(outcome, game, loader, needVersion);
                TaskText.Text = text;
                AppLog.Info("搜索得到 " + _rows.Count + " 条 · " + text);

                // 组合筛选 / 版本区间要逐个查文件列表，慢；先给出结果再后台补全，界面不空着
                Task<List<ResourceRow>> refineTask = Task.Run(() =>
                {
                    var stats = ProbeStats(_rows, game, loader, key);
                    var all = _rows.SelectMany(r => r.Entries).ToList();
                    foreach (ResourceEntry entry in all) ApplyStats(entry, stats);
                    List<ResourceRow> merged = ResourceCatalog.Merge(all);
                    if (needVersion)
                        merged = ResourceCatalog.FilterByFileCount(merged, game, loader, entry => entry.VersionCount);
                    return ResourceCatalog.FilterBySource(merged, source);
                });

                // 精筛只是锦上添花：超时就保留首轮结果，绝不把界面挂在「搜索中」
                Task finished = await Task.WhenAny(refineTask, Task.Delay(15000));
                if (finished != refineTask)
                {
                    AppLog.Warn("按真实文件精筛超时，沿用首轮结果");
                    return;
                }
                if (refineTask.IsFaulted)
                {
                    AppLog.Warn("按真实文件精筛失败：" + refineTask.Exception?.GetBaseException().Message);
                    return;
                }

                List<ResourceRow> refined = await refineTask;
                if (generation != _searchGeneration) return;
                _rows = refined;
                BindRows();
                TaskText.Text = DescribeRows(outcome, game, loader, needVersion) + " · 支持版本已按真实文件补全";
                AppLog.Info("按真实文件精筛后 " + _rows.Count + " 条");
            }
            catch (Exception ex)
            {
                Report?.Invoke("搜索失败：" + ex.Message, true);
            }
        }

        private void BindRows()
        {
            SearchList.ItemsSource = null;
            SearchList.ItemsSource = _rows;
            if (_rows.Count > 0) SearchList.SelectedIndex = 0;
        }

        private string DescribeRows(SearchOutcome outcome, string game, string loader, bool needVersion)
        {
            string text = $"{_rows.Count} 条结果";
            if (needVersion) text += $" · {game ?? "不限版本"} / {loader ?? "不限加载器"}";
            int merged = _rows.Count(r => r.IsMerged);
            if (merged > 0) text += $" · {merged} 条合并了多来源";
            if (outcome.Notes.Count > 0) text += " · " + string.Join("；", outcome.Notes);
            return text;
        }

        private class EntryStats
        {
            public int Count;
            public readonly List<string> Games = new List<string>();
            public readonly List<string> Loaders = new List<string>();
        }

        /// <summary>并发探测每个条目的文件数 + 声明的游戏版本 / 加载器（最多 12 个，并发 4）。</summary>
        private static Dictionary<string, EntryStats> ProbeStats(IEnumerable<ResourceRow> rows, string game,
            string loader, string key)
        {
            var map = new Dictionary<string, EntryStats>(StringComparer.OrdinalIgnoreCase);
            var entries = rows.SelectMany(r => r.Entries).Take(6).ToList();
            var results = new EntryStats[entries.Count];
            System.Threading.Tasks.Parallel.For(0, entries.Count,
                new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 },
                i => results[i] = ProbeOne(entries[i], game, loader, key));
            for (int i = 0; i < entries.Count; i++) map[KeyOf(entries[i])] = results[i];
            return map;
        }

        private static EntryStats ProbeOne(ResourceEntry entry, string game, string loader, string key)
        {
            var stats = new EntryStats();
            try
            {
                if (entry.Source == ResourceCatalog.SourceModrinth)
                {
                    // 只按加载器拉全量版本：既能算出真实区间，又能核对目标游戏版本下有没有文件
                    var versions = Modrinth.ListVersions(entry.Id, null, loader);
                    foreach (ModVersion version in versions)
                    {
                        var games = (version.GameVersions ?? "")
                            .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(g => g.Trim()).ToList();
                        foreach (string g in games) stats.Games.Add(g);
                        foreach (string l in (version.Loaders ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                            stats.Loaders.Add(l.Trim());

                        if (string.IsNullOrEmpty(game) || games.Contains(game)) stats.Count++;
                    }
                    return stats;
                }

                int id;
                if (!int.TryParse(entry.Id, out id)) return stats;
                var files = CurseForge.ListFiles(key, id, null, loader);
                CurseForge.CacheFiles(id, files);
                foreach (CurseForge.CfFile file in files)
                {
                    stats.Games.AddRange(file.GameVersions);
                    stats.Loaders.AddRange(file.Loaders);
                    if (string.IsNullOrEmpty(game) || file.GameVersions.Contains(game)) stats.Count++;
                }
                return stats;
            }
            catch
            {
                stats.Count = Math.Max(1, entry.VersionCount);
                return stats;
            }
        }

        private static void ApplyStats(ResourceEntry entry, Dictionary<string, EntryStats> stats)
        {
            EntryStats found;
            if (!stats.TryGetValue(KeyOf(entry), out found) || found == null) return;
            entry.VersionCount = found.Count;
            if (found.Games.Count > 0)
            {
                entry.GameVersions.Clear();
                entry.GameVersions.AddRange(ResourceCatalog.CleanVersions(found.Games));
            }
            if (found.Loaders.Count > 0)
            {
                entry.Loaders.Clear();
                entry.Loaders.AddRange(found.Loaders.Distinct(StringComparer.OrdinalIgnoreCase));
            }
        }

        private static string KeyOf(ResourceEntry entry)
        {
            return entry == null ? "" : (entry.Source ?? "") + ":" + (entry.Id ?? "");
        }

        private static int LookupCount(Dictionary<string, int> counts, ResourceEntry entry)
        {
            int value;
            return counts.TryGetValue(KeyOf(entry), out value) ? value : Math.Max(1, entry.VersionCount);
        }

        /// <summary>查多个来源、按同名合并、按来源筛选，再按「真实文件数」过滤。</summary>
        private SearchOutcome SearchAndMerge(string query, string type, string game, string loader,
            string source, string key)
        {
            var outcome = new SearchOutcome();
            var entries = new List<ResourceEntry>();

            bool wantModrinth = source != ResourceCatalog.SourceCurseForge;
            bool wantCurseForge = source != ResourceCatalog.SourceModrinth;

            if (wantModrinth)
            {
                try
                {
                    entries.AddRange(ModrinthEntries(query, type, game, loader));
                }
                catch (Exception ex)
                {
                    outcome.Notes.Add("Modrinth 查询失败：" + ex.Message);
                }
            }

            if (wantCurseForge)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    outcome.Notes.Add("CurseForge 没有 API Key，已跳过");
                }
                else
                {
                    try
                    {
                        entries.AddRange(CurseForgeEntries(key, query, type, game, loader));
                    }
                    catch (Exception ex)
                    {
                        outcome.Notes.Add("CurseForge 查询失败：" + ex.Message);
                    }
                }
            }

            foreach (ResourceEntry entry in entries)
            {
                try
                {
                    entry.NameZh = ZhNames.NameOf(entry.Slug, entry.Name);
                }
                catch
                {
                }
            }

            List<ResourceRow> rows = ResourceCatalog.FilterBySource(ResourceCatalog.Merge(entries), source);
            if (ResourceCatalog.NeedsGameVersion(type) && (!string.IsNullOrEmpty(game) || !string.IsNullOrEmpty(loader)))
            {
                rows = ResourceCatalog.FilterByFileCount(rows, game, loader,
                    entry => ProbeFileCount(entry, game, loader, key));
            }
            outcome.Rows = rows;
            return outcome;
        }

        private static IEnumerable<ResourceEntry> ModrinthEntries(string query, string type, string game,
            string loader)
        {
            foreach (ModrinthProject p in Modrinth.Search(query, type, game, loader))
            {
                var entry = new ResourceEntry
                {
                    Source = ResourceCatalog.SourceModrinth,
                    Id = p.Id,
                    Slug = p.Slug,
                    Name = p.Title,
                    Desc = p.Description,
                    Author = p.Author,
                    IconUrl = p.IconUrl,
                    Category = type,
                    Downloads = p.Downloads
                };
                // 搜索结果自带版本列表，不用再打一次 /version
                entry.GameVersions.AddRange(ResourceCatalog.CleanVersions(p.Versions));
                entry.Loaders.AddRange(p.Loaders);
                yield return entry;
            }
        }

        private static IEnumerable<ResourceEntry> CurseForgeEntries(string key, string query, string type,
            string game, string loader)
        {
            foreach (CurseForge.CfProject p in CurseForge.Search(key, query, type, game, loader))
            {
                yield return new ResourceEntry
                {
                    Source = ResourceCatalog.SourceCurseForge,
                    Id = p.Id.ToString(),
                    Slug = p.Id.ToString(),
                    Name = p.Name,
                    Desc = p.Summary,
                    Author = p.Author,
                    Category = type,
                    Downloads = p.Downloads
                };
            }
        }

        /// <summary>这个条目在该组合下到底有几个文件；异常按 1 算（宁可多列，不误删）。</summary>
        private static int ProbeFileCount(ResourceEntry entry, string game, string loader, string key)
        {
            try
            {
                if (entry.Source == ResourceCatalog.SourceModrinth)
                    return Modrinth.ListVersions(entry.Id, game, loader).Count;

                int id;
                if (!int.TryParse(entry.Id, out id)) return 1;
                var files = CurseForge.ListFiles(key, id, game, loader);
                CurseForge.CacheFiles(id, files);
                return files.Count;
            }
            catch
            {
                return 1;
            }
        }

        // ------------------------------------------------------------ 项目详情

        private async void SearchList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var row = SearchList?.SelectedItem as ResourceRow;
            if (row == null)
            {
                HideDetail();
                return;
            }
            _detailEntries = row.Entries.ToList();
            FillDetailSources(row);
            await LoadEntryDetailAsync(row.Entries[0]);
        }

        /// <summary>同名资源合并后的来源切换器（多余来源才显示）。</summary>
        private void FillDetailSources(ResourceRow row)
        {
            if (DetailSourceBox == null) return;
            _suppressDetailSource = true;
            if (row.Entries.Count > 1)
            {
                DetailSourceBox.ItemsSource = row.Entries.ToList();
                DetailSourceBox.SelectedIndex = 0;
                DetailSourceBox.Visibility = Visibility.Visible;
            }
            else
            {
                DetailSourceBox.ItemsSource = null;
                DetailSourceBox.Visibility = Visibility.Collapsed;
            }
            _suppressDetailSource = false;
        }

        private async void DetailSourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetailSource) return;
            var entry = DetailSourceBox.SelectedItem as ResourceEntry;
            if (entry == null) return;
            await LoadEntryDetailAsync(entry);
        }

        /// <summary>调试：跳过搜索直接把某个 Modrinth 项目塞进详情面板（截图用）。</summary>
        public void ShowDetailProbe(string projectId)
        {
            if (string.IsNullOrEmpty(projectId)) return;
            var probe = new ResourceEntry
            {
                Source = ResourceCatalog.SourceModrinth,
                Id = projectId,
                Slug = projectId,
                Name = projectId,
                Category = _category
            };
            _detailEntries = new List<ResourceEntry> { probe };
            var ignored = LoadEntryDetailAsync(probe);
        }

        private void HideDetail()
        {
            _detail = null;
            _detailEntry = null;
            _detailRequest = null;
            if (DetailPanel != null) DetailPanel.Visibility = Visibility.Collapsed;
        }

        private async Task LoadEntryDetailAsync(ResourceEntry entry)
        {
            if (DetailPanel == null || entry == null) return;

            _detailEntry = entry;
            _detail = null;
            _detailRequest = entry.Source + ":" + entry.Id;
            DetailPanel.Visibility = Visibility.Visible;
            DetailTitle.Text = entry.Title;
            DetailAuthor.Text = (string.IsNullOrEmpty(entry.Author) ? "作者未知" : "by " + entry.Author) +
                                "  ·  " + entry.Source;
            DetailStats.Text = entry.DownloadsText + " 次下载" +
                               (entry.VersionCount > 0 ? "  ·  " + entry.VersionCount + " 个文件" : "");
            DetailDesc.Text = entry.Desc;
            DetailTags.Text = ResourceCatalog.CategoryText(entry.Category);
            DetailLoaders.Text = "加载器：" +
                                 (entry.Loaders.Count == 0 ? "—" : ResourceCatalog.LoaderLabel(entry.Loaders));
            DetailVersions.Text = "支持版本：" + ResourceCatalog.VersionRange(entry.GameVersions, null);
            DetailLatest.Text = "";
            DetailLinks.Text = "";
            DetailStatus.Text = "";
            DetailIcon.Source = null;
            DetailVersionBox.ItemsSource = null;
            DetailVersionBox.DisplayMemberPath = null;
            DetailVersionInfo.Text = "";

            if (entry.Source == ResourceCatalog.SourceCurseForge)
            {
                await LoadCurseForgeDetailAsync(entry);
                return;
            }

            DetailStatus.Text = "GET /v2/project/" + entry.Id;
            try
            {
                var detail = await ModrinthDetails.GetAsync(entry.Id);
                if (!string.Equals(_detailRequest, entry.Source + ":" + entry.Id, StringComparison.OrdinalIgnoreCase)) return;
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
                if (!string.Equals(_detailRequest, entry.Source + ":" + entry.Id, StringComparison.OrdinalIgnoreCase)) return;
                DetailStatus.Text = "取详情失败：" + ex.Message;
            }
        }

        private async Task LoadCurseForgeDetailAsync(ResourceEntry entry)
        {
            int id;
            if (!int.TryParse(entry.Id, out id))
            {
                DetailStatus.Text = "项目 id 无效。";
                return;
            }
            string key = CurseForgeKeyProvider?.Invoke();
            if (string.IsNullOrWhiteSpace(key))
            {
                DetailStatus.Text = "没配 CurseForge API Key：只能看摘要，下载请到项目页。";
                return;
            }

            string want = _detailRequest;
            DetailStatus.Text = "CurseForge 项目 " + id + "，正在取文件列表…";
            try
            {
                string game = ResourceCatalog.NeedsGameVersion(_category) ? ResourceGameBox.SelectedItem as string : null;
                string loader = ResourceCatalog.NeedsGameVersion(_category) ? SelectedModLoader : null;
                var files = await Task.Run(() => CurseForge.ListFiles(key, id, game, loader));
                if (!string.Equals(want, _detailRequest, StringComparison.OrdinalIgnoreCase)) return;

                CurseForge.CacheFiles(id, files);
                DetailVersionBox.DisplayMemberPath = null;
                DetailVersionBox.ItemsSource = files;
                if (files.Count > 0) DetailVersionBox.SelectedIndex = 0;
                DetailStatus.Text = files.Count > 0
                    ? "CurseForge · 可选 " + files.Count + " 个文件"
                    : "CurseForge 没返回文件（可能只支持作者站内下载）。";
            }
            catch (Exception ex)
            {
                if (!string.Equals(want, _detailRequest, StringComparison.OrdinalIgnoreCase)) return;
                DetailStatus.Text = "取文件列表失败：" + ex.Message;
            }
        }

        private void ApplyDetail(ModrinthDetail detail)
        {
            DetailTitle.Text = string.IsNullOrEmpty(_detailEntry?.NameZh) ? detail.Title : _detailEntry.NameZh;
            DetailAuthor.Text = detail.AuthorText + "  ·  " + detail.TypeText;
            DetailStats.Text = detail.DownloadsText + " 次下载  ·  " + detail.FollowersText;
            DetailDesc.Text = detail.Description;
            DetailTags.Text = detail.TagsText;
            DetailLoaders.Text = "加载器：" + detail.LoadersText;
            DetailVersions.Text = "游戏版本：" + detail.GameVersionsText;
            DetailLatest.Text = detail.LatestText + "  ·  " + detail.VersionsText;
            DetailLinks.Text = detail.LinksText;

            bool needVersion = ResourceCatalog.NeedsGameVersion(_category);
            string game = needVersion ? ResourceGameBox.SelectedItem as string : null;
            string loader = needVersion ? SelectedModLoader : null;
            var versions = ModrinthDetails.FilterVersions(detail.Versions, game, loader);
            DetailVersionBox.DisplayMemberPath = "VersionNumber";
            DetailVersionBox.ItemsSource = versions;
            if (versions.Count > 0)
            {
                DetailVersionBox.SelectedIndex = 0;
                DetailStatus.Text = "缓存 10 分钟 · 可选 " + versions.Count + " 个版本";
            }
            else
            {
                DetailStatus.Text = "没有适配当前筛选的版本，下载时按最新版走。";
            }

            LoadIconAsync(detail.IconUrl);
        }

        private async void LoadIconAsync(string url)
        {
            if (string.IsNullOrEmpty(url) || DetailIcon == null) return;
            string want = _detailRequest;
            try
            {
                byte[] bytes = await Task.Run(() =>
                {
                    using (var client = new System.Net.WebClient())
                        return client.DownloadData(url);
                });
                if (!string.Equals(want, _detailRequest, StringComparison.OrdinalIgnoreCase)) return;
                var image = new System.Windows.Media.Imaging.BitmapImage();
                image.BeginInit();
                image.StreamSource = new MemoryStream(bytes);
                image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                DetailIcon.Source = image;
            }
            catch
            {
            }
        }

        private void DetailVersionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DetailVersionInfo == null) return;
            var modVersion = DetailVersionBox?.SelectedItem as ModVersion;
            if (modVersion != null)
            {
                DetailVersionInfo.Text = string.Format("{0}  ·  {1}  ·  {2}  ·  {3}",
                    modVersion.VersionNumber, modVersion.GameVersions,
                    ModrinthDetail.DisplayLoader(modVersion.Loaders ?? ""),
                    ExportResult.SizeText(modVersion.Size));
                return;
            }

            var cfFile = DetailVersionBox?.SelectedItem as CurseForge.CfFile;
            if (cfFile != null)
            {
                DetailVersionInfo.Text = string.Format("{0}  ·  {1}  ·  {2}",
                    cfFile.FileName ?? cfFile.DisplayName,
                    string.Join(", ", cfFile.GameVersions),
                    ExportResult.SizeText(cfFile.FileLength));
                return;
            }
            DetailVersionInfo.Text = "";
        }

        private void DetailDownload_Click(object sender, RoutedEventArgs e)
        {
            var entry = _detailEntry;
            if (entry == null) return;

            object version = DetailVersionBox?.SelectedItem;
            if (entry.Source == ResourceCatalog.SourceModrinth && !(version is ModVersion))
            {
                Report?.Invoke("这个项目没有可选版本。", true);
                return;
            }
            if (entry.Source == ResourceCatalog.SourceCurseForge && !(version is CurseForge.CfFile))
            {
                Report?.Invoke("CurseForge 这边没有可选文件。", true);
                return;
            }

            string mcDir = (TargetDirBox.SelectedItem as GameDirEntry)?.Path ?? GameDirProvider?.Invoke();
            if (string.IsNullOrEmpty(mcDir))
            {
                Report?.Invoke("游戏目录还没设。", true);
                return;
            }
            bool isolation = IsolationProvider?.Invoke() ?? false;
            string instance = SelectedVersionProvider?.Invoke();
            string dir = ModInstaller.TargetDir(mcDir, _category, isolation, instance);
            WarnIfVersionMismatch(entry, version, instance);

            string label = version is ModVersion ? ((ModVersion)version).FileName : ((CurseForge.CfFile)version).FileName;
            RunTask("下载 " + (label ?? entry.Title), async token =>
            {
                string path;
                if (version is ModVersion)
                {
                    path = await ModrinthDetails.DownloadVersionAsync((ModVersion)version, dir,
                        (p, t) => Progress(p, t), token).ConfigureAwait(false);
                }
                else
                {
                    int projectId;
                    int.TryParse(entry.Id, out projectId);
                    string key = CurseForgeKeyProvider?.Invoke();
                    path = await CurseForge.DownloadFileAsync(key, projectId, ((CurseForge.CfFile)version).Id,
                        ((CurseForge.CfFile)version).FileName, dir,
                        (p, t) => Progress(p, t), token).ConfigureAwait(false);
                }
                Report?.Invoke("已保存：" + path, false);
            });
        }

        /// <summary>资源自带的目标版本：取版本文件声明的，其次项目声明的。</summary>
        private static string ResourceTargetVersion(ResourceEntry entry, object version)
        {
            IEnumerable<string> games = null;
            var modVersion = version as ModVersion;
            if (modVersion != null) games = (modVersion.GameVersions ?? "").Split(new[] { ',' });
            var cfFile = version as CurseForge.CfFile;
            if (cfFile != null) games = cfFile.GameVersions;
            string own = ResourceCatalog.FirstGameVersion(games);
            if (!string.IsNullOrEmpty(own)) return own;
            return ResourceCatalog.FirstGameVersion(entry.GameVersions);
        }

        /// <summary>整合包 / 资源包 / 光影 / 数据包不校验版本：只在资源声明的目标版本与实例不一致时提示。</summary>
        private void WarnIfVersionMismatch(ResourceEntry entry, object version, string instance)
        {
            if (ResourceCatalog.NeedsGameVersion(_category)) return;
            if (string.IsNullOrEmpty(instance)) return;
            string target = ResourceTargetVersion(entry, version);
            if (string.IsNullOrEmpty(target)) return;
            if (string.Equals(target, instance, StringComparison.OrdinalIgnoreCase)) return;
            if (!target.StartsWith(instance, StringComparison.OrdinalIgnoreCase) &&
                !instance.StartsWith(target, StringComparison.OrdinalIgnoreCase))
            {
                Report?.Invoke($"提示：这个资源标的是 {target}，当前实例是 {instance}，可能加载失败（仍会继续装）。", false);
            }
        }

        private void DetailOpenPage_Click(object sender, RoutedEventArgs e)
        {
            string url = null;
            var entry = _detailEntry;
            if (entry != null && entry.Source == ResourceCatalog.SourceCurseForge)
            {
                url = "https://www.curseforge.com/minecraft/search?search=" +
                      Uri.EscapeDataString(entry.EnglishTitle);
                int id;
                if (int.TryParse(entry.Id, out id))
                    url = "https://www.curseforge.com/projects/" + id;
            }
            else if (_detail != null)
            {
                url = "https://modrinth.com/" + (_detail.ProjectType ?? "mod") + "/" +
                      (string.IsNullOrEmpty(_detail.Slug) ? _detail.Id : _detail.Slug);
            }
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

        // ---------------------------------------------------------------- 下载

        private List<ResourceEntry> SelectedEntries()
        {
            var picks = new List<ResourceEntry>();
            if (SearchList.SelectedItems != null)
            {
                foreach (object item in SearchList.SelectedItems)
                {
                    var row = item as ResourceRow;
                    if (row != null && row.Primary != null) picks.Add(row.Primary);
                }
            }
            if (picks.Count == 0 && SearchList.SelectedItem is ResourceRow single && single.Primary != null)
                picks.Add(single.Primary);
            return picks;
        }

        private void DownloadResource()
        {
            string mcDir = (TargetDirBox.SelectedItem as GameDirEntry)?.Path ?? GameDirProvider?.Invoke();
            if (string.IsNullOrEmpty(mcDir))
            {
                Report?.Invoke("游戏目录还没设。", true);
                return;
            }

            var picks = SelectedEntries();
            if (picks.Count == 0)
            {
                Report?.Invoke("先搜索并选中一个（可以按住 Ctrl 多选）。", true);
                return;
            }

            bool needVersion = ResourceCatalog.NeedsGameVersion(_category);
            string game = needVersion ? ResourceGameBox.SelectedItem as string : null;
            string loader = needVersion ? SelectedModLoader : null;
            bool isolation = IsolationProvider?.Invoke() ?? false;
            string instance = SelectedVersionProvider?.Invoke();
            string key = CurseForgeKeyProvider?.Invoke();

            WarnIfVersionMismatch(picks[0], null, instance);

            if (_category == "modpack")
            {
                DownloadModpack(picks[0], mcDir, isolation, key);
                return;
            }

            string title = picks.Count == 1 ? "下载 " + picks[0].Title : $"下载 {picks.Count} 项";
            string loaderFilter = ModInstaller.LoaderFilterFor(_category, loader);

            RunTask(title, async token =>
            {
                var roots = await Task.Run(() =>
                {
                    var list = new List<ResolvedFile>();
                    foreach (ResourceEntry entry in picks)
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry.Source != ResourceCatalog.SourceModrinth) continue;
                        try
                        {
                            var versions = Modrinth.ListVersions(entry.Id, game, loaderFilter);
                            var pick = Modrinth.PickVersion(versions);
                            if (pick == null)
                            {
                                Report?.Invoke($"{entry.Title}：没有适配 {game ?? "任意版本"} 的文件，跳过。", true);
                                continue;
                            }
                            list.Add(ModInstaller.FromVersion(pick, entry.Title, ModInstaller.TargetDir(
                                mcDir, _category, isolation, instance)));
                        }
                        catch (Exception ex)
                        {
                            Report?.Invoke($"{entry.Title} 查询版本失败：{ex.Message}", true);
                        }
                    }
                    return list;
                }, token).ConfigureAwait(false);

                int done = 0;
                if (roots.Count > 0)
                {
                    var summary = await ModInstaller.InstallAsync(_category, roots, mcDir, game, loader,
                        isolation, instance, false,
                        (p, t) => Progress(p, t),
                        m => Report?.Invoke(m, false), token).ConfigureAwait(false);
                    done += summary.Installed.Count;
                    Report?.Invoke("完成：" + summary.Text, summary.Warnings.Count > 0);
                }

                foreach (ResourceEntry entry in picks.Where(e => e.Source == ResourceCatalog.SourceCurseForge))
                {
                    token.ThrowIfCancellationRequested();
                    int id;
                    if (!int.TryParse(entry.Id, out id)) continue;
                    var project = new CurseForge.CfProject { Id = id, Name = entry.Name };
                    string dir = ModInstaller.TargetDir(mcDir, _category, isolation, instance);
                    await CurseForge.DownloadAsync(key, project, game, loaderFilter, dir,
                        (p, t) => Progress(p, t), token).ConfigureAwait(false);
                    done++;
                }

                if (done == 0)
                    throw new InvalidOperationException("没有可下载的文件（检查游戏版本 / 加载器筛选）。");
                Report?.Invoke($"完成：{done} 项", false);
            });
        }

        /// <summary>整合包：不需要版本筛选，用资源自带目标版本；取不到就按清单默认。</summary>
        private void DownloadModpack(ResourceEntry pack, string mcDir, bool isolation, string key)
        {
            string javaPath = JavaPathProvider?.Invoke();
            string target = ResourceCatalog.FirstGameVersion(pack.GameVersions);

            RunTask("安装整合包 " + pack.Title, async token =>
            {
                string temp = Path.Combine(Path.GetTempPath(), "xcl-" + Guid.NewGuid().ToString("N") + ".mrpack");
                try
                {
                    if (pack.Source == ResourceCatalog.SourceModrinth)
                    {
                        var versions = await Task.Run(
                            () => Modrinth.ListVersions(pack.Id, target, null), token).ConfigureAwait(false);
                        if (versions.Count == 0 && !string.IsNullOrEmpty(target))
                        {
                            Report?.Invoke($"整合包未声明 {target} 的文件，改列全部可用版本。", false);
                            versions = await Task.Run(() => Modrinth.ListVersions(pack.Id, null, null), token)
                                .ConfigureAwait(false);
                        }
                        var pick = Modrinth.PickVersion(versions);
                        if (pick == null)
                            throw new InvalidOperationException("这个整合包没有可下载的文件。");

                        Progress(2, "下载 " + (pick.FileName ?? "整合包"));
                        await Downloader.DownloadAsync(pick.Url, temp, null, token).ConfigureAwait(false);
                    }
                    else
                    {
                        int id;
                        if (!int.TryParse(pack.Id, out id))
                            throw new InvalidOperationException("整合包 id 无效。");
                        var project = new CurseForge.CfProject { Id = id, Name = pack.Name };
                        string fileName;
                        string url = CurseForge.ResolveFileUrl(key, project, target, null, out fileName);
                        if (string.IsNullOrEmpty(url))
                            throw new InvalidOperationException("CurseForge 没给出这个整合包的下载地址。");
                        Progress(2, "下载 " + fileName);
                        await Downloader.DownloadAsync(url, temp, null, token).ConfigureAwait(false);
                    }

                    var info = await Task.Run(() => ModpackInstaller.Analyze(temp), token).ConfigureAwait(false);
                    Report?.Invoke("识别为 " + info.KindName + "：" + info.Summary, false);
                    if (string.IsNullOrEmpty(info.GameVersion))
                        Report?.Invoke("这个整合包没有声明游戏版本，按清单里的默认值安装。", false);

                    var result = await ModpackInstaller.InstallAsync(temp, info, mcDir,
                        string.IsNullOrEmpty(info.Name) ? pack.Title : info.Name,
                        isolation, javaPath, m => Report?.Invoke(m, false),
                        (p, t) => Progress(p, t), token, null, key).ConfigureAwait(false);

                    foreach (string warning in result.Warnings)
                        Report?.Invoke("提示：" + warning, false);
                    Report?.Invoke($"整合包已装成版本「{result.VersionId}」，回主页就能选它启动。", false);
                }
                finally
                {
                    try
                    {
                        if (File.Exists(temp)) File.Delete(temp);
                    }
                    catch
                    {
                    }
                }
            });
        }

        // ---------------------------------------------------------------- 整合包导入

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

            string mcDir = (TargetDirBox.SelectedItem as GameDirEntry)?.Path ?? GameDirProvider?.Invoke();
            if (string.IsNullOrEmpty(mcDir))
            {
                Report?.Invoke("游戏目录还没设。", true);
                return;
            }

            bool isolation = IsolationProvider?.Invoke() ?? false;
            string javaPath = JavaPathProvider?.Invoke();
            string key = CurseForgeKeyProvider?.Invoke();

            RunTask("导入整合包 " + Path.GetFileName(dialog.FileName), async token =>
            {
                var info = await Task.Run(() => ModpackInstaller.Analyze(dialog.FileName), token)
                    .ConfigureAwait(false);
                Report?.Invoke("识别为 " + info.KindName + "：" + info.Summary, false);

                var result = await ModpackInstaller.InstallAsync(dialog.FileName, info, mcDir, info.Name,
                    isolation, javaPath,
                    m => Report?.Invoke(m, false),
                    (p, t) => Progress(p, t), token, null, key).ConfigureAwait(false);

                foreach (string warning in result.Warnings)
                    Report?.Invoke("提示：" + warning, false);

                if (!isolation)
                    Report?.Invoke("版本隔离关着：整合包文件装进了 .minecraft 根目录，多个整合包会互相覆盖，建议去设置页打开版本隔离。", true);
                else
                    Report?.Invoke($"整合包已装成版本「{result.VersionId}」，回主页就能选它启动。", false);
            });
        }

        // ---------------------------------------------------------------- 任务

        private void ActionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_category != "vanilla")
            {
                DownloadResource();
                return;
            }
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

            string javaPath = JavaPathProvider?.Invoke();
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

            RunTask(title, token => MergedInstaller.InstallAsync(mcDir, remote, option.Kind, loaderVersion, javaPath,
                m => Report?.Invoke(m, false),
                (percent, text) => Progress(percent, text),
                token));
        }

        /// <summary>唯一的耗时任务入口：进度统一交给窗口底部那条进度条。</summary>
        private async void RunTask(string title, Func<CancellationToken, Task> work)
        {
            _busy = true;
            ActionButton.IsEnabled = false;
            CancelButton.Visibility = Visibility.Visible;
            _cts = new CancellationTokenSource();
            TaskProgress.Shared.Begin(TaskKind.Download, title + " …");
            try
            {
                await work(_cts.Token).ConfigureAwait(true);
                Report?.Invoke(title + " 完成。", false);
                OnInstalled?.Invoke();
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
                ActionButton.IsEnabled = true;
                CancelButton.Visibility = Visibility.Collapsed;
                TaskProgress.Shared.End();
                _cts?.Dispose();
                _cts = null;
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _cts?.Cancel();
            }
            catch
            {
            }
        }

        /// <summary>进度与状态文字统一走 TaskProgress（窗口底部那条），下载页自己不再有进度条。</summary>
        private void Progress(double percent, string text)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => Progress(percent, text)));
                return;
            }
            TaskProgress.Shared.Update(percent, text);
        }
    }
}
