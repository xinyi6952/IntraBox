using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using IntraBox.Core;

namespace IntraBox.Controls
{
    /// <summary>
    /// iOS 风格确认框：居中圆角卡片、半透明遮罩、弹出缩放。
    /// 替代系统 MessageBox，供 ConfirmHelper 与提示共用。
    /// </summary>
    public partial class AppDialog : Window
    {
        private MessageBoxResult _result = MessageBoxResult.Cancel;
        private MessageBoxResult _escapeResult = MessageBoxResult.Cancel;
        private bool _closing;

        public AppDialog()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            KeyDown += OnKeyDown;
        }

        public static MessageBoxResult Show(
            string message,
            string title,
            MessageBoxButton buttons,
            bool destructive = false,
            Window owner = null)
        {
            return Show(message, title, buttons, destructive, owner, null, null, null);
        }

        public static MessageBoxResult Show(
            string message,
            string title,
            MessageBoxButton buttons,
            bool destructive,
            Window owner,
            string yesText,
            string noText,
            string cancelText)
        {
            var dlg = new AppDialog();
            Window own = owner ?? (Application.Current != null ? Application.Current.MainWindow : null);
            if (own != null && own.IsVisible)
            {
                dlg.Owner = own;
                dlg.Width = Math.Max(own.ActualWidth, 1);
                dlg.Height = Math.Max(own.ActualHeight, 1);
                dlg.Left = own.Left;
                dlg.Top = own.Top;
            }
            else
            {
                dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                dlg.Width = SystemParameters.WorkArea.Width;
                dlg.Height = SystemParameters.WorkArea.Height;
                dlg.Left = SystemParameters.WorkArea.Left;
                dlg.Top = SystemParameters.WorkArea.Top;
            }

            dlg.TitleText.Text = string.IsNullOrEmpty(title) ? "IntraBox" : title;
            dlg.MessageText.Text = message ?? "";
            dlg.MessageText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            dlg.BuildButtons(buttons, destructive, yesText, noText, cancelText);
            dlg.ShowDialog();
            return dlg._result;
        }

        public static void Info(string message, string title)
        {
            Show(message, title, MessageBoxButton.OK, false, null);
        }

        public static void Warn(string message, string title)
        {
            Show(message, title, MessageBoxButton.OK, true, null);
        }

        private void BuildButtons(MessageBoxButton buttons, bool destructive, string yesText, string noText, string cancelText)
        {
            ButtonRow.Children.Clear();
            if (buttons == MessageBoxButton.OK)
            {
                _escapeResult = MessageBoxResult.OK;
                ButtonRow.Columns = 1;
                AddBtn(string.IsNullOrEmpty(yesText) ? "好" : yesText, MessageBoxResult.OK, true, false);
                return;
            }
            if (buttons == MessageBoxButton.OKCancel)
            {
                _escapeResult = MessageBoxResult.Cancel;
                ButtonRow.Columns = 2;
                AddBtn(string.IsNullOrEmpty(cancelText) ? "取消" : cancelText, MessageBoxResult.Cancel, false, false);
                AddBtn(string.IsNullOrEmpty(yesText) ? "好" : yesText, MessageBoxResult.OK, true, destructive);
                return;
            }
            if (buttons == MessageBoxButton.YesNoCancel)
            {
                _escapeResult = MessageBoxResult.Cancel;
                ButtonRow.Columns = 3;
                AddBtn(string.IsNullOrEmpty(cancelText) ? "取消" : cancelText, MessageBoxResult.Cancel, false, false);
                AddBtn(string.IsNullOrEmpty(noText) ? "不保存" : noText, MessageBoxResult.No, false, false);
                AddBtn(string.IsNullOrEmpty(yesText) ? "保存" : yesText, MessageBoxResult.Yes, true, false);
                return;
            }
            _escapeResult = MessageBoxResult.No;
            ButtonRow.Columns = 2;
            AddBtn(string.IsNullOrEmpty(noText) ? "取消" : noText, MessageBoxResult.No, false, false);
            AddBtn(string.IsNullOrEmpty(yesText) ? "确定" : yesText, MessageBoxResult.Yes, true, destructive);
        }

        private void AddBtn(string text, MessageBoxResult result, bool primary, bool destructive)
        {
            // 脱离全局 Button 固定 Height=32，避免底栏文字被裁成空白块。
            // 「确定/保存」等主操作做成实心蓝底白字，保证深浅色下都清晰醒目。
            bool solid = primary && !destructive;
            var btn = new Button
            {
                Content = text,
                Tag = result,
                Style = null,
                Cursor = Cursors.Hand,
                BorderThickness = new Thickness(0),
                Background = solid
                    ? (TryBrush("AccentBrush") ?? Brushes.DodgerBlue)
                    : Brushes.Transparent,
                Padding = new Thickness(8, 14, 8, 14),
                MinHeight = 48,
                FontSize = 17,
                FontWeight = primary || destructive ? FontWeights.SemiBold : FontWeights.Normal,
                FocusVisualStyle = null
            };
            btn.ClearValue(FrameworkElement.HeightProperty);
            if (destructive)
                btn.Foreground = TryBrush("DangerBrush") ?? Brushes.IndianRed;
            else if (solid)
                btn.Foreground = TryBrush("PrimaryButtonFgBrush") ?? Brushes.White;
            else
                btn.Foreground = TryBrush("TextPrimaryBrush") ?? Brushes.Black;

            btn.Template = BuildActionTemplate(ButtonRow.Children.Count > 0 && !solid, solid);
            btn.Click += (s, e) => CloseWith(result);
            ButtonRow.Children.Add(btn);
        }

        private ControlTemplate BuildActionTemplate(bool withLeftBorder, bool solid)
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "bd";
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            if (withLeftBorder)
            {
                border.SetValue(Border.BorderThicknessProperty, new Thickness(1, 0, 0, 0));
                border.SetValue(Border.BorderBrushProperty,
                    TryBrush("SeparatorBrush") ?? new SolidColorBrush(Color.FromRgb(0xC6, 0xC6, 0xC8)));
            }
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            presenter.SetValue(TextElement.ForegroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
            border.AppendChild(presenter);
            template.VisualTree = border;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(
                Border.BackgroundProperty,
                solid
                    ? (TryBrush("AccentHoverBrush") ?? Brushes.DodgerBlue)
                    : (TryBrush("FillTertiaryBrush") ?? new SolidColorBrush(Color.FromRgb(0xE5, 0xE5, 0xEA))),
                "bd"));
            template.Triggers.Add(hover);
            return template;
        }

        private void CloseWith(MessageBoxResult result)
        {
            if (_closing) return;
            _closing = true;
            _result = result;
            AnimateOut(() =>
            {
                try { DialogResult = true; }
                catch { Close(); }
            });
        }

        private void Dim_Click(object sender, MouseButtonEventArgs e)
        {
            // 点遮罩不关，和 iOS Alert 一致，避免误触
            e.Handled = true;
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CloseWith(_escapeResult);
                e.Handled = true;
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            UpdateCardClip();
            AnimateIn();
        }

        private void Card_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateCardClip();
        }

        private void UpdateCardClip()
        {
            if (CardClip == null || CardBody == null) return;
            CardClip.Rect = new Rect(0, 0, CardBody.ActualWidth, CardBody.ActualHeight);
        }

        private void AnimateIn()
        {
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            var sx = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
            var sy = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
            var op = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease };
            CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
            BeginAnimation(OpacityProperty, op);
        }

        private void AnimateOut(Action done)
        {
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
            var sx = new DoubleAnimation(1.0, 0.96, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease };
            var op = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease };
            op.Completed += (s, e) =>
            {
                if (done != null) done();
            };
            CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, sx);
            BeginAnimation(OpacityProperty, op);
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