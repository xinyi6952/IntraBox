using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using IntraBox.Core;

namespace IntraBox.Core
{
    public partial class WindowsAuthWindow : Window
    {
        private bool _showPwd;
        private bool _busy;

        public WindowsAuthWindow()
        {
            InitializeComponent();
            AccountText.Text = WindowsAuthHelper.CurrentAccountDisplay();
        }

        public static bool TryAsk(Window owner, string message, out string password)
        {
            password = null;
            var w = new WindowsAuthWindow();
            if (owner != null) w.Owner = owner;
            if (!string.IsNullOrWhiteSpace(message))
                w.HintText.Text = message.Trim();
            bool? ok = w.ShowDialog();
            if (ok != true) return false;
            password = w.CurrentPassword();
            return true;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            PwdBox.Focus();
        }

        private string CurrentPassword()
        {
            if (_showPwd)
                PwdBox.Password = PwdTextBox.Text ?? "";
            return PwdBox.Password ?? "";
        }

        private async void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            string pwd = CurrentPassword();
            AppLog.Info("WindowsAuth: 验证窗点确认 pwdLen=" + (pwd != null ? pwd.Length : 0));

            SetBusy(true);
            FormHint.Apply(ErrorText, "正在验证…");
            bool ok = false;
            try
            {
                ok = await Task.Run(() => WindowsAuthHelper.VerifyPassword(pwd));
            }
            catch (Exception ex)
            {
                AppLog.Error("WindowsAuth: 验证窗后台校验异常", ex);
                ok = false;
            }

            if (!IsLoaded)
                return;

            SetBusy(false);
            if (!ok)
            {
                FormHint.Apply(ErrorText,
                    "密码不正确。请输入本机 Windows 账户密码（不是 PIN）。详情见 %LOCALAPPDATA%\\IntraBox\\logs\\");
                ShowSecret(false);
                PwdBox.Focus();
                return;
            }

            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            DialogResult = false;
            Close();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            OkBtn.IsEnabled = !busy;
            CancelBtn.IsEnabled = !busy;
            PwdBox.IsEnabled = !busy;
            PwdTextBox.IsEnabled = !busy;
            EyeBtn.IsEnabled = !busy;
            OkBtn.Content = busy ? "验证中…" : "验证";
            Cursor = busy ? Cursors.Wait : null;
        }

        private void Eye_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            ShowSecret(!_showPwd);
        }

        private void Pwd_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (PwdChrome != null)
                PwdChrome.BorderBrush = TryBrush("AccentBrush") ?? PwdChrome.BorderBrush;
        }

        private void Pwd_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (PwdChrome != null)
                PwdChrome.BorderBrush = TryBrush("BorderBrush") ?? PwdChrome.BorderBrush;
        }

        private void ShowSecret(bool show)
        {
            _showPwd = show;
            if (show)
            {
                PwdTextBox.Text = PwdBox.Password ?? "";
                PwdTextBox.Visibility = Visibility.Visible;
                PwdBox.Visibility = Visibility.Collapsed;
                EyeOpen.Visibility = Visibility.Collapsed;
                EyeClosed.Visibility = Visibility.Visible;
                PwdTextBox.Focus();
                PwdTextBox.CaretIndex = PwdTextBox.Text != null ? PwdTextBox.Text.Length : 0;
            }
            else
            {
                PwdBox.Password = PwdTextBox.Text ?? "";
                PwdBox.Visibility = Visibility.Visible;
                PwdTextBox.Visibility = Visibility.Collapsed;
                EyeOpen.Visibility = Visibility.Visible;
                EyeClosed.Visibility = Visibility.Collapsed;
                PwdBox.Focus();
            }
        }

        private static Brush TryBrush(string key)
        {
            try
            {
                return Application.Current != null
                    ? Application.Current.TryFindResource(key) as Brush
                    : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
