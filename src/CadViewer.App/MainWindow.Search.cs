using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CadViewer.Core.Geometry;
using CadViewer.Core.Scene;
using CadViewer.Render;
using Microsoft.Win32;

namespace CadViewer.App
{
    /// <summary>主窗口：查找文字、块统计</summary>
    public partial class MainWindow
    {
        public sealed class SearchHit
        {
            public SceneText Item { get; init; }
            public string Text => Item.Text;
            public string Info { get; init; }
        }

        private SceneText _searchMark { get => _doc.SearchMark; set => _doc.SearchMark = value; }
        private List<Vec2> _blockMarks { get => _doc.BlockMarks; set => _doc.BlockMarks = value; }

        private void ShowSearch_Click(object sender, RoutedEventArgs e)
        {
            SidePanel.Visibility = Visibility.Visible;
            SideTabs.SelectedItem = SearchTab;
            SearchBox.Focus();
        }

        private void ShowBlocks_Click(object sender, RoutedEventArgs e)
        {
            SidePanel.Visibility = Visibility.Visible;
            SideTabs.SelectedItem = BlockTab;
            RefreshBlockList();
        }

        private void SearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Search_Click(null, null);
        }

        private void Search_Click(object sender, RoutedEventArgs e)
        {
            var space = _renderer.ActiveSpace;
            string q = SearchBox.Text?.Trim();
            if (space == null || string.IsNullOrEmpty(q))
            {
                SearchList.ItemsSource = null;
                return;
            }
            var hits = space.Texts
                .Where(t => t.Text.Contains(q, StringComparison.OrdinalIgnoreCase) && LayerVisible(t.Layer))
                .Take(2000)
                .Select(t => new SearchHit
                {
                    Item = t,
                    Info = $"图层 {(t.Layer >= 0 && t.Layer < _scene.Layers.Count ? _scene.Layers[t.Layer].Name : "-")}  字高 {t.Height:0.##}",
                })
                .ToList();
            SearchList.ItemsSource = hits;
            SearchInfo.Text = hits.Count == 0 ? "没有找到" : $"找到 {hits.Count} 处" + (hits.Count >= 2000 ? "（只列出前 2000 处）" : string.Empty);
        }

        private void SearchList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SearchList.SelectedItem is not SearchHit h) return;
            _searchMark = h.Item;
            _blockMarks = null;
            double size = Math.Max(h.Item.Height, 1e-6) * Math.Max(8, h.Item.Text.Length * 0.8);
            var b = new Box2(h.Item.Position.X - size, h.Item.Position.Y - size, h.Item.Position.X + size, h.Item.Position.Y + size);
            ZoomToBox(b);
        }

        // ------------------------------------------------------------------ 块统计

        private void RefreshBlockList()
        {
            if (_scene == null)
            {
                BlockList.ItemsSource = null;
                return;
            }
            string f = BlockFilter.Text?.Trim() ?? string.Empty;
            BlockList.ItemsSource = _scene.BlockCounts.Where(b => f.Length == 0 || b.Name.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void BlockFilter_TextChanged(object sender, TextChangedEventArgs e) => RefreshBlockList();

        private void BlockList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (BlockList.SelectedItem is not BlockCount bc) return;
            if (_renderer.ActiveSpaceIndex != 0) ((RadioButton)SpaceTabs.Children[0]).IsChecked = true;
            _blockMarks = bc.Positions;
            _searchMark = null;
            StatusText.Text = $"块「{bc.Name}」：直接放置 {bc.TopLevel} 个，含嵌套共 {bc.Total} 个（图中已用标记显示直接放置的位置）";
            Redraw();
        }

        private void ExportBlocks_Click(object sender, RoutedEventArgs e)
        {
            if (_scene == null) return;
            var dlg = new SaveFileDialog { Filter = "Excel 可打开的 CSV (*.csv)|*.csv", FileName = Path.GetFileNameWithoutExtension(_path) + "_块统计.csv" };
            if (dlg.ShowDialog(this) != true) return;
            var sb = new StringBuilder();
            sb.AppendLine("块名,直接放置数量,含嵌套总数");
            foreach (var b in _scene.BlockCounts) sb.AppendLine($"\"{b.Name.Replace("\"", "\"\"")}\",{b.TopLevel},{b.Total}");
            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            StatusText.Text = "块统计已导出：" + dlg.FileName;
        }

        /// <summary>查找结果与块位置的高亮标记</summary>
        private void PaintMarks(OverlayBuilder ob)
        {
            uint c = OverlayBuilder.Rgb(0x00E5FF);
            if (_searchMark != null && _renderer.ActiveSpace != null && _renderer.ActiveSpace.Texts.Contains(_searchMark))
            {
                double h = Math.Max(_searchMark.Height, ob.Px(6));
                double w = h * Math.Max(1, _searchMark.Text.Length) * 0.6 + h;
                Vec2 d = _searchMark.Direction.LengthSquared > 0 ? _searchMark.Direction.Normalized() : new Vec2(1, 0);
                Vec2 n = d.Perp;
                Vec2 p = _searchMark.Position;
                var rect = new List<Vec2>
                {
                    p - d * (w / 2) - n * h, p + d * (w / 2) - n * h, p + d * (w / 2) + n * h, p - d * (w / 2) + n * h,
                };
                ob.FillPolygon(rect, OverlayBuilder.Rgb(0x00E5FF, 50));
                ob.Polyline(rect, true, c, 2);
            }
            if (_blockMarks != null && _renderer.ActiveSpaceIndex == 0)
            {
                double r = ob.Px(9);
                foreach (var p in _blockMarks)
                {
                    ob.Circle(p, r, c, 2, 20);
                    ob.ThickLine(p + new Vec2(-r * 1.4, 0), p + new Vec2(r * 1.4, 0), c, 1);
                    ob.ThickLine(p + new Vec2(0, -r * 1.4), p + new Vec2(0, r * 1.4), c, 1);
                }
            }
        }
    }
}
