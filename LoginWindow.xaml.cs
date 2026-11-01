using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using XCraft.Core;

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

        private void OpenVerify_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_verifyUrl)) return;
            try
            {
                System.Diagnostics.Process.Start(_verifyUrl);
            }
            catch (Exception ex)
            {
                StatusText.Text = "打不开浏览器：" + ex.Message;
            }
        }

        private async Task LoginMicrosoftAsync()
        {
            SetWorking(true, "正在申请设备码…");
            _cts = new CancellationTokenSource();
            try
            {
                var info = await MicrosoftAuth.StartAsync(_clientId, _cts.Token);
                _userCode = info.UserCode;
                _verifyUrl = string.IsNullOrEmpty(info.VerificationUriComplete)
                    ? info.VerificationUri
                    : info.VerificationUriComplete;

                MsCodeText.Text = info.UserCode;
                StatusText.Text = "设备码 " + info.UserCode + " 已自动复制，在浏览器里输入即可";

                try
                {
                    Clipboard.SetText(info.UserCode);
                }
                catch
                {
                }

                try
                {
                    System.Diagnostics.Process.Start(_verifyUrl);
                }
                catch
                {
                }

                MsStatus.Text = "等待你在网页上完成授权…";
                var account = await MicrosoftAuth.WaitForLoginAsync(info, _clientId,
                    m => Dispatcher.Invoke(() => MsStatus.Text = m), _cts.Token);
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
            OkButton.IsEnabled = !working;
            MsLoginButton.IsEnabled = !working;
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
