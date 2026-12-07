using System;
using System.Collections.Generic;
using CadViewer.Core.Geometry;
using CadViewer.Core.Util;

namespace CadViewer.Core.Scene
{
    public enum SnapKind : byte
    {
        Polyline,
        Circle,
        Arc,
        Point,
    }

    /// <summary>可捕捉/可测量的图形对象（世界坐标，双精度）</summary>
    public struct SnapEntity
    {
        public SnapKind Kind;
        public bool Closed;
        public int Layer;
        public int Start;
        public int Count;
        public Vec2 Center;
        public double Radius;
        /// <summary>圆弧起止角（弧度，逆时针）</summary>
        public double A0, A1;
        /// <summary>精确长度（含凸度圆弧）</summary>
        public double Length;
        /// <summary>闭合时的精确面积（绝对值）</summary>
        public double Area;
        /// <summary>来源实体类型名（用于显示）</summary>
        public string TypeName;
        /// <summary>该点是圆/圆弧的圆心标记</summary>
        public bool IsCenter;
        /// <summary>圆心标记所属的圆实体</summary>
        public int Owner;
    }

    /// <summary>
    /// 捕捉与测量用的几何数据：保存原始双精度坐标，并用静态 R 树索引所有线段。
    /// 文字笔画、填充图案和线型虚线不进入此结构。
    /// </summary>
    public sealed class SnapGeometry
    {
        public readonly ValueList<Vec2> Points = new ValueList<Vec2>(1024);
        /// <summary>每个点是否为真实顶点（1）还是曲线离散出的中间点（0）</summary>
        public readonly ValueList<byte> PointFlags = new ValueList<byte>(1024);
        public readonly ValueList<SnapEntity> Entities = new ValueList<SnapEntity>(256);

        // 线段：起点索引（终点为下一个点，闭合段用 -1 标记为回到实体起点）
        private readonly ValueList<int> _segStart = new ValueList<int>(1024);
        private readonly ValueList<int> _segEnd = new ValueList<int>(1024);
        private readonly ValueList<int> _segEntity = new ValueList<int>(1024);

        private PackedRTree _tree;

        public int SegmentCount => _segStart.Count;

        public void GetSegment(int i, out Vec2 a, out Vec2 b, out int entity)
        {
            a = Points[_segStart[i]];
            b = Points[_segEnd[i]];
            entity = _segEntity[i];
        }

        public int AddPolyline(ReadOnlySpan<Vec2> pts, bool closed, int layer, double length, double area, string typeName, ReadOnlySpan<byte> vertexFlags = default)
        {
            if (pts.Length < 2)
            {
                return -1;
            }
            int start = Points.Count;
            Points.AddRange(pts);
            if (vertexFlags.Length == pts.Length)
            {
                PointFlags.AddRange(vertexFlags);
            }
            else
            {
                for (int i = 0; i < pts.Length; i++) PointFlags.Add(1);
            }
            int id = Entities.Count;
            Entities.Add(new SnapEntity
            {
                Kind = SnapKind.Polyline,
                Closed = closed,
                Layer = layer,
                Start = start,
                Count = pts.Length,
                Length = length,
                Area = area,
                TypeName = typeName,
            });
            for (int i = 0; i < pts.Length - 1; i++)
            {
                AddSeg(start + i, start + i + 1, id);
            }
            if (closed && pts.Length > 2)
            {
                AddSeg(start + pts.Length - 1, start, id);
            }
            return id;
        }

        /// <summary>添加圆或圆弧；tess 为用于求交点的折线近似</summary>
        public int AddArc(Vec2 center, double radius, double a0, double a1, bool full, ReadOnlySpan<Vec2> tess, int layer, string typeName)
        {
            int start = Points.Count;
            Points.AddRange(tess);
            for (int i = 0; i < tess.Length; i++)
            {
                PointFlags.Add((byte)(!full && (i == 0 || i == tess.Length - 1) ? 1 : 0));
            }
            int id = Entities.Count;
            double sweep = full ? Math.PI * 2 : NormalizeSweep(a1 - a0);
            Entities.Add(new SnapEntity
            {
                Kind = full ? SnapKind.Circle : SnapKind.Arc,
                Closed = full,
                Layer = layer,
                Start = start,
                Count = tess.Length,
                Center = center,
                Radius = radius,
                A0 = a0,
                A1 = a0 + sweep,
                Length = radius * sweep,
                Area = full ? Math.PI * radius * radius : 0,
                TypeName = typeName,
            });
            for (int i = 0; i < tess.Length - 1; i++)
            {
                AddSeg(start + i, start + i + 1, id);
            }
            // 圆心作为独立的点加入索引，光标靠近圆心时也能捕捉
            int cstart = Points.Count;
            Points.Add(center);
            PointFlags.Add(0);
            int cid = Entities.Count;
            Entities.Add(new SnapEntity { Kind = SnapKind.Point, Layer = layer, Start = cstart, Count = 1, Center = center, TypeName = "圆心", IsCenter = true, Owner = id });
            AddSeg(cstart, cstart, cid);
            return id;
        }

        public int AddPoint(Vec2 p, int layer, string typeName)
        {
            int start = Points.Count;
            Points.Add(p);
            PointFlags.Add(1);
            int id = Entities.Count;
            Entities.Add(new SnapEntity { Kind = SnapKind.Point, Layer = layer, Start = start, Count = 1, Center = p, TypeName = typeName });
            AddSeg(start, start, id);
            return id;
        }

        public bool IsVertex(int pointIndex) => PointFlags[pointIndex] != 0;

        public int SegmentStartIndex(int seg) => _segStart[seg];
        public int SegmentEndIndex(int seg) => _segEnd[seg];

        // ---- 缓存读写用
        internal ValueList<int> SegStarts => _segStart;
        internal ValueList<int> SegEnds => _segEnd;
        internal ValueList<int> SegEntities => _segEntity;

        private void AddSeg(int a, int b, int entity)
        {
            _segStart.Add(a);
            _segEnd.Add(b);
            _segEntity.Add(entity);
        }

        public static double NormalizeSweep(double s)
        {
            while (s <= 0) s += Math.PI * 2;
            while (s > Math.PI * 2 + 1e-12) s -= Math.PI * 2;
            return s;
        }

        private System.Threading.Tasks.Task _indexTask;

        /// <summary>在后台建立空间索引，打开图纸时不必等待；第一次查询时若未完成会等它完成</summary>
        public void BuildIndexInBackground(Vec2 origin)
        {
            _indexTask = System.Threading.Tasks.Task.Run(() => BuildIndex(origin));
        }

        private void EnsureIndex()
        {
            var t = _indexTask;
            if (t != null && !t.IsCompleted) t.Wait();
        }

        /// <summary>建立空间索引（加载完成后调用一次）</summary>
        public void BuildIndex(Vec2 origin)
        {
            int n = _segStart.Count;
            var boxes = new float[n * 4];
            for (int i = 0; i < n; i++)
            {
                Vec2 a = Points[_segStart[i]] - origin;
                Vec2 b = Points[_segEnd[i]] - origin;
                boxes[i * 4] = (float)Math.Min(a.X, b.X);
                boxes[i * 4 + 1] = (float)Math.Min(a.Y, b.Y);
                boxes[i * 4 + 2] = (float)Math.Max(a.X, b.X);
                boxes[i * 4 + 3] = (float)Math.Max(a.Y, b.Y);
            }
            _tree = new PackedRTree(boxes, n, origin);
        }

        /// <summary>查询与框相交的线段索引</summary>
        public void Query(Box2 box, List<int> result)
        {
            result.Clear();
            EnsureIndex();
            _tree?.Query(box, result);
        }
    }

    /// <summary>静态打包 R 树（STR 排序），叶子存线段索引，坐标为相对原点的 float</summary>
    public sealed class PackedRTree
    {
        private const int NodeSize = 16;
        private readonly Vec2 _origin;
        // 每层的节点框（minx,miny,maxx,maxy）
        private readonly List<float[]> _levels = new List<float[]>();
        private readonly List<int> _levelCounts = new List<int>();
        private readonly int[] _order; // 叶子层：排序后的位置 → 线段索引
        private readonly float[] _leafBoxes;

        public PackedRTree(float[] boxes, int n, Vec2 origin)
        {
            _origin = origin;
            _order = new int[n];
            for (int i = 0; i < n; i++) _order[i] = i;
            if (n == 0)
            {
                _leafBoxes = Array.Empty<float>();
                return;
            }

            // STR：先按 x 中心分条带，再在条带内按 y 中心排序
            var cx = new float[n];
            var cy = new float[n];
            for (int i = 0; i < n; i++)
            {
                cx[i] = (boxes[i * 4] + boxes[i * 4 + 2]) * 0.5f;
                cy[i] = (boxes[i * 4 + 1] + boxes[i * 4 + 3]) * 0.5f;
            }
            Array.Sort(cx.Clone() as float[], _order);
            int leafCount = (n + NodeSize - 1) / NodeSize;
            int slices = (int)Math.Ceiling(Math.Sqrt(leafCount));
            int perSlice = slices * NodeSize;
            var keys = new float[n];
            for (int k = 0; k < n; k++) keys[k] = cy[_order[k]];
            for (int s = 0; s < n; s += perSlice)
            {
                int len = Math.Min(perSlice, n - s);
                Array.Sort(keys, _order, s, len);
            }

            _leafBoxes = new float[n * 4];
            for (int i = 0; i < n; i++)
            {
                int src = _order[i] * 4;
                _leafBoxes[i * 4] = boxes[src];
                _leafBoxes[i * 4 + 1] = boxes[src + 1];
                _leafBoxes[i * 4 + 2] = boxes[src + 2];
                _leafBoxes[i * 4 + 3] = boxes[src + 3];
            }

            float[] child = _leafBoxes;
            int childCount = n;
            while (childCount > 1 || _levels.Count == 0)
            {
                int parentCount = (childCount + NodeSize - 1) / NodeSize;
                var parent = new float[parentCount * 4];
                for (int p = 0; p < parentCount; p++)
                {
                    float minx = float.MaxValue, miny = float.MaxValue, maxx = float.MinValue, maxy = float.MinValue;
                    int end = Math.Min(childCount, (p + 1) * NodeSize);
                    for (int c = p * NodeSize; c < end; c++)
                    {
                        minx = Math.Min(minx, child[c * 4]);
                        miny = Math.Min(miny, child[c * 4 + 1]);
                        maxx = Math.Max(maxx, child[c * 4 + 2]);
                        maxy = Math.Max(maxy, child[c * 4 + 3]);
                    }
                    parent[p * 4] = minx;
                    parent[p * 4 + 1] = miny;
                    parent[p * 4 + 2] = maxx;
                    parent[p * 4 + 3] = maxy;
                }
                _levels.Add(parent);
                _levelCounts.Add(parentCount);
                child = parent;
                childCount = parentCount;
                if (parentCount == 1) break;
            }
        }

        public void Query(Box2 box, List<int> result)
        {
            if (_leafBoxes.Length == 0) return;
            float qx0 = (float)(box.MinX - _origin.X), qy0 = (float)(box.MinY - _origin.Y);
            float qx1 = (float)(box.MaxX - _origin.X), qy1 = (float)(box.MaxY - _origin.Y);
            var stack = new Stack<(int level, int node)>();
            int top = _levels.Count - 1;
            for (int i = 0; i < _levelCounts[top]; i++) stack.Push((top, i));
            while (stack.Count > 0)
            {
                var (level, node) = stack.Pop();
                float[] arr = _levels[level];
                if (arr[node * 4] > qx1 || arr[node * 4 + 2] < qx0 || arr[node * 4 + 1] > qy1 || arr[node * 4 + 3] < qy0)
                {
                    continue;
                }
                int cStart = node * NodeSize;
                if (level == 0)
                {
                    int cEnd = Math.Min(_order.Length, cStart + NodeSize);
                    for (int c = cStart; c < cEnd; c++)
                    {
                        if (_leafBoxes[c * 4] > qx1 || _leafBoxes[c * 4 + 2] < qx0 || _leafBoxes[c * 4 + 1] > qy1 || _leafBoxes[c * 4 + 3] < qy0)
                        {
                            continue;
                        }
                        result.Add(_order[c]);
                    }
                }
                else
                {
                    int cEnd = Math.Min(_levelCounts[level - 1], cStart + NodeSize);
                    for (int c = cStart; c < cEnd; c++) stack.Push((level - 1, c));
                }
            }
        }
    }
}
