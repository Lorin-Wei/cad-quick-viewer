using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CadViewer.Core.Geometry;
using CadViewer.Core.Interaction;
using CadViewer.Render;

namespace CadViewer.App
{
    /// <summary>主窗口：渲染、平移缩放、鼠标键盘</summary>
    public partial class MainWindow
    {
        private Point _mouse;
        private Point _downPos;
        private bool _panning;
        private bool _leftDown;
        private MouseButton _panButton;
        private DateTime _lastMiddleClick;
        private Vec2 _cursorWorld;
        private bool _cursorInView;
        private SnapResult _snap;
        private readonly SnapEngine _snapEngine = new SnapEngine();
        private bool _redrawQueued;

        private double Dpi => VisualTreeHelper.GetDpi(Gl).DpiScaleX;

        private void SizeView(ViewState v)
        {
            double dpi = Dpi;
            v.WidthPx = Math.Max(1, (int)Math.Round(Gl.ActualWidth * dpi));
            v.HeightPx = Math.Max(1, (int)Math.Round(Gl.ActualHeight * dpi));
        }

        /// <summary>请求重绘（合并到下一帧）</summary>
        private void Redraw()
        {
            if (_redrawQueued) return;
            _redrawQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _redrawQueued = false;
                Gl.InvalidateVisual();
            }), System.Windows.Threading.DispatcherPriority.Render);
        }

        private void Gl_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // 保持视图中心不变
            SizeView(_view);
            Redraw();
        }

        private void Gl_Render(TimeSpan delta)
        {
            // 关闭的标签在有 GL 上下文时释放显存
            if (_pendingDispose.Count > 0)
            {
                foreach (var r in _pendingDispose)
                {
                    try { r.Dispose(); }
                    catch (Exception ex) { App.LogError(ex); }
                }
                _pendingDispose.Clear();
            }
            SizeView(_view);
            if (Gl.FrameBufferWidth > 0)
            {
                _view.WidthPx = Gl.FrameBufferWidth;
                _view.HeightPx = Gl.FrameBufferHeight;
                // 屏幕线宽换算：96 dpi 下 1 mm ≈ 3.78 像素，再乘系统缩放
                _renderer.Settings.LineWeightPxPerMm = 3.78 * Dpi;
            }
            var sw = _uploadMs < 0 && _scene != null ? Stopwatch.StartNew() : null;
            _overlay.Clear();
            if (_scene != null)
            {
                BuildOverlay();
            }
            _renderer.Render(_view, _overlay);
            if (sw != null)
            {
                OpenTK.Graphics.OpenGL4.GL.Finish();
                _uploadMs = sw.Elapsed.TotalMilliseconds;
                double total = _openWatch?.Elapsed.TotalMilliseconds ?? 0;
                string head = _scene.FromCache
                    ? $"已打开（缓存）：载入 {_scene.CacheLoadMilliseconds:F0} ms + 显示 {_uploadMs:F0} ms，共 {total:F0} ms"
                    : $"已打开：读取 {_scene.ReadMilliseconds:F0} ms + 构建 {_scene.BuildMilliseconds:F0} ms + 显示 {_uploadMs:F0} ms，共 {total:F0} ms";
                _doc.Status = head + (XrefLoading ? "；外部参照加载中…" : string.Empty);
                StatusText.Text = _doc.Status;
            }
            if (_pendingExport != null)
            {
                var job = _pendingExport;
                _pendingExport = null;
                try
                {
                    RenderOffscreen(job);
                }
                catch (Exception ex)
                {
                    job.Error = ex.Message;
                }
                Dispatcher.BeginInvoke(new Action(() => RunExport(job)));
            }
        }

        private Vec2 ToWorld(Point p)
        {
            double dpi = Dpi;
            return _view.ScreenToWorld(p.X * dpi, p.Y * dpi);
        }

        private Point ToScreenDip(Vec2 w)
        {
            double dpi = Dpi;
            var s = _view.WorldToScreen(w);
            return new Point(s.X / dpi, s.Y / dpi);
        }

        /// <summary>捕捉容差：屏幕 10 像素对应的世界长度</summary>
        private double SnapTol => 10 * Dpi / _view.Scale;

        private void Gl_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_scene == null) return;
            var p = e.GetPosition(Gl);
            double dpi = Dpi;
            double f = e.Delta > 0 ? 1.25 : 0.8;
            _view.ZoomAt(p.X * dpi, p.Y * dpi, f);
            UpdateCursor(p);
            UpdateScaleText();
            Redraw();
        }

        private void Gl_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_scene == null) return;
            Gl.Focus();
            var p = e.GetPosition(Gl);
            _downPos = p;
            _mouse = p;
            if (e.ChangedButton == MouseButton.Middle)
            {
                if ((DateTime.Now - _lastMiddleClick).TotalMilliseconds < 400)
                {
                    ZoomExtents();
                    _lastMiddleClick = DateTime.MinValue;
                    return;
                }
                _lastMiddleClick = DateTime.Now;
                _panning = true;
                _panButton = MouseButton.Middle;
                Gl.CaptureMouse();
                Cursor = Cursors.SizeAll;
                return;
            }
            if (e.ChangedButton == MouseButton.Left)
            {
                _leftDown = true;
                Gl.CaptureMouse();
                ToolMouseDown(p, e.ClickCount);
                return;
            }
            if (e.ChangedButton == MouseButton.Right)
            {
                ToolRightClick(p);
            }
        }

        private void Gl_MouseUp(object sender, MouseButtonEventArgs e)
        {
            var p = e.GetPosition(Gl);
            if (_panning && e.ChangedButton == _panButton)
            {
                _panning = false;
                Gl.ReleaseMouseCapture();
                Cursor = Cursors.Arrow;
                if (_panButton == MouseButton.Left) _leftDown = false;
                return;
            }
            if (e.ChangedButton == MouseButton.Left)
            {
                _leftDown = false;
                Gl.ReleaseMouseCapture();
                ToolMouseUp(p);
            }
        }

        private void Gl_MouseMove(object sender, MouseEventArgs e)
        {
            if (_scene == null) return;
            var p = e.GetPosition(Gl);
            if (_panning)
            {
                double dpi = Dpi;
                _view.PanPixels((p.X - _mouse.X) * dpi, (p.Y - _mouse.Y) * dpi);
                _mouse = p;
                UpdateCursor(p);
                Redraw();
                return;
            }
            _mouse = p;
            if (_leftDown && _tool == ToolKind.None && (Math.Abs(p.X - _downPos.X) > 3 || Math.Abs(p.Y - _downPos.Y) > 3) && !_dragMarkup)
            {
                // 默认工具：左键拖动即平移
                _panning = true;
                _panButton = MouseButton.Left;
                Cursor = Cursors.SizeAll;
                double dpi = Dpi;
                _view.PanPixels((p.X - _downPos.X) * dpi, (p.Y - _downPos.Y) * dpi);
                Redraw();
                return;
            }
            UpdateCursor(p);
            ToolMouseMove(p);
            Redraw();
        }

        private void Gl_MouseLeave(object sender, MouseEventArgs e)
        {
            _cursorInView = false;
            Redraw();
        }

        private void UpdateCursor(Point p)
        {
            _cursorInView = true;
            _cursorWorld = ToWorld(p);
            _snap = default;
            if (ToolUsesSnap && SnapToggle.IsChecked == true)
            {
                var space = _renderer.ActiveSpace;
                Vec2? basePt = _points.Count > 0 ? _points[_points.Count - 1] : (Vec2?)null;
                _snap = _snapEngine.Find(space?.Snap, _cursorWorld, SnapTol, LayerVisible, basePt);
            }
            Vec2 shown = _snap.Found ? _snap.Point : _cursorWorld;
            CoordText.Text = string.Format(CultureInfo.InvariantCulture, "X {0:F2}   Y {1:F2}", shown.X, shown.Y);
        }

        private void UpdateScaleText()
        {
            if (_markups == null)
            {
                ScaleText.Text = string.Empty;
                return;
            }
            var ms = _markups.Measure;
            string scale = ms.Scale == 1 ? "1:1" : ms.Scale > 1 ? "1:" + ms.Scale.ToString("0.###", CultureInfo.InvariantCulture) : ms.Scale.ToString("0.###", CultureInfo.InvariantCulture) + ":1";
            ScaleText.Text = $"测量比例 {scale}  单位 {ms.Unit}  图形单位 1={ms.UnitToMm:0.###}mm";
        }

        // ------------------------------------------------------------------ 视图命令

        private void ZoomExtents()
        {
            var s = _renderer.ActiveSpace;
            if (s == null) return;
            SizeView(_view);
            _view.Fit(s.ViewExtents);
            UpdateScaleText();
            Redraw();
        }

        private void ZoomExtents_Click(object sender, RoutedEventArgs e) => ZoomExtents();

        private void ZoomIn_Click(object sender, RoutedEventArgs e)
        {
            _view.ZoomAt(_view.WidthPx / 2.0, _view.HeightPx / 2.0, 1.6);
            Redraw();
        }

        private void ZoomOut_Click(object sender, RoutedEventArgs e)
        {
            _view.ZoomAt(_view.WidthPx / 2.0, _view.HeightPx / 2.0, 1 / 1.6);
            Redraw();
        }

        private void ZoomToBox(Box2 b)
        {
            if (b.IsEmpty || b.Width <= 0 && b.Height <= 0) return;
            SizeView(_view);
            _view.Fit(b, 0.08);
            Redraw();
        }

        private void Snap_Click(object sender, RoutedEventArgs e)
        {
            _settings.Snap = SnapToggle.IsChecked == true;
            Redraw();
        }

        private void Ortho_Click(object sender, RoutedEventArgs e) => Redraw();

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (TextInputBox.Visibility == Visibility.Visible) return;
            if (e.OriginalSource is System.Windows.Controls.TextBox) return;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            switch (e.Key)
            {
                case Key.Escape:
                    if (_tool != ToolKind.None || _points.Count > 0) SetTool(ToolKind.None);
                    else
                    {
                        _selected = null;
                        Redraw();
                    }
                    e.Handled = true;
                    break;
                case Key.Enter:
                case Key.Space:
                    // 工具在用时结束当前操作，否则重复上一个命令（同 AutoCAD）
                    RepeatOrFinish();
                    e.Handled = true;
                    break;
                case Key.D0 when ctrl:
                case Key.NumPad0 when ctrl:
                    ToggleCleanScreen();
                    e.Handled = true;
                    break;
                case Key.Delete:
                    DeleteSelected();
                    e.Handled = true;
                    break;
                case Key.F3:
                    SnapToggle.IsChecked = SnapToggle.IsChecked != true;
                    _settings.Snap = SnapToggle.IsChecked == true;
                    e.Handled = true;
                    break;
                case Key.F8:
                    OrthoToggle.IsChecked = OrthoToggle.IsChecked != true;
                    e.Handled = true;
                    break;
                case Key.F1:
                    Help_Click(null, null);
                    e.Handled = true;
                    break;
                case Key.PageDown:
                    OpenSibling(1);
                    e.Handled = true;
                    break;
                case Key.PageUp:
                    OpenSibling(-1);
                    e.Handled = true;
                    break;
                case Key.Home:
                    ZoomExtents();
                    e.Handled = true;
                    break;
                case Key.O when ctrl:
                    Open_Click(null, null);
                    e.Handled = true;
                    break;
                case Key.W when ctrl:
                    if (_docs.Contains(_doc)) CloseDoc(_doc);
                    e.Handled = true;
                    break;
                case Key.Tab when ctrl:
                    if (_docs.Count > 1)
                    {
                        int cur = Math.Max(0, _docs.IndexOf(_doc));
                        bool back = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                        ActivateDoc(_docs[(cur + (back ? _docs.Count - 1 : 1)) % _docs.Count]);
                    }
                    e.Handled = true;
                    break;
                case Key.F when ctrl:
                    ShowSearch_Click(null, null);
                    e.Handled = true;
                    break;
                case Key.Z when ctrl:
                    Undo();
                    e.Handled = true;
                    break;
                case Key.Y when ctrl:
                    Redo();
                    e.Handled = true;
                    break;
                case Key.Back:
                    if (_points.Count > 0)
                    {
                        _points.RemoveAt(_points.Count - 1);
                        Redraw();
                        e.Handled = true;
                    }
                    break;
            }
        }
    }
}
