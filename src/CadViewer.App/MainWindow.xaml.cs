using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CadViewer.Core;
using CadViewer.Core.Markup;
using CadViewer.Core.Scene;
using CadViewer.Core.Text;
using CadViewer.Render;
using Microsoft.Win32;
using OpenTK.Windowing.Common;
using OpenTK.Wpf;

namespace CadViewer.App
{
    /// <summary>主窗口：文件、视图、图层、布局</summary>
    public partial class MainWindow : Window
    {
        private readonly AppSettings _settings = AppSettings.Load();
        private readonly OverlayGeometry _overlay = new OverlayGeometry();
        private readonly List<LayerItem> _layerItems = new List<LayerItem>();
        private int _loadToken;

        // ---- 多标签：每个打开的图纸一个会话，下面这些属性都指向当前标签
        private readonly List<DocSession> _docs = new List<DocSession>();
        private readonly RenderSettings _renderSettings = new RenderSettings();
        private readonly List<SceneRenderer> _pendingDispose = new List<SceneRenderer>();
        private DocSession _doc;

        private SceneRenderer _renderer => _doc.Renderer;
        private DrawingScene _scene { get => _doc.Scene; set => _doc.Scene = value; }
        private string _path { get => _doc.Path; set => _doc.Path = value; }
        private MarkupDocument _markups { get => _doc.Markups; set => _doc.Markups = value; }
        private Dictionary<int, ViewState> _views => _doc.Views;
        private ViewState _view { get => _doc.View; set => _doc.View = value; }
        private List<List<MarkupItem>> _undo => _doc.Undo;
        private List<List<MarkupItem>> _redo => _doc.Redo;
        private double _uploadMs { get => _doc.UploadMs; set => _doc.UploadMs = value; }
        private double _firstShownMs { get => _doc.FirstShownMs; set => _doc.FirstShownMs = value; }
        private Stopwatch _openWatch { get => _doc.OpenWatch; set => _doc.OpenWatch = value; }

        private DocSession NewSession()
        {
            var s = new DocSession();
            s.Renderer.Settings = _renderSettings;
            return s;
        }

        public MainWindow()
        {
            _doc = NewSession();
            InitializeComponent();
            foreach (var d in _settings.FontDirectories) FontManager.Default.AddDirectory(d);
            _renderSettings.Background = _settings.Background;
            _renderSettings.ShowLineWeight = _settings.ShowLineWeight;
            SnapToggle.IsChecked = _settings.Snap;
            // 窗口不超过屏幕工作区（扣除任务栏）
            var wa = SystemParameters.WorkArea;
            Width = Math.Min(_settings.WindowWidth, wa.Width * 0.96);
            Height = Math.Min(_settings.WindowHeight, wa.Height * 0.96);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (_settings.Maximized) WindowState = System.Windows.WindowState.Maximized;
            // 欢迎页不显示空的图层面板，打开图纸后按设置显示
            SidePanel.Visibility = Visibility.Collapsed;
            SetRibbonCollapsed(_settings.RibbonCollapsed);
            LineWeightToggle.IsChecked = LineWeightStatus.IsChecked = _settings.ShowLineWeight;
            SidePanel.IsVisibleChanged += (s, e) => Dispatcher.BeginInvoke(new Action(UpdateSideStrip));
            RefreshAssociationPath();
            UpdateCommandPrompt(null);

            var gs = new GLWpfControlSettings
            {
                MajorVersion = 3,
                MinorVersion = 3,
                Profile = ContextProfile.Core,
                Samples = 4,
                RenderContinuously = false,
            };
            Gl.Start(gs);
            Gl.Render += Gl_Render;

            StyleHost1.Content = BuildStylePanel();
            StyleHost2.Content = BuildStylePanel();
            RefreshRecent();
            UpdateScaleText();

            // 后台预热字体索引，首次打开图纸更快
            Task.Run(() =>
            {
                try
                {
                    FontManager.Default.GetShx("simplex.shx");
                    _ = FontManager.Default.CjkFallback;
                    _ = FontManager.Default.TrueTypeFallback;
                    FontManager.Default.GetTrueType("Microsoft YaHei");
                }
                catch (Exception)
                {
                }
            });
        }

        // ------------------------------------------------------------------ 打开文件

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Filter = "CAD 图纸 (*.dwg;*.dxf)|*.dwg;*.dxf|DWG 图纸 (*.dwg)|*.dwg|DXF 图纸 (*.dxf)|*.dxf|所有文件 (*.*)|*.*",
                Title = "打开图纸",
            };
            if (_path != null) dlg.InitialDirectory = Path.GetDirectoryName(_path);
            if (dlg.ShowDialog(this) == true) OpenFile(dlg.FileName);
        }

        public sealed class LoadResult
        {
            public DrawingScene Scene;
            public ACadSharp.CadDocument Doc;
            public Func<string, ACadSharp.CadDocument> XrefReader;
        }

        /// <summary>读图并构建场景（后台线程）。优先用本地缓存；有外部参照时先构建主图，外部参照之后在后台补上</summary>
        public static LoadResult LoadDrawing(string path)
        {
            var cached = SceneCache.TryLoad(path);
            if (cached != null) return new LoadResult { Scene = cached };
            var sw = Stopwatch.StartNew();
            var doc = DrawingLoader.ReadDocument(path);
            double readMs = sw.Elapsed.TotalMilliseconds;
            bool hasXrefs = DrawingLoader.HasXrefs(doc);
            var res = new LoadResult { Doc = doc };
            if (hasXrefs) res.XrefReader = DrawingLoader.PrefetchXrefs(doc, path);
            res.Scene = DrawingLoader.Build(doc, path, new SceneBuildOptions { LoadXrefs = !hasXrefs }, readMs);
            if (!hasXrefs) SceneCache.SaveInBackground(res.Scene, path, doc);
            return res;
        }

        /// <param name="replace">非空时新图纸放在这个标签的位置并关闭它（同目录翻页用）</param>
        public async void OpenFile(string path, DocSession replace = null)
        {
            if (!File.Exists(path))
            {
                MessageBox.Show(this, "文件不存在：\n" + path, "打开图纸", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            // 已经打开的图纸直接切换过去
            var existing = _docs.FirstOrDefault(d => string.Equals(Path.GetFullPath(d.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                ActivateDoc(existing);
                return;
            }
            CancelTool();
            int token = ++_loadToken;
            var session = NewSession();
            session.Path = path;
            session.OpenWatch = Stopwatch.StartNew();
            LoadingText.Text = "正在打开 " + Path.GetFileName(path) + " …";
            LoadingPanel.Visibility = Visibility.Visible;
            StatusText.Text = "正在读取…";
            DrawingScene scene;
            ACadSharp.CadDocument doc = null;
            Func<string, ACadSharp.CadDocument> xrefReader = null;
            try
            {
                // 程序启动时已经开始读的图纸直接接着用（读图和窗口初始化同时进行）
                var task = App.TakePrestartedLoad(path) ?? Task.Run(() => LoadDrawing(path));
                var res = await task;
                scene = res.Scene;
                doc = res.Doc;
                xrefReader = res.XrefReader;
            }
            catch (Exception ex)
            {
                if (token != _loadToken) return;
                LoadingPanel.Visibility = Visibility.Collapsed;
                App.LogError(ex);
                MessageBox.Show(this, "无法打开图纸：\n" + ex.Message, "打开图纸", MessageBoxButton.OK, MessageBoxImage.Warning);
                StatusText.Text = "打开失败";
                return;
            }
            if (token != _loadToken) return;
            LoadingPanel.Visibility = Visibility.Collapsed;

            session.Scene = scene;
            session.FromCache = scene.FromCache;
            session.FirstShownMs = session.OpenWatch.Elapsed.TotalMilliseconds;
            session.Renderer.SetScene(scene);
            session.Markups = MarkupStore.Load(path);
            if (session.Markups.Measure.UnitToMm == 1 && session.Markups.Items.Count == 0)
            {
                session.Markups.Measure.UnitToMm = UnitToMm(scene.InsUnits);
            }
            int slot = replace != null ? _docs.IndexOf(replace) : -1;
            if (slot >= 0)
            {
                _docs.Insert(slot + 1, session);
                CloseDoc(replace, activateNext: false);
            }
            else
            {
                _docs.Add(session);
            }
            _settings.AddRecent(path);
            _settings.Save();
            RefreshRecent();
            ActivateDoc(session);

            if (xrefReader != null)
            {
                await LoadXrefsInBackground(session, doc, path, scene, xrefReader);
            }
        }

        /// <summary>切换到某个标签页，重建与图纸相关的界面</summary>
        private void ActivateDoc(DocSession session)
        {
            if (session == null) return;
            if (!ReferenceEquals(_doc, session)) CancelTool();
            _doc = session;
            bool has = session.Scene != null;
            WelcomePanel.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            // 没有图纸时不显示空的图层面板
            SidePanel.Visibility = has && _settings.SidePanel && !_cleanScreen ? Visibility.Visible : Visibility.Collapsed;
            NavBar.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            UpdateSideStrip();
            // 面板显隐会改变绘图区大小，先完成布局再按新尺寸定位图纸
            UpdateLayout();
            Title = has ? session.Title + " - CAD 快速看图" : "CAD 快速看图";
            SearchList.ItemsSource = null;
            SearchInfo.Text = string.Empty;
            BuildDocTabs();
            if (has)
            {
                int space = session.Renderer.ActiveSpaceIndex;
                BuildSpaceTabs(space);
                BuildLayerList();
                SwitchSpace(space, true);
                RefreshMarkupList();
                RefreshBlockList();
                ShowWarnings(session.Scene);
                StatusText.Text = session.Status ?? string.Empty;
            }
            else
            {
                SpaceTabs.Children.Clear();
                LayerList.ItemsSource = null;
                RefreshMarkupList();
                RefreshBlockList();
                WarnBar.Visibility = Visibility.Collapsed;
                StatusText.Text = string.Empty;
            }
            UpdateScaleText();
            Redraw();
            Gl.Focus();
        }

        /// <summary>关闭标签页（批注已自动保存）</summary>
        private void CloseDoc(DocSession session, bool activateNext = true)
        {
            int i = _docs.IndexOf(session);
            if (i < 0) return;
            if (session.Markups != null)
            {
                try { MarkupStore.Save(session.Markups); }
                catch (Exception ex) { App.LogError(ex); }
            }
            _docs.RemoveAt(i);
            // GPU 资源在渲染回调里释放（需要 OpenGL 上下文）
            _pendingDispose.Add(session.Renderer);
            session.Scene = null;
            if (!activateNext)
            {
                // 调用方马上会激活别的标签
            }
            else if (ReferenceEquals(_doc, session))
            {
                var next = _docs.Count == 0 ? NewSession() : _docs[Math.Min(i, _docs.Count - 1)];
                ActivateDoc(next);
            }
            else
            {
                BuildDocTabs();
            }
            Gl.InvalidateVisual();
        }

        /// <summary>后台构建包含外部参照的完整场景，完成后替换（保留视图和图层开关）</summary>
        private async Task LoadXrefsInBackground(DocSession session, ACadSharp.CadDocument doc, string path, DrawingScene first, Func<string, ACadSharp.CadDocument> reader)
        {
            session.XrefLoading = true;
            DrawingScene full;
            try
            {
                full = await Task.Run(() =>
                {
                    var s = DrawingLoader.Build(doc, path, new SceneBuildOptions { XrefReader = reader }, first.ReadMilliseconds);
                    SceneCache.SaveInBackground(s, path, doc);
                    return s;
                });
            }
            catch (Exception ex)
            {
                App.LogError(ex);
                session.XrefLoading = false;
                session.Status = "外部参照加载失败：" + ex.Message;
                if (ReferenceEquals(_doc, session)) StatusText.Text = session.Status;
                return;
            }
            session.XrefLoading = false;
            if (!_docs.Contains(session) || !ReferenceEquals(session.Scene, first)) return;

            // 保留用户改过的图层开关
            var vis = first.Layers.ToDictionary(l => l.Name, l => l.Visible, StringComparer.OrdinalIgnoreCase);
            foreach (var l in full.Layers)
            {
                if (vis.TryGetValue(l.Name, out bool v)) l.Visible = v;
            }
            int space = session.Renderer.ActiveSpaceIndex;
            session.Scene = full;
            session.Renderer.SetScene(full);
            if (space < full.Spaces.Count)
            {
                full.EnsureBuilt(full.Spaces[space]);
                session.Renderer.ActiveSpaceIndex = space;
            }
            session.Status = $"外部参照已加载（构建 {full.BuildMilliseconds:F0} ms）";
            if (ReferenceEquals(_doc, session))
            {
                BuildLayerList();
                RefreshBlockList();
                ShowWarnings(full);
                StatusText.Text = session.Status;
                Redraw();
            }
        }

        /// <summary>当前标签的外部参照是否还在后台加载</summary>
        public bool XrefLoading => _doc.XrefLoading;

        // ------------------------------------------------------------------ 标签栏

        private void BuildDocTabs()
        {
            DocTabs.Children.Clear();
            foreach (var d in _docs)
            {
                var session = d;
                bool active = ReferenceEquals(d, _doc);
                var name = new TextBlock { Text = d.Title, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis };
                var close = new Button { Style = (Style)FindResource("TabClose"), ToolTip = "关闭 (Ctrl+W)" };
                close.Click += (s, e) => CloseDoc(session);
                var panel = new StackPanel { Orientation = Orientation.Horizontal };
                panel.Children.Add(name);
                panel.Children.Add(close);
                var tab = new Border
                {
                    Style = (Style)FindResource(active ? "DocTabActive" : "DocTab"),
                    Child = panel,
                    ToolTip = d.Path,
                };
                tab.MouseLeftButtonDown += (s, e) => ActivateDoc(session);
                tab.MouseUp += (s, e) =>
                {
                    if (e.ChangedButton == MouseButton.Middle) CloseDoc(session);
                };
                DocTabs.Children.Add(tab);
            }
            var add = new Button { Style = (Style)FindResource("TabAdd"), ToolTip = "打开图纸 (Ctrl+O)" };
            add.Click += Open_Click;
            DocTabs.Children.Add(add);
            DocTabBar.Visibility = _docs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static double UnitToMm(int insUnits) => insUnits switch
        {
            1 => 25.4,
            2 => 304.8,
            4 => 1,
            5 => 10,
            6 => 1000,
            7 => 1e6,
            14 => 100,
            _ => 1,
        };

        private void ShowWarnings(DrawingScene scene)
        {
            var msgs = new List<string>();
            int tch = scene.UnsupportedObjects.Where(k => k.Key.StartsWith("TCH_", StringComparison.OrdinalIgnoreCase)).Sum(k => k.Value);
            if (tch > 0)
            {
                msgs.Add($"本图含 {tch:N0} 个天正自定义对象（墙体、门窗、天正标注等），图中没有保存它们的显示图形，暂时无法显示。可在天正中用「图形导出」另存为 T3 格式后查看。");
            }
            int other = scene.UnsupportedObjects.Where(k => !k.Key.StartsWith("TCH_", StringComparison.OrdinalIgnoreCase)).Sum(k => k.Value);
            if (other > 0 && tch == 0)
            {
                msgs.Add($"有 {other:N0} 个自定义对象没有代理图形，未显示（{string.Join("、", scene.UnsupportedObjects.Keys.Take(4))}）。");
            }
            if (scene.MissingXrefs.Count > 0)
            {
                msgs.Add("找不到外部参照：" + string.Join("、", scene.MissingXrefs.Select(Path.GetFileName).Take(5)));
            }
            if (msgs.Count > 0)
            {
                WarnText.Text = string.Join("\n", msgs);
                WarnBar.Visibility = Visibility.Visible;
            }
            else
            {
                WarnBar.Visibility = Visibility.Collapsed;
            }
        }

        private void WarnClose_Click(object sender, RoutedEventArgs e) => WarnBar.Visibility = Visibility.Collapsed;

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                OpenFile(files[0]);
            }
        }

        private void RefreshRecent()
        {
            RecentList.ItemsSource = _settings.RecentFiles.Where(File.Exists).Take(6).Select(p => new RecentItem { Path = p }).ToList();
        }

        private void RecentItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is string p) OpenFile(p);
        }

        private void Recent_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();
            foreach (var p in _settings.RecentFiles.Where(File.Exists).Take(15))
            {
                var mi = new MenuItem { Header = Path.GetFileName(p), ToolTip = p, Tag = p };
                mi.Click += (s, a) => OpenFile((string)((MenuItem)s).Tag);
                menu.Items.Add(mi);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "（无）", IsEnabled = false });
            menu.PlacementTarget = RecentButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void PrevFile_Click(object sender, RoutedEventArgs e) => OpenSibling(-1);
        private void NextFile_Click(object sender, RoutedEventArgs e) => OpenSibling(1);

        private void OpenSibling(int dir)
        {
            if (_path == null) return;
            var files = Directory.EnumerateFiles(Path.GetDirectoryName(_path))
                .Where(f => f.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();
            int i = files.FindIndex(f => string.Equals(f, _path, StringComparison.OrdinalIgnoreCase));
            if (i < 0 || files.Count < 2) return;
            int j = (i + dir + files.Count) % files.Count;
            // 翻页浏览时替换当前标签，避免标签越开越多
            OpenFile(files[j], _docs.Contains(_doc) ? _doc : null);
        }

        // ------------------------------------------------------------------ 布局（空间）

        private bool _buildingSpaceTabs;

        private void BuildSpaceTabs(int selected = 0)
        {
            _buildingSpaceTabs = true;
            SpaceTabs.Children.Clear();
            for (int i = 0; i < _scene.Spaces.Count; i++)
            {
                var s = _scene.Spaces[i];
                var rb = new RadioButton { Content = s.Name, Style = (Style)FindResource("SpaceTab"), Tag = i };
                rb.Checked += (o, a) =>
                {
                    if (!_buildingSpaceTabs) SwitchSpace((int)((RadioButton)o).Tag, false);
                };
                SpaceTabs.Children.Add(rb);
            }
            if (selected >= 0 && selected < SpaceTabs.Children.Count) ((RadioButton)SpaceTabs.Children[selected]).IsChecked = true;
            _buildingSpaceTabs = false;
        }

        private string CurrentSpaceName => _renderer.ActiveSpace?.Name ?? "模型";

        private void SwitchSpace(int index, bool force)
        {
            if (_scene == null || index < 0 || index >= _scene.Spaces.Count) return;
            if (!force && index == _renderer.ActiveSpaceIndex && _views.ContainsKey(index)) return;
            CancelTool();
            var target = _scene.Spaces[index];
            if (!target.IsBuilt)
            {
                // 布局首次打开时才构建
                var old = Cursor;
                Cursor = System.Windows.Input.Cursors.Wait;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int layersBefore = _scene.Layers.Count;
                _scene.EnsureBuilt(target);
                Cursor = old;
                StatusText.Text = $"布局「{target.Name}」构建 {sw.Elapsed.TotalMilliseconds:F0} ms";
                if (_scene.Layers.Count != layersBefore) BuildLayerList();
            }
            _renderer.ActiveSpaceIndex = index;
            if (!_views.TryGetValue(index, out var v))
            {
                v = new ViewState();
                SizeView(v);
                v.Fit(_scene.Spaces[index].ViewExtents);
                _views[index] = v;
            }
            _view = v;
            SizeView(_view);
            _selected = null;
            RefreshMarkupList();
            Redraw();
        }

        // ------------------------------------------------------------------ 图层

        private void BuildLayerList()
        {
            _layerItems.Clear();
            foreach (var l in _scene.Layers.Where(l => l.PrimitiveCount > 0 || l.Name == "0").OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                _layerItems.Add(new LayerItem(l));
            }
            ApplyLayerFilter();
        }

        private void ApplyLayerFilter()
        {
            string f = LayerFilter.Text?.Trim() ?? string.Empty;
            LayerList.ItemsSource = f.Length == 0 ? _layerItems : _layerItems.Where(l => l.Name.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void LayerFilter_TextChanged(object sender, TextChangedEventArgs e) => ApplyLayerFilter();

        private void LayerCheck_Click(object sender, RoutedEventArgs e) => Redraw();

        private IEnumerable<LayerItem> FilteredLayers => (LayerList.ItemsSource as IEnumerable<LayerItem>) ?? _layerItems;

        private void LayersAllOn_Click(object sender, RoutedEventArgs e)
        {
            foreach (var l in FilteredLayers) l.Visible = true;
            Redraw();
        }

        private void LayersAllOff_Click(object sender, RoutedEventArgs e)
        {
            foreach (var l in FilteredLayers) l.Visible = false;
            Redraw();
        }

        private void LayersInvert_Click(object sender, RoutedEventArgs e)
        {
            foreach (var l in FilteredLayers) l.Visible = !l.Visible;
            Redraw();
        }

        private void LayersReset_Click(object sender, RoutedEventArgs e)
        {
            foreach (var l in _layerItems) l.Visible = l.Layer.InitiallyOn;
            Redraw();
        }

        private bool LayerVisible(int layer)
        {
            var layers = _scene?.Layers;
            return layers == null || layer < 0 || layer >= layers.Count || layers[layer].Visible;
        }

        private void HideLayer(int layer)
        {
            if (_scene == null || layer < 0 || layer >= _scene.Layers.Count) return;
            _scene.Layers[layer].Visible = false;
            foreach (var li in _layerItems)
            {
                if (li.Layer.Index == layer) li.Refresh();
            }
            StatusText.Text = "已关闭图层：" + _scene.Layers[layer].Name + "（可在图层面板中重新打开）";
            Redraw();
        }

        private void TogglePanel_Click(object sender, RoutedEventArgs e)
        {
            if (_scene == null) return;
            SidePanel.Visibility = SidePanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            _settings.SidePanel = SidePanel.Visibility == Visibility.Visible;
        }

        // ------------------------------------------------------------------ 显示设置

        private static readonly uint[] Backgrounds = { 0x212830, 0x000000, 0xFFFFFF, 0x4A4F57 };

        private void Background_Click(object sender, RoutedEventArgs e)
        {
            int i = Array.IndexOf(Backgrounds, _renderer.Settings.Background);
            _renderer.Settings.Background = Backgrounds[(i + 1) % Backgrounds.Length];
            _settings.Background = _renderer.Settings.Background;
            Redraw();
        }

        private void Mono_Click(object sender, RoutedEventArgs e)
        {
            _renderer.Settings.Monochrome = MonoToggle.IsChecked == true;
            Redraw();
        }

        private void SetLineWeight(bool on)
        {
            _settings.ShowLineWeight = on;
            _renderer.Settings.ShowLineWeight = on;
            LineWeightToggle.IsChecked = LineWeightStatus.IsChecked = on;
            StatusText.Text = on ? "显示线宽" : "不显示线宽";
            Redraw();
        }

        private void LineWeight_Click(object sender, RoutedEventArgs e) => SetLineWeight(LineWeightToggle.IsChecked == true);

        private void LineWeightStatus_Click(object sender, RoutedEventArgs e) => SetLineWeight(LineWeightStatus.IsChecked == true);

        private void Info_Click(object sender, RoutedEventArgs e)
        {
            if (_scene == null) return;
            var fi = new FileInfo(_path);
            string ver = DrawingLoader.PeekVersion(_path);
            string versionName = ver switch
            {
                "AC1014" => "R14",
                "AC1015" => "2000",
                "AC1018" => "2004",
                "AC1021" => "2007",
                "AC1024" => "2010",
                "AC1027" => "2013",
                "AC1032" => "2018",
                _ => ver,
            };
            var s = _renderer.ActiveSpace;
            string msg = $"文件：{_path}\n大小：{fi.Length / 1024.0:N0} KB\n版本：{ver}（AutoCAD {versionName}）\n" +
                         $"读取：{_scene.ReadMilliseconds:F0} ms，构建：{_scene.BuildMilliseconds:F0} ms\n实体数：{_scene.EntityCount:N0}，图层：{_scene.Layers.Count}，布局：{_scene.Spaces.Count - 1}\n" +
                         $"当前空间范围：{s?.Extents}\n";
            if (_scene.MissingFonts.Count > 0)
            {
                msg += "\n替换的字体：\n" + string.Join("\n", _scene.MissingFonts.Select(k => $"  {k.Key} → {k.Value}"));
            }
            if (_scene.UnsupportedObjects.Count > 0)
            {
                msg += "\n\n未显示的对象：\n" + string.Join("\n", _scene.UnsupportedObjects.OrderByDescending(k => k.Value).Take(15).Select(k => $"  {k.Key} × {k.Value}"));
            }
            MessageBox.Show(this, msg, "图纸信息", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ------------------------------------------------------------------ 关闭

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            foreach (var d in _docs)
            {
                if (d.Markups == null) continue;
                try { MarkupStore.Save(d.Markups); }
                catch (Exception ex) { App.LogError(ex); }
            }
            _settings.Maximized = WindowState == System.Windows.WindowState.Maximized;
            if (WindowState == System.Windows.WindowState.Normal)
            {
                _settings.WindowWidth = Width;
                _settings.WindowHeight = Height;
            }
            _settings.Save();
        }

        private void SaveMarkups()
        {
            if (_markups == null) return;
            try
            {
                MarkupStore.Save(_markups);
            }
            catch (Exception ex)
            {
                App.LogError(ex);
            }
        }
    }
}
