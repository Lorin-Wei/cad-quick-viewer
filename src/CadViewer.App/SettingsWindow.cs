using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CadViewer.Core.Scene;

namespace CadViewer.App
{
    /// <summary>设置窗口：打开加速缓存的开关、位置、大小上限、清空</summary>
    public sealed class SettingsWindow : Window
    {
        private readonly AppSettings _settings;
        private readonly CheckBox _enabled = new CheckBox { Content = "启用打开加速缓存（打开过的图纸第二次打开更快）" };
        private readonly TextBox _folder = new TextBox();
        private readonly ComboBox _max = new ComboBox { Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBlock _usage = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private static readonly int[] Sizes = { 300, 500, 1024, 2048, 4096 };

        public SettingsWindow(AppSettings settings)
        {
            _settings = settings;
            Title = "设置";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = (Brush)FindResource("PanelBg");
            Foreground = (Brush)FindResource("Fore");
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 13;

            var sp = new StackPanel { Margin = new Thickness(18) };
            sp.Children.Add(new TextBlock { Text = "打开加速缓存", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
            _enabled.IsChecked = settings.CacheEnabled;
            sp.Children.Add(_enabled);

            sp.Children.Add(Label("缓存位置（留空 = 软件目录下的 Cache 文件夹）"));
            var row = new DockPanel();
            var browse = new Button { Content = "浏览…", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(6, 0, 0, 0) };
            var reset = new Button { Content = "默认", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(4, 0, 0, 0) };
            DockPanel.SetDock(reset, Dock.Right);
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(reset);
            row.Children.Add(browse);
            _folder.Text = settings.CacheFolder ?? string.Empty;
            row.Children.Add(_folder);
            sp.Children.Add(row);
            browse.Click += (s, e) =>
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择缓存文件夹" };
                if (dlg.ShowDialog(this) == true) _folder.Text = dlg.FolderName;
            };
            reset.Click += (s, e) => _folder.Text = string.Empty;

            sp.Children.Add(Label("大小上限（超出时自动删除最久没打开的图纸缓存）"));
            foreach (int mb in Sizes) _max.Items.Add(mb >= 1024 ? $"{mb / 1024} GB" : $"{mb} MB");
            int idx = Array.IndexOf(Sizes, settings.CacheMaxMB);
            _max.SelectedIndex = idx >= 0 ? idx : 2;
            sp.Children.Add(_max);

            _usage.Foreground = (Brush)FindResource("ForeDim");
            _usage.Margin = new Thickness(0, 14, 0, 6);
            sp.Children.Add(_usage);
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            var open = new Button { Content = "打开缓存文件夹", Style = (Style)FindResource("FlatButton") };
            var clear = new Button { Content = "清空缓存", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(6, 0, 0, 0) };
            tools.Children.Add(open);
            tools.Children.Add(clear);
            sp.Children.Add(tools);
            open.Click += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + SceneCache.Folder + "\"") { UseShellExecute = true }); }
                catch (Exception) { }
            };
            clear.Click += (s, e) =>
            {
                long n = SceneCache.Clear();
                UpdateUsage();
                _usage.Text += $"\n已清空，释放 {n / 1024.0 / 1024.0:F0} MB。";
            };

            sp.Children.Add(new TextBlock
            {
                Text = "缓存只是加速用的副本，随时可以删除，不影响图纸和批注。关闭缓存后每次都重新解析图纸。",
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("ForeDim"),
                Margin = new Thickness(0, 14, 0, 0),
            });

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var ok = new Button { Content = "确定", Style = (Style)FindResource("AccentButton"), IsDefault = true, Padding = new Thickness(22, 5, 22, 5) };
            var cancel = new Button { Content = "取消", Style = (Style)FindResource("FlatButton"), IsCancel = true, Padding = new Thickness(18, 5, 18, 5) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            sp.Children.Add(buttons);
            ok.Click += (s, e) => Save();
            Content = sp;
            UpdateUsage();
        }

        private TextBlock Label(string text) => new TextBlock { Text = text, Foreground = (Brush)FindResource("ForeDim"), Margin = new Thickness(0, 14, 0, 4) };

        private void UpdateUsage()
        {
            long bytes = SceneCache.TotalBytes();
            _usage.Text = $"当前位置：{SceneCache.Folder}\n已用 {bytes / 1024.0 / 1024.0:F0} MB，{SceneCache.FileCount()} 张图纸。";
        }

        private void Save()
        {
            string folder = _folder.Text.Trim();
            if (folder.Length > 0)
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    string probe = Path.Combine(folder, ".write-test");
                    File.WriteAllText(probe, "");
                    File.Delete(probe);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "这个文件夹不能写入：" + ex.Message, "设置");
                    return;
                }
            }
            string oldFolder = SceneCache.Folder;
            _settings.CacheEnabled = _enabled.IsChecked == true;
            _settings.CacheFolder = folder;
            _settings.CacheMaxMB = Sizes[Math.Max(0, _max.SelectedIndex)];
            _settings.ApplyCache();
            _settings.Save();
            string newFolder = SceneCache.Folder;
            // 换了位置或关闭缓存：旧位置的缓存删掉，免得占空间
            if (!_settings.CacheEnabled || !string.Equals(Path.GetFullPath(oldFolder).TrimEnd('\\'), Path.GetFullPath(newFolder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                SceneCache.Clear(oldFolder);
            }
            SceneCache.Trim();
            DialogResult = true;
        }
    }
}
