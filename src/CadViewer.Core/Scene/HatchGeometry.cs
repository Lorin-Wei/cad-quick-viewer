using System;
using System.Collections.Generic;
using ACadSharp.Entities;
using CadViewer.Core.Geometry;

namespace CadViewer.Core.Scene
{
    /// <summary>填充边界离散与图案线生成（在填充的 OCS 平面内计算）</summary>
    public static class HatchGeometry
    {
        /// <summary>把所有边界环离散成折线（OCS 二维坐标）</summary>
        public static List<Vec2[]> BuildLoops(Hatch hatch)
        {
            var loops = new List<Vec2[]>();
            foreach (var path in hatch.Paths)
            {
                var pts = new List<Vec2>();
                foreach (var edge in path.Edges)
                {
                    AppendEdge(pts, edge);
                }
                // 去掉重复的闭合点
                if (pts.Count > 2 && (pts[0] - pts[pts.Count - 1]).Length < 1e-9)
                {
                    pts.RemoveAt(pts.Count - 1);
                }
                if (pts.Count >= 3)
                {
                    loops.Add(pts.ToArray());
                }
            }
            return loops;
        }

        private static void AddPt(List<Vec2> pts, Vec2 p)
        {
            if (pts.Count > 0 && (pts[pts.Count - 1] - p).LengthSquared < 1e-20) return;
            pts.Add(p);
        }

        private static void AppendEdge(List<Vec2> pts, Hatch.BoundaryPath.Edge edge)
        {
            switch (edge)
            {
                case Hatch.BoundaryPath.Polyline pl:
                    {
                        var v = pl.Vertices;
                        int n = v.Count;
                        if (n == 0) return;
                        var tmp = new List<Vec2>();
                        for (int i = 0; i < n; i++)
                        {
                            Vec2 p0 = new Vec2(v[i].X, v[i].Y);
                            if (i == 0) AddPt(pts, p0);
                            bool last = i == n - 1;
                            if (last && !pl.IsClosed) break;
                            Vec2 p1 = last ? new Vec2(v[0].X, v[0].Y) : new Vec2(v[i + 1].X, v[i + 1].Y);
                            tmp.Clear();
                            Curves.Bulge(tmp, p0, p1, v[i].Z);
                            foreach (var p in tmp) AddPt(pts, p);
                        }
                        break;
                    }
                case Hatch.BoundaryPath.Line ln:
                    AddPt(pts, new Vec2(ln.Start.X, ln.Start.Y));
                    AddPt(pts, new Vec2(ln.End.X, ln.End.Y));
                    break;
                case Hatch.BoundaryPath.Arc arc:
                    {
                        var tmp = ArcEdgePoints(arc, pts.Count > 0 ? pts[pts.Count - 1] : (Vec2?)null);
                        foreach (var p in tmp) AddPt(pts, p);
                        break;
                    }
                case Hatch.BoundaryPath.Ellipse el:
                    {
                        var tmp = EllipseEdgePoints(el, pts.Count > 0 ? pts[pts.Count - 1] : (Vec2?)null);
                        foreach (var p in tmp) AddPt(pts, p);
                        break;
                    }
                case Hatch.BoundaryPath.Spline sp:
                    {
                        var tmp = new List<Vec2>();
                        if (sp.ControlPoints.Count >= 2)
                        {
                            var ctrl = new List<Vec2>();
                            var w = new List<double>();
                            foreach (var c in sp.ControlPoints)
                            {
                                ctrl.Add(new Vec2(c.X, c.Y));
                                w.Add(sp.IsRational && c.Z > 0 ? c.Z : 1);
                            }
                            Curves.Nurbs(tmp, ctrl, w, sp.Knots, sp.Degree);
                        }
                        else
                        {
                            foreach (var f in sp.FitPoints) tmp.Add(new Vec2(f.X, f.Y));
                        }
                        foreach (var p in tmp) AddPt(pts, p);
                        break;
                    }
            }
        }

        /// <summary>
        /// 圆弧边：顺时针边在 DXF/DWG 中存的是镜像角度。两种解释都算一遍，取与上一点连接更好的那种。
        /// </summary>
        private static List<Vec2> ArcEdgePoints(Hatch.BoundaryPath.Arc arc, Vec2? prev)
        {
            Vec2 c = new Vec2(arc.Center.X, arc.Center.Y);
            double r = arc.Radius;
            double s = arc.StartAngle, e = arc.EndAngle;
            var a = new List<Vec2>();
            if (arc.CounterClockWise)
            {
                double sw = SnapGeometry.NormalizeSweep(e - s);
                if (Math.Abs(e - s) >= Math.PI * 2 - 1e-9) sw = Math.PI * 2;
                Curves.Arc(a, c, r, s, sw);
                return a;
            }
            // 解释一：角度取负后顺时针
            double sw1 = SnapGeometry.NormalizeSweep(e - s);
            if (Math.Abs(e - s) >= Math.PI * 2 - 1e-9) sw1 = Math.PI * 2;
            Curves.Arc(a, c, r, -s, -sw1);
            if (prev == null) return a;
            // 解释二：角度原样，从 s 顺时针到 e
            var b = new List<Vec2>();
            double sw2 = SnapGeometry.NormalizeSweep(s - e);
            Curves.Arc(b, c, r, s, -sw2);
            double da = (a[0] - prev.Value).Length;
            double db = (b[0] - prev.Value).Length;
            return db < da * 0.5 ? b : a;
        }

        private static List<Vec2> EllipseEdgePoints(Hatch.BoundaryPath.Ellipse el, Vec2? prev)
        {
            Vec2 c = new Vec2(el.Center.X, el.Center.Y);
            Vec2 major = new Vec2(el.MajorAxisEndPoint.X, el.MajorAxisEndPoint.Y);
            Vec2 minor = major.Perp * el.RadiusRatio;
            double s = el.StartAngle, e = el.EndAngle;
            var a = new List<Vec2>();
            if (el.CounterClockWise)
            {
                Curves.Ellipse(a, c, major, minor, s, e <= s ? e + Math.PI * 2 : e);
                return a;
            }
            // 顺时针：参数取负
            var tmp = new List<Vec2>();
            Curves.Ellipse(tmp, c, major, minor, -e, -s <= -e ? -s + Math.PI * 2 : -s);
            tmp.Reverse();
            if (prev == null) return tmp;
            var b = new List<Vec2>();
            Curves.Ellipse(b, c, major, minor, e, s <= e ? s + Math.PI * 2 : s);
            b.Reverse();
            return (b[0] - prev.Value).Length < (tmp[0] - prev.Value).Length * 0.5 ? b : tmp;
        }

        /// <summary>
        /// 生成图案线段（OCS 坐标）。超过 maxSegments 时返回 false。
        /// </summary>
        public static bool BuildPattern(Hatch hatch, List<Vec2[]> loops, List<(Vec2 a, Vec2 b)> output, int maxSegments)
        {
            // 把所有边界离散成线段
            var edges = new List<(Vec2 a, Vec2 b)>();
            foreach (var loop in loops)
            {
                for (int i = 0; i < loop.Length; i++)
                {
                    edges.Add((loop[i], loop[(i + 1) % loop.Length]));
                }
            }
            if (edges.Count == 0) return true;

            foreach (var pl in hatch.Pattern.Lines)
            {
                double ang = pl.Angle;
                Vec2 d = new Vec2(Math.Cos(ang), Math.Sin(ang));
                Vec2 nrm = d.Perp;
                Vec2 basePt = new Vec2(pl.BasePoint.X, pl.BasePoint.Y);
                Vec2 off = new Vec2(pl.Offset.X, pl.Offset.Y);
                double spacing = Vec2.Dot(off, nrm);
                double shift = Vec2.Dot(off, d);
                if (Math.Abs(spacing) < 1e-12) continue;
                double baseN = Vec2.Dot(basePt, nrm);
                double baseD = Vec2.Dot(basePt, d);

                double minN = double.MaxValue, maxN = double.MinValue;
                foreach (var (a, _) in edges)
                {
                    double v = Vec2.Dot(a, nrm);
                    minN = Math.Min(minN, v);
                    maxN = Math.Max(maxN, v);
                }
                double k0 = (minN - baseN) / spacing, k1 = (maxN - baseN) / spacing;
                long kMin = (long)Math.Floor(Math.Min(k0, k1));
                long kMax = (long)Math.Ceiling(Math.Max(k0, k1));
                long lineCount = kMax - kMin + 1;
                if (lineCount > maxSegments) return false;

                // 每条图案线上的交点参数（沿 d 方向）
                var hits = new List<double>[lineCount];
                foreach (var (a, b) in edges)
                {
                    double na = Vec2.Dot(a, nrm), nb = Vec2.Dot(b, nrm);
                    if (Math.Abs(na - nb) < 1e-14) continue;
                    double ka = (na - baseN) / spacing, kb = (nb - baseN) / spacing;
                    long lo = (long)Math.Ceiling(Math.Min(ka, kb));
                    long hi = (long)Math.Floor(Math.Max(ka, kb));
                    for (long k = lo; k <= hi; k++)
                    {
                        // 半开区间规则避免顶点重复计数
                        double lineN = baseN + k * spacing;
                        bool aAbove = na > lineN, bAbove = nb > lineN;
                        if (aAbove == bAbove) continue;
                        double t = (lineN - na) / (nb - na);
                        Vec2 p = a + (b - a) * t;
                        long idx = k - kMin;
                        if (idx < 0 || idx >= lineCount) continue;
                        (hits[idx] ??= new List<double>()).Add(Vec2.Dot(p, d));
                    }
                }

                var dashes = pl.DashLengths;
                double patLen = 0;
                foreach (var dl in dashes) patLen += Math.Abs(dl);
                bool solidLine = dashes.Count == 0 || patLen < 1e-12;

                for (long idx = 0; idx < lineCount; idx++)
                {
                    var h = hits[idx];
                    if (h == null || h.Count < 2) continue;
                    h.Sort();
                    long k = idx + kMin;
                    double lineN = baseN + k * spacing;
                    // 该线上图案起点（沿 d 的坐标）
                    double phase0 = baseD + k * shift;
                    for (int j = 0; j + 1 < h.Count; j += 2)
                    {
                        double t0 = h[j], t1 = h[j + 1];
                        if (t1 - t0 < 1e-12) continue;
                        if (solidLine)
                        {
                            output.Add((d * t0 + nrm * lineN, d * t1 + nrm * lineN));
                        }
                        else
                        {
                            EmitDashes(output, d, nrm, lineN, t0, t1, phase0, dashes, patLen, maxSegments);
                        }
                        if (output.Count > maxSegments) return false;
                    }
                }
            }
            return true;
        }

        private static void EmitDashes(List<(Vec2, Vec2)> output, Vec2 d, Vec2 nrm, double lineN, double t0, double t1,
            double phase0, List<double> dashes, double patLen, int maxSegments)
        {
            if ((t1 - t0) / patLen > 50000) return;
            // 找到 t0 处在图案中的位置
            double rel = (t0 - phase0) % patLen;
            if (rel < 0) rel += patLen;
            double t = t0 - rel;
            int i = 0;
            while (t < t1)
            {
                double dl = dashes[i];
                double len = Math.Abs(dl);
                double s = t, e = t + len;
                if (dl > 0)
                {
                    double cs = Math.Max(s, t0), ce = Math.Min(e, t1);
                    if (ce > cs) output.Add((d * cs + nrm * lineN, d * ce + nrm * lineN));
                }
                else if (dl == 0 && s >= t0 && s <= t1)
                {
                    double ds = patLen * 0.001;
                    output.Add((d * s + nrm * lineN, d * (s + ds) + nrm * lineN));
                }
                t = e;
                i = (i + 1) % dashes.Count;
                if (output.Count > maxSegments) return;
            }
        }
    }
}
