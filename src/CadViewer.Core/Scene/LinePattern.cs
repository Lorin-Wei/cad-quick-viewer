using System;
using System.Collections.Generic;
using ACadSharp.Tables;
using CadViewer.Core.Geometry;

namespace CadViewer.Core.Scene
{
    /// <summary>线型图案（已乘以比例的世界长度）。正数为实线段，负数为空白，0 为点</summary>
    public sealed class LinePattern
    {
        public double[] Dashes;
        public double Length;

        /// <summary>单个实体最多生成的虚线段数，超出时按实线绘制（与 AutoCAD 的处理类似）</summary>
        public const int MaxDashesPerCurve = 20000;

        public static LinePattern Create(LineType lt, double scale)
        {
            if (lt == null || !(scale > 0)) return null;
            var list = new List<double>();
            double total = 0;
            foreach (var seg in lt.Segments)
            {
                double len = seg.Length * scale;
                list.Add(len);
                total += Math.Abs(len);
            }
            if (list.Count < 2 || !(total > 1e-12)) return null;
            bool anyGap = false;
            foreach (var d in list)
            {
                if (d < 0) anyGap = true;
            }
            if (!anyGap) return null;
            return new LinePattern { Dashes = list.ToArray(), Length = total };
        }

        /// <summary>
        /// 沿折线应用图案。emit 输出实线段（世界坐标），返回 false 表示虚线过密应改用实线。
        /// </summary>
        public bool Apply(IReadOnlyList<Vec2> pts, bool closed, Action<Vec2, Vec2> emit, Action<Vec2> dot)
        {
            double total = Curves.Length(pts, closed);
            if (total <= 0) return true;
            if (total / Length > MaxDashesPerCurve) return false;

            int n = pts.Count;
            int segCount = closed && n > 2 ? n : n - 1;
            int di = 0;
            double remain = Math.Abs(Dashes[0]);
            for (int s = 0; s < segCount; s++)
            {
                Vec2 a = pts[s];
                Vec2 b = pts[(s + 1) % n];
                Vec2 d = b - a;
                double segLen = d.Length;
                if (segLen < 1e-14) continue;
                Vec2 dir = d / segLen;
                double pos = 0;
                while (pos < segLen)
                {
                    double dash = Dashes[di];
                    double step = Math.Min(remain, segLen - pos);
                    if (dash > 0)
                    {
                        emit(a + dir * pos, a + dir * (pos + step));
                    }
                    else if (dash == 0 && remain == 0)
                    {
                        dot(a + dir * pos);
                    }
                    pos += step;
                    remain -= step;
                    if (remain <= 1e-12)
                    {
                        di = (di + 1) % Dashes.Length;
                        remain = Math.Abs(Dashes[di]);
                        if (Dashes[di] == 0)
                        {
                            dot(a + dir * Math.Min(pos, segLen));
                            di = (di + 1) % Dashes.Length;
                            remain = Math.Abs(Dashes[di]);
                        }
                    }
                }
            }
            return true;
        }
    }
}
