using System;
using System.Collections.Generic;

namespace CadViewer.Core.Geometry
{
    /// <summary>曲线离散工具：圆弧、凸度弧、椭圆、NURBS 样条</summary>
    public static class Curves
    {
        /// <summary>整圆分段数</summary>
        public static int CircleSegments = 72;

        public static int SegmentsFor(double sweep)
        {
            return Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI * 2) * CircleSegments));
        }

        /// <summary>圆弧点（含首尾），sweep 为正逆时针</summary>
        public static void Arc(List<Vec2> outPts, Vec2 c, double r, double a0, double sweep, int segs = 0)
        {
            int n = segs > 0 ? segs : SegmentsFor(sweep);
            for (int i = 0; i <= n; i++)
            {
                double a = a0 + sweep * i / n;
                outPts.Add(new Vec2(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)));
            }
        }

        /// <summary>两点间凸度弧（不含起点，含终点）</summary>
        public static void Bulge(List<Vec2> outPts, Vec2 p0, Vec2 p1, double bulge)
        {
            if (Math.Abs(bulge) < 1e-10)
            {
                outPts.Add(p1);
                return;
            }
            Vec2 d = p1 - p0;
            double chord = d.Length;
            if (chord < 1e-12)
            {
                outPts.Add(p1);
                return;
            }
            double theta = 4 * Math.Atan(bulge);
            double r = chord / (2 * Math.Sin(Math.Abs(theta) / 2));
            Vec2 m = (p0 + p1) * 0.5;
            double h = r * Math.Cos(Math.Abs(theta) / 2);
            Vec2 nrm = new Vec2(-d.Y / chord, d.X / chord);
            Vec2 c = m + nrm * (h * Math.Sign(bulge));
            double a0 = Math.Atan2(p0.Y - c.Y, p0.X - c.X);
            int n = SegmentsFor(theta);
            for (int i = 1; i < n; i++)
            {
                double a = a0 + theta * i / n;
                outPts.Add(new Vec2(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)));
            }
            outPts.Add(p1);
        }

        /// <summary>凸度弧的圆心、半径、起始角和扫角</summary>
        public static bool BulgeArcInfo(Vec2 p0, Vec2 p1, double bulge, out Vec2 center, out double radius, out double a0, out double sweep)
        {
            center = default;
            radius = 0;
            a0 = 0;
            sweep = 0;
            Vec2 d = p1 - p0;
            double chord = d.Length;
            if (Math.Abs(bulge) < 1e-10 || chord < 1e-12) return false;
            sweep = 4 * Math.Atan(bulge);
            radius = chord / (2 * Math.Sin(Math.Abs(sweep) / 2));
            Vec2 m = (p0 + p1) * 0.5;
            double h = radius * Math.Cos(Math.Abs(sweep) / 2);
            Vec2 nrm = new Vec2(-d.Y / chord, d.X / chord);
            center = m + nrm * (h * Math.Sign(bulge));
            a0 = Math.Atan2(p0.Y - center.Y, p0.X - center.X);
            return true;
        }

        /// <summary>凸度弧弧长</summary>
        public static double BulgeLength(Vec2 p0, Vec2 p1, double bulge)
        {
            double chord = (p1 - p0).Length;
            if (Math.Abs(bulge) < 1e-10) return chord;
            double theta = 4 * Math.Atan(bulge);
            double r = chord / (2 * Math.Sin(Math.Abs(theta) / 2));
            return Math.Abs(theta) * r;
        }

        /// <summary>凸度弧与弦之间的弓形面积（带符号，逆时针为正）</summary>
        public static double BulgeSegmentArea(Vec2 p0, Vec2 p1, double bulge)
        {
            if (Math.Abs(bulge) < 1e-10) return 0;
            double chord = (p1 - p0).Length;
            double theta = 4 * Math.Atan(bulge);
            double r = chord / (2 * Math.Sin(Math.Abs(theta) / 2));
            double a = Math.Abs(theta);
            double seg = 0.5 * r * r * (a - Math.Sin(a));
            return Math.Sign(bulge) * seg;
        }

        /// <summary>椭圆点：c + cos(t)*major + sin(t)*minor，t 从 t0 到 t1（逆时针）</summary>
        public static void Ellipse(List<Vec2> outPts, Vec2 c, Vec2 major, Vec2 minor, double t0, double t1)
        {
            double sweep = t1 - t0;
            while (sweep <= 0) sweep += Math.PI * 2;
            if (sweep > Math.PI * 2 + 1e-9) sweep = Math.PI * 2;
            int n = SegmentsFor(sweep);
            for (int i = 0; i <= n; i++)
            {
                double t = t0 + sweep * i / n;
                double ct = Math.Cos(t), st = Math.Sin(t);
                outPts.Add(new Vec2(c.X + major.X * ct + minor.X * st, c.Y + major.Y * ct + minor.Y * st));
            }
        }

        /// <summary>NURBS 求值（de Boor），weights 可为空</summary>
        public static void Nurbs(List<Vec2> outPts, IReadOnlyList<Vec2> ctrl, IReadOnlyList<double> weights, IReadOnlyList<double> knots, int degree, int samplesPerSpan = 8)
        {
            int n = ctrl.Count;
            if (n < 2) return;
            if (degree < 1) degree = 1;
            if (degree >= n) degree = n - 1;
            bool rational = weights != null && weights.Count == n;
            double[] k;
            if (knots == null || knots.Count != n + degree + 1)
            {
                // 生成夹紧均匀节点
                k = new double[n + degree + 1];
                for (int i = 0; i < k.Length; i++)
                {
                    if (i <= degree) k[i] = 0;
                    else if (i >= n) k[i] = n - degree;
                    else k[i] = i - degree;
                }
            }
            else
            {
                k = new double[knots.Count];
                for (int i = 0; i < k.Length; i++) k[i] = knots[i];
            }
            double tStart = k[degree], tEnd = k[n];
            if (!(tEnd > tStart))
            {
                for (int i = 0; i < n; i++) outPts.Add(ctrl[i]);
                return;
            }
            int spans = Math.Max(1, n - degree);
            int total = Math.Min(4000, Math.Max(8, spans * samplesPerSpan));
            var dx = new double[degree + 1];
            var dy = new double[degree + 1];
            var dw = new double[degree + 1];
            for (int s = 0; s <= total; s++)
            {
                double t = tStart + (tEnd - tStart) * s / total;
                int span = degree;
                while (span < n - 1 && t >= k[span + 1]) span++;
                for (int j = 0; j <= degree; j++)
                {
                    int idx = span - degree + j;
                    double w = rational ? weights[idx] : 1;
                    if (!(w > 0)) w = 1;
                    dx[j] = ctrl[idx].X * w;
                    dy[j] = ctrl[idx].Y * w;
                    dw[j] = w;
                }
                for (int r = 1; r <= degree; r++)
                {
                    for (int j = degree; j >= r; j--)
                    {
                        int i = span - degree + j;
                        double denom = k[i + degree - r + 1] - k[i];
                        double alpha = denom > 1e-14 ? (t - k[i]) / denom : 0;
                        dx[j] = (1 - alpha) * dx[j - 1] + alpha * dx[j];
                        dy[j] = (1 - alpha) * dy[j - 1] + alpha * dy[j];
                        dw[j] = (1 - alpha) * dw[j - 1] + alpha * dw[j];
                    }
                }
                double ww = dw[degree];
                if (Math.Abs(ww) < 1e-14) ww = 1;
                outPts.Add(new Vec2(dx[degree] / ww, dy[degree] / ww));
            }
        }

        /// <summary>折线长度</summary>
        public static double Length(IReadOnlyList<Vec2> pts, bool closed)
        {
            double l = 0;
            for (int i = 0; i + 1 < pts.Count; i++) l += (pts[i + 1] - pts[i]).Length;
            if (closed && pts.Count > 2) l += (pts[0] - pts[pts.Count - 1]).Length;
            return l;
        }

        /// <summary>多边形面积（带符号）</summary>
        public static double SignedArea(IReadOnlyList<Vec2> pts)
        {
            double a = 0;
            int n = pts.Count;
            for (int i = 0; i < n; i++)
            {
                Vec2 p = pts[i], q = pts[(i + 1) % n];
                a += p.X * q.Y - q.X * p.Y;
            }
            return a * 0.5;
        }

        /// <summary>三点求圆</summary>
        public static bool CircleFrom3(Vec2 a, Vec2 b, Vec2 c, out Vec2 center, out double r)
        {
            double d = 2 * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
            center = default;
            r = 0;
            if (Math.Abs(d) < 1e-14) return false;
            double a2 = a.LengthSquared, b2 = b.LengthSquared, c2 = c.LengthSquared;
            double ux = (a2 * (b.Y - c.Y) + b2 * (c.Y - a.Y) + c2 * (a.Y - b.Y)) / d;
            double uy = (a2 * (c.X - b.X) + b2 * (a.X - c.X) + c2 * (b.X - a.X)) / d;
            center = new Vec2(ux, uy);
            r = (a - center).Length;
            return true;
        }
    }
}
