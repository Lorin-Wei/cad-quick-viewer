using System;

namespace CadViewer.Core.Text
{
    /// <summary>
    /// 单个字形的几何：线段（SHX 笔画）或三角形（TrueType 填充），坐标以"字高 = 1"归一化，基线在 y=0。
    /// </summary>
    public sealed class Glyph
    {
        /// <summary>线段端点对：x0,y0,x1,y1,...</summary>
        public float[] Segments = Array.Empty<float>();

        /// <summary>三角形顶点：x0,y0,x1,y1,x2,y2,...</summary>
        public float[] Triangles = Array.Empty<float>();

        /// <summary>前进宽度（字高 = 1 时）</summary>
        public double Advance;

        /// <summary>竖向前进量（SHX 字形结束时笔的 y 位置，一般为 0）</summary>
        public double AdvanceY;

        /// <summary>该字形是否来自替换字体</summary>
        public bool IsFallback;

        public static readonly Glyph Empty = new Glyph { Advance = 0.5 };
    }

    /// <summary>CAD 字体（SHX 或 TrueType）</summary>
    public interface ICadFont
    {
        string Name { get; }

        /// <summary>是否为 TrueType</summary>
        bool IsTrueType { get; }

        /// <summary>取字形，code 为 Unicode 码点（大字体由调用方转换为双字节码）</summary>
        Glyph GetGlyph(int code);

        bool HasGlyph(int code);

        /// <summary>下降部分（字高 = 1 时，正数）</summary>
        double Descent { get; }
    }
}
