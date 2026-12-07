using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ACadSharp;
using CadViewer.Core.Geometry;
using CadViewer.Core.Util;

namespace CadViewer.Core.Scene
{
    /// <summary>
    /// 场景缓存：把构建好的顶点、捕捉数据、文字索引等写到 %LOCALAPPDATA%\CADViewer\Cache，
    /// 同一张图（大小、修改时间、外部参照都没变）再次打开时直接读缓存，跳过 DWG 解析和场景构建。
    /// 程序更新后旧缓存自动失效。缓存总量超过上限时删除最久未用的。
    /// </summary>
    public static class SceneCache
    {
        private const uint Magic = 0x43535643; // "CVSC"
        private const int FormatVersion = 5; // 5：整体 Deflate 压缩

        /// <summary>缓存总大小上限（字节）</summary>
        public static long MaxTotalBytes { get; set; } = 1L * 1024 * 1024 * 1024;

        /// <summary>缓存目录（由程序设置；为空时用 %LOCALAPPDATA%\CADViewer\Cache）</summary>
        public static string FolderOverride { get; set; }

        public static bool Enabled { get; set; } = true;

        private static readonly SemaphoreSlim WriteGate = new SemaphoreSlim(1, 1);

        public static string Folder
        {
            get
            {
                string dir = string.IsNullOrWhiteSpace(FolderOverride)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CADViewer", "Cache")
                    : FolderOverride;
                Directory.CreateDirectory(dir);
                return dir;
            }
        }
        private static string BuildId => typeof(SceneCache).Assembly.ManifestModule.ModuleVersionId.ToString("N");

        public static string PathFor(string drawing)
        {
            string key = Path.GetFullPath(drawing).ToLowerInvariant();
            return Path.Combine(Folder, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key))) + ".cvsc");
        }

        public static bool Exists(string drawing)
        {
            try
            {
                return Enabled && File.Exists(PathFor(drawing));
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ------------------------------------------------------------------ 写

        /// <summary>
        /// 在后台写缓存。必须在场景交给渲染器之前调用：这里先拿住顶点数组的引用，
        /// 渲染器上传后释放字段也不影响写入。未构建的布局在后台补建后一起写入。
        /// </summary>
        public static void SaveInBackground(DrawingScene scene, string drawing, CadDocument doc = null)
        {
            if (!Enabled || scene == null) return;
            var snapshot = scene.Spaces.Select(s => s.IsBuilt ? Snapshot(s) : null).ToList();
            Task.Run(async () =>
            {
                await WriteGate.WaitAsync().ConfigureAwait(false);
                var oldPriority = Thread.CurrentThread.Priority;
                try
                {
                    Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                    for (int i = 0; i < scene.Spaces.Count; i++)
                    {
                        if (snapshot[i] != null) continue;
                        var s = scene.Spaces[i];
                        scene.EnsureBuilt(s);
                        snapshot[i] = Snapshot(s);
                    }
                    if (snapshot.Any(x => x == null)) return; // 顶点已被释放，放弃本次缓存
                    Write(scene, drawing, snapshot);
                    Trim();
                }
                catch (Exception)
                {
                    // 写缓存失败不影响看图
                }
                finally
                {
                    Thread.CurrentThread.Priority = oldPriority;
                    WriteGate.Release();
                }
            });
        }

        /// <summary>同步写缓存（预缓存任务用，调用方已在后台线程）</summary>
        public static bool SaveNow(DrawingScene scene, string drawing)
        {
            if (!Enabled || scene == null) return false;
            WriteGate.Wait();
            try
            {
                foreach (var s in scene.Spaces) scene.EnsureBuilt(s);
                var snapshot = scene.Spaces.Select(Snapshot).ToList();
                if (snapshot.Any(x => x == null)) return false;
                Write(scene, drawing, snapshot);
                Trim();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                WriteGate.Release();
            }
        }

        private sealed class SpaceSnapshot
        {
            public GpuVertex[] Lines, Tris, Points;
        }

        private static SpaceSnapshot Snapshot(SceneSpace s)
        {
            bool ok(PrimitiveBuffer b) => b.VertexCount == 0 || b.Vertices.Length >= b.VertexCount;
            if (!ok(s.Lines) || !ok(s.Triangles) || !ok(s.Points)) return null;
            return new SpaceSnapshot { Lines = s.Lines.Vertices, Tris = s.Triangles.Vertices, Points = s.Points.Vertices };
        }

        private static void Write(DrawingScene scene, string drawing, List<SpaceSnapshot> snap)
        {
            var fi = new FileInfo(drawing);
            string target = PathFor(drawing);
            string tmp = target + "." + Environment.ProcessId + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            using (var z = new System.IO.Compression.DeflateStream(fs, System.IO.Compression.CompressionLevel.Fastest))
            using (var zb = new BufferedStream(z, 1 << 20))
            using (var w = new BinaryWriter(zb, Encoding.UTF8))
            {
                w.Write(Magic);
                w.Write(FormatVersion);
                w.Write(BuildId);
                w.Write(Path.GetFullPath(drawing));
                w.Write(fi.Length);
                w.Write(fi.LastWriteTimeUtc.Ticks);
                w.Write(scene.XrefFiles.Count);
                foreach (var x in scene.XrefFiles)
                {
                    var xi = new FileInfo(x);
                    w.Write(x);
                    w.Write(xi.Exists ? xi.Length : -1);
                    w.Write(xi.Exists ? xi.LastWriteTimeUtc.Ticks : 0);
                }

                w.Write(scene.Version ?? string.Empty);
                w.Write(scene.InsUnits);
                w.Write(scene.ReadMilliseconds);
                w.Write(scene.BuildMilliseconds);
                w.Write(scene.EntityCount);
                WriteDict(w, scene.UnsupportedObjects, (ww, v) => ww.Write(v));
                WriteDict(w, scene.MissingFonts, (ww, v) => ww.Write(v ?? string.Empty));
                w.Write(scene.MissingXrefs.Count);
                foreach (var m in scene.MissingXrefs) w.Write(m);
                w.Write(scene.BlockCounts.Count);
                foreach (var b in scene.BlockCounts)
                {
                    w.Write(b.Name);
                    w.Write(b.TopLevel);
                    w.Write(b.Total);
                    w.Write(b.Positions.Count);
                    foreach (var p in b.Positions)
                    {
                        w.Write(p.X);
                        w.Write(p.Y);
                    }
                }

                w.Write(scene.Layers.Count);
                foreach (var l in scene.Layers)
                {
                    w.Write(l.Index);
                    w.Write(l.Name);
                    w.Write(l.Color);
                    w.Write(l.InitiallyOn);
                    w.Write(l.Frozen);
                    w.Write(l.PrimitiveCount);
                }

                w.Write(scene.Spaces.Count);
                for (int i = 0; i < scene.Spaces.Count; i++)
                {
                    WriteSpace(w, scene.Spaces[i], snap[i]);
                }
                w.Write(Magic);
            }
            File.Move(tmp, target, true);
        }

        private static void WriteDict<T>(BinaryWriter w, Dictionary<string, T> d, Action<BinaryWriter, T> wv)
        {
            w.Write(d.Count);
            foreach (var kv in d)
            {
                w.Write(kv.Key);
                wv(w, kv.Value);
            }
        }

        private static void WriteBox(BinaryWriter w, Box2 b)
        {
            w.Write(b.MinX);
            w.Write(b.MinY);
            w.Write(b.MaxX);
            w.Write(b.MaxY);
        }

        private static void WriteVec(BinaryWriter w, Vec2 v)
        {
            w.Write(v.X);
            w.Write(v.Y);
        }

        private static void WriteSpan<T>(BinaryWriter w, ReadOnlySpan<T> data) where T : struct
        {
            w.Write(data.Length);
            w.Write(MemoryMarshal.AsBytes(data));
        }

        private static void WriteBuffer(BinaryWriter w, PrimitiveBuffer pb, GpuVertex[] verts)
        {
            WriteSpan<GpuVertex>(w, verts.AsSpan(0, pb.VertexCount));
            WriteSpan<LayerRange>(w, pb.Ranges);
        }

        private static void WriteSpace(BinaryWriter w, SceneSpace s, SpaceSnapshot snap)
        {
            w.Write(s.Name ?? string.Empty);
            w.Write(s.IsModel);
            w.Write(s.TabOrder);
            WriteVec(w, s.Origin);
            WriteBox(w, s.Extents);
            WriteBox(w, s.FitExtents);
            WriteBox(w, s.PaperBounds);
            w.Write(s.MaxOrder);
            WriteBuffer(w, s.Lines, snap.Lines);
            WriteBuffer(w, s.Triangles, snap.Tris);
            WriteBuffer(w, s.Points, snap.Points);

            w.Write(s.Viewports.Count);
            foreach (var vp in s.Viewports)
            {
                WriteVec(w, vp.PaperCenter);
                w.Write(vp.PaperWidth);
                w.Write(vp.PaperHeight);
                WriteVec(w, vp.ViewCenter);
                WriteVec(w, vp.ViewTarget);
                w.Write(vp.ViewHeight);
                w.Write(vp.TwistAngle);
                w.Write(vp.ClipPolygon?.Length ?? -1);
                if (vp.ClipPolygon != null) WriteSpan<Vec2>(w, vp.ClipPolygon);
                w.Write(vp.FrozenLayers.Count);
                foreach (int f in vp.FrozenLayers) w.Write(f);
            }

            // 捕捉几何
            var g = s.Snap ?? new SnapGeometry();
            WriteSpan<Vec2>(w, g.Points.AsSpan());
            WriteSpan<byte>(w, g.PointFlags.AsSpan());
            WriteSpan<int>(w, g.SegStarts.AsSpan());
            WriteSpan<int>(w, g.SegEnds.AsSpan());
            WriteSpan<int>(w, g.SegEntities.AsSpan());
            var types = new Dictionary<string, int>();
            var ents = g.Entities.AsSpan();
            w.Write(ents.Length);
            foreach (ref readonly var e in ents)
            {
                string t = e.TypeName ?? string.Empty;
                if (!types.TryGetValue(t, out int ti))
                {
                    ti = types.Count;
                    types[t] = ti;
                }
                w.Write((byte)e.Kind);
                w.Write(e.Closed);
                w.Write(e.Layer);
                w.Write(e.Start);
                w.Write(e.Count);
                WriteVec(w, e.Center);
                w.Write(e.Radius);
                w.Write(e.A0);
                w.Write(e.A1);
                w.Write(e.Length);
                w.Write(e.Area);
                w.Write(ti);
                w.Write(e.IsCenter);
                w.Write(e.Owner);
            }
            w.Write(types.Count);
            foreach (var kv in types.OrderBy(k => k.Value)) w.Write(kv.Key);

            // 文字索引
            w.Write(s.Texts.Count);
            foreach (var t in s.Texts)
            {
                w.Write(t.Text ?? string.Empty);
                WriteVec(w, t.Position);
                WriteVec(w, t.Direction);
                w.Write(t.Height);
                w.Write(t.Layer);
            }
        }

        // ------------------------------------------------------------------ 读

        /// <summary>读取缓存；不存在、过期或损坏时返回 null</summary>
        public static DrawingScene TryLoad(string drawing)
        {
            if (!Enabled) return null;
            string file;
            try
            {
                file = PathFor(drawing);
                if (!File.Exists(file)) return null;
            }
            catch (Exception)
            {
                return null;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var fi = new FileInfo(drawing);
                DrawingScene scene;
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                using (var z = new System.IO.Compression.DeflateStream(fs, System.IO.Compression.CompressionMode.Decompress))
                using (var zb = new BufferedStream(z, 1 << 20))
                using (var r = new BinaryReader(zb, Encoding.UTF8))
                {
                    if (r.ReadUInt32() != Magic || r.ReadInt32() != FormatVersion || r.ReadString() != BuildId) return null;
                    r.ReadString();
                    if (r.ReadInt64() != fi.Length || r.ReadInt64() != fi.LastWriteTimeUtc.Ticks) return null;
                    int xn = r.ReadInt32();
                    var xrefs = new List<string>();
                    for (int i = 0; i < xn; i++)
                    {
                        string x = r.ReadString();
                        long len = r.ReadInt64(), ticks = r.ReadInt64();
                        var xi = new FileInfo(x);
                        if ((xi.Exists ? xi.Length : -1) != len || (xi.Exists ? xi.LastWriteTimeUtc.Ticks : 0) != ticks) return null;
                        xrefs.Add(x);
                    }

                    scene = new DrawingScene { FilePath = drawing, Version = r.ReadString(), InsUnits = r.ReadInt32() };
                    scene.XrefFiles.AddRange(xrefs);
                    scene.ReadMilliseconds = r.ReadDouble();
                    scene.BuildMilliseconds = r.ReadDouble();
                    scene.EntityCount = r.ReadInt64();
                    ReadDict(r, scene.UnsupportedObjects, rr => rr.ReadInt32());
                    ReadDict(r, scene.MissingFonts, rr => rr.ReadString());
                    int mx = r.ReadInt32();
                    for (int i = 0; i < mx; i++) scene.MissingXrefs.Add(r.ReadString());
                    int bc = r.ReadInt32();
                    var blocks = new List<BlockCount>(bc);
                    for (int i = 0; i < bc; i++)
                    {
                        var b = new BlockCount { Name = r.ReadString(), TopLevel = r.ReadInt32(), Total = r.ReadInt64() };
                        int pc = r.ReadInt32();
                        for (int k = 0; k < pc; k++) b.Positions.Add(new Vec2(r.ReadDouble(), r.ReadDouble()));
                        blocks.Add(b);
                    }
                    scene.BlockCounts = blocks;

                    int lc = r.ReadInt32();
                    for (int i = 0; i < lc; i++)
                    {
                        var l = new SceneLayer
                        {
                            Index = r.ReadInt32(),
                            Name = r.ReadString(),
                            Color = r.ReadUInt32(),
                            InitiallyOn = r.ReadBoolean(),
                            Frozen = r.ReadBoolean(),
                        };
                        l.PrimitiveCount = r.ReadInt64();
                        l.Visible = l.InitiallyOn;
                        scene.Layers.Add(l);
                    }

                    int sc = r.ReadInt32();
                    for (int i = 0; i < sc; i++) scene.Spaces.Add(ReadSpace(r));
                    if (r.ReadUInt32() != Magic) return null;
                }
                scene.FromCache = true;
                scene.CacheLoadMilliseconds = sw.Elapsed.TotalMilliseconds;
                try { File.SetLastAccessTimeUtc(file, DateTime.UtcNow); } catch (Exception) { }
                return scene;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void ReadDict<T>(BinaryReader r, Dictionary<string, T> d, Func<BinaryReader, T> rv)
        {
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string k = r.ReadString();
                d[k] = rv(r);
            }
        }

        private static Box2 ReadBox(BinaryReader r) => new Box2(r.ReadDouble(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble());

        private static Vec2 ReadVec(BinaryReader r) => new Vec2(r.ReadDouble(), r.ReadDouble());

        private static T[] ReadArray<T>(BinaryReader r) where T : struct
        {
            int n = r.ReadInt32();
            if (n < 0 || n > 500_000_000) throw new InvalidDataException();
            var arr = new T[n];
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(arr.AsSpan()));
            return arr;
        }

        private static PrimitiveBuffer ReadBuffer(BinaryReader r)
        {
            var v = ReadArray<GpuVertex>(r);
            var ranges = ReadArray<LayerRange>(r);
            return new PrimitiveBuffer { Vertices = v, VertexCount = v.Length, Ranges = ranges };
        }

        private static SceneSpace ReadSpace(BinaryReader r)
        {
            var s = new SceneSpace { Name = r.ReadString(), IsModel = r.ReadBoolean(), TabOrder = r.ReadInt32() };
            s.Origin = ReadVec(r);
            s.Extents = ReadBox(r);
            s.FitExtents = ReadBox(r);
            s.PaperBounds = ReadBox(r);
            s.MaxOrder = r.ReadInt32();
            s.Lines = ReadBuffer(r);
            s.Triangles = ReadBuffer(r);
            s.Points = ReadBuffer(r);

            int vc = r.ReadInt32();
            for (int i = 0; i < vc; i++)
            {
                var vp = new SceneViewport
                {
                    PaperCenter = ReadVec(r),
                    PaperWidth = r.ReadDouble(),
                    PaperHeight = r.ReadDouble(),
                    ViewCenter = ReadVec(r),
                    ViewTarget = ReadVec(r),
                    ViewHeight = r.ReadDouble(),
                    TwistAngle = r.ReadDouble(),
                };
                int cp = r.ReadInt32();
                if (cp >= 0) vp.ClipPolygon = ReadArray<Vec2>(r);
                int fz = r.ReadInt32();
                for (int k = 0; k < fz; k++) vp.FrozenLayers.Add(r.ReadInt32());
                s.Viewports.Add(vp);
            }

            var g = new SnapGeometry();
            g.Points.AddRange(ReadArray<Vec2>(r));
            g.PointFlags.AddRange(ReadArray<byte>(r));
            g.SegStarts.AddRange(ReadArray<int>(r));
            g.SegEnds.AddRange(ReadArray<int>(r));
            g.SegEntities.AddRange(ReadArray<int>(r));
            int en = r.ReadInt32();
            var ents = new SnapEntity[en];
            var typeIdx = new int[en];
            for (int i = 0; i < en; i++)
            {
                ents[i] = new SnapEntity
                {
                    Kind = (SnapKind)r.ReadByte(),
                    Closed = r.ReadBoolean(),
                    Layer = r.ReadInt32(),
                    Start = r.ReadInt32(),
                    Count = r.ReadInt32(),
                    Center = ReadVec(r),
                    Radius = r.ReadDouble(),
                    A0 = r.ReadDouble(),
                    A1 = r.ReadDouble(),
                    Length = r.ReadDouble(),
                    Area = r.ReadDouble(),
                };
                typeIdx[i] = r.ReadInt32();
                ents[i].IsCenter = r.ReadBoolean();
                ents[i].Owner = r.ReadInt32();
            }
            int tn = r.ReadInt32();
            var types = new string[tn];
            for (int i = 0; i < tn; i++) types[i] = string.Intern(r.ReadString());
            for (int i = 0; i < en; i++)
            {
                ents[i].TypeName = typeIdx[i] >= 0 && typeIdx[i] < tn ? types[typeIdx[i]] : null;
            }
            g.Entities.AddRange(ents);
            g.BuildIndexInBackground(s.Origin);
            s.Snap = g;

            int tc = r.ReadInt32();
            var texts = new List<SceneText>(tc);
            for (int i = 0; i < tc; i++)
            {
                texts.Add(new SceneText { Text = r.ReadString(), Position = ReadVec(r), Direction = ReadVec(r), Height = r.ReadDouble(), Layer = r.ReadInt32() });
            }
            s.Texts = texts;
            s.IsBuilt = true;
            return s;
        }

        // ------------------------------------------------------------------ 清理

        /// <summary>缓存超过上限时删除最久未用的文件</summary>
        public static void Trim()
        {
            try
            {
                var files = new DirectoryInfo(Folder).GetFiles("*.cvsc").OrderByDescending(f => f.LastAccessTimeUtc > f.LastWriteTimeUtc ? f.LastAccessTimeUtc : f.LastWriteTimeUtc).ToList();
                long total = 0;
                foreach (var f in files)
                {
                    total += f.Length;
                    if (total > MaxTotalBytes)
                    {
                        try { f.Delete(); } catch (Exception) { }
                    }
                }
                foreach (var t in new DirectoryInfo(Folder).GetFiles("*.cvsc.*.tmp"))
                {
                    if (DateTime.UtcNow - t.LastWriteTimeUtc > TimeSpan.FromHours(1))
                    {
                        try { t.Delete(); } catch (Exception) { }
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        public static long TotalBytes()
        {
            try
            {
                return new DirectoryInfo(Folder).GetFiles("*.cvsc").Sum(f => f.Length);
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>删除缓存目录里本程序的缓存文件（只删 .cvsc 和写入中的临时文件），返回删除的字节数</summary>
        public static long Clear(string folder = null)
        {
            long n = 0;
            try
            {
                var d = new DirectoryInfo(folder ?? Folder);
                if (!d.Exists) return 0;
                foreach (var f in d.GetFiles("*.cvsc").Concat(d.GetFiles("*.cvsc.*.tmp")))
                {
                    try { long len = f.Length; f.Delete(); n += len; } catch (Exception) { }
                }
                if (!d.EnumerateFileSystemInfos().Any()) d.Delete();
            }
            catch (Exception)
            {
            }
            return n;
        }

        public static int FileCount()
        {
            try { return new DirectoryInfo(Folder).GetFiles("*.cvsc").Length; }
            catch (Exception) { return 0; }
        }
    }
}
