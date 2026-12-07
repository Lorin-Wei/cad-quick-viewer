using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CadViewer.Core.Geometry;
using CadViewer.Core.Interaction;
using CadViewer.Core.Markup;
using CadViewer.Core.Scene;
using CadViewer.Render;

namespace CadViewer.App
{
    public enum ToolKind
    {
        None,
        Select,
        ZoomWindow,
        LayerOff,
        Calibrate,
        MeasureDistance,
        MeasureLinear,
        MeasureContinuous,
        MeasureArea,
        MeasureRectArea,
        MeasureAngle,
        MeasureCoordinate,
        MeasureArc,
        MeasureRadius,
        MeasurePick,
        MeasurePickArea,
        MeasureBatch,
        Line,
        Polyline,
        Rectangle,
        Circle,
        Ellipse,
        Cloud,
        CloudPolygon,
        Freehand,
        Arrow,
        Text,
        Leader,
        DimAligned,
        DimLinear,
        Pin,
        PrintArea,
    }

    /// <summary>主窗口：测量、绘图、批注工具</summary>
    public partial class MainWindow
    {
        private ToolKind _tool = ToolKind.None;
        private readonly List<Vec2> _points = new List<Vec2>();
        private MarkupItem _selected { get => _doc.Selected; set => _doc.Selected = value; }
        private bool _dragMarkup;
        private Vec2 _dragLast;
        private int _hoverEntity = -1;
        private SceneText _hoverText;
        private (ToolKind tool, List<Vec2> pts) _pendingText;
        private bool _hideMarkups;

        private static readonly uint MeasureColor = 0xFFB020;

        private static int Needed(ToolKind t) => t switch
        {
            ToolKind.MeasureDistance => 3,
            ToolKind.MeasureLinear => 3,
            ToolKind.MeasureRectArea => 2,
            ToolKind.MeasureAngle => 3,
            ToolKind.MeasureCoordinate => 2,
            ToolKind.MeasureArc => 3,
            ToolKind.MeasureBatch => 2,
            ToolKind.ZoomWindow => 2,
            ToolKind.PrintArea => 2,
            ToolKind.Calibrate => 2,
            ToolKind.Line => 2,
            ToolKind.Rectangle => 2,
            ToolKind.Circle => 2,
            ToolKind.Ellipse => 2,
            ToolKind.Cloud => 2,
            ToolKind.Arrow => 2,
            ToolKind.Text => 1,
            ToolKind.Pin => 1,
            ToolKind.Leader => 2,
            ToolKind.DimAligned => 3,
            ToolKind.DimLinear => 3,
            ToolKind.MeasureContinuous => -1,
            ToolKind.MeasureArea => -1,
            ToolKind.Polyline => -1,
            ToolKind.CloudPolygon => -1,
            _ => 0,
        };

        private static bool IsRectTool(ToolKind t) => t is ToolKind.Rectangle or ToolKind.MeasureRectArea or ToolKind.Cloud or ToolKind.Ellipse or ToolKind.MeasureBatch or ToolKind.ZoomWindow or ToolKind.PrintArea;

        private static bool IsPickTool(ToolKind t) => t is ToolKind.MeasurePick or ToolKind.MeasureRadius or ToolKind.LayerOff;

        private bool ToolUsesSnap => _tool switch
        {
            ToolKind.None or ToolKind.Select or ToolKind.Freehand or ToolKind.ZoomWindow or ToolKind.LayerOff or ToolKind.MeasurePick or ToolKind.MeasurePickArea or ToolKind.MeasureBatch => false,
            _ => true,
        };

        private string Hint(ToolKind t)
        {
            int n = _points.Count;
            return t switch
            {
                ToolKind.MeasureDistance => n == 0 ? "距离：点击起点" : n == 1 ? "点击终点" : "移动鼠标拉出尺寸线，点击放置（右键 / 回车：直接标在线上）",
                ToolKind.MeasureLinear => n < 2 ? (n == 0 ? "线性：点击第一点" : "点击第二点") : "移动鼠标选择水平/垂直方向，点击放置",
                ToolKind.MeasureContinuous => "连续测量：依次点击，右键 / 回车结束，Backspace 撤回一点",
                ToolKind.MeasureArea => "面积：依次点击多边形顶点，右键 / 回车结束",
                ToolKind.MeasureRectArea => "矩形面积：点击或拖出两个对角点",
                ToolKind.MeasureAngle => n == 0 ? "角度：点击角的顶点" : n == 1 ? "点击第一条边上的点" : "点击第二条边上的点",
                ToolKind.MeasureCoordinate => n == 0 ? "坐标：点击要测量的点" : "点击标签位置",
                ToolKind.MeasureArc => n == 0 ? "弧长：点击圆弧，或点击弧的起点" : n == 1 ? "点击弧上任意一点" : "点击弧的终点",
                ToolKind.MeasureRadius => "半径：点击圆或圆弧",
                ToolKind.MeasurePick => "点选长度：点击线、多段线、圆弧、样条等对象",
                ToolKind.MeasurePickArea => _pickAreaCount == 0 ? "点选面积：点击闭合多段线、圆等闭合图形的边线或内部" : $"点选面积：已选 {_pickAreaCount} 个，继续点选累加，Esc 结束",
                ToolKind.MeasureBatch => "批量测量：拖出选择框（从左往右框选完全在框内的对象，从右往左为交叉选择）",
                ToolKind.ZoomWindow => "窗口缩放：拖出或点击两个对角点",
                ToolKind.PrintArea => "打印范围：点击或拖出两个对角点（可捕捉图框角点），右键 / Esc 取消",
                ToolKind.LayerOff => "点选关层：点击图形，关闭其所在图层",
                ToolKind.Calibrate => n == 0 ? "校准比例：点击已知长度的起点" : "点击终点，然后输入实际长度",
                ToolKind.Line => "直线：点击起点和终点",
                ToolKind.Polyline => "多段线：依次点击，右键 / 回车结束",
                ToolKind.Rectangle => "矩形：点击或拖出两个对角点",
                ToolKind.Circle => n == 0 ? "圆：点击圆心" : "点击圆上一点",
                ToolKind.Ellipse => "椭圆：拖出外接矩形",
                ToolKind.Cloud => "矩形云线：点击或拖出两个对角点",
                ToolKind.CloudPolygon => "多边形云线：依次点击，右键 / 回车结束",
                ToolKind.Freehand => "手绘：按住左键拖动",
                ToolKind.Arrow => n == 0 ? "箭头：点击箭尾" : "点击箭头位置",
                ToolKind.Text => "文字：点击文字位置",
                ToolKind.Leader => n == 0 ? "引线文字：点击箭头指向的位置" : "点击文字位置",
                ToolKind.DimAligned => n < 2 ? "对齐标注：点击两个端点" : "点击尺寸线位置",
                ToolKind.DimLinear => n < 2 ? "线性标注：点击两个端点" : "点击尺寸线位置",
                ToolKind.Pin => "图钉：点击位置",
                ToolKind.Select => "选择：点击批注选中，拖动移动，Delete 删除",
                _ => null,
            };
        }

        private void UpdateHint()
        {
            string h = Hint(_tool);
            UpdateCommandPrompt(_scene == null ? null : h);
            if (string.IsNullOrEmpty(h) || _scene == null)
            {
                HintBar.Visibility = Visibility.Collapsed;
            }
            else
            {
                HintText.Text = h + "    Esc 退出";
                HintBar.Visibility = Visibility.Visible;
            }
        }

        private void Tool_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Name.StartsWith("T_") && Enum.TryParse<ToolKind>(fe.Name.Substring(2), out var t))
            {
                SetTool(t);
            }
        }

        private void SetTool(ToolKind t)
        {
            // 框选打印范围中途换了工具：视为取消，回到打印窗口
            if (t != ToolKind.PrintArea && _printAreaPicked != null)
            {
                var cancel = _printAreaPicked;
                _printAreaPicked = null;
                Dispatcher.BeginInvoke(new Action(() => cancel(null)));
            }
            _tool = t;
            _points.Clear();
            _pendingText = default;
            _hoverEntity = -1;
            _hoverText = null;
            _pickAreaCount = 0;
            _pickAreaSum = 0;
            _pickAreaPerim = 0;
            TextInputBox.Visibility = Visibility.Collapsed;
            // 同步功能区按钮状态
            foreach (var rb in FindTools(this))
            {
                rb.IsChecked = rb.Name == "T_" + t;
            }
            Gl.Cursor = t == ToolKind.None ? System.Windows.Input.Cursors.Arrow : t == ToolKind.Select ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Cross;
            UpdateHint();
            Redraw();
        }

        private static IEnumerable<RadioButton> FindTools(DependencyObject root)
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is RadioButton rb && rb.Name.StartsWith("T_")) yield return rb;
                foreach (var x in FindTools(c)) yield return x;
            }
            // 功能区中未显示的选项卡页不在可视树里，通过逻辑树补充
            if (root is Window w)
            {
                foreach (TabItem ti in ((TabControl)w.FindName("Ribbon")).Items)
                {
                    foreach (var rb in LogicalTools(ti)) yield return rb;
                }
            }
        }

        private static IEnumerable<RadioButton> LogicalTools(object root)
        {
            if (root is RadioButton rb && rb.Name.StartsWith("T_")) yield return rb;
            if (root is DependencyObject d)
            {
                foreach (var c in LogicalTreeHelper.GetChildren(d))
                {
                    foreach (var x in LogicalTools(c)) yield return x;
                }
            }
        }

        private void CancelTool()
        {
            _points.Clear();
            _pendingText = default;
            TextInputBox.Visibility = Visibility.Collapsed;
        }

        /// <summary>当前取点：捕捉点优先，其次正交约束</summary>
        private Vec2 CurrentPoint()
        {
            if (_snap.Found) return _snap.Point;
            Vec2 p = _cursorWorld;
            if (OrthoToggle.IsChecked == true && _points.Count > 0 && _tool != ToolKind.Freehand)
            {
                Vec2 last = _points[_points.Count - 1];
                Vec2 d = p - last;
                p = Math.Abs(d.X) >= Math.Abs(d.Y) ? new Vec2(p.X, last.Y) : new Vec2(last.X, p.Y);
            }
            return p;
        }

        // ------------------------------------------------------------------ 鼠标

        private void ToolMouseDown(Point p, int clickCount)
        {
            UpdateCursor(p);
            var space = _renderer.ActiveSpace;
            switch (_tool)
            {
                case ToolKind.None:
                case ToolKind.Select:
                    {
                        var hit = HitMarkup(_cursorWorld);
                        _selected = hit;
                        if (hit != null && _tool == ToolKind.Select)
                        {
                            _dragMarkup = true;
                            _dragLast = _cursorWorld;
                            PushUndo();
                        }
                        SyncListSelection();
                        Redraw();
                        return;
                    }
                case ToolKind.Freehand:
                    _points.Clear();
                    _points.Add(_cursorWorld);
                    return;
            }

            if (_tool == ToolKind.MeasurePickArea)
            {
                int ent = FindAreaTarget();
                if (ent >= 0) CommitPickArea(ent);
                else StatusText.Text = "这里没有闭合图形：请点击闭合多段线、圆等图形的边线或内部";
                return;
            }

            if (_tool == ToolKind.LayerOff && LayerOffText()) return;

            if (IsPickTool(_tool))
            {
                int ent = _snapEngine.PickEntity(space?.Snap, _cursorWorld, SnapTol, LayerVisible);
                if (ent >= 0) CommitPick(ent);
                return;
            }

            if (_tool == ToolKind.MeasureArc && _points.Count == 0)
            {
                int ent = _snapEngine.PickEntity(space?.Snap, _cursorWorld, SnapTol * 0.6, LayerVisible);
                if (ent >= 0 && !_snap.Found)
                {
                    ref var e = ref space.Snap.Entities[ent];
                    if (e.Kind == SnapKind.Arc)
                    {
                        Vec2 a = e.Center + Vec2.FromAngle(e.A0, e.Radius);
                        Vec2 m = e.Center + Vec2.FromAngle((e.A0 + e.A1) / 2, e.Radius);
                        Vec2 b = e.Center + Vec2.FromAngle(e.A1, e.Radius);
                        Commit(ToolKind.MeasureArc, new List<Vec2> { a, m, b });
                        return;
                    }
                }
            }

            if (_tool == ToolKind.MeasureContinuous || _tool == ToolKind.MeasureArea || _tool == ToolKind.Polyline || _tool == ToolKind.CloudPolygon)
            {
                if (clickCount >= 2 && _points.Count >= 2)
                {
                    FinishOpenTool();
                    return;
                }
            }

            _points.Add(CurrentPoint());
            int need = Needed(_tool);
            if (need > 0 && _points.Count >= need)
            {
                var pts = new List<Vec2>(_points);
                _points.Clear();
                Commit(_tool, pts);
            }
            UpdateHint();
            Redraw();
        }

        private void ToolMouseMove(Point p)
        {
            if (_dragMarkup && _selected != null)
            {
                Vec2 d = _cursorWorld - _dragLast;
                _dragLast = _cursorWorld;
                for (int i = 0; i + 1 < _selected.Coords.Count; i += 2)
                {
                    _selected.Coords[i] += d.X;
                    _selected.Coords[i + 1] += d.Y;
                }
                return;
            }
            if (_tool == ToolKind.Freehand && _leftDown && _points.Count > 0)
            {
                Vec2 last = _points[_points.Count - 1];
                if (Vec2.Distance(last, _cursorWorld) * _view.Scale > 2 * Dpi) _points.Add(_cursorWorld);
                return;
            }
            if (_tool == ToolKind.MeasurePickArea)
            {
                _hoverEntity = FindAreaTarget();
                return;
            }
            if (_tool == ToolKind.LayerOff)
            {
                _hoverText = PickText(_cursorWorld);
                if (_hoverText != null)
                {
                    _hoverEntity = -1;
                    return;
                }
            }
            if (IsPickTool(_tool) || _tool == ToolKind.MeasureArc && _points.Count == 0)
            {
                _hoverEntity = _snapEngine.PickEntity(_renderer.ActiveSpace?.Snap, _cursorWorld, SnapTol, LayerVisible);
            }
        }

        private void ToolMouseUp(Point p)
        {
            if (_dragMarkup)
            {
                _dragMarkup = false;
                SaveMarkups();
                RefreshMarkupList();
                return;
            }
            if (_tool == ToolKind.Freehand)
            {
                if (_points.Count >= 2) Commit(ToolKind.Freehand, new List<Vec2>(_points));
                _points.Clear();
                return;
            }
            if (IsRectTool(_tool) && _points.Count == 1)
            {
                double moved = Math.Abs(p.X - _downPos.X) + Math.Abs(p.Y - _downPos.Y);
                if (moved > 6)
                {
                    UpdateCursor(p);
                    var pts = new List<Vec2> { _points[0], CurrentPoint() };
                    _points.Clear();
                    Commit(_tool, pts);
                }
            }
        }

        private void ToolRightClick(Point p)
        {
            if (_tool == ToolKind.None)
            {
                ShowContextMenu();
                return;
            }
            if ((Needed(_tool) < 0 && _points.Count > 0) || (_tool == ToolKind.MeasureDistance && _points.Count == 2))
            {
                FinishOpenTool();
                return;
            }
            if (_points.Count > 0)
            {
                _points.Clear();
                Redraw();
                return;
            }
            SetTool(ToolKind.None);
        }

        private void FinishOpenTool()
        {
            // 距离测量取了两点后按右键/回车：尺寸直接标在两点连线上
            if (_tool == ToolKind.MeasureDistance && _points.Count == 2)
            {
                var two = new List<Vec2>(_points);
                _points.Clear();
                Commit(_tool, two);
                UpdateHint();
                Redraw();
                return;
            }
            if (Needed(_tool) >= 0)
            {
                return;
            }
            int min = _tool == ToolKind.MeasureArea || _tool == ToolKind.CloudPolygon ? 3 : 2;
            if (_points.Count >= min)
            {
                var pts = new List<Vec2>(_points);
                // 双击会多加一个重复点
                if (pts.Count > min && Vec2.Distance(pts[pts.Count - 1], pts[pts.Count - 2]) * _view.Scale < 1) pts.RemoveAt(pts.Count - 1);
                Commit(_tool, pts);
            }
            _points.Clear();
            UpdateHint();
            Redraw();
        }

        // ------------------------------------------------------------------ 提交

        private uint StyleColor(ToolKind t) => t <= ToolKind.MeasureBatch && t >= ToolKind.MeasureDistance ? MeasureColor : _settings.MarkupColor;

        private void Commit(ToolKind tool, List<Vec2> pts)
        {
            if (_markups == null) return;
            switch (tool)
            {
                case ToolKind.ZoomWindow:
                    {
                        var b = Box2.Empty;
                        b.Add(pts[0]);
                        b.Add(pts[1]);
                        ZoomToBox(b);
                        return;
                    }
                case ToolKind.PrintArea:
                    {
                        var b = Box2.Empty;
                        b.Add(pts[0]);
                        b.Add(pts[1]);
                        var done = _printAreaPicked;
                        _printAreaPicked = null;
                        SetTool(ToolKind.None);
                        if (b.Width > 0 && b.Height > 0) done?.Invoke(b);
                        else done?.Invoke(null);
                        return;
                    }
                case ToolKind.Calibrate:
                    Calibrate(Vec2.Distance(pts[0], pts[1]));
                    return;
                case ToolKind.Text:
                case ToolKind.Leader:
                case ToolKind.Pin:
                    ShowTextInput(tool, pts);
                    return;
                case ToolKind.MeasureBatch:
                    CommitBatch(pts);
                    return;
            }

            var kind = (MarkupKind)Enum.Parse(typeof(MarkupKind), tool.ToString());
            var it = new MarkupItem
            {
                Kind = kind,
                Space = CurrentSpaceName,
                Color = StyleColor(tool),
                LineWidth = _settings.MarkupWidth,
                Filled = _settings.MarkupFill && tool is ToolKind.Rectangle or ToolKind.Circle or ToolKind.Ellipse,
            };
            it.SetPoints(pts);
            if (tool is ToolKind.Cloud or ToolKind.CloudPolygon)
            {
                it.TextHeight = 24 / _view.Scale * Dpi;
            }
            if (tool is ToolKind.DimAligned or ToolKind.DimLinear)
            {
                it.TextHeight = _settings.MarkupTextPx / _view.Scale * Dpi;
            }
            AddMarkup(it);
        }

        /// <summary>文字外框的估算尺寸：中日韩字符按 1 个字高，其余按 0.6 个字高；多行文字按行数叠加</summary>
        private static (double W, double H) TextSize(SceneText t)
        {
            var lines = t.Text.Replace("\r", string.Empty).Split('\n');
            double maxW = 0;
            foreach (var line in lines)
            {
                double w = 0;
                foreach (char ch in line) w += ch >= 0x2E80 ? 1.0 : 0.6;
                maxW = Math.Max(maxW, w);
            }
            double h = Math.Max(t.Height, 1e-9);
            return (Math.Max(maxW, 1) * h, h * (lines.Length == 1 ? 1 : lines.Length * 1.6));
        }

        /// <summary>文字外框四角，pad 为向外扩的世界坐标距离</summary>
        private static List<Vec2> TextRect(SceneText t, double pad)
        {
            var (w, h) = TextSize(t);
            Vec2 d = t.Direction.LengthSquared > 0 ? t.Direction.Normalized() : new Vec2(1, 0);
            Vec2 n = d.Perp;
            double hw = w / 2 + pad, hh = h / 2 + pad;
            Vec2 p = t.Position;
            return new List<Vec2> { p - d * hw - n * hh, p + d * hw - n * hh, p + d * hw + n * hh, p - d * hw + n * hh };
        }

        /// <summary>点选关层：文字不在捕捉几何里，先按文字外框命中；命中则关闭其图层</summary>
        private bool LayerOffText()
        {
            var txt = PickText(_cursorWorld);
            if (txt == null) return false;
            _hoverText = null;
            HideLayer(txt.Layer);
            return true;
        }

        /// <summary>找光标所在的可见文字；多个重叠时取外框最小的</summary>
        private SceneText PickText(Vec2 w)
        {
            var space = _renderer.ActiveSpace;
            if (space?.Texts == null) return null;
            double tol = SnapTol * 0.5;
            SceneText best = null;
            double bestArea = double.MaxValue;
            foreach (var t in space.Texts)
            {
                if (!LayerVisible(t.Layer)) continue;
                var (tw, th) = TextSize(t);
                Vec2 d = t.Direction.LengthSquared > 0 ? t.Direction.Normalized() : new Vec2(1, 0);
                Vec2 r = w - t.Position;
                double u = r.X * d.X + r.Y * d.Y;
                double v = r.X * d.Perp.X + r.Y * d.Perp.Y;
                if (Math.Abs(u) > tw / 2 + tol || Math.Abs(v) > th / 2 + tol) continue;
                double area = tw * th;
                if (area < bestArea)
                {
                    bestArea = area;
                    best = t;
                }
            }
            return best;
        }

        private void CommitPick(int ent)
        {
            var g = _renderer.ActiveSpace.Snap;
            ref var e = ref g.Entities[ent];
            if (_tool == ToolKind.LayerOff)
            {
                HideLayer(e.Layer);
                return;
            }
            if (_tool == ToolKind.MeasureRadius)
            {
                if (e.Kind != SnapKind.Circle && e.Kind != SnapKind.Arc)
                {
                    StatusText.Text = "请点击圆或圆弧";
                    return;
                }
                Vec2 dir = (_cursorWorld - e.Center);
                Vec2 on = e.Center + (dir.LengthSquared > 1e-24 ? dir.Normalized() : new Vec2(1, 0)) * e.Radius;
                var it = new MarkupItem { Kind = MarkupKind.MeasureRadius, Space = CurrentSpaceName, Color = MeasureColor, LineWidth = _settings.MarkupWidth };
                it.SetPoints(new[] { e.Center, on });
                AddMarkup(it);
                return;
            }
            // 点选长度
            var pts = new List<Vec2>();
            for (int i = 0; i < e.Count; i++) pts.Add(g.Points[e.Start + i]);
            var m = new MarkupItem
            {
                Kind = MarkupKind.MeasurePick,
                Space = CurrentSpaceName,
                Color = MeasureColor,
                LineWidth = _settings.MarkupWidth,
                Value = e.Length,
                Value2 = e.Closed ? e.Area : 0,
                Filled = e.Closed,
                Text = e.TypeName,
            };
            m.SetPoints(pts);
            AddMarkup(m);
        }

        private int _pickAreaCount;
        private double _pickAreaSum, _pickAreaPerim;

        /// <summary>点选面积的目标图形（光标处的边线，或包含光标的最小闭合图形）</summary>
        private int FindAreaTarget()
        {
            var space = _renderer.ActiveSpace;
            if (space?.Snap == null) return -1;
            return AreaPick.Find(space.Snap, _snapEngine, _cursorWorld, SnapTol, space.Extents, LayerVisible);
        }

        /// <summary>点选面积：生成面积标注，并在状态栏累计本次点选的合计</summary>
        private void CommitPickArea(int ent)
        {
            var g = _renderer.ActiveSpace.Snap;
            var e = g.Entities[ent];
            var pts = new List<Vec2>(e.Count);
            for (int i = 0; i < e.Count; i++) pts.Add(g.Points[e.Start + i]);
            if (pts.Count > 3 && Vec2.Distance(pts[0], pts[pts.Count - 1]) < 1e-9) pts.RemoveAt(pts.Count - 1);
            double area = AreaPick.Area(g, e), perim = AreaPick.Perimeter(g, e);
            var m = new MarkupItem
            {
                Kind = MarkupKind.MeasurePickArea,
                Space = CurrentSpaceName,
                Color = MeasureColor,
                LineWidth = _settings.MarkupWidth,
                Value = area,
                Value2 = perim,
                Text = e.TypeName,
            };
            m.SetPoints(pts);
            AddMarkup(m);
            _pickAreaCount++;
            _pickAreaSum += area;
            _pickAreaPerim += perim;
            var ms = _markups.Measure;
            StatusText.Text = _pickAreaCount == 1
                ? "点选面积：" + MeasureCalc.Summary(m, ms)
                : $"点选面积：已选 {_pickAreaCount} 个，合计 面积 {ms.FormatArea(_pickAreaSum)}  周长 {ms.FormatLength(_pickAreaPerim)}（本次 {ms.FormatArea(area)}）";
            UpdateHint();
        }

        private void CommitBatch(List<Vec2> pts)
        {
            var g = _renderer.ActiveSpace?.Snap;
            var box = Box2.Empty;
            box.Add(pts[0]);
            box.Add(pts[1]);
            bool crossing = pts[1].X < pts[0].X;
            var ents = _snapEngine.SelectInBox(g, box, LayerVisible, crossing);
            double len = 0, area = 0;
            int n = 0;
            foreach (int id in ents)
            {
                ref var e = ref g.Entities[id];
                len += e.Length;
                if (e.Closed) area += e.Area;
                n++;
            }
            var it = new MarkupItem
            {
                Kind = MarkupKind.MeasureBatch,
                Space = CurrentSpaceName,
                Color = MeasureColor,
                LineWidth = 1,
                Value = len,
                Value2 = area,
                Text = $"共 {n} 个对象",
            };
            it.SetPoints(pts);
            AddMarkup(it);
        }

        private void AddMarkup(MarkupItem it)
        {
            PushUndo();
            _markups.Items.Add(it);
            SaveMarkups();
            RefreshMarkupList();
            if (it.IsMeasure)
            {
                StatusText.Text = MarkupItem.KindName(it.Kind) + "：" + MeasureCalc.Summary(it, _markups.Measure);
            }
            Redraw();
        }

        // ------------------------------------------------------------------ 文字输入

        private void ShowTextInput(ToolKind tool, List<Vec2> pts)
        {
            _pendingText = (tool, pts);
            TextInputTitle.Text = tool == ToolKind.Pin ? "图钉说明（可留空）" : "输入批注文字";
            TextInputField.Text = string.Empty;
            var sp = ToScreenDip(pts[pts.Count - 1]);
            double x = Math.Min(Math.Max(0, sp.X + 12), Math.Max(0, ViewHost.ActualWidth - 260));
            double y = Math.Min(Math.Max(0, sp.Y + 12), Math.Max(0, ViewHost.ActualHeight - 140));
            Canvas.SetLeft(TextInputBox, x);
            Canvas.SetTop(TextInputBox, y);
            TextInputBox.Visibility = Visibility.Visible;
            TextInputField.Focus();
        }

        private void TextInput_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0)
            {
                TextInputOk_Click(null, null);
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.Escape)
            {
                TextInputCancel_Click(null, null);
                e.Handled = true;
            }
        }

        private void TextInputOk_Click(object sender, RoutedEventArgs e)
        {
            var (tool, pts) = _pendingText;
            TextInputBox.Visibility = Visibility.Collapsed;
            _pendingText = default;
            string text = TextInputField.Text?.TrimEnd();
            if (pts == null) return;
            if (string.IsNullOrEmpty(text) && tool != ToolKind.Pin)
            {
                Gl.Focus();
                return;
            }
            var it = new MarkupItem
            {
                Kind = (MarkupKind)Enum.Parse(typeof(MarkupKind), tool.ToString()),
                Space = CurrentSpaceName,
                Color = _settings.MarkupColor,
                LineWidth = _settings.MarkupWidth,
                Text = text,
                TextHeight = _settings.MarkupTextPx / _view.Scale * Dpi,
                Filled = _settings.MarkupFill,
            };
            it.SetPoints(pts);
            AddMarkup(it);
            Gl.Focus();
        }

        private void TextInputCancel_Click(object sender, RoutedEventArgs e)
        {
            TextInputBox.Visibility = Visibility.Collapsed;
            _pendingText = default;
            Gl.Focus();
        }

        // ------------------------------------------------------------------ 选择、撤销

        private MarkupItem HitMarkup(Vec2 w)
        {
            if (_markups == null || _hideMarkups) return null;
            double tol = 6 * Dpi / _view.Scale;
            MarkupItem best = null;
            double bestD = double.MaxValue;
            foreach (var it in _markups.InSpace(CurrentSpaceName))
            {
                double d = MarkupGeometry.DistanceTo(it, w);
                if (it.Kind == MarkupKind.Text || it.Kind == MarkupKind.Pin)
                {
                    // 文字按包围范围粗略命中
                    double h = it.TextHeight > 0 ? it.TextHeight : 14 / _view.Scale;
                    var p0 = it.P(0);
                    int lines = (it.Text ?? "").Split('\n').Length;
                    double wlen = (it.Text ?? "").Split('\n').Max(s => s.Length) * h;
                    if (w.X >= p0.X - tol && w.X <= p0.X + wlen + tol && w.Y >= p0.Y - h * 1.4 * (lines - 1) - tol && w.Y <= p0.Y + h * 1.4 + tol) d = 0;
                }
                if (d < bestD)
                {
                    bestD = d;
                    best = it;
                }
            }
            return bestD <= tol ? best : null;
        }

        private void DeleteSelected()
        {
            if (_selected == null || _markups == null) return;
            PushUndo();
            _markups.Items.Remove(_selected);
            _selected = null;
            SaveMarkups();
            RefreshMarkupList();
            Redraw();
        }

        private void DeleteSelected_Click(object sender, RoutedEventArgs e) => DeleteSelected();

        private void PushUndo()
        {
            if (_markups == null) return;
            _undo.Add(_markups.Items.Select(i => i.Clone()).ToList());
            if (_undo.Count > 100) _undo.RemoveAt(0);
            _redo.Clear();
        }

        private void Undo()
        {
            if (_markups == null || _undo.Count == 0) return;
            _redo.Add(_markups.Items.Select(i => i.Clone()).ToList());
            _markups.Items = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            _selected = null;
            SaveMarkups();
            RefreshMarkupList();
            Redraw();
        }

        private void Redo()
        {
            if (_markups == null || _redo.Count == 0) return;
            _undo.Add(_markups.Items.Select(i => i.Clone()).ToList());
            _markups.Items = _redo[_redo.Count - 1];
            _redo.RemoveAt(_redo.Count - 1);
            _selected = null;
            SaveMarkups();
            RefreshMarkupList();
            Redraw();
        }

        private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
        private void Redo_Click(object sender, RoutedEventArgs e) => Redo();

        private void HideMarkups_Click(object sender, RoutedEventArgs e)
        {
            _hideMarkups = HideMarkupsToggle.IsChecked == true;
            Redraw();
        }

        private void ClearAll_Click(object sender, RoutedEventArgs e)
        {
            if (_markups == null || _markups.Items.Count == 0) return;
            if (MessageBox.Show(this, "清空本图的全部测量和批注？（可撤销）", "清空批注", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            PushUndo();
            _markups.Items.Clear();
            _selected = null;
            SaveMarkups();
            RefreshMarkupList();
            Redraw();
        }

        private void ClearMeasures_Click(object sender, RoutedEventArgs e)
        {
            if (_markups == null) return;
            PushUndo();
            _markups.Items.RemoveAll(i => i.IsMeasure);
            _selected = null;
            SaveMarkups();
            RefreshMarkupList();
            Redraw();
        }

        // ------------------------------------------------------------------ 叠加层

        private void BuildOverlay()
        {
            var space = _renderer.ActiveSpace;
            if (space == null) return;
            var ob = new OverlayBuilder(_overlay, _view, space.Origin);
            bool light = _renderer.Settings.IsLightBackground;
            if (_markups != null && !_hideMarkups)
            {
                foreach (var it in _markups.InSpace(space.Name))
                {
                    MarkupPainter.Paint(ob, it, _markups.Measure, ReferenceEquals(it, _selected), light);
                }
            }

            PaintMarks(ob);

            // 点选关层：悬停文字高亮
            if (_hoverText != null && _tool == ToolKind.LayerOff)
            {
                var rect = TextRect(_hoverText, 0);
                ob.FillPolygon(rect, OverlayBuilder.Rgb(0x00E5FF, 50));
                ob.Polyline(rect, true, OverlayBuilder.Rgb(0x00E5FF), 2);
            }

            // 悬停对象高亮
            if (_hoverEntity >= 0 && space.Snap != null && _hoverEntity < space.Snap.Entities.Count)
            {
                ref var e = ref space.Snap.Entities[_hoverEntity];
                var pts = new List<Vec2>(e.Count);
                for (int i = 0; i < e.Count; i++) pts.Add(space.Snap.Points[e.Start + i]);
                bool closedShape = AreaPick.IsClosedShape(space.Snap, e);
                if (_tool == ToolKind.MeasurePickArea && closedShape && pts.Count >= 3) ob.FillPolygon(pts, OverlayBuilder.Rgb(0x00E5FF, 50));
                ob.Polyline(pts, closedShape && e.Kind != SnapKind.Arc, OverlayBuilder.Rgb(0x00E5FF), 3);
            }

            // 绘制中的预览
            if (_cursorInView && _tool != ToolKind.None && _tool != ToolKind.Select && _markups != null)
            {
                var cur = _tool == ToolKind.Freehand ? _cursorWorld : CurrentPoint();
                var pts = new List<Vec2>(_points);
                if (_tool != ToolKind.Freehand && pts.Count > 0) pts.Add(cur);
                if (pts.Count >= 2 || (_tool == ToolKind.MeasureArea && pts.Count >= 2))
                {
                    var preview = PreviewItem(pts);
                    if (preview != null) MarkupPainter.Paint(ob, preview, _markups.Measure, false, light);
                }
                else if (_points.Count == 1)
                {
                    ob.Disc(_points[0], ob.Px(3), OverlayBuilder.Rgb(StyleColor(_tool)), 8);
                }
            }

            // 捕捉标记（屏幕空间）
            if (_cursorInView && _snap.Found)
            {
                var s = _view.WorldToScreen(_snap.Point);
                double r = 7 * Dpi;
                uint c = OverlayBuilder.Rgb(0x34E35B);
                switch (_snap.Mode)
                {
                    case SnapModes.Endpoint:
                    case SnapModes.Node:
                        ob.ScreenRect(s.X - r, s.Y - r, s.X + r, s.Y + r, c);
                        break;
                    case SnapModes.Midpoint:
                        ob.ScreenLine(s.X - r, s.Y + r, s.X + r, s.Y + r, c);
                        ob.ScreenLine(s.X + r, s.Y + r, s.X, s.Y - r, c);
                        ob.ScreenLine(s.X, s.Y - r, s.X - r, s.Y + r, c);
                        break;
                    case SnapModes.Center:
                        for (int i = 0; i < 16; i++)
                        {
                            double a0 = Math.PI * 2 * i / 16, a1 = Math.PI * 2 * (i + 1) / 16;
                            ob.ScreenLine(s.X + r * Math.Cos(a0), s.Y + r * Math.Sin(a0), s.X + r * Math.Cos(a1), s.Y + r * Math.Sin(a1), c);
                        }
                        break;
                    case SnapModes.Intersection:
                        ob.ScreenLine(s.X - r, s.Y - r, s.X + r, s.Y + r, c);
                        ob.ScreenLine(s.X - r, s.Y + r, s.X + r, s.Y - r, c);
                        break;
                    case SnapModes.Perpendicular:
                        ob.ScreenLine(s.X - r, s.Y + r, s.X + r, s.Y + r, c);
                        ob.ScreenLine(s.X - r, s.Y + r, s.X - r, s.Y - r, c);
                        ob.ScreenLine(s.X - r, s.Y, s.X, s.Y, c);
                        ob.ScreenLine(s.X, s.Y, s.X, s.Y + r, c);
                        break;
                    case SnapModes.Quadrant:
                        ob.ScreenLine(s.X, s.Y - r, s.X + r, s.Y, c);
                        ob.ScreenLine(s.X + r, s.Y, s.X, s.Y + r, c);
                        ob.ScreenLine(s.X, s.Y + r, s.X - r, s.Y, c);
                        ob.ScreenLine(s.X - r, s.Y, s.X, s.Y - r, c);
                        break;
                    default:
                        ob.ScreenLine(s.X - r, s.Y - r, s.X + r, s.Y + r, c);
                        ob.ScreenLine(s.X - r, s.Y + r, s.X + r, s.Y - r, c);
                        ob.ScreenLine(s.X - r, s.Y - r, s.X + r, s.Y - r, c);
                        ob.ScreenLine(s.X - r, s.Y + r, s.X + r, s.Y + r, c);
                        break;
                }
                ob.Text(_snap.Name, _snap.Point + new Vec2(ob.Px(12), -ob.Px(22)), ob.Px(12), c, 0, TextAnchor.Left, false,
                    light ? OverlayBuilder.Rgb(0xFFFFFF, 200) : OverlayBuilder.Rgb(0x000000, 160));
            }

            // 十字光标
            if (_cursorInView && _tool != ToolKind.None && _tool != ToolKind.Select)
            {
                var s = _view.WorldToScreen(_cursorWorld);
                uint cc = light ? OverlayBuilder.Rgb(0x404040) : OverlayBuilder.Rgb(0xC8C8C8);
                double L = 18 * Dpi;
                ob.ScreenLine(s.X - L, s.Y, s.X + L, s.Y, cc);
                ob.ScreenLine(s.X, s.Y - L, s.X, s.Y + L, cc);
                double b = 4 * Dpi;
                ob.ScreenRect(s.X - b, s.Y - b, s.X + b, s.Y + b, cc);
            }
        }

        private MarkupItem PreviewItem(List<Vec2> pts)
        {
            ToolKind t = _tool;
            if (t == ToolKind.ZoomWindow || t == ToolKind.MeasureBatch || t == ToolKind.PrintArea)
            {
                var it0 = new MarkupItem { Kind = MarkupKind.Rectangle, Color = 0x2D8CF0, LineWidth = 1 };
                it0.SetPoints(pts);
                return it0;
            }
            if (t == ToolKind.Calibrate) t = ToolKind.MeasureDistance;
            if (t == ToolKind.Text || t == ToolKind.Pin) return null;
            if (t == ToolKind.Leader)
            {
                var it1 = new MarkupItem { Kind = MarkupKind.Arrow, Color = _settings.MarkupColor, LineWidth = _settings.MarkupWidth };
                it1.SetPoints(new[] { pts[1], pts[0] });
                return it1;
            }
            if (!Enum.TryParse<MarkupKind>(t.ToString(), out var kind)) return null;
            // 未取够点时用较简单的形态预览
            if ((kind == MarkupKind.MeasureAngle) && pts.Count == 2)
            {
                kind = MarkupKind.Line;
            }
            if ((kind == MarkupKind.MeasureLinear || kind == MarkupKind.DimAligned || kind == MarkupKind.DimLinear) && pts.Count == 2)
            {
                kind = kind == MarkupKind.MeasureLinear ? MarkupKind.MeasureDistance : kind;
            }
            if (kind == MarkupKind.MeasureArc && pts.Count == 2) kind = MarkupKind.Line;
            if (kind == MarkupKind.MeasureArea && pts.Count == 2) kind = MarkupKind.MeasureDistance;
            if (kind == MarkupKind.CloudPolygon && pts.Count == 2) kind = MarkupKind.Line;
            var it = new MarkupItem
            {
                Kind = kind,
                Color = StyleColor(_tool),
                LineWidth = _settings.MarkupWidth,
                TextHeight = kind is MarkupKind.Cloud or MarkupKind.CloudPolygon ? 24 / _view.Scale * Dpi : _settings.MarkupTextPx / _view.Scale * Dpi,
                Filled = _settings.MarkupFill && kind is MarkupKind.Rectangle or MarkupKind.Circle or MarkupKind.Ellipse,
            };
            it.SetPoints(pts);
            return it;
        }
    }
}
