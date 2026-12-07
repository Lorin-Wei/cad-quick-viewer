using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CadViewer.Core.Geometry;

namespace CadViewer.Core.Markup
{
    /// <summary>测量计算：由批注的控制点计算长度、面积、角度等，并生成显示文字</summary>
    public static class MeasureCalc
    {
        public static double PolylineLength(IReadOnlyList<Vec2> p, bool closed)
        {
            double l = 0;
            for (int i = 0; i + 1 < p.Count; i++) l += Vec2.Distance(p[i], p[i + 1]);
            if (closed && p.Count > 2) l += Vec2.Distance(p[p.Count - 1], p[0]);
            return l;
        }

        public static double PolygonArea(IReadOnlyList<Vec2> p)
        {
            return Math.Abs(Curves.SignedArea(p));
        }

        public static Vec2 Centroid(IReadOnlyList<Vec2> p)
        {
            double a = 0, cx = 0, cy = 0;
            int n = p.Count;
            for (int i = 0; i < n; i++)
            {
                Vec2 u = p[i], v = p[(i + 1) % n];
                double cr = u.X * v.Y - v.X * u.Y;
                a += cr;
                cx += (u.X + v.X) * cr;
                cy += (u.Y + v.Y) * cr;
            }
            if (Math.Abs(a) < 1e-18)
            {
                double sx = 0, sy = 0;
                foreach (var q in p)
                {
                    sx += q.X;
                    sy += q.Y;
                }
                return n > 0 ? new Vec2(sx / n, sy / n) : default;
            }
            return new Vec2(cx / (3 * a), cy / (3 * a));
        }

        /// <summary>三点角度（顶点 v，两臂 a、b），返回 0..π</summary>
        public static double Angle(Vec2 v, Vec2 a, Vec2 b)
        {
            Vec2 u = a - v, w = b - v;
            if (u.LengthSquared < 1e-24 || w.LengthSquared < 1e-24) return 0;
            double c = Vec2.Dot(u, w) / (u.Length * w.Length);
            return Math.Acos(Math.Clamp(c, -1, 1));
        }

        /// <summary>线性标注：返回 true 表示测水平距离</summary>
        public static bool LinearIsHorizontal(Vec2 a, Vec2 b, Vec2 pos)
        {
            // 同 AutoCAD：光标在两点的左右范围之内、移到上方或下方 → 水平尺寸；在上下范围之内、移到左右 → 垂直尺寸。
            // 只按光标超出两点所围矩形的方向判断，稍微移出一点就能拉出尺寸线
            double x0 = Math.Min(a.X, b.X), x1 = Math.Max(a.X, b.X);
            double y0 = Math.Min(a.Y, b.Y), y1 = Math.Max(a.Y, b.Y);
            double outX = pos.X < x0 ? x0 - pos.X : pos.X > x1 ? pos.X - x1 : 0;
            double outY = pos.Y < y0 ? y0 - pos.Y : pos.Y > y1 ? pos.Y - y1 : 0;
            if (outY > outX) return true;
            if (outX > outY) return false;
            // 在矩形内部（或刚好在角上）：按两点的主要方向
            return (x1 - x0) >= (y1 - y0);
        }

        /// <summary>弧长（三点：起点、弧上一点、终点）</summary>
        public static bool ArcFrom3(Vec2 a, Vec2 m, Vec2 b, out Vec2 center, out double r, out double a0, out double sweep)
        {
            a0 = sweep = 0;
            if (!Curves.CircleFrom3(a, m, b, out center, out r)) return false;
            a0 = (a - center).Angle;
            double am = (m - center).Angle, a1 = (b - center).Angle;
            double s = Scene.SnapGeometry.NormalizeSweep(a1 - a0);
            double sm = Scene.SnapGeometry.NormalizeSweep(am - a0);
            sweep = sm <= s ? s : s - Math.PI * 2;
            return true;
        }

        /// <summary>生成测量结果文字（可能多行）</summary>
        public static string Label(MarkupItem it, MeasureSettings ms)
        {
            var pts = it.Points().ToList();
            switch (it.Kind)
            {
                case MarkupKind.MeasureDistance:
                case MarkupKind.DimAligned:
                    if (pts.Count < 2) return string.Empty;
                    return ms.FormatLength(Vec2.Distance(pts[0], pts[1]));
                case MarkupKind.MeasureLinear:
                case MarkupKind.DimLinear:
                    {
                        if (pts.Count < 2) return string.Empty;
                        Vec2 pos = pts.Count > 2 ? pts[2] : pts[1];
                        bool hz = LinearIsHorizontal(pts[0], pts[1], pos);
                        double v = hz ? Math.Abs(pts[1].X - pts[0].X) : Math.Abs(pts[1].Y - pts[0].Y);
                        return ms.FormatLength(v);
                    }
                case MarkupKind.MeasureContinuous:
                    return "总长 " + ms.FormatLength(PolylineLength(pts, false));
                case MarkupKind.MeasureArea:
                    if (pts.Count < 3) return string.Empty;
                    return "面积 " + ms.FormatArea(PolygonArea(pts)) + "\n周长 " + ms.FormatLength(PolylineLength(pts, true));
                case MarkupKind.MeasureRectArea:
                    {
                        if (pts.Count < 2) return string.Empty;
                        double w = Math.Abs(pts[1].X - pts[0].X), h = Math.Abs(pts[1].Y - pts[0].Y);
                        return "面积 " + ms.FormatArea(w * h) + "\n周长 " + ms.FormatLength(2 * (w + h)) + "\n" + ms.FormatLength(w) + " × " + ms.FormatLength(h);
                    }
                case MarkupKind.MeasureAngle:
                    if (pts.Count < 3) return string.Empty;
                    return MeasureSettings.FormatAngle(Angle(pts[0], pts[1], pts[2]));
                case MarkupKind.MeasureCoordinate:
                    if (pts.Count < 1) return string.Empty;
                    return "X=" + pts[0].X.ToString("F" + ms.Decimals, CultureInfo.InvariantCulture) + "\nY=" + pts[0].Y.ToString("F" + ms.Decimals, CultureInfo.InvariantCulture);
                case MarkupKind.MeasureArc:
                    {
                        if (pts.Count < 3) return string.Empty;
                        if (!ArcFrom3(pts[0], pts[1], pts[2], out _, out double r, out _, out double sw)) return string.Empty;
                        return "弧长 " + ms.FormatLength(Math.Abs(sw) * r) + "\nR=" + ms.FormatLength(r);
                    }
                case MarkupKind.MeasureRadius:
                    {
                        if (pts.Count < 2) return string.Empty;
                        double r = Vec2.Distance(pts[0], pts[1]);
                        return "R=" + ms.FormatLength(r) + "\nD=" + ms.FormatLength(2 * r);
                    }
                case MarkupKind.MeasurePick:
                    {
                        string s = "长度 " + ms.FormatLength(it.Value);
                        if (it.Value2 > 0) s += "\n面积 " + ms.FormatArea(it.Value2);
                        if (!string.IsNullOrEmpty(it.Text)) s = it.Text + "\n" + s;
                        return s;
                    }
                case MarkupKind.MeasurePickArea:
                    {
                        string s = "面积 " + ms.FormatArea(it.Value) + "\n周长 " + ms.FormatLength(it.Value2);
                        return string.IsNullOrEmpty(it.Text) ? s : it.Text + "\n" + s;
                    }
                case MarkupKind.MeasureBatch:
                    return $"{it.Text}\n总长 {ms.FormatLength(it.Value)}" + (it.Value2 > 0 ? "\n总面积 " + ms.FormatArea(it.Value2) : string.Empty);
                default:
                    return it.Text ?? string.Empty;
            }
        }

        /// <summary>用于结果列表 / 导出的单行文字</summary>
        public static string Summary(MarkupItem it, MeasureSettings ms)
        {
            return Label(it, ms).Replace("\n", "  ");
        }
    }
}
