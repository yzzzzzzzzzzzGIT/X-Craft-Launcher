using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using XCraft.Core;

namespace XCraft.Views
{
    public partial class ConfirmWindow : Window
    {
        private ConfirmWindow(string title, string message, string action, bool destructive)
        {
            InitializeComponent();
            Title = title;
            Message.Text = message;
            AcceptButton.Content = action;
            if (destructive)
            {
                Symbol.SetResourceReference(Path.DataProperty, "TrashIcon");
                Symbol.SetResourceReference(Shape.StrokeProperty, "DangerBrush");
                AcceptButton.SetResourceReference(BackgroundProperty, "DangerTintBrush");
                AcceptButton.SetResourceReference(ForegroundProperty, "DangerBrush");
            }
            Loaded += (s, e) =>
            {
                if (InputBox.Visibility == Visibility.Visible)
                {
                    InputBox.Focus();
                    InputBox.SelectAll();
                }
                else CancelButton.Focus();
            };
        }

        public static bool Ask(Window owner, string title, string message, string action, bool destructive = false)
        {
            var dialog = new ConfirmWindow(title, message, action, destructive) { Owner = owner };
            return dialog.ShowDialog() == true;
        }

        public static string AskName(Window owner, string title, string message, string current)
        {
            var dialog = new ConfirmWindow(title, message, "保存", false) { Owner = owner };
            dialog.InputBox.Text = current;
            dialog.InputBox.Visibility = Visibility.Visible;
            dialog.CancelButton.IsDefault = false;
            dialog.AcceptButton.IsDefault = true;
            return dialog.ShowDialog() == true ? dialog.InputBox.Text.Trim() : null;
        }

        internal static string AskArchiveType(Window owner, string fileName, string instanceName,
            string gameDirectory, IList<InstanceResources.Entry> worlds, out InstanceResources.Entry world)
        {
            var dialog = new ConfirmWindow("安装 ZIP 文件", fileName, "安装", false) { Owner = owner };
            dialog.Symbol.SetResourceReference(Path.DataProperty, "FolderIcon");
            dialog._archiveInstance = instanceName;
            dialog._archiveGameDirectory = gameDirectory;
            dialog.ArchiveWorldBox.ItemsSource = worlds;
            dialog.ArchiveOptions.Visibility = Visibility.Visible;
            dialog.ArchiveTypeBox.SelectedIndex = 0;
            dialog.ArchiveWorldBox.SelectedIndex = worlds.Count == 1 ? 0 : -1;
            world = null;
            if (dialog.ShowDialog() != true) return null;
            world = dialog.ArchiveWorldBox.SelectedItem as InstanceResources.Entry;
            return (dialog.ArchiveTypeBox.SelectedItem as ComboBoxItem)?.Tag as string;
        }

        private string _archiveInstance;
        private string _archiveGameDirectory;

        private void ArchiveType_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (ArchiveOptions?.Visibility != Visibility.Visible || ArchiveHint == null || ArchiveWorldBox == null) return;
            string category = (ArchiveTypeBox.SelectedItem as ComboBoxItem)?.Tag as string;
            bool worldRequired = category == "datapack";
            bool hasInstance = !string.IsNullOrEmpty(_archiveInstance);
            ArchiveWorldBox.Visibility = worldRequired && ArchiveWorldBox.HasItems ? Visibility.Visible : Visibility.Collapsed;
            AcceptButton.IsEnabled = category == "modpack" ? !string.IsNullOrWhiteSpace(_archiveGameDirectory)
                : hasInstance && (!worldRequired || ArchiveWorldBox.SelectedItem != null);
            if (category == "modpack")
                ArchiveHint.Text = AcceptButton.IsEnabled ? "游戏目录  " + _archiveGameDirectory : "请先添加游戏目录。";
            else if (!hasInstance) ArchiveHint.Text = "请先在主页选择目标实例。";
            else if (worldRequired && !ArchiveWorldBox.HasItems) ArchiveHint.Text = "此实例没有可安装数据包的存档。";
            else if (worldRequired && ArchiveWorldBox.SelectedItem == null) ArchiveHint.Text = "请选择目标存档。";
            else ArchiveHint.Text = "目标实例  " + _archiveInstance;
        }

        private void Header_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        }

        private void Accept_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    }
}
