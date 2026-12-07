using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using CadViewer.Core.Geometry;
using CadViewer.Core.Util;

namespace CadViewer.Core.Text
{
    /// <summary>
    /// TrueType 字体：用 WPF GlyphTypeface 取轮廓，展平后三角化。
    /// AutoCAD 中 TrueType 文字的高度对应大写字母高度，这里以 CapsHeight 归一化。
    /// </summary>
    public sealed class TrueTypeFont : ICadFont
    {
        private readonly GlyphTypeface _gt;
        private readonly double _norm;
        private readonly object _lock = new object();
        private readonly ConcurrentDictionary<int, Glyph> _cache = new ConcurrentDictionary<int, Glyph>();

        public string Name { get; }
        public bool IsTrueType => true;
        public double Descent { get; }

        private TrueTypeFont(GlyphTypeface gt, string name)
        {
            _gt = gt;
            Name = name;
            double caps = gt.CapsHeight;
            if (!(caps > 0.3 && caps < 1.2))
            {
                caps = 0.7;
            }
            _norm = 1.0 / caps;
            Descent = gt.Baseline > 0 ? (gt.Height - gt.Baseline) * _norm : 0.2;
        }

        public static TrueTypeFont FromFile(string path)
        {
            try
            {
                // 直接按文件打开：Fonts.GetTypefaces(uri) 会返回整个字体目录里的所有字体，取第一个会拿错字体。
                // .ttc 是字体集合，取第一个字体（simsun.ttc 的第一个是宋体）。
                string full = Path.GetFullPath(path);
                var uri = new Uri(full);
                if (Path.GetExtension(full).Equals(".ttc", StringComparison.OrdinalIgnoreCase)) uri = new Uri(uri.AbsoluteUri + "#0");
                var gt = new GlyphTypeface(uri);
                return new TrueTypeFont(gt, Path.GetFileName(path));
            }
            catch (Exception)
            {
                // 字体文件损坏或格式不支持
            }
            return null;
        }

        public static TrueTypeFont FromFamily(string family, bool bold = false, bool italic = false)
        {
            try
            {
                var tf = new Typeface(new FontFamily(family), italic ? FontStyles.Italic : FontStyles.Normal,
                    bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
                if (tf.TryGetGlyphTypeface(out var gt))
                {
                    return new TrueTypeFont(gt, family);
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>字体文件里的家族名（用于建立文件名 → 家族名索引）</summary>
        public IEnumerable<string> FamilyNames => _gt.Win32FamilyNames.Values.Concat(_gt.FamilyNames.Values);

        public bool HasGlyph(int code) => _gt.CharacterToGlyphMap.ContainsKey(code);

        public Glyph GetGlyph(int code)
        {
            if (!_gt.CharacterToGlyphMap.TryGetValue(code, out ushort gi))
            {
                return null;
            }
            return _cache.GetOrAdd(code, _ => Build(gi));
        }

        private Glyph Build(ushort gi)
        {
            var contours = new List<Vec2[]>();
            double advance;
            lock (_lock)
            {
                advance = _gt.AdvanceWidths[gi] * _norm;
                System.Windows.Media.Geometry geo = _gt.GetGlyphOutline(gi, 1.0, 1.0);
                if (geo == null || geo.IsEmpty())
                {
                    return new Glyph { Advance = advance };
                }
                PathGeometry flat = geo.GetFlattenedPathGeometry(0.003, ToleranceType.Absolute);
                foreach (PathFigure fig in flat.Figures)
                {
                    var pts = new List<Vec2> { new Vec2(fig.StartPoint.X * _norm, -fig.StartPoint.Y * _norm) };
                    foreach (PathSegment seg in fig.Segments)
                    {
                        switch (seg)
                        {
                            case PolyLineSegment pl:
                                foreach (var p in pl.Points) pts.Add(new Vec2(p.X * _norm, -p.Y * _norm));
                                break;
                            case LineSegment ls:
                                pts.Add(new Vec2(ls.Point.X * _norm, -ls.Point.Y * _norm));
                                break;
                        }
                    }
                    if (pts.Count >= 3)
                    {
                        contours.Add(pts.ToArray());
                    }
                }
            }
            var tris = Tessellator.Triangulate(contours, evenOdd: false);
            var arr = new float[tris.Count * 2];
            for (int i = 0; i < tris.Count; i++)
            {
                arr[i * 2] = (float)tris[i].X;
                arr[i * 2 + 1] = (float)tris[i].Y;
            }
            return new Glyph { Triangles = arr, Advance = advance };
        }
    }
}
