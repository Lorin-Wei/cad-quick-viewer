using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using CadViewer.Core.Geometry;

namespace CadViewer.Core.Markup
{
    /// <summary>批注 / 测量 / 绘制对象类型</summary>
    public enum MarkupKind
    {
        // 测量
        MeasureDistance,      // 两点距离（对齐）
        MeasureLinear,        // 水平/垂直距离
        MeasureContinuous,    // 连续测量（累加）
        MeasureArea,          // 多边形面积 + 周长
        MeasureRectArea,      // 矩形面积
        MeasureAngle,         // 三点角度
        MeasureCoordinate,    // 坐标
        MeasureArc,           // 弧长（三点）
        MeasureRadius,        // 圆/圆弧半径
        MeasurePick,          // 点选对象测长度/面积
        MeasureBatch,         // 框选批量测量（长度合计）

        // 绘图
        Line,
        Polyline,
        Rectangle,
        Circle,
        Ellipse,
        Cloud,                // 云线（矩形）
        CloudPolygon,         // 云线（多边形）
        Freehand,
        Arrow,

        // 标注
        Text,
        Leader,               // 引线文字
        DimAligned,           // 对齐尺寸标注
        DimLinear,            // 线性尺寸标注
        Pin,                  // 图钉标记

        // 后加的类型放在最后，已保存的批注文件按序号存类型，不能打乱
        MeasurePickArea,      // 点选闭合图形测面积
    }

    /// <summary>一条批注/测量/绘制记录。坐标为世界坐标（模型或布局空间）</summary>
    public sealed class MarkupItem
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public MarkupKind Kind { get; set; }

        /// <summary>所在空间名（"模型" 或布局名）</summary>
        public string Space { get; set; } = "模型";

        /// <summary>控制点，按 [x0,y0,x1,y1,...] 存储便于序列化</summary>
        public List<double> Coords { get; set; } = new List<double>();

        /// <summary>颜色 0xRRGGBB</summary>
        public uint Color { get; set; } = 0xFF3030;

        /// <summary>线宽（像素）</summary>
        public double LineWidth { get; set; } = 2;

        /// <summary>文字高度（世界单位；测量标签用屏幕像素，见 LabelPx）</summary>
        public double TextHeight { get; set; }

        public string Text { get; set; }

        public bool Filled { get; set; }

        /// <summary>测量值（长度/面积/角度，已乘以比例）</summary>
        public double Value { get; set; }

        /// <summary>辅助值（例如面积测量的周长）</summary>
        public double Value2 { get; set; }

        public DateTime Created { get; set; } = DateTime.Now;

        public bool Visible { get; set; } = true;

        /// <summary>备注</summary>
        public string Note { get; set; }

        [JsonIgnore]
        public int PointCount => Coords.Count / 2;

        public Vec2 P(int i) => new Vec2(Coords[i * 2], Coords[i * 2 + 1]);

        public IEnumerable<Vec2> Points()
        {
            for (int i = 0; i + 1 < Coords.Count; i += 2) yield return new Vec2(Coords[i], Coords[i + 1]);
        }

        public void SetPoints(IEnumerable<Vec2> pts)
        {
            Coords = new List<double>();
            foreach (var p in pts)
            {
                Coords.Add(p.X);
                Coords.Add(p.Y);
            }
        }

        public void AddPoint(Vec2 p)
        {
            Coords.Add(p.X);
            Coords.Add(p.Y);
        }

        public MarkupItem Clone()
        {
            var c = (MarkupItem)MemberwiseClone();
            c.Coords = new List<double>(Coords);
            return c;
        }

        public bool IsMeasure => Kind <= MarkupKind.MeasureBatch || Kind == MarkupKind.MeasurePickArea;

        public static string KindName(MarkupKind k) => k switch
        {
            MarkupKind.MeasureDistance => "距离",
            MarkupKind.MeasureLinear => "线性距离",
            MarkupKind.MeasureContinuous => "连续测量",
            MarkupKind.MeasureArea => "面积",
            MarkupKind.MeasureRectArea => "矩形面积",
            MarkupKind.MeasureAngle => "角度",
            MarkupKind.MeasureCoordinate => "坐标",
            MarkupKind.MeasureArc => "弧长",
            MarkupKind.MeasureRadius => "半径",
            MarkupKind.MeasurePick => "对象长度",
            MarkupKind.MeasureBatch => "批量测量",
            MarkupKind.MeasurePickArea => "点选面积",
            MarkupKind.Line => "直线",
            MarkupKind.Polyline => "多段线",
            MarkupKind.Rectangle => "矩形",
            MarkupKind.Circle => "圆",
            MarkupKind.Ellipse => "椭圆",
            MarkupKind.Cloud => "矩形云线",
            MarkupKind.CloudPolygon => "多边形云线",
            MarkupKind.Freehand => "手绘",
            MarkupKind.Arrow => "箭头",
            MarkupKind.Text => "文字",
            MarkupKind.Leader => "引线文字",
            MarkupKind.DimAligned => "对齐标注",
            MarkupKind.DimLinear => "线性标注",
            MarkupKind.Pin => "图钉",
            _ => k.ToString(),
        };
    }

    /// <summary>测量单位与比例设置</summary>
    public sealed class MeasureSettings
    {
        /// <summary>图纸单位换算：1 个图形单位 = 多少毫米（INSUNITS 推断，默认 1）</summary>
        public double UnitToMm { get; set; } = 1;

        /// <summary>用户比例：测量结果额外乘的系数（例如图纸按 1:100 绘制时设为 100）</summary>
        public double Scale { get; set; } = 1;

        /// <summary>显示单位：mm / cm / m</summary>
        public string Unit { get; set; } = "mm";

        /// <summary>小数位数</summary>
        public int Decimals { get; set; } = 2;

        public double LengthFactor
        {
            get
            {
                double toUnit = Unit switch { "m" => 0.001, "cm" => 0.1, "km" => 1e-6, _ => 1 };
                return UnitToMm * Scale * toUnit;
            }
        }

        public string FormatLength(double rawLength) => (rawLength * LengthFactor).ToString("F" + Decimals, CultureInfo.InvariantCulture) + Unit;

        public string FormatArea(double rawArea)
        {
            double f = LengthFactor;
            double v = rawArea * f * f;
            string au = Unit + "²";
            if (Unit == "mm" && v > 1e5)
            {
                // 毫米单位下面积通常换算到平方米显示
                return (v / 1e6).ToString("F" + Decimals, CultureInfo.InvariantCulture) + "m²";
            }
            return v.ToString("F" + Decimals, CultureInfo.InvariantCulture) + au;
        }

        public static string FormatAngle(double radians) => (radians * 180 / Math.PI).ToString("F2", CultureInfo.InvariantCulture) + "°";

        public MeasureSettings Clone() => (MeasureSettings)MemberwiseClone();
    }

    /// <summary>一张图纸对应的批注文件内容</summary>
    public sealed class MarkupDocument
    {
        public string DrawingPath { get; set; }
        public long DrawingSize { get; set; }
        public DateTime DrawingTime { get; set; }
        public MeasureSettings Measure { get; set; } = new MeasureSettings();
        public List<MarkupItem> Items { get; set; } = new List<MarkupItem>();

        public IEnumerable<MarkupItem> InSpace(string space) => Items.Where(i => i.Space == space);
    }
}
