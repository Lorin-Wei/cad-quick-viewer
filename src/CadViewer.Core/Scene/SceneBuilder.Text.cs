using System;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadViewer.Core.Geometry;
using CadViewer.Core.Text;
using CSMath;

namespace CadViewer.Core.Scene
{
    public sealed partial class SceneBuilder
    {
        private StyleFonts FontsOf(TextStyle style) => _dc.Fonts(style, _fm, _scene.MissingFonts);

        /// <summary>把排版结果按变换输出到场景</summary>
        private void EmitLayout(TextLayoutResult r, in Affine3 m, uint color, int layer)
        {
            foreach (var pg in r.Glyphs)
            {
                uint col = pg.ColorOverride == 0 ? color : OverrideColor(pg.ColorOverride, color, layer);
                var g = pg.Glyph;
                var s = g.Segments;
                for (int i = 0; i + 3 < s.Length; i += 4)
                {
                    Vec2 a = Place(pg, s[i], s[i + 1]);
                    Vec2 b = Place(pg, s[i + 2], s[i + 3]);
                    _sink.Line(m.Apply(a), m.Apply(b), col, layer);
                }
                var t = g.Triangles;
                for (int i = 0; i + 5 < t.Length; i += 6)
                {
                    _sink.Triangle(m.Apply(Place(pg, t[i], t[i + 1])), m.Apply(Place(pg, t[i + 2], t[i + 3])), m.Apply(Place(pg, t[i + 4], t[i + 5])), col, layer);
                }
            }
            foreach (var (a, b, oc) in r.Lines)
            {
                uint col = oc == 0 ? color : OverrideColor(oc, color, layer);
                _sink.Line(m.Apply(a), m.Apply(b), col, layer);
            }
        }

        private static Vec2 Place(in PlacedGlyph pg, double gx, double gy)
        {
            return new Vec2(pg.X + gx * pg.Sx + gy * pg.Sy * pg.Shear, pg.Y + gy * pg.Sy);
        }

        private uint OverrideColor(int code, uint entityColor, int layer)
        {
            if ((code & unchecked((int)0x80000000)) != 0)
            {
                int rgb = code & 0xFFFFFF;
                // MTEXT \c 的值按 BGR 存放
                byte r = (byte)(rgb & 0xFF), g = (byte)((rgb >> 8) & 0xFF), b = (byte)((rgb >> 16) & 0xFF);
                if (r == 255 && g == 255 && b == 255) return ColorCode.Foreground;
                return ColorCode.Rgb(r, g, b);
            }
            if (code == 256) return layer == Markers.InheritLayer || (layer >= 0 && layer < _layerInfo.Count) ? LayerColor(layer) : entityColor;
            if (code == 0) return entityColor;
            return ToRgba(new ACadSharp.Color((short)code));
        }

        private void DrawText(TextEntity t, in Ctx c, int layer, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            _sink.BeginEntity();
            uint color = ColorOf(t, layer, c);
            var style = t.Style;
            var fonts = FontsOf(style);
            double height = t.Height > 0 ? t.Height : (style != null && style.Height > 0 ? style.Height : 2.5);
            double wf = t.WidthFactor > 0 ? t.WidthFactor : (style != null && style.Width > 0 ? style.Width : 1);
            double oblique = t.ObliqueAngle;

            var r = _tl.LayoutLine(value, fonts, height, wf, oblique);
            if (r.Glyphs.Count == 0 && r.Lines.Count == 0) return;

            double w = r.Width;
            var h = t.HorizontalAlignment;
            var v = t.VerticalAlignment;
            XYZ ins = t.InsertPoint;
            XYZ alp = t.AlignmentPoint;
            bool hasAlign = !(alp.X == 0 && alp.Y == 0 && alp.Z == 0) || !(ins.X == 0 && ins.Y == 0);
            double rot = t.Rotation;
            double xoff = 0, yoff = 0, sx = 1, sy = 1;
            XYZ refPt = ins;

            if (h == TextHorizontalAlignment.Aligned || h == TextHorizontalAlignment.Fit)
            {
                double dx = alp.X - ins.X, dy = alp.Y - ins.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len > 1e-12 && w > 1e-12)
                {
                    rot = Math.Atan2(dy, dx);
                    sx = len / w;
                    if (h == TextHorizontalAlignment.Aligned) sy = sx;
                }
            }
            else if (h != TextHorizontalAlignment.Left || v != TextVerticalAlignmentType.Baseline)
            {
                if (hasAlign) refPt = alp;
                if (h == TextHorizontalAlignment.Center || h == TextHorizontalAlignment.Middle) xoff = -w / 2;
                else if (h == TextHorizontalAlignment.Right) xoff = -w;
                if (h == TextHorizontalAlignment.Middle)
                {
                    yoff = -height / 2;
                }
                else
                {
                    switch (v)
                    {
                        case TextVerticalAlignmentType.Bottom: yoff = fonts.Main.Descent * height; break;
                        case TextVerticalAlignmentType.Middle: yoff = -height / 2; break;
                        case TextVerticalAlignmentType.Top: yoff = -height; break;
                    }
                }
            }

            double mx = t.Mirror.HasFlag(TextMirrorFlag.Backward) ? -1 : 1;
            double my = t.Mirror.HasFlag(TextMirrorFlag.UpsideDown) ? -1 : 1;
            Affine3 m = c.M * OcsOf(t.Normal) * Affine3.Translation(refPt.X, refPt.Y, refPt.Z) * Affine3.RotationZ(rot)
                        * Affine3.Scale(mx, my, 1) * Affine3.Scale(sx, sy, 1) * Affine3.Translation(xoff, yoff, 0);
            EmitLayout(r, m, color, layer);
            _sink.TextRecord(TextLayout.PlainText(value), m.Apply(w / 2, height / 2), m.ApplyVector(1, 0), height * m.ScaleXY, layer);
        }

        private void DrawMText(MText mt, in Ctx c, int layer)
        {
            DrawMTextCore(mt, c, layer, ColorOf(mt, layer, c), mt.Value);
        }

        private void DrawMTextCore(MText mt, in Ctx c, int layer, uint color, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            _sink.BeginEntity();
            var style = mt.Style;
            var fonts = FontsOf(style);
            double height = mt.Height > 0 ? mt.Height : (style != null && style.Height > 0 ? style.Height : 2.5);
            var p = new TextLayout.MTextParams
            {
                Value = value,
                Fonts = fonts,
                Height = height,
                WidthFactor = style != null && style.Width > 0 ? style.Width : 1,
                Oblique = style?.ObliqueAngle ?? 0,
                RectWidth = mt.RectangleWidth,
                LineSpacingFactor = mt.LineSpacing,
                Attachment = (int)mt.AttachmentPoint,
                DrawingDir = _dc.Directory,
            };
            var r = _tl.LayoutMText(p);
            if (r.Glyphs.Count == 0 && r.Lines.Count == 0) return;

            XYZ dir = mt.AlignmentPoint;
            double rot;
            Affine3 ocs = Affine3.Identity;
            if (Math.Abs(dir.X) > 1e-12 || Math.Abs(dir.Y) > 1e-12)
            {
                rot = Math.Atan2(dir.Y, dir.X);
            }
            else
            {
                rot = mt.Rotation;
                ocs = OcsOf(mt.Normal);
            }
            Affine3 m = c.M * ocs * Affine3.Translation(mt.InsertPoint.X, mt.InsertPoint.Y, mt.InsertPoint.Z) * Affine3.RotationZ(rot);

            // 背景遮罩
            if (mt.BackgroundFillFlags != BackgroundFillFlags.None && r.Glyphs.Count > 0)
            {
                Box2 b = Box2.Empty;
                foreach (var g in r.Glyphs)
                {
                    b.Add(g.X, g.Y - 0.2 * g.Sy);
                    b.Add(g.X + g.Glyph.Advance * g.Sx, g.Y + g.Sy);
                }
                double pad = (mt.BackgroundScale > 1 ? mt.BackgroundScale - 1 : 0.5) * height / 2;
                b = b.Inflate(pad);
                uint bg = mt.BackgroundFillFlags.HasFlag(BackgroundFillFlags.UseBackgroundFillColor)
                    ? ColorCode.Background
                    : ToRgba(mt.BackgroundColor);
                Vec2 a0 = m.Apply(b.MinX, b.MinY), a1 = m.Apply(b.MaxX, b.MinY), a2 = m.Apply(b.MaxX, b.MaxY), a3 = m.Apply(b.MinX, b.MaxY);
                _sink.Triangle(a0, a1, a2, bg, layer);
                _sink.Triangle(a0, a2, a3, bg, layer);
                _sink.BeginEntity();
            }

            EmitLayout(r, m, color, layer);
            if (r.Glyphs.Count > 0)
            {
                var b = Box2.Empty;
                foreach (var g in r.Glyphs) b.Add(g.X, g.Y);
                _sink.TextRecord(TextLayout.PlainMText(value), m.Apply(b.Center), m.ApplyVector(1, 0), height * m.ScaleXY, layer);
            }
        }

        /// <summary>代理图形中的文字</summary>
        private void DrawProxyText(string text, XYZ start, XYZ normal, XYZ direction, double height, double widthFactor, double oblique,
            StyleFonts fonts, in Affine3 m, uint color, int layer)
        {
            if (string.IsNullOrEmpty(text) || height <= 0) return;
            var r = _tl.LayoutLine(text, fonts, height, widthFactor > 0 ? widthFactor : 1, oblique);
            // 代理图形的位置和方向都是 WCS；法向朝下时文字在平面图中呈镜像
            double rot = Math.Atan2(direction.Y, direction.X);
            double mirror = normal.Z < 0 ? -1 : 1;
            Affine3 mm = m * Affine3.Translation(start.X, start.Y, start.Z) * Affine3.RotationZ(rot) * Affine3.Scale(1, mirror, 1);
            EmitLayout(r, mm, color, layer);
            _sink.TextRecord(TextLayout.PlainText(text), mm.Apply(r.Width / 2, height / 2), mm.ApplyVector(1, 0), height * mm.ScaleXY, layer);
        }
    }
}
