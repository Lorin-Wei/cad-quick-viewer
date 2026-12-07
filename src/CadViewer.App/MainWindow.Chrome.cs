using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace CadViewer.App
{
    /// <summary>主窗口：自绘标题栏、快速访问工具栏、功能区收起、全屏显示、命令行（仿 AutoCAD）</summary>
    public partial class MainWindow
    {
        // ------------------------------------------------------------------ 标题栏

        private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        }

        private void CloseWindow_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

        private void AppIcon_Click(object sender, RoutedEventArgs e)
        {
            var p = AppIconButton.PointToScreen(new Point(0, AppIconButton.ActualHeight));
            var dpi = VisualTreeHelper.GetDpi(this);
            SystemCommands.ShowSystemMenu(this, new Point(p.X / dpi.DpiScaleX, p.Y / dpi.DpiScaleY));
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        /// <summary>
        /// 自绘标题栏的窗口最大化时会超出屏幕一圈（系统边框宽度），内容向内缩进同样的距离；
        /// 同时切换"最大化/还原"按钮的图标。
        /// </summary>
        private void Window_StateChanged(object sender, System.EventArgs e)
        {
            bool max = WindowState == WindowState.Maximized;
            if (max)
            {
                const int SM_CXFRAME = 32, SM_CYFRAME = 33, SM_CXPADDEDBORDER = 92;
                var dpi = VisualTreeHelper.GetDpi(this);
                double x = (GetSystemMetrics(SM_CXFRAME) + GetSystemMetrics(SM_CXPADDEDBORDER)) / dpi.DpiScaleX;
                double y = (GetSystemMetrics(SM_CYFRAME) + GetSystemMetrics(SM_CXPADDEDBORDER)) / dpi.DpiScaleY;
                RootBorder.BorderThickness = new Thickness(x, y, x, y);
                RootBorder.BorderBrush = Brushes.Transparent;
            }
            else
            {
                RootBorder.BorderThickness = new Thickness(1);
                RootBorder.BorderBrush = (Brush)FindResource("FrameLine");
            }
            MaxButton.Content = max ? "\uE923" : "\uE922";
            MaxButton.ToolTip = max ? "还原" : "最大化";
        }

        /// <summary>快速访问工具栏、导航栏里切换工具的按钮（CommandParameter 为工具名）</summary>
        private void QatTool_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.CommandParameter is string name && System.Enum.TryParse<ToolKind>(name, out var t))
            {
                if (_scene == null) return;
                SetTool(t);
                Gl.Focus();
            }
        }

        // ------------------------------------------------------------------ 功能区收起、全屏显示

        private bool _ribbonCollapsed;
        private bool _cleanScreen;
        private bool _cleanSavedRibbon, _cleanSavedPanel;

        private void SetRibbonCollapsed(bool collapsed)
        {
            _ribbonCollapsed = collapsed;
            foreach (TabItem ti in Ribbon.Items)
            {
                if (ti.Content is FrameworkElement fe) fe.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            }
            RibbonToggle.Tag = FindResource(collapsed ? "I.ChevronDown" : "I.ChevronUp");
            RibbonToggle.ToolTip = collapsed ? "展开功能区" : "收起功能区（双击选项卡也可以）";
        }

        private void RibbonToggle_Click(object sender, RoutedEventArgs e)
        {
            SetRibbonCollapsed(!_ribbonCollapsed);
            _settings.RibbonCollapsed = _ribbonCollapsed;
        }

        /// <summary>双击功能区选项卡标题收起/展开；收起状态下单击选项卡自动展开</summary>
        private void Ribbon_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            var ti = FindAncestor<TabItem>(e.OriginalSource as DependencyObject);
            if (ti == null) return;
            if (e.ClickCount == 2)
            {
                SetRibbonCollapsed(!_ribbonCollapsed);
                _settings.RibbonCollapsed = _ribbonCollapsed;
                e.Handled = true;
            }
            else if (_ribbonCollapsed && ReferenceEquals(ti, Ribbon.SelectedItem))
            {
                SetRibbonCollapsed(false);
                _settings.RibbonCollapsed = false;
            }
        }

        /// <summary>标题栏里的选项卡：单击切换功能区页；功能区收起时单击会展开</summary>
        private void RibbonHeader_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && int.TryParse(rb.Tag as string, out int i))
            {
                bool same = Ribbon.SelectedIndex == i;
                _headerClickWasCollapsed = _ribbonCollapsed;
                Ribbon.SelectedIndex = i;
                if (_ribbonCollapsed && !_cleanScreen)
                {
                    SetRibbonCollapsed(false);
                    _settings.RibbonCollapsed = false;
                }
                else if (_ribbonCollapsed && _cleanScreen && same)
                {
                    SetRibbonCollapsed(false);
                }
            }
        }

        private bool _headerClickWasCollapsed;

        private void RibbonHeader_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            // 双击的第一下已经按单击处理过（收起时会先展开），按单击前的状态切换
            SetRibbonCollapsed(!_headerClickWasCollapsed);
            _settings.RibbonCollapsed = _ribbonCollapsed;
            e.Handled = true;
        }

        private static T FindAncestor<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && d is not T)
            {
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return d as T;
        }

        /// <summary>全屏显示（Ctrl+0，同 AutoCAD 的"全屏显示"）：收起功能区和右侧面板，再按一次恢复</summary>
        private void ToggleCleanScreen()
        {
            if (!_cleanScreen)
            {
                _cleanSavedRibbon = _ribbonCollapsed;
                _cleanSavedPanel = SidePanel.Visibility == Visibility.Visible;
                SetRibbonCollapsed(true);
                SidePanel.Visibility = Visibility.Collapsed;
                _cleanScreen = true;
                StatusText.Text = "全屏显示：再按 Ctrl+0 恢复";
            }
            else
            {
                SetRibbonCollapsed(_cleanSavedRibbon);
                if (_cleanSavedPanel && _scene != null) SidePanel.Visibility = Visibility.Visible;
                _cleanScreen = false;
            }
        }

        private void CleanScreen_Click(object sender, RoutedEventArgs e) => ToggleCleanScreen();

        // ------------------------------------------------------------------ 命令行

        private sealed class CadCommand
        {
            public string Name { get; init; }
            public string[] Aliases { get; init; }
            public string Pinyin { get; init; }
            public string Desc { get; init; }
            public bool NeedsDrawing { get; init; } = true;
            public System.Action Run { get; init; }
            public string Alias => Aliases.Length > 0 ? Aliases[0] : string.Empty;
        }

        private List<CadCommand> _commands;
        private CadCommand _lastCommand;
        private readonly List<CadCommand> _recentCommands = new List<CadCommand>();

        private List<CadCommand> Commands => _commands ??= BuildCommands();

        private List<CadCommand> BuildCommands()
        {
            CadCommand T(string name, string py, string desc, ToolKind tool, params string[] aliases) =>
                new CadCommand { Name = name, Pinyin = py, Desc = desc, Aliases = aliases, Run = () => SetTool(tool) };
            CadCommand A(string name, string py, string desc, System.Action run, bool needsDrawing, params string[] aliases) =>
                new CadCommand { Name = name, Pinyin = py, Desc = desc, Aliases = aliases, Run = run, NeedsDrawing = needsDrawing };
            return new List<CadCommand>
            {
                // 测量
                T("距离", "jl", "两点距离", ToolKind.MeasureDistance, "DI", "DIST"),
                T("线性测量", "xxcl", "水平或垂直距离", ToolKind.MeasureLinear, "ML"),
                T("连续测量", "lxcl", "累加多段长度", ToolKind.MeasureContinuous, "MC"),
                T("面积", "mj", "依次点多边形顶点", ToolKind.MeasureArea, "AA", "AREA"),
                T("点选面积", "dxmj", "点选闭合多段线、圆等，直接得面积", ToolKind.MeasurePickArea, "AO"),
                T("矩形面积", "jxmj", "两个对角点", ToolKind.MeasureRectArea, "AR"),
                T("角度", "jd", "三点角度", ToolKind.MeasureAngle, "ANG", "DAN"),
                T("坐标", "zb", "点的坐标", ToolKind.MeasureCoordinate, "ID"),
                T("弧长", "hc", "圆弧长度", ToolKind.MeasureArc, "DAR"),
                T("半径", "bj", "圆或圆弧的半径", ToolKind.MeasureRadius, "DRA"),
                T("点选长度", "dxcd", "点选对象的长度", ToolKind.MeasurePick, "LI", "LIST"),
                T("批量测量", "plcl", "框选统计长度和面积", ToolKind.MeasureBatch, "BM"),
                A("比例设置", "blsz", "测量比例、单位、小数位", () => MeasureSettings_Click(null, null), true, "SC", "UNITS"),
                T("校准比例", "jzbl", "量已知长度算比例", ToolKind.Calibrate, "CAL"),
                A("导出测量结果", "dccl", "导出为 CSV", () => ExportMeasure_Click(null, null), true, "EXM"),
                // 视图
                T("窗口缩放", "ckzf", "框选放大", ToolKind.ZoomWindow, "Z", "ZW"),
                A("全图", "qt", "显示全图", ZoomExtents, true, "ZE", "ZA"),
                T("平移", "py", "退出当前工具", ToolKind.None, "P", "PAN"),
                A("图层", "tc", "显示/隐藏图层面板", () => TogglePanel_Click(null, null), true, "LA", "LAYER"),
                T("点选关层", "dxgc", "点击图形关闭其图层", ToolKind.LayerOff, "LAYOFF"),
                A("查找文字", "czwz", "查找图中文字", () => ShowSearch_Click(null, null), true, "FIND", "F"),
                A("块统计", "ktj", "统计图块数量", () => ShowBlocks_Click(null, null), true, "BC"),
                A("切换背景", "qhbj", "黑/白/灰背景", () => Background_Click(null, null), true, "BG"),
                A("全屏显示", "qpxs", "收起功能区和面板", ToggleCleanScreen, false, "CLEAN"),
                // 绘图与批注
                T("直线", "zx", "画直线", ToolKind.Line, "L", "LINE"),
                T("多段线", "ddx", "画多段线", ToolKind.Polyline, "PL"),
                T("矩形", "jx", "画矩形", ToolKind.Rectangle, "REC"),
                T("圆", "y", "画圆", ToolKind.Circle, "C"),
                T("椭圆", "ty", "画椭圆", ToolKind.Ellipse, "EL"),
                T("手绘", "sh", "徒手画线", ToolKind.Freehand, "SK"),
                T("矩形云线", "jxyx", "审图云线", ToolKind.Cloud, "REVCLOUD", "RC"),
                T("多边形云线", "dbxyx", "多边形审图云线", ToolKind.CloudPolygon, "RCP"),
                T("箭头", "jt", "画箭头", ToolKind.Arrow, "ARROW", "JT"),
                T("文字", "wz", "写文字", ToolKind.Text, "T", "DT", "MT"),
                T("引线文字", "yxwz", "带箭头的文字", ToolKind.Leader, "LE"),
                T("对齐标注", "dqbz", "对齐尺寸标注", ToolKind.DimAligned, "DAL"),
                T("线性标注", "xxbz", "水平/垂直尺寸标注", ToolKind.DimLinear, "DLI"),
                T("图钉", "td", "图钉标记", ToolKind.Pin, "PIN"),
                // 编辑
                T("选择", "xz", "选择批注", ToolKind.Select, "SEL"),
                A("删除", "sc", "删除选中的批注", DeleteSelected, true, "E", "ERASE"),
                A("撤销", "cx", "撤销", Undo, true, "U", "UNDO"),
                A("重做", "cz", "重做", Redo, true, "REDO"),
                A("隐藏批注", "ycpz", "显示/隐藏全部批注", () => { HideMarkupsToggle.IsChecked = HideMarkupsToggle.IsChecked != true; HideMarkups_Click(null, null); }, true, "HIDE"),
                // 文件
                A("打开", "dk", "打开图纸", () => Open_Click(null, null), false, "O", "OPEN"),
                A("打印", "dy", "打印当前视图", () => Print_Click(null, null), true, "PRINT", "PLOT"),
                A("导出图片", "dctp", "导出 PNG", () => ExportImage_Click(null, null), true, "PNG", "EXPORT"),
                A("图纸信息", "tzxx", "版本、单位、对象统计", () => Info_Click(null, null), true, "INFO"),
                // 帮助
                A("使用说明", "sysm", "功能说明和操作方法", () => Help_Click(null, null), false, "HELP", "?"),
                A("快捷键", "kjj", "快捷键和常用命令", () => Shortcuts_Click(null, null), false, "KEYS"),
                A("意见反馈", "yjfk", "发邮件反馈问题和建议", () => Feedback_Click(null, null), false, "FEEDBACK"),
                A("关于", "gy", "版本、作者和开源组件", () => About_Click(null, null), false, "ABOUT"),
            };
        }

        /// <summary>按输入找命令：精确别名优先，其次别名前缀、中文名、拼音首字母</summary>
        private List<CadCommand> MatchCommands(string input)
        {
            input = (input ?? string.Empty).Trim();
            if (input.Length == 0) return new List<CadCommand>();
            string up = input.ToUpperInvariant(), low = input.ToLowerInvariant();
            int Score(CadCommand c)
            {
                if (c.Aliases.Any(a => a == up)) return 0;
                if (c.Name == input) return 1;
                if (c.Aliases.Any(a => a.StartsWith(up, System.StringComparison.Ordinal))) return 2;
                if (c.Pinyin == low) return 3;
                if (c.Name.Contains(input)) return 4;
                if (c.Pinyin.StartsWith(low, System.StringComparison.Ordinal)) return 5;
                return 99;
            }
            return Commands.Select(c => (c, s: Score(c))).Where(x => x.s < 99).OrderBy(x => x.s).ThenBy(x => x.c.Alias.Length).Select(x => x.c).ToList();
        }

        private void RunCommand(CadCommand c)
        {
            if (c == null) return;
            CommandBox.Text = string.Empty;
            CommandPopup.IsOpen = false;
            if (c.NeedsDrawing && _scene == null)
            {
                StatusText.Text = "请先打开图纸";
                return;
            }
            _lastCommand = c;
            _recentCommands.Remove(c);
            _recentCommands.Insert(0, c);
            if (_recentCommands.Count > 6) _recentCommands.RemoveAt(_recentCommands.Count - 1);
            Gl.Focus();
            c.Run();
            if (Hint(_tool) == null) StatusText.Text = c.Name;
        }

        /// <summary>回车/空格：有工具在用时结束当前操作，否则重复上一个命令</summary>
        private void RepeatOrFinish()
        {
            if (_tool != ToolKind.None)
            {
                FinishOpenTool();
                return;
            }
            if (_lastCommand != null) RunCommand(_lastCommand);
        }

        private void CommandBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            CommandPlaceholder.Visibility = CommandBox.Text.Length == 0 && !CommandBox.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
            var list = MatchCommands(CommandBox.Text);
            CommandList.ItemsSource = list.Take(12).ToList();
            if (list.Count > 0) CommandList.SelectedIndex = 0;
            CommandPopup.IsOpen = list.Count > 0 && CommandBox.IsKeyboardFocused;
        }

        private void CommandBox_GotFocus(object sender, KeyboardFocusChangedEventArgs e) => CommandPlaceholder.Visibility = Visibility.Collapsed;

        private void CommandBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            CommandPopup.IsOpen = false;
            if (CommandBox.Text.Length == 0) CommandPlaceholder.Visibility = Visibility.Visible;
        }

        private void CommandBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Enter:
                case Key.Space:
                    {
                        string text = CommandBox.Text.Trim();
                        if (text.Length == 0)
                        {
                            RepeatOrFinish();
                            Gl.Focus();
                        }
                        else
                        {
                            var hit = CommandList.SelectedItem as CadCommand ?? MatchCommands(text).FirstOrDefault();
                            if (hit != null) RunCommand(hit);
                            else
                            {
                                StatusText.Text = $"未知命令「{text}」";
                                CommandBox.SelectAll();
                            }
                        }
                        e.Handled = true;
                        break;
                    }
                case Key.Escape:
                    CommandBox.Text = string.Empty;
                    CommandPopup.IsOpen = false;
                    if (_tool != ToolKind.None) SetTool(ToolKind.None);
                    Gl.Focus();
                    e.Handled = true;
                    break;
                case Key.Down:
                case Key.Up:
                    if (CommandList.Items.Count > 0)
                    {
                        int i = CommandList.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                        CommandList.SelectedIndex = (i + CommandList.Items.Count) % CommandList.Items.Count;
                        CommandList.ScrollIntoView(CommandList.SelectedItem);
                    }
                    e.Handled = true;
                    break;
            }
        }

        private void CommandList_Click(object sender, MouseButtonEventArgs e)
        {
            var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (item?.DataContext is CadCommand c) RunCommand(c);
        }

        /// <summary>在图上直接打字（字母）时转到命令行，同 AutoCAD</summary>
        private void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (e.OriginalSource is TextBox || TextInputBox.Visibility == Visibility.Visible) return;
            if (string.IsNullOrEmpty(e.Text) || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            char ch = e.Text[0];
            if (!((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z'))) return;
            CommandBox.Focus();
            CommandBox.Text += e.Text;
            CommandBox.CaretIndex = CommandBox.Text.Length;
            e.Handled = true;
        }

        /// <summary>命令行左侧的提示：工具在用时显示该工具的操作提示</summary>
        private void UpdateCommandPrompt(string hint)
        {
            CommandPrompt.Text = string.IsNullOrEmpty(hint) ? "命令:" : hint;
        }

        // ------------------------------------------------------------------ 文件关联

        /// <summary>绿色版换了目录后，已注册的关联自动指向新位置</summary>
        private void RefreshAssociationPath()
        {
            try
            {
                if (FileAssociation.IsRegistered() && !FileAssociation.PointsToThisExe()) FileAssociation.Register();
            }
            catch (System.Exception ex)
            {
                App.LogError(ex);
            }
        }

        private void Associate_Click(object sender, RoutedEventArgs e)
        {
            if (FileAssociation.IsDefaultForDwg() && FileAssociation.ResolvesToThisExe(".dwg"))
            {
                var r = MessageBox.Show(this, "已经是 DWG / DXF 的默认打开程序，双击图纸会直接用本软件打开。\n\n要取消关联、恢复原来的打开程序吗？", "关联 DWG",
                    MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No);
                if (r == MessageBoxResult.Yes)
                {
                    FileAssociation.Unregister();
                    MessageBox.Show(this, "已取消关联，DWG 恢复为原来的打开程序。", "关联 DWG");
                }
                return;
            }
            bool ok;
            try
            {
                ok = FileAssociation.RegisterAsDefault();
            }
            catch (System.Exception ex)
            {
                App.LogError(ex);
                ok = false;
            }
            if (ok)
            {
                MessageBox.Show(this, "已设为 DWG / DXF 的默认打开程序，双击图纸会直接用本软件打开。\n再点一次「关联DWG」可以取消。", "关联 DWG",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            // 系统没接受（个别 Windows 版本会阻止），退回到系统的"打开方式"对话框
            MessageBox.Show(this, "系统没有允许直接设置。接下来会弹出 Windows 的「打开方式」窗口：\n\n选择「CAD 快速看图」，勾选「始终使用此应用打开 .dwg 文件」，再点确定。",
                "关联 DWG", MessageBoxButton.OK, MessageBoxImage.Information);
            var hwnd = new WindowInteropHelper(this).Handle;
            if (!FileAssociation.ShowOpenWith(hwnd, null)) FileAssociation.OpenDefaultAppsSettings();
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            new SettingsWindow(_settings) { Owner = this }.ShowDialog();
        }

        // ------------------------------------------------------------------ 帮助

        private HelpWindow _help;

        /// <summary>使用说明窗口不阻塞主窗口，可以边看边操作；已打开时切到对应章节</summary>
        private void ShowHelp(string section)
        {
            if (_help != null && _help.IsLoaded)
            {
                _help.Close();
            }
            _help = new HelpWindow(section) { Owner = this };
            _help.Closed += (s, e) => _help = null;
            _help.Show();
        }

        private void Help_Click(object sender, RoutedEventArgs e) => ShowHelp(null);

        private void Shortcuts_Click(object sender, RoutedEventArgs e) => ShowHelp("快捷键");

        private void Feedback_Click(object sender, RoutedEventArgs e) => AppInfo.OpenFeedback(this);

        private void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

        // ------------------------------------------------------------------ 右键菜单

        private void ShowContextMenu()
        {
            var menu = new ContextMenu();
            MenuItem Add(ItemsControl parent, string header, System.Action a, string gesture = null)
            {
                var mi = new MenuItem { Header = header, InputGestureText = gesture ?? string.Empty };
                mi.Click += (s, e) => a();
                parent.Items.Add(mi);
                return mi;
            }
            if (_lastCommand != null) Add(menu, "重复" + _lastCommand.Name, () => RunCommand(_lastCommand), "Enter");
            if (_recentCommands.Count > 0)
            {
                var recent = new MenuItem { Header = "最近的命令" };
                foreach (var c in _recentCommands)
                {
                    var cc = c;
                    Add(recent, c.Name, () => RunCommand(cc), c.Alias);
                }
                menu.Items.Add(recent);
            }
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            Add(menu, "全图", ZoomExtents, "ZE");
            Add(menu, "窗口缩放", () => SetTool(ToolKind.ZoomWindow), "Z");
            menu.Items.Add(new Separator());
            Add(menu, "距离", () => SetTool(ToolKind.MeasureDistance), "DI");
            Add(menu, "点选面积", () => SetTool(ToolKind.MeasurePickArea), "AO");
            Add(menu, "面积", () => SetTool(ToolKind.MeasureArea), "AA");
            Add(menu, "点选长度", () => SetTool(ToolKind.MeasurePick), "LI");
            menu.Items.Add(new Separator());
            if (_selected != null) Add(menu, "删除选中批注", DeleteSelected, "Delete");
            Add(menu, "撤销", Undo, "Ctrl+Z");
            Add(menu, "切换背景", () => Background_Click(null, null));
            Add(menu, _cleanScreen ? "退出全屏显示" : "全屏显示", ToggleCleanScreen, "Ctrl+0");
            menu.IsOpen = true;
        }
    }
}
