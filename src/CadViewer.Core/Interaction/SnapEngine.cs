using System;
using System.Collections.Generic;
using CadViewer.Core.Geometry;
using CadViewer.Core.Scene;

namespace CadViewer.Core.Interaction
{
    [Flags]
    public enum SnapModes
    {
        None = 0,
        Endpoint = 1,
        Midpoint = 2,
        Center = 4,
        Intersection = 8,
        Perpendicular = 16,
        Nearest = 32,
        Quadrant = 64,
        Node = 128,
        All = Endpoint | Midpoint | Center | Intersection | Perpendicular | Nearest | Quadrant | Node,
    }

    public struct SnapResult
    {
        public SnapModes Mode;
        public Vec2 Point;
        public int Entity;
        public bool Found => Mode != SnapModes.None;

        public string Name => Mode switch
        {
            SnapModes.Endpoint => "端点",
            SnapModes.Midpoint => "中点",
            SnapModes.Center => "圆心",
            SnapModes.Intersection => "交点",
            SnapModes.Perpendicular => "垂足",
            SnapModes.Nearest => "最近点",
            SnapModes.Quadrant => "象限点",
            SnapModes.Node => "节点",
            _ => string.Empty,
        };
    }

    /// <summary>
    /// 对象捕捉：在光标附近查找端点、中点、圆心、交点、垂足、象限点、最近点。
    /// 优先级与 AutoCAD 相近：端点/交点 > 中点 > 圆心/象限点 > 垂足 > 最近点。
    /// </summary>
    public sealed class SnapEngine
    {
        private readonly List<int> _hits = new List<int>(256);

        public SnapModes Modes { get; set; } = SnapModes.Endpoint | SnapModes.Midpoint | SnapModes.Center | SnapModes.Intersection |
                                              SnapModes.Perpendicular | SnapModes.Nearest | SnapModes.Quadrant | SnapModes.Node;

        private static int Priority(SnapModes m) => m switch
        {
            SnapModes.Endpoint => 0,
            SnapModes.Node => 0,
            SnapModes.Intersection => 1,
            SnapModes.Center => 2,
            SnapModes.Midpoint => 2,
            SnapModes.Quadrant => 3,
            SnapModes.Perpendicular => 4,
            SnapModes.Nearest => 9,
            _ => 10,
        };

        public SnapResult Find(SnapGeometry g, Vec2 cursor, double tol, Func<int, bool> layerVisible, Vec2? basePoint = null)
        {
            var best = new SnapResult();
            if (g == null || Modes == SnapModes.None || tol <= 0) return best;
            double bestScore = double.MaxValue;

            void Consider(SnapModes mode, Vec2 p, int entity)
            {
                if ((Modes & mode) == 0) return;
                double d = Vec2.Distance(p, cursor);
                if (d > tol) return;
                double score = Priority(mode) * tol * 10 + d;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = new SnapResult { Mode = mode, Point = p, Entity = entity };
                }
            }

            g.Query(new Box2(cursor.X - tol, cursor.Y - tol, cursor.X + tol, cursor.Y + tol), _hits);
            if (_hits.Count == 0) return best;
            bool doIntersections = (Modes & SnapModes.Intersection) != 0 && _hits.Count <= 400;
            var segs = doIntersections ? new List<(Vec2 a, Vec2 b, int e)>(_hits.Count) : null;

            foreach (int si in _hits)
            {
                g.GetSegment(si, out Vec2 a, out Vec2 b, out int ent);
                ref var e = ref g.Entities[ent];
                if (layerVisible != null && !layerVisible(e.Layer)) continue;
                if (e.Kind == SnapKind.Point)
                {
                    Consider(e.IsCenter ? SnapModes.Center : SnapModes.Node, a, e.IsCenter ? e.Owner : ent);
                    continue;
                }
                int ia = g.SegmentStartIndex(si), ib = g.SegmentEndIndex(si);
                if (g.IsVertex(ia)) Consider(SnapModes.Endpoint, a, ent);
                if (g.IsVertex(ib)) Consider(SnapModes.Endpoint, b, ent);
                if (e.Kind == SnapKind.Polyline && g.IsVertex(ia) && g.IsVertex(ib))
                {
                    Consider(SnapModes.Midpoint, (a + b) * 0.5, ent);
                }
                Vec2 near = ClosestOnSegment(a, b, cursor);
                if (e.Kind == SnapKind.Circle || e.Kind == SnapKind.Arc)
                {
                    // 圆弧：用精确圆求最近点、象限点和弧中点
                    Vec2 dir = cursor - e.Center;
                    if (dir.LengthSquared > 1e-24)
                    {
                        Vec2 p = e.Center + dir.Normalized() * e.Radius;
                        if (e.Kind == SnapKind.Circle || AngleInArc(p - e.Center, e.A0, e.A1)) near = p;
                    }
                    for (int q = 0; q < 4; q++)
                    {
                        double ang = q * Math.PI / 2;
                        if (e.Kind == SnapKind.Circle || AngleInArc(Vec2.FromAngle(ang), e.A0, e.A1))
                        {
                            Consider(SnapModes.Quadrant, e.Center + Vec2.FromAngle(ang, e.Radius), ent);
                        }
                    }
                    if (e.Kind == SnapKind.Arc)
                    {
                        Consider(SnapModes.Midpoint, e.Center + Vec2.FromAngle((e.A0 + e.A1) / 2, e.Radius), ent);
                    }
                }
                Consider(SnapModes.Nearest, near, ent);
                if (basePoint.HasValue)
                {
                    Vec2 foot = FootOnLine(a, b, basePoint.Value, out double t);
                    if (t >= -1e-9 && t <= 1 + 1e-9) Consider(SnapModes.Perpendicular, foot, ent);
                }
                segs?.Add((a, b, ent));
            }

            if (segs != null)
            {
                for (int i = 0; i < segs.Count; i++)
                {
                    for (int j = i + 1; j < segs.Count; j++)
                    {
                        var s1 = segs[i];
                        var s2 = segs[j];
                        if (s1.e == s2.e) continue;
                        if (SegmentIntersect(s1.a, s1.b, s2.a, s2.b, out Vec2 ip)) Consider(SnapModes.Intersection, ip, s1.e);
                    }
                }
            }
            return best;
        }

        public static bool AngleInArc(Vec2 v, double a0, double a1)
        {
            double a = Math.Atan2(v.Y, v.X);
            double sweep = SnapGeometry.NormalizeSweep(a1 - a0);
            double rel = a - a0;
            while (rel < 0) rel += Math.PI * 2;
            while (rel > Math.PI * 2) rel -= Math.PI * 2;
            return rel <= sweep + 1e-9;
        }

        public static Vec2 ClosestOnSegment(Vec2 a, Vec2 b, Vec2 p)
        {
            Vec2 d = b - a;
            double l2 = d.LengthSquared;
            if (l2 < 1e-30) return a;
            double t = Math.Clamp(Vec2.Dot(p - a, d) / l2, 0, 1);
            return a + d * t;
        }

        public static Vec2 FootOnLine(Vec2 a, Vec2 b, Vec2 p, out double t)
        {
            Vec2 d = b - a;
            double l2 = d.LengthSquared;
            if (l2 < 1e-30)
            {
                t = 0;
                return a;
            }
            t = Vec2.Dot(p - a, d) / l2;
            return a + d * t;
        }

        public static bool SegmentIntersect(Vec2 p1, Vec2 p2, Vec2 p3, Vec2 p4, out Vec2 ip)
        {
            ip = default;
            Vec2 r = p2 - p1, s = p4 - p3;
            double den = Vec2.Cross(r, s);
            if (Math.Abs(den) < 1e-18 * (r.LengthSquared + s.LengthSquared)) return false;
            Vec2 qp = p3 - p1;
            double t = Vec2.Cross(qp, s) / den;
            double u = Vec2.Cross(qp, r) / den;
            if (t < -1e-9 || t > 1 + 1e-9 || u < -1e-9 || u > 1 + 1e-9) return false;
            ip = p1 + r * t;
            return true;
        }

        /// <summary>拾取光标附近的图形对象（用于"点选测量"）</summary>
        public int PickEntity(SnapGeometry g, Vec2 cursor, double tol, Func<int, bool> layerVisible)
        {
            if (g == null) return -1;
            g.Query(new Box2(cursor.X - tol, cursor.Y - tol, cursor.X + tol, cursor.Y + tol), _hits);
            int best = -1;
            double bestD = tol;
            foreach (int si in _hits)
            {
                g.GetSegment(si, out Vec2 a, out Vec2 b, out int ent);
                ref var e = ref g.Entities[ent];
                if (e.Kind == SnapKind.Point) continue;
                if (layerVisible != null && !layerVisible(e.Layer)) continue;
                double d = Vec2.Distance(ClosestOnSegment(a, b, cursor), cursor);
                if (d <= bestD)
                {
                    bestD = d;
                    best = ent;
                }
            }
            return best;
        }

        /// <summary>框选完全落在框内的图形对象（批量测量用）</summary>
        public List<int> SelectInBox(SnapGeometry g, Box2 box, Func<int, bool> layerVisible, bool crossing)
        {
            var result = new List<int>();
            if (g == null) return result;
            g.Query(box, _hits);
            var seen = new HashSet<int>();
            foreach (int si in _hits)
            {
                g.GetSegment(si, out _, out _, out int ent);
                if (!seen.Add(ent)) continue;
                ref var e = ref g.Entities[ent];
                if (e.Kind == SnapKind.Point) continue;
                if (layerVisible != null && !layerVisible(e.Layer)) continue;
                if (crossing)
                {
                    // 交叉选择：线段包围盒与框相交即选中
                    result.Add(ent);
                    continue;
                }
                bool inside = true;
                for (int k = 0; k < e.Count && inside; k++)
                {
                    if (!box.Contains(g.Points[e.Start + k])) inside = false;
                }
                if (inside) result.Add(ent);
            }
            return result;
        }
    }
}
