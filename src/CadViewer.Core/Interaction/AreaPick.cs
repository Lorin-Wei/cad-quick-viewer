using System;
using System.Collections.Generic;
using CadViewer.Core.Geometry;
using CadViewer.Core.Scene;

namespace CadViewer.Core.Interaction
{
    /// <summary>
    /// 点选面积：找闭合图形（闭合多段线、圆、闭合样条/椭圆、首尾重合的多段线等）。
    /// 点在边线上时取该图形；点在内部时用一条水平射线穿过线段索引，统计每个图形的交点数，
    /// 奇数即包含该点，取面积最小的一个（房间套在外框里时选中房间）。
    /// </summary>
    public static class AreaPick
    {
        /// <summary>是否闭合图形：带闭合标记，或首尾点重合且至少 3 个不同顶点</summary>
        public static bool IsClosedShape(SnapGeometry g, in SnapEntity e)
        {
            if (e.Kind == SnapKind.Point || e.Count < 3) return false;
            if (e.Closed) return true;
            if (e.Kind != SnapKind.Polyline || e.Count < 4) return false;
            Vec2 a = g.Points[e.Start], b = g.Points[e.Start + e.Count - 1];
            double size = 0;
            for (int i = 1; i < e.Count; i++) size = Math.Max(size, Vec2.Distance(a, g.Points[e.Start + i]));
            return size > 0 && Vec2.Distance(a, b) <= size * 1e-6;
        }

        /// <summary>闭合图形的面积（图形单位²），优先用构建时的精确值（含凸度圆弧）</summary>
        public static double Area(SnapGeometry g, in SnapEntity e)
        {
            if (e.Area > 0) return e.Area;
            double s = 0;
            int n = e.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                Vec2 p = g.Points[e.Start + i], q = g.Points[e.Start + j];
                s += (q.X * p.Y) - (p.X * q.Y);
            }
            return Math.Abs(s) * 0.5;
        }

        /// <summary>闭合图形的周长：闭合标记的图形取构建时的长度，首尾重合的折线取折线长度</summary>
        public static double Perimeter(SnapGeometry g, in SnapEntity e)
        {
            if (e.Length > 0) return e.Length;
            double s = 0;
            for (int i = 1; i < e.Count; i++) s += Vec2.Distance(g.Points[e.Start + i - 1], g.Points[e.Start + i]);
            if (e.Closed) s += Vec2.Distance(g.Points[e.Start + e.Count - 1], g.Points[e.Start]);
            return s;
        }

        /// <summary>把捕捉实体换成它所属的图形（圆心点 → 圆）</summary>
        public static int Resolve(SnapGeometry g, int ent)
        {
            if (ent < 0 || ent >= g.Entities.Count) return -1;
            ref var e = ref g.Entities[ent];
            return e.IsCenter && e.Owner >= 0 ? e.Owner : ent;
        }

        /// <summary>
        /// 找点选面积的目标：先看光标附近的边线，否则找包含该点的最小闭合图形。找不到返回 -1。
        /// </summary>
        public static int Find(SnapGeometry g, SnapEngine engine, Vec2 p, double tol, Box2 extents, Func<int, bool> layerVisible)
        {
            if (g == null || g.Entities.Count == 0) return -1;
            int edge = Resolve(g, engine.PickEntity(g, p, tol, layerVisible));
            if (edge >= 0 && IsClosedShape(g, g.Entities[edge])) return edge;
            return Containing(g, p, extents, layerVisible);
        }

        /// <summary>包含点 p 的面积最小的闭合图形</summary>
        public static int Containing(SnapGeometry g, Vec2 p, Box2 extents, Func<int, bool> layerVisible)
        {
            if (extents.IsEmpty || p.X > extents.MaxX || p.X < extents.MinX || p.Y > extents.MaxY || p.Y < extents.MinY) return -1;
            var segs = new List<int>(256);
            double eps = Math.Max(extents.Width, extents.Height) * 1e-9;
            g.Query(new Box2(p.X, p.Y - eps, extents.MaxX + eps, p.Y + eps), segs);
            if (segs.Count == 0) return -1;
            // 每个图形的交点数
            var crossings = new Dictionary<int, int>();
            foreach (int s in segs)
            {
                g.GetSegment(s, out Vec2 a, out Vec2 b, out int ent);
                if ((a.Y > p.Y) == (b.Y > p.Y)) continue;
                double x = a.X + ((p.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y));
                if (x <= p.X) continue;
                crossings.TryGetValue(ent, out int c);
                crossings[ent] = c + 1;
            }
            int best = -1;
            double bestArea = double.MaxValue;
            foreach (var kv in crossings)
            {
                if ((kv.Value & 1) == 0) continue;
                ref var e = ref g.Entities[kv.Key];
                if (layerVisible != null && !layerVisible(e.Layer)) continue;
                if (!IsClosedShape(g, e)) continue;
                double a = Area(g, e);
                if (a > 0 && a < bestArea)
                {
                    bestArea = a;
                    best = kv.Key;
                }
            }
            return best;
        }
    }
}
