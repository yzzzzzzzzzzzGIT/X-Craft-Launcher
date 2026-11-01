using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using XCraft.Core;

namespace XCraft.Views
{
    /// <summary>
    /// 多开提醒对话框：列出正在跑的实例、说明内存分摊，按钮「继续多开 / 取消」（默认焦点在取消）。
    /// 只做展示与收集选择，不改配置。
    /// </summary>
    public partial class MultiWarnWindow : Window
    {
        /// <summary>勾了「本次启动不再提醒」。</summary>
        public bool DontRemindThisSession { get; private set; }

        public MultiWarnWindow(bool listRunning, IList<RunningInstance> running, bool capacityWarn,
            SharePlan share, string tierName)
        {
            InitializeComponent();

            var items = running ?? new List<RunningInstance>();

            if (listRunning && items.Count > 0)
            {
                HeadText.Text = "已有 " + items.Count + " 个实例正在运行，再启动一个就是多开：";
            }
            else if (listRunning)
            {
                HeadText.Text = "本次会话已经启动过实例，再启动一个就是多开：";
            }
            else
            {
                HeadText.Text = "这次要同时跑 " + (share == null ? 2 : share.Slots) + " 个实例，内存会紧张：";
            }

            foreach (var item in items)
            {
                var line = new TextBlock
                {
                    Text = "· " + item.Describe(),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)FindResource("TextBrush"),
                    Margin = new Thickness(0, items.IndexOf(item) == 0 ? 0 : 4, 0, 0)
                };
                InstanceList.Children.Add(line);
            }
            if (items.Count == 0) InstanceCard.Visibility = Visibility.Collapsed;

            if (capacityWarn && share != null)
            {
                MemoryText.Text = "多开后每个实例只能分到 " + share.XmxMb + " MB，可能不够。"
                    + Environment.NewLine
                    + "（单实例推荐 " + share.SingleMb + " MB ÷ " + share.Slots
                    + " 份 = " + share.RawMb + " MB，已按 " + MultiInstance.MinXmxMb + " MB 下限兜底"
                    + (string.IsNullOrEmpty(tierName) ? "" : "，档位 " + tierName) + "）";
                MemoryCard.Visibility = Visibility.Visible;
            }
            else if (share != null && share.Slots > 1)
            {
                MemoryText.Text = "内存按 " + share.Slots + " 份分摊：本次实例 -Xmx" + share.XmxMb + " MB"
                    + (string.IsNullOrEmpty(tierName) ? "" : "（" + tierName + "）");
                MemoryCard.Visibility = Visibility.Visible;
            }

            DontRemindBox.Visibility = listRunning ? Visibility.Visible : Visibility.Collapsed;

            Loaded += (s, e) =>
            {
                if (listRunning) CancelButton.Focus();
                else ContinueButton.Focus();
            };
        }

        private void Root_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            try
            {
                DragMove();
            }
            catch
            {
            }
        }

        private void Continue_Click(object sender, RoutedEventArgs e)
        {
            DontRemindThisSession = DontRemindBox.IsChecked == true;
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DontRemindThisSession = false;
            DialogResult = false;
        }

        /// <summary>调试：把对话框渲染成 PNG（--shot-multi），不依赖屏幕抓取。</summary>
        public void RenderTo(string path)
        {
            try
            {
                UpdateLayout();
                var content = Content as FrameworkElement;
                if (content == null) return;
                int width = (int)Math.Ceiling(Math.Max(1, content.ActualWidth));
                int height = (int)Math.Ceiling(Math.Max(1, content.ActualHeight));
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using (var stream = File.Create(path))
                    encoder.Save(stream);
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
            }
        }
    }
}
