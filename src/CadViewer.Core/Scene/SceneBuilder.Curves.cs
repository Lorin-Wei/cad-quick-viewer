using System;
using System.Collections.Generic;
using ACadSharp.Entities;
using CadViewer.Core.Geometry;
using CSMath;

namespace CadViewer.Core.Scene
{
    public sealed partial class SceneBuilder
    {
        private readonly List<Vec2> _tmp = new List<Vec2>(256);
        private readonly List<Vec2> _tmp2 = new List<Vec2>(256);

        /// <summary>变换是否为相似变换（等比缩放 + 旋转/镜像），此时可保留精确圆弧</summary>
        private static bool IsSimilarity(in Affine3 m, out double scale)
        {
            double ax = m.M00, ay = m.M10, bx = m.M01, by = m.M11;
            double la = Math.Sqrt(ax * ax + ay * ay), lb = Math.Sqrt(bx * bx + by * by);
            scale = la;
            if (la < 1e-300) return false;
            return Math.Abs(la - lb) <= 1e-9 * la && Math.Abs(ax * bx + ay * by) <= 1e-9 * la * lb;
        }

        /// <summary>按线型输出折线（世界坐标）</summary>
        private void EmitCurve(List<Vec2> pts, bool closed, uint color, int layer, LinePattern pat)
        {
            if (pts.Count < 2) return;
            if (pat != null)
            {
                var sink = _sink;
                bool ok = pat.Apply(pts, closed, (a, b) => sink.Line(a, b, color, layer), p => sink.Point(p, color, layer));
                if (ok) return;
            }
            _sink.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pts), closed, color, layer);
        }

        private readonly List<byte> _vflags = new List<byte>(256);

        private void SnapPolyline(List<Vec2> pts, bool closed, int layer, double length, double area, string type, List<byte> flags = null)
        {
            if (!_snapEnabled || pts.Count < 2) return;
            var fs = flags != null && flags.Count == pts.Count ? System.Runtime.InteropServices.CollectionsMarshal.AsSpan(flags) : default;
            _sink.SnapPolyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pts), closed, layer, length, area, type, fs);
        }

        /// <summary>曲线离散点的顶点标记：只有开放曲线的两端算端点</summary>
        private List<byte> EndFlags(int count, bool closed)
        {
            _vflags.Clear();
            for (int i = 0; i < count; i++) _vflags.Add((byte)(!closed && (i == 0 || i == count - 1) ? 1 : 0));
            return _vflags;
        }

        private void DrawLine(Line line, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint color = ColorOf(line, layer, c);
            _tmp.Clear();
            _tmp.Add(c.M.Apply(line.StartPoint));
            _tmp.Add(c.M.Apply(line.EndPoint));
            EmitCurve(_tmp, false, color, layer, PatternOf(line, layer, c));
            SnapPolyline(_tmp, false, layer, (_tmp[1] - _tmp[0]).Length, 0, "直线");
        }

        // ---------------------------------------------------------------- 多段线

        private struct PVertex
        {
            public Vec2 P;
            public double Bulge;
            public double W0, W1;
        }

        private readonly List<PVertex> _pv = new List<PVertex>(256);

        private void DrawLwPolyline(LwPolyline lw, in Ctx c, int layer)
        {
            if (lw.Vertices.Count == 0) return;
            _pv.Clear();
            double cw = lw.ConstantWidth;
            foreach (var v in lw.Vertices)
            {
                double w0 = cw > 0 ? cw : v.StartWidth;
                double w1 = cw > 0 ? cw : v.EndWidth;
                _pv.Add(new PVertex { P = new Vec2(v.Location.X, v.Location.Y), Bulge = v.Bulge, W0 = w0, W1 = w1 });
            }
            Affine3 m = c.M * OcsOf(lw.Normal) * Affine3.Translation(0, 0, lw.Elevation);
            DrawPolyCore(lw, c, m, layer, lw.IsClosed, "多段线");
        }

        private void DrawPolyline2D(Polyline2D pl, in Ctx c, int layer)
        {
            _pv.Clear();
            foreach (var v in pl.Vertices)
            {
                if (v.Flags.HasFlag(VertexFlags.SplineFrameControlPoint)) continue;
                double w0 = v.StartWidth, w1 = v.EndWidth;
                if (w0 == 0 && w1 == 0 && (pl.StartWidth > 0 || pl.EndWidth > 0))
                {
                    w0 = pl.StartWidth;
                    w1 = pl.EndWidth;
                }
                _pv.Add(new PVertex { P = new Vec2(v.Location.X, v.Location.Y), Bulge = v.Bulge, W0 = w0, W1 = w1 });
            }
            if (_pv.Count == 0) return;
            Affine3 m = c.M * OcsOf(pl.Normal) * Affine3.Translation(0, 0, pl.Elevation);
            DrawPolyCore(pl, c, m, layer, pl.IsClosed, "多段线");
        }

        private void DrawPolyCore(Entity e, in Ctx c, in Affine3 m, int layer, bool closed, string type)
        {
            _sink.BeginEntity();
            uint color = ColorOf(e, layer, c);
            int n = _pv.Count;
            if (n == 1)
            {
                _sink.Point(m.Apply(_pv[0].P), color, layer);
                return;
            }
            bool wide = false;
            for (int i = 0; i < n; i++)
            {
                if (_pv[i].W0 > 0 || _pv[i].W1 > 0)
                {
                    wide = true;
                    break;
                }
            }

            // 局部坐标中离散（含凸度圆弧），再整体变换
            _tmp2.Clear();
            _vflags.Clear();
            _tmp2.Add(_pv[0].P);
            _vflags.Add(1);
            double localLen = 0;
            double area2 = 0;
            int segCount = closed ? n : n - 1;
            for (int i = 0; i < segCount; i++)
            {
                var a = _pv[i];
                var b = _pv[(i + 1) % n];
                int before = _tmp2.Count;
                Curves.Bulge(_tmp2, a.P, b.P, a.Bulge);
                for (int k = before; k < _tmp2.Count; k++) _vflags.Add((byte)(k == _tmp2.Count - 1 ? 1 : 0));
                localLen += Curves.BulgeLength(a.P, b.P, a.Bulge);
                area2 += Curves.BulgeSegmentArea(a.P, b.P, a.Bulge);
            }
            if (closed && _tmp2.Count > 1 && (_tmp2[_tmp2.Count - 1] - _tmp2[0]).LengthSquared < 1e-24)
            {
                _tmp2.RemoveAt(_tmp2.Count - 1);
                _vflags.RemoveAt(_vflags.Count - 1);
            }
            _tmp.Clear();
            foreach (var p in _tmp2) _tmp.Add(m.Apply(p));

            if (wide)
            {
                DrawWidePolyline(m, closed, color, layer);
            }
            else
            {
                EmitCurve(_tmp, closed, color, layer, PatternOf(e, layer, c));
            }

            double scale = IsSimilarity(m, out double s) ? s : 0;
            double length = scale > 0 ? localLen * scale : Curves.Length(_tmp, closed);
            double area = 0;
            if (closed)
            {
                double poly = 0;
                for (int i = 0; i < n; i++)
                {
                    Vec2 p = _pv[i].P, q = _pv[(i + 1) % n].P;
                    poly += p.X * q.Y - q.X * p.Y;
                }
                area = Math.Abs(poly * 0.5 + area2) * Math.Abs(m.Det2D);
            }
            SnapPolyline(_tmp, closed, layer, length, area, type, _vflags);
        }

        /// <summary>带宽度的多段线：每段生成四边形，圆弧段细分，转角处补斜角</summary>
        private void DrawWidePolyline(in Affine3 m, bool closed, uint color, int layer)
        {
            int n = _pv.Count;
            int segCount = closed ? n : n - 1;
            Vec2 prevL = default, prevR = default;
            bool hasPrev = false;
            Vec2 firstL = default, firstR = default;
            bool hasFirst = false;
            for (int i = 0; i < segCount; i++)
            {
                var a = _pv[i];
                var b = _pv[(i + 1) % n];
                double w0 = a.W0 * 0.5, w1 = a.W1 * 0.5;
                _tmp2.Clear();
                _tmp2.Add(a.P);
                Curves.Bulge(_tmp2, a.P, b.P, a.Bulge);
                int k = _tmp2.Count - 1;
                if (k < 1) continue;
                for (int j = 0; j < k; j++)
                {
                    Vec2 p = _tmp2[j], q = _tmp2[j + 1];
                    Vec2 d = q - p;
                    double len = d.Length;
                    if (len < 1e-14) continue;
                    Vec2 nrm = d.Perp / len;
                    double wa = w0 + (w1 - w0) * j / k;
                    double wb = w0 + (w1 - w0) * (j + 1) / k;
                    Vec2 pl = p + nrm * wa, pr = p - nrm * wa;
                    Vec2 ql = q + nrm * wb, qr = q - nrm * wb;
                    if (wa <= 0 && wb <= 0)
                    {
                        _sink.Line(m.Apply(p), m.Apply(q), color, layer);
                        hasPrev = false;
                        continue;
                    }
                    Vec2 Pl = m.Apply(pl), Pr = m.Apply(pr), Ql = m.Apply(ql), Qr = m.Apply(qr);
                    _sink.Triangle(Pl, Pr, Qr, color, layer);
                    _sink.Triangle(Pl, Qr, Ql, color, layer);
                    if (hasPrev && wa > 0)
                    {
                        Vec2 Pc = m.Apply(p);
                        _sink.Triangle(Pc, prevL, Pl, color, layer);
                        _sink.Triangle(Pc, prevR, Pr, color, layer);
                    }
                    if (!hasFirst)
                    {
                        firstL = Pl;
                        firstR = Pr;
                        hasFirst = true;
                    }
                    prevL = Ql;
                    prevR = Qr;
                    hasPrev = wb > 0;
                }
            }
            if (closed && hasPrev && hasFirst)
            {
                Vec2 Pc = m.Apply(_pv[0].P);
                _sink.Triangle(Pc, prevL, firstL, color, layer);
                _sink.Triangle(Pc, prevR, firstR, color, layer);
            }
        }

        private void DrawPolyline3D(Polyline3D pl, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint color = ColorOf(pl, layer, c);
            _tmp.Clear();
            foreach (var v in pl.Vertices)
            {
                if (v.Flags.HasFlag(VertexFlags.SplineFrameControlPoint)) continue;
                _tmp.Add(c.M.Apply(v.Location));
            }
            EmitCurve(_tmp, pl.IsClosed, color, layer, PatternOf(pl, layer, c));
            SnapPolyline(_tmp, pl.IsClosed, layer, Curves.Length(_tmp, pl.IsClosed), pl.IsClosed ? Math.Abs(Curves.SignedArea(_tmp)) : 0, "三维多段线");
        }

        private void DrawPolyface(PolyfaceMesh pf, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint color = ColorOf(pf, layer, c);
            var verts = new List<Vec2>();
            foreach (var v in pf.Vertices) verts.Add(c.M.Apply(v.Location));
            foreach (var f in pf.Faces)
            {
                short[] idx = { f.Index1, f.Index2, f.Index3, f.Index4 };
                int cnt = idx[3] == 0 ? 3 : 4;
                for (int i = 0; i < cnt; i++)
                {
                    int a = idx[i], b = idx[(i + 1) % cnt];
                    if (a <= 0 || b == 0) continue;
                    int ia = Math.Abs(a) - 1, ib = Math.Abs(b) - 1;
                    if (ia < verts.Count && ib < verts.Count) _sink.Line(verts[ia], verts[ib], color, layer);
                }
            }
        }

        // ---------------------------------------------------------------- 圆、圆弧、椭圆、样条

        private void DrawArc(Arc arc, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint color = ColorOf(arc, layer, c);
            Affine3 m = c.M * OcsOf(arc.Normal) * Affine3.Translation(0, 0, arc.Center.Z);
            double sweep = SnapGeometry.NormalizeSweep(arc.EndAngle - arc.StartAngle);
            var center = new Vec2(arc.Center.X, arc.Center.Y);
            _tmp2.Clear();
            Curves.Arc(_tmp2, center, arc.Radius, arc.StartAngle, sweep);
            _tmp.Clear();
            foreach (var p in _tmp2) _tmp.Add(m.Apply(p));
            EmitCurve(_tmp, false, color, layer, PatternOf(arc, layer, c));
            SnapArc(m, center, arc.Radius, arc.StartAngle, sweep, false, layer, "圆弧");
        }

        private void DrawCircle(Circle circle, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint color = ColorOf(circle, layer, c);
            Affine3 m = c.M * OcsOf(circle.Normal) * Affine3.Translation(0, 0, circle.Center.Z);
            var center = new Vec2(circle.Center.X, circle.Center.Y);
            _tmp2.Clear();
            Curves.Arc(_tmp2, center, circle.Radius, 0, Math.PI * 2);
            _tmp2.RemoveAt(_tmp2.Count - 1);
            _tmp.Clear();
            foreach (var p in _tmp2) _tmp.Add(m.Apply(p));
            EmitCurve(_tmp, true, color, layer, PatternOf(circle, layer, c));
            SnapArc(m, center, circle.Radius, 0, Math.PI * 2, true, layer, "圆");
        }

        private void SnapArc(in Affine3 m, Vec2 localCenter, double r, double a0, double sweep, bool full, int layer, string type)
        {
            if (!_snapEnabled) return;
            if (IsSimilarity(m, out double s))
            {
                Vec2 cw = m.Apply(localCenter);
                Vec2 sp = m.Apply(localCenter + Vec2.FromAngle(a0, r));
                Vec2 ep = m.Apply(localCenter + Vec2.FromAngle(a0 + sweep, r));
                double wa0 = (sp - cw).Angle, wa1 = (ep - cw).Angle;
                if (m.Det2D < 0)
                {
                    (wa0, wa1) = (wa1, wa0);
                }
                if (!full && m.Det2D < 0)
                {
                    // 镜像后圆弧方向反转，点序也要反转
                    var rev = new List<Vec2>(_tmp);
                    rev.Reverse();
                    _sink.SnapArc(cw, r * s, wa0, wa1, false, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(rev), layer, type);
                }
                else
                {
                    var pts = new List<Vec2>(_tmp);
                    if (full) pts.Add(pts[0]);
                    _sink.SnapArc(cw, r * s, wa0, full ? wa0 + Math.PI * 2 : wa1, full, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pts), layer, type);
                }
            }
            else
            {
                SnapPolyline(_tmp, full, layer, Curves.Length(_tmp, full), full ? Math.Abs(Curves.SignedArea(_tmp)) : 0, type);
            }
        }

        private static XYZ Cross(XYZ a, XYZ b) => new XYZ(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        private void DrawEllipse(Ellipse el, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint color = ColorOf(el, layer, c);
            XYZ n = el.Normal;
            double nl = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
            if (nl < 1e-12) n = XYZ.AxisZ;
            else n = new XYZ(n.X / nl, n.Y / nl, n.Z / nl);
            XYZ major = el.MajorAxisEndPoint;
            XYZ minor = Cross(n, major);
            double ratio = el.RadiusRatio;
            minor = new XYZ(minor.X * ratio, minor.Y * ratio, minor.Z * ratio);
            double t0 = el.StartParameter, t1 = el.EndParameter;
            bool full = Math.Abs(t1 - t0) >= Math.PI * 2 - 1e-9 || Math.Abs(t1 - t0) < 1e-12;
            double sweep = full ? Math.PI * 2 : SnapGeometry.NormalizeSweep(t1 - t0);
            int segs = Curves.SegmentsFor(sweep);
            _tmp.Clear();
            for (int i = 0; i <= segs; i++)
            {
                if (full && i == segs) break;
                double t = t0 + sweep * i / segs;
                double ct = Math.Cos(t), st = Math.Sin(t);
                var p = new XYZ(el.Center.X + major.X * ct + minor.X * st, el.Center.Y + major.Y * ct + minor.Y * st, el.Center.Z + major.Z * ct + minor.Z * st);
                _tmp.Add(c.M.Apply(p));
            }
            EmitCurve(_tmp, full, color, layer, PatternOf(el, layer, c));
            SnapPolyline(_tmp, full, layer, Curves.Length(_tmp, full), full ? Math.Abs(Curves.SignedArea(_tmp)) : 0, "椭圆", EndFlags(_tmp.Count, full));
            if (_snapEnabled) _sink.SnapPoint(c.M.Apply(el.Center), layer, "椭圆中心");
        }

        private void DrawSpline(Spline sp, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint color = ColorOf(sp, layer, c);
            _tmp.Clear();
            if (sp.ControlPoints.Count >= 2)
            {
                var ctrl = new List<Vec2>(sp.ControlPoints.Count);
                foreach (var p in sp.ControlPoints) ctrl.Add(c.M.Apply(p));
                var w = sp.Weights.Count == sp.ControlPoints.Count ? sp.Weights : null;
                Curves.Nurbs(_tmp, ctrl, w, sp.Knots, sp.Degree, 12);
            }
            else
            {
                foreach (var p in sp.FitPoints) _tmp.Add(c.M.Apply(p));
            }
            bool closed = sp.IsClosed && _tmp.Count > 2 && (_tmp[0] - _tmp[_tmp.Count - 1]).Length > 1e-9;
            EmitCurve(_tmp, closed, color, layer, PatternOf(sp, layer, c));
            SnapPolyline(_tmp, closed || sp.IsClosed, layer, Curves.Length(_tmp, closed), sp.IsClosed ? Math.Abs(Curves.SignedArea(_tmp)) : 0, "样条曲线", EndFlags(_tmp.Count, closed || sp.IsClosed));
        }

        // ---------------------------------------------------------------- 点、实心、面

        private void DrawPoint(ACadSharp.Entities.Point pt, in Ctx c, int layer)
        {
            int mode = _dc.PdMode;
            if ((mode & 15) == 1 && (mode & 96) == 0) return;
            _sink.BeginEntity();
            uint color = ColorOf(pt, layer, c);
            Vec2 p = c.M.Apply(pt.Location);
            if (_snapEnabled) _sink.SnapPoint(p, layer, "点");
            if (mode == 0)
            {
                _sink.Point(p, color, layer);
                return;
            }
            double size = _dc.PdSize > 0 ? _dc.PdSize * c.M.ScaleXY : Math.Max(1e-6, Math.Abs(_dc.PdSize) > 0 ? Math.Abs(_dc.PdSize) : 5) * 0.01 * EstimateViewSize();
            double h = size / 2;
            switch (mode & 15)
            {
                case 0: _sink.Point(p, color, layer); break;
                case 2:
                    _sink.Line(p + new Vec2(-h, 0), p + new Vec2(h, 0), color, layer);
                    _sink.Line(p + new Vec2(0, -h), p + new Vec2(0, h), color, layer);
                    break;
                case 3:
                    _sink.Line(p + new Vec2(-h, -h), p + new Vec2(h, h), color, layer);
                    _sink.Line(p + new Vec2(-h, h), p + new Vec2(h, -h), color, layer);
                    break;
                case 4:
                    _sink.Line(p, p + new Vec2(0, h), color, layer);
                    break;
            }
            if ((mode & 32) != 0)
            {
                _tmp.Clear();
                Curves.Arc(_tmp, p, h, 0, Math.PI * 2, 24);
                _sink.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tmp), false, color, layer);
            }
            if ((mode & 64) != 0)
            {
                _tmp.Clear();
                _tmp.Add(p + new Vec2(-h, -h));
                _tmp.Add(p + new Vec2(h, -h));
                _tmp.Add(p + new Vec2(h, h));
                _tmp.Add(p + new Vec2(-h, h));
                _sink.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tmp), true, color, layer);
            }
        }

        private double _viewSizeEstimate = -1;

        private double EstimateViewSize()
        {
            if (_viewSizeEstimate > 0) return _viewSizeEstimate;
            double h = 0;
            try
            {
                var a = _doc.Header.ModelSpaceExtMin;
                var b = _doc.Header.ModelSpaceExtMax;
                h = b.Y - a.Y;
            }
            catch (Exception)
            {
            }
            _viewSizeEstimate = h > 0 && h < 1e12 ? h : 1000;
            return _viewSizeEstimate;
        }

        private void DrawSolid(Solid s, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint color = ColorOf(s, layer, c);
            Affine3 m = c.M * OcsOf(s.Normal);
            Vec2 p1 = m.Apply(s.FirstCorner), p2 = m.Apply(s.SecondCorner), p3 = m.Apply(s.ThirdCorner), p4 = m.Apply(s.FourthCorner);
            if (!_dc.FillMode)
            {
                _tmp.Clear();
                _tmp.Add(p1);
                _tmp.Add(p2);
                _tmp.Add(p4);
                _tmp.Add(p3);
                _sink.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tmp), true, color, layer);
                return;
            }
            _sink.Triangle(p1, p2, p3, color, layer);
            if ((p3 - p4).LengthSquared > 1e-20)
            {
                _sink.Triangle(p2, p4, p3, color, layer);
            }
        }

        private void DrawFace(Face3D f, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint color = ColorOf(f, layer, c);
            Vec2[] p = { c.M.Apply(f.FirstCorner), c.M.Apply(f.SecondCorner), c.M.Apply(f.ThirdCorner), c.M.Apply(f.FourthCorner) };
            int n = (p[2] - p[3]).LengthSquared < 1e-20 ? 3 : 4;
            for (int i = 0; i < n; i++)
            {
                var flag = (InvisibleEdgeFlags)(1 << i);
                if (f.Flags.HasFlag(flag)) continue;
                _sink.Line(p[i], p[(i + 1) % n], color, layer);
            }
        }

        private void DrawWipeout(Wipeout w, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            var pts = ImageBoundary(w, c);
            if (pts.Count < 3) return;
            var tris = Tessellator.Triangulate(new[] { pts.ToArray() }, evenOdd: true);
            _sink.Triangles(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tris), ColorCode.Background, layer);
        }

        private List<Vec2> ImageBoundary(CadWipeoutBase w, in Ctx c)
        {
            var res = new List<Vec2>();
            XYZ ins = w.InsertPoint, u = w.UVector, v = w.VVector;
            double height = w.Size.Y > 0 ? w.Size.Y : 1;
            var raw = w.ClipBoundaryVertices;
            var list = new List<XY>();
            bool isWipe = w is Wipeout;
            if (raw.Count == 2)
            {
                list.Add(raw[0]);
                list.Add(new XY(raw[1].X, raw[0].Y));
                list.Add(raw[1]);
                list.Add(new XY(raw[0].X, raw[1].Y));
            }
            else if (raw.Count > 2)
            {
                list.AddRange(raw);
            }
            else
            {
                double wpx = w.Size.X > 0 ? w.Size.X : 1;
                double off = isWipe ? 0.5 : -0.5;
                list.Add(new XY(-0.5, -0.5));
                list.Add(new XY(wpx - 0.5, -0.5));
                list.Add(new XY(wpx - 0.5, height - 0.5));
                list.Add(new XY(-0.5, height - 0.5));
            }
            foreach (var p in list)
            {
                // 边界原点在图像左上角，y 向下
                double fx = p.X + 0.5, fy = height - p.Y - 0.5;
                var wp = new XYZ(ins.X + u.X * fx + v.X * fy, ins.Y + u.Y * fx + v.Y * fy, ins.Z + u.Z * fx + v.Z * fy);
                res.Add(c.M.Apply(wp));
            }
            if (res.Count > 3 && (res[0] - res[res.Count - 1]).LengthSquared < 1e-20) res.RemoveAt(res.Count - 1);
            return res;
        }

        private void DrawImageFrame(RasterImage img, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint color = ColorOf(img, layer, c);
            var pts = ImageBoundary(img, c);
            if (pts.Count >= 3)
            {
                _sink.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pts), true, color, layer);
            }
        }

        private void DrawMLine(MLine ml, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint baseColor = ColorOf(ml, layer, c);
            var style = ml.Style;
            var elems = new List<ACadSharp.Objects.MLineStyle.Element>();
            if (style != null) elems.AddRange(style.Elements);
            int count = 0;
            foreach (var v in ml.Vertices) count = Math.Max(count, v.Segments.Count);
            bool closed = ml.Flags.HasFlag(MLineFlags.Closed);
            for (int j = 0; j < count; j++)
            {
                _tmp.Clear();
                foreach (var v in ml.Vertices)
                {
                    if (j >= v.Segments.Count || v.Segments[j].Parameters.Count == 0) continue;
                    double off = v.Segments[j].Parameters[0];
                    var p = new XYZ(v.Position.X + v.Miter.X * off, v.Position.Y + v.Miter.Y * off, v.Position.Z + v.Miter.Z * off);
                    _tmp.Add(c.M.Apply(p));
                }
                uint color = baseColor;
                if (j < elems.Count) color = ColorOf(elems[j].Color, layer, c);
                EmitCurve(_tmp, closed, color, layer, null);
                SnapPolyline(_tmp, closed, layer, Curves.Length(_tmp, closed), 0, "多线");
            }
        }

        private void DrawRay(Ray ray, in Ctx c, int layer)
        {
            uint color = ColorOf(ray, layer, c);
            Vec2 p = c.M.Apply(ray.StartPoint);
            Vec2 q = c.M.Apply(new XYZ(ray.StartPoint.X + ray.Direction.X, ray.StartPoint.Y + ray.Direction.Y, ray.StartPoint.Z + ray.Direction.Z));
            Vec2 d = (q - p).Normalized();
            _deferred.Add(() =>
            {
                double len = InfiniteLength();
                _sink.BeginEntity();
                _sink.Line(p, p + d * len, color, layer);
            });
        }

        private void DrawXLine(XLine xl, in Ctx c, int layer)
        {
            uint color = ColorOf(xl, layer, c);
            Vec2 p = c.M.Apply(xl.FirstPoint);
            Vec2 q = c.M.Apply(new XYZ(xl.FirstPoint.X + xl.Direction.X, xl.FirstPoint.Y + xl.Direction.Y, xl.FirstPoint.Z + xl.Direction.Z));
            Vec2 d = (q - p).Normalized();
            _deferred.Add(() =>
            {
                double len = InfiniteLength();
                _sink.BeginEntity();
                _sink.Line(p - d * len, p + d * len, color, layer);
            });
        }

        private double InfiniteLength()
        {
            var e = _sink.Extents;
            double size = e.IsEmpty ? 1e5 : Math.Max(e.Width, e.Height);
            return Math.Max(size * 4, 1);
        }

        private void DrawShape(Shape shape, in Ctx c, int layer)
        {
            var style = shape.ShapeStyle;
            if (style == null) return;
            var font = _fm.GetShx(style.Filename, _dc.Directory);
            if (font == null) return;
            var g = font.GetGlyph(shape.ShapeIndex);
            if (g == null) return;
            _sink.BeginEntity();
            uint color = ColorOf(shape, layer, c);
            Affine3 m = c.M * OcsOf(shape.Normal) * Affine3.Translation(shape.InsertionPoint.X, shape.InsertionPoint.Y, shape.InsertionPoint.Z)
                * Affine3.RotationZ(shape.Rotation) * Affine3.Scale(shape.Size * shape.RelativeXScale, shape.Size, 1);
            var s = g.Segments;
            for (int i = 0; i + 3 < s.Length; i += 4)
            {
                _sink.Line(m.Apply(s[i], s[i + 1]), m.Apply(s[i + 2], s[i + 3]), color, layer);
            }
        }
    }
}
