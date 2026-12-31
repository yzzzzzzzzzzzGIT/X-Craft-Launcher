using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace XCraft.Themes
{
    /// <summary>所有过渡尊重系统动画设置。只在交互时创建短动画，空闲时没有逐帧回调。</summary>
    public static class Motion
    {
        public static bool ReduceMotion { get; set; }
        public static bool AnimatePageTransitions { get; set; } = true;
        public static double DurationScale { get; set; } = 1;
        internal static bool Enabled => !ReduceMotion && SystemParameters.ClientAreaAnimation;

        private static DoubleAnimation Ease(double from, double to, int milliseconds)
        {
            return new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds * DurationScale))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
        }

        // 位移只发生在渲染阶段，切页时不会反复测量布局。
        public static void Enter(FrameworkElement page, double x = 0, double y = 8, int duration = 200, bool pageTransition = true)
        {
            StopEnter(page);
            if (!Enabled || !page.IsVisible || (pageTransition && !AnimatePageTransitions)) return;

            var offset = (TranslateTransform)page.GetValue(EntranceOffsetProperty);
            if (offset == null)
            {
                offset = new TranslateTransform();
                page.SetValue(EntranceOffsetProperty, offset);
                page.SetCurrentValue(UIElement.RenderTransformProperty, offset);
            }
            if (x != 0) offset.BeginAnimation(TranslateTransform.XProperty, Ease(x, 0, duration));
            if (y != 0) offset.BeginAnimation(TranslateTransform.YProperty, Ease(y, 0, duration));
            page.BeginAnimation(UIElement.OpacityProperty, Ease(0.35, page.Opacity, duration));
        }

        private static readonly DependencyProperty EntranceOffsetProperty = DependencyProperty.RegisterAttached(
            "EntranceOffset", typeof(TranslateTransform), typeof(Motion));

        public static void StopEnter(FrameworkElement page)
        {
            var offset = (TranslateTransform)page.GetValue(EntranceOffsetProperty);
            if (offset == null) return;
            offset.BeginAnimation(TranslateTransform.XProperty, null);
            offset.BeginAnimation(TranslateTransform.YProperty, null);
            page.BeginAnimation(UIElement.OpacityProperty, null);
        }

        public static void MoveVertical(TranslateTransform offset, double y, bool animate, int duration = 235)
        {
            double from = offset.Y;
            offset.Y = y;
            offset.BeginAnimation(TranslateTransform.YProperty,
                Enabled && animate && Math.Abs(from - y) > 0.01 ? Ease(from, y, duration) : null);
        }

        public static readonly DependencyProperty PressedProperty = DependencyProperty.RegisterAttached(
            "Pressed", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnPressedChanged));

        public static void SetPressed(UIElement element, bool value) => element.SetValue(PressedProperty, value);
        public static bool GetPressed(UIElement element) => (bool)element.GetValue(PressedProperty);

        private static void OnPressedChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var element = (UIElement)sender;
            if (!(element.RenderTransform is TranslateTransform offset))
            {
                offset = new TranslateTransform();
                element.RenderTransform = offset;
            }
            bool pressed = (bool)e.NewValue;
            MoveVertical(offset, pressed ? 1.5 : 0, element.IsVisible, pressed ? 80 : 145);
        }

        public static readonly DependencyProperty AnimatePopupProperty = DependencyProperty.RegisterAttached(
            "AnimatePopup", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnAnimatePopupChanged));

        public static void SetAnimatePopup(Popup popup, bool value) => popup.SetValue(AnimatePopupProperty, value);
        public static bool GetAnimatePopup(Popup popup) => (bool)popup.GetValue(AnimatePopupProperty);

        private static void OnAnimatePopupChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var popup = (Popup)sender;
            if ((bool)e.NewValue) popup.Opened += OnPopupOpened;
            else popup.Opened -= OnPopupOpened;
        }

        private static void OnPopupOpened(object sender, EventArgs e)
        {
            var popup = (Popup)sender;
            if (popup.Child is FrameworkElement surface) Enter(surface, y: 3, duration: 145, pageTransition: false);
        }

        public static void FadeBackdrop(Border overlay, Brush previous)
        {
            if (!Enabled || !overlay.IsVisible) return;
            overlay.Background = previous;
            overlay.BeginAnimation(UIElement.OpacityProperty, Ease(1, 0, 260));
        }

        // 模板触发器只指定透明度的目标值，快速移入移出就从当前值继续。
        public static readonly DependencyProperty FadeProperty = DependencyProperty.RegisterAttached(
            "Fade", typeof(double), typeof(Motion), new PropertyMetadata(0.0, OnFadeChanged));

        public static void SetFade(UIElement element, double value) => element.SetValue(FadeProperty, value);
        public static double GetFade(UIElement element) => (double)element.GetValue(FadeProperty);

        private static void OnFadeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var layer = (UIElement)sender;
            double from = layer.Opacity;
            double to = (double)e.NewValue;
            layer.Opacity = to;
            layer.BeginAnimation(UIElement.OpacityProperty,
                Enabled && layer.IsVisible ? Ease(from, to, 125) : null);
        }

        // 仅对显式启用的滚动区接管滚轮，键盘、触摸和滚动条仍走 WPF 的默认行为。
        public static readonly DependencyProperty SmoothScrollProperty = DependencyProperty.RegisterAttached(
            "SmoothScroll", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnSmoothScrollChanged));

        public static void SetSmoothScroll(UIElement element, bool value) => element.SetValue(SmoothScrollProperty, value);
        public static bool GetSmoothScroll(UIElement element) => (bool)element.GetValue(SmoothScrollProperty);

        private static void OnSmoothScrollChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var root = (UIElement)sender;
            if ((bool)e.NewValue) root.PreviewMouseWheel += OnWheel;
            else root.PreviewMouseWheel -= OnWheel;
        }

        private static readonly DependencyProperty OffsetProperty = DependencyProperty.RegisterAttached(
            "Offset", typeof(double), typeof(Motion), new PropertyMetadata(double.NaN, (sender, e) =>
            {
                double offset = (double)e.NewValue;
                if (!double.IsNaN(offset)) ((ScrollViewer)sender).ScrollToVerticalOffset(offset);
            }));

        private static readonly DependencyProperty TargetProperty = DependencyProperty.RegisterAttached(
            "Target", typeof(double), typeof(Motion), new PropertyMetadata(0.0));

        private static void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (!Enabled || e.Delta == 0 || Keyboard.Modifiers != ModifierKeys.None) return;
            int lines = SystemParameters.WheelScrollLines;
            if (lines == 0) return;
            // 内层列表到达边缘时继续滚外层；列表必须保持按像素虚拟化。
            for (var node = e.OriginalSource as Visual; node != null && node != sender;
                 node = VisualTreeHelper.GetParent(node) as Visual)
            {
                if (!(node is ScrollViewer viewer) || viewer.ScrollableHeight <= 0) continue;
                if (viewer.CanContentScroll && !(viewer.TemplatedParent is ListBox)) return;
                double current = viewer.VerticalOffset;
                double step = (lines < 0 ? viewer.ViewportHeight : lines * 24.0) * -e.Delta / 120.0;
                double previous = (double)viewer.GetValue(TargetProperty);
                bool continuing = !double.IsNaN((double)viewer.GetValue(OffsetProperty))
                    && Math.Sign(previous - current) == Math.Sign(step);
                double target = Math.Max(0, Math.Min(viewer.ScrollableHeight, (continuing ? previous : current) + step));
                if (Math.Abs(target - current) < 0.01) continue;

                viewer.SetValue(TargetProperty, target);
                var animation = Ease(current, target, 155);
                animation.Completed += (s, args) => viewer.ScrollToVerticalOffset(target);
                viewer.BeginAnimation(OffsetProperty, animation);
                e.Handled = true;
                break;
            }
        }
    }

    // 方块配色仅用于展示，不参与加载器识别或启动逻辑。
    public sealed class VersionArtConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (parameter as string == "Recommended")
                return (value as Core.RemoteVersion)?.IsRecommended == true ? Visibility.Visible : Visibility.Collapsed;

            string id = (value as string ?? "").ToLowerInvariant();
            if (id.Contains("neoforge")) return "neoforge";
            if (id.Contains("forge")) return "forge";
            if (id.Contains("fabric")) return "fabric";
            return "";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
