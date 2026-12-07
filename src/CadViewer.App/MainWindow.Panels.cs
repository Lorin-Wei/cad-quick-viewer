using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CadViewer.Core.Geometry;
using CadViewer.Core.Markup;
using CadViewer.Render;
using Microsoft.Win32;
using OpenTK.Graphics.OpenGL4;

namespace CadViewer.App
{
    /// <summary>主窗口：批注列表、样式、测量设置、导出与打印</summary>
    public partial class MainWindow
    {
        internal sealed class ExportJob
        {
            public string Path;
            public int Width;
            public int Height;
            public bool Print;
            /// <summary>打印 / 预览：按这个世界坐标范围出图（null 时用当前视图）</summary>
            public Box2? Area;
            /// <summary>白底出图（打印用）</summary>
            public bool White;
            /// <summary>黑白：图形全部画成黑色，批注转灰度</summary>
            public bool Mono;
            public bool NoMarkups;
            /// <summary>线宽：每毫米多少像素（> 0 时显示线宽，0 时不显示；null 按屏幕设置并随出图尺寸放大）</summary>
            public double? LineWeightPxPerMm;
            /// <summary>不在状态栏显示进度（预览）</summary>
            public bool Quiet;
            /// <summary>完成后回调（打印窗口用），不走默认的保存 / 打印流程</summary>
            public Action<ExportJob> Callback;
            public BitmapSource Result;
            public string Error;
        }

        private ExportJob _pendingExport;
        private bool _syncingList;

        // ------------------------------------------------------------------ 批注列表

        private void RefreshMarkupList()
        {
            if (_markups == null)
            {
                MarkupList.ItemsSource = null;
                MeasureSummary.Text = string.Empty;
                return;
            }
            var ms = _markups.Measure;
            var items = _markups.InSpace(CurrentSpaceName).Reverse().Select(i => new MarkupListItem
            {
                Item = i,
                Title = MarkupItem.KindName(i.Kind),
                Detail = i.IsMeasure ? MeasureCalc.Summary(i, ms) : (i.Text ?? string.Empty),
            }).ToList();
            _syncingList = true;
            MarkupList.ItemsSource = items;
            SyncListSelection();
            _syncingList = false;
            int measures = _markups.Items.Count(i => i.IsMeasure);
            MeasureSummary.Text = $"本图共 {measures} 条测量、{_markups.Items.Count - measures} 条批注。批注单独保存，不修改原图纸。";
        }

        private void SyncListSelection()
        {
            if (MarkupList.ItemsSource is IEnumerable<MarkupListItem> list)
            {
                _syncingList = true;
                MarkupList.SelectedItem = list.FirstOrDefault(x => ReferenceEquals(x.Item, _selected));
                _syncingList = false;
            }
        }

        private void MarkupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingList) return;
            _selected = (MarkupList.SelectedItem as MarkupListItem)?.Item;
            Redraw();
        }

        private void MarkupList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => LocateMarkup_Click(null, null);

        private void LocateMarkup_Click(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            var b = MarkupGeometry.Bounds(_selected);
            if (b.IsEmpty) return;
            double pad = Math.Max(Math.Max(b.Width, b.Height) * 0.6, 200 / _view.Scale);
            ZoomToBox(b.Inflate(pad));
        }

        // ------------------------------------------------------------------ 样式

        private static readonly uint[] Palette = { 0xFF3B30, 0xFF9500, 0xFFCC00, 0x34C759, 0x00C7BE, 0x2D8CF0, 0xAF52DE, 0xFFFFFF, 0x000000 };
        private readonly List<FrameworkElement> _stylePanels = new List<FrameworkElement>();

        private FrameworkElement BuildStylePanel()
        {
            var root = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Height = 60 };
            var colors = new WrapPanel { Width = 120, VerticalAlignment = VerticalAlignment.Center };
            foreach (uint c in Palette)
            {
                var b = new Button
                {
                    Width = 18,
                    Height = 18,
                    Margin = new Thickness(2),
                    Tag = c,
                    Background = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)),
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(1),
                    ToolTip = "批注颜色",
                    Cursor = System.Windows.Input.Cursors.Hand,
                };
                b.Click += (s, e) =>
                {
                    _settings.MarkupColor = (uint)((Button)s).Tag;
                    if (_selected != null && !_selected.IsMeasure)
                    {
                        PushUndo();
                        _selected.Color = _settings.MarkupColor;
                        SaveMarkups();
                    }
                    UpdateStylePanels();
                    Redraw();
                };
                colors.Children.Add(b);
            }
            root.Children.Add(colors);

            var col2 = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var width = new ComboBox { Width = 86, Height = 22, Margin = new Thickness(0, 0, 0, 3), ToolTip = "线宽（像素）" };
            foreach (var w in new[] { 1.0, 2, 3, 4, 6 }) width.Items.Add(new ComboBoxItem { Content = $"线宽 {w}", Tag = w });
            width.SelectionChanged += (s, e) =>
            {
                if (width.SelectedItem is ComboBoxItem ci && ci.Tag is double w && w != _settings.MarkupWidth)
                {
                    _settings.MarkupWidth = w;
                    if (_selected != null)
                    {
                        PushUndo();
                        _selected.LineWidth = w;
                        SaveMarkups();
                    }
                    UpdateStylePanels();
                    Redraw();
                }
            };
            var size = new ComboBox { Width = 86, Height = 22, ToolTip = "新建文字的字号（按当前缩放换算成图纸尺寸）" };
            foreach (var px in new[] { 12.0, 14, 18, 24, 32, 48 }) size.Items.Add(new ComboBoxItem { Content = $"字号 {px}", Tag = px });
            size.SelectionChanged += (s, e) =>
            {
                if (size.SelectedItem is ComboBoxItem ci && ci.Tag is double px)
                {
                    _settings.MarkupTextPx = px;
                    UpdateStylePanels();
                }
            };
            col2.Children.Add(width);
            col2.Children.Add(size);
            root.Children.Add(col2);

            var fill = new CheckBox { Content = "填充", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "矩形、圆、椭圆半透明填充；文字加底色" };
            fill.Click += (s, e) =>
            {
                _settings.MarkupFill = fill.IsChecked == true;
                UpdateStylePanels();
            };
            root.Children.Add(fill);
            root.Tag = (width, size, fill, colors);
            _stylePanels.Add(root);
            UpdateStylePanel(root);
            return root;
        }

        private void UpdateStylePanels()
        {
            foreach (var p in _stylePanels) UpdateStylePanel(p);
        }

        private void UpdateStylePanel(FrameworkElement p)
        {
            var (width, size, fill, colors) = ((ComboBox, ComboBox, CheckBox, WrapPanel))p.Tag;
            foreach (ComboBoxItem ci in width.Items)
            {
                if ((double)ci.Tag == _settings.MarkupWidth) width.SelectedItem = ci;
            }
            foreach (ComboBoxItem ci in size.Items)
            {
                if ((double)ci.Tag == _settings.MarkupTextPx) size.SelectedItem = ci;
            }
            fill.IsChecked = _settings.MarkupFill;
            foreach (Button b in colors.Children)
            {
                bool on = (uint)b.Tag == _settings.MarkupColor;
                b.BorderBrush = on ? Brushes.DeepSkyBlue : Brushes.Gray;
                b.BorderThickness = new Thickness(on ? 2 : 1);
            }
        }

        // ------------------------------------------------------------------ 测量设置

        private void MeasureSettings_Click(object sender, RoutedEventArgs e)
        {
            if (_markups == null) return;
            var ms = _markups.Measure;
            var win = new Window
            {
                Title = "测量比例设置",
                Width = 380,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = (Brush)FindResource("PanelBg"),
                Foreground = (Brush)FindResource("Fore"),
            };
            var sp = new StackPanel { Margin = new Thickness(16) };
            TextBox Row(string label, string value, string tip)
            {
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                row.Children.Add(new TextBlock { Text = label, Width = 110, VerticalAlignment = VerticalAlignment.Center });
                var tb = new TextBox { Text = value, Padding = new Thickness(4, 2, 4, 2), ToolTip = tip };
                row.Children.Add(tb);
                sp.Children.Add(row);
                return tb;
            }
            var unitMm = Row("1 图形单位 =", ms.UnitToMm.ToString("0.######", CultureInfo.InvariantCulture), "图纸中 1 个单位等于多少毫米（mm 绘图为 1，m 绘图为 1000）");
            var scale = Row("比例系数", ms.Scale.ToString("0.######", CultureInfo.InvariantCulture), "测量值 = 图上长度 × 系数。例如大样图按 5:1 放大绘制，系数填 0.2");
            var unitRow = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            unitRow.Children.Add(new TextBlock { Text = "显示单位", Width = 110, VerticalAlignment = VerticalAlignment.Center });
            var unit = new ComboBox();
            foreach (var u in new[] { "mm", "cm", "m" }) unit.Items.Add(u);
            unit.SelectedItem = ms.Unit;
            unitRow.Children.Add(unit);
            sp.Children.Add(unitRow);
            var dec = Row("小数位数", ms.Decimals.ToString(CultureInfo.InvariantCulture), "0 ~ 6");
            sp.Children.Add(new TextBlock { Text = "图形单位已按图纸 INSUNITS 自动识别，一般只需改比例系数。也可以用「校准比例」量一段已知长度自动计算。", TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("ForeDim"), Margin = new Thickness(0, 8, 0, 8) });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ok = new Button { Content = "确定", Style = (Style)FindResource("AccentButton"), IsDefault = true };
            var cancel = new Button { Content = "取消", Style = (Style)FindResource("FlatButton"), IsCancel = true };
            ok.Click += (s, a) =>
            {
                if (!double.TryParse(unitMm.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double um) || um <= 0 ||
                    !double.TryParse(scale.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double sc) || sc <= 0 ||
                    !int.TryParse(dec.Text, out int d) || d < 0 || d > 6)
                {
                    MessageBox.Show(win, "请输入有效的数字", "测量比例设置");
                    return;
                }
                ms.UnitToMm = um;
                ms.Scale = sc;
                ms.Unit = (string)unit.SelectedItem ?? "mm";
                ms.Decimals = d;
                win.DialogResult = true;
            };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            sp.Children.Add(buttons);
            win.Content = sp;
            if (win.ShowDialog() == true)
            {
                SaveMarkups();
                UpdateScaleText();
                RefreshMarkupList();
                Redraw();
            }
        }

        private void Calibrate(double rawLength)
        {
            if (_markups == null || rawLength <= 0) return;
            var ms = _markups.Measure;
            string current = (rawLength * ms.LengthFactor).ToString("0.###", CultureInfo.InvariantCulture);
            var win = new Window
            {
                Title = "校准比例",
                Width = 340,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = (Brush)FindResource("PanelBg"),
                Foreground = (Brush)FindResource("Fore"),
            };
            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock { Text = $"当前测得 {current} {ms.Unit}，这段的实际长度是（{ms.Unit}）：", TextWrapping = TextWrapping.Wrap });
            var tb = new TextBox { Margin = new Thickness(0, 8, 0, 8), Padding = new Thickness(4, 2, 4, 2) };
            sp.Children.Add(tb);
            var ok = new Button { Content = "确定", Style = (Style)FindResource("AccentButton"), IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
            ok.Click += (s, a) =>
            {
                if (double.TryParse(tb.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double real) && real > 0)
                {
                    double measured = rawLength * ms.LengthFactor;
                    ms.Scale *= real / measured;
                    win.DialogResult = true;
                }
            };
            sp.Children.Add(ok);
            win.Content = sp;
            win.Loaded += (s, a) => tb.Focus();
            if (win.ShowDialog() == true)
            {
                SaveMarkups();
                UpdateScaleText();
                RefreshMarkupList();
                StatusText.Text = "比例系数已设为 " + ms.Scale.ToString("0.######", CultureInfo.InvariantCulture);
                SetTool(ToolKind.None);
            }
        }

        // ------------------------------------------------------------------ 导出

        private void ExportMeasure_Click(object sender, RoutedEventArgs e)
        {
            if (_markups == null) return;
            var list = _markups.Items.Where(i => i.IsMeasure).ToList();
            if (list.Count == 0)
            {
                MessageBox.Show(this, "还没有测量结果", "导出测量结果");
                return;
            }
            var dlg = new SaveFileDialog
            {
                Filter = "Excel 可打开的 CSV (*.csv)|*.csv",
                FileName = Path.GetFileNameWithoutExtension(_path) + "_测量结果.csv",
            };
            if (dlg.ShowDialog(this) != true) return;
            var sb = new StringBuilder();
            sb.AppendLine("序号,类型,结果,空间,时间,图纸");
            int n = 1;
            foreach (var it in list)
            {
                string r = MeasureCalc.Summary(it, _markups.Measure).Replace("\"", "\"\"");
                sb.AppendLine($"{n++},{MarkupItem.KindName(it.Kind)},\"{r}\",{it.Space},{it.Created:yyyy-MM-dd HH:mm},\"{Path.GetFileName(_path)}\"");
            }
            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            StatusText.Text = "已导出 " + list.Count + " 条测量结果：" + dlg.FileName;
        }

        private void ExportMarkups_Click(object sender, RoutedEventArgs e)
        {
            if (_markups == null) return;
            var dlg = new SaveFileDialog { Filter = "批注文件 (*.cvmark.json)|*.cvmark.json", FileName = Path.GetFileNameWithoutExtension(_path) + ".cvmark.json" };
            if (dlg.ShowDialog(this) != true) return;
            MarkupStore.Export(_markups, dlg.FileName);
            StatusText.Text = "批注已导出：" + dlg.FileName;
        }

        private void ImportMarkups_Click(object sender, RoutedEventArgs e)
        {
            if (_markups == null) return;
            var dlg = new OpenFileDialog { Filter = "批注文件 (*.cvmark.json;*.json)|*.cvmark.json;*.json" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var doc = MarkupStore.Import(dlg.FileName);
                PushUndo();
                foreach (var it in doc.Items)
                {
                    it.Id = Guid.NewGuid();
                    _markups.Items.Add(it);
                }
                SaveMarkups();
                RefreshMarkupList();
                Redraw();
                StatusText.Text = $"已导入 {doc.Items.Count} 条批注";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导入失败：" + ex.Message, "导入批注");
            }
        }

        private void ExportImage_Click(object sender, RoutedEventArgs e)
        {
            if (_scene == null) return;
            var dlg = new SaveFileDialog { Filter = "PNG 图片 (*.png)|*.png", FileName = Path.GetFileNameWithoutExtension(_path) + ".png" };
            if (dlg.ShowDialog(this) != true) return;
            RequestOffscreen(new ExportJob { Path = dlg.FileName, Width = _view.WidthPx * 2, Height = _view.HeightPx * 2 });
        }

        private PrintSetupWindow _printWindow;

        private void Print_Click(object sender, RoutedEventArgs e)
        {
            if (_scene == null) return;
            if (_printWindow != null)
            {
                _printWindow.Show();
                _printWindow.Activate();
                return;
            }
            _printWindow = new PrintSetupWindow(this) { Owner = this };
            _printWindow.Closed += (s, a) => _printWindow = null;
            _printWindow.Show();
        }

        // ---- 打印窗口用的接口

        internal Box2 PrintViewBox() => _view.VisibleWorld();

        internal Box2 PrintExtentsBox() => _renderer.ActiveSpace?.ViewExtents ?? Box2.Empty;

        internal string PrintDocName => _path == null ? "图纸" : Path.GetFileNameWithoutExtension(_path);

        /// <summary>按指定范围白底出图（在 GL 回调里渲染，完成后回到界面线程调用 done）</summary>
        internal void RenderPrintImage(Box2 area, int w, int h, bool mono, bool markups, bool quiet, Action<ExportJob> done, double lineWeightPxPerMm = 0)
        {
            RequestOffscreen(new ExportJob { Width = w, Height = h, Area = area, White = true, Mono = mono, NoMarkups = !markups, Quiet = quiet, Callback = done, LineWeightPxPerMm = lineWeightPxPerMm });
        }

        private Action<Box2?> _printAreaPicked;

        /// <summary>在图上框选打印范围（可捕捉图框角点），完成或取消后回调</summary>
        internal void PickPrintArea(Action<Box2?> done)
        {
            _printAreaPicked = done;
            Activate();
            SetTool(ToolKind.PrintArea);
            Gl.Focus();
        }

        private void RequestOffscreen(ExportJob job)
        {
            const int max = 8192;
            double k = Math.Min(1, Math.Min((double)max / job.Width, (double)max / job.Height));
            job.Width = Math.Max(16, (int)(job.Width * k));
            job.Height = Math.Max(16, (int)(job.Height * k));
            _pendingExport = job;
            if (!job.Quiet) StatusText.Text = "正在生成图片…";
            Gl.InvalidateVisual();
        }

        /// <summary>在 GL 渲染回调里执行：离屏渲染到 FBO 并读回像素</summary>
        private void RenderOffscreen(ExportJob job)
        {
            int w = job.Width, h = job.Height;
            int fbo = GL.GenFramebuffer();
            int color = GL.GenRenderbuffer();
            int depth = GL.GenRenderbuffer();
            int rfbo = GL.GenFramebuffer();
            int rcolor = GL.GenRenderbuffer();
            try
            {
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
                GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, color);
                GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, 4, RenderbufferStorage.Rgba8, w, h);
                GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, color);
                GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, depth);
                GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, 4, RenderbufferStorage.Depth24Stencil8, w, h);
                GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, depth);
                if (GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer) != FramebufferErrorCode.FramebufferComplete)
                {
                    job.Error = "显卡不支持该尺寸的离屏渲染";
                    return;
                }
                ViewState v;
                if (job.Area is Box2 area && !area.IsEmpty)
                {
                    v = new ViewState { WidthPx = w, HeightPx = h };
                    v.Fit(area, 0.005);
                }
                else
                {
                    v = _view.Clone();
                    v.Scale *= (double)w / _view.WidthPx;
                    v.WidthPx = w;
                    v.HeightPx = h;
                }
                // 打印：临时改成白底（黑白时全部画黑），出图后恢复屏幕设置
                var rs = _renderer.Settings;
                uint savedBg = rs.Background;
                bool savedMono = rs.Monochrome;
                bool savedLw = rs.ShowLineWeight;
                double savedLwPx = rs.LineWeightPxPerMm;
                if (job.LineWeightPxPerMm is double lwpx)
                {
                    // 打印：线宽按纸面毫米换算成出图像素
                    rs.ShowLineWeight = lwpx > 0;
                    if (lwpx > 0) rs.LineWeightPxPerMm = lwpx;
                    if (job.Area != null && w > 0 && job.Width > 0) { }
                }
                else
                {
                    // 导出图片：按屏幕设置，线宽随图片放大
                    rs.LineWeightPxPerMm = savedLwPx * w / Math.Max(1, _view.WidthPx);
                }
                if (job.White)
                {
                    rs.Background = 0xFFFFFF;
                    rs.Monochrome = job.Mono;
                }
                try
                {
                    var ov = new OverlayGeometry();
                    var space = _renderer.ActiveSpace;
                    if (_markups != null && !_hideMarkups && !job.NoMarkups && space != null)
                    {
                        var ob = new OverlayBuilder(ov, v, space.Origin);
                        foreach (var it in _markups.InSpace(space.Name)) MarkupPainter.Paint(ob, it, _markups.Measure, false, rs.IsLightBackground);
                    }
                    _renderer.Render(v, ov);
                }
                finally
                {
                    rs.Background = savedBg;
                    rs.Monochrome = savedMono;
                    rs.ShowLineWeight = savedLw;
                    rs.LineWeightPxPerMm = savedLwPx;
                }

                GL.BindFramebuffer(FramebufferTarget.Framebuffer, rfbo);
                GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, rcolor);
                GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, w, h);
                GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, rcolor);
                GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, fbo);
                GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, rfbo);
                GL.BlitFramebuffer(0, 0, w, h, 0, 0, w, h, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, rfbo);
                var px = new byte[w * h * 4];
                GL.ReadPixels(0, 0, w, h, OpenTK.Graphics.OpenGL4.PixelFormat.Bgra, PixelType.UnsignedByte, px);
                var flipped = new byte[px.Length];
                int stride = w * 4;
                for (int y = 0; y < h; y++) System.Buffer.BlockCopy(px, (h - 1 - y) * stride, flipped, y * stride, stride);
                for (int i = 3; i < flipped.Length; i += 4) flipped[i] = 255;
                if (job.Mono)
                {
                    // 黑白：批注等彩色部分转灰度（图形本身已是黑色）
                    for (int i = 0; i < flipped.Length; i += 4)
                    {
                        byte g = (byte)((flipped[i] * 29 + flipped[i + 1] * 150 + flipped[i + 2] * 77) >> 8);
                        flipped[i] = flipped[i + 1] = flipped[i + 2] = g;
                    }
                }
                var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, flipped, stride);
                bmp.Freeze();
                job.Result = bmp;
            }
            finally
            {
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, Gl.Framebuffer);
                GL.DeleteFramebuffer(fbo);
                GL.DeleteFramebuffer(rfbo);
                GL.DeleteRenderbuffer(color);
                GL.DeleteRenderbuffer(depth);
                GL.DeleteRenderbuffer(rcolor);
                GL.Viewport(0, 0, _view.WidthPx, _view.HeightPx);
            }
        }

        private void RunExport(ExportJob job)
        {
            if (job.Callback != null)
            {
                job.Callback(job);
                return;
            }
            if (job.Error != null || job.Result == null)
            {
                MessageBox.Show(this, "生成图片失败：" + (job.Error ?? "未知错误"), "导出");
                return;
            }
            if (job.Print)
            {
                var pd = new PrintDialog();
                if (pd.ShowDialog() != true) return;
                double pw = pd.PrintableAreaWidth, ph = pd.PrintableAreaHeight;
                bool landscape = job.Result.PixelWidth > job.Result.PixelHeight;
                var img = new System.Windows.Controls.Image { Source = job.Result, Stretch = Stretch.Uniform };
                double boxW = landscape ? ph : pw, boxH = landscape ? pw : ph;
                img.Width = boxW;
                img.Height = boxH;
                FrameworkElement visual = img;
                if (landscape)
                {
                    var host = new Grid { Width = pw, Height = ph };
                    img.LayoutTransform = new RotateTransform(90);
                    host.Children.Add(img);
                    visual = host;
                }
                visual.Measure(new Size(pw, ph));
                visual.Arrange(new Rect(new Point(0, 0), new Size(pw, ph)));
                pd.PrintVisual(visual, Path.GetFileName(_path));
                StatusText.Text = "已发送到打印机";
                return;
            }
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(job.Result));
            using (var fs = File.Create(job.Path)) enc.Save(fs);
            StatusText.Text = $"已导出图片 {job.Result.PixelWidth}×{job.Result.PixelHeight}：{job.Path}";
        }
    }
}
