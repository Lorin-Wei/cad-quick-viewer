using System.Windows;
using System.Windows.Controls;

namespace CadViewer.App
{
    /// <summary>主窗口：右侧面板收起 / 展开</summary>
    public partial class MainWindow
    {
        /// <summary>面板收起时在右边缘显示窄条（打开了图纸、不在全屏显示时）</summary>
        private void UpdateSideStrip()
        {
            bool show = _scene != null && !_cleanScreen && SidePanel.Visibility != Visibility.Visible;
            SideStrip.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SideCollapse_Click(object sender, RoutedEventArgs e)
        {
            SidePanel.Visibility = Visibility.Collapsed;
            _settings.SidePanel = false;
            UpdateSideStrip();
            Gl.Focus();
        }

        private void ExpandSidePanel(int tab)
        {
            if (_scene == null) return;
            if (tab >= 0 && tab < SideTabs.Items.Count) SideTabs.SelectedIndex = tab;
            SidePanel.Visibility = Visibility.Visible;
            _settings.SidePanel = true;
            UpdateSideStrip();
        }

        private void SideExpand_Click(object sender, RoutedEventArgs e) => ExpandSidePanel(-1);

        private void SideStripTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && int.TryParse(b.Tag as string, out int i)) ExpandSidePanel(i);
        }
    }
}
