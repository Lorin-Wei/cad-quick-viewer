using System;
using CadViewer.Core.Geometry;

namespace CadViewer.Core.Scene
{
    /// <summary>图元输出目标：空间缓冲（SpaceSink）或块几何记录器（BlockRecorder）</summary>
    internal interface IPrimSink
    {
        void BeginEntity();
        void Line(Vec2 a, Vec2 b, uint color, int layer);
        void Polyline(ReadOnlySpan<Vec2> pts, bool closed, uint color, int layer);
        void Triangle(Vec2 a, Vec2 b, Vec2 c, uint color, int layer);
        void Triangles(ReadOnlySpan<Vec2> tris, uint color, int layer);
        void Point(Vec2 p, uint color, int layer);
        void SnapPolyline(ReadOnlySpan<Vec2> pts, bool closed, int layer, double length, double area, string type, ReadOnlySpan<byte> flags);
        void SnapArc(Vec2 center, double radius, double a0, double a1, bool full, ReadOnlySpan<Vec2> tess, int layer, string type);
        void SnapPoint(Vec2 p, int layer, string type);
        /// <summary>记录文字内容和位置（用于查找文字）</summary>
        void TextRecord(string text, Vec2 pos, Vec2 dir, double height, int layer);
        Box2 Extents { get; }
        /// <summary>之后输出的线条的线宽（1/100 mm）；负数为块继承标记，0~25 按细线</summary>
        short Weight { get; set; }
    }

    /// <summary>块缓存中的颜色、图层占位标记（重放时再按块参照解析）</summary>
    internal static class Markers
    {
        /// <summary>顶层（不在块内）</summary>
        public const int NoLayer = -1;
        /// <summary>块内 0 层：继承块参照的图层</summary>
        public const int InheritLayer = -2;
        /// <summary>BYBLOCK 颜色</summary>
        public const uint ByBlock = 0x02000000u;
        /// <summary>BYLAYER 且图层为继承：取块参照所在图层的颜色</summary>
        public const uint ByLayerInherit = 0x03000000u;

        /// <summary>线宽 BYLAYER 且图层为继承（块内 0 层）</summary>
        public const short WeightByLayerInherit = -1;
        /// <summary>线宽 BYBLOCK</summary>
        public const short WeightByBlock = -2;
        /// <summary>默认线宽 0.25 mm</summary>
        public const short WeightDefault = 25;

        public static bool IsMarker(uint c) => (c >> 24) == 2 || (c >> 24) == 3;
    }
}
