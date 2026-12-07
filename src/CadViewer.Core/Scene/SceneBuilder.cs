using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CadViewer.Core.Geometry;
using CadViewer.Core.Text;
using CSMath;

namespace CadViewer.Core.Scene
{
    /// <summary>构建选项</summary>
    public sealed class SceneBuildOptions
    {
        /// <summary>是否加载外部参照</summary>
        public bool LoadXrefs { get; set; } = true;

        /// <summary>块嵌套最大深度</summary>
        public int MaxBlockDepth { get; set; } = 24;

        /// <summary>单个填充最多生成的图案线段</summary>
        public int MaxHatchSegments { get; set; } = 400000;

        /// <summary>外部参照读取委托（由加载器提供，便于复用读取配置）</summary>
        public Func<string, CadDocument> XrefReader { get; set; }
    }

    /// <summary>
    /// 把 ACadSharp 文档转换为可渲染场景：展开块参照、计算颜色/线型、离散曲线、排版文字、生成填充。
    /// </summary>
    public sealed partial class SceneBuilder
    {
        private readonly CadDocument _doc;
        private readonly string _path;
        private readonly SceneBuildOptions _opt;
        private readonly FontManager _fm;
        private readonly TextLayout _tl;
        private DrawingScene _scene;
        private DocContext _dc;
        private IPrimSink _sink;
        private SpaceSink _space;
        private bool _snapEnabled = true;
        private readonly Dictionary<(BlockRecord, LineType, LineType, DocContext), BlockMesh> _meshes = new Dictionary<(BlockRecord, LineType, LineType, DocContext), BlockMesh>();
        private readonly List<(SceneLayer layer, uint color)> _layerInfo = new List<(SceneLayer, uint)>();
        private readonly List<LineType> _layerLt = new List<LineType>();
        private readonly List<short> _layerLw = new List<short>();
        /// <summary>当前空间的线型额外倍数：模型空间 MSLTSCALE=1 时为注释比例（1:100 → 100），布局为 1</summary>
        private double _spaceLtFactor = 1;
        private readonly List<bool> _layerFrozen = new List<bool>();
        private readonly Stack<BlockRecord> _blockStack = new Stack<BlockRecord>();
        private readonly Dictionary<string, (CadDocument doc, DocContext dc)> _xrefs = new Dictionary<string, (CadDocument, DocContext)>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Action> _deferred = new List<Action>();
        private long _entityCount;

        /// <summary>绘制上下文：块变换、图层继承、BYBLOCK 颜色和线型</summary>
        private readonly struct Ctx
        {
            public readonly Affine3 M;
            /// <summary>块内 0 层对象继承的图层（可能是 Markers.InheritLayer），顶层为 NoLayer</summary>
            public readonly int Layer;
            public readonly uint ByBlockColor;
            public readonly LineType ByBlockLt;
            /// <summary>继承图层的线型（块内 0 层对象 BYLAYER 线型用）</summary>
            public readonly LineType LayerLt;
            public readonly int Depth;

            /// <summary>BYBLOCK 线宽（块录制时为标记）</summary>
            public readonly short ByBlockWeight;
            public Ctx(Affine3 m, int layer, uint byBlockColor, LineType byBlockLt, int depth, LineType layerLt = null, short byBlockWeight = Markers.WeightByBlock)
            {
                ByBlockWeight = byBlockWeight;
                M = m;
                Layer = layer;
                ByBlockColor = byBlockColor;
                ByBlockLt = byBlockLt;
                LayerLt = layerLt;
                Depth = depth;
            }
        }

        public SceneBuilder(CadDocument doc, string path, SceneBuildOptions options = null, FontManager fonts = null)
        {
            _doc = doc;
            _path = path;
            _opt = options ?? new SceneBuildOptions();
            _fm = fonts ?? FontManager.Default;
            _tl = new TextLayout(_fm);
        }

        public DrawingScene Build()
        {
            var sw = Stopwatch.StartNew();
            _scene = new DrawingScene
            {
                FilePath = _path,
                Version = _doc.Header.Version.ToString(),
                InsUnits = (int)_doc.Header.InsUnits,
            };
            _dc = CreateDocContext(_doc, _path == null ? null : Path.GetDirectoryName(_path), null);
            _mainDc = _dc;

            // 模型空间
            var model = new SceneSpace { Name = "模型", IsModel = true, TabOrder = 0 };
            BuildSpace(model, _doc.ModelSpace, HeaderOrigin());
            model.IsBuilt = true;
            _scene.Spaces.Add(model);
            try
            {
                _scene.BlockCounts = BlockStats.Compute(_doc);
            }
            catch (Exception)
            {
            }

            // 布局（图纸空间）：切换到该布局时才构建，打开图纸只等模型空间
            try
            {
                var layouts = _doc.Layouts.Where(l => l.AssociatedBlock != null && !l.Name.Equals("Model", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(l => l.TabOrder).ToList();
                foreach (var layout in layouts)
                {
                    var blk = layout.AssociatedBlock;
                    if (blk.Entities.Count(e => !(e is Viewport vp0 && (vp0.RepresentsPaper || vp0.Id == 1))) == 0) continue;
                    var space = new SceneSpace { Name = layout.Name, IsModel = false, TabOrder = layout.TabOrder };
                    space.BuildAction = () =>
                    {
                        var t = Stopwatch.StartNew();
                        _dc = _mainDc;
                        BuildSpace(space, blk, null);
                        CollectViewports(space, blk);
                        SyncLayers();
                        _scene.BuildMilliseconds += t.Elapsed.TotalMilliseconds;
                    };
                    _scene.Spaces.Add(space);
                }
            }
            catch (Exception)
            {
                // 布局信息损坏时仍然显示模型空间
            }

            SyncLayers();
            _scene.EntityCount = _entityCount;
            _scene.BuildMilliseconds = sw.Elapsed.TotalMilliseconds;
            return _scene;
        }

        private DocContext _mainDc;

        private void SyncLayers()
        {
            for (int i = _scene.Layers.Count; i < _layerInfo.Count; i++)
            {
                _scene.Layers.Add(_layerInfo[i].layer);
            }
            _scene.EntityCount = _entityCount;
        }

        private CadGeometryOrigin HeaderOrigin()
        {
            try
            {
                var a = _doc.Header.ModelSpaceExtMin;
                var b = _doc.Header.ModelSpaceExtMax;
                if (Math.Abs(a.X) < 1e15 && Math.Abs(b.X) < 1e15 && b.X >= a.X && b.Y >= a.Y)
                {
                    return new CadGeometryOrigin(new Vec2(Math.Round((a.X + b.X) / 2), Math.Round((a.Y + b.Y) / 2)));
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        private sealed class CadGeometryOrigin
        {
            public Vec2 Value;
            public CadGeometryOrigin(Vec2 v) { Value = v; }
        }

        private void BuildSpace(SceneSpace space, BlockRecord block, CadGeometryOrigin origin)
        {
            _space = new SpaceSink(origin?.Value);
            _spaceLtFactor = space.IsModel ? ModelLtFactor() : 1;
            _space.LayerVisible = li => li < 0 || li >= _layerInfo.Count || _layerInfo[li].layer.InitiallyOn;
            _sink = _space;
            _deferred.Clear();
            var ctx = new Ctx(Affine3.Identity, Markers.NoLayer, ColorCode.Foreground, null, 0);
            foreach (var e in Sorted(block))
            {
                if (!space.IsModel && e is Viewport) continue;
                long t0 = Stopwatch.GetTimestamp();
                DrawEntitySafe(e, in ctx);
                string key = e is Insert ins2 && ins2.Block != null && (ins2.Block.Flags.HasFlag(BlockTypeFlags.XRef) || ins2.Block.Flags.HasFlag(BlockTypeFlags.XRefOverlay)) ? "XREF" : e.ObjectName ?? "?";
                _scene.BuildProfile[key] = _scene.BuildProfile.GetValueOrDefault(key) + Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            }
            // 射线、构造线按范围裁剪后再画
            _space.TrackExtents = false;
            foreach (var a in _deferred) a();
            _deferred.Clear();
            _space.TrackExtents = true;
            long tf = Stopwatch.GetTimestamp();
            _space.Finish(space, (layer, count) =>
            {
                if (layer >= 0 && layer < _layerInfo.Count) _layerInfo[layer].layer.PrimitiveCount += count;
            });
            _scene.BuildProfile["(打包索引)"] = _scene.BuildProfile.GetValueOrDefault("(打包索引)") + Stopwatch.GetElapsedTime(tf).TotalMilliseconds;
            _space = null;
            _sink = null;
        }

        private readonly Dictionary<BlockRecord, IReadOnlyList<Entity>> _sortedCache = new Dictionary<BlockRecord, IReadOnlyList<Entity>>(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// 按绘图次序（SORTENTS 表）排列块内实体，结果缓存。
        /// ACadSharp 自带的 GetSortedEntities 对每个实体线性查找，大图会退化成平方复杂度，这里用字典一次建好。
        /// </summary>
        private IReadOnlyList<Entity> Sorted(BlockRecord block)
        {
            if (_sortedCache.TryGetValue(block, out var cached)) return cached;
            IReadOnlyList<Entity> list;
            try
            {
                var table = block.SortEntitiesTable;
                if (table == null)
                {
                    list = block.Entities.ToList();
                }
                else
                {
                    var map = new Dictionary<Entity, ulong>(ReferenceEqualityComparer.Instance);
                    foreach (var s in table)
                    {
                        if (s?.Entity != null) map[s.Entity] = s.SortHandle;
                    }
                    list = block.Entities
                        .Select((e, i) => (key: map.TryGetValue(e, out ulong h) ? h : e.Handle, i, e))
                        .OrderBy(x => x.key).ThenBy(x => x.i)
                        .Select(x => x.e).ToList();
                }
            }
            catch (Exception)
            {
                list = block.Entities.ToList();
            }
            _sortedCache[block] = list;
            return list;
        }

        // ------------------------------------------------------------------ 图层

        private DocContext CreateDocContext(CadDocument doc, string dir, string xrefPrefix)
        {
            var dc = new DocContext
            {
                Doc = doc,
                Directory = dir,
                XrefPrefix = xrefPrefix,
                LtScale = doc.Header.LineTypeScale > 0 ? doc.Header.LineTypeScale : 1,
                PdMode = doc.Header.PointDisplayMode,
                PdSize = doc.Header.PointDisplaySize,
                FillMode = doc.Header.FillMode,
            };
            foreach (var layer in doc.Layers)
            {
                dc.LayerTable.Add(layer);
                string sceneName = xrefPrefix == null ? layer.Name : xrefPrefix + "|" + layer.Name;
                int idx = AddSceneLayer(sceneName, layer);
                dc.MapLayer(layer.Name, idx);
                if (layer.Name == "0") dc.Layer0 = idx;
            }
            if (!dc.TryGetLayer("0", out _))
            {
                int idx = AddSceneLayer(xrefPrefix == null ? "0" : xrefPrefix + "|0", null);
                dc.MapLayer("0", idx);
                dc.Layer0 = idx;
            }
            return dc;
        }

        private int AddSceneLayer(string name, Layer layer)
        {
            // 主图中重名的图层直接复用
            for (int i = 0; i < _layerInfo.Count; i++)
            {
                if (string.Equals(_layerInfo[i].layer.Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            }
            bool frozen = layer != null && layer.Flags.HasFlag(LayerFlags.Frozen);
            bool on = layer == null || layer.IsOn;
            uint color = layer == null ? ColorCode.Foreground : ToRgba(layer.Color);
            var sl = new SceneLayer
            {
                Index = _layerInfo.Count,
                Name = name,
                Color = color,
                InitiallyOn = on && !frozen,
                Frozen = frozen,
                Visible = on && !frozen,
            };
            _layerInfo.Add((sl, color));
            _layerLt.Add(layer?.LineType);
            _layerLw.Add(WeightValue(layer?.LineWeight ?? LineWeightType.Default));
            _layerFrozen.Add(frozen);
            return sl.Index;
        }

        private int LayerIndexOf(Layer layer)
        {
            string name = layer?.Name ?? "0";
            if (_dc.TryGetLayer(name, out int idx)) return idx;
            idx = AddSceneLayer(_dc.XrefPrefix == null ? name : _dc.XrefPrefix + "|" + name, layer);
            _dc.MapLayer(name, idx);
            return idx;
        }

        /// <summary>有效图层：块内 0 层上的对象继承块参照的图层</summary>
        private int EffLayer(Entity e, in Ctx c)
        {
            int li = LayerIndexOf(e.Layer);
            if (c.Depth > 0 && li == _dc.Layer0 && c.Layer != Markers.NoLayer) return c.Layer;
            return li;
        }

        /// <summary>某图层（可能是继承标记）的线型</summary>
        private LineType LayerLineType(int layer, in Ctx c)
        {
            if (layer == Markers.InheritLayer) return c.LayerLt;
            return layer >= 0 && layer < _layerLt.Count ? _layerLt[layer] : null;
        }

        private bool IsFrozen(int layer) => layer >= 0 && layer < _layerFrozen.Count && _layerFrozen[layer];

        // ------------------------------------------------------------------ 颜色、线型

        public static uint ToRgba(Color c)
        {
            if (c.IsTrueColor)
            {
                byte r = c.R, g = c.G, b = c.B;
                if (r == 255 && g == 255 && b == 255) return ColorCode.Foreground;
                return ColorCode.Rgb(r, g, b);
            }
            short idx = c.Index;
            if (idx <= 0 || idx == 7 || idx >= 256) return ColorCode.Foreground;
            var rgb = Color.GetIndexRGB((byte)idx);
            return ColorCode.Rgb(rgb[0], rgb[1], rgb[2]);
        }

        /// <summary>图层颜色；继承图层返回占位标记，等块参照重放时解析</summary>
        private uint LayerColor(int layer)
        {
            if (layer == Markers.InheritLayer) return Markers.ByLayerInherit;
            return layer >= 0 && layer < _layerInfo.Count ? _layerInfo[layer].color : ColorCode.Foreground;
        }

        private uint ColorOf(Color col, int effLayer, in Ctx c)
        {
            if (col.IsByLayer)
            {
                return LayerColor(effLayer);
            }
            if (col.IsByBlock)
            {
                return c.Depth > 0 ? c.ByBlockColor : ColorCode.Foreground;
            }
            return ToRgba(col);
        }

        private uint ColorOf(Entity e, int effLayer, in Ctx c)
        {
            if (e.BookColor != null)
            {
                try { return ToRgba(e.BookColor.Color); }
                catch (Exception) { }
            }
            return ColorOf(e.Color, effLayer, c);
        }

        private static short WeightValue(LineWeightType lw) => lw switch
        {
            LineWeightType.Default or LineWeightType.ByDIPs => Markers.WeightDefault,
            LineWeightType.ByLayer => Markers.WeightByLayerInherit,
            LineWeightType.ByBlock => Markers.WeightByBlock,
            _ => (short)lw,
        };

        private short LayerWeight(int layer)
        {
            if (layer == Markers.InheritLayer) return Markers.WeightByLayerInherit;
            short w = layer >= 0 && layer < _layerLw.Count ? _layerLw[layer] : Markers.WeightDefault;
            return w < 0 ? Markers.WeightDefault : w;
        }

        /// <summary>对象的实际线宽：ByLayer 取图层，ByBlock 在块内保留标记（重放时取块参照的线宽），顶层按默认</summary>
        private short WeightOf(Entity e, int effLayer, in Ctx c)
        {
            LineWeightType lw;
            try { lw = e.LineWeight; }
            catch (Exception) { return Markers.WeightDefault; }
            if (lw == LineWeightType.ByLayer) return LayerWeight(effLayer);
            if (lw == LineWeightType.ByBlock) return c.Depth > 0 ? c.ByBlockWeight : Markers.WeightDefault;
            return WeightValue(lw);
        }

        /// <summary>MSLTSCALE=1 时模型空间线型乘以当前注释比例（CANNOSCALE），同 AutoCAD</summary>
        private double ModelLtFactor()
        {
            try
            {
                string ms = null, cs = null;
                foreach (var o in _doc.RootDictionary)
                {
                    if (o is CadDictionary d && d.Name == "AcDbVariableDictionary")
                    {
                        foreach (var v in d)
                        {
                            if (v is DictionaryVariable dv)
                            {
                                if (dv.Name == "MSLTSCALE") ms = dv.Value;
                                else if (dv.Name == "CANNOSCALE") cs = dv.Value;
                            }
                        }
                    }
                }
                if (ms?.Trim() != "1" || string.IsNullOrWhiteSpace(cs)) return 1;
                foreach (var o in _doc.RootDictionary)
                {
                    if (o is CadDictionary d && d.Name == "ACAD_SCALELIST")
                    {
                        foreach (var s in d)
                        {
                            if (s is Scale sc && string.Equals(sc.Name, cs, StringComparison.OrdinalIgnoreCase) && sc.PaperUnits > 0 && sc.DrawingUnits > 0)
                                return sc.DrawingUnits / sc.PaperUnits;
                        }
                    }
                }
                var parts = cs.Split(':');
                if (parts.Length == 2 && double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double a) &&
                    double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double b) && a > 0 && b > 0)
                    return b / a;
            }
            catch (Exception)
            {
            }
            return 1;
        }

        private LineType LineTypeOf(Entity e, int effLayer, in Ctx c)
        {
            var lt = e.LineType;
            string n = lt?.Name;
            if (lt == null || string.Equals(n, "ByLayer", StringComparison.OrdinalIgnoreCase))
            {
                if (effLayer == Markers.InheritLayer) return c.LayerLt;
                return effLayer >= 0 && effLayer < _layerLt.Count ? _layerLt[effLayer] : null;
            }
            if (string.Equals(n, "ByBlock", StringComparison.OrdinalIgnoreCase))
            {
                return c.ByBlockLt;
            }
            return lt;
        }

        private LinePattern PatternOf(Entity e, int effLayer, in Ctx c)
        {
            var lt = LineTypeOf(e, effLayer, c);
            if (lt == null) return null;
            double scale = _dc.LtScale * _spaceLtFactor * (e.LineTypeScale > 0 ? e.LineTypeScale : 1) * c.M.ScaleXY;
            return _dc.Pattern(lt, scale);
        }

        // ------------------------------------------------------------------ 实体分发

        private void DrawEntitySafe(Entity e, in Ctx c)
        {
            try
            {
                DrawEntity(e, c);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"实体 {e?.ObjectName} {e?.Handle:X} 绘制失败: {ex.Message}");
            }
        }

        private void DrawEntity(Entity e, in Ctx c)
        {
            if (e == null || e.IsInvisible) return;
            int ownLayer = LayerIndexOf(e.Layer);
            if (IsFrozen(ownLayer)) return;
            int layer = (c.Depth > 0 && ownLayer == _dc.Layer0 && c.Layer != Markers.NoLayer) ? c.Layer : ownLayer;
            _entityCount++;
            _sink.Weight = WeightOf(e, layer, c);

            switch (e)
            {
                case Line line:
                    DrawLine(line, c, layer);
                    break;
                case LwPolyline lw:
                    DrawLwPolyline(lw, c, layer);
                    break;
                case PolyfaceMesh pf:
                    DrawPolyface(pf, c, layer);
                    break;
                case Polyline2D p2:
                    DrawPolyline2D(p2, c, layer);
                    break;
                case Polyline3D p3:
                    DrawPolyline3D(p3, c, layer);
                    break;
                case Arc arc:
                    DrawArc(arc, c, layer);
                    break;
                case Circle circle:
                    DrawCircle(circle, c, layer);
                    break;
                case Ellipse ellipse:
                    DrawEllipse(ellipse, c, layer);
                    break;
                case Spline spline:
                    DrawSpline(spline, c, layer);
                    break;
                case ACadSharp.Entities.Point pt:
                    DrawPoint(pt, c, layer);
                    break;
                case AttributeEntity:
                    // 属性随块参照绘制
                    break;
                case AttributeDefinition ad:
                    if (c.Depth == 0 || ad.Flags.HasFlag(AttributeFlags.Constant))
                    {
                        if (!ad.Flags.HasFlag(AttributeFlags.Hidden))
                        {
                            DrawText(ad, c, layer, c.Depth == 0 ? ad.Tag : ad.Value);
                        }
                    }
                    break;
                case TextEntity text:
                    DrawText(text, c, layer, text.Value);
                    break;
                case MText mtext:
                    DrawMText(mtext, c, layer);
                    break;
                case Insert insert:
                    DrawInsert(insert, c, layer);
                    break;
                case Hatch hatch:
                    DrawHatch(hatch, c, layer);
                    break;
                case Solid solid:
                    DrawSolid(solid, c, layer);
                    break;
                case Face3D face:
                    DrawFace(face, c, layer);
                    break;
                case Dimension dim:
                    DrawDimension(dim, c, layer);
                    break;
                case Leader leader:
                    DrawLeader(leader, c, layer);
                    break;
                case MultiLeader ml:
                    DrawMultiLeader(ml, c, layer);
                    break;
                case Wipeout wipe:
                    DrawWipeout(wipe, c, layer);
                    break;
                case RasterImage img:
                    DrawImageFrame(img, c, layer);
                    break;
                case MLine mline:
                    DrawMLine(mline, c, layer);
                    break;
                case Ray ray:
                    DrawRay(ray, c, layer);
                    break;
                case XLine xl:
                    DrawXLine(xl, c, layer);
                    break;
                case Shape shape:
                    DrawShape(shape, c, layer);
                    break;
                case Viewport:
                    break;
                default:
                    if (e.ProxyGeometries.Count > 0)
                    {
                        DrawProxy(e, c, layer);
                    }
                    else if (e is UnknownEntity || e is ProxyEntity)
                    {
                        string name = e.ObjectName ?? "UNKNOWN";
                        _scene.UnsupportedObjects[name] = _scene.UnsupportedObjects.GetValueOrDefault(name) + 1;
                    }
                    break;
            }
        }

        // ------------------------------------------------------------------ 块参照

        private Affine3 OcsOf(XYZ normal) => Affine3.IsDefaultNormal(normal) ? Affine3.Identity : Affine3.FromOcs(normal);

        private void DrawInsert(Insert ins, in Ctx c, int layer)
        {
            var block = ins.Block;
            if (block == null) return;
            uint color = ColorOf(ins, layer, c);
            var lt = LineTypeOf(ins, layer, c);

            if (c.Depth < _opt.MaxBlockDepth && !_blockStack.Contains(block))
            {
                bool isXref = false;
                try { isXref = block.Flags.HasFlag(BlockTypeFlags.XRef) || block.Flags.HasFlag(BlockTypeFlags.XRefOverlay); }
                catch (Exception) { }

                XYZ bp = block.BlockEntity?.BasePoint ?? XYZ.Zero;
                Vec2[] clipLocal = ClipBoundaryOf(ins);
                Affine3 ocs = OcsOf(ins.Normal);
                double sx = ins.XScale, sy = ins.YScale, sz = ins.ZScale;
                if (sx == 0) sx = 1;
                if (sy == 0) sy = 1;
                if (sz == 0) sz = 1;
                int cols = Math.Max(1, (int)ins.ColumnCount), rows = Math.Max(1, (int)ins.RowCount);
                if (cols * (long)rows > 10000)
                {
                    cols = Math.Min(cols, 100);
                    rows = Math.Min(rows, 100);
                }
                for (int r = 0; r < rows; r++)
                {
                    for (int col = 0; col < cols; col++)
                    {
                        Affine3 m = c.M * ocs * Affine3.Translation(ins.InsertPoint.X, ins.InsertPoint.Y, ins.InsertPoint.Z)
                                    * Affine3.RotationZ(ins.Rotation)
                                    * Affine3.Translation(col * ins.ColumnSpacing, r * ins.RowSpacing, 0)
                                    * Affine3.Scale(sx, sy, sz)
                                    * Affine3.Translation(-bp.X, -bp.Y, -bp.Z);
                        var mesh = isXref ? GetXrefMesh(block, lt, LayerLineType(layer, c)) : GetBlockMesh(block, lt, LayerLineType(layer, c));
                        if (mesh == null) continue;
                        IPrimSink target = _sink;
                        if (clipLocal != null)
                        {
                            // 裁剪边界在块坐标下，跟随块参照一起变换
                            var poly = new Vec2[clipLocal.Length];
                            for (int k = 0; k < poly.Length; k++) poly[k] = m.Apply(clipLocal[k]);
                            target = new ClipSink(_sink, poly, false);
                        }
                        short insWeight = _sink.Weight;
                        mesh.Replay(target, m, layer, color, LayerColor, _snapEnabled, insWeight, LayerWeight);
                        _sink.Weight = insWeight;
                    }
                }
            }

            // 属性（坐标已在块参照所在空间）
            if (ins.HasAttributes)
            {
                var attCtx = new Ctx(c.M, layer, color, lt, c.Depth + 1, LayerLineType(layer, c), _sink.Weight);
                foreach (var att in ins.Attributes)
                {
                    if (att == null || att.IsInvisible || att.Flags.HasFlag(AttributeFlags.Hidden)) continue;
                    int al = LayerIndexOf(att.Layer);
                    if (IsFrozen(al)) continue;
                    if (al == _dc.Layer0) al = layer;
                    if (att.AttributeType != AttributeType.SingleLine && att.MText != null)
                    {
                        var mt = att.MText;
                        DrawMTextCore(mt, attCtx, al, ColorOf(att, al, attCtx), mt.Value);
                    }
                    else
                    {
                        DrawText(att, attCtx, al, att.Value);
                    }
                }
            }
        }

        /// <summary>
        /// 块参照的裁剪边界（XCLIP），换算到块定义坐标；没有裁剪返回 null。
        /// 边界点在裁剪时的坐标系里，先经边界矩阵，再经"原始块参照的逆变换"回到块坐标。
        /// 复制、旋转过的块参照共用同一个逆矩阵，所以裁剪区域始终跟着块走。
        /// </summary>
        private static Vec2[] ClipBoundaryOf(Insert ins)
        {
            SpatialFilter sf;
            try
            {
                if (ins.XDictionary == null) return null;
                sf = ins.SpatialFilter;
            }
            catch (Exception)
            {
                return null;
            }
            if (sf == null || sf.BoundaryPoints == null || sf.BoundaryPoints.Count < 2) return null;
            var raw = sf.BoundaryPoints;
            Vec2[] pts;
            if (raw.Count == 2)
            {
                double x0 = Math.Min(raw[0].X, raw[1].X), x1 = Math.Max(raw[0].X, raw[1].X);
                double y0 = Math.Min(raw[0].Y, raw[1].Y), y1 = Math.Max(raw[0].Y, raw[1].Y);
                if (x1 - x0 <= 0 || y1 - y0 <= 0) return null;
                pts = new[] { new Vec2(x0, y0), new Vec2(x1, y0), new Vec2(x1, y1), new Vec2(x0, y1) };
            }
            else
            {
                pts = raw.Select(p => new Vec2(p.X, p.Y)).ToArray();
                if (pts.Length > 3 && pts[0] == pts[pts.Length - 1]) pts = pts.Take(pts.Length - 1).ToArray();
                if (pts.Length < 3) return null;
            }
            static Vec2 Apply(in Matrix4 t, Vec2 p) => new Vec2((t.M00 * p.X) + (t.M01 * p.Y) + t.M03, (t.M10 * p.X) + (t.M11 * p.Y) + t.M13);
            var bt = sf.InsertTransform;
            var inv = sf.InverseInsertTransform;
            for (int i = 0; i < pts.Length; i++)
            {
                var q = Apply(inv, Apply(bt, pts[i]));
                if (!double.IsFinite(q.X) || !double.IsFinite(q.Y)) return null;
                pts[i] = q;
            }
            return pts;
        }

        /// <summary>取块的局部几何（首次使用时录制）</summary>
        private BlockMesh GetBlockMesh(BlockRecord block, LineType byBlockLt, LineType layerLt)
        {
            var key = (block, byBlockLt, layerLt, _dc);
            if (_meshes.TryGetValue(key, out var mesh)) return mesh;
            mesh = Record(() =>
            {
                var ctx = new Ctx(Affine3.Identity, Markers.InheritLayer, Markers.ByBlock, byBlockLt, 1, layerLt);
                foreach (var e in Sorted(block)) DrawEntitySafe(e, in ctx);
            }, block);
            _meshes[key] = mesh;
            return mesh;
        }

        private BlockMesh GetXrefMesh(BlockRecord block, LineType byBlockLt, LineType layerLt)
        {
            var key = (block, byBlockLt, layerLt, _dc);
            if (_meshes.TryGetValue(key, out var mesh)) return mesh;
            mesh = Record(() =>
            {
                var ctx = new Ctx(Affine3.Identity, Markers.InheritLayer, Markers.ByBlock, byBlockLt, 1, layerLt);
                DrawXref(block, ctx);
            }, block);
            _meshes[key] = mesh;
            return mesh;
        }

        private BlockMesh Record(Action draw, BlockRecord block)
        {
            var mesh = new BlockMesh();
            var saved = _sink;
            bool snap = _snapEnabled;
            _sink = mesh;
            _snapEnabled = true;
            _blockStack.Push(block);
            try
            {
                draw();
            }
            finally
            {
                _blockStack.Pop();
                _sink = saved;
                _snapEnabled = snap;
            }
            return mesh;
        }

        private void DrawXref(BlockRecord block, in Ctx c)
        {
            if (!_opt.LoadXrefs || _opt.XrefReader == null) return;
            string xpath = block.BlockEntity?.XRefPath;
            if (string.IsNullOrWhiteSpace(xpath)) return;
            string key = block.Name + "|" + xpath;
            if (!_xrefs.TryGetValue(key, out var entry))
            {
                string resolved = ResolveXrefPath(xpath, _dc.Directory);
                CadDocument xdoc = null;
                if (resolved != null && !string.Equals(Path.GetFullPath(resolved), _path == null ? null : Path.GetFullPath(_path), StringComparison.OrdinalIgnoreCase))
                {
                    try { xdoc = _opt.XrefReader(resolved); }
                    catch (Exception) { xdoc = null; }
                }
                if (xdoc == null)
                {
                    lock (_scene.MissingXrefs)
                    {
                        if (!_scene.MissingXrefs.Contains(xpath)) _scene.MissingXrefs.Add(xpath);
                    }
                    _xrefs[key] = (null, null);
                    return;
                }
                lock (_scene.XrefFiles)
                {
                    if (!_scene.XrefFiles.Contains(resolved, StringComparer.OrdinalIgnoreCase)) _scene.XrefFiles.Add(resolved);
                }
                var saved = _dc;
                var xdc = CreateDocContext(xdoc, Path.GetDirectoryName(resolved), block.Name);
                _dc = saved;
                entry = (xdoc, xdc);
                _xrefs[key] = entry;
            }
            if (entry.doc == null || _xrefs.Count > 64) return;
            var prev = _dc;
            _dc = entry.dc;
            try
            {
                foreach (var e in Sorted(entry.doc.ModelSpace))
                {
                    DrawEntitySafe(e, in c);
                }
            }
            finally
            {
                _dc = prev;
            }
        }

        /// <summary>按 AutoCAD 习惯查找外部参照：绝对路径 → 相对路径 → 主图目录同名文件 → 子目录同名文件</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> XrefPathCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string ResolveXrefPath(string xpath, string hostDir)
        {
            string key = xpath + "|" + hostDir;
            if (XrefPathCache.TryGetValue(key, out var hit) && (hit == null || File.Exists(hit))) return hit;
            string r = ResolveXrefPathCore(xpath, hostDir);
            XrefPathCache[key] = r;
            return r;
        }

        private static string ResolveXrefPathCore(string xpath, string hostDir)
        {
            try
            {
                if (Path.IsPathRooted(xpath) && File.Exists(xpath)) return xpath;
                if (hostDir != null)
                {
                    string rel = Path.GetFullPath(Path.Combine(hostDir, xpath));
                    if (File.Exists(rel)) return rel;
                    string name = Path.GetFileName(xpath);
                    if (!name.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) name += ".dwg";
                    string same = Path.Combine(hostDir, name);
                    if (File.Exists(same)) return same;
                    foreach (var f in Directory.EnumerateFiles(hostDir, name, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }))
                    {
                        return f;
                    }
                    var parent = Directory.GetParent(hostDir);
                    if (parent != null)
                    {
                        foreach (var f in Directory.EnumerateFiles(parent.FullName, name, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }))
                        {
                            return f;
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        // ------------------------------------------------------------------ 视口

        private void CollectViewports(SceneSpace space, BlockRecord paper)
        {
            Box2 bounds = space.Extents;
            foreach (var e in paper.Entities)
            {
                if (e is not Viewport vp) continue;
                try
                {
                    if (vp.RepresentsPaper || vp.Id == 1) continue;
                    if (vp.Width <= 0 || vp.Height <= 0 || vp.ViewHeight <= 0) continue;
                    var sv = new SceneViewport
                    {
                        PaperCenter = new Vec2(vp.Center.X, vp.Center.Y),
                        PaperWidth = vp.Width,
                        PaperHeight = vp.Height,
                        ViewCenter = new Vec2(vp.ViewCenter.X, vp.ViewCenter.Y),
                        ViewTarget = new Vec2(vp.ViewTarget.X, vp.ViewTarget.Y),
                        ViewHeight = vp.ViewHeight,
                        TwistAngle = vp.TwistAngle,
                    };
                    foreach (var fl in vp.FrozenLayers)
                    {
                        if (fl != null && _dc.TryGetLayer(fl.Name, out int li)) sv.FrozenLayers.Add(li);
                    }
                    if (vp.Boundary is LwPolyline lw && lw.Vertices.Count >= 3)
                    {
                        var pts = new List<Vec2>();
                        for (int i = 0; i < lw.Vertices.Count; i++)
                        {
                            var v0 = lw.Vertices[i];
                            var v1 = lw.Vertices[(i + 1) % lw.Vertices.Count];
                            var p0 = new Vec2(v0.Location.X, v0.Location.Y);
                            if (i == 0) pts.Add(p0);
                            if (i == lw.Vertices.Count - 1 && !lw.IsClosed) break;
                            Curves.Bulge(pts, p0, new Vec2(v1.Location.X, v1.Location.Y), v0.Bulge);
                        }
                        sv.ClipPolygon = pts.ToArray();
                    }
                    else if (vp.Boundary is Circle ci)
                    {
                        var pts = new List<Vec2>();
                        Curves.Arc(pts, new Vec2(ci.Center.X, ci.Center.Y), ci.Radius, 0, Math.PI * 2);
                        sv.ClipPolygon = pts.ToArray();
                    }
                    space.Viewports.Add(sv);
                    bounds.Add(sv.PaperCenter.X - sv.PaperWidth / 2, sv.PaperCenter.Y - sv.PaperHeight / 2);
                    bounds.Add(sv.PaperCenter.X + sv.PaperWidth / 2, sv.PaperCenter.Y + sv.PaperHeight / 2);
                }
                catch (Exception)
                {
                }
            }
            space.Extents = bounds;
            space.PaperBounds = bounds;
            space.FitExtents = Box2.Empty;
        }
    }
}
