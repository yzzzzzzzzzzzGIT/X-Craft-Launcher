using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using XCraft.Core;

namespace XCraft.Views
{
    public partial class AccountView : UserControl
    {
        private readonly Config _config;
        private readonly Dictionary<string, SkinPreview> _profileSkins = new Dictionary<string, SkinPreview>();
        private bool _filling;
        private bool _officialBusy;
        private int _previewGeneration;
        private string _officialChoicesAccountId;
        private List<ProfileOption> _officialSkins = new List<ProfileOption>();
        private SkinPreview _shownSkin;

        public Action<string, bool> Report { get; set; }
        public event Action AccountChanged;
        public event Action<BitmapSource> AvatarChanged;

        public AccountView(Config config)
        {
            _config = config;
            InitializeComponent();
            Loaded += (sender, args) => LoadOfficialChoices();
        }

        public void Refresh()
        {
            _filling = true;
            try
            {
                AccountBox.ItemsSource = null;
                AccountBox.ItemsSource = _config.Accounts;
                AccountBox.SelectedItem = _config.SelectedAccount;
            }
            finally { _filling = false; }
            RefreshSelection();
        }

        private void AccountBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_filling || !(AccountBox.SelectedItem is Account account)) return;
            string before = _config.SelectedAccountId;
            _config.SelectedAccountId = account.Id;
            if (!_config.TrySave())
            {
                _config.SelectedAccountId = before;
                Refresh();
                Report?.Invoke("无法保存账户切换。", true);
                return;
            }
            RefreshSelection();
        }

        private void RefreshSelection()
        {
            var account = _config.SelectedAccount;
            if (account == null) return;
            CurrentName.Text = account.Name;
            CurrentSource.Text = account.TypeName;
            OfficialActions.Visibility = account.Type == AccountType.Microsoft ? Visibility.Visible : Visibility.Collapsed;
            OfficialSkinListButton.Visibility = OfficialActions.Visibility;
            if (_officialChoicesAccountId != account.Id)
            {
                _officialChoicesAccountId = null;
                _officialSkins.Clear();
                CapeBox.ItemsSource = null;
                OfficialChoices.IsEnabled = false;
                OfficialStatus.Text = "";
            }
            ImportSkinButton.Content = account.Type == AccountType.Microsoft ? "更换正版皮肤" : "导入 PNG";
            ResetSkinButton.Content = account.Type == AccountType.Microsoft ? "重置正版皮肤" : "还原皮肤";
            OfflineNameEditor.Visibility = account.Type == AccountType.Offline ? Visibility.Visible : Visibility.Collapsed;
            OfflineNameBox.Text = account.Name;
            FillModel(account.SlimSkin);
            AccountChanged?.Invoke();
            FillSkinLibrary();
            _ = RefreshAvatarAsync();
            if (IsLoaded) LoadOfficialChoices();
        }

        private void FillModel(bool slim)
        {
            _filling = true;
            try { ModelBox.SelectedIndex = slim ? 1 : 0; }
            finally { _filling = false; }
        }

        private async Task RefreshAvatarAsync(bool reload = false)
        {
            int generation = ++_previewGeneration;
            var account = _config.SelectedAccount;
            if (account == null) return;
            SkinPreview preview;
            if (account.Type != AccountType.Microsoft && !string.IsNullOrEmpty(account.LocalSkinId))
            {
                try
                {
                    preview = AccountAvatarLoader.Local(account.LocalSkinId, account.SlimSkin);
                    if (preview == null) throw new InvalidDataException("皮肤编号无效。");
                    var entry = _config.LocalSkins.FirstOrDefault(s => s.Id == account.LocalSkinId);
                    ShowSkin(preview, (entry?.Name ?? "自定义皮肤") + (account.Type == AccountType.Offline
                        ? " · 离线游戏" : " · 启动器预览"));
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is FormatException)
                {
                    ShowSkin(AccountAvatarLoader.Default(account.SlimSkin), "本地皮肤无法读取，请重新导入。");
                    return;
                }
            }

            bool defaultSlim = account.SlimSkin;
            if (account.Type != AccountType.Offline && !reload && _profileSkins.TryGetValue(account.Id, out preview))
            {
                ShowSkin(preview, "账户皮肤");
                return;
            }

            var cached = account.Type == AccountType.Offline ? null : AccountAvatarLoader.CachedProfile(account);
            if (cached != null)
            {
                _profileSkins[account.Id] = cached;
                ShowSkin(cached, "账户皮肤");
                if (!reload) return;
            }
            else ShowSkin(AccountAvatarLoader.Default(defaultSlim), account.Type == AccountType.Offline
                ? "默认皮肤" : "正在读取账户皮肤…");
            if (account.Type == AccountType.Offline) return;
            var profile = account.Clone();
            preview = await AccountAvatarLoader.LoadProfileAsync(profile);
            if (generation != _previewGeneration) return;
            if (preview == null)
            {
                SkinStatus.Text = cached == null ? "当前账户使用默认皮肤。" : "正在使用缓存的账户皮肤。";
                return;
            }
            account.ProfileSkinPng = profile.ProfileSkinPng;
            account.ProfileSkinSlim = profile.ProfileSkinSlim;
            _config.Save();
            _profileSkins[account.Id] = preview;
            ShowSkin(preview, "账户皮肤");
        }

        private void ShowSkin(SkinPreview preview, string status)
        {
            _shownSkin = preview;
            SkinHead.Source = preview.Head;
            SkinBody.SetSkin(preview);
            FillModel(preview.Slim);
            SkinStatus.Text = status;
            AvatarChanged?.Invoke(preview.Head);
        }

        private void Model_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_filling || SkinStatus == null || _config.SelectedAccount == null) return;
            var account = _config.SelectedAccount;
            if (account.Type == AccountType.Microsoft) return;
            if (account.Type != AccountType.Offline && string.IsNullOrEmpty(account.LocalSkinId))
            {
                if (_profileSkins.TryGetValue(account.Id, out var preview))
                {
                    FillModel(preview.Slim);
                    SkinStatus.Text = "先导入 PNG，即可切换本地预览的模型。";
                    return;
                }
            }
            ApplySkin(account.LocalSkinId, ModelBox.SelectedIndex == 1);
        }

        private void AddAccount_Click(object sender, RoutedEventArgs e) => AddAccount();

        public void AddAccount()
        {
            if (_officialBusy) return;
            var owner = Window.GetWindow(this);
            var dialog = new LoginWindow(_config.SelectedAccount, _config.MicrosoftClientId) { Owner = owner };
            if (dialog.ShowDialog() != true || dialog.Result == null) return;
            var account = dialog.Result;
            account.Id = Guid.NewGuid().ToString("N");
            string before = _config.SelectedAccountId;
            _config.Accounts.Add(account);
            _config.SelectedAccountId = account.Id;
            if (!_config.TrySave())
            {
                _config.Accounts.Remove(account);
                _config.SelectedAccountId = before;
                Report?.Invoke("无法保存新账户。", true);
                return;
            }
            Refresh();
            Report?.Invoke("已添加账户：" + account.Display, false);
        }

        private void RemoveAccount_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is Account account)) return;
            if (_config.Accounts.Count <= 1)
            {
                Report?.Invoke("请至少保留一个账户。", true);
                return;
            }
            if (!ConfirmWindow.Ask(Window.GetWindow(this), "移除账户", "从启动器移除 " + account.Display + "？", "移除", true)) return;
            int index = _config.Accounts.IndexOf(account);
            string before = _config.SelectedAccountId;
            _config.Accounts.RemoveAt(index);
            if (before == account.Id) _config.SelectedAccountId = _config.Accounts[0].Id;
            if (!_config.TrySave())
            {
                _config.Accounts.Insert(index, account);
                _config.SelectedAccountId = before;
                Report?.Invoke("无法移除账户。", true);
                return;
            }
            _profileSkins.Remove(account.Id);
            Refresh();
        }

        private void SaveNickname_Click(object sender, RoutedEventArgs e)
        {
            var account = _config.SelectedAccount;
            if (account?.Type != AccountType.Offline) return;
            string name = OfflineNameBox.Text.Trim();
            if (name.Length < 1 || name.Length > 16)
            {
                Report?.Invoke("玩家名需要 1–16 个字符。", true);
                return;
            }
            if (name == account.Name) return;
            string previousName = account.Name;
            string previousUuid = account.Uuid;
            if (string.IsNullOrEmpty(previousUuid)) account.Uuid = Launcher.OfflineUuid(previousName);
            account.Name = name;
            if (!_config.TrySave())
            {
                account.Name = previousName;
                account.Uuid = previousUuid;
                Report?.Invoke("无法保存玩家昵称。", true);
                return;
            }
            Refresh();
            Report?.Invoke("已保存离线昵称。", false);
        }

        private async void ImportSkin_Click(object sender, RoutedEventArgs e)
        {
            if (_officialBusy) return;
            bool microsoft = _config.SelectedAccount?.Type == AccountType.Microsoft;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = microsoft ? "选择要上传到正版账户的 Minecraft 皮肤" : "导入 Minecraft 皮肤",
                Filter = "PNG 皮肤|*.png"
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                bool slim = ModelBox.SelectedIndex == 1;
                if (microsoft)
                {
                    await ChangeOfficialSkinAsync(dialog.FileName, slim);
                    return;
                }
                var entry = AccountAvatarLoader.Import(dialog.FileName, slim);
                _config.LocalSkins.Add(entry);
                if (ApplySkin(entry.Id, slim)) return;
                _config.LocalSkins.Remove(entry);
                DeleteSkinFile(entry);
                FillSkinLibrary();
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException || ex is FormatException)
            {
                SkinStatus.Text = "无法导入皮肤：" + ex.Message;
            }
        }

        private async void ResetSkin_Click(object sender, RoutedEventArgs e)
        {
            if (_config.SelectedAccount?.Type == AccountType.Microsoft)
            {
                if (!_officialBusy && ConfirmWindow.Ask(Window.GetWindow(this), "重置正版皮肤",
                    "将当前 Minecraft Java 正版账户恢复为官方默认皮肤。", "重置"))
                    await ChangeOfficialSkinAsync(null, false);
                return;
            }
            ApplySkin("", ModelBox.SelectedIndex == 1);
        }

        private async void ApplySkin_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is LocalSkinEntry entry)) return;
            if (_config.SelectedAccount?.Type == AccountType.Microsoft)
            {
                string path = AccountAvatarLoader.LocalPath(entry.Id);
                if (path != null) await ChangeOfficialSkinAsync(path, ModelBox.SelectedIndex == 1);
            }
            else ApplySkin(entry.Id, ModelBox.SelectedIndex == 1);
        }

        private Task ChangeOfficialSkinAsync(string path, bool slim, ProfileOption selectedSkin = null)
        {
            return RunOfficialAsync("更新正版皮肤", async account =>
            {
                byte[] bytes = null;
                SkinPreview preview = null;
                if (selectedSkin != null)
                {
                    preview = await AccountAvatarLoader.CacheTextureAsync(account.Clone(), selectedSkin.Url, slim, default);
                    if (preview == null) throw new InvalidDataException("无法下载所选皮肤。");
                    bytes = preview.Png;
                }
                else if (path != null)
                {
                    bytes = AccountAvatarLoader.ReadLocal(path);
                    preview = AccountAvatarLoader.Decode(bytes, slim);
                }
                if (bytes != null && preview.Texture.PixelWidth != 64)
                    throw new InvalidDataException("正版皮肤请使用 64×64 或 64×32 的 PNG。");

                await SendOfficialAsync(account, session => MicrosoftAuth.ChangeSkinAsync(session, bytes, slim), status => status);
                SetOfficialPreview(account, preview, preview == null ? "已重置正版皮肤" : "已更新正版皮肤");
                Report?.Invoke("已更新 Minecraft Java 正版账户的皮肤。", false);
                try { await LoadOfficialProfileAsync(account, updateLists: true, updatePreview: preview == null); }
                catch (Exception)
                {
                    _officialChoicesAccountId = null;
                    _officialSkins.Clear();
                    OfficialChoices.IsEnabled = false;
                    OfficialStatus.Text = "正版皮肤已更新，列表暂时无法同步。";
                }
            });
        }

        private void SetOfficialPreview(Account account, SkinPreview preview, string status)
        {
            account.ProfileSkinPng = preview == null ? "" : Convert.ToBase64String(preview.Png);
            account.ProfileSkinSlim = preview?.Slim == true;
            _config.Save();
            if (preview == null) _profileSkins.Remove(account.Id);
            else _profileSkins[account.Id] = preview;
            ++_previewGeneration;
            ShowSkin(preview ?? AccountAvatarLoader.Default(account.SlimSkin), status);
        }

        private async Task RunOfficialAsync(string operation, Func<Account, Task> action)
        {
            var account = _config.SelectedAccount;
            if (_officialBusy || account?.Type != AccountType.Microsoft) return;
            _officialBusy = true;
            AccountBox.IsEnabled = AddAccountButton.IsEnabled = OfficialActions.IsEnabled =
                OfficialSkinListButton.IsEnabled = ImportSkinButton.IsEnabled = ResetSkinButton.IsEnabled =
                ModelBox.IsEnabled = RefreshSkinButton.IsEnabled = false;
            OfficialStatus.Text = "正在" + operation + "…";
            try
            {
                await action(account);
            }
            catch (Exception ex)
            {
                string message = ex is InvalidDataException || ex is InvalidOperationException && ex.Message.StartsWith("Minecraft ")
                    ? ex.Message : "请检查网络或重新登录。";
                OfficialStatus.Text = operation + "失败。" + message;
                Report?.Invoke(OfficialStatus.Text, true);
            }
            finally
            {
                _officialBusy = false;
                AccountBox.IsEnabled = AddAccountButton.IsEnabled = OfficialActions.IsEnabled =
                    OfficialSkinListButton.IsEnabled = ImportSkinButton.IsEnabled = ResetSkinButton.IsEnabled =
                    ModelBox.IsEnabled = RefreshSkinButton.IsEnabled = true;
            }
        }

        private async Task<T> SendOfficialAsync<T>(Account account, Func<Account, Task<T>> send, Func<T, HttpStatusCode> statusOf)
        {
            bool expired = account.IsExpired(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var session = expired ? await RenewOfficialSessionAsync(account) : account;
            var result = await send(session);
            if (statusOf(result) == HttpStatusCode.Unauthorized && !expired)
                result = await send(await RenewOfficialSessionAsync(account));
            var status = statusOf(result);
            if ((int)status < 200 || (int)status >= 300)
                throw new InvalidOperationException("Minecraft 账户服务返回 HTTP " + (int)status + "。");
            return result;
        }

        private async Task<Account> RenewOfficialSessionAsync(Account account)
        {
            var refreshed = await MicrosoftAuth.RefreshAsync(account.Clone(), _config.MicrosoftClientId, _ => { });
            var current = _config.Accounts.FirstOrDefault(value => value.Id == account.Id);
            if (current != null)
            {
                current.AccessToken = refreshed.AccessToken;
                current.RefreshToken = refreshed.RefreshToken;
                current.ExpiresAt = refreshed.ExpiresAt;
                _config.TrySave();
            }
            return refreshed;
        }

        private bool ApplySkin(string id, bool slim)
        {
            var account = _config.SelectedAccount;
            if (account == null) return false;
            string oldId = account.LocalSkinId;
            bool oldSlim = account.SlimSkin;
            account.LocalSkinId = id;
            account.SlimSkin = slim;
            if (!_config.TrySave())
            {
                account.LocalSkinId = oldId;
                account.SlimSkin = oldSlim;
                FillModel(oldSlim);
                SkinStatus.Text = "无法保存皮肤设置。";
                return false;
            }

            FillSkinLibrary();
            _ = RefreshAvatarAsync();
            return true;
        }

        private async void RefreshAvatar_Click(object sender, RoutedEventArgs e)
        {
            if (_config.SelectedAccount?.Type == AccountType.Microsoft)
                await RunOfficialAsync("刷新皮肤", account => LoadOfficialProfileAsync(account, false, true));
            else
                await RefreshAvatarAsync(true);
        }

        private void LoadOfficialChoices()
        {
            var account = _config.SelectedAccount;
            if (account?.Type == AccountType.Microsoft && _officialChoicesAccountId != account.Id)
                _ = RunOfficialAsync("刷新皮肤与披风列表", value => LoadOfficialProfileAsync(value, true, false));
        }

        private async void RefreshOfficialList_Click(object sender, RoutedEventArgs e)
        {
            FillSkinLibrary();
            await RunOfficialAsync("刷新皮肤与披风列表", account => LoadOfficialProfileAsync(account, true, false));
        }

        private async Task LoadOfficialProfileAsync(Account account, bool updateLists, bool updatePreview)
        {
            var response = await SendOfficialAsync(account, MicrosoftAuth.ReadProfileAsync, result => result.Item1);
            var profile = response.Item2 ?? throw new InvalidDataException("账户服务没有返回有效资料。");
            var skins = ReadProfileOptions(profile, "skins", "皮肤");
            var activeSkin = skins.FirstOrDefault(option => option.Active);
            if (updateLists)
            {
                var capes = ReadProfileOptions(profile, "capes", "披风");
                var noCape = new ProfileOption { Name = "不佩戴披风", Label = "不佩戴披风" };
                capes.Insert(0, noCape);
                _officialSkins = skins;
                CapeBox.ItemsSource = capes;
                CapeBox.SelectedItem = capes.FirstOrDefault(option => option.Active) ?? noCape;
                OfficialChoices.IsEnabled = true;
                _officialChoicesAccountId = account.Id;
                OfficialStatus.Text = $"已刷新 · {skins.Count} 款正版皮肤 · {capes.Count - 1} 件披风";
            }
            if (updatePreview)
            {
                SkinPreview preview = null;
                if (activeSkin != null)
                {
                    preview = await AccountAvatarLoader.CacheTextureAsync(account.Clone(), activeSkin.Url, activeSkin.Slim, default);
                    if (preview == null) throw new InvalidDataException("无法下载当前正版皮肤。");
                }
                SetOfficialPreview(account, preview, preview == null ? "正版账户使用默认皮肤" : "已刷新正版皮肤");
                if (!updateLists) OfficialStatus.Text = "已刷新正版皮肤。";
            }

            string name = Json.GetStr(profile, "name");
            if (!string.IsNullOrWhiteSpace(name) && name != account.Name)
            {
                account.Name = name;
                _config.Save();
                CurrentName.Text = name;
                _filling = true;
                try
                {
                    AccountBox.Items.Refresh();
                    AccountBox.SelectedItem = account;
                }
                finally { _filling = false; }
                AccountChanged?.Invoke();
            }
        }

        private static List<ProfileOption> ReadProfileOptions(object profile, string key, string fallbackLabel)
        {
            var options = new List<ProfileOption>();
            foreach (var node in Json.GetArr(profile, key) ?? new object[0])
            {
                if (!Guid.TryParse(Json.GetStr(node, "id"), out var id)) continue;
                bool active = string.Equals(Json.GetStr(node, "state"), "ACTIVE", StringComparison.OrdinalIgnoreCase);
                string label = Json.GetStr(node, "alias");
                if (string.IsNullOrWhiteSpace(label)) label = fallbackLabel + " " + (options.Count + 1);
                options.Add(new ProfileOption
                {
                    Id = id,
                    Url = Json.GetStr(node, "url"),
                    Label = active ? label + "（使用中）" : label,
                    Name = label,
                    Active = active,
                    Slim = string.Equals(Json.GetStr(node, "variant"), "SLIM", StringComparison.OrdinalIgnoreCase)
                });
            }
            return options;
        }

        private void ShowOfficialSkins_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu
            {
                PlacementTarget = OfficialSkinListButton,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
            };
            menu.SetResourceReference(BackgroundProperty, "PopupBrush");
            menu.SetResourceReference(ForegroundProperty, "TextBrush");
            menu.SetResourceReference(BorderBrushProperty, "LineBrush");
            var refresh = new MenuItem { Header = "刷新皮肤列表" };
            refresh.Click += RefreshOfficialList_Click;
            menu.Items.Add(refresh);
            if (_officialSkins.Count > 0) menu.Items.Add(new Separator());
            foreach (var skin in _officialSkins)
            {
                var item = new MenuItem { Header = skin.Label, IsEnabled = !skin.Active };
                item.Click += async (s, args) => await ChangeOfficialSkinAsync(null, skin.Slim, skin);
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        private async void ApplyCape_Click(object sender, RoutedEventArgs e)
        {
            if (!(CapeBox.SelectedItem is ProfileOption selected)) return;
            var capes = CapeBox.Items.OfType<ProfileOption>().ToArray();
            if (selected.Active || !selected.Id.HasValue && capes.All(option => !option.Active)) return;
            await RunOfficialAsync("更换披风", async account =>
            {
                await SendOfficialAsync(account, session => MicrosoftAuth.ChangeCapeAsync(session, selected.Id), status => status);
                foreach (var cape in capes)
                {
                    cape.Active = cape == selected && cape.Id.HasValue;
                    cape.Label = cape.Active ? cape.Name + "（使用中）" : cape.Name;
                }
                CapeBox.Items.Refresh();
                CapeBox.SelectedItem = selected;
                OfficialStatus.Text = selected.Id.HasValue ? "已佩戴披风。" : "已取消佩戴披风。";
            });
        }

        private void OfficialLink_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is string url)) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { Report?.Invoke("无法打开浏览器。", true); }
        }

        private void SaveSkin_Click(object sender, RoutedEventArgs e)
        {
            if (_shownSkin == null) return;
            byte[] png = _shownSkin.Png;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存皮肤文件",
                FileName = "minecraft-skin.png",
                Filter = "PNG 皮肤|*.png",
                DefaultExt = ".png"
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                File.WriteAllBytes(dialog.FileName, png);
                Report?.Invoke("已保存皮肤 PNG。", false);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Report?.Invoke("无法保存皮肤文件：" + ex.Message, true);
            }
        }

        private sealed class ProfileOption
        {
            public Guid? Id { get; set; }
            public string Name { get; set; }
            public string Label { get; set; }
            public string Url { get; set; }
            public bool Active { get; set; }
            public bool Slim { get; set; }
        }

        private void RemoveSkin_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is LocalSkinEntry entry)) return;
            if (!ConfirmWindow.Ask(Window.GetWindow(this), "移除皮肤", "从皮肤库移除「" + entry.Name + "」？", "移除", true)) return;
            int index = _config.LocalSkins.IndexOf(entry);
            var accounts = _config.Accounts.Where(a => a.LocalSkinId == entry.Id).ToArray();
            foreach (var account in accounts) account.LocalSkinId = "";
            _config.LocalSkins.RemoveAt(index);
            if (!_config.TrySave())
            {
                foreach (var account in accounts) account.LocalSkinId = entry.Id;
                _config.LocalSkins.Insert(index, entry);
                SkinStatus.Text = "无法保存皮肤库。";
                return;
            }
            DeleteSkinFile(entry);
            FillSkinLibrary();
            _ = RefreshAvatarAsync();
        }

        private void DeleteSkinFile(LocalSkinEntry entry)
        {
            string path = AccountAvatarLoader.LocalPath(entry.Id);
            if (path == null) return;
            try { File.Delete(path); }
            catch (IOException) { Report?.Invoke("启动器无法移除保存的皮肤文件。", true); }
            catch (UnauthorizedAccessException) { Report?.Invoke("启动器没有权限移除保存的皮肤文件。", true); }
        }

        private void FillSkinLibrary()
        {
            var account = _config.SelectedAccount;
            var items = new List<SkinTile>();
            foreach (var entry in _config.LocalSkins)
            {
                try
                {
                    var preview = AccountAvatarLoader.Local(entry.Id, account?.SlimSkin == true);
                    if (preview != null)
                        items.Add(new SkinTile(entry, preview.Head, account?.Type != AccountType.Microsoft && account?.LocalSkinId == entry.Id, account?.Type == AccountType.Microsoft));
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is FormatException)
                {
                    items.Add(new SkinTile(entry, null, false, false));
                }
            }
            SkinLibrary.ItemsSource = items;
            LibraryEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        public sealed class SkinTile
        {
            public LocalSkinEntry Entry { get; }
            public BitmapSource Preview { get; }
            public string Action { get; }
            public bool CanApply { get; }

            public SkinTile(LocalSkinEntry entry, BitmapSource preview, bool active, bool microsoft)
            {
                Entry = entry;
                Preview = preview;
                Action = active ? "使用中" : preview == null ? "文件缺失" : microsoft ? "上传到正版" : "使用皮肤";
                CanApply = !active && preview != null;
            }
        }
    }
}
