using System;
using System.Collections.Generic;
using CadViewer.Core.Geometry;

namespace CadViewer.Core.Scene
{
    /// <summary>
    /// 块参照裁剪（XCLIP）：包在真正的输出目标外面，把落在裁剪边界外的部分去掉。
    /// 线段精确裁剪；三角形在凸边界下精确裁剪，凹边界下按三角形重心取舍；点、文字记录按位置取舍。
    /// </summary>
    internal sealed class ClipSink : IPrimSink
    {
        private readonly IPrimSink _target;
        private readonly Vec2[] _poly;
        private readonly bool _convex;
        private readonly bool _invert;
        private readonly Box2 _box;
        private readonly List<double> _ts = new List<double>(16);
        private readonly List<Vec2> _buf = new List<Vec2>(64);
        private Vec2[] _work = new Vec2[16];
        private Vec2[] _work2 = new Vec2[16];

        /// <param name="poly">世界坐标裁剪边界（逆时针或顺时针均可，不重复首点）</param>
        /// <param name="invert">反向裁剪：保留边界外的部分</param>
        public ClipSink(IPrimSink target, Vec2[] poly, bool invert)
        {
            _target = target;
            _poly = poly;
            _invert = invert;
            var box = Box2.Empty;
            foreach (var p in poly) box.Add(p);
            _box = box;
            _convex = !invert && IsConvex(poly);
            // 统一成逆时针，便于凸裁剪
            if (_convex && SignedArea(poly) < 0) Array.Reverse(_poly);
        }

        public Box2 Extents => _target.Extents;

        public short Weight { get => _target.Weight; set => _target.Weight = value; }

        public static Vec2[] Rectangle(Vec2 a, Vec2 b) => new[]
        {
            new Vec2(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Vec2(Math.Max(a.X, b.X), Math.Min(a.Y, b.Y)),
            new Vec2(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)), new Vec2(Math.Min(a.X, b.X), Math.Max(a.Y, b.Y)),
        };

        // ------------------------------------------------------------------ 几何判断

        private static double SignedArea(Vec2[] p)
        {
            double s = 0;
            for (int i = 0, j = p.Length - 1; i < p.Length; j = i++) s += (p[j].X * p[i].Y) - (p[i].X * p[j].Y);
            return s * 0.5;
        }

        private static bool IsConvex(Vec2[] p)
        {
            int sign = 0;
            for (int i = 0; i < p.Length; i++)
            {
                Vec2 a = p[i], b = p[(i + 1) % p.Length], c = p[(i + 2) % p.Length];
                double cr = ((b.X - a.X) * (c.Y - b.Y)) - ((b.Y - a.Y) * (c.X - b.X));
                if (Math.Abs(cr) < 1e-12) continue;
                int s = cr > 0 ? 1 : -1;
                if (sign == 0) sign = s;
                else if (s != sign) return false;
            }
            return true;
        }

        private bool InsideRaw(Vec2 q)
        {
            if (q.X < _box.MinX || q.X > _box.MaxX || q.Y < _box.MinY || q.Y > _box.MaxY) return false;
            bool inside = false;
            var p = _poly;
            for (int i = 0, j = p.Length - 1; i < p.Length; j = i++)
            {
                if ((p[i].Y > q.Y) != (p[j].Y > q.Y) &&
                    q.X < ((p[j].X - p[i].X) * (q.Y - p[i].Y) / (p[j].Y - p[i].Y)) + p[i].X)
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        private bool Inside(Vec2 q) => InsideRaw(q) != _invert;

        /// <summary>线段在裁剪区域内的部分，按参数区间写入 _ts（成对的 t0,t1）</summary>
        private void ClipSegment(Vec2 a, Vec2 b)
        {
            _ts.Clear();
            // 整段都在边界框外侧（非反向时）直接丢弃
            if (!_invert && (Math.Max(a.X, b.X) < _box.MinX || Math.Min(a.X, b.X) > _box.MaxX ||
                             Math.Max(a.Y, b.Y) < _box.MinY || Math.Min(a.Y, b.Y) > _box.MaxY))
            {
                return;
            }
            var cuts = new List<double>(4) { 0, 1 };
            var p = _poly;
            Vec2 d = b - a;
            for (int i = 0, j = p.Length - 1; i < p.Length; j = i++)
            {
                Vec2 e = p[i] - p[j];
                double den = (d.X * e.Y) - (d.Y * e.X);
                if (Math.Abs(den) < 1e-18) continue;
                Vec2 w = p[j] - a;
                double t = ((w.X * e.Y) - (w.Y * e.X)) / den;
                double u = ((w.X * d.Y) - (w.Y * d.X)) / den;
                if (t > 0 && t < 1 && u >= 0 && u <= 1) cuts.Add(t);
            }
            if (cuts.Count > 2) cuts.Sort();
            for (int k = 0; k + 1 < cuts.Count; k++)
            {
                double t0 = cuts[k], t1 = cuts[k + 1];
                if (t1 - t0 < 1e-12) continue;
                double tm = (t0 + t1) * 0.5;
                if (!Inside(a + (d * tm))) continue;
                // 与上一段相连则合并
                if (_ts.Count > 0 && Math.Abs(_ts[_ts.Count - 1] - t0) < 1e-12) _ts[_ts.Count - 1] = t1;
                else
                {
                    _ts.Add(t0);
                    _ts.Add(t1);
                }
            }
        }

        // ------------------------------------------------------------------ 图元

        public void BeginEntity() => _target.BeginEntity();

        public void Line(Vec2 a, Vec2 b, uint color, int layer)
        {
            ClipSegment(a, b);
            if (_ts.Count == 2 && _ts[0] == 0 && _ts[1] == 1)
            {
                _target.Line(a, b, color, layer);
                return;
            }
            Vec2 d = b - a;
            for (int k = 0; k + 1 < _ts.Count; k += 2) _target.Line(a + (d * _ts[k]), a + (d * _ts[k + 1]), color, layer);
        }

        /// <summary>把折线裁成若干段连续折线，逐段回调</summary>
        private void ClipPath(ReadOnlySpan<Vec2> pts, bool closed, Action<List<Vec2>> emit)
        {
            _buf.Clear();
            int n = pts.Length;
            int segs = closed ? n : n - 1;
            for (int i = 0; i < segs; i++)
            {
                Vec2 a = pts[i], b = pts[(i + 1) % n];
                ClipSegment(a, b);
                Vec2 d = b - a;
                for (int k = 0; k + 1 < _ts.Count; k += 2)
                {
                    Vec2 s = a + (d * _ts[k]), e = a + (d * _ts[k + 1]);
                    if (_buf.Count > 0 && _ts[k] == 0 && _buf[_buf.Count - 1] == s)
                    {
                        _buf.Add(e);
                    }
                    else
                    {
                        if (_buf.Count >= 2) emit(_buf);
                        _buf.Clear();
                        _buf.Add(s);
                        _buf.Add(e);
                    }
                    if (_ts[k + 1] < 1)
                    {
                        emit(_buf);
                        _buf.Clear();
                    }
                }
            }
            if (_buf.Count >= 2) emit(_buf);
            _buf.Clear();
        }

        private bool AllInside(ReadOnlySpan<Vec2> pts, bool closed)
        {
            // 所有顶点在内且每条边都不和边界相交，才算完整保留
            foreach (var q in pts)
            {
                if (!Inside(q)) return false;
            }
            int segs = closed ? pts.Length : pts.Length - 1;
            for (int i = 0; i < segs; i++)
            {
                ClipSegment(pts[i], pts[(i + 1) % pts.Length]);
                if (_ts.Count != 2 || _ts[0] != 0 || _ts[1] != 1) return false;
            }
            return true;
        }

        private bool AllOutsideBox(ReadOnlySpan<Vec2> pts)
        {
            if (_invert) return false;
            var b = Box2.Empty;
            foreach (var q in pts) b.Add(q);
            return b.MaxX < _box.MinX || b.MinX > _box.MaxX || b.MaxY < _box.MinY || b.MinY > _box.MaxY;
        }

        public void Polyline(ReadOnlySpan<Vec2> pts, bool closed, uint color, int layer)
        {
            if (AllOutsideBox(pts)) return;
            if (AllInside(pts, closed))
            {
                _target.Polyline(pts, closed, color, layer);
                return;
            }
            ClipPath(pts, closed, part => _target.Polyline(part.ToArray(), false, color, layer));
        }

        public void Triangle(Vec2 a, Vec2 b, Vec2 c, uint color, int layer)
        {
            bool ia = Inside(a), ib = Inside(b), ic = Inside(c);
            if (ia && ib && ic && (_convex || _invert || !EdgesCross(a, b, c)))
            {
                _target.Triangle(a, b, c, color, layer);
                return;
            }
            if (_convex)
            {
                int n = ClipConvex(a, b, c);
                for (int k = 1; k + 1 < n; k++) _target.Triangle(_work[0], _work[k], _work[k + 1], color, layer);
                return;
            }
            // 凹边界或反向裁剪：按重心取舍
            if (Inside(new Vec2((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3))) _target.Triangle(a, b, c, color, layer);
        }

        private bool EdgesCross(Vec2 a, Vec2 b, Vec2 c)
        {
            ClipSegment(a, b);
            if (_ts.Count != 2 || _ts[0] != 0 || _ts[1] != 1) return true;
            ClipSegment(b, c);
            if (_ts.Count != 2 || _ts[0] != 0 || _ts[1] != 1) return true;
            ClipSegment(c, a);
            return _ts.Count != 2 || _ts[0] != 0 || _ts[1] != 1;
        }

        /// <summary>Sutherland–Hodgman：三角形对凸多边形裁剪，结果在 _work[0..n)</summary>
        private int ClipConvex(Vec2 a, Vec2 b, Vec2 c)
        {
            int cap = (_poly.Length + 3) * 2;
            if (_work.Length < cap)
            {
                _work = new Vec2[cap];
                _work2 = new Vec2[cap];
            }
            _work[0] = a;
            _work[1] = b;
            _work[2] = c;
            int n = 3;
            for (int i = 0; i < _poly.Length && n > 0; i++)
            {
                Vec2 p0 = _poly[i], p1 = _poly[(i + 1) % _poly.Length];
                Vec2 e = p1 - p0;
                int m = 0;
                for (int k = 0; k < n; k++)
                {
                    Vec2 s = _work[k], t = _work[(k + 1) % n];
                    double ds = (e.X * (s.Y - p0.Y)) - (e.Y * (s.X - p0.X));
                    double dt = (e.X * (t.Y - p0.Y)) - (e.Y * (t.X - p0.X));
                    if (ds >= 0) _work2[m++] = s;
                    if ((ds >= 0) != (dt >= 0))
                    {
                        double f = ds / (ds - dt);
                        _work2[m++] = s + ((t - s) * f);
                    }
                }
                (_work, _work2) = (_work2, _work);
                n = m;
            }
            return n;
        }

        public void Triangles(ReadOnlySpan<Vec2> tris, uint color, int layer)
        {
            if (AllOutsideBox(tris)) return;
            for (int i = 0; i + 2 < tris.Length; i += 3) Triangle(tris[i], tris[i + 1], tris[i + 2], color, layer);
        }

        public void Point(Vec2 p, uint color, int layer)
        {
            if (Inside(p)) _target.Point(p, color, layer);
        }

        public void SnapPolyline(ReadOnlySpan<Vec2> pts, bool closed, int layer, double length, double area, string type, ReadOnlySpan<byte> flags)
        {
            if (AllOutsideBox(pts)) return;
            if (AllInside(pts, closed))
            {
                _target.SnapPolyline(pts, closed, layer, length, area, type, flags);
                return;
            }
            ClipPath(pts, closed, part =>
            {
                var arr = part.ToArray();
                _target.SnapPolyline(arr, false, layer, Curves.Length(arr, false), 0, type, default);
            });
        }

        public void SnapArc(Vec2 center, double radius, double a0, double a1, bool full, ReadOnlySpan<Vec2> tess, int layer, string type)
        {
            if (AllOutsideBox(tess)) return;
            if (AllInside(tess, full))
            {
                _target.SnapArc(center, radius, a0, a1, full, tess, layer, type);
                return;
            }
            ClipPath(tess, full, part =>
            {
                var arr = part.ToArray();
                _target.SnapPolyline(arr, false, layer, Curves.Length(arr, false), 0, type, default);
            });
        }

        public void SnapPoint(Vec2 p, int layer, string type)
        {
            if (Inside(p)) _target.SnapPoint(p, layer, type);
        }

        public void TextRecord(string text, Vec2 pos, Vec2 dir, double height, int layer)
        {
            if (Inside(pos)) _target.TextRecord(text, pos, dir, height, layer);
        }
    }
}
