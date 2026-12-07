using System;
using System.Collections.Generic;
using ACadSharp.Entities;
using ACadSharp.Entities.ProxyGraphics;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CadViewer.Core.Geometry;
using CadViewer.Core.Text;
using CSMath;

namespace CadViewer.Core.Scene
{
    public sealed partial class SceneBuilder
    {
        // ---------------------------------------------------------------- 填充

        private void DrawHatch(Hatch hatch, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint color = ColorOf(hatch, layer, c);
            Affine3 m = c.M * OcsOf(hatch.Normal) * Affine3.Translation(0, 0, hatch.Elevation);
            var loops = HatchGeometry.BuildLoops(hatch);
            if (loops.Count == 0) return;

            bool solid = hatch.IsSolid || hatch.Pattern == null || hatch.Pattern.Lines.Count == 0 ||
                         string.Equals(hatch.Pattern.Name, "SOLID", StringComparison.OrdinalIgnoreCase);
            bool gradient = hatch.GradientColor != null && hatch.GradientColor.Enabled;
            if (gradient)
            {
                // 渐变填充：取第一种颜色做纯色填充
                try
                {
                    if (hatch.GradientColor.Colors.Count > 0) color = ToRgba(hatch.GradientColor.Colors[0].Color);
                }
                catch (Exception)
                {
                }
                solid = true;
            }

            if (solid)
            {
                if (!_dc.FillMode) return;
                var tris = Tessellator.Triangulate(loops, evenOdd: true);
                if (tris.Count == 0) return;
                var world = new Vec2[tris.Count];
                for (int i = 0; i < tris.Count; i++) world[i] = m.Apply(tris[i]);
                _sink.Triangles(world, color, layer);
                return;
            }

            var segs = new List<(Vec2 a, Vec2 b)>();
            if (!HatchGeometry.BuildPattern(hatch, loops, segs, _opt.MaxHatchSegments))
            {
                return;
            }
            foreach (var (a, b) in segs)
            {
                _sink.Line(m.Apply(a), m.Apply(b), color, layer);
            }
        }

        // ---------------------------------------------------------------- 尺寸、引线

        private void DrawDimension(Dimension dim, in Ctx c, int layer)
        {
            var block = dim.Block;
            if (block == null) return;
            uint color = ColorOf(dim, layer, c);
            var lt = LineTypeOf(dim, layer, c);
            // 尺寸的匿名块已是 WCS 几何
            var child = new Ctx(c.M, layer, color, lt, c.Depth + 1, LayerLineType(layer, c));
            if (_blockStack.Contains(block)) return;
            _blockStack.Push(block);
            bool snap = _snapEnabled;
            try
            {
                foreach (var e in Sorted(block))
                {
                    _snapEnabled = snap && e is not TextEntity && e is not MText;
                    DrawEntitySafe(e, in child);
                }
            }
            finally
            {
                _snapEnabled = snap;
                _blockStack.Pop();
            }
        }

        private double DimScale(DimensionStyle st)
        {
            if (st == null) return 1;
            double s = st.ScaleFactor;
            return s > 0 ? s : 1;
        }

        private void DrawArrowHead(Vec2 tip, Vec2 from, double size, uint color, int layer)
        {
            Vec2 d = from - tip;
            double len = d.Length;
            if (len < 1e-12 || size <= 0) return;
            Vec2 u = d / len;
            Vec2 n = u.Perp;
            Vec2 b = tip + u * size;
            _sink.Triangle(tip, b + n * (size / 6), b - n * (size / 6), color, layer);
        }

        private void DrawLeader(Leader leader, in Ctx c, int layer)
        {
            if (leader.Vertices.Count < 2) return;
            _sink.BeginEntity();
            uint color = ColorOf(leader, layer, c);
            var st = leader.Style;
            _tmp.Clear();
            foreach (var v in leader.Vertices) _tmp.Add(c.M.Apply(v));
            EmitCurve(_tmp, false, color, layer, PatternOf(leader, layer, c));
            SnapPolyline(_tmp, false, layer, Curves.Length(_tmp, false), 0, "引线");
            if (leader.ArrowHeadEnabled)
            {
                double size = (st?.ArrowSize ?? 2.5) * DimScale(st) * c.M.ScaleXY;
                DrawArrowHead(_tmp[0], _tmp[1], size, color, layer);
            }
        }

        private void DrawMultiLeader(MultiLeader ml, in Ctx c, int layer)
        {
            var ctx = ml.ContextData;
            if (ctx == null) return;
            _sink.BeginEntity();
            uint color = ColorOf(ml, layer, c);
            uint lineColor = ml.LineColor.IsByLayer || ml.LineColor.IsByBlock ? color : ToRgba(ml.LineColor);
            double scale = c.M.ScaleXY;

            foreach (var root in ctx.LeaderRoots)
            {
                Vec2 conn = c.M.Apply(root.ConnectionPoint);
                foreach (var line in root.Lines)
                {
                    if (line.Points.Count == 0) continue;
                    _tmp.Clear();
                    foreach (var p in line.Points) _tmp.Add(c.M.Apply(p));
                    _tmp.Add(conn);
                    EmitCurve(_tmp, false, lineColor, layer, null);
                    SnapPolyline(_tmp, false, layer, Curves.Length(_tmp, false), 0, "多重引线");
                    double size = (line.ArrowheadSize > 0 ? line.ArrowheadSize : ctx.ArrowheadSize) * scale;
                    if (_tmp.Count >= 2) DrawArrowHead(_tmp[0], _tmp[1], size, lineColor, layer);
                }
                // 基线（狗腿）
                if (ml.EnableLanding && ml.EnableDogleg && root.LandingDistance > 0)
                {
                    Vec2 dir = c.M.ApplyVector(root.Direction.X, root.Direction.Y, root.Direction.Z);
                    if (dir.LengthSquared > 1e-20)
                    {
                        dir = dir.Normalized();
                        _sink.Line(conn, conn + dir * (root.LandingDistance * scale), lineColor, layer);
                    }
                }
            }

            // 内容：多行文字或块
            if (ctx.HasTextContents && !string.IsNullOrEmpty(ctx.TextLabel))
            {
                var style = ctx.TextStyle ?? ml.TextStyle;
                var fonts = FontsOf(style);
                var p = new TextLayout.MTextParams
                {
                    Value = ctx.TextLabel,
                    Fonts = fonts,
                    Height = ctx.TextHeight > 0 ? ctx.TextHeight : 2.5,
                    WidthFactor = style != null && style.Width > 0 ? style.Width : 1,
                    RectWidth = ctx.BoundaryWidth,
                    LineSpacingFactor = ctx.LineSpacingFactor > 0 ? ctx.LineSpacingFactor : 1,
                    Attachment = (int)ctx.TextAttachmentPoint,
                    DrawingDir = _dc.Directory,
                };
                var r = _tl.LayoutMText(p);
                double rot = ctx.TextRotation;
                XYZ loc = ctx.TextLocation;
                uint tc = ctx.TextColor.IsByBlock || ctx.TextColor.IsByLayer ? color : ToRgba(ctx.TextColor);
                Affine3 m = c.M * Affine3.Translation(loc.X, loc.Y, loc.Z) * Affine3.RotationZ(rot);
                EmitLayout(r, m, tc, layer);
            }
            else if (ctx.HasContentsBlock && ctx.BlockContent != null && !_blockStack.Contains(ctx.BlockContent))
            {
                var blk = ctx.BlockContent;
                XYZ bs = ctx.BlockContentScale;
                XYZ bp = blk.BlockEntity?.BasePoint ?? XYZ.Zero;
                Affine3 m = c.M * OcsOf(ctx.BlockContentNormal.Z == 0 && ctx.BlockContentNormal.X == 0 && ctx.BlockContentNormal.Y == 0 ? XYZ.AxisZ : ctx.BlockContentNormal)
                            * Affine3.Translation(ctx.BlockContentLocation.X, ctx.BlockContentLocation.Y, ctx.BlockContentLocation.Z)
                            * Affine3.RotationZ(ctx.BlockContentRotation)
                            * Affine3.Scale(bs.X == 0 ? 1 : bs.X, bs.Y == 0 ? 1 : bs.Y, bs.Z == 0 ? 1 : bs.Z)
                            * Affine3.Translation(-bp.X, -bp.Y, -bp.Z);
                uint bc = ctx.BlockContentColor.IsByBlock || ctx.BlockContentColor.IsByLayer ? color : ToRgba(ctx.BlockContentColor);
                var child = new Ctx(m, layer, bc, null, c.Depth + 1, LayerLineType(layer, c));
                _blockStack.Push(blk);
                try
                {
                    foreach (var e in Sorted(blk)) DrawEntitySafe(e, in child);
                }
                finally
                {
                    _blockStack.Pop();
                }
            }
        }

        // ---------------------------------------------------------------- 代理图形（天正暖通等自定义对象）

        private void DrawProxy(Entity e, in Ctx c, int layer)
        {
            _sink.BeginEntity();
            uint entityColor = ColorOf(e, layer, c);
            uint color = entityColor;
            int curLayer = layer;
            bool fill = false;
            var stack = new Stack<Affine3>();
            Affine3 m = c.M;
            StyleFonts defaultFonts = null;

            foreach (var g in e.ProxyGeometries)
            {
                switch (g)
                {
                    case ProxySubentColor sc:
                        {
                            int idx = sc.ColorIndex;
                            if (idx == 256) color = curLayer == Markers.InheritLayer || (curLayer >= 0 && curLayer < _layerInfo.Count) ? LayerColor(curLayer) : entityColor;
                            else if (idx == 0) color = entityColor;
                            else if (idx > 0 && idx < 256) color = ToRgba(new ACadSharp.Color((short)idx));
                            break;
                        }
                    case ProxySubentTrueColor tc:
                        {
                            var col = tc.Color;
                            if (col.IsByLayer) color = curLayer == Markers.InheritLayer || (curLayer >= 0 && curLayer < _layerInfo.Count) ? LayerColor(curLayer) : entityColor;
                            else if (col.IsByBlock) color = entityColor;
                            else color = ToRgba(col);
                            break;
                        }
                    case ProxySubentLayer sl:
                        {
                            int li = sl.LayerIndex;
                            if (li >= 0 && li < _dc.LayerTable.Count)
                            {
                                curLayer = LayerIndexOf(_dc.LayerTable[li]);
                                if (curLayer == _dc.Layer0 && c.Layer != Markers.NoLayer && c.Depth > 0) curLayer = c.Layer;
                            }
                            break;
                        }
                    case ProxySubentFillon fo:
                        fill = fo.IsOn;
                        break;
                    case ProxyPushModelTransform pm:
                        stack.Push(m);
                        m = m * Affine3.FromMatrix4(pm.TransformationMatrix);
                        break;
                    case ProxyPushModelTransform2 pm2:
                        stack.Push(m);
                        m = m * Affine3.FromMatrix4(pm2.TransformationMatrix);
                        break;
                    case ProxyPopModelTransform:
                        if (stack.Count > 0) m = stack.Pop();
                        break;
                    case ProxyPolygon pg:
                        {
                            _tmp.Clear();
                            foreach (var p in pg.Points) _tmp.Add(m.Apply(p));
                            if (fill && _tmp.Count >= 3)
                            {
                                var tris = Tessellator.Triangulate(new[] { _tmp.ToArray() }, evenOdd: true);
                                _sink.Triangles(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tris), color, curLayer);
                            }
                            else
                            {
                                _sink.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tmp), true, color, curLayer);
                                SnapPolyline(_tmp, true, curLayer, Curves.Length(_tmp, true), Math.Abs(Curves.SignedArea(_tmp)), e.ObjectName);
                            }
                            break;
                        }
                    case ProxyPolyline pl:
                        {
                            _tmp.Clear();
                            foreach (var p in pl.Points) _tmp.Add(m.Apply(p));
                            _sink.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tmp), false, color, curLayer);
                            SnapPolyline(_tmp, false, curLayer, Curves.Length(_tmp, false), 0, e.ObjectName);
                            break;
                        }
                    case ProxyCircle pc:
                        {
                            DrawProxyArc(m, pc.Center, pc.Radius, pc.Normal, null, Math.PI * 2, 0, fill, color, curLayer);
                            break;
                        }
                    case ProxyCirclePt3 p3:
                        {
                            Vec2 a = m.Apply(p3.Point1), b = m.Apply(p3.Point2), d = m.Apply(p3.Point3);
                            if (Curves.CircleFrom3(a, b, d, out var cc, out double rr))
                            {
                                _tmp.Clear();
                                Curves.Arc(_tmp, cc, rr, 0, Math.PI * 2);
                                _sink.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tmp), false, color, curLayer);
                            }
                            break;
                        }
                    case ProxyCircularArc pa:
                        DrawProxyArc(m, pa.Center, pa.Radius, pa.Normal, pa.StartVectorDirection, pa.SweepAngle, pa.ArcType, fill, color, curLayer);
                        break;
                    case ProxyCircularArc3Pt pa3:
                        {
                            Vec2 a = m.Apply(pa3.Point1), b = m.Apply(pa3.Point2), d = m.Apply(pa3.Point3);
                            if (Curves.CircleFrom3(a, b, d, out var cc, out double rr))
                            {
                                double a0 = (a - cc).Angle, a1 = (d - cc).Angle, am = (b - cc).Angle;
                                double sw = SnapGeometry.NormalizeSweep(a1 - a0);
                                double swm = SnapGeometry.NormalizeSweep(am - a0);
                                if (swm > sw) sw = sw - Math.PI * 2;
                                _tmp.Clear();
                                Curves.Arc(_tmp, cc, rr, a0, sw);
                                _sink.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tmp), false, color, curLayer);
                            }
                            break;
                        }
                    case ProxyLwPolyine plw:
                        {
                            var lw = plw.Entity;
                            if (lw == null || lw.Vertices.Count == 0) break;
                            _pv.Clear();
                            double cw = lw.ConstantWidth;
                            foreach (var v in lw.Vertices)
                            {
                                _pv.Add(new PVertex { P = new Vec2(v.Location.X, v.Location.Y), Bulge = v.Bulge, W0 = cw > 0 ? cw : v.StartWidth, W1 = cw > 0 ? cw : v.EndWidth });
                            }
                            Affine3 lm = m * OcsOf(lw.Normal) * Affine3.Translation(0, 0, lw.Elevation);
                            DrawPolyRaw(lm, lw.IsClosed, color, curLayer, e.ObjectName);
                            break;
                        }
                    case ProxyShell sh:
                        DrawProxyShell(m, sh, fill, color, curLayer);
                        break;
                    case ProxyMesh mesh:
                        {
                            int rows = mesh.RowCount, cols = mesh.ColumnCount;
                            if (rows * cols != mesh.Vertices.Count) break;
                            for (int r = 0; r < rows; r++)
                            {
                                for (int k = 0; k < cols; k++)
                                {
                                    Vec2 p = m.Apply(mesh.Vertices[r * cols + k]);
                                    if (k + 1 < cols) _sink.Line(p, m.Apply(mesh.Vertices[r * cols + k + 1]), color, curLayer);
                                    if (r + 1 < rows) _sink.Line(p, m.Apply(mesh.Vertices[(r + 1) * cols + k]), color, curLayer);
                                }
                            }
                            break;
                        }
                    case ProxyText pt:
                        defaultFonts ??= FontsOf(_dc.Doc.TextStyles.TryGetValue("Standard", out var s0) ? s0 : null);
                        DrawProxyText(pt.Text, pt.StartPoint, pt.Normal, pt.TextDirection, pt.Height, pt.WidthFactor, pt.ObliqueAngle, defaultFonts, m, color, curLayer);
                        break;
                    case ProxyText2 pt2:
                        {
                            var f = _fm.Resolve(pt2.FontFilename, pt2.BigFontFilename, _dc.Directory);
                            DrawProxyText(pt2.Text, pt2.StartPoint, pt2.Normal, pt2.TextDirection, pt2.Height, pt2.WidthFactor, pt2.ObliqueAngle, f, m, color, curLayer);
                            break;
                        }
                    case ProxyUnicodeText ut:
                        defaultFonts ??= FontsOf(_dc.Doc.TextStyles.TryGetValue("Standard", out var s1) ? s1 : null);
                        DrawProxyText(ut.Text, ut.StartPoint, ut.Normal, ut.TextDirection, ut.Height, ut.WidthFactor, ut.ObliqueAngle, defaultFonts, m, color, curLayer);
                        break;
                    case ProxyUnicodeText2 ut2:
                        {
                            StyleFonts f;
                            var fd = ut2.FontDescriptor;
                            if (fd != null && !string.IsNullOrWhiteSpace(fd.Typeface))
                            {
                                var tt = _fm.GetTrueType(fd.Typeface, _dc.Directory);
                                f = tt != null ? new StyleFonts { Main = tt } : _fm.Resolve(fd.FontFilename, ut2.BigFontFilename, _dc.Directory);
                            }
                            else
                            {
                                f = _fm.Resolve(fd?.FontFilename, ut2.BigFontFilename, _dc.Directory);
                            }
                            DrawProxyText(ut2.Text, ut2.StartPoint, ut2.Normal, ut2.TextDirection, ut2.Height, ut2.WidthFactor, ut2.ObliqueAngle, f, m, color, curLayer);
                            break;
                        }
                }
            }
        }

        /// <summary>直接用 _pv 中的顶点绘制多段线（代理图形内用）</summary>
        private void DrawPolyRaw(in Affine3 m, bool closed, uint color, int layer, string type)
        {
            int n = _pv.Count;
            bool wide = false;
            foreach (var v in _pv)
            {
                if (v.W0 > 0 || v.W1 > 0) wide = true;
            }
            _tmp2.Clear();
            _tmp2.Add(_pv[0].P);
            int segCount = closed ? n : n - 1;
            for (int i = 0; i < segCount; i++)
            {
                Curves.Bulge(_tmp2, _pv[i].P, _pv[(i + 1) % n].P, _pv[i].Bulge);
            }
            _tmp.Clear();
            foreach (var p in _tmp2) _tmp.Add(m.Apply(p));
            if (wide)
            {
                DrawWidePolyline(m, closed, color, layer);
            }
            else
            {
                _sink.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tmp), false, color, layer);
            }
            SnapPolyline(_tmp, false, layer, Curves.Length(_tmp, false), 0, type);
        }

        private void DrawProxyArc(in Affine3 m, XYZ center, double radius, XYZ normal, XYZ? startVec, double sweep, int arcType, bool fill, uint color, int layer)
        {
            if (radius <= 0) return;
            // 在法向确定的平面内离散，再投影
            Affine3 ocs = Affine3.FromOcs(normal.X == 0 && normal.Y == 0 && normal.Z == 0 ? XYZ.AxisZ : normal);
            Affine3 inv = ocs.Inverse();
            double a0 = 0;
            if (startVec.HasValue)
            {
                var sv = startVec.Value;
                Vec2 local = inv.ApplyVector(sv.X, sv.Y, sv.Z);
                a0 = local.Angle;
            }
            var cl = new XYZ(
                inv.M00 * center.X + inv.M01 * center.Y + inv.M02 * center.Z,
                inv.M10 * center.X + inv.M11 * center.Y + inv.M12 * center.Z,
                inv.M20 * center.X + inv.M21 * center.Y + inv.M22 * center.Z);
            Affine3 mm = m * ocs;
            int n = Curves.SegmentsFor(sweep);
            _tmp.Clear();
            for (int i = 0; i <= n; i++)
            {
                double a = a0 + sweep * i / n;
                _tmp.Add(mm.Apply(cl.X + radius * Math.Cos(a), cl.Y + radius * Math.Sin(a), cl.Z));
            }
            bool full = Math.Abs(sweep) >= Math.PI * 2 - 1e-9;
            if (fill && (full || arcType != 0))
            {
                var poly = new List<Vec2>(_tmp);
                if (arcType == 1) poly.Add(mm.Apply(cl.X, cl.Y, cl.Z));
                var tris = Tessellator.Triangulate(new[] { poly.ToArray() }, evenOdd: true);
                _sink.Triangles(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tris), color, layer);
                return;
            }
            if (arcType == 1) _tmp.Add(mm.Apply(cl.X, cl.Y, cl.Z));
            bool closed = !full && arcType != 0;
            _sink.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tmp), closed, color, layer);
            SnapPolyline(_tmp, closed, layer, Curves.Length(_tmp, closed), 0, "圆弧");
        }

        private void DrawProxyShell(in Affine3 m, ProxyShell sh, bool fill, uint color, int layer)
        {
            var verts = new Vec2[sh.Vertices.Count];
            for (int i = 0; i < verts.Length; i++) verts[i] = m.Apply(sh.Vertices[i]);
            int edgeIdx = 0;
            var vis = sh.EdgeTraits?.VisibilityIndicators;
            var contours = new List<Vec2[]>();
            for (int fi = 0; fi < sh.Faces.Count; fi++)
            {
                var face = sh.Faces[fi];
                var poly = new Vec2[face.Length];
                bool ok = true;
                for (int k = 0; k < face.Length; k++)
                {
                    int vi = face[k];
                    if (vi < 0 || vi >= verts.Length)
                    {
                        ok = false;
                        break;
                    }
                    poly[k] = verts[vi];
                }
                if (!ok) continue;
                if (fill)
                {
                    if (!sh.Holes.Contains(fi) && contours.Count > 0)
                    {
                        FillContours(contours, color, layer);
                        contours.Clear();
                    }
                    contours.Add(poly);
                }
                else
                {
                    for (int k = 0; k < poly.Length; k++)
                    {
                        bool visible = vis == null || edgeIdx >= vis.Count || vis[edgeIdx] != 0;
                        edgeIdx++;
                        if (visible) _sink.Line(poly[k], poly[(k + 1) % poly.Length], color, layer);
                    }
                }
            }
            if (fill && contours.Count > 0) FillContours(contours, color, layer);
        }

        private void FillContours(List<Vec2[]> contours, uint color, int layer)
        {
            var tris = Tessellator.Triangulate(contours, evenOdd: true);
            _sink.Triangles(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tris), color, layer);
        }
    }
}
