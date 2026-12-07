using System;
using System.Collections.Generic;
using LibTessDotNet;

namespace CadViewer.Core.Geometry
{
    /// <summary>多边形三角化（支持孔洞、奇偶/非零规则），基于 LibTessDotNet</summary>
    public static class Tessellator
    {
        /// <summary>返回三角形顶点列表（每 3 个一组），坐标与输入相同</summary>
        public static List<Vec2> Triangulate(IReadOnlyList<Vec2[]> contours, bool evenOdd)
        {
            var result = new List<Vec2>();
            if (contours.Count == 0) return result;

            // 以第一个点为局部原点，避免大坐标在 float 精度下失真
            Vec2 o = contours[0][0];
            var tess = new Tess();
            tess.NoEmptyPolygons = true;
            int added = 0;
            foreach (var c in contours)
            {
                if (c.Length < 3) continue;
                var cv = new ContourVertex[c.Length];
                for (int i = 0; i < c.Length; i++)
                {
                    cv[i].Position = new Vec3((float)(c[i].X - o.X), (float)(c[i].Y - o.Y), 0);
                }
                tess.AddContour(cv, ContourOrientation.Original);
                added++;
            }
            if (added == 0) return result;
            try
            {
                tess.Tessellate(evenOdd ? WindingRule.EvenOdd : WindingRule.NonZero, ElementType.Polygons, 3);
            }
            catch (Exception)
            {
                return result;
            }
            var verts = tess.Vertices;
            var elems = tess.Elements;
            int n = tess.ElementCount;
            for (int i = 0; i < n * 3; i++)
            {
                int idx = elems[i];
                if (idx < 0) continue;
                var p = verts[idx].Position;
                result.Add(new Vec2(p.X + o.X, p.Y + o.Y));
            }
            return result;
        }
    }
}
