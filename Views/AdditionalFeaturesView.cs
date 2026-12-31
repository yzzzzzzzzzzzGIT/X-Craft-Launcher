using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using XCraft.Core;
using XCraft.Themes;

namespace XCraft.Views
{
    internal sealed partial class AdditionalFeaturesView : DockPanel
    {
        private readonly Window _owner;
        private readonly Config _config;
        private readonly Func<GameVersion> _selectedInstance;
        private readonly Func<GameVersion, bool> _isRunning;
        private readonly ContentControl _content = new ContentControl();
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        private readonly Dictionary<string, RadioButton> _tabs = new Dictionary<string, RadioButton>();
        private Action _refresh;

        internal AdditionalFeaturesView(Window owner, Config config, Func<GameVersion> selectedInstance,
            Func<GameVersion, bool> isRunning, FrameworkElement credits, FrameworkElement preferences,
            Func<DownloadView> maps, bool experimental)
        {
            _owner = owner;
            _config = config;
            _selectedInstance = selectedInstance;
            _isRunning = isRunning;

            var headings = experimental
                ? new[] { "日志", "存档", "地图下载", "基岩版", "收藏", "插件与 API", "AI 工作台", "环境诊断", "交互与视觉", "故障演练", "偏好" }
                : new[] { "教程", "关于与致谢", "百宝箱" };
            var pages = experimental
                ? new Func<FrameworkElement>[]
                {
                    LogsPage, WorldsPage, () => { var view = maps(); _refresh = view.RefreshTarget; return view; },
                    BedrockLibraryPage, FavoritesPage, PluginsPage, WorkbenchPage, EnvironmentPage, VisualPage, ErrorPage,
                    () => { var panel = Card(out var view); panel.Children.Add(preferences); return view; }
                }
                : new Func<FrameworkElement>[] { TutorialPage, () => credits, ToolboxPage };
            Panel tabs = experimental ? (Panel)new StackPanel { Orientation = Orientation.Horizontal }
                : new UniformGrid { Rows = 1 };
            var bar = new Border
            {
                Child = experimental
                    ? (UIElement)new ScrollViewer
                    {
                        Content = tabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
                    }
                    : tabs,
                Margin = new Thickness(0, 0, 0, 13)
            };
            bar.SetResourceReference(StyleProperty, "SegmentBar");
            SetDock(bar, Dock.Top);
            Children.Add(bar);
            SetDock(_status, Dock.Bottom);
            _status.SetResourceReference(StyleProperty, "Caption");
            Children.Add(_status);
            Children.Add(_content);

            string group = "additional-" + Guid.NewGuid();
            for (int index = 0; index < headings.Length; index++)
            {
                var page = pages[index];
                FrameworkElement surface = null;
                Action refreshPage = null;
                var tab = new RadioButton
                {
                    Content = headings[index], GroupName = group, Margin = new Thickness(2), Padding = new Thickness(10, 9, 10, 9)
                };
                if (experimental) tab.MinWidth = 72;
                tab.SetResourceReference(StyleProperty, "Segment");
                tab.Checked += (sender, args) =>
                {
                    _status.Text = "";
                    if (surface == null)
                    {
                        _refresh = null;
                        surface = page();
                        refreshPage = _refresh;
                    }
                    _refresh = refreshPage;
                    _content.Content = surface;
                    Refresh();
                };
                _tabs.Add(headings[index], tab);
                tabs.Children.Add(tab);
            }
            ((RadioButton)tabs.Children[0]).IsChecked = true;
        }

        internal void SelectTab(string name)
        {
            if (_tabs.TryGetValue(name, out var tab)) tab.IsChecked = true;
        }

        internal void Refresh()
        {
            try { _refresh?.Invoke(); }
            catch (Exception ex) { _status.Text = ex.Message; }
        }

        private string InstanceDirectory(GameVersion instance) =>
            instance == null ? null : InstanceExporter.InstanceDir(instance.Root, instance.Id, _config.IsolateInstance(instance));

        private StackPanel Card(out FrameworkElement view)
        {
            var body = new StackPanel();
            var border = new Border { Child = body, Margin = new Thickness(0, 0, 4, 4) };
            border.SetResourceReference(StyleProperty, "Card");
            view = new ScrollViewer { Content = border, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            return body;
        }

        private static TextBox TextField(bool multiline = false, bool readOnly = false)
        {
            return new TextBox
            {
                IsReadOnly = readOnly,
                AcceptsReturn = multiline,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
                Height = multiline ? (readOnly ? 240 : 100) : double.NaN,
                Margin = new Thickness(0, 4, 0, 12)
            };
        }

        private static void Label(Panel panel, string text)
        {
            var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
            label.SetResourceReference(StyleProperty, "Caption");
            panel.Children.Add(label);
        }

        private static void CaptionFor(Panel panel, Control control, string text)
        {
            var label = new Label { Content = text, Target = control, Padding = new Thickness(0, 5, 0, 3) };
            label.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            panel.Children.Add(label);
            panel.Children.Add(control);
            System.Windows.Automation.AutomationProperties.SetName(control, text);
        }

        private static WrapPanel Actions(Panel panel)
        {
            var row = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 7) };
            panel.Children.Add(row);
            return row;
        }

        private Button ActionButton(Panel panel, string title, Action action) =>
            AsyncButton(panel, title, () => { action(); return Task.CompletedTask; });

        private Button AsyncButton(Panel panel, string title, Func<Task> action)
        {
            var button = new Button { Content = title, Margin = new Thickness(0, 0, 8, 6) };
            button.Click += async (sender, args) =>
            {
                _status.Text = "";
                button.IsEnabled = false;
                try { await action(); }
                catch (OperationCanceledException) { _status.Text = "操作已取消。"; }
                catch (Exception ex) { _status.Text = ex.Message; }
                finally { button.IsEnabled = true; }
            };
            panel.Children.Add(button);
            return button;
        }

        private void Copy(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Clipboard.SetText(text);
            _status.Text = "已复制。";
        }

        private static void Open(string target)
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }

        private FrameworkElement ToolboxPage()
        {
            var body = Card(out var view);
            var choices = new[]
            {
                "JSON 检查与排版", "坐标换算", "离线 UUID", "Base64 编码", "Base64 解码",
                "URL 百分号编码", "URL 百分号解码", "逐行去重", "逐行排序", "游戏时间换算",
                "整数进制换算", "随机 UUID", "文本字数与大小", "计算器", "文件下载"
            };
            var tool = new ComboBox { ItemsSource = choices, SelectedIndex = 0 };
            var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            var input = TextField(true);
            var output = TextField(true, true);
            CaptionFor(body, tool, "工具");
            body.Children.Add(hint);
            CaptionFor(body, input, "输入");
            var actions = Actions(body);
            tool.SelectionChanged += (sender, args) =>
            {
                hint.Text = ToolHint(tool.SelectedIndex);
                output.Clear();
            };
            hint.Text = ToolHint(0);
            AsyncButton(actions, "运行", async () =>
            {
                int selection = tool.SelectedIndex;
                string value = input.Text;
                if (selection == 14)
                {
                    if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var url) ||
                        (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp) ||
                        !string.IsNullOrEmpty(url.UserInfo))
                        throw new ArgumentException("请输入有效的 HTTP 或 HTTPS 下载地址。");
                    var dialog = new SaveFileDialog { FileName = "download", Filter = "所有文件|*.*" };
                    if (dialog.ShowDialog(_owner) != true) return;
                    if (File.Exists(dialog.FileName)) throw new IOException("请选择一个新文件名。");
                    string staging = dialog.FileName + "." + Guid.NewGuid().ToString("N") + ".download";
                    try
                    {
                        using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
                            await Downloader.DownloadAsync(url.AbsoluteUri, staging, null, timeout.Token);
                        File.Move(staging, dialog.FileName);
                    }
                    finally { if (File.Exists(staging)) File.Delete(staging); }
                    if (tool.SelectedIndex == selection) output.Text = dialog.FileName;
                    return;
                }
                string result = await Task.Run(() => RunTool(selection, value));
                if (tool.SelectedIndex == selection) output.Text = result;
            });
            ActionButton(actions, "复制结果", () => Copy(output.Text));
            CaptionFor(body, output, "结果");
            return view;
        }

        private static string ToolHint(int index)
        {
            switch (index)
            {
                case 1: return "输入 X Z，例如 800 -120，计算主世界与下界之间的对应坐标。";
                case 2: return "输入玩家名称。";
                case 9: return "输入 0 到 23999 的游戏刻数。";
                case 10: return "输入十进制整数，输出二进制、八进制和十六进制。";
                case 11: return "点击运行生成一个随机 UUID。";
                case 13: return "输入四则运算表达式，例如 (12 + 3) * 4。";
                case 14: return "粘贴一个文件的下载地址，运行后选择保存位置。";
                default: return "";
            }
        }

        internal static string RunTool(int selection, string value)
        {
            switch (selection)
            {
                case 0:
                    var serializer = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                    return FormatJson(serializer.Serialize(serializer.DeserializeObject(value)));
                case 1:
                    var coordinates = value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (coordinates.Length != 2 ||
                        !double.TryParse(coordinates[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                        !double.TryParse(coordinates[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double z) ||
                        !(Math.Abs(x) <= 30_000_000 && Math.Abs(z) <= 30_000_000))
                        throw new ArgumentException("请输入两个有效的 X、Z 坐标。");
                    return FormattableString.Invariant($"主世界 → 下界   X {x / 8:G}，Z {z / 8:G}\n下界 → 主世界   X {x * 8:G}，Z {z * 8:G}");
                case 2:
                    if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("请输入玩家名称。");
                    return Guid.Parse(Launcher.OfflineUuid(value.Trim())).ToString();
                case 3: return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
                case 4: return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(value));
                case 5: return Uri.EscapeDataString(value);
                case 6: return Uri.UnescapeDataString(value);
                case 7: return string.Join(Environment.NewLine, Lines(value).Distinct(StringComparer.Ordinal));
                case 8: return string.Join(Environment.NewLine, Lines(value).OrderBy(line => line, StringComparer.Ordinal));
                case 9:
                    if (!int.TryParse(value, out int ticks) || ticks < 0 || ticks >= 24000)
                        throw new ArgumentException("刻数应在 0 到 23999 之间。");
                    return TimeSpan.FromMinutes((ticks * 60 / 1000 + 360) % 1440).ToString(@"hh\:mm", CultureInfo.InvariantCulture);
                case 10:
                    if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number) || number < 0)
                        throw new ArgumentException("请输入 0 到 " + long.MaxValue + " 之间的整数。");
                    return "二进制  " + Convert.ToString(number, 2) + "\n八进制  " + Convert.ToString(number, 8) +
                        "\n十六进制  " + Convert.ToString(number, 16).ToUpperInvariant();
                case 11: return Guid.NewGuid().ToString();
                case 12:
                    return "字符（字素）  " + new StringInfo(value).LengthInTextElements +
                        "\n行数  " + (value.Length == 0 ? 0 : Lines(value).Length) +
                        "\nUTF-8 字节  " + Encoding.UTF8.GetByteCount(value);
                case 13:
                    if (value.Length > 256 || !System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[0-9+*/%().\s-]+\z"))
                        throw new ArgumentException("请输入长度不超过 256 的四则运算表达式。");
                    using (var table = new System.Data.DataTable { Locale = CultureInfo.InvariantCulture })
                    {
                        object result = table.Compute(value, "");
                        double numeric = Convert.ToDouble(result, CultureInfo.InvariantCulture);
                        if (double.IsInfinity(numeric) || double.IsNaN(numeric)) throw new ArithmeticException("结果不是有限数。");
                        return Convert.ToString(result, CultureInfo.InvariantCulture);
                    }
                default: throw new ArgumentOutOfRangeException(nameof(selection));
            }
        }

        private static string[] Lines(string value) => value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        private static string FormatJson(string json)
        {
            var result = new StringBuilder();
            int depth = 0;
            bool quoted = false;
            bool escaped = false;
            bool pendingIndent = false;
            for (int index = 0; index < json.Length; index++)
            {
                char current = json[index];
                if (quoted)
                {
                    result.Append(current);
                    if (current == '"' && !escaped) quoted = false;
                    escaped = current == '\\' && !escaped;
                    continue;
                }
                if (current == '}' || current == ']')
                {
                    depth--;
                    if (json[index - 1] != '{' && json[index - 1] != '[') result.AppendLine().Append(' ', depth * 2);
                    pendingIndent = false;
                }
                if (pendingIndent)
                {
                    result.AppendLine().Append(' ', depth * 2);
                    pendingIndent = false;
                }
                result.Append(current);
                if (current == '"') quoted = true;
                if (current == '{' || current == '[') { depth++; pendingIndent = true; }
                if (current == ',') pendingIndent = true;
                if (current == ':') result.Append(' ');
            }
            return result.ToString();
        }

        private FrameworkElement LogsPage()
        {
            var body = Card(out var view);
            var kind = new ComboBox
            {
                ItemsSource = new[] { "游戏日志", "启动器日志", "启动参数日志", "崩溃报告分析" },
                SelectedIndex = 0
            };
            var output = TextField(true, true);
            string currentFile = null;
            int request = 0;
            async Task Read()
            {
                int ticket = ++request;
                var instance = _selectedInstance();
                string directory = InstanceDirectory(instance);
                int source = kind.SelectedIndex;
                currentFile = null;
                output.Text = "正在读取…";
                try
                {
                    string path = source == 1 ? AppLog.Today
                        : source == 2 ? Path.Combine(LaunchLog.Dir, "launch-latest.log")
                        : directory == null || source == 3 ? null : Path.Combine(directory, "logs", "latest.log");
                    string text = await Task.Run(() => source == 3 && directory != null
                        ? CrashAnalyzer.Analyze(directory, instance.Root).Text : ReadLog(path));
                    if (ticket != request) return;
                    currentFile = path;
                    output.Text = text;
                }
                catch (Exception ex) { if (ticket == request) output.Text = ex.Message; }
            }
            CaptionFor(body, kind, "日志来源");
            var actions = Actions(body);
            AsyncButton(actions, "刷新", Read);
            ActionButton(actions, "复制", () => Copy(output.SelectionLength > 0 ? output.SelectedText : output.Text));
            ActionButton(actions, "打开文件", () =>
            {
                if (!File.Exists(currentFile)) throw new FileNotFoundException("当前没有可打开的日志。");
                Open(currentFile);
            });
            CaptionFor(body, output, "日志内容");
            kind.SelectionChanged += (sender, args) => _ = Read();
            _refresh = () => _ = Read();
            return view;
        }

        internal static string ReadLog(string path)
        {
            if (!File.Exists(path)) return "暂无日志文件。";
            const int maxBytes = 256 * 1024;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bool truncated = file.Length > maxBytes;
                var bytes = new byte[(int)Math.Min(file.Length, maxBytes)];
                if (truncated) file.Seek(-bytes.Length, SeekOrigin.End);
                int used = 0, read;
                while (used < bytes.Length && (read = file.Read(bytes, used, bytes.Length - used)) > 0) used += read;
                string text = Encoding.UTF8.GetString(bytes, 0, used).TrimStart('\uFEFF');
                if (!truncated) return text;
                int newline = text.IndexOf('\n');
                return "（仅显示日志末尾）" + Environment.NewLine + (newline < 0 ? text : text.Substring(newline + 1));
            }
        }

        private FrameworkElement WorldBackupPage()
        {
            var body = Card(out var view);
            var worlds = new ComboBox { DisplayMemberPath = "Name" };
            var directoryLabel = new TextBlock { TextWrapping = TextWrapping.Wrap };
            body.Children.Add(directoryLabel);
            CaptionFor(body, worlds, "世界");
            var actions = Actions(body);
            string saves = null;
            void Reload()
            {
                var instance = _selectedInstance();
                string directory = InstanceDirectory(instance);
                saves = directory == null ? null : Path.Combine(directory, "saves");
                directoryLabel.Text = instance == null ? "请先在游戏主页选择一个实例。" : instance.DisplayName + " · " + saves;
                string previous = (worlds.SelectedItem as DirectoryInfo)?.FullName;
                var list = Directory.Exists(saves) ? new DirectoryInfo(saves).EnumerateDirectories()
                    .Where(item => WorldBackup.IsWorld(item.FullName)).OrderBy(item => item.Name).ToList()
                    : new List<DirectoryInfo>();
                worlds.ItemsSource = list;
                worlds.SelectedItem = list.FirstOrDefault(item => item.FullName == previous) ?? list.FirstOrDefault();
            }
            void EnsureStopped()
            {
                var instance = _selectedInstance();
                if (instance == null) throw new InvalidOperationException("请先选择一个游戏实例。");
                if (_isRunning(instance)) throw new InvalidOperationException("请先退出当前实例中的游戏。");
            }
            ActionButton(actions, "刷新", Reload);
            ActionButton(actions, "打开存档目录", () =>
            {
                if (!Directory.Exists(saves)) throw new DirectoryNotFoundException("当前实例还没有存档目录。");
                Open(saves);
            });
            AsyncButton(actions, "备份世界", async () =>
            {
                EnsureStopped();
                if (!(worlds.SelectedItem is DirectoryInfo world)) throw new InvalidOperationException("请先选择世界。");
                var dialog = new SaveFileDialog { FileName = world.Name + ".zip", Filter = "世界备份|*.zip" };
                if (dialog.ShowDialog(_owner) != true) return;
                await Task.Run(() => WorldBackup.Export(world.FullName, dialog.FileName));
                _status.Text = "已备份到 " + dialog.FileName;
            });
            AsyncButton(actions, "从 ZIP 导入", async () =>
            {
                EnsureStopped();
                var dialog = new OpenFileDialog { Filter = "世界备份|*.zip" };
                if (dialog.ShowDialog(_owner) != true) return;
                string target = saves;
                string name = Path.GetFileNameWithoutExtension(dialog.FileName);
                await Task.Run(() => WorldBackup.Import(dialog.FileName, target, name));
                Reload();
                _status.Text = "已导入 " + name;
            });
            _refresh = Reload;
            return view;
        }

        private FrameworkElement FavoritesPage()
        {
            var body = Card(out var view);
            var favorites = new ListBox { DisplayMemberPath = nameof(ResourceFavorite.Title), Height = 252 };
            var link = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var list = _config.ResourceFavorites ?? (_config.ResourceFavorites = new List<ResourceFavorite>());
            void Reload()
            {
                var previous = favorites.SelectedItem;
                favorites.ItemsSource = list.ToArray();
                favorites.SelectedItem = previous is ResourceFavorite item && list.Contains(item) ? item : list.FirstOrDefault();
                if (list.Count == 0) link.Text = "在下载中心的资源详情中点击「收藏」。";
            }
            favorites.SelectionChanged += (sender, args) => link.Text = (favorites.SelectedItem as ResourceFavorite)?.Url ?? "";
            CaptionFor(body, favorites, "已收藏的资源");
            body.Children.Add(link);
            var actions = Actions(body);
            ActionButton(actions, "打开项目页", () =>
            {
                var favorite = favorites.SelectedItem as ResourceFavorite;
                if (!Uri.TryCreate(favorite?.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
                    (url.Host != "modrinth.com" && url.Host != "www.curseforge.com"))
                    throw new InvalidOperationException("请先选择有效的资源链接。");
                Open(url.AbsoluteUri);
            });
            ActionButton(actions, "取消收藏", () =>
            {
                if (!(favorites.SelectedItem is ResourceFavorite favorite)) return;
                list.Remove(favorite);
                _config.Save();
                Reload();
            });
            _refresh = Reload;
            return view;
        }

        private FrameworkElement AssistantPage()
        {
            var body = Card(out var view);
            var endpoint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            body.Children.Add(endpoint);
            var transcript = TextField(true, true);
            var input = TextField(true);
            input.MaxLength = 12000;
            CaptionFor(body, transcript, "对话");
            CaptionFor(body, input, "消息");
            var actions = Actions(body);
            var history = new List<KeyValuePair<string, string>>();
            CancellationTokenSource pending = null;
            void ShowTranscript()
            {
                transcript.Text = string.Join(Environment.NewLine + Environment.NewLine, history.Select(message =>
                    (message.Key == "user" ? "你" : "AI 助手") + Environment.NewLine + message.Value));
                transcript.ScrollToEnd();
            }
            AsyncButton(actions, "发送", async () =>
            {
                string prompt = input.Text.Trim();
                if (prompt.Length == 0) throw new ArgumentException("请输入消息。");
                var settings = Tuple.Create(_config.CrashAiEndpoint, _config.ReadCrashAiKey(), _config.CrashAiModel);
                var outgoing = new KeyValuePair<string, string>("user", prompt);
                using (var token = new CancellationTokenSource())
                {
                    pending = token;
                    _status.Text = "正在等待 AI 回复…";
                    try
                    {
                        var window = history.Skip(Math.Max(0, history.Count - 12)).Concat(new[] { outgoing });
                        string answer = await CrashAi.SendAsync(settings, window, token.Token);
                        token.Token.ThrowIfCancellationRequested();
                        history.Add(outgoing);
                        history.Add(new KeyValuePair<string, string>("assistant", answer));
                        if (input.Text.Trim() == prompt) input.Clear();
                        ShowTranscript();
                        _status.Text = "";
                    }
                    finally { pending = null; }
                }
            });
            ActionButton(actions, "停止", () => pending?.Cancel());
            ActionButton(actions, "新对话", () =>
            {
                pending?.Cancel();
                history.Clear();
                input.Clear();
                ShowTranscript();
                _status.Text = "";
            });
            ActionButton(actions, "复制对话", () => Copy(transcript.Text));
            _refresh = () =>
            {
                try
                {
                    Uri service = CrashAi.Endpoint(_config.CrashAiEndpoint);
                    endpoint.Text = "发送时会把输入和最近的对话发送至 " + service.GetLeftPart(UriPartial.Authority) + "。";
                }
                catch (InvalidOperationException ex) { endpoint.Text = ex.Message; }
            };
            return view;
        }

        private FrameworkElement EnvironmentPage()
        {
            var body = Card(out var view);
            var actions = Actions(body);
            var output = TextField(true, true);
            ActionButton(actions, "内存快照", () =>
            {
                var device = new Microsoft.VisualBasic.Devices.ComputerInfo();
                using (var process = Process.GetCurrentProcess())
                    output.Text = $"可用物理内存 {device.AvailablePhysicalMemory / 1048576:N0} MB\n" +
                        $"物理内存总量 {device.TotalPhysicalMemory / 1048576:N0} MB\n" +
                        $"启动器工作集 {process.WorkingSet64 / 1048576:N0} MB\n托管堆 {GC.GetTotalMemory(false) / 1048576:N0} MB";
            });
            ActionButton(actions, "磁盘余量", () =>
            {
                var drive = new DriveInfo(Path.GetPathRoot(Config.DataDirectory));
                output.Text = $"{drive.Name} 可用 {drive.AvailableFreeSpace / 1073741824d:N2} GiB\n" +
                    $"总容量 {drive.TotalSize / 1073741824d:N2} GiB";
            });
            ActionButton(actions, "渲染能力", () =>
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                output.Text = $"WPF 渲染层级 {RenderCapability.Tier >> 16}\n" +
                    $"显示缩放 {dpi.DpiScaleX:P0} × {dpi.DpiScaleY:P0}\n" +
                    $"启动器架构 {(Environment.Is64BitProcess ? "64 位" : "32 位")}\n系统 {Environment.OSVersion}";
            });
            AsyncButton(actions, "时钟探针", async () =>
            {
                var utc = DateTime.UtcNow;
                var watch = Stopwatch.StartNew();
                await Task.Delay(1000);
                output.Text = $"系统 UTC 时间 {(DateTime.UtcNow - utc).TotalMilliseconds:N1} ms\n" +
                    $"单调时钟 {watch.Elapsed.TotalMilliseconds:N1} ms";
            });
            AsyncButton(actions, "写入探针", async () =>
            {
                string result = await Task.Run(() =>
                {
                    Directory.CreateDirectory(Config.DataDirectory);
                    string path = Path.Combine(Config.DataDirectory, "write-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
                    string sample = "X Craft Launcher";
                    try
                    {
                        File.WriteAllText(path, sample);
                        return File.ReadAllText(path) == sample ? "写入与读回一致。" : "读回内容不一致。";
                    }
                    finally { if (File.Exists(path)) File.Delete(path); }
                });
                output.Text = result;
            });
            CaptionFor(body, output, "检测结果");
            return view;
        }

        private FrameworkElement VisualPage()
        {
            var body = Card(out var view);
            var sample = TextField(true);
            sample.Text = "中文输入 / Minecraft 1.21 / العربية / 日本語 / 👋";
            CaptionFor(body, sample, "字体与输入法测试");
            var actions = Actions(body);
            var output = TextField(true, true);
            ActionButton(actions, "预览页面动效", () => Motion.Enter(sample, y: 12, duration: 300, pageTransition: false));
            ActionButton(actions, "检测文字对比度", () =>
            {
                var text = (SolidColorBrush)FindResource("TextBrush");
                var surface = (Brush)FindResource("CardBrush");
                // 毛玻璃各色标共用底色，透明度不同，实际对比度还取决于窗口背景。
                Color colour = surface is SolidColorBrush solid ? solid.Color :
                    ((GradientBrush)surface).GradientStops[0].Color;
                double a = Luminance(text.Color);
                double b = Luminance(colour);
                output.Text = $"当前主题文字与卡片底色的对比度 {(Math.Max(a, b) + .05) / (Math.Min(a, b) + .05):F2}:1"
                    + (colour.A < 255 ? "（按底色估算，实际值随背景变化）" : "");
            });
            AsyncButton(actions, "计时 UI 调度", async () =>
            {
                var results = new List<string>();
                for (int i = 0; i < 5; i++)
                {
                    var watch = Stopwatch.StartNew();
                    await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    results.Add($"{watch.Elapsed.TotalMilliseconds:F2} ms");
                }
                output.Text = string.Join(Environment.NewLine, results);
            });
            ActionButton(actions, "复制测试文本", () => Copy(sample.Text));
            CaptionFor(body, output, "检测结果");
            return view;
        }

        private static double Luminance(Color color)
        {
            double Linear(byte channel)
            {
                double normalized = channel / 255d;
                return normalized <= .04045 ? normalized / 12.92 : Math.Pow((normalized + .055) / 1.055, 2.4);
            }
            return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        }

        private FrameworkElement ErrorPage()
        {
            var body = Card(out var view);
            var actions = Actions(body);
            var output = TextField(true, true);
            async Task Capture(Func<Task> work)
            {
                try { await work(); }
                catch (Exception ex) { output.Text = ex.ToString(); }
            }
            AsyncButton(actions, "后台线程异常", () => Capture(() => Task.Run(() =>
                throw new InvalidOperationException("实验性后台任务", new IOException("模拟的内部错误")))));
            AsyncButton(actions, "损坏 JSON", () => Capture(() => Task.Run(() => Json.ParseText("{\"example\": ["))));
            AsyncButton(actions, "网络超时", () => Capture(async () =>
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150)))
                    await Task.Delay(TimeSpan.FromSeconds(2), timeout.Token);
            }));
            ActionButton(actions, "复制结果", () => Copy(output.Text));
            CaptionFor(body, output, "捕获的异常");
            return view;
        }
    }
}
