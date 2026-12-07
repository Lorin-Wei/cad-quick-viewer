using System.Collections.Generic;
using System.Runtime.InteropServices;
using CadViewer.Core.Geometry;

namespace CadViewer.Core.Scene
{
    /// <summary>GPU 顶点：相对原点的 float 坐标 + 绘制次序深度 + RGBA 颜色</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct GpuVertex
    {
        public float X;
        public float Y;
        public float Z;
        public uint Color;

        public GpuVertex(float x, float y, float z, uint color)
        {
            X = x; Y = y; Z = z; Color = color;
        }

        public const int SizeInBytes = 16;
    }

    /// <summary>颜色编码工具。A=0 表示"前景色"（ACI 7 / 白色），A=1 表示"背景色"（遮罩）</summary>
    public static class ColorCode
    {
        public const uint Foreground = 0x00FFFFFFu;
        public const uint Background = 0x01000000u;

        public static uint Rgb(byte r, byte g, byte b) => 0xFF000000u | ((uint)b << 16) | ((uint)g << 8) | r;

        public static byte R(uint c) => (byte)(c & 0xFF);
        public static byte G(uint c) => (byte)((c >> 8) & 0xFF);
        public static byte B(uint c) => (byte)((c >> 16) & 0xFF);
        public static byte A(uint c) => (byte)(c >> 24);
    }

    /// <summary>图层信息</summary>
    public sealed class SceneLayer
    {
        public int Index { get; init; }
        public string Name { get; init; }
        public uint Color { get; init; }
        public bool InitiallyOn { get; init; }
        public bool Frozen { get; init; }
        public bool Visible { get; set; }
        public long PrimitiveCount { get; set; }
    }

    /// <summary>图中的一段文字（世界坐标）</summary>
    public sealed class SceneText
    {
        public string Text;
        public Vec2 Position;
        public Vec2 Direction;
        public double Height;
        public int Layer;
    }

    /// <summary>某一图层在顶点缓冲中的范围</summary>
    public struct LayerRange
    {
        public int Layer;
        public int Start;
        public int Count;
        /// <summary>线宽（1/100 mm，只用于线条；0 = 细线）</summary>
        public int Weight;
    }

    /// <summary>一种图元（线/三角/点）的全部顶点，按图层分段</summary>
    public sealed class PrimitiveBuffer
    {
        public GpuVertex[] Vertices = System.Array.Empty<GpuVertex>();
        public int VertexCount;
        public LayerRange[] Ranges = System.Array.Empty<LayerRange>();
    }

    /// <summary>布局中的视口（图纸空间看模型空间的窗口）</summary>
    public sealed class SceneViewport
    {
        /// <summary>图纸空间中的视口中心和尺寸</summary>
        public Vec2 PaperCenter;
        public double PaperWidth;
        public double PaperHeight;

        /// <summary>模型空间中的视图中心（DCS）与视图高度</summary>
        public Vec2 ViewCenter;
        public Vec2 ViewTarget;
        public double ViewHeight;
        public double TwistAngle;

        /// <summary>多边形裁剪边界（图纸坐标，可空表示矩形）</summary>
        public Vec2[] ClipPolygon;

        /// <summary>视口冻结的图层索引</summary>
        public HashSet<int> FrozenLayers = new HashSet<int>();

        /// <summary>模型点 → 图纸点 的二维仿射（a,b,c,d,e,f：x'=a*x+b*y+c，y'=d*x+e*y+f）</summary>
        public double[] ModelToPaper()
        {
            double s = ViewHeight > 1e-12 ? PaperHeight / ViewHeight : 1;
            double cos = System.Math.Cos(-TwistAngle), sin = System.Math.Sin(-TwistAngle);
            // DCS = R(-twist) * (p - target)；paper = center + (DCS - viewCenter) * s
            double a = cos * s, b = -sin * s, d = sin * s, e = cos * s;
            double tx = -(a * ViewTarget.X + b * ViewTarget.Y) - ViewCenter.X * s + PaperCenter.X;
            double ty = -(d * ViewTarget.X + e * ViewTarget.Y) - ViewCenter.Y * s + PaperCenter.Y;
            return new[] { a, b, tx, d, e, ty };
        }
    }

    /// <summary>一个空间（模型空间或某个布局）的可渲染数据</summary>
    public sealed class SceneSpace
    {
        public string Name { get; init; }
        public bool IsModel { get; init; }
        public int TabOrder { get; init; }

        /// <summary>float 顶点相对的原点（世界坐标）</summary>
        public Vec2 Origin;

        /// <summary>世界坐标范围</summary>
        public Box2 Extents = Box2.Empty;

        /// <summary>"全图"使用的范围（排除远处零星对象）</summary>
        public Box2 FitExtents = Box2.Empty;

        public Box2 ViewExtents => FitExtents.IsEmpty ? Extents : FitExtents;

        public PrimitiveBuffer Lines = new PrimitiveBuffer();
        public PrimitiveBuffer Triangles = new PrimitiveBuffer();
        public PrimitiveBuffer Points = new PrimitiveBuffer();

        /// <summary>绘制次序最大值（用于深度归一化）</summary>
        public int MaxOrder;

        public List<SceneViewport> Viewports = new List<SceneViewport>();

        /// <summary>图纸边界（布局用）</summary>
        public Box2 PaperBounds = Box2.Empty;

        public SnapGeometry Snap;

        /// <summary>空间内所有文字（查找文字用）</summary>
        public List<SceneText> Texts = new List<SceneText>();

        /// <summary>是否已构建（布局在首次切换时才构建）</summary>
        public bool IsBuilt { get; set; }

        /// <summary>延迟构建动作</summary>
        public System.Action BuildAction { get; set; }
    }

    /// <summary>一张图纸的完整场景</summary>
    public sealed class DrawingScene
    {
        public string FilePath { get; init; }
        public string Version { get; init; }
        public List<SceneLayer> Layers { get; } = new List<SceneLayer>();
        public List<SceneSpace> Spaces { get; } = new List<SceneSpace>();
        public SceneSpace Model => Spaces.Count > 0 ? Spaces[0] : null;

        /// <summary>未能显示的天正等自定义对象统计（类名 → 数量）</summary>
        public Dictionary<string, int> UnsupportedObjects { get; } = new Dictionary<string, int>();

        /// <summary>缺失的字体（原名 → 替换字体）</summary>
        public Dictionary<string, string> MissingFonts { get; } = new Dictionary<string, string>();

        public List<string> MissingXrefs { get; } = new List<string>();

        /// <summary>模型空间块数量统计</summary>
        public List<BlockCount> BlockCounts { get; set; } = new List<BlockCount>();

        /// <summary>构建耗时分布（顶层实体类型 → 毫秒），用于性能分析</summary>
        public Dictionary<string, double> BuildProfile { get; } = new Dictionary<string, double>();

        public double ReadMilliseconds { get; set; }

        /// <summary>是否从本地缓存载入</summary>
        public bool FromCache { get; set; }

        /// <summary>从缓存载入的耗时</summary>
        public double CacheLoadMilliseconds { get; set; }

        /// <summary>引用的外部参照文件（用于判断缓存是否过期）</summary>
        public List<string> XrefFiles { get; } = new List<string>();
        public double BuildMilliseconds { get; set; }
        public long EntityCount { get; set; }

        /// <summary>图形单位（INSUNITS）</summary>
        public int InsUnits { get; set; }

        private readonly object _buildLock = new object();

        /// <summary>确保空间已构建（布局延迟构建），返回是否新构建</summary>
        public bool EnsureBuilt(SceneSpace space)
        {
            if (space == null || space.IsBuilt) return false;
            lock (_buildLock)
            {
                if (space.IsBuilt) return false;
                try
                {
                    space.BuildAction?.Invoke();
                }
                finally
                {
                    space.IsBuilt = true;
                    space.BuildAction = null;
                }
                return true;
            }
        }
    }
}
