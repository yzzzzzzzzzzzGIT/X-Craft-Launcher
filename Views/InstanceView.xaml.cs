using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using XCraft.Core;
using WinForms = System.Windows.Forms;

namespace XCraft.Views
{
    public partial class InstanceView : UserControl
    {
        public Func<string> GameDirProvider { get; set; }
        public Func<string> VersionIdProvider { get; set; }
        public Func<bool> IsolationProvider { get; set; }
        public Func<string> GameVersionProvider { get; set; }
        public Func<string> LoaderProvider { get; set; }
        public Func<string> CurseForgeKeyProvider { get; set; }
        public Func<string> JavaPathProvider { get; set; }
        public Action<string, bool> Report { get; set; }
        public Action OnJavaChanged { get; set; }

        private List<InstalledMod> _mods = new List<InstalledMod>();
        private bool _busy;

        public InstanceView()
        {
            InitializeComponent();
        }

        public void ScrollTo(double offset)
        {
            if (MainScroll == null) return;
            UpdateLayout();
            MainScroll.UpdateLayout();
            MainScroll.ScrollToVerticalOffset(offset);
        }

        private string GameDir => GameDirProvider?.Invoke() ?? "";        private string VersionId => VersionIdProvider?.Invoke() ?? "";
        private bool Isolation => IsolationProvider == null || IsolationProvider();
        private string InstanceDir => InstanceExporter.InstanceDir(GameDir, VersionId, true);
        private string ModsDir => ModScanner.ModsDir(InstanceDir);

        public void Refresh()
        {
            UpdateSubtitle();
            RefreshMods();
            UpdateJavaStatus();
        }

        private void Say(string message, bool error = false) => Report?.Invoke(message, error);

        private void UpdateSubtitle()
        {
            if (string.IsNullOrEmpty(VersionId))
            {
                InstanceSub.Text = "当前实例：先在主页选一个版本";
                return;
            }
            InstanceSub.Text = "当前实例：" + VersionId + "  ·  " + InstanceDir +
                               (Isolation ? "（版本隔离）" : "（共用根目录）");
        }

        // ------------------------------------------------------------ 模组

        private void RefreshMods()
        {
            UpdateSubtitle();
            try
            {
                _mods = ModScanner.Scan(ModsDir);
            }
            catch (Exception ex)
            {
                _mods = new List<InstalledMod>();
                ModStatus.Text = "读 mods 出错：" + ex.Message;
                return;
            }

            ModList.ItemsSource = null;
            ModList.ItemsSource = _mods;
            int enabled = _mods.Count(m => m.Enabled);
            ModCount.Text = _mods.Count == 0 ? "目录里没有 jar" : string.Format("{0} 个（启用 {1} / 禁用 {2}）",
                _mods.Count, enabled, _mods.Count - enabled);
            ModStatus.Text = ModsDir + (Directory.Exists(ModsDir) ? "" : "（目录不存在）");
        }

        private void ModRefresh_Click(object sender, RoutedEventArgs e)
        {
            RefreshMods();
            Say("已刷新模组列表。");
        }

        private List<InstalledMod> Selected()
        {
            var list = ModList.SelectedItems.OfType<InstalledMod>().ToList();
            if (list.Count == 0 && ModList.SelectedItem is InstalledMod single) list.Add(single);
            return list;
        }

        private void ToggleSelected(bool enable)
        {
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
            var targets = Selected();
            if (targets.Count == 0)
            {
                Say("先在列表里选一个模组。", true);
                return;
            }

            var answer = MessageBox.Show(
                "确定删除这 " + targets.Count + " 个文件？删了就没了（不进回收站）。\n\n" +
                string.Join("\n", targets.Take(6).Select(m => m.FileName)),
                "删除模组", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;

            int ok = targets.Count(m => ModScanner.Delete(m));
            RefreshMods();
            Say("已删除 " + ok + " 个模组。", ok != targets.Count);
        }

        private void ModCheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_mods.Count == 0)
            {
                Say("mods 里没有 jar，先装点东西。", true);
                return;
            }

            _busy = true;
            string gameVersion = GameVersionProvider?.Invoke();
            string loader = ModLoaderKey();
            ModStatus.Text = "正在向 Modrinth 查询…";

            Task.Run(() =>
            {
                ModScanner.UpdateSummary summary;
                try
                {
                    summary = ModScanner.CheckUpdates(_mods, gameVersion, loader, null);
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() =>
                    {
                        _busy = false;
                        ModStatus.Text = "检查更新失败：" + ex.Message;
                        Say("检查更新失败：" + ex.Message, true);
                    });
                    return;
                }

                Dispatcher.Invoke(() =>
                {
                    _busy = false;
                    ModList.Items.Refresh();
                    ModStatus.Text = summary.Text +
                                     (summary.Lines.Count > 0 ? "：" + string.Join("；", summary.Lines.Take(4)) : "");
                    Say(summary.Text, summary.Updated == 0);
                });
            });
        }

        private void ModApplyUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var targets = _mods.Where(m => m.UpdateAvailable).ToList();
            if (targets.Count == 0)
            {
                Say("没有待更新的模组，先点「检查更新」。", true);
                return;
            }

            _busy = true;
            string modsDir = ModsDir;
            ModStatus.Text = "正在更新 " + targets.Count + " 个模组…";
            Task.Run(() =>
            {
                try
                {
                    int done = ModScanner.ApplyUpdatesAsync(targets, modsDir,
                            null, m => Dispatcher.Invoke(() => ModStatus.Text = m), CancellationToken.None)
                        .GetAwaiter().GetResult();
                    Dispatcher.Invoke(() =>
                    {
                        _busy = false;
                        RefreshMods();
                        Say("更新完成：" + done + "/" + targets.Count + " 个。");
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() =>
                    {
                        _busy = false;
                        Say("更新失败：" + ex.Message, true);
                    });
                }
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
                    ExportFormatHint.Text = "mods 按 murmur2 指纹去 CurseForge 反查（需要 API Key），查不到的进 overrides/";
                    break;
                default:
                    ExportFormatHint.Text = "原样打包，不联网，装的时候整包解出来";
                    break;
            }
        }

        private void Export_Click(object sender, RoutedEventArgs e)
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
            string safeName = VersionId.Replace('\\', '_').Replace('/', '_');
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
                    IncludeSaves = ExpSaves.IsChecked == true,
                    IncludeResourcePacks = ExpResourcePacks.IsChecked == true,
                    IncludeShaderPacks = ExpShaderPacks.IsChecked == true,
                    IncludeScreenshots = ExpScreenshots.IsChecked == true,
                    IncludeConfig = ExpConfig.IsChecked == true,
                    IncludeLogs = ExpLogs.IsChecked == true
                };

                _busy = true;
                ExportStatus.Text = "正在收集文件…";
                string mcDir = GameDir;
                string versionId = VersionId;
                bool isolation = Isolation;
                string zipPath = dialog.FileName;
                string apiKey = CurseForgeKeyProvider?.Invoke() ?? "";

                Task.Run(() =>
                {
                    try
                    {
                        PackExportResult result;
                        if (format == PackFormat.Zip)
                        {
                            ExportResult plain = InstanceExporter.Export(mcDir, versionId, isolation, zipPath,
                                options, text => Dispatcher.BeginInvoke(new Action(() => ExportStatus.Text = text)));
                            result = new PackExportResult
                            {
                                Path = plain.Path,
                                Format = PackFormat.Zip,
                                Entries = plain.EntryCount,
                                Bytes = plain.TotalBytes,
                                Linked = 0,
                                Overrides = plain.EntryCount
                            };
                            result.Warnings.AddRange(plain.Warnings);
                        }
                        else
                        {
                            result = PackExporter.Export(mcDir, versionId, isolation, zipPath, format, options,
                                apiKey, text => Dispatcher.BeginInvoke(new Action(() => ExportStatus.Text = text)));
                        }

                        Dispatcher.Invoke(() =>
                        {
                            _busy = false;
                            ExportStatus.Text = result.Text;
                            Say("导出完成：" + result.FormatName + "（" + result.Entries + " 项）→ " + zipPath);
                        });
                    }
                    catch (Exception ex)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            _busy = false;
                            ExportStatus.Text = "导出失败：" + ex.Message;
                            Say("导出失败：" + ex.Message, true);
                        });
                    }
                });
            }
        }

        // ------------------------------------------------------------ OptiFine

        private List<OptiFineVersion> _optiFineList;

        private void OptiFineRefresh_Click(object sender, RoutedEventArgs e)
        {
            OptiFineStatus.Text = "正在拉 OptiFine 版本列表…";
            Task.Run(() =>
            {
                try
                {
                    var all = OptiFine.FetchList();
                    Dispatcher.Invoke(() =>
                    {
                        _optiFineList = all;
                        FillOptiFineBox();
                        OptiFineStatus.Text = "共 " + all.Count + " 个版本";
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() => OptiFineStatus.Text = "拉列表失败：" + ex.Message);
                }
            });
        }

        private void FillOptiFineBox()
        {
            if (OptiFineBox == null || _optiFineList == null) return;
            string gameVersion = GameVersionProvider?.Invoke();
            if (string.IsNullOrEmpty(gameVersion))
            {
                gameVersion = VersionId;
                int dash = (gameVersion ?? "").IndexOf('-');
                if (dash > 0) gameVersion = gameVersion.Substring(0, dash);
            }

            var matches = OptiFine.FilterForGame(_optiFineList, gameVersion)
                .Where(v => !v.IsPreview)
                .OrderByDescending(v => v.Patch, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (matches.Count == 0)
                matches = OptiFine.FilterForGame(_optiFineList, gameVersion).ToList();

            OptiFineBox.ItemsSource = matches;
            OptiFineBox.DisplayMemberPath = "DisplayName";
            if (matches.Count > 0) OptiFineBox.SelectedIndex = 0;
            OptiFineHint.Text = matches.Count == 0
                ? "没找到 " + (gameVersion ?? "该游戏版本") + " 的 OptiFine 版本"
                : matches.Count + " 个可选；Forge 用户注意版本要对得上";
        }

        private void OptiFineInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var version = OptiFineBox?.SelectedItem as OptiFineVersion;
            if (version == null)
            {
                Say("先点「刷新版本」再选一个 OptiFine 版本。", true);
                return;
            }
            if (string.IsNullOrEmpty(VersionId))
            {
                Say("先在主页选一个版本，OptiFine 要叠在它上面。", true);
                return;
            }

            string mcDir = GameDir;
            string baseId = VersionId;
            string javaPath = JavaPathProvider?.Invoke();
            _busy = true;
            OptiFineStatus.Text = "准备安装 " + version.DisplayName + "…";

            Task.Run(async () =>
            {
                try
                {
                    var result = await Task.Run(() => OptiFine.InstallAsync(mcDir, baseId, version, javaPath,
                        text => Dispatcher.BeginInvoke(new Action(() => OptiFineStatus.Text = text)),
                        (p, t) => Dispatcher.BeginInvoke(new Action(() => OptiFineStatus.Text = t)),
                        CancellationToken.None)).ConfigureAwait(false);
                    Dispatcher.Invoke(() =>
                    {
                        _busy = false;
                        OptiFineStatus.Text = "（" + result.RouteText + "）" + result.Message;
                        Say(result.Route == OptiFineRoute.Degraded
                            ? "OptiFine 没自动装成，界面里给了手动步骤。"
                            : "OptiFine 完成：" + result.VersionId, result.Route == OptiFineRoute.Degraded);
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() =>
                    {
                        _busy = false;
                        OptiFineStatus.Text = "安装失败：" + ex.Message;
                        Say("OptiFine 安装失败：" + ex.Message, true);
                    });
                }
            });
        }

        // ------------------------------------------------------------ 崩溃分析

        private void CrashAnalyze_Click(object sender, RoutedEventArgs e)
        {
            CrashOutput.Text = "正在读日志…";
            string instance = InstanceDir;
            string mcDir = GameDir;
            Task.Run(() =>
            {
                CrashAnalysis analysis;
                try
                {
                    analysis = CrashAnalyzer.Analyze(instance, mcDir);
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() =>
                    {
                        CrashOutput.Text = "分析失败：" + ex.Message;
                        Say("崩溃分析失败：" + ex.Message, true);
                    });
                    return;
                }

                Dispatcher.Invoke(() =>
                {
                    CrashOutput.Text = analysis.Text;
                    Say(analysis.HasSource ? "结论：" + analysis.TopTitle : "没找到崩溃日志。", !analysis.HasSource);
                });
            });
        }

        // ------------------------------------------------------------ Java

        private void UpdateJavaStatus()
        {
            var local = JdkInstaller.ListLocal();
            string installed = local.Count == 0
                ? "还没下过 Java（启动器目录下没有 runtime\\jdk*）"
                : "已下载：" + string.Join("、", local.Select(j => j.Version + " → " + j.Path));

            string required = "选一个版本后显示所需 Java 大版本。";
            if (!string.IsNullOrEmpty(VersionId))
            {
                int major = JdkInstaller.RequiredMajor(VersionId);
                required = string.Format("版本 {0} 建议 Java {1}。", VersionId, major);
            }
            JavaStatus.Text = required + "  " + installed;
        }

        private void JavaInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var item = JavaMajorCombo.SelectedItem as ComboBoxItem;
            int major = 21;
            if (item != null) int.TryParse(item.Tag as string, out major);

            _busy = true;
            JavaDownloadStatus.Text = "正在向 Adoptium 查询 Java " + major + "…";
            Task.Run(() =>
            {
                try
                {
                    // Adoptium assets → Adoptium 直链 → Mojang 官方运行时，谁通算谁
                    JdkInstallResult result = JdkInstaller.InstallBestAsync(major,
                            p => Dispatcher.Invoke(() =>
                                JavaDownloadStatus.Text = string.Format("{0:0}% Java {1}", p, major)),
                            m => Dispatcher.Invoke(() => JavaDownloadStatus.Text = m),
                            CancellationToken.None)
                        .GetAwaiter().GetResult();

                    Dispatcher.Invoke(() =>
                    {
                        _busy = false;
                        JavaDownloadStatus.Text = result.Message;
                        UpdateJavaStatus();
                        Say(result.Ok ? "Java " + major + " 装好了：" + result.JavaPath : result.Message, !result.Ok);
                        if (result.Ok) OnJavaChanged?.Invoke();
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() =>
                    {
                        _busy = false;
                        JavaDownloadStatus.Text = "下载失败：" + ex.Message;
                        Say("Java 下载失败：" + ex.Message, true);
                    });
                }
            });
        }    }
}
