using System;
using System.Collections.Generic;
using CadViewer.Core.Geometry;
using CadViewer.Core.Scene;
using CadViewer.Core.Text;

namespace CadViewer.Render
{
    public enum TextAnchor
    {
        Left,
        Center,
        Right,
    }

    /// <summary>
    /// 构建叠加层几何：粗线、箭头、文字（TrueType 三角形）、屏幕空间标记。
    /// 每帧按当前视图重建，线宽和标签字号可以保持屏幕像素大小不变。
    /// </summary>
    public sealed class OverlayBuilder
    {
        private readonly OverlayGeometry _g;
        private readonly ViewState _v;
        private readonly Vec2 _origin;
        private static TrueTypeFont _font;
        private static StyleFonts _fonts;

        public OverlayBuilder(OverlayGeometry g, ViewState v, Vec2 origin)
        {
            _g = g;
            _v = v;
            _origin = origin;
            if (_font == null)
            {
                _font = FontManager.Default.GetTrueType("Microsoft YaHei") ?? FontManager.Default.GetTrueType("SimSun");
                _fonts = new StyleFonts { Main = _font };
            }
        }

        public ViewState View => _v;

        /// <summary>像素 → 世界长度</summary>
        public double Px(double px) => px / _v.Scale;

        public static uint Rgb(uint rgb, byte alpha = 255) => ((uint)alpha << 24) | ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);

        private GpuVertex V(Vec2 p, uint c) => new GpuVertex((float)(p.X - _origin.X), (float)(p.Y - _origin.Y), 0, c);

        /// <summary>细线（1 像素）</summary>
        public void Line(Vec2 a, Vec2 b, uint color)
        {
            _g.Lines.Add(V(a, color));
            _g.Lines.Add(V(b, color));
        }

        /// <summary>粗线（像素宽度），用两个三角形表示</summary>
        public void ThickLine(Vec2 a, Vec2 b, uint color, double widthPx)
        {
            if (widthPx <= 1.2)
            {
                Line(a, b, color);
                return;
            }
            Vec2 d = b - a;
            double len = d.Length;
            if (len < 1e-300) return;
            Vec2 n = d.Perp / len * Px(widthPx / 2);
            Tri(a + n, a - n, b - n, color);
            Tri(a + n, b - n, b + n, color);
        }

        public void Polyline(IReadOnlyList<Vec2> pts, bool closed, uint color, double widthPx)
        {
            for (int i = 0; i + 1 < pts.Count; i++) ThickLine(pts[i], pts[i + 1], color, widthPx);
            if (closed && pts.Count > 2) ThickLine(pts[pts.Count - 1], pts[0], color, widthPx);
            if (widthPx > 2.5)
            {
                // 转角补圆点，避免粗线折角处出现缺口
                foreach (var p in pts) Disc(p, Px(widthPx / 2), color, 8);
            }
        }

        public void Tri(Vec2 a, Vec2 b, Vec2 c, uint color)
        {
            _g.Triangles.Add(V(a, color));
            _g.Triangles.Add(V(b, color));
            _g.Triangles.Add(V(c, color));
        }

        public void Quad(Vec2 a, Vec2 b, Vec2 c, Vec2 d, uint color)
        {
            Tri(a, b, c, color);
            Tri(a, c, d, color);
        }

        public void FillPolygon(IReadOnlyList<Vec2> pts, uint color)
        {
            if (pts.Count < 3) return;
            var arr = new Vec2[pts.Count];
            for (int i = 0; i < arr.Length; i++) arr[i] = pts[i];
            var tris = Tessellator.Triangulate(new[] { arr }, evenOdd: true);
            for (int i = 0; i + 2 < tris.Count; i += 3) Tri(tris[i], tris[i + 1], tris[i + 2], color);
        }

        public void Disc(Vec2 c, double r, uint color, int segs = 16)
        {
            for (int i = 0; i < segs; i++)
            {
                double a0 = Math.PI * 2 * i / segs, a1 = Math.PI * 2 * (i + 1) / segs;
                Tri(c, c + Vec2.FromAngle(a0, r), c + Vec2.FromAngle(a1, r), color);
            }
        }

        public void Circle(Vec2 c, double r, uint color, double widthPx, int segs = 72)
        {
            var pts = new List<Vec2>(segs);
            for (int i = 0; i < segs; i++) pts.Add(c + Vec2.FromAngle(Math.PI * 2 * i / segs, r));
            Polyline(pts, true, color, widthPx);
        }

        /// <summary>实心箭头，tip 为箭尖，from 为箭尾方向上的点</summary>
        public void Arrow(Vec2 tip, Vec2 from, uint color, double sizePx)
        {
            Vec2 d = from - tip;
            double l = d.Length;
            if (l < 1e-300) return;
            Vec2 u = d / l;
            double s = Px(sizePx);
            Vec2 b = tip + u * s;
            Vec2 n = u.Perp * (s * 0.35);
            Tri(tip, b + n, b - n, color);
        }

        /// <summary>建筑标注用的 45° 斜短线</summary>
        public void Tick(Vec2 p, Vec2 dir, uint color, double sizePx, double widthPx)
        {
            Vec2 u = dir.Normalized();
            Vec2 t = (u + u.Perp).Normalized() * Px(sizePx / 2);
            ThickLine(p - t, p + t, color, widthPx);
        }

        /// <summary>文字。heightWorld 为世界单位字高；rotation 为弧度；返回文字的世界包围盒四角</summary>
        public Vec2[] Text(string text, Vec2 pos, double heightWorld, uint color, double rotation = 0, TextAnchor anchor = TextAnchor.Center,
            bool vCenter = false, uint background = 0, double lineSpacing = 1.35)
        {
            if (string.IsNullOrEmpty(text) || _font == null || heightWorld <= 0) return null;
            var tl = new TextLayout(FontManager.Default);
            string[] lines = text.Replace("\r", "").Split('\n');
            var layouts = new List<TextLayoutResult>();
            double maxW = 0;
            foreach (var ln in lines)
            {
                var r = tl.LayoutLine(ln, _fonts, heightWorld, 1, 0);
                layouts.Add(r);
                maxW = Math.Max(maxW, r.Width);
            }
            double pitch = heightWorld * lineSpacing;
            double totalH = heightWorld + pitch * (lines.Length - 1);
            // 局部坐标：第一行基线 y=0，向下排
            double top = heightWorld;
            double bottom = -pitch * (lines.Length - 1) - heightWorld * 0.25;
            double yShift = vCenter ? -(top + bottom) / 2 : -bottom;
            double cos = Math.Cos(rotation), sin = Math.Sin(rotation);
            Vec2 Map(double x, double y) => pos + new Vec2((x) * cos - (y + yShift) * sin, (x) * sin + (y + yShift) * cos);

            double pad = heightWorld * 0.3;
            double bx0 = anchor == TextAnchor.Left ? 0 : anchor == TextAnchor.Center ? -maxW / 2 : -maxW;
            var box = new[]
            {
                Map(bx0 - pad, bottom - pad * 0.5), Map(bx0 + maxW + pad, bottom - pad * 0.5),
                Map(bx0 + maxW + pad, top + pad * 0.5), Map(bx0 - pad, top + pad * 0.5),
            };
            if (background != 0)
            {
                Quad(box[0], box[1], box[2], box[3], background);
            }
            for (int li = 0; li < layouts.Count; li++)
            {
                var r = layouts[li];
                double x0 = anchor == TextAnchor.Left ? 0 : anchor == TextAnchor.Center ? -r.Width / 2 : -r.Width;
                double by = -pitch * li;
                foreach (var pg in r.Glyphs)
                {
                    var t = pg.Glyph.Triangles;
                    for (int i = 0; i + 5 < t.Length; i += 6)
                    {
                        Tri(Map(x0 + pg.X + t[i] * pg.Sx, by + t[i + 1] * pg.Sy),
                            Map(x0 + pg.X + t[i + 2] * pg.Sx, by + t[i + 3] * pg.Sy),
                            Map(x0 + pg.X + t[i + 4] * pg.Sx, by + t[i + 5] * pg.Sy), color);
                    }
                    var s = pg.Glyph.Segments;
                    for (int i = 0; i + 3 < s.Length; i += 4)
                    {
                        Line(Map(x0 + pg.X + s[i] * pg.Sx, by + s[i + 1] * pg.Sy), Map(x0 + pg.X + s[i + 2] * pg.Sx, by + s[i + 3] * pg.Sy), color);
                    }
                }
            }
            return box;
        }

        // ---------------- 屏幕空间（像素，左上原点）

        private static GpuVertex S(double x, double y, uint c) => new GpuVertex((float)x, (float)y, 0, c);

        public void ScreenLine(double x0, double y0, double x1, double y1, uint color)
        {
            _g.ScreenLines.Add(S(x0, y0, color));
            _g.ScreenLines.Add(S(x1, y1, color));
        }

        public void ScreenRect(double x0, double y0, double x1, double y1, uint color)
        {
            ScreenLine(x0, y0, x1, y0, color);
            ScreenLine(x1, y0, x1, y1, color);
            ScreenLine(x1, y1, x0, y1, color);
            ScreenLine(x0, y1, x0, y0, color);
        }
    }
}
