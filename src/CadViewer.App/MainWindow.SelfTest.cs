using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CadViewer.Core.Geometry;
using CadViewer.Core.Interaction;
using CadViewer.Core.Markup;
using CadViewer.Core.Scene;

namespace CadViewer.App
{
    /// <summary>
    /// 自检模式：CADViewer.exe 图纸 --selftest 输出目录
    /// 打开图纸后用真实的工具提交流程生成各类测量和批注，导出图片并写出结果，用于验证完整界面管线。
    /// 自检使用独立的批注存储目录，不影响正常使用的批注。
    /// </summary>
    public partial class MainWindow
    {
        public async void RunSelfTest(string file, string outDir)
        {
            var log = new List<string>();
            try
            {
                Directory.CreateDirectory(outDir);
                // 删掉这张图的旧缓存，第一次打开走完整解析，第二次打开验证缓存
                _selfTestStart = DateTime.Now.AddSeconds(-1);
                try { File.Delete(SceneCache.PathFor(file)); } catch (Exception) { }
                OpenFile(file);
                var t0 = DateTime.Now;
                while (_scene == null && (DateTime.Now - t0).TotalSeconds < 120) await Task.Delay(100);
                if (_scene == null)
                {
                    log.Add("FAIL 打开超时");
                    return;
                }
                await Task.Delay(800);
                log.Add($"打开 {Path.GetFileName(file)}：读取 {_scene.ReadMilliseconds:F0} ms 构建 {_scene.BuildMilliseconds:F0} ms 显示 {_uploadMs:F0} ms，从点击打开到出图 {_firstShownMs + _uploadMs:F0} ms");
                if (XrefLoading)
                {
                    while (XrefLoading && (DateTime.Now - t0).TotalSeconds < 180) await Task.Delay(100);
                    await Task.Delay(500);
                    log.Add($"外部参照加载完成：从开始打开共 {_openWatch.Elapsed.TotalMilliseconds - 500:F0} ms，构建 {_scene.BuildMilliseconds:F0} ms");
                }
                log.Add("构建耗时分布：" + string.Join("，", _scene.BuildProfile.OrderByDescending(k => k.Value).Take(8).Select(k => $"{k.Key} {k.Value:F0}ms")));

                // 清空本次自检的批注，避免重复运行累积
                _markups.Items.Clear();
                var space = _renderer.ActiveSpace;
                var g = space.Snap;
                var ext = space.ViewExtents;

                // 找一条足够长的多段线 / 直线和一个圆用于测量
                int line = -1, poly = -1, circle = -1;
                for (int i = 0; i < g.Entities.Count; i++)
                {
                    ref var e = ref g.Entities[i];
                    if (!ext.Contains(g.Points[e.Start])) continue;
                    if (e.Kind == SnapKind.Polyline && e.Count == 2 && line < 0 && e.Length > ext.Width * 0.05) line = i;
                    if (e.Kind == SnapKind.Polyline && e.Closed && e.Count >= 4 && poly < 0 && e.Area > 0 && e.Length > ext.Width * 0.03) poly = i;
                    if ((e.Kind == SnapKind.Circle || e.Kind == SnapKind.Arc) && circle < 0) circle = i;
                }
                log.Add($"找到测试对象 直线#{line} 闭合多段线#{poly} 圆#{circle}");

                Vec2 c = ext.Center;
                double w = ext.Width, h = ext.Height;
                Vec2 P(double fx, double fy) => new Vec2(ext.MinX + w * fx, ext.MinY + h * fy);

                void Tool(ToolKind t, params Vec2[] pts)
                {
                    SetTool(t);
                    Commit(t, pts.ToList());
                }

                if (line >= 0)
                {
                    ref var e = ref g.Entities[line];
                    Vec2 a = g.Points[e.Start], b = g.Points[e.Start + 1];
                    Tool(ToolKind.MeasureDistance, a, b);
                    var it = _markups.Items.Last();
                    double measured = Vec2.Distance(it.P(0), it.P(1));
                    log.Add($"距离测量：{MeasureCalc.Label(it, _markups.Measure)}，对象长度 {e.Length:F3}，误差 {Math.Abs(measured - e.Length):E2}");
                }
                if (poly >= 0)
                {
                    SetTool(ToolKind.MeasurePick);
                    CommitPick(poly);
                    var it = _markups.Items.Last();
                    var pts = it.Points().ToList();
                    double area = Math.Abs(Curves.SignedArea(pts));
                    log.Add($"点选测量：{MeasureCalc.Summary(it, _markups.Measure)}（顶点 {pts.Count} 个，按折线计算面积 {area:F1}，记录面积 {it.Value2:F1}）");
                }
                bool pickAreaOk = true;
                if (poly >= 0)
                {
                    // 点选面积：点边线中点、点内部，结果面积应与该多段线一致（或是它里面更小的闭合图形）
                    SetTool(ToolKind.MeasurePickArea);
                    var pe = g.Entities[poly];
                    double polyArea = AreaPick.Area(g, pe);
                    _cursorWorld = (g.Points[pe.Start] + g.Points[pe.Start + 1]) * 0.5;
                    var swp = System.Diagnostics.Stopwatch.StartNew();
                    int hitEdge = FindAreaTarget();
                    double msEdge = swp.Elapsed.TotalMilliseconds;
                    var ring = new List<Vec2>();
                    for (int i = 0; i < pe.Count; i++) ring.Add(g.Points[pe.Start + i]);
                    Vec2 inside = MeasureCalc.Centroid(ring);
                    _cursorWorld = inside;
                    swp.Restart();
                    int hitIn = FindAreaTarget();
                    double msIn = swp.Elapsed.TotalMilliseconds;
                    double aEdge = hitEdge >= 0 ? AreaPick.Area(g, g.Entities[hitEdge]) : -1;
                    double aIn = hitIn >= 0 ? AreaPick.Area(g, g.Entities[hitIn]) : -1;
                    if (hitEdge >= 0) CommitPickArea(hitEdge);
                    if (hitIn >= 0) CommitPickArea(hitIn);
                    log.Add($"点选面积：边线 #{hitEdge} 面积 {aEdge:F1}（多段线面积 {polyArea:F1}，{msEdge:F1} ms）；内部 #{hitIn} 面积 {aIn:F1}（{msIn:F1} ms）；{StatusText.Text}");
                    pickAreaOk = hitEdge >= 0 && Math.Abs(aEdge - polyArea) <= polyArea * 1e-6 && hitIn >= 0 && aIn <= polyArea * (1 + 1e-6);
                    if (!pickAreaOk) log.Add("FAIL 点选面积结果不对");
                }
                // 点选关层：点在一处文字中心，应关闭该文字所在图层；检查后恢复
                bool layerOffTextOk = true;
                var probe = space.Texts?.FirstOrDefault(t => t.Height > 0 && t.Layer >= 0 && t.Layer < _scene.Layers.Count && LayerVisible(t.Layer) && ext.Contains(t.Position));
                if (probe != null)
                {
                    SetTool(ToolKind.LayerOff);
                    _cursorWorld = probe.Position;
                    var picked = PickText(_cursorWorld);
                    bool hit = LayerOffText();
                    bool hidden = picked != null && !LayerVisible(picked.Layer);
                    log.Add($"点选关层（文字）：点在「{probe.Text}」上，选中「{picked?.Text}」图层 {(picked != null ? _scene.Layers[picked.Layer].Name : "-")}，命中 {hit}，已关闭 {hidden}");
                    if (picked != null) _scene.Layers[picked.Layer].Visible = true;
                    if (_layerItems != null) foreach (var li in _layerItems) li?.Refresh();
                    Redraw();
                    layerOffTextOk = hit && hidden;
                    if (!layerOffTextOk) log.Add("FAIL 点选关层不能选中文字");
                    SetTool(ToolKind.None);
                }
                else log.Add("点选关层（文字）：图中没有可测试的文字，跳过");
                if (circle >= 0)
                {
                    SetTool(ToolKind.MeasureRadius);
                    _cursorWorld = g.Entities[circle].Center + new Vec2(g.Entities[circle].Radius, 0);
                    CommitPick(circle);
                    log.Add($"半径测量：{MeasureCalc.Summary(_markups.Items.Last(), _markups.Measure)}，对象半径 {g.Entities[circle].Radius:F3}");
                }

                Tool(ToolKind.MeasureArea, P(0.55, 0.55), P(0.75, 0.55), P(0.75, 0.75), P(0.55, 0.75));
                log.Add("面积测量：" + MeasureCalc.Summary(_markups.Items.Last(), _markups.Measure) + $"（期望 {w * 0.2 * h * 0.2:F1}）");
                Tool(ToolKind.MeasureAngle, P(0.3, 0.3), P(0.45, 0.3), P(0.3, 0.45));
                log.Add("角度测量：" + MeasureCalc.Summary(_markups.Items.Last(), _markups.Measure) + "（期望 90.00°）");
                Tool(ToolKind.MeasureContinuous, P(0.1, 0.9), P(0.2, 0.9), P(0.2, 0.8));
                log.Add("连续测量：" + MeasureCalc.Summary(_markups.Items.Last(), _markups.Measure));
                Tool(ToolKind.MeasureLinear, P(0.1, 0.1), P(0.3, 0.2), P(0.2, 0.05));
                log.Add("线性测量：" + MeasureCalc.Summary(_markups.Items.Last(), _markups.Measure) + $"（期望水平 {w * 0.2:F2}）");
                Tool(ToolKind.MeasureCoordinate, P(0.5, 0.5), P(0.55, 0.45));
                log.Add("坐标测量：" + MeasureCalc.Summary(_markups.Items.Last(), _markups.Measure));
                Tool(ToolKind.MeasureArc, P(0.8, 0.2), P(0.85, 0.25), P(0.9, 0.2));
                log.Add("弧长测量：" + MeasureCalc.Summary(_markups.Items.Last(), _markups.Measure));
                Tool(ToolKind.MeasureBatch, P(0.0, 0.0), P(1.0, 1.0));
                log.Add("批量测量：" + MeasureCalc.Summary(_markups.Items.Last(), _markups.Measure));
                Tool(ToolKind.MeasureRectArea, P(0.6, 0.1), P(0.7, 0.2));

                _settings.MarkupColor = 0xFF3B30;
                Tool(ToolKind.Cloud, P(0.35, 0.6), P(0.5, 0.75));
                Tool(ToolKind.Arrow, P(0.5, 0.85), P(0.42, 0.76));
                Tool(ToolKind.Rectangle, P(0.05, 0.4), P(0.15, 0.5));
                Tool(ToolKind.Circle, P(0.9, 0.85), P(0.93, 0.85));
                Tool(ToolKind.Ellipse, P(0.85, 0.4), P(0.95, 0.5));
                Tool(ToolKind.Line, P(0.05, 0.6), P(0.2, 0.7));
                Tool(ToolKind.Polyline, P(0.25, 0.1), P(0.3, 0.15), P(0.35, 0.1));
                Tool(ToolKind.DimAligned, P(0.6, 0.3), P(0.8, 0.4), P(0.68, 0.42));
                Tool(ToolKind.DimLinear, P(0.6, 0.85), P(0.8, 0.9), P(0.7, 0.95));
                Tool(ToolKind.CloudPolygon, P(0.15, 0.2), P(0.25, 0.2), P(0.2, 0.3));
                Tool(ToolKind.Freehand, P(0.4, 0.4), P(0.42, 0.43), P(0.45, 0.41), P(0.48, 0.45));

                // 文字类批注走输入框流程
                foreach (var (tool, pts, text) in new[]
                {
                    (ToolKind.Text, new[] { P(0.36, 0.78) }, "此处尺寸需复核\n第二行文字"),
                    (ToolKind.Leader, new[] { P(0.62, 0.62), P(0.7, 0.7) }, "引线批注：管线标高"),
                    (ToolKind.Pin, new[] { P(0.12, 0.75) }, "1#问题"),
                })
                {
                    SetTool(tool);
                    Commit(tool, pts.ToList());
                    TextInputField.Text = text;
                    TextInputOk_Click(null, null);
                }
                SetTool(ToolKind.None);
                log.Add($"批注总数 {_markups.Items.Count}");

                // 撤销 / 重做
                int before = _markups.Items.Count;
                Undo();
                int afterUndo = _markups.Items.Count;
                Redo();
                log.Add($"撤销/重做：{before} → {afterUndo} → {_markups.Items.Count}");

                // 捕捉验证：在直线端点附近取点
                if (line >= 0)
                {
                    ref var e = ref g.Entities[line];
                    Vec2 a = g.Points[e.Start];
                    var r = _snapEngine.Find(g, a + new Vec2(SnapTol * 0.3, SnapTol * 0.2), SnapTol, LayerVisible);
                    log.Add($"捕捉：{r.Name} 偏差 {Vec2.Distance(r.Point, a):E2}");
                }

                // 查找文字、块统计
                log.Add($"文字索引 {space.Texts.Count} 条；示例：{string.Join(" | ", space.Texts.Take(5).Select(t => t.Text))}");
                if (space.Texts.Count > 0)
                {
                    string q = space.Texts[space.Texts.Count / 2].Text;
                    if (q.Length > 4) q = q.Substring(0, 4);
                    SearchBox.Text = q;
                    Search_Click(null, null);
                    log.Add($"查找「{q}」：{SearchInfo.Text}");
                    if (SearchList.Items.Count > 0) SearchList.SelectedIndex = 0;
                }
                log.Add("块统计前 5：" + string.Join("，", _scene.BlockCounts.Take(5).Select(b => $"{b.Name}×{b.Total}")));

                Redraw();
                await Task.Delay(500);
                var job = new ExportJob { Path = Path.Combine(outDir, "selftest-view.png"), Width = _view.WidthPx, Height = _view.HeightPx };
                RequestOffscreen(job);
                t0 = DateTime.Now;
                while (job.Result == null && job.Error == null && (DateTime.Now - t0).TotalSeconds < 20) await Task.Delay(100);
                await Task.Delay(500);
                log.Add(File.Exists(job.Path) ? "导出图片 OK " + job.Path : "导出图片失败 " + job.Error);

                // 布局切换
                if (_scene.Spaces.Count > 1)
                {
                    ((System.Windows.Controls.RadioButton)SpaceTabs.Children[1]).IsChecked = true;
                    await Task.Delay(800);
                    var job2 = new ExportJob { Path = Path.Combine(outDir, "selftest-layout.png"), Width = _view.WidthPx, Height = _view.HeightPx };
                    RequestOffscreen(job2);
                    t0 = DateTime.Now;
                    while (job2.Result == null && job2.Error == null && (DateTime.Now - t0).TotalSeconds < 20) await Task.Delay(100);
                    await Task.Delay(500);
                    log.Add($"布局「{_scene.Spaces[1].Name}」视口 {_scene.Spaces[1].Viewports.Count} 个，导出 " + (File.Exists(job2.Path) ? "OK" : "失败"));
                    ((System.Windows.Controls.RadioButton)SpaceTabs.Children[0]).IsChecked = true;
                }
                await Task.Delay(300);

                // 缓存与标签页：关掉再打开同一张图，应从缓存载入且内容一致
                // 线性测量方向：光标稍微移出两点范围就应得到对应方向（旧算法这两个都判错）
                bool h1 = MeasureCalc.LinearIsHorizontal(new Vec2(0, 0), new Vec2(1000, 100), new Vec2(800, 130));
                bool h2 = MeasureCalc.LinearIsHorizontal(new Vec2(0, 0), new Vec2(1000, 100), new Vec2(1030, 60));
                bool linearOk = h1 && !h2;
                log.Add($"线性方向：上方稍移出 → {(h1 ? "水平" : "垂直")}，右侧稍移出 → {(h2 ? "水平" : "垂直")}" + (linearOk ? "" : "（错误）"));
                // 距离测量拉出尺寸线：第三点决定尺寸线位置，数值仍是两点距离
                {
                    Vec2 da0 = P(0.2, 0.62), db0 = P(0.45, 0.62);
                    Tool(ToolKind.MeasureDistance, da0, db0, P(0.3, 0.7));
                    var dm = _markups.Items.Last();
                    var outl = MarkupGeometry.Outlines(dm)[0].pts;
                    double off = outl.Count >= 4 ? Math.Abs(outl[1].Y - da0.Y) : 0;
                    bool distOk = dm.PointCount == 3 && off > 0 && MeasureCalc.Label(dm, _markups.Measure) == _markups.Measure.FormatLength(Vec2.Distance(da0, db0));
                    log.Add($"距离拉出尺寸线：{MeasureCalc.Label(dm, _markups.Measure)}，尺寸线偏移 {off:F0}" + (distOk ? "" : "（错误）"));
                    linearOk &= distOk;
                }
                // 右侧面板收起 / 展开
                SidePanel.Visibility = Visibility.Visible;
                SideCollapse_Click(null, null);
                await Task.Delay(300);
                bool collapsed = SidePanel.Visibility != Visibility.Visible && SideStrip.Visibility == Visibility.Visible;
                SideStripTab_Click(new System.Windows.Controls.Button { Tag = "1" }, null);
                await Task.Delay(300);
                bool expanded = SidePanel.Visibility == Visibility.Visible && SideStrip.Visibility != Visibility.Visible && SideTabs.SelectedIndex == 1;
                log.Add($"面板收起：{(collapsed ? "OK" : "失败")}，点「查找」展开：{(expanded ? "OK" : "失败")}");
                linearOk &= collapsed && expanded;
                SideTabs.SelectedIndex = 0;
                // 打印：白底；黑白不应有彩色像素；彩色应保留颜色；打印窗口截图
                {
                    async Task<ExportJob> Render(bool mono)
                    {
                        ExportJob res = null;
                        RenderPrintImage(PrintExtentsBox(), 1400, 990, mono, true, true, j => res = j);
                        var t1 = DateTime.Now;
                        while (res == null && (DateTime.Now - t1).TotalSeconds < 20) await Task.Delay(100);
                        return res;
                    }
                    (double white, double colored, double dark) Stats(BitmapSource b)
                    {
                        int w = b.PixelWidth, h = b.PixelHeight;
                        var px = new byte[w * h * 4];
                        b.CopyPixels(px, w * 4, 0);
                        long wh = 0, co = 0, dk = 0, n = w * h;
                        for (int i = 0; i < px.Length; i += 4)
                        {
                            int bb = px[i], gg = px[i + 1], rr = px[i + 2];
                            if (bb > 245 && gg > 245 && rr > 245) wh++;
                            if (Math.Max(rr, Math.Max(gg, bb)) - Math.Min(rr, Math.Min(gg, bb)) > 40) co++;
                            if (rr + gg + bb < 200) dk++;
                        }
                        return (wh / (double)n, co / (double)n, dk / (double)n);
                    }
                    void Save(BitmapSource b, string name)
                    {
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b));
                        using var fs = File.Create(Path.Combine(outDir, name));
                        enc.Save(fs);
                    }
                    var jm = await Render(true);
                    var jc = await Render(false);
                    bool printOk = jm?.Result != null && jc?.Result != null;
                    if (printOk)
                    {
                        Save(jm.Result, "print-mono.png");
                        Save(jc.Result, "print-color.png");
                        var sm = Stats(jm.Result);
                        var sc = Stats(jc.Result);
                        log.Add($"打印出图：黑白 白底 {sm.white:P0} 彩色像素 {sm.colored:P2} 深色 {sm.dark:P1}；彩色 白底 {sc.white:P0} 彩色像素 {sc.colored:P2}");
                        printOk = sm.white > 0.5 && sm.colored < 0.0005 && sm.dark > 0.001 && sc.white > 0.5 && sc.colored > sm.colored;
                        // 屏幕背景没被改掉
                        printOk &= !_renderer.Settings.IsLightBackground || _settings.Background == 0xFFFFFF;
                    }
                    // 线宽：有粗线的图纸，打开线宽后墨量应增加
                    {
                        var ranges = _renderer.ActiveSpace.Lines.Ranges;
                        var weights = ranges.Where(r => r.Weight > 25).GroupBy(r => r.Weight).OrderBy(g => g.Key).Select(g => $"{g.Key / 100.0:0.##}mm×{g.Sum(x => x.Count) / 2}").ToList();
                        ExportJob a = null, b = null;
                        var t2 = DateTime.Now;
                        RenderPrintImage(PrintExtentsBox(), 1400, 990, true, false, true, j => a = j, 0);
                        while (a == null && (DateTime.Now - t2).TotalSeconds < 20) await Task.Delay(100);
                        RenderPrintImage(PrintExtentsBox(), 1400, 990, true, false, true, j => b = j, 20);
                        while (b == null && (DateTime.Now - t2).TotalSeconds < 40) await Task.Delay(100);
                        if (a?.Result != null && b?.Result != null)
                        {
                            Save(b.Result, "print-lineweight.png");
                            double da = Stats(a.Result).dark, db = Stats(b.Result).dark;
                            log.Add($"线宽着色器 {(_renderer.WideAvailable ? "可用" : "不可用：" + CadViewer.Render.SceneRenderer.WideError)}；线宽：粗线 {(weights.Count == 0 ? "无" : string.Join("，", weights))}；墨量 关 {da:P3} → 开 {db:P3}");
                            if (weights.Count > 0 && !(db > da)) { log.Add("FAIL 打开线宽后没有变粗"); printOk = false; }
                        }
                    }                    Print_Click(null, null);
                    await Task.Delay(3000);
                    var pw = _printWindow;
                    if (pw != null && pw.Content is FrameworkElement pc)
                    {
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)pc.ActualWidth, (int)pc.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(pc);
                        Save(rtb, "print-window.png");
                        log.Add("打印窗口已打开，截图 print-window.png");
                        pw.Close();
                    }
                    else
                    {
                        log.Add("打印窗口没有打开");
                        printOk = false;
                    }
                    if (!printOk) log.Add("FAIL 打印出图检查未通过");
                    linearOk &= printOk;

                    // 帮助：使用说明和关于窗口能正常创建，截图后关闭
                    bool helpOk = true;
                    foreach (var (win, png) in new (Window, string)[] { (new HelpWindow("快捷键") { Owner = this }, "help-window.png"), (new AboutWindow { Owner = this }, "about-window.png") })
                    {
                        win.Show();
                        await Task.Delay(800);
                        if (win.Content is FrameworkElement hc && hc.ActualWidth > 0)
                        {
                            // 整个窗口一起渲染，带上背景色；内容的外边距也在里面
                            var rb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)win.ActualWidth, (int)win.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                            rb.Render(win);
                            Save(rb, png);
                            log.Add($"{win.Title}：{(int)hc.ActualWidth}×{(int)hc.ActualHeight}，截图 {png}");
                        }
                        else helpOk = false;
                        win.Close();
                    }
                    log.Add($"软件信息：{AppInfo.Name} {AppInfo.Version}，作者 {AppInfo.Author}，反馈 {AppInfo.FeedbackUrl}");
                    if (!helpOk) log.Add("FAIL 帮助窗口没有正常显示");
                    linearOk &= helpOk;
                }
                bool ok = await SelfTestCacheAndTabs(file, outDir, log);
                if (_keepAfterSelfTest) { ZoomExtents(); SideCollapse_Click(null, null); }
                log.Add(ok && pickAreaOk && linearOk && layerOffTextOk ? "PASS" : "FAIL 缓存/标签页/点选面积/点选关层检查未通过");
            }
            catch (Exception ex)
            {
                log.Add("FAIL " + ex);
            }
            finally
            {
                File.WriteAllLines(Path.Combine(outDir, "selftest.txt"), log);
                await Task.Delay(1500);
                if (!_keepAfterSelfTest) Close();
            }
        }

        /// <summary>场景特征，用来比较缓存载入的场景和原始场景</summary>
        private static string SceneSignature(DrawingScene s)
        {
            var parts = new List<string>
            {
                "实体 " + s.EntityCount,
                "图层 " + s.Layers.Count,
                "布局 " + s.Spaces.Count,
                "块 " + s.BlockCounts.Sum(b => b.Total),
            };
            foreach (var sp in s.Spaces.Where(x => x.IsBuilt))
            {
                parts.Add($"[{sp.Name} 捕捉{sp.Snap?.Entities.Count ?? 0} 文字{sp.Texts.Count} 范围{sp.ViewExtents.Width:F0}x{sp.ViewExtents.Height:F0}]");
            }
            return string.Join(" ", parts);
        }

        private async Task<string> SelfTestExport(string path)
        {
            var job = new ExportJob { Path = path, Width = _view.WidthPx, Height = _view.HeightPx };
            RequestOffscreen(job);
            var t0 = DateTime.Now;
            while (job.Result == null && job.Error == null && (DateTime.Now - t0).TotalSeconds < 20) await Task.Delay(100);
            await Task.Delay(300);
            return File.Exists(path) ? null : (job.Error ?? "超时");
        }

        /// <summary>两张同尺寸 PNG 中不同像素的比例</summary>
        private static double PixelDiff(string a, string b)
        {
            static byte[] Load(string p, out int w, out int h)
            {
                using var fs = File.OpenRead(p);
                var src = new System.Windows.Media.Imaging.FormatConvertedBitmap(
                    System.Windows.Media.Imaging.BitmapFrame.Create(fs, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad),
                    System.Windows.Media.PixelFormats.Bgra32, null, 0);
                w = src.PixelWidth;
                h = src.PixelHeight;
                var buf = new byte[w * h * 4];
                src.CopyPixels(buf, w * 4, 0);
                return buf;
            }
            var pa = Load(a, out int wa, out int ha);
            var pb = Load(b, out int wb, out int hb);
            if (wa != wb || ha != hb) return 1;
            long diff = 0;
            for (int i = 0; i < pa.Length; i += 4)
            {
                if (Math.Abs(pa[i] - pb[i]) > 8 || Math.Abs(pa[i + 1] - pb[i + 1]) > 8 || Math.Abs(pa[i + 2] - pb[i + 2]) > 8) diff++;
            }
            return diff / (double)(wa * ha);
        }

        private async Task<bool> SelfTestCacheAndTabs(string file, string outDir, List<string> log)
        {
            bool ok = true;
            var first = _doc;
            string sig1 = SceneSignature(_scene);

            // 等后台缓存写完（有外部参照的图在外部参照加载完成后才写）
            string cacheFile = SceneCache.PathFor(file);
            var t0 = DateTime.Now;
            while ((!File.Exists(cacheFile) || File.GetLastWriteTime(cacheFile) < _selfTestStart) && (DateTime.Now - t0).TotalSeconds < 120) await Task.Delay(200);
            if (!File.Exists(cacheFile) || File.GetLastWriteTime(cacheFile) < _selfTestStart)
            {
                log.Add("FAIL 缓存文件没有生成");
                return false;
            }
            log.Add($"缓存文件 {new FileInfo(cacheFile).Length / 1024.0 / 1024.0:F1} MB");

            // 原始场景全图截图（布局都构建后签名才完整）
            if (_renderer.ActiveSpaceIndex != 0) SwitchSpace(0, true);
            // 去掉只属于本次会话的高亮，保证两张截图可比
            _selected = null;
            _searchMark = null;
            _blockMarks = null;
            for (int i = 1; i < _scene.Spaces.Count; i++) _scene.EnsureBuilt(_scene.Spaces[i]);
            ZoomExtents();
            Redraw();
            await Task.Delay(400);
            string pngA = Path.Combine(outDir, "selftest-cache-a.png");
            string err = await SelfTestExport(pngA);
            if (err != null) log.Add("FAIL 导出原始截图：" + err);
            sig1 = SceneSignature(_scene);

            // 第二个标签：同目录另一张图
            var sibling = Directory.EnumerateFiles(Path.GetDirectoryName(file), "*.dwg")
                .FirstOrDefault(f => !string.Equals(f, file, StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length < 20 * 1024 * 1024);
            if (sibling != null)
            {
                OpenFile(sibling);
                t0 = DateTime.Now;
                while ((_docs.Count < 2 || ReferenceEquals(_doc, first) || _scene == null) && (DateTime.Now - t0).TotalSeconds < 120) await Task.Delay(100);
                await Task.Delay(600);
                bool two = _docs.Count == 2 && DocTabs.Children.Count == 3;
                log.Add($"标签页：打开第二张「{Path.GetFileName(sibling)}」后 {_docs.Count} 个标签" + (two ? "" : "（异常）"));
                ok &= two;
                ActivateDoc(first);
                await Task.Delay(300);
                bool back = ReferenceEquals(_doc, first) && _scene == first.Scene;
                log.Add("标签页：切回第一张 " + (back ? "OK" : "失败"));
                ok &= back;
            }

            // 关闭后重新打开，应走缓存
            CloseDoc(first);
            await Task.Delay(300);
            int docsAfterClose = _docs.Count;
            OpenFile(file);
            t0 = DateTime.Now;
            while ((_scene == null || !string.Equals(_path, file, StringComparison.OrdinalIgnoreCase) || _uploadMs < 0) && (DateTime.Now - t0).TotalSeconds < 120) await Task.Delay(50);
            await Task.Delay(600);
            log.Add($"关闭后标签数 {docsAfterClose}，重新打开后 {_docs.Count}");
            if (!_scene.FromCache)
            {
                log.Add("FAIL 第二次打开没有走缓存");
                return false;
            }
            log.Add($"缓存打开：载入 {_scene.CacheLoadMilliseconds:F0} ms 显示 {_uploadMs:F0} ms，从点击打开到出图 {_firstShownMs + _uploadMs:F0} ms");
            for (int i = 1; i < _scene.Spaces.Count; i++) _scene.EnsureBuilt(_scene.Spaces[i]);
            string sig2 = SceneSignature(_scene);
            bool same = sig1 == sig2;
            log.Add("缓存内容一致：" + (same ? "OK " + sig2 : $"不一致\n  原始 {sig1}\n  缓存 {sig2}"));
            ok &= same;

            ZoomExtents();
            Redraw();
            await Task.Delay(400);
            string pngB = Path.Combine(outDir, "selftest-cache-b.png");
            err = await SelfTestExport(pngB);
            if (err != null || !File.Exists(pngA))
            {
                log.Add("FAIL 导出缓存截图：" + err);
                ok = false;
            }
            else
            {
                double d = PixelDiff(pngA, pngB);
                log.Add($"缓存截图与原始截图差异像素 {d:P3}");
                ok &= d < 0.001;
            }

            // 缓存场景上的捕捉
            var g = _renderer.ActiveSpace.Snap;
            t0 = DateTime.Now;
            await Task.Delay(500);
            int line = -1;
            for (int i = 0; i < g.Entities.Count && line < 0; i++)
            {
                if (g.Entities[i].Kind == SnapKind.Polyline && g.Entities[i].Count == 2 && g.Entities[i].Length > 0) line = i;
            }
            if (line >= 0)
            {
                Vec2 a = g.Points[g.Entities[line].Start];
                var r = _snapEngine.Find(g, a + new Vec2(SnapTol * 0.3, SnapTol * 0.2), SnapTol, LayerVisible);
                double dev = Vec2.Distance(r.Point, a);
                log.Add($"缓存场景捕捉：{r.Name} 偏差 {dev:E2}");
                ok &= r.Name != null && dev < SnapTol;
            }
            return ok;
        }

        private DateTime _selfTestStart = DateTime.Now;

        private bool _keepAfterSelfTest;

        public void KeepAfterSelfTest() => _keepAfterSelfTest = true;
    }
}

