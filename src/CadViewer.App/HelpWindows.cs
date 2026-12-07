using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace CadViewer.App
{
    /// <summary>软件信息：名称、版本、作者、反馈渠道，帮助和关于窗口共用</summary>
    public static class AppInfo
    {
        public const string Name = "CAD 快速看图";
        public const string Author = "Lorin Wei";
        /// <summary>反馈入口：GitHub Issues，而不是私人邮箱</summary>
        public const string FeedbackUrl = "https://github.com/Lorin-Wei/cad-quick-viewer/issues";
        public const string CopyrightYear = "2026";

        /// <summary>版本号，取自程序集信息（去掉编译附加的 +提交号）</summary>
        public static string Version
        {
            get
            {
                var asm = Assembly.GetExecutingAssembly();
                string v = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                           ?? asm.GetName().Version?.ToString(3) ?? "0.0.0";
                int plus = v.IndexOf('+');
                return plus >= 0 ? v.Substring(0, plus) : v;
            }
        }

        public static string Copyright => $"© {CopyrightYear} {Author}. 保留所有权利。";

        /// <summary>系统信息，附在反馈邮件里便于定位问题</summary>
        public static string SystemInfo => $"{Environment.OSVersion.VersionString}，{(Environment.Is64BitOperatingSystem ? "64" : "32")} 位，.NET {Environment.Version}";

        /// <summary>在浏览器打开反馈页面（GitHub Issues）</summary>
        public static bool OpenFeedback(Window owner)
        {
            try
            {
                Process.Start(new ProcessStartInfo(FeedbackUrl) { UseShellExecute = true });
                return true;
            }
            catch (Exception)
            {
                // 打不开浏览器：把链接放进剪贴板，提示手动访问
                try { Clipboard.SetText(FeedbackUrl); } catch (Exception) { }
                MessageBox.Show(owner, $"无法自动打开浏览器。\n\n反馈地址 {FeedbackUrl} 已复制到剪贴板，请粘贴到浏览器访问。\n请在反馈中注明软件版本 {Version}。", "意见反馈", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
        }

        /// <summary>绿色版根目录下的「使用说明.txt」，开发环境下不存在</summary>
        public static string ReadmePath
        {
            get
            {
                string dir = AppContext.BaseDirectory.TrimEnd('\\');
                foreach (string d in new[] { dir, Path.GetDirectoryName(dir) })
                {
                    if (string.IsNullOrEmpty(d)) continue;
                    string p = Path.Combine(d, "使用说明.txt");
                    if (File.Exists(p)) return p;
                }
                return null;
            }
        }
    }

    /// <summary>窗口公用的样式小工具</summary>
    internal static class Ui
    {
        public static void Dress(Window w, string title, double width, double height)
        {
            w.Title = title;
            w.Width = width;
            if (height > 0) w.Height = height; else w.SizeToContent = SizeToContent.Height;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            w.ShowInTaskbar = false;
            w.Background = (Brush)w.FindResource("PanelBg");
            w.Foreground = (Brush)w.FindResource("Fore");
            w.FontFamily = new FontFamily("Microsoft YaHei UI");
            w.FontSize = 13;
        }

        public static TextBlock Para(Window w, string text, bool dim = false, double top = 6) => new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)w.FindResource(dim ? "ForeDim" : "Fore"),
            Margin = new Thickness(0, top, 0, 0),
            LineHeight = 21,
        };

        public static TextBlock Heading(string text, double size = 15, double top = 16) => new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, top, 0, 2),
        };

        public static Button Flat(Window w, string text, bool accent = false) => new Button
        {
            Content = text,
            Style = (Style)w.FindResource(accent ? "AccentButton" : "FlatButton"),
            Padding = new Thickness(16, 5, 16, 5),
            Margin = new Thickness(6, 0, 0, 0),
        };

        /// <summary>可点击的反馈链接</summary>
        public static TextBlock MailLink(Window w)
        {
            var link = new Hyperlink(new Run(AppInfo.FeedbackUrl)) { Foreground = (Brush)w.FindResource("Accent") };
            link.Click += (s, e) => AppInfo.OpenFeedback(w);
            return new TextBlock(link);
        }
    }

    /// <summary>使用说明：左侧目录，右侧内容</summary>
    public sealed class HelpWindow : Window
    {
        private readonly ScrollViewer _content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(22, 10, 22, 16) };

        private static readonly (string Title, string[] Lines)[] Sections =
        {
            ("快速入门", new[]
            {
                "## 打开图纸",
                "点「看图」页的「打开」(Ctrl+O)，或把 DWG / DXF 文件直接拖进窗口。支持 R14 至 2018 及以后的 DWG。",
                "同时打开多张图纸时用顶部标签页切换；「上一张 / 下一张」(PageUp / PageDown) 按文件名顺序打开同文件夹的其他图纸。",
                "## 双击 DWG 直接打开",
                "点「看图」页的「关联DWG」把本软件设为 DWG 的默认打开程序；个别系统会弹出「打开方式」窗口，选「CAD 快速看图」并勾选「始终使用」即可。",
                "## 浏览",
                "滚轮缩放；按住左键或中键拖动平移；双击中键或按 Home 显示全图。",
                "「窗口缩放」(Z) 框选放大，「全图」(ZE) 回到全图。",
            }),
            ("命令行", new[]
            {
                "直接在图上打字就会进入命令行，不必先点输入框。命令支持 AutoCAD 别名、中文名称和拼音首字母，例如「DI」「距离」「jl」都是距离测量。",
                "回车或空格：正在使用工具时结束当前操作，否则重复上一个命令。Esc 退出当前工具。",
                "## 常用命令",
                "DI 距离　AA 面积　AO 点选面积　AR 矩形面积　ANG 角度　ID 坐标",
                "Z 窗口缩放　ZE 全图　LA 图层　LAYOFF 点选关层　FIND 查找文字　BC 块统计",
                "T 文字　LE 引线文字　PIN 图钉　RC 矩形云线　RCP 多边形云线",
                "U 撤销　REDO 重做　E 删除批注　PRINT 打印　PNG 导出图片　HELP 使用说明",
            }),
            ("测量", new[]
            {
                "「测量」页提供距离、线性、连续、点选长度、批量、弧长、面积、点选面积、矩形面积、角度、半径、坐标等工具。",
                "距离：点两点后再移动鼠标可以把尺寸线拉出来，点第三下确定位置；点两点后直接右键或回车，尺寸标在两点连线上。",
                "面积：依次点多边形顶点，右键或回车结束。",
                "点选面积：点击闭合多段线、圆、填充边界等图形的边线或内部，直接得到面积和周长；可连续点选，状态栏显示合计。",
                "## 比例与单位",
                "图形单位按图纸 INSUNITS 自动识别。图纸比例不是 1:1 时，在「比例设置」里修改比例系数，或用「校准比例」量一段已知长度自动计算。",
                "捕捉 (F3) 和正交 (F8) 的开关在底部状态栏。",
                "测量结果可以用「导出结果」保存为 Excel 能打开的 CSV。",
            }),
            ("批注与绘图", new[]
            {
                "「标注」页：文字、引线文字、对齐 / 线性标注、图钉、矩形云线、多边形云线、箭头。",
                "「绘图」页：直线、多段线、矩形、圆、椭圆、手绘。颜色和线宽在各页右侧的「样式」里设置。",
                "「编辑」页：选择（拖动可移动批注）、删除、撤销 (Ctrl+Z)、重做 (Ctrl+Y)、隐藏批注、清空批注。",
                "批注不会修改原图纸，单独保存在本机；可以用「导出批注 / 导入批注」与同事交换。",
            }),
            ("图层与显示", new[]
            {
                "「图层」打开侧边面板，可逐个显示或隐藏图层。",
                "「点选关层」：点击图形或文字，直接关闭它所在的图层。鼠标悬停时会高亮将被选中的对象。",
                "「背景」在黑 / 白 / 灰之间切换；「单色」让所有图形用同一种颜色显示；「线宽」显示图层或对象设置的线宽。",
                "Ctrl+0 全屏显示，收起功能区和面板。",
            }),
            ("查找、块统计与输出", new[]
            {
                "查找文字 (Ctrl+F)：输入关键字，点击结果定位到图中位置。",
                "块统计：列出各图块的数量，点击块名在图上标出位置，可导出为 CSV。",
                "导出图片：把当前视图导出为高清 PNG。",
                "打印：可选打印机、纸张、方向；打印范围可选当前视图、全图或框选；颜色可选黑白或彩色；可选择是否打印批注和线宽，右侧实时预览。",
            }),
            ("数据与隐私", new[]
            {
                "本软件完全在本机运行，不联网，不上传图纸或任何使用数据。",
                "设置和批注保存在 %LOCALAPPDATA%\\CADViewer\\ 。",
                "打开加速缓存默认保存在软件目录的 app\\Cache，压缩保存，默认上限 1 GB，可在「看图 - 设置」里修改位置、上限、关闭或一键清空。缓存只是加速用的副本，删除不影响图纸和批注。",
            }),
            ("字体与已知限制", new[]
            {
                "软件会自动使用本机 AutoCAD、天正、浩辰等软件的字体目录。缺少的 SHX 字体用宋体等替代显示，文字内容正确，字形可能与原图略有不同；也可以把 .shx 文件放到 app\\Fonts 文件夹里。",
                "天正自定义对象（TCH_ 开头）若没有保存显示图形则暂时不显示，打开时会提示；在天正里用「图形导出」另存为 T3 格式后可正常显示。",
                "需要显卡支持 OpenGL 3.3。",
                "测量结果受图纸绘制精度和比例设置影响，仅供参考，重要尺寸请以图纸标注和设计文件为准。",
            }),
            ("快捷键", new[]
            {
                "Ctrl+O 打开　Ctrl+F 查找文字　Ctrl+Z 撤销　Ctrl+Y 重做　Ctrl+0 全屏显示",
                "PageUp / PageDown 上一张 / 下一张　Home 全图　Delete 删除选中的批注",
                "F1 使用说明　F3 捕捉开关　F8 正交开关　Esc 退出当前工具",
                "回车 / 空格 结束当前操作或重复上一个命令",
            }),
            ("问题反馈", new[]
            {
                $"使用中遇到问题或有改进建议，欢迎到项目的 GitHub Issues 页面反馈：{AppInfo.FeedbackUrl} 。",
                "请尽量写明：软件版本（「帮助 - 关于」中可以看到）、操作步骤、看到的现象和期望的结果，附截图更好。",
                "如需附上图纸，请先去除项目名称、单位、人员等敏感信息。",
                "点「帮助」页的「意见反馈」会自动在浏览器打开反馈页面。",
            }),
        };

        private readonly ListBox _toc = new ListBox { Width = 170, BorderThickness = new Thickness(0) };

        public HelpWindow(string section = null)
        {
            Ui.Dress(this, $"使用说明 - {AppInfo.Name}", 860, 600);
            ResizeMode = ResizeMode.CanResize;
            MinWidth = 640;
            MinHeight = 420;

            _toc.Background = (Brush)FindResource("PanelBg");
            _toc.Foreground = (Brush)FindResource("Fore");
            foreach (var s in Sections) _toc.Items.Add(new ListBoxItem { Content = s.Title, Padding = new Thickness(12, 7, 8, 7) });
            _toc.SelectionChanged += (s, e) => Show(_toc.SelectedIndex);

            var bottom = new DockPanel { Margin = new Thickness(12, 8, 12, 12), LastChildFill = false };
            var close = Ui.Flat(this, "关闭", true);
            close.IsCancel = true;
            close.Click += (s, e) => Close();
            DockPanel.SetDock(close, Dock.Right);
            bottom.Children.Add(close);
            if (AppInfo.ReadmePath is string readme)
            {
                var txt = Ui.Flat(this, "打开说明文件");
                txt.ToolTip = readme;
                txt.Click += (s, e) =>
                {
                    try { Process.Start(new ProcessStartInfo(readme) { UseShellExecute = true }); } catch (Exception) { }
                };
                DockPanel.SetDock(txt, Dock.Right);
                bottom.Children.Add(txt);
            }
            var ver = Ui.Para(this, $"{AppInfo.Name} {AppInfo.Version}　作者 {AppInfo.Author}", true, 0);
            ver.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(ver, Dock.Left);
            bottom.Children.Add(ver);

            var line = new Border { Width = 1, Background = (Brush)FindResource("Line") };
            var main = new DockPanel();
            DockPanel.SetDock(bottom, Dock.Bottom);
            main.Children.Add(bottom);
            DockPanel.SetDock(_toc, Dock.Left);
            main.Children.Add(_toc);
            DockPanel.SetDock(line, Dock.Left);
            main.Children.Add(line);
            main.Children.Add(_content);
            Content = main;

            int idx = section == null ? 0 : Array.FindIndex(Sections, s => s.Title == section);
            _toc.SelectedIndex = idx >= 0 ? idx : 0;
        }

        private void Show(int i)
        {
            if (i < 0) return;
            var (title, lines) = Sections[i];
            var sp = new StackPanel { MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
            sp.Children.Add(Ui.Heading(title, 18, 4));
            foreach (string l in lines)
            {
                if (l.StartsWith("## ", StringComparison.Ordinal)) sp.Children.Add(Ui.Heading(l.Substring(3), 14, 14));
                else sp.Children.Add(Ui.Para(this, l));
            }
            _content.Content = sp;
            _content.ScrollToTop();
        }
    }

    /// <summary>关于：名称、版本、作者、反馈渠道、开源组件、版权与免责声明</summary>
    public sealed class AboutWindow : Window
    {
        private static readonly (string Name, string Use, string License)[] Components =
        {
            ("ACadSharp", "DWG / DXF 读取（已内置并修改）", "MIT License，© Albert Domenech"),
            ("OpenTK 4.9", "OpenGL 绑定", "MIT License，© Team OpenTK"),
            ("OpenTK.GLWpfControl 4.3", "WPF 中的 OpenGL 视图", "MIT License，© Team OpenTK"),
            ("LibTessDotNet 1.1", "填充区域三角剖分", "MIT License，© Remi Gillig"),
            (".NET 10 / WPF", "运行时与界面框架", "MIT License，© .NET Foundation"),
        };

        public AboutWindow()
        {
            Ui.Dress(this, $"关于 {AppInfo.Name}", 520, 0);
            ResizeMode = ResizeMode.NoResize;

            var sp = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };

            // 图标 + 名称 + 版本
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            try
            {
                var icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/app.ico"));
                head.Children.Add(new Image { Source = icon, Width = 48, Height = 48, Margin = new Thickness(0, 0, 14, 0) });
            }
            catch (Exception) { }
            var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(new TextBlock { Text = AppInfo.Name, FontSize = 20, FontWeight = FontWeights.SemiBold });
            title.Children.Add(Ui.Para(this, $"版本 {AppInfo.Version}（64 位）", true, 2));
            head.Children.Add(title);
            sp.Children.Add(head);

            sp.Children.Add(Ui.Para(this, "轻量、离线的 DWG / DXF 看图工具，支持测量、批注、查找、块统计和打印。图纸只读，不修改原文件，不联网。", false, 14));

            sp.Children.Add(Ui.Heading("作者"));
            sp.Children.Add(Ui.Para(this, AppInfo.Author, false, 2));

            sp.Children.Add(Ui.Heading("意见反馈"));
            var mailRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            mailRow.Children.Add(new TextBlock { Text = "反馈地址：", VerticalAlignment = VerticalAlignment.Center });
            var link = Ui.MailLink(this);
            link.VerticalAlignment = VerticalAlignment.Center;
            mailRow.Children.Add(link);
            var copy = Ui.Flat(this, "复制");
            copy.Padding = new Thickness(10, 2, 10, 2);
            copy.Margin = new Thickness(10, 0, 0, 0);
            copy.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(AppInfo.FeedbackUrl);
                    copy.Content = "已复制";
                }
                catch (Exception) { }
            };
            mailRow.Children.Add(copy);
            sp.Children.Add(mailRow);
            sp.Children.Add(Ui.Para(this, "欢迎反馈问题和建议。请注明软件版本和操作步骤，附截图更好；如需附图纸，请先去除敏感信息。", true));

            sp.Children.Add(Ui.Heading("开源组件"));
            var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < Components.Length; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition());
                var name = new TextBlock { Text = Components[i].Name, Margin = new Thickness(0, 3, 14, 3) };
                var desc = new TextBlock { Text = $"{Components[i].Use}；{Components[i].License}", TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("ForeDim"), Margin = new Thickness(0, 3, 0, 3) };
                Grid.SetRow(name, i);
                Grid.SetRow(desc, i);
                Grid.SetColumn(desc, 1);
                grid.Children.Add(name);
                grid.Children.Add(desc);
            }
            sp.Children.Add(grid);

            sp.Children.Add(Ui.Heading("声明"));
            sp.Children.Add(Ui.Para(this, "本软件按「现状」提供，不附带任何明示或暗示的担保。测量结果受图纸精度和比例设置影响，仅供参考，重要尺寸请以设计文件为准。AutoCAD、DWG 为 Autodesk 公司的商标，本软件与 Autodesk 无关联。", true, 2));
            sp.Children.Add(Ui.Para(this, AppInfo.Copyright, true, 12));

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var fb = Ui.Flat(this, "意见反馈");
            fb.Click += (s, e) => AppInfo.OpenFeedback(this);
            var ok = Ui.Flat(this, "确定", true);
            ok.IsDefault = true;
            ok.IsCancel = true;
            ok.Click += (s, e) => Close();
            buttons.Children.Add(fb);
            buttons.Children.Add(ok);
            sp.Children.Add(buttons);
            Content = sp;
        }
    }
}
