using System;
using System.Collections.Generic;
using System.Linq;
using CadViewer.Core.Geometry;

namespace CadViewer.Core.Markup
{
    /// <summary>批注的几何轮廓（世界坐标），用于绘制和点选命中测试</summary>
    public static class MarkupGeometry
    {
        /// <summary>云线：沿折线生成连续外凸圆弧</summary>
        public static List<Vec2> CloudPath(IReadOnlyList<Vec2> poly, bool closed, double arcLen)
        {
            var res = new List<Vec2>();
            if (poly.Count < 2 || arcLen <= 0) return res;
            // 判断方向，让圆弧向外凸
            double area = closed ? Curves.SignedArea(poly) : 1;
            double bulge = area >= 0 ? -0.6 : 0.6;
            int n = poly.Count;
            int segCount = closed ? n : n - 1;
            res.Add(poly[0]);
            for (int s = 0; s < segCount; s++)
            {
                Vec2 a = poly[s], b = poly[(s + 1) % n];
                double len = Vec2.Distance(a, b);
                int k = Math.Max(1, (int)Math.Round(len / arcLen));
                for (int i = 0; i < k; i++)
                {
                    Vec2 p0 = Vec2.Lerp(a, b, (double)i / k);
                    Vec2 p1 = Vec2.Lerp(a, b, (double)(i + 1) / k);
                    Curves.Bulge(res, p0, p1, bulge);
                }
            }
            return res;
        }

        public static List<Vec2> RectPoints(Vec2 a, Vec2 b)
        {
            return new List<Vec2> { new Vec2(a.X, a.Y), new Vec2(b.X, a.Y), new Vec2(b.X, b.Y), new Vec2(a.X, b.Y) };
        }

        public static List<Vec2> EllipsePoints(Vec2 a, Vec2 b, int segs = 72)
        {
            Vec2 c = (a + b) * 0.5;
            double rx = Math.Abs(b.X - a.X) / 2, ry = Math.Abs(b.Y - a.Y) / 2;
            var res = new List<Vec2>(segs);
            for (int i = 0; i < segs; i++)
            {
                double t = Math.PI * 2 * i / segs;
                res.Add(new Vec2(c.X + rx * Math.Cos(t), c.Y + ry * Math.Sin(t)));
            }
            return res;
        }

        public static List<Vec2> CirclePoints(Vec2 c, double r, int segs = 72)
        {
            var res = new List<Vec2>(segs);
            for (int i = 0; i < segs; i++) res.Add(c + Vec2.FromAngle(Math.PI * 2 * i / segs, r));
            return res;
        }

        /// <summary>对齐标注：根据第三点求尺寸线偏移</summary>
        public static void AlignedDim(Vec2 a, Vec2 b, Vec2 pos, out Vec2 da, out Vec2 db)
        {
            Vec2 d = b - a;
            double l = d.Length;
            if (l < 1e-300)
            {
                da = a;
                db = b;
                return;
            }
            Vec2 n = d.Perp / l;
            double off = Vec2.Dot(pos - a, n);
            da = a + n * off;
            db = b + n * off;
        }

        /// <summary>线性标注：水平或垂直尺寸线端点</summary>
        public static void LinearDim(Vec2 a, Vec2 b, Vec2 pos, out Vec2 da, out Vec2 db)
        {
            if (MeasureCalc.LinearIsHorizontal(a, b, pos))
            {
                da = new Vec2(a.X, pos.Y);
                db = new Vec2(b.X, pos.Y);
            }
            else
            {
                da = new Vec2(pos.X, a.Y);
                db = new Vec2(pos.X, b.Y);
            }
        }

        /// <summary>返回用于命中测试的折线集合（不含文字）</summary>
        public static List<(List<Vec2> pts, bool closed)> Outlines(MarkupItem it)
        {
            var p = it.Points().ToList();
            var res = new List<(List<Vec2>, bool)>();
            if (p.Count == 0) return res;
            switch (it.Kind)
            {
                case MarkupKind.MeasureRectArea:
                case MarkupKind.Rectangle:
                case MarkupKind.MeasureBatch:
                    if (p.Count >= 2) res.Add((RectPoints(p[0], p[1]), true));
                    break;
                case MarkupKind.Cloud:
                    if (p.Count >= 2) res.Add((RectPoints(p[0], p[1]), true));
                    break;
                case MarkupKind.Circle:
                    if (p.Count >= 2) res.Add((CirclePoints(p[0], Vec2.Distance(p[0], p[1])), true));
                    break;
                case MarkupKind.Ellipse:
                    if (p.Count >= 2) res.Add((EllipsePoints(p[0], p[1]), true));
                    break;
                case MarkupKind.MeasureArea:
                case MarkupKind.MeasurePickArea:
                case MarkupKind.CloudPolygon:
                    res.Add((p, true));
                    break;
                case MarkupKind.MeasureLinear:
                case MarkupKind.DimLinear:
                    if (p.Count >= 3)
                    {
                        LinearDim(p[0], p[1], p[2], out var da, out var db);
                        res.Add((new List<Vec2> { p[0], da, db, p[1] }, false));
                    }
                    else res.Add((p, false));
                    break;
                case MarkupKind.MeasureDistance:
                case MarkupKind.DimAligned:
                    if (p.Count >= 3)
                    {
                        AlignedDim(p[0], p[1], p[2], out var da, out var db);
                        res.Add((new List<Vec2> { p[0], da, db, p[1] }, false));
                    }
                    else res.Add((p, false));
                    break;
                case MarkupKind.MeasureArc:
                    if (p.Count >= 3 && MeasureCalc.ArcFrom3(p[0], p[1], p[2], out var c, out double r, out double a0, out double sw))
                    {
                        var arc = new List<Vec2>();
                        Curves.Arc(arc, c, r, a0, sw);
                        res.Add((arc, false));
                    }
                    break;
                case MarkupKind.Text:
                case MarkupKind.Pin:
                case MarkupKind.MeasureCoordinate:
                    res.Add((p, false));
                    break;
                default:
                    res.Add((p, false));
                    break;
            }
            return res;
        }

        public static double DistanceTo(MarkupItem it, Vec2 q)
        {
            double best = double.MaxValue;
            foreach (var (pts, closed) in Outlines(it))
            {
                if (pts.Count == 1) best = Math.Min(best, Vec2.Distance(pts[0], q));
                for (int i = 0; i + 1 < pts.Count; i++) best = Math.Min(best, SegDist(pts[i], pts[i + 1], q));
                if (closed && pts.Count > 2) best = Math.Min(best, SegDist(pts[pts.Count - 1], pts[0], q));
                if (closed && pts.Count > 2 && it.Filled && PointInPolygon(pts, q)) best = 0;
            }
            return best;
        }

        public static double SegDist(Vec2 a, Vec2 b, Vec2 p)
        {
            Vec2 d = b - a;
            double l2 = d.LengthSquared;
            double t = l2 < 1e-30 ? 0 : Math.Clamp(Vec2.Dot(p - a, d) / l2, 0, 1);
            return Vec2.Distance(a + d * t, p);
        }

        public static bool PointInPolygon(IReadOnlyList<Vec2> poly, Vec2 p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) &&
                    p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X)
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        public static Box2 Bounds(MarkupItem it)
        {
            var b = Box2.Empty;
            foreach (var (pts, _) in Outlines(it))
            {
                foreach (var q in pts) b.Add(q);
            }
            return b;
        }
    }
}
