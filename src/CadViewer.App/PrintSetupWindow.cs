using System;
using System.Collections.Generic;
using System.Linq;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using CadViewer.Core.Geometry;

namespace CadViewer.App
{
    /// <summary>
    /// 打印窗口：选打印机、纸张、方向、打印范围（当前视图 / 全图 / 框选）、黑白或彩色，左侧实时预览。
    /// 无论黑白彩色都是白底；预览和打印用同一套排版（纸张四周统一留边，图形按比例居中铺满）。
    /// </summary>
    public sealed class PrintSetupWindow : Window
    {
        private readonly MainWindow _main;
        private readonly ComboBox _printer = new ComboBox();
        private readonly ComboBox _paper = new ComboBox();
        private readonly ComboBox _orient = new ComboBox();
        private readonly ComboBox _range = new ComboBox();
        private readonly ComboBox _color = new ComboBox();
        private readonly CheckBox _markups = new CheckBox { Content = "打印批注和测量", IsChecked = true };
        private readonly CheckBox _lineWeight = new CheckBox { Content = "打印线宽（按图层 / 对象的线宽）", IsChecked = true };
        private readonly TextBox _copies = new TextBox { Text = "1", Width = 60, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Button _pick = new Button { Content = "框选…", Margin = new Thickness(6, 0, 0, 0) };
        private readonly Button _print = new Button { Content = "打印", Padding = new Thickness(26, 6, 26, 6) };
        private readonly TextBlock _info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        private readonly Grid _previewHost = new Grid();
        private readonly Border _page = new Border { Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly Image _image = new Image { Stretch = Stretch.Fill };
        private readonly TextBlock _previewBusy = new TextBlock { Text = "正在生成预览…", Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        private Box2? _picked;
        private int _previewVersion;
        private bool _loading = true;

        private sealed class PaperItem
        {
            public PageMediaSize Size;
            public string Name;
            public double W, H; // 1/96 英寸，纵向
            public override string ToString() => Name;
        }

        private sealed class PrinterItem
        {
            public PrintQueue Queue;
            public override string ToString() => Queue.FullName;
        }

        public PrintSetupWindow(MainWindow main)
        {
            _main = main;
            Title = "打印 - " + main.PrintDocName;
            Width = 1060;
            Height = 720;
            MinWidth = 760;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = (Brush)FindResource("PanelBg");
            Foreground = (Brush)FindResource("Fore");
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 13;
            Icon = main.Icon;
            ShowInTaskbar = false;

            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });

            // 预览区：灰底上放白色纸张
            var previewBg = new Border { Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3F, 0x47)), Padding = new Thickness(24) };
            _page.Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.5 };
            _page.Child = _image;
            _previewHost.Children.Add(_page);
            _previewHost.Children.Add(_previewBusy);
            previewBg.Child = _previewHost;
            _previewHost.SizeChanged += (s, e) => LayoutPage();
            root.Children.Add(previewBg);

            // 选项
            var opts = new StackPanel { Margin = new Thickness(16) };
            Grid.SetColumn(opts, 1);
            void Row(string label, FrameworkElement ctl)
            {
                opts.Children.Add(new TextBlock { Text = label, Foreground = (Brush)FindResource("ForeDim"), Margin = new Thickness(0, 10, 0, 4) });
                opts.Children.Add(ctl);
            }
            Row("打印机", _printer);
            Row("纸张", _paper);
            foreach (var s in new[] { "自动（按范围形状）", "纵向", "横向" }) _orient.Items.Add(s);
            _orient.SelectedIndex = 0;
            Row("方向", _orient);
            foreach (var s in new[] { "当前视图", "全图", "框选范围" }) _range.Items.Add(s);
            _range.SelectedIndex = 0;
            var rangeRow = new DockPanel();
            _pick.Style = (Style)FindResource("FlatButton");
            DockPanel.SetDock(_pick, Dock.Right);
            rangeRow.Children.Add(_pick);
            rangeRow.Children.Add(_range);
            Row("打印范围", rangeRow);
            foreach (var s in new[] { "黑白（全部黑色线条）", "彩色" }) _color.Items.Add(s);
            _color.SelectedIndex = 0;
            Row("颜色", _color);
            Row("份数", _copies);
            _markups.Margin = new Thickness(0, 14, 0, 0);
            opts.Children.Add(_markups);
            _lineWeight.Margin = new Thickness(0, 8, 0, 0);
            opts.Children.Add(_lineWeight);
            _info.Foreground = (Brush)FindResource("ForeDim");
            opts.Children.Add(_info);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16) };
            _print.Style = (Style)FindResource("AccentButton");
            var cancel = new Button { Content = "关闭", Style = (Style)FindResource("FlatButton"), Padding = new Thickness(18, 6, 18, 6), IsCancel = true };
            buttons.Children.Add(_print);
            buttons.Children.Add(cancel);
            var side = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            side.Children.Add(buttons);
            side.Children.Add(new ScrollViewer { Content = opts, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var sideBorder = new Border { BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1, 0, 0, 0), Child = side };
            Grid.SetColumn(sideBorder, 1);
            root.Children.Add(sideBorder);
            Content = root;

            LoadPrinters();
            _printer.SelectionChanged += (s, e) => { LoadPapers(); Refresh(); };
            _paper.SelectionChanged += (s, e) => Refresh();
            _orient.SelectionChanged += (s, e) => Refresh();
            _color.SelectionChanged += (s, e) => Refresh();
            _markups.Click += (s, e) => Refresh();
            _lineWeight.Click += (s, e) => Refresh();
            _range.SelectionChanged += (s, e) =>
            {
                if (_loading) return;
                if (_range.SelectedIndex == 2 && _picked == null) PickArea();
                else Refresh();
            };
            _pick.Click += (s, e) => PickArea();
            _print.Click += (s, e) => DoPrint();
            cancel.Click += (s, e) => Close();
            _loading = false;
            Loaded += (s, e) => Refresh();
        }

        // ------------------------------------------------------------------ 打印机和纸张

        private void LoadPrinters()
        {
            try
            {
                var server = new LocalPrintServer();
                string def = null;
                try { def = LocalPrintServer.GetDefaultPrintQueue()?.FullName; } catch (Exception) { }
                var queues = server.GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections });
                foreach (var q in queues.OrderBy(q => q.FullName, StringComparer.CurrentCulture))
                {
                    _printer.Items.Add(new PrinterItem { Queue = q });
                    if (q.FullName == def) _printer.SelectedIndex = _printer.Items.Count - 1;
                }
                if (_printer.SelectedIndex < 0 && _printer.Items.Count > 0) _printer.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                App.LogError(ex);
            }
            if (_printer.Items.Count == 0)
            {
                _info.Text = "没有找到打印机。";
                _print.IsEnabled = false;
            }
            LoadPapers();
        }

        private PrintQueue Queue => (_printer.SelectedItem as PrinterItem)?.Queue;

        private static string PaperName(PageMediaSize s)
        {
            double wmm = (s.Width ?? 0) / 96 * 25.4, hmm = (s.Height ?? 0) / 96 * 25.4;
            string n = s.PageMediaSizeName?.ToString() ?? "自定义";
            if (n.StartsWith("ISO", StringComparison.Ordinal)) n = n.Substring(3);
            else if (n.StartsWith("JIS", StringComparison.Ordinal)) n = "JIS " + n.Substring(3);
            else if (n.StartsWith("NorthAmerica", StringComparison.Ordinal)) n = n.Substring(12);
            return $"{n}（{wmm:F0}×{hmm:F0} mm）";
        }

        private void LoadPapers()
        {
            string keep = (_paper.SelectedItem as PaperItem)?.Size.PageMediaSizeName?.ToString();
            _paper.Items.Clear();
            var q = Queue;
            if (q == null) return;
            try
            {
                var caps = q.GetPrintCapabilities();
                var def = q.DefaultPrintTicket?.PageMediaSize;
                foreach (var s in caps.PageMediaSizeCapability)
                {
                    if (s.Width == null || s.Height == null || s.Width <= 0 || s.Height <= 0) continue;
                    double w = Math.Min(s.Width.Value, s.Height.Value), h = Math.Max(s.Width.Value, s.Height.Value);
                    _paper.Items.Add(new PaperItem { Size = s, Name = PaperName(s), W = w, H = h });
                }
                int pick = -1;
                for (int i = 0; i < _paper.Items.Count; i++)
                {
                    var p = (PaperItem)_paper.Items[i];
                    string n = p.Size.PageMediaSizeName?.ToString();
                    if (keep != null && n == keep) { pick = i; break; }
                    if (pick < 0 && def?.PageMediaSizeName != null && p.Size.PageMediaSizeName == def.PageMediaSizeName) pick = i;
                }
                if (pick < 0) pick = Enumerable.Range(0, _paper.Items.Count).FirstOrDefault(i => ((PaperItem)_paper.Items[i]).Size.PageMediaSizeName == PageMediaSizeName.ISOA4);
                _paper.SelectedIndex = Math.Max(0, pick);
            }
            catch (Exception ex)
            {
                App.LogError(ex);
            }
        }

        // ------------------------------------------------------------------ 排版

        /// <summary>打印范围（世界坐标）</summary>
        private Box2 Area()
        {
            return _range.SelectedIndex switch
            {
                1 => _main.PrintExtentsBox(),
                2 when _picked != null => _picked.Value,
                _ => _main.PrintViewBox(),
            };
        }

        /// <summary>纸张（按方向）与可打印区域，单位 1/96 英寸</summary>
        private bool Layout(out double pageW, out double pageH, out double margin, out bool landscape)
        {
            pageW = pageH = margin = 0;
            landscape = false;
            if (_paper.SelectedItem is not PaperItem p) return false;
            var area = Area();
            landscape = _orient.SelectedIndex switch
            {
                1 => false,
                2 => true,
                _ => !area.IsEmpty && area.Width > area.Height,
            };
            pageW = landscape ? p.H : p.W;
            pageH = landscape ? p.W : p.H;
            margin = PrinterMargin(p);
            return true;
        }

        /// <summary>四周统一留边：取打印机不可打印边距的最大值，至少 5 mm</summary>
        private double PrinterMargin(PaperItem p)
        {
            double m = 5 / 25.4 * 96;
            try
            {
                var q = Queue;
                var ticket = q.DefaultPrintTicket.Clone();
                ticket.PageMediaSize = p.Size;
                ticket.PageOrientation = PageOrientation.Portrait;
                var ia = q.GetPrintCapabilities(ticket).PageImageableArea;
                if (ia != null)
                {
                    double right = p.W - ia.OriginWidth - ia.ExtentWidth, bottom = p.H - ia.OriginHeight - ia.ExtentHeight;
                    m = Math.Max(m, new[] { ia.OriginWidth, ia.OriginHeight, right, bottom }.Max());
                }
            }
            catch (Exception)
            {
            }
            return m;
        }

        private void LayoutPage()
        {
            if (!Layout(out double pw, out double ph, out double m, out _)) return;
            double aw = Math.Max(10, _previewHost.ActualWidth), ah = Math.Max(10, _previewHost.ActualHeight);
            double k = Math.Min(aw / pw, ah / ph);
            _page.Width = pw * k;
            _page.Height = ph * k;
            _image.Margin = new Thickness(m * k);
        }

        private void Refresh()
        {
            if (_loading || !IsLoaded) return;
            LayoutPage();
            if (!Layout(out double pw, out double ph, out double m, out bool land)) return;
            var area = Area();
            if (area.IsEmpty) return;
            int ver = ++_previewVersion;
            // 预览按纸张比例出图，长边 1400 像素
            double iw = pw - 2 * m, ih = ph - 2 * m;
            double k = 1400 / Math.Max(iw, ih);
            _previewBusy.Visibility = Visibility.Visible;
            int pwPx = (int)(iw * k);
            _main.RenderPrintImage(area, pwPx, (int)(ih * k), _color.SelectedIndex == 0, _markups.IsChecked == true, true, job =>
            {
                if (ver != _previewVersion) return;
                _previewBusy.Visibility = Visibility.Collapsed;
                _image.Source = job.Result;
            }, _lineWeight.IsChecked == true ? pwPx / (iw / 96 * 25.4) : 0);
            var p = (PaperItem)_paper.SelectedItem;
            string mm(double v) => (v / 96 * 25.4).ToString("F0");
            double scale = Math.Min(iw / area.Width, ih / area.Height) / 96 * 25.4; // 纸上毫米 / 图形单位
            _info.Text = $"{(land ? "横向" : "纵向")}，纸张 {mm(pw)}×{mm(ph)} mm，四周留边 {mm(m)} mm。\n" +
                         $"打印范围 {area.Width:F0} × {area.Height:F0} 图形单位，按纸张大小缩放（约 1:{(scale > 0 ? 1 / scale : 0):F0}，按图形单位为 mm 计）。";
        }

        // ------------------------------------------------------------------ 框选

        private void PickArea()
        {
            Hide();
            _main.PickPrintArea(box =>
            {
                if (box != null)
                {
                    _picked = box;
                    _loading = true;
                    _range.SelectedIndex = 2;
                    _loading = false;
                }
                else if (_picked == null)
                {
                    _loading = true;
                    _range.SelectedIndex = 0;
                    _loading = false;
                }
                Show();
                Activate();
                Refresh();
            });
        }

        // ------------------------------------------------------------------ 打印

        private void DoPrint()
        {
            var q = Queue;
            if (q == null || !Layout(out double pw, out double ph, out double m, out bool land)) return;
            if (!int.TryParse(_copies.Text, out int copies) || copies < 1 || copies > 99)
            {
                MessageBox.Show(this, "份数请输入 1 ~ 99", "打印");
                return;
            }
            var area = Area();
            if (area.IsEmpty) return;
            bool mono = _color.SelectedIndex == 0;
            var p = (PaperItem)_paper.SelectedItem;
            // 按 300 dpi 出图（超过显卡上限时自动等比缩小）
            double iw = pw - 2 * m, ih = ph - 2 * m;
            int w = (int)(iw / 96 * 300), h = (int)(ih / 96 * 300);
            _print.IsEnabled = false;
            _info.Text = "正在生成打印图像…";
            double lwPx = _lineWeight.IsChecked == true ? w / (iw / 96 * 25.4) : 0;
            _main.RenderPrintImage(area, w, h, mono, _markups.IsChecked == true, false, job =>
            {
                _print.IsEnabled = true;
                if (job.Result == null)
                {
                    MessageBox.Show(this, "生成打印图像失败：" + (job.Error ?? "未知错误"), "打印");
                    return;
                }
                try
                {
                    var ticket = q.DefaultPrintTicket.Clone();
                    ticket.PageMediaSize = p.Size;
                    ticket.PageOrientation = land ? PageOrientation.Landscape : PageOrientation.Portrait;
                    ticket.CopyCount = copies;
                    if (mono) ticket.OutputColor = OutputColor.Monochrome;
                    else ticket.OutputColor = OutputColor.Color;
                    var validated = q.MergeAndValidatePrintTicket(q.DefaultPrintTicket, ticket).ValidatedPrintTicket;
                    var pd = new PrintDialog { PrintQueue = q, PrintTicket = validated };
                    var page = new Canvas { Width = pw, Height = ph, Background = Brushes.White };
                    var img = new Image { Source = job.Result, Width = iw, Height = ih, Stretch = Stretch.Fill };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    Canvas.SetLeft(img, m);
                    Canvas.SetTop(img, m);
                    page.Children.Add(img);
                    page.Measure(new Size(pw, ph));
                    page.Arrange(new Rect(0, 0, pw, ph));
                    page.UpdateLayout();
                    pd.PrintVisual(page, _main.PrintDocName);
                    _info.Text = $"已发送到打印机「{q.FullName}」（{copies} 份）。";
                }
                catch (Exception ex)
                {
                    App.LogError(ex);
                    MessageBox.Show(this, "打印失败：" + ex.Message, "打印");
                }
            });
        }
    }
}
