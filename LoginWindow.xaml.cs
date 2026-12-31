using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using XCraft.Core;
using XCraft.Themes;

namespace XCraft
{
    public partial class LoginWindow : Window
    {
        private readonly string _clientId;
        private CancellationTokenSource _cts;
        private bool _working;
        private string _userCode;
        private string _verifyUrl;

        public Account Result { get; private set; }

        public LoginWindow(Account current, string clientId)
        {
            InitializeComponent();
            _clientId = string.IsNullOrWhiteSpace(clientId) ? MicrosoftAuth.DefaultClientId : clientId;

            if (current != null)
            {
                NameBox.Text = string.IsNullOrEmpty(current.Name) ? "Steve" : current.Name;
                if (current.Type == AccountType.Authlib && !string.IsNullOrEmpty(current.SkinApiRoot))
                    SkinApiBox.Text = current.SkinApiRoot;
            }
            TypeOffline.IsChecked = true;
            Loaded += (s, e) =>
            {
                NameBox.Focus();
                NameBox.SelectAll();
                Motion.Enter(LoginSurface, x: 0, y: 0, duration: 170);
            };
            Closed += (s, e) => CancelWork();
        }

        private void Header_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try
                {
                    DragMove();
                }
                catch
                {
                }
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            CancelWork();
            DialogResult = false;
        }

        private void Type_Checked(object sender, RoutedEventArgs e)
        {
            if (OfflinePanel == null) return;
            OfflinePanel.Visibility = TypeOffline.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            MicrosoftPanel.Visibility = TypeMicrosoft.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SkinPanel.Visibility = TypeSkin.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            OkButton.Visibility = TypeMicrosoft.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
            OkButton.Content = TypeSkin.IsChecked == true ? "登录" : "添加账户";
            Motion.Enter(TypeOffline.IsChecked == true ? OfflinePanel : TypeSkin.IsChecked == true ? SkinPanel : MicrosoftPanel);
            StatusText.Text = "";
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (_working) return;

            if (TypeOffline.IsChecked == true)
            {
                string name = (NameBox.Text ?? "").Trim();
                if (name.Length < 1 || name.Length > 16)
                {
                    StatusText.Text = "玩家名需要 1-16 个字符。";
                    return;
                }
                Result = new Account { Type = AccountType.Offline, Name = name, AccessToken = "0" };
                DialogResult = true;
                return;
            }

            if (TypeSkin.IsChecked == true)
            {
                _ = LoginSkinAsync();
            }
        }

        private void MsLogin_Click(object sender, RoutedEventArgs e)
        {
            if (_working) return;
            _ = LoginMicrosoftAsync();
        }

        private void CopyCode_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_userCode)) return;
            try
            {
                Clipboard.SetText(_userCode);
                StatusText.Text = "设备码已复制到剪切板：" + _userCode;
            }
            catch (Exception ex)
            {
                StatusText.Text = "复制失败：" + ex.Message;
            }
        }

        private void OpenVerify_Click(object sender, RoutedEventArgs e) => OpenVerificationPage();

        private bool OpenVerificationPage()
        {
            if (string.IsNullOrEmpty(_verifyUrl)) return false;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_verifyUrl)
                {
                    UseShellExecute = true
                })?.Dispose();
                return true;
            }
            catch (Exception ex)
            {
                StatusText.Text = "打不开浏览器：" + ex.Message;
                return false;
            }
        }

        private async Task LoginMicrosoftAsync()
        {
            SetWorking(true, "正在申请设备码…");
            CodePanel.Visibility = Visibility.Collapsed;
            OpenVerifyButton.IsEnabled = false;
            MsStatus.Text = "";
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            try
            {
                var info = await MicrosoftAuth.StartAsync(_clientId, token);
                token.ThrowIfCancellationRequested();
                _userCode = info.UserCode;
                _verifyUrl = string.IsNullOrEmpty(info.VerificationUriComplete)
                    ? info.VerificationUri
                    : info.VerificationUriComplete;

                MsCodeText.Text = info.UserCode;
                CodePanel.Visibility = Visibility.Visible;
                try
                {
                    Clipboard.SetText(info.UserCode);
                    StatusText.Text = "设备码已复制到剪切板。";
                }
                catch
                {
                    StatusText.Text = "请在浏览器里输入上方的设备码。";
                }

                MsStatus.Text = "设备码已就绪，1 秒后打开微软验证网页…";
                await Task.Delay(TimeSpan.FromSeconds(1), token);
                token.ThrowIfCancellationRequested();
                bool opened = OpenVerificationPage();
                OpenVerifyButton.IsEnabled = true;
                MsStatus.Text = opened ? "等待你在网页上完成授权…" : "请点击「打开验证网页」后完成授权。";
                var account = await MicrosoftAuth.WaitForLoginAsync(info, _clientId,
                    m => Dispatcher.Invoke(() => MsStatus.Text = m), token);
                if (token.IsCancellationRequested) return;
                Result = account;
                StatusText.Text = "登录成功：" + account.Name;
                DialogResult = true;
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "已取消";
            }
            catch (Exception ex)
            {
                StatusText.Text = ex.Message;
                MsStatus.Text = "";
            }
            finally
            {
                SetWorking(false, null);
            }
        }

        private async Task LoginSkinAsync()
        {
            string api = (SkinApiBox.Text ?? "").Trim();
            string user = (SkinUserBox.Text ?? "").Trim();
            string pass = SkinPassBox.Password ?? "";
            if (user.Length == 0 || pass.Length == 0)
            {
                StatusText.Text = "账号和密码都要填。";
                return;
            }

            SetWorking(true, "正在登录皮肤站…");
            _cts = new CancellationTokenSource();
            try
            {
                var account = await SkinSiteAuth.LoginAsync(api, user, pass, _cts.Token);
                StatusText.Text = "正在缓存账户皮肤…";
                await AccountAvatarLoader.LoadProfileAsync(account, _cts.Token);
                if (_cts.IsCancellationRequested) return;
                Result = account;
                StatusText.Text = "登录成功：" + account.Name;
                DialogResult = true;
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "已取消";
            }
            catch (Exception ex)
            {
                StatusText.Text = ex.Message;
            }
            finally
            {
                SetWorking(false, null);
            }
        }

        private void SetWorking(bool working, string status)
        {
            _working = working;
            LoginModes.IsEnabled = !working;
            OkButton.IsEnabled = !working;
            MsLoginButton.IsEnabled = !working;
            if (!working)
            {
                _cts?.Dispose();
                _cts = null;
            }
            if (status != null) StatusText.Text = status;
        }

        private void CancelWork()
        {
            try
            {
                _cts?.Cancel();
            }
            catch
            {
            }
        }
    }
}
