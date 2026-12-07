using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace CadViewer.App
{
    public partial class App : Application
    {
        private static Task<MainWindow.LoadResult> _prestart;
        private static string _prestartPath;
        private static Mutex _single;

        private static string PipeName => "CADViewer-open-" + Environment.UserName;

        /// <summary>启动时已经开始读的图纸（只能取一次）</summary>
        public static Task<MainWindow.LoadResult> TakePrestartedLoad(string path)
        {
            if (_prestart == null || !string.Equals(_prestartPath, path, StringComparison.OrdinalIgnoreCase)) return null;
            var t = _prestart;
            _prestart = null;
            return t;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += OnUnhandled;
            AppDomain.CurrentDomain.UnhandledException += (s, a) => LogError(a.ExceptionObject as Exception);

            int st = Array.IndexOf(e.Args, "--selftest");
            bool selfTest = st > 0 && st + 1 < e.Args.Length && File.Exists(e.Args[0]);

            // 命令行注册 / 取消文件关联（给绿色版附带的批处理用）
            if (e.Args.Length > 0 && (e.Args[0] == "--register" || e.Args[0] == "--unregister" || e.Args[0] == "--associate" || e.Args[0] == "--set-default" || e.Args[0] == "--unregister-quiet"))
            {
                try
                {
                    if (e.Args[0] == "--unregister-quiet")
                    {
                        FileAssociation.Unregister();
                    }
                    else if (e.Args[0] == "--unregister")
                    {
                        FileAssociation.Unregister();
                        MessageBox.Show("已取消本软件的 DWG / DXF 关联。", "CAD 快速看图", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    else if (e.Args[0] == "--associate")
                    {
                        // 绿色版的"关联DWG"：直接设为默认打开程序，系统不允许时再弹"打开方式"对话框
                        if (FileAssociation.RegisterAsDefault())
                        {
                            MessageBox.Show("已设为 DWG / DXF 的默认打开程序，双击图纸会直接用本软件打开。", "CAD 快速看图", MessageBoxButton.OK, MessageBoxImage.Information);
                        }
                        else
                        {
                            MessageBox.Show("系统没有允许直接设置。接下来会弹出 Windows 的「打开方式」窗口：\n\n选择「CAD 快速看图」，勾选「始终使用此应用打开 .dwg 文件」，再点确定。",
                                "CAD 快速看图", MessageBoxButton.OK, MessageBoxImage.Information);
                            if (!FileAssociation.ShowOpenWith(IntPtr.Zero, null)) FileAssociation.OpenDefaultAppsSettings();
                        }
                    }
                    else if (e.Args[0] == "--set-default")
                    {
                        // 测试用：不弹窗，结果写到退出码
                        Environment.ExitCode = FileAssociation.RegisterAsDefault() ? 0 : 2;
                    }
                    else
                    {
                        FileAssociation.Register();
                    }
                }
                catch (Exception ex)
                {
                    LogError(ex);
                }
                Shutdown();
                return;
            }

            if (e.Args.Length > 1 && e.Args[0] == "--verify-assoc")
            {
                File.WriteAllText(e.Args[1], FileAssociation.VerifyExistingHashes(), Encoding.UTF8);
                Shutdown();
                return;
            }

            string file = !selfTest && e.Args.Length > 0 && File.Exists(e.Args[0]) ? Path.GetFullPath(e.Args[0]) : null;

            // 只运行一个窗口：已经开着时把图纸交给它（新标签打开），本进程退出
            if (!selfTest)
            {
                _single = new Mutex(true, @"Local\CADViewer-single-" + Environment.UserName, out bool first);
                if (!first)
                {
                    if (SendToRunning(file ?? string.Empty))
                    {
                        Shutdown();
                        return;
                    }
                }
            }

            // 读图和创建窗口、初始化 OpenGL 同时进行
            var settings = AppSettings.Load();
            settings.ApplyCache();
            // 旧版本放在 C 盘用户目录的缓存（格式已不兼容）：后台删除
            Task.Run(() =>
            {
                string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CADViewer", "Cache");
                if (!string.Equals(Path.GetFullPath(old).TrimEnd('\\'), Path.GetFullPath(Core.Scene.SceneCache.Folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    Core.Scene.SceneCache.Clear(old);
                Core.Scene.SceneCache.Trim();
            });
            foreach (var d in settings.FontDirectories) Core.Text.FontManager.Default.AddDirectory(d);
            if (file != null)
            {
                _prestartPath = file;
                _prestart = Task.Run(() => CadViewer.App.MainWindow.LoadDrawing(file));
            }

            base.OnStartup(e);
            var w = new MainWindow();
            MainWindow = w;
            w.Show();
            if (selfTest)
            {
                // 自检：批注写到输出目录，不影响正常使用的批注
                Core.Markup.MarkupStore.FolderOverride = Path.Combine(e.Args[st + 1], "markups");
                if (Array.IndexOf(e.Args, "--keep") >= 0) w.KeepAfterSelfTest();
                w.RunSelfTest(e.Args[0], e.Args[st + 1]);
            }
            else
            {
                StartPipeServer(w);
                if (file != null) w.OpenFile(file);
            }
        }

        // ------------------------------------------------------------------ 单实例

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        private static bool SendToRunning(string file)
        {
            try
            {
                AllowSetForegroundWindow(-1); // 让已运行的窗口可以切到前台
                using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                c.Connect(3000);
                var data = Encoding.UTF8.GetBytes(file + "\n");
                c.Write(data, 0, data.Length);
                c.Flush();
                return true;
            }
            catch (Exception)
            {
                return false; // 旧窗口没响应，就自己打开
            }
        }

        private static void StartPipeServer(MainWindow w)
        {
            var th = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        using var s = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None);
                        s.WaitForConnection();
                        using var r = new StreamReader(s, Encoding.UTF8);
                        string path = r.ReadLine()?.Trim();
                        w.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                            w.Activate();
                            w.Topmost = true;
                            w.Topmost = false;
                            if (!string.IsNullOrEmpty(path) && File.Exists(path)) w.OpenFile(path);
                        }));
                    }
                    catch (Exception ex)
                    {
                        LogError(ex);
                        Thread.Sleep(500);
                    }
                }
            })
            { IsBackground = true, Name = "open-pipe" };
            th.Start();
        }

        // ------------------------------------------------------------------ 错误

        private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogError(e.Exception);
            MessageBox.Show("发生错误：" + e.Exception.Message, "CAD 快速看图", MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Handled = true;
        }

        public static void LogError(Exception ex)
        {
            if (ex == null) return;
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CADViewer");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
            }
            catch (Exception)
            {
            }
        }
    }
}
