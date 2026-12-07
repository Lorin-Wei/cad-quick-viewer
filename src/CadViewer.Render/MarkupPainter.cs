using System;
using System.Collections.Generic;
using System.Linq;
using CadViewer.Core.Geometry;
using CadViewer.Core.Markup;

namespace CadViewer.Render
{
    /// <summary>把批注、测量结果画到叠加层</summary>
    public static class MarkupPainter
    {
        public const double LabelPx = 14;
        public const uint SelectColor = 0x00A2FF;

        public static void Paint(OverlayBuilder ob, MarkupItem it, MeasureSettings ms, bool selected, bool lightBg)
        {
            if (!it.Visible) return;
            var p = it.Points().ToList();
            if (p.Count == 0) return;
            uint rgb = selected ? SelectColor : it.Color;
            uint c = OverlayBuilder.Rgb(rgb);
            uint fill = OverlayBuilder.Rgb(rgb, 46);
            uint labelBg = lightBg ? OverlayBuilder.Rgb(0xFFFFFF, 210) : OverlayBuilder.Rgb(0x10141A, 200);
            double w = selected ? Math.Max(it.LineWidth, 2) + 1 : it.LineWidth;
            double labelH = ob.Px(LabelPx);
            string label = it.IsMeasure ? MeasureCalc.Label(it, ms) : null;

            switch (it.Kind)
            {
                case MarkupKind.MeasureDistance:
                    if (p.Count >= 3)
                    {
                        // 拉出的尺寸线：与测量的两点平行，两端引出界线
                        MarkupGeometry.AlignedDim(p[0], p[1], p[2], out var da, out var db);
                        ob.ThickLine(p[0], da, c, 1);
                        ob.ThickLine(p[1], db, c, 1);
                        ob.ThickLine(da, db, c, w);
                        EndBars(ob, da, db, c, w);
                        AlongLabel(ob, da, db, label, labelH, c, labelBg);
                    }
                    else if (p.Count >= 2)
                    {
                        ob.ThickLine(p[0], p[1], c, w);
                        EndBars(ob, p[0], p[1], c, w);
                        AlongLabel(ob, p[0], p[1], label, labelH, c, labelBg);
                    }
                    break;
                case MarkupKind.MeasureLinear:
                case MarkupKind.DimLinear:
                case MarkupKind.DimAligned:
                    if (p.Count >= 2)
                    {
                        Vec2 pos = p.Count > 2 ? p[2] : p[1];
                        Vec2 da, db;
                        if (it.Kind == MarkupKind.DimAligned) MarkupGeometry.AlignedDim(p[0], p[1], pos, out da, out db);
                        else MarkupGeometry.LinearDim(p[0], p[1], pos, out da, out db);
                        ob.ThickLine(p[0], da, c, 1);
                        ob.ThickLine(p[1], db, c, 1);
                        ob.ThickLine(da, db, c, w);
                        string txt = label ?? MeasureCalc.Label(new MarkupItem { Kind = MarkupKind.DimAligned, Coords = new List<double> { da.X, da.Y, db.X, db.Y } }, ms);
                        if (it.Kind == MarkupKind.MeasureLinear)
                        {
                            EndBars(ob, da, db, c, w);
                            AlongLabel(ob, da, db, txt, labelH, c, labelBg);
                        }
                        else
                        {
                            // 尺寸标注：建筑斜线 + 世界字高文字
                            ob.Tick(da, db - da, c, 10, w);
                            ob.Tick(db, db - da, c, 10, w);
                            double th = it.TextHeight > 0 ? it.TextHeight : labelH;
                            if (!string.IsNullOrEmpty(it.Text)) txt = it.Text;
                            AlongLabel(ob, da, db, txt, th, c, 0);
                        }
                    }
                    break;
                case MarkupKind.MeasureContinuous:
                    ob.Polyline(p, false, c, w);
                    foreach (var q in p) ob.Disc(q, ob.Px(2.5 + w / 2), c, 8);
                    for (int i = 0; i + 1 < p.Count; i++)
                    {
                        string seg = ms.FormatLength(Vec2.Distance(p[i], p[i + 1]));
                        AlongLabel(ob, p[i], p[i + 1], seg, labelH * 0.85, c, labelBg);
                    }
                    if (p.Count >= 2)
                    {
                        ob.Text(label, p[p.Count - 1] + new Vec2(ob.Px(10), ob.Px(10)), labelH, c, 0, TextAnchor.Left, false, labelBg);
                    }
                    break;
                case MarkupKind.MeasureArea:
                case MarkupKind.MeasurePickArea:
                case MarkupKind.MeasureRectArea:
                    {
                        var poly = it.Kind == MarkupKind.MeasureRectArea && p.Count >= 2 ? MarkupGeometry.RectPoints(p[0], p[1]) : p;
                        if (poly.Count >= 3) ob.FillPolygon(poly, fill);
                        ob.Polyline(poly, poly.Count >= 3, c, w);
                        if (poly.Count >= 3) ob.Text(label, MeasureCalc.Centroid(poly), labelH, c, 0, TextAnchor.Center, true, labelBg);
                        break;
                    }
                case MarkupKind.MeasureAngle:
                    if (p.Count >= 3)
                    {
                        ob.ThickLine(p[0], p[1], c, w);
                        ob.ThickLine(p[0], p[2], c, w);
                        double a1 = (p[1] - p[0]).Angle, a2 = (p[2] - p[0]).Angle;
                        double sw = a2 - a1;
                        while (sw > Math.PI) sw -= Math.PI * 2;
                        while (sw < -Math.PI) sw += Math.PI * 2;
                        double r = ob.Px(36);
                        var arc = new List<Vec2>();
                        Curves.Arc(arc, p[0], r, a1, sw, 24);
                        ob.Polyline(arc, false, c, 1.5);
                        Vec2 lp = p[0] + Vec2.FromAngle(a1 + sw / 2, r + ob.Px(22));
                        ob.Text(label, lp, labelH, c, 0, TextAnchor.Center, true, labelBg);
                    }
                    else if (p.Count == 2)
                    {
                        ob.ThickLine(p[0], p[1], c, w);
                    }
                    break;
                case MarkupKind.MeasureCoordinate:
                    {
                        double s = ob.Px(7);
                        ob.ThickLine(p[0] + new Vec2(-s, 0), p[0] + new Vec2(s, 0), c, 1.5);
                        ob.ThickLine(p[0] + new Vec2(0, -s), p[0] + new Vec2(0, s), c, 1.5);
                        Vec2 lp = p.Count > 1 ? p[1] : p[0] + new Vec2(ob.Px(30), ob.Px(30));
                        ob.ThickLine(p[0], lp, c, 1);
                        ob.Text(label, lp, labelH, c, 0, TextAnchor.Left, false, labelBg);
                        break;
                    }
                case MarkupKind.MeasureArc:
                    if (p.Count >= 3 && MeasureCalc.ArcFrom3(p[0], p[1], p[2], out var cc, out double rr, out double a0, out double sweep))
                    {
                        var arc = new List<Vec2>();
                        Curves.Arc(arc, cc, rr, a0, sweep);
                        ob.Polyline(arc, false, c, w);
                        Vec2 mid = cc + Vec2.FromAngle(a0 + sweep / 2, rr);
                        Vec2 dir = (mid - cc).Normalized();
                        ob.Text(label, mid + dir * ob.Px(24), labelH, c, 0, TextAnchor.Center, true, labelBg);
                    }
                    else
                    {
                        ob.Polyline(p, false, c, w);
                    }
                    break;
                case MarkupKind.MeasureRadius:
                    if (p.Count >= 2)
                    {
                        double r = Vec2.Distance(p[0], p[1]);
                        ob.Circle(p[0], r, OverlayBuilder.Rgb(rgb, 120), 1);
                        ob.ThickLine(p[0], p[1], c, w);
                        ob.Arrow(p[1], p[0], c, 12);
                        ob.Disc(p[0], ob.Px(3), c, 8);
                        ob.Text(label, (p[0] + p[1]) * 0.5 + new Vec2(0, ob.Px(18)), labelH, c, 0, TextAnchor.Center, true, labelBg);
                    }
                    break;
                case MarkupKind.MeasurePick:
                    ob.Polyline(p, it.Filled, c, Math.Max(w, 3));
                    ob.Text(label, MeasureCalc.Centroid(p.Count > 2 && it.Filled ? p : new List<Vec2> { p[0], p[p.Count - 1] }) + new Vec2(0, ob.Px(20)),
                        labelH, c, 0, TextAnchor.Center, true, labelBg);
                    break;
                case MarkupKind.MeasureBatch:
                    if (p.Count >= 2)
                    {
                        var rect = MarkupGeometry.RectPoints(p[0], p[1]);
                        Dashed(ob, rect, true, c, ob.Px(8));
                        ob.Text(label, new Vec2(Math.Max(p[0].X, p[1].X), Math.Max(p[0].Y, p[1].Y)) + new Vec2(ob.Px(6), ob.Px(6)), labelH, c, 0, TextAnchor.Left, false, labelBg);
                    }
                    break;

                case MarkupKind.Line:
                case MarkupKind.Polyline:
                case MarkupKind.Freehand:
                    ob.Polyline(p, false, c, w);
                    break;
                case MarkupKind.Rectangle:
                    if (p.Count >= 2)
                    {
                        var rect = MarkupGeometry.RectPoints(p[0], p[1]);
                        if (it.Filled) ob.FillPolygon(rect, fill);
                        ob.Polyline(rect, true, c, w);
                    }
                    break;
                case MarkupKind.Circle:
                    if (p.Count >= 2)
                    {
                        var pts = MarkupGeometry.CirclePoints(p[0], Vec2.Distance(p[0], p[1]));
                        if (it.Filled) ob.FillPolygon(pts, fill);
                        ob.Polyline(pts, true, c, w);
                    }
                    break;
                case MarkupKind.Ellipse:
                    if (p.Count >= 2)
                    {
                        var pts = MarkupGeometry.EllipsePoints(p[0], p[1]);
                        if (it.Filled) ob.FillPolygon(pts, fill);
                        ob.Polyline(pts, true, c, w);
                    }
                    break;
                case MarkupKind.Cloud:
                case MarkupKind.CloudPolygon:
                    {
                        var poly = it.Kind == MarkupKind.Cloud && p.Count >= 2 ? MarkupGeometry.RectPoints(p[0], p[1]) : p;
                        if (poly.Count < 2) break;
                        double arcLen = it.TextHeight > 0 ? it.TextHeight : ob.Px(24);
                        var cloud = MarkupGeometry.CloudPath(poly, poly.Count >= 3, arcLen);
                        ob.Polyline(cloud, false, c, w);
                        if (!string.IsNullOrEmpty(it.Text))
                        {
                            var b = Box2.Empty;
                            foreach (var q in poly) b.Add(q);
                            ob.Text(it.Text, new Vec2(b.MaxX, b.MaxY) + new Vec2(arcLen, arcLen), arcLen * 0.9, c, 0, TextAnchor.Left);
                        }
                        break;
                    }
                case MarkupKind.Arrow:
                    if (p.Count >= 2)
                    {
                        ob.ThickLine(p[0], p[1], c, w);
                        ob.Arrow(p[1], p[0], c, 10 + 3 * w);
                    }
                    break;
                case MarkupKind.Text:
                    {
                        double th = it.TextHeight > 0 ? it.TextHeight : labelH;
                        var box = ob.Text(it.Text, p[0], th, c, 0, TextAnchor.Left, false, it.Filled ? labelBg : 0);
                        if (selected && box != null) ob.Polyline(box, true, c, 1);
                        break;
                    }
                case MarkupKind.Leader:
                    if (p.Count >= 2)
                    {
                        double th = it.TextHeight > 0 ? it.TextHeight : labelH;
                        ob.ThickLine(p[0], p[1], c, w);
                        ob.Arrow(p[0], p[1], c, 10 + 3 * w);
                        bool right = p[1].X >= p[0].X;
                        var box = ob.Text(it.Text, p[1] + new Vec2(right ? th * 0.3 : -th * 0.3, th * 0.25), th, c, 0, right ? TextAnchor.Left : TextAnchor.Right, false, 0);
                        if (box != null)
                        {
                            // 文字下划线连接引线
                            double y = p[1].Y;
                            double x2 = right ? box[1].X : box[0].X;
                            ob.ThickLine(p[1], new Vec2(x2, y), c, w);
                        }
                    }
                    break;
                case MarkupKind.Pin:
                    {
                        double s = ob.Px(9);
                        Vec2 head = p[0] + new Vec2(0, s * 2.6);
                        ob.Tri(p[0], head + new Vec2(-s * 0.6, -s * 0.4), head + new Vec2(s * 0.6, -s * 0.4), c);
                        ob.Disc(head, s, c, 20);
                        ob.Disc(head, s * 0.4, OverlayBuilder.Rgb(0xFFFFFF), 12);
                        if (!string.IsNullOrEmpty(it.Text))
                        {
                            ob.Text(it.Text, head + new Vec2(s * 1.4, 0), labelH, c, 0, TextAnchor.Left, true, labelBg);
                        }
                        break;
                    }
            }

            if (selected)
            {
                // 夹点
                double g = ob.Px(4);
                foreach (var q in p)
                {
                    ob.Quad(q + new Vec2(-g, -g), q + new Vec2(g, -g), q + new Vec2(g, g), q + new Vec2(-g, g), OverlayBuilder.Rgb(SelectColor));
                }
            }
        }

        /// <summary>测量线两端的垂直短线</summary>
        private static void EndBars(OverlayBuilder ob, Vec2 a, Vec2 b, uint c, double w)
        {
            Vec2 d = b - a;
            if (d.LengthSquared < 1e-300) return;
            Vec2 n = d.Perp.Normalized() * ob.Px(6);
            ob.ThickLine(a - n, a + n, c, w);
            ob.ThickLine(b - n, b + n, c, w);
        }

        /// <summary>沿线方向的标签（保持文字正向可读）</summary>
        private static void AlongLabel(OverlayBuilder ob, Vec2 a, Vec2 b, string text, double h, uint c, uint bg)
        {
            if (string.IsNullOrEmpty(text)) return;
            Vec2 d = b - a;
            double ang = d.Angle;
            if (ang > Math.PI / 2 + 1e-9) ang -= Math.PI;
            if (ang <= -Math.PI / 2 + 1e-9) ang += Math.PI;
            Vec2 mid = (a + b) * 0.5;
            Vec2 up = Vec2.FromAngle(ang + Math.PI / 2);
            ob.Text(text, mid + up * (h * 0.35), h, c, ang, TextAnchor.Center, false, bg);
        }

        private static void Dashed(OverlayBuilder ob, IReadOnlyList<Vec2> pts, bool closed, uint c, double dash)
        {
            int n = pts.Count;
            int segs = closed ? n : n - 1;
            for (int i = 0; i < segs; i++)
            {
                Vec2 a = pts[i], b = pts[(i + 1) % n];
                double len = Vec2.Distance(a, b);
                int k = Math.Max(1, (int)(len / dash));
                for (int j = 0; j < k; j += 2)
                {
                    ob.Line(Vec2.Lerp(a, b, (double)j / k), Vec2.Lerp(a, b, Math.Min(1, (double)(j + 1) / k)), c);
                }
            }
        }
    }
}
