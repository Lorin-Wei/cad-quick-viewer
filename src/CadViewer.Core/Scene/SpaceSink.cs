using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using CadViewer.Core.Geometry;
using CadViewer.Core.Util;

namespace CadViewer.Core.Scene
{
    /// <summary>
    /// 收集一个空间的渲染图元。顶点按图层分桶，最后拼成连续缓冲。
    /// 每个实体开始时调用 BeginEntity 递增绘制次序，次序写进 Z 用于深度测试，保证后画的在上面。
    /// </summary>
    public sealed class SpaceSink : IPrimSink
    {
        void IPrimSink.SnapPolyline(ReadOnlySpan<Vec2> pts, bool closed, int layer, double length, double area, string type, ReadOnlySpan<byte> flags)
            => Snap.AddPolyline(pts, closed, layer, length, area, type, flags);

        void IPrimSink.SnapArc(Vec2 center, double radius, double a0, double a1, bool full, ReadOnlySpan<Vec2> tess, int layer, string type)
            => Snap.AddArc(center, radius, a0, a1, full, tess, layer, type);

        void IPrimSink.SnapPoint(Vec2 p, int layer, string type) => Snap.AddPoint(p, layer, type);

        private readonly List<SceneText> _texts = new List<SceneText>();

        void IPrimSink.TextRecord(string text, Vec2 pos, Vec2 dir, double height, int layer)
        {
            if (string.IsNullOrWhiteSpace(text) || !pos.IsFinite) return;
            _texts.Add(new SceneText { Text = text, Position = pos, Direction = dir, Height = height, Layer = layer });
        }

        private sealed class Bucket
        {
            public ValueList<GpuVertex> Lines;
            /// <summary>粗线（线宽 > 0.25 mm），按线宽分组</summary>
            public Dictionary<short, ValueList<GpuVertex>> Wide;
            public ValueList<GpuVertex> Tris;
            public ValueList<GpuVertex> Points;
            public long Count;
        }

        private Bucket[] _buckets = new Bucket[64];
        private bool _originSet;
        private Vec2 _origin;
        private float _z;
        private int _order;
        private Box2 _extents = Box2.Empty;

        public SnapGeometry Snap { get; } = new SnapGeometry();

        public short Weight { get; set; }

        private ValueList<GpuVertex> LineList(Bucket bk)
        {
            if (Weight > Markers.WeightDefault)
            {
                bk.Wide ??= new Dictionary<short, ValueList<GpuVertex>>();
                if (!bk.Wide.TryGetValue(Weight, out var w)) bk.Wide[Weight] = w = new ValueList<GpuVertex>(64);
                return w;
            }
            return bk.Lines ??= new ValueList<GpuVertex>(256);
        }

        /// <summary>为 false 时不更新范围（射线、构造线用）</summary>
        public bool TrackExtents { get; set; } = true;

        /// <summary>图层初始是否可见（计算全图范围时用）</summary>
        public Func<int, bool> LayerVisible { get; set; }

        public Box2 Extents => _extents;

        public int Order => _order;

        public SpaceSink(Vec2? origin = null)
        {
            if (origin.HasValue && origin.Value.IsFinite)
            {
                _origin = origin.Value;
                _originSet = true;
            }
        }

        public Vec2 Origin => _origin;

        public void BeginEntity()
        {
            _order++;
            _z = _order;
        }

        private Bucket GetBucket(int layer)
        {
            if (layer < 0) layer = 0;
            if (layer >= _buckets.Length)
            {
                Array.Resize(ref _buckets, Math.Max(layer + 1, _buckets.Length * 2));
            }
            return _buckets[layer] ??= new Bucket();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool Accept(Vec2 p)
        {
            if (!(Math.Abs(p.X) < 1e13 && Math.Abs(p.Y) < 1e13))
            {
                return false; // NaN 或超大坐标
            }
            if (!_originSet)
            {
                _origin = new Vec2(Math.Round(p.X), Math.Round(p.Y));
                _originSet = true;
            }
            if (TrackExtents)
            {
                _extents.Add(p.X, p.Y);
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private GpuVertex V(Vec2 p, uint color)
        {
            // 未解析的块颜色标记按前景色显示
            uint a = color >> 24;
            if (a == 2 || a == 3) color = ColorCode.Foreground;
            return new GpuVertex((float)(p.X - _origin.X), (float)(p.Y - _origin.Y), _z, color);
        }

        public void Line(Vec2 a, Vec2 b, uint color, int layer)
        {
            if (!Accept(a) | !Accept(b)) return;
            var bk = GetBucket(layer);
            var ll = LineList(bk);
            ll.Add(V(a, color));
            ll.Add(V(b, color));
            bk.Count++;
        }

        public void Polyline(ReadOnlySpan<Vec2> pts, bool closed, uint color, int layer)
        {
            if (pts.Length < 2) return;
            var bk = GetBucket(layer);
            var list = LineList(bk);
            for (int i = 0; i < pts.Length; i++)
            {
                if (!Accept(pts[i])) return;
            }
            for (int i = 0; i < pts.Length - 1; i++)
            {
                list.Add(V(pts[i], color));
                list.Add(V(pts[i + 1], color));
            }
            if (closed && pts.Length > 2)
            {
                list.Add(V(pts[pts.Length - 1], color));
                list.Add(V(pts[0], color));
            }
            bk.Count++;
        }

        public void Triangle(Vec2 a, Vec2 b, Vec2 c, uint color, int layer)
        {
            if (!Accept(a) | !Accept(b) | !Accept(c)) return;
            var bk = GetBucket(layer);
            bk.Tris ??= new ValueList<GpuVertex>(256);
            bk.Tris.Add(V(a, color));
            bk.Tris.Add(V(b, color));
            bk.Tris.Add(V(c, color));
            bk.Count++;
        }

        /// <summary>已三角化的顶点（每 3 个一组）</summary>
        public void Triangles(ReadOnlySpan<Vec2> tris, uint color, int layer)
        {
            if (tris.Length < 3) return;
            var bk = GetBucket(layer);
            bk.Tris ??= new ValueList<GpuVertex>(256);
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                if (!Accept(tris[i]) | !Accept(tris[i + 1]) | !Accept(tris[i + 2])) continue;
                bk.Tris.Add(V(tris[i], color));
                bk.Tris.Add(V(tris[i + 1], color));
                bk.Tris.Add(V(tris[i + 2], color));
            }
            bk.Count++;
        }

        public void Point(Vec2 p, uint color, int layer)
        {
            if (!Accept(p)) return;
            var bk = GetBucket(layer);
            bk.Points ??= new ValueList<GpuVertex>(64);
            bk.Points.Add(V(p, color));
            bk.Count++;
        }

        /// <summary>把分桶数据写入 SceneSpace</summary>
        public void Finish(SceneSpace space, SceneLayerCounter counter)
        {
            space.Origin = _origin;
            space.Extents = _extents;
            space.MaxOrder = Math.Max(1, _order);
            space.Lines = PackLines();
            space.Triangles = Pack(b => b.Tris);
            space.Points = Pack(b => b.Points);
            space.FitExtents = RobustExtents(space);
            space.Texts = _texts;
            for (int i = 0; i < _buckets.Length; i++)
            {
                if (_buckets[i] != null)
                {
                    counter?.Invoke(i, _buckets[i].Count);
                }
            }
            Snap.BuildIndexInBackground(_origin);
            space.Snap = Snap;
            _buckets = null;
        }

        /// <summary>
        /// "全图"用的范围：去掉远离主体的零星对象（图纸外的游离点、误操作的远处小图形），
        /// 取顶点坐标 0.1% ~ 99.9% 分位数。主体占整体范围很小时才启用，否则与真实范围相同。
        /// </summary>
        private Box2 RobustExtents(SceneSpace space)
        {
            var full = _extents;
            if (full.IsEmpty) return full;
            // 只统计初始可见图层上的图形（关闭图层上的远处杂物不应影响全图）
            long total = 0;
            void Count(PrimitiveBuffer pb)
            {
                foreach (var r in pb.Ranges)
                {
                    if (LayerVisible == null || LayerVisible(r.Layer)) total += r.Count;
                }
            }
            Count(space.Lines);
            Count(space.Triangles);
            Count(space.Points);
            if (total < 50) return full;
            int maxSamples = 200000;
            long step = Math.Max(1, total / maxSamples);
            var xs = new List<float>((int)Math.Min(total, maxSamples + 16));
            var ys = new List<float>(xs.Capacity);
            // 线段成对采样（图框等长线只有两个端点，按端点统计会被当成零星对象丢掉）
            foreach (var r in space.Lines.Ranges)
            {
                if (LayerVisible != null && !LayerVisible(r.Layer)) continue;
                for (long i = r.Start; i + 1 < r.Start + r.Count; i += 2 * step)
                {
                    xs.Add(space.Lines.Vertices[i].X);
                    ys.Add(space.Lines.Vertices[i].Y);
                    xs.Add(space.Lines.Vertices[i + 1].X);
                    ys.Add(space.Lines.Vertices[i + 1].Y);
                }
            }
            // 三角形（宽多段线、实心填充）取两条边，宽线做的图框同样不会被当成零星对象
            foreach (var r in space.Triangles.Ranges)
            {
                if (LayerVisible != null && !LayerVisible(r.Layer)) continue;
                for (long i = r.Start; i + 2 < r.Start + r.Count; i += 3 * step)
                {
                    var v = space.Triangles.Vertices;
                    xs.Add(v[i].X); ys.Add(v[i].Y); xs.Add(v[i + 1].X); ys.Add(v[i + 1].Y);
                    xs.Add(v[i + 1].X); ys.Add(v[i + 1].Y); xs.Add(v[i + 2].X); ys.Add(v[i + 2].Y);
                }
            }
            int segPoints = xs.Count;
            void Take(PrimitiveBuffer pb)
            {
                foreach (var r in pb.Ranges)
                {
                    if (LayerVisible != null && !LayerVisible(r.Layer)) continue;
                    for (long i = r.Start; i < r.Start + r.Count; i += step)
                    {
                        xs.Add(pb.Vertices[i].X);
                        ys.Add(pb.Vertices[i].Y);
                    }
                }
            }
            Take(space.Points);
            if (xs.Count < 50) return full;
            var core = ContentBox(xs, ys, segPoints, _origin, full);
            if (core.IsEmpty) return full;
            core = core.Inflate(Math.Max(core.Width, core.Height) * 0.03);
            core.MinX = Math.Max(core.MinX, full.MinX);
            core.MinY = Math.Max(core.MinY, full.MinY);
            core.MaxX = Math.Min(core.MaxX, full.MaxX);
            core.MaxY = Math.Min(core.MaxY, full.MaxY);
            return core;
        }

        /// <summary>
        /// 找出图纸主体所在的范围：在网格上统计顶点，按连通区域分组，
        /// 每组的权重 = 占用格子数 × √顶点数，保留权重不低于最大组 10% 的组（多张并排的图纸都会保留），
        /// 丢掉远处零星的小东西；缩小后的范围再细分网格重复，直到不再明显缩小。
        /// </summary>
        /// <param name="segPoints">xs/ys 前 segPoints 个点是成对的线段端点，线段经过的格子都计入统计</param>
        public static Box2 ContentBox(List<float> xs, List<float> ys, int segPoints, Vec2 origin, Box2 full)
        {
            const int G = 96;
            int n = xs.Count;
            var box = new Box2(full.MinX - origin.X, full.MinY - origin.Y, full.MaxX - origin.X, full.MaxY - origin.Y);
            var inBox = new bool[n];
            for (int i = 0; i < n; i++) inBox[i] = true;
            var counts = new int[G * G];
            var label = new int[G * G];
            var queue = new int[G * G];
            for (int iter = 0; iter < 6; iter++)
            {
                double w = Math.Max(box.Width, 1e-9), h = Math.Max(box.Height, 1e-9);
                Array.Clear(counts);
                int total = 0;
                for (int i = 0; i < n; i++)
                {
                    if (!inBox[i]) continue;
                    double fx = (xs[i] - box.MinX) / w * G, fy = (ys[i] - box.MinY) / h * G;
                    if (i < segPoints && (i & 1) == 0 && i + 1 < segPoints && inBox[i + 1])
                    {
                        // 线段：沿线把经过的格子都记上，端点格子由下面两次单点统计记入
                        double gx = (xs[i + 1] - box.MinX) / w * G, gy = (ys[i + 1] - box.MinY) / h * G;
                        int steps = Math.Min(2 * G, (int)Math.Max(Math.Abs(gx - fx), Math.Abs(gy - fy)));
                        for (int k = 1; k < steps; k++)
                        {
                            double t = k / (double)steps;
                            int sx = Math.Clamp((int)(fx + (gx - fx) * t), 0, G - 1);
                            int sy = Math.Clamp((int)(fy + (gy - fy) * t), 0, G - 1);
                            counts[sy * G + sx]++;
                        }
                    }
                    int cx = Math.Clamp((int)fx, 0, G - 1);
                    int cy = Math.Clamp((int)fy, 0, G - 1);
                    counts[cy * G + cx]++;
                    total++;
                }
                if (total < 20) break;

                // 连通区域（相隔 1 格以内视为相连）
                Array.Fill(label, -1);
                var weights = new List<double>();
                for (int c0 = 0; c0 < G * G; c0++)
                {
                    if (counts[c0] == 0 || label[c0] >= 0) continue;
                    int id = weights.Count;
                    int head = 0, tail = 0;
                    queue[tail++] = c0;
                    label[c0] = id;
                    long verts = 0;
                    int cells = 0;
                    while (head < tail)
                    {
                        int c = queue[head++];
                        verts += counts[c];
                        cells++;
                        int x = c % G, y = c / G;
                        for (int dy = -2; dy <= 2; dy++)
                        {
                            int yy = y + dy;
                            if (yy < 0 || yy >= G) continue;
                            for (int dx = -2; dx <= 2; dx++)
                            {
                                int xx = x + dx;
                                if (xx < 0 || xx >= G) continue;
                                int nc = yy * G + xx;
                                if (counts[nc] == 0 || label[nc] >= 0) continue;
                                label[nc] = id;
                                queue[tail++] = nc;
                            }
                        }
                    }
                    weights.Add(cells * Math.Sqrt(verts));
                }
                if (weights.Count <= 1) break;
                double best = weights.Max();
                var keep = new bool[weights.Count];
                for (int k = 0; k < keep.Length; k++) keep[k] = weights[k] >= best * 0.1;

                // 保留组内顶点的精确范围
                var nb = Box2.Empty;
                int kept = 0;
                for (int i = 0; i < n; i++)
                {
                    if (!inBox[i]) continue;
                    int cx = Math.Clamp((int)((xs[i] - box.MinX) / w * G), 0, G - 1);
                    int cy = Math.Clamp((int)((ys[i] - box.MinY) / h * G), 0, G - 1);
                    int lb = label[cy * G + cx];
                    if (lb >= 0 && keep[lb])
                    {
                        nb.Add(xs[i], ys[i]);
                        kept++;
                    }
                    else
                    {
                        inBox[i] = false;
                    }
                }
                if (nb.IsEmpty || kept < 10) break;
                double oldArea = w * h;
                double newArea = Math.Max(nb.Width, 1e-9) * Math.Max(nb.Height, 1e-9);
                box = nb;
                if (newArea > oldArea * 0.8) break;
            }
            return new Box2(box.MinX + origin.X, box.MinY + origin.Y, box.MaxX + origin.X, box.MaxY + origin.Y);
        }

        /// <summary>线条：每个图层先放细线，再按线宽放粗线，每段记下线宽</summary>
        private PrimitiveBuffer PackLines()
        {
            var parts = new List<(int layer, int weight, ValueList<GpuVertex> list)>();
            for (int i = 0; i < _buckets.Length; i++)
            {
                var b = _buckets[i];
                if (b == null) continue;
                if (b.Lines != null && b.Lines.Count > 0) parts.Add((i, 0, b.Lines));
                if (b.Wide != null)
                {
                    foreach (var kv in b.Wide.OrderBy(k => k.Key))
                    {
                        if (kv.Value.Count > 0) parts.Add((i, kv.Key, kv.Value));
                    }
                }
            }
            int total = parts.Sum(p => p.list.Count);
            var buf = new PrimitiveBuffer { Vertices = new GpuVertex[total], VertexCount = total, Ranges = new LayerRange[parts.Count] };
            int pos = 0;
            for (int r = 0; r < parts.Count; r++)
            {
                var (layer, weight, list) = parts[r];
                list.AsSpan().CopyTo(buf.Vertices.AsSpan(pos));
                buf.Ranges[r] = new LayerRange { Layer = layer, Start = pos, Count = list.Count, Weight = weight };
                pos += list.Count;
            }
            return buf;
        }

        private PrimitiveBuffer Pack(Func<Bucket, ValueList<GpuVertex>> sel)
        {
            int total = 0;
            int rangeCount = 0;
            for (int i = 0; i < _buckets.Length; i++)
            {
                var l = _buckets[i] == null ? null : sel(_buckets[i]);
                if (l != null && l.Count > 0)
                {
                    total += l.Count;
                    rangeCount++;
                }
            }
            var buf = new PrimitiveBuffer
            {
                Vertices = new GpuVertex[total],
                VertexCount = total,
                Ranges = new LayerRange[rangeCount],
            };
            int pos = 0, r = 0;
            for (int i = 0; i < _buckets.Length; i++)
            {
                var l = _buckets[i] == null ? null : sel(_buckets[i]);
                if (l != null && l.Count > 0)
                {
                    l.AsSpan().CopyTo(buf.Vertices.AsSpan(pos));
                    buf.Ranges[r++] = new LayerRange { Layer = i, Start = pos, Count = l.Count };
                    pos += l.Count;
                }
            }
            return buf;
        }
    }

    public delegate void SceneLayerCounter(int layer, long count);
}
