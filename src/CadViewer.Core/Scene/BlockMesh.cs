using System;
using System.Collections.Generic;
using CadViewer.Core.Geometry;
using CadViewer.Core.Util;

namespace CadViewer.Core.Scene
{
    /// <summary>
    /// 块定义展开后的几何（块局部坐标），每个块只计算一次，之后每个块参照只做坐标变换和颜色解析。
    /// 文字排版、曲线离散、填充图案等耗时工作都不会因为块被插入多次而重复。
    /// </summary>
    internal sealed class BlockMesh : IPrimSink
    {
        private enum Kind : byte
        {
            Begin,
            Line,
            Polyline,
            PolylineClosed,
            Triangles,
            Point,
            SnapPoly,
            SnapPolyClosed,
            SnapArc,
            SnapCircle,
            SnapPoint,
            Text,
        }

        private struct Prim
        {
            public Kind Kind;
            public int Start;
            public int Count;
            public uint Color;
            public int Layer;
            public double A, B, C, D; // 长度/面积，或圆弧 半径/起止角
            public string Type;
            public int FlagStart;
            public short Weight;
        }

        public short Weight { get; set; }

        private readonly ValueList<Vec2> _pts = new ValueList<Vec2>(64);
        private readonly ValueList<Prim> _prims = new ValueList<Prim>(16);
        private readonly ValueList<byte> _flags = new ValueList<byte>(16);
        private Box2 _ext = Box2.Empty;

        public Box2 Extents => _ext;

        public int PrimitiveCount => _prims.Count;

        private void AddPts(ReadOnlySpan<Vec2> pts)
        {
            _pts.AddRange(pts);
            foreach (var p in pts) _ext.Add(p);
        }

        public void BeginEntity() => _prims.Add(new Prim { Kind = Kind.Begin });

        public void Line(Vec2 a, Vec2 b, uint color, int layer)
        {
            int s = _pts.Count;
            _pts.Add(a);
            _pts.Add(b);
            _ext.Add(a);
            _ext.Add(b);
            // 连续的同色同层线段合并成一条记录
            if (_prims.Count > 0)
            {
                ref var last = ref _prims[_prims.Count - 1];
                if (last.Kind == Kind.Line && last.Color == color && last.Layer == layer && last.Weight == Weight && last.Start + last.Count == s)
                {
                    last.Count += 2;
                    return;
                }
            }
            _prims.Add(new Prim { Kind = Kind.Line, Start = s, Count = 2, Color = color, Layer = layer, Weight = Weight });
        }

        public void Polyline(ReadOnlySpan<Vec2> pts, bool closed, uint color, int layer)
        {
            if (pts.Length < 2) return;
            int s = _pts.Count;
            AddPts(pts);
            _prims.Add(new Prim { Kind = closed ? Kind.PolylineClosed : Kind.Polyline, Start = s, Count = pts.Length, Color = color, Layer = layer, Weight = Weight });
        }

        public void Triangle(Vec2 a, Vec2 b, Vec2 c, uint color, int layer)
        {
            int s = _pts.Count;
            _pts.Add(a);
            _pts.Add(b);
            _pts.Add(c);
            _ext.Add(a);
            _ext.Add(b);
            _ext.Add(c);
            if (_prims.Count > 0)
            {
                ref var last = ref _prims[_prims.Count - 1];
                if (last.Kind == Kind.Triangles && last.Color == color && last.Layer == layer && last.Start + last.Count == s)
                {
                    last.Count += 3;
                    return;
                }
            }
            _prims.Add(new Prim { Kind = Kind.Triangles, Start = s, Count = 3, Color = color, Layer = layer });
        }

        public void Triangles(ReadOnlySpan<Vec2> tris, uint color, int layer)
        {
            if (tris.Length < 3) return;
            int s = _pts.Count;
            AddPts(tris);
            _prims.Add(new Prim { Kind = Kind.Triangles, Start = s, Count = tris.Length - tris.Length % 3, Color = color, Layer = layer });
        }

        public void Point(Vec2 p, uint color, int layer)
        {
            int s = _pts.Count;
            _pts.Add(p);
            _ext.Add(p);
            _prims.Add(new Prim { Kind = Kind.Point, Start = s, Count = 1, Color = color, Layer = layer });
        }

        public void SnapPolyline(ReadOnlySpan<Vec2> pts, bool closed, int layer, double length, double area, string type, ReadOnlySpan<byte> flags)
        {
            if (pts.Length < 2) return;
            int s = _pts.Count;
            _pts.AddRange(pts);
            int fs = -1;
            if (flags.Length == pts.Length)
            {
                fs = _flags.Count;
                _flags.AddRange(flags);
            }
            _prims.Add(new Prim { Kind = closed ? Kind.SnapPolyClosed : Kind.SnapPoly, Start = s, Count = pts.Length, Layer = layer, A = length, B = area, Type = type, FlagStart = fs });
        }

        public void SnapArc(Vec2 center, double radius, double a0, double a1, bool full, ReadOnlySpan<Vec2> tess, int layer, string type)
        {
            int s = _pts.Count;
            _pts.Add(center);
            _pts.AddRange(tess);
            _prims.Add(new Prim { Kind = full ? Kind.SnapCircle : Kind.SnapArc, Start = s, Count = tess.Length + 1, Layer = layer, A = radius, B = a0, C = a1, Type = type });
        }

        public void SnapPoint(Vec2 p, int layer, string type)
        {
            int s = _pts.Count;
            _pts.Add(p);
            _prims.Add(new Prim { Kind = Kind.SnapPoint, Start = s, Count = 1, Layer = layer, Type = type });
        }

        public void TextRecord(string text, Vec2 pos, Vec2 dir, double height, int layer)
        {
            int s = _pts.Count;
            _pts.Add(pos);
            _pts.Add(pos + dir);
            _prims.Add(new Prim { Kind = Kind.Text, Start = s, Count = 2, Layer = layer, A = height, Type = text });
        }

        /// <summary>
        /// 按块参照的变换、图层、颜色把几何输出到目标。
        /// insLayer 可能仍是继承标记（嵌套块录制时），颜色同理，留到外层再解析。
        /// </summary>
        public void Replay(IPrimSink target, in Affine3 m, int insLayer, uint insColor, Func<int, uint> layerColor, bool snap, short insWeight, Func<int, short> layerWeight)
        {
            Vec2[] tmp = null;
            bool similar = IsSimilarity(m, out double scale);
            bool mirrored = m.Det2D < 0;
            for (int i = 0; i < _prims.Count; i++)
            {
                ref var p = ref _prims[i];
                if (p.Kind == Kind.Begin)
                {
                    target.BeginEntity();
                    continue;
                }
                int layer = p.Layer == Markers.InheritLayer ? insLayer : p.Layer;
                uint color = p.Color;
                if (color == Markers.ByBlock)
                {
                    color = insColor;
                }
                if (color == Markers.ByLayerInherit)
                {
                    color = layer >= 0 ? layerColor(layer) : Markers.ByLayerInherit;
                }
                if (p.Kind >= Kind.SnapPoly && p.Kind != Kind.Text && !snap) continue;
                if (p.Kind == Kind.Line || p.Kind == Kind.Polyline || p.Kind == Kind.PolylineClosed)
                {
                    short w = p.Weight;
                    if (w == Markers.WeightByBlock) w = insWeight;
                    else if (w == Markers.WeightByLayerInherit) w = layer == Markers.InheritLayer ? Markers.WeightByLayerInherit : layerWeight(layer);
                    target.Weight = w;
                }

                if (tmp == null || tmp.Length < p.Count) tmp = new Vec2[Math.Max(p.Count, 64)];
                var src = _pts.AsSpan().Slice(p.Start, p.Count);
                var dst = tmp.AsSpan(0, p.Count);
                for (int k = 0; k < src.Length; k++) dst[k] = m.Apply(src[k]);

                switch (p.Kind)
                {
                    case Kind.Line:
                        for (int k = 0; k + 1 < dst.Length; k += 2) target.Line(dst[k], dst[k + 1], color, layer);
                        break;
                    case Kind.Polyline:
                    case Kind.PolylineClosed:
                        target.Polyline(dst, p.Kind == Kind.PolylineClosed, color, layer);
                        break;
                    case Kind.Triangles:
                        target.Triangles(dst, color, layer);
                        break;
                    case Kind.Point:
                        target.Point(dst[0], color, layer);
                        break;
                    case Kind.SnapPoly:
                    case Kind.SnapPolyClosed:
                        {
                            double det = Math.Abs(m.Det2D);
                            var fl = p.FlagStart >= 0 ? _flags.AsSpan().Slice(p.FlagStart, p.Count) : default;
                            target.SnapPolyline(dst, p.Kind == Kind.SnapPolyClosed, layer, similar ? p.A * scale : Curves.Length(dst.ToArray(), p.Kind == Kind.SnapPolyClosed), p.B * det, p.Type, fl);
                            break;
                        }
                    case Kind.SnapArc:
                    case Kind.SnapCircle:
                        {
                            bool full = p.Kind == Kind.SnapCircle;
                            var tess = dst.Slice(1);
                            if (similar)
                            {
                                Vec2 c = dst[0];
                                double r = p.A * scale;
                                if (full)
                                {
                                    target.SnapArc(c, r, 0, Math.PI * 2, true, tess, layer, p.Type);
                                }
                                else
                                {
                                    Vec2 sp = tess[0], ep = tess[tess.Length - 1];
                                    double a0 = (sp - c).Angle, a1 = (ep - c).Angle;
                                    if (mirrored)
                                    {
                                        var rev = tess.ToArray();
                                        Array.Reverse(rev);
                                        target.SnapArc(c, r, a1, a0, false, rev, layer, p.Type);
                                    }
                                    else
                                    {
                                        target.SnapArc(c, r, a0, a1, false, tess, layer, p.Type);
                                    }
                                }
                            }
                            else
                            {
                                target.SnapPolyline(tess, false, layer, Curves.Length(tess.ToArray(), false), 0, p.Type, default);
                            }
                            break;
                        }
                    case Kind.SnapPoint:
                        target.SnapPoint(dst[0], layer, p.Type);
                        break;
                    case Kind.Text:
                        target.TextRecord(p.Type, dst[0], dst[1] - dst[0], p.A * Math.Sqrt(Math.Abs(m.Det2D)), layer);
                        break;
                }
            }
        }

        private static bool IsSimilarity(in Affine3 m, out double scale)
        {
            double ax = m.M00, ay = m.M10, bx = m.M01, by = m.M11;
            double la = Math.Sqrt(ax * ax + ay * ay), lb = Math.Sqrt(bx * bx + by * by);
            scale = la;
            if (la < 1e-300) return false;
            return Math.Abs(la - lb) <= 1e-9 * la && Math.Abs(ax * bx + ay * by) <= 1e-9 * la * lb;
        }
    }
}
