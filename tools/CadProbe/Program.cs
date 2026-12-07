using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using CadViewer.Core;
using CadViewer.Core.Scene;

namespace CadProbe
{
    /// <summary>
    /// 命令行验证工具：
    ///   render 文件 输出.png [宽 高] [空间序号]   读取、构建并离屏渲染
    ///   bench 目录...                           批量读取构建，统计耗时和未支持对象
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (args.Length == 0)
            {
                Console.WriteLine("用法: CadProbe render <dwg> <png> [w h] [space] | bench <dir...>");
                return 1;
            }
            switch (args[0].ToLowerInvariant())
            {
                case "render":
                    return Render(args);
                case "rendertext":
                    {
                        // rendertext 文件 输出.png 要找的文字 [放大到文字高度的多少倍]
                        var scene = DrawingLoader.Load(args[1]);
                        var sp = scene.Spaces[0];
                        var hit = sp.Texts.FirstOrDefault(t => t.Text != null && t.Text.Contains(args[3]));
                        if (hit == null) { Console.WriteLine("没找到文字"); return 1; }
                        double span = hit.Height * (args.Length > 4 ? double.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture) : 40);
                        var ve = sp.ViewExtents;
                        double zoom = Math.Max(ve.Width / (span * 1.6), ve.Height / span);
                        var c = hit.Position + new CadViewer.Core.Geometry.Vec2(span * 0.6, -span * 0.35);
                        Console.WriteLine($"文字「{hit.Text}」位置 {hit.Position} 字高 {hit.Height:G4}");
                        if (scene.MissingFonts.Count > 0) Console.WriteLine("缺失字体: " + string.Join(", ", scene.MissingFonts.Select(k => $"{k.Key}→{k.Value}")));
                        OffscreenRenderer.RenderToPng(scene, 0, 1600, 1000, args[2], zoom, (c.X - ve.MinX) / ve.Width, (c.Y - ve.MinY) / ve.Height);
                        return 0;
                    }
                case "fontpath":
                    {
                        var fm = CadViewer.Core.Text.FontManager.Default;
                        foreach (var d in fm.SearchDirectories) Console.WriteLine("目录 " + d);
                        foreach (var n in args.Skip(1))
                        {
                            var tt = fm.GetTrueType(n);
                            Console.WriteLine($"{n} -> {tt?.Name ?? "(null)"}");
                        }
                        return 0;
                    }
                case "linetypes":
                    {
                        // linetypes 文件...：线型的段数、图案长度，以及模型空间里按实际线型（ByLayer 展开后）统计的使用次数
                        foreach (var file in args.Skip(1).SelectMany(f => Directory.Exists(f) ? Directory.EnumerateFiles(f, "*.dwg", SearchOption.AllDirectories) : new[] { f }))
                        {
                            ACadSharp.CadDocument doc;
                            try { doc = DrawingLoader.ReadDocument(file); } catch (Exception) { continue; }
                            var use = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                            var lens = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
                            foreach (var e in doc.ModelSpace.Entities)
                            {
                                var lt = e.LineType;
                                if (lt == null || lt.Name.Equals("ByLayer", StringComparison.OrdinalIgnoreCase)) lt = e.Layer?.LineType;
                                if (lt == null || lt.Name.Equals("Continuous", StringComparison.OrdinalIgnoreCase) || lt.Name.Equals("ByBlock", StringComparison.OrdinalIgnoreCase)) continue;
                                use[lt.Name] = use.TryGetValue(lt.Name, out int n) ? n + 1 : 1;
                                double len = e switch
                                {
                                    ACadSharp.Entities.Line l => Math.Sqrt(Math.Pow(l.EndPoint.X - l.StartPoint.X, 2) + Math.Pow(l.EndPoint.Y - l.StartPoint.Y, 2)),
                                    ACadSharp.Entities.LwPolyline p => p.Vertices.Zip(p.Vertices.Skip(1), (a, b) => Math.Sqrt(Math.Pow(b.Location.X - a.Location.X, 2) + Math.Pow(b.Location.Y - a.Location.Y, 2))).Sum(),
                                    ACadSharp.Entities.Circle c => c.Radius * Math.PI * 2,
                                    _ => -1,
                                };
                                if (len > 0) { if (!lens.TryGetValue(lt.Name, out var li)) lens[lt.Name] = li = new List<double>(); li.Add(len * 1); }
                            }
                            if (use.Count == 0) continue;
                            Console.WriteLine($"== {Path.GetFileName(file)}  LTSCALE={doc.Header.LineTypeScale} PSLTSCALE={doc.Header.PaperSpaceLineTypeScaling} MEASUREMENT={doc.Header.MeasurementUnits}");
                            foreach (var kv in use.OrderByDescending(k => k.Value).Take(10))
                            {
                                var lt = doc.LineTypes.FirstOrDefault(x => x.Name.Equals(kv.Key, StringComparison.OrdinalIgnoreCase));
                                var segs = lt?.Segments.Select(s => s.Length.ToString("G4")).ToList() ?? new List<string>();
                                double pat = lt?.Segments.Sum(s => Math.Abs(s.Length)) ?? 0;
                                double med = lens.TryGetValue(kv.Key, out var l2) && l2.Count > 0 ? l2.OrderBy(x => x).ElementAt(l2.Count / 2) : 0;
                                var p = LinePattern.Create(lt, doc.Header.LineTypeScale > 0 ? doc.Header.LineTypeScale : 1);
                                Console.WriteLine($"  {kv.Key,-20} 用 {kv.Value,6}  段[{string.Join(",", segs)}] 图案长 {pat:G4}×LTSCALE={pat * doc.Header.LineTypeScale:G4}  中位长度 {med:G4}  {(p == null ? "→ 按实线画" : $"每条约 {(med > 0 ? med / p.Length : 0):F1} 个周期")}");
                            }
                        }
                        return 0;
                    }
                case "renderlt":
                    {
                        // renderlt 文件 输出.png 线型名：找该线型（展开 ByLayer）的一条较长直线 / 多段线，放大到它占画面约 70% 宽度后出图
                        var doc = DrawingLoader.ReadDocument(args[1]);
                        CadViewer.Core.Geometry.Vec2 a = default, b = default;
                        double best = 0;
                        foreach (var e in doc.ModelSpace.Entities)
                        {
                            var lt = e.LineType;
                            if (lt == null || lt.Name.Equals("ByLayer", StringComparison.OrdinalIgnoreCase)) lt = e.Layer?.LineType;
                            if (lt == null || !lt.Name.Equals(args[3], StringComparison.OrdinalIgnoreCase)) continue;
                            if (e is ACadSharp.Entities.Line l)
                            {
                                double len = Math.Sqrt(Math.Pow(l.EndPoint.X - l.StartPoint.X, 2) + Math.Pow(l.EndPoint.Y - l.StartPoint.Y, 2));
                                if (len > best) { best = len; a = new(l.StartPoint.X, l.StartPoint.Y); b = new(l.EndPoint.X, l.EndPoint.Y); }
                            }
                            else if (e is ACadSharp.Entities.LwPolyline p && p.Vertices.Count >= 2)
                            {
                                var v0 = p.Vertices[0].Location; var v1 = p.Vertices[1].Location;
                                double len = Math.Sqrt(Math.Pow(v1.X - v0.X, 2) + Math.Pow(v1.Y - v0.Y, 2));
                                if (len > best) { best = len; a = new(v0.X, v0.Y); b = new(v1.X, v1.Y); }
                            }
                        }
                        if (best <= 0) { Console.WriteLine("没找到该线型的直线"); return 1; }
                        var scene = DrawingLoader.Build(doc, args[1], new SceneBuildOptions { LoadXrefs = false }, 0);
                        var sp = scene.Spaces[0];
                        var ve = sp.ViewExtents;
                        double span = Math.Max(best / 0.7, 1);
                        double zoom = Math.Max(ve.Width / span, ve.Height / (span * 0.625));
                        var c = (a + b) * 0.5;
                        Console.WriteLine($"线型 {args[3]} 直线长 {best:G5} 起点 {a}");
                        OffscreenRenderer.RenderToPng(scene, 0, 1600, 1000, args[2], zoom, (c.X - ve.MinX) / ve.Width, (c.Y - ve.MinY) / ve.Height);
                        return 0;
                    }
                case "ltscan":
                    {
                        // ltscan 目录...：统计 MSLTSCALE / CANNOSCALE / LTSCALE 组合，找 AutoCAD 会按注释比例放大线型的图纸
                        int total = 0, mslt = 0;
                        foreach (var file in args.Skip(1).SelectMany(f => Directory.EnumerateFiles(f, "*.dwg", SearchOption.AllDirectories)))
                        {
                            ACadSharp.CadDocument doc;
                            try { doc = DrawingLoader.ReadDocument(file); } catch (Exception) { continue; }
                            total++;
                            string ms = null, cs = null;
                            foreach (var o in doc.RootDictionary)
                            {
                                if (o is ACadSharp.Objects.CadDictionary d && d.Name == "AcDbVariableDictionary")
                                {
                                    foreach (var v in d)
                                    {
                                        if (v is ACadSharp.Objects.DictionaryVariable dv && dv.Name == "MSLTSCALE") ms = dv.Value;
                                        if (v is ACadSharp.Objects.DictionaryVariable dv2 && dv2.Name == "CANNOSCALE") cs = dv2.Value;
                                    }
                                }
                            }
                            if (ms == "1" && cs != null && cs != "1:1")
                            {
                                mslt++;
                                Console.WriteLine($"MSLTSCALE=1 CANNOSCALE={cs} LTSCALE={doc.Header.LineTypeScale}  {Path.GetFileName(file)}");
                            }
                        }
                        Console.WriteLine($"== 共 {total} 张，MSLTSCALE=1 且注释比例不是 1:1 的 {mslt} 张");
                        return 0;
                    }
                case "vars":
                    {
                        foreach (var file in args.Skip(1))
                        {
                            var doc = DrawingLoader.ReadDocument(file);
                            Console.WriteLine($"== {Path.GetFileName(file)} {doc.Header.Version} LTSCALE={doc.Header.LineTypeScale} LWDISPLAY={doc.Header.DisplayLineWeight}");
                            foreach (var o in doc.RootDictionary)
                            {
                                Console.WriteLine("  [根] " + (o as ACadSharp.Objects.CadDictionary)?.Name + " " + o.GetType().Name);
                                if (o is ACadSharp.Objects.CadDictionary d && (d.Name == "ACAD_VARIABLE" || d.Name == "AcDbVariableDictionary"))
                                {
                                    foreach (var v in d) if (v is ACadSharp.Objects.DictionaryVariable dv) Console.WriteLine($"  {dv.Name} = {dv.Value}");
                                }
                                if (o is ACadSharp.Objects.CadDictionary s && s.Name == "ACAD_SCALELIST")
                                {
                                    Console.WriteLine("  比例表: " + string.Join(", ", s.OfType<ACadSharp.Objects.Scale>().Take(8).Select(x => $"{x.Name}={x.PaperUnits}:{x.DrawingUnits}")));
                                }
                            }
                        }
                        return 0;
                    }
                case "grep":
                    {
                        // grep 文件 关键词...：列出包含任一关键词的文字（含块内、属性）
                        var scene = DrawingLoader.Load(args[1]);
                        var keys = args.Skip(2).ToArray();
                        foreach (var sp in scene.Spaces)
                        {
                            scene.EnsureBuilt(sp);
                            foreach (var t in sp.Texts.Where(t => t.Text != null && keys.Any(k => t.Text.Contains(k))).Take(60))
                                Console.WriteLine($"[{sp.Name}] {t.Text.Replace("\n", " ").Substring(0, Math.Min(80, t.Text.Length))}");
                        }
                        return 0;
                    }
                case "styles":
                    return StyleInfo(args[1], args.Length > 2 ? args[2] : null);
                case "xclip":
                    return XClipInfo(args.Skip(1).ToArray());
                case "bench":
                    return Bench(args.Skip(1).ToArray());
                case "glyph":
                    return GlyphInfo(args[1], args[2]);
                case "texts":
                    return TextInfo(args[1]);
                case "readtime":
                    return ReadTime(args[1]);
                case "thumbs":
                    {
                        // thumbs 输出目录 起始序号 数量 目录...
                        string outDir = args[1];
                        int start = int.Parse(args[2]), count = int.Parse(args[3]);
                        var all = args.Skip(4).Where(Directory.Exists)
                            .SelectMany(d => Directory.EnumerateFiles(d, "*.dwg", SearchOption.AllDirectories))
                            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                        var pick = all.Skip(start).Take(count).ToList();
                        OffscreenRenderer.ThumbSheets(pick, outDir);
                        return 0;
                    }
                case "readfast":
                    {
                        var bytes = File.ReadAllBytes(args[1]);
                        for (int i = 0; i < 4; i++)
                        {
                            var sw = Stopwatch.StartNew();
                            using var ms = new MemoryStream(bytes, false);
                            ACadSharp.IO.DwgReader.Read(ms, DrawingLoader.CreateDwgConfig(), null);
                            Console.WriteLine($"读取 {sw.Elapsed.TotalMilliseconds:F0} ms");
                        }
                        return 0;
                    }
                case "speedscope":
                    return Speedscope(args[1], args.Length > 2 ? args[2] : null);
                case "todxf":
                    {
                        // 把 DWG 另存为 DXF，用于验证 DXF 读取路径（输出到指定位置，不改动原图）
                        var doc = DrawingLoader.ReadDocument(args[1]);
                        using (var w = new ACadSharp.IO.DxfWriter(args[2], doc, false)) w.Write();
                        Console.WriteLine("已写出 " + args[2] + " " + new FileInfo(args[2]).Length / 1024 + " KB");
                        return 0;
                    }
                default:
                    Console.WriteLine("未知命令");
                    return 1;
            }
        }

        private static int Render(string[] args)
        {
            string file = args[1];
            string png = args[2];
            int w = args.Length > 4 ? int.Parse(args[3]) : 1600;
            int h = args.Length > 4 ? int.Parse(args[4]) : 1000;
            int spaceIdx = args.Length > 5 ? int.Parse(args[5]) : 0;
            double zoom = args.Length > 6 ? double.Parse(args[6], System.Globalization.CultureInfo.InvariantCulture) : 1;
            double fx = args.Length > 8 ? double.Parse(args[7], System.Globalization.CultureInfo.InvariantCulture) : 0.5;
            double fy = args.Length > 8 ? double.Parse(args[8], System.Globalization.CultureInfo.InvariantCulture) : 0.5;
            var sw = Stopwatch.StartNew();
            var scene = DrawingLoader.Load(file);
            Console.WriteLine($"读取 {scene.ReadMilliseconds:F0} ms, 构建 {scene.BuildMilliseconds:F0} ms, 实体 {scene.EntityCount:N0}");
            PrintScene(scene);
            OffscreenRenderer.RenderToPng(scene, spaceIdx, w, h, png, zoom, fx, fy);
            Console.WriteLine($"总耗时 {sw.Elapsed.TotalMilliseconds:F0} ms -> {png}");
            return 0;
        }

        /// <summary>列出文字样式（字体文件、大字体、TrueType 字体名）及使用次数；可选找包含某段文字的对象，打印其样式和原始内容</summary>
        private static int StyleInfo(string file, string find)
        {
            var doc = DrawingLoader.ReadDocument(file);
            var use = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var hits = new List<string>();
            foreach (var br in doc.BlockRecords)
            {
                foreach (var e in br.Entities)
                {
                    string st = null, val = null;
                    if (e is ACadSharp.Entities.TextEntity t) { st = t.Style?.Name; val = t.Value; }
                    else if (e is ACadSharp.Entities.MText m) { st = m.Style?.Name; val = m.Value; }
                    if (st == null) continue;
                    use[st] = use.TryGetValue(st, out int c) ? c + 1 : 1;
                    if (find != null && val != null && val.Contains(find) && hits.Count < 6)
                        hits.Add($"[{br.Name}] {e.ObjectName} style={st} layer={e.Layer?.Name}\n    raw={val.Substring(0, Math.Min(300, val.Length))}");
                }
            }
            foreach (var s in doc.TextStyles)
            {
                string tt = null;
                try { tt = s.TrueType.ToString(); } catch (Exception) { }
                use.TryGetValue(s.Name, out int n);
                Console.WriteLine($"{s.Name,-24} font='{s.Filename}' big='{s.BigFontFilename}' flags={s.Flags} tt={tt} w={s.Width} 使用 {n}");
            }
            foreach (var h in hits) Console.WriteLine(h);

            // 完整读取（不跳过扩展数据），打印文字样式里保存的 TrueType 字体名（ACAD 扩展数据 1000 组码）
            Console.WriteLine("---- 扩展数据中的字体名");
            using (var rd = new ACadSharp.IO.DwgReader(file))
            {
                var full = rd.Read();
                foreach (var s in full.TextStyles)
                {
                    foreach (var kv in s.ExtendedData)
                    {
                        var vals = string.Join(" | ", kv.Value.Records.Select(r => $"{(int)r.Code}:{r.RawValue}"));
                        Console.WriteLine($"{s.Name,-24} [{kv.Key?.Name}] {vals}");
                    }
                }
            }
            return 0;
        }

        /// <summary>列出带裁剪边界（XCLIP）的块参照：边界点、两个矩阵的原始值、插入参数</summary>
        private static int XClipInfo(string[] files)
        {
            static string M(CSMath.Matrix4 m) =>
                $"[{m.M00:G6} {m.M01:G6} {m.M02:G6} {m.M03:G9} | {m.M10:G6} {m.M11:G6} {m.M12:G6} {m.M13:G9} | {m.M20:G6} {m.M21:G6} {m.M22:G6} {m.M23:G9}]";
            foreach (var file in files.SelectMany(f => Directory.Exists(f) ? Directory.EnumerateFiles(f, "*.dwg", SearchOption.AllDirectories) : new[] { f }))
            {
                ACadSharp.CadDocument doc;
                try { doc = DrawingLoader.ReadDocument(file); }
                catch (Exception ex) { Console.WriteLine("读取失败 " + file + " " + ex.Message); continue; }
                int n = 0, total = 0;
                foreach (var br in doc.BlockRecords)
                {
                    foreach (var e in br.Entities)
                    {
                        if (e is not ACadSharp.Entities.Insert ins) continue;
                        ACadSharp.Objects.SpatialFilter sf;
                        try { sf = ins.SpatialFilter; } catch (Exception) { sf = null; }
                        if (sf == null) continue;
                        total++;
                        if (n++ >= 6) continue;
                        Console.WriteLine($"{Path.GetFileName(file)} 所在 {br.Name} 块 {ins.Block?.Name} 外参 {(ins.Block?.Flags.HasFlag(ACadSharp.Blocks.BlockTypeFlags.XRef) ?? false)}");
                        Console.WriteLine($"  插入点 {ins.InsertPoint} 比例 {ins.XScale:G6},{ins.YScale:G6} 转角 {ins.Rotation:G6} 基点 {ins.Block?.BlockEntity?.BasePoint}");
                        Console.WriteLine($"  边界 {sf.BoundaryPoints.Count} 点: {string.Join(" ", sf.BoundaryPoints.Take(6).Select(p => $"({p.X:G9},{p.Y:G9})"))}");
                        Console.WriteLine($"  原点 {sf.Origin} 法向 {sf.Normal} 显示边界 {sf.DisplayBoundary}");
                        Console.WriteLine($"  逆插入矩阵 {M(sf.InverseInsertTransform)}");
                        Console.WriteLine($"  边界矩阵   {M(sf.InsertTransform)}");
                    }
                }
                if (total > 0) Console.WriteLine($"== {Path.GetFileName(file)}：裁剪的块参照 {total} 个");
            }
            return 0;
        }

        private static int GlyphInfo(string font, string chars)
        {
            var fm = CadViewer.Core.Text.FontManager.Default;
            var shx = fm.GetShx(font);
            if (shx == null)
            {
                Console.WriteLine("找不到字体 " + font);
                return 1;
            }
            Console.WriteLine($"{shx.FilePath} 类型 {shx.Type} Above {shx.Above} Below {shx.Below} 形数 {shx.ShapeCount}");
            foreach (char ch in chars)
            {
                int code = shx.Type == CadViewer.Core.Text.ShxType.BigFont ? CadViewer.Core.Text.FontManager.ToDbcs(ch) : ch;
                var g = shx.GetGlyph(code);
                if (g == null)
                {
                    Console.WriteLine($"  '{ch}' 0x{code:X4} 无字形");
                    continue;
                }
                float minx = float.MaxValue, miny = float.MaxValue, maxx = float.MinValue, maxy = float.MinValue;
                for (int i = 0; i + 1 < g.Segments.Length; i += 2)
                {
                    minx = Math.Min(minx, g.Segments[i]);
                    maxx = Math.Max(maxx, g.Segments[i]);
                    miny = Math.Min(miny, g.Segments[i + 1]);
                    maxy = Math.Max(maxy, g.Segments[i + 1]);
                }
                Console.WriteLine($"  '{ch}' 0x{code:X4} 线段 {g.Segments.Length / 4} 范围 x[{minx:F2},{maxx:F2}] y[{miny:F2},{maxy:F2}] 前进 {g.Advance:F2}");
            }
            return 0;
        }

        private static int ReadTime(string file)
        {
            var bytes = File.ReadAllBytes(file);
            long exCount = 0;
            var exTypes = new Dictionary<string, int>();
            AppDomain.CurrentDomain.FirstChanceException += (s, e) =>
            {
                System.Threading.Interlocked.Increment(ref exCount);
                lock (exTypes)
                {
                    string k = e.Exception.GetType().Name + ": " + (e.Exception.Message.Length > 60 ? e.Exception.Message.Substring(0, 60) : e.Exception.Message);
                    exTypes[k] = exTypes.GetValueOrDefault(k) + 1;
                }
            };
            int notes = 0;
            var noteTypes = new Dictionary<string, int>();
            {
#pragma warning disable CS0618
                var cfg0 = new ACadSharp.IO.DwgReaderConfiguration { KeepUnknownEntities = true, Failsafe = true, IgnoreProxyGraphics = false };
#pragma warning restore CS0618
                using var ms0 = new MemoryStream(bytes, false);
                var sw0 = Stopwatch.StartNew();
                ACadSharp.IO.DwgReader.Read(ms0, cfg0, (s, a) =>
                {
                    notes++;
                    string k = a.NotificationType + " " + (a.Message.Length > 50 ? a.Message.Substring(0, 50) : a.Message);
                    k = System.Text.RegularExpressions.Regex.Replace(k, "[0-9A-F]{3,}", "#");
                    noteTypes[k] = noteTypes.GetValueOrDefault(k) + 1;
                });
                Console.WriteLine($"预热读取 {sw0.Elapsed.TotalMilliseconds:F0} ms，异常 {exCount} 次，通知 {notes} 条");
                foreach (var kv in exTypes.OrderByDescending(k => k.Value).Take(8)) Console.WriteLine($"  异常 {kv.Value,6}  {kv.Key}");
                foreach (var kv in noteTypes.OrderByDescending(k => k.Value).Take(8)) Console.WriteLine($"  通知 {kv.Value,6}  {kv.Key}");
            }
            for (int round = 0; round < 3; round++)
            {
                foreach (bool fast in new[] { false, true })
                {
                    var sw = Stopwatch.StartNew();
                    var cfg = DrawingLoader.CreateDwgConfig();
                    cfg.SkipExtendedData = fast;
                    cfg.SkipUnknownNonGraphicalObjects = fast;
                    using var ms = new MemoryStream(bytes, false);
                    var doc = ACadSharp.IO.DwgReader.Read(ms, cfg, null);
                    Console.WriteLine($"第{round + 1}轮 跳过扩展数据={fast}: {sw.Elapsed.TotalMilliseconds:F0} ms, 实体 {doc.ModelSpace.Entities.Count}, GC0={GC.CollectionCount(0)} GC2={GC.CollectionCount(2)}");
                }
            }
            return 0;
        }

        /// <summary>汇总 speedscope 采样文件：按函数统计自身耗时和含子调用耗时</summary>
        private static int Speedscope(string file, string threadFilter)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(file));
            var frames = doc.RootElement.GetProperty("shared").GetProperty("frames").EnumerateArray().Select(f => f.GetProperty("name").GetString()).ToArray();
            var self = new double[frames.Length];
            var total = new double[frames.Length];
            foreach (var prof in doc.RootElement.GetProperty("profiles").EnumerateArray())
            {
                string name = prof.TryGetProperty("name", out var n) ? n.GetString() : "";
                if (threadFilter != null && !name.Contains(threadFilter)) continue;
                if (prof.GetProperty("type").GetString() != "evented") continue;
                var stack = new List<int>();
                var counts = new Dictionary<int, int>();
                double last = 0;
                foreach (var ev in prof.GetProperty("events").EnumerateArray())
                {
                    double at = ev.GetProperty("at").GetDouble();
                    double dt = at - last;
                    if (stack.Count > 0 && dt > 0)
                    {
                        self[stack[stack.Count - 1]] += dt;
                        foreach (var f in counts.Keys) total[f] += dt;
                    }
                    last = at;
                    int fr = ev.GetProperty("frame").GetInt32();
                    if (ev.GetProperty("type").GetString() == "O")
                    {
                        stack.Add(fr);
                        counts[fr] = counts.GetValueOrDefault(fr) + 1;
                    }
                    else if (stack.Count > 0)
                    {
                        int top = stack[stack.Count - 1];
                        stack.RemoveAt(stack.Count - 1);
                        if (--counts[top] == 0) counts.Remove(top);
                    }
                }
            }
            double sum = self.Sum();
            Console.WriteLine($"总采样时间 {sum:F0} ms");
            Console.WriteLine("== 自身耗时 Top 35");
            foreach (var i in Enumerable.Range(0, frames.Length).OrderByDescending(i => self[i]).Take(35))
            {
                Console.WriteLine($"{self[i],8:F0} {self[i] / sum * 100,5:F1}%  {Trim(frames[i])}");
            }
            Console.WriteLine("== 含子调用耗时 Top 40（ACadSharp / CadViewer）");
            foreach (var i in Enumerable.Range(0, frames.Length).Where(i => frames[i].Contains("ACadSharp") || frames[i].Contains("CadViewer") || frames[i].Contains("CSUtilities") || frames[i].Contains("CSMath"))
                         .OrderByDescending(i => total[i]).Take(40))
            {
                Console.WriteLine($"{total[i],8:F0} {total[i] / sum * 100,5:F1}%  {Trim(frames[i])}");
            }
            return 0;
        }

        private static string Trim(string s) => s.Length > 150 ? s.Substring(0, 150) : s;

        private static int TextInfo(string file)
        {
            var doc = DrawingLoader.ReadDocument(file);
            int n = 0;
            foreach (var e in doc.ModelSpace.Entities)
            {
                if (e is ACadSharp.Entities.TextEntity t && n < 8)
                {
                    Console.WriteLine($"TEXT '{t.Value}' h={t.Height} wf={t.WidthFactor} rot={t.Rotation:F3} ins={t.InsertPoint} al={t.AlignmentPoint} ha={t.HorizontalAlignment} va={t.VerticalAlignment} style={t.Style?.Name} font={t.Style?.Filename}|{t.Style?.BigFontFilename}");
                    n++;
                }
            }
            n = 0;
            foreach (var e in doc.ModelSpace.Entities)
            {
                if (e is ACadSharp.Entities.MText t && n < 5)
                {
                    Console.WriteLine($"MTEXT '{t.Value}' h={t.Height} w={t.RectangleWidth} ins={t.InsertPoint} dir={t.AlignmentPoint} att={t.AttachmentPoint} style={t.Style?.Name}");
                    n++;
                }
            }
            return 0;
        }

        private static void PrintScene(DrawingScene scene)
        {
            foreach (var s in scene.Spaces)
            {
                Console.WriteLine($"  空间[{s.Name}] 线顶点 {s.Lines.VertexCount:N0} 三角顶点 {s.Triangles.VertexCount:N0} 点 {s.Points.VertexCount:N0} 范围 {s.Extents} 视口 {s.Viewports.Count} 捕捉线段 {s.Snap?.SegmentCount:N0}");
            }
            if (scene.UnsupportedObjects.Count > 0)
            {
                Console.WriteLine("  未显示对象: " + string.Join(", ", scene.UnsupportedObjects.OrderByDescending(k => k.Value).Take(12).Select(k => $"{k.Key}×{k.Value}")));
            }
            if (scene.MissingFonts.Count > 0)
            {
                Console.WriteLine("  缺失字体: " + string.Join(", ", scene.MissingFonts.Select(k => $"{k.Key}→{k.Value}")));
            }
            if (scene.MissingXrefs.Count > 0)
            {
                Console.WriteLine("  缺失参照: " + string.Join(", ", scene.MissingXrefs));
            }
            Console.WriteLine("  构建耗时: " + string.Join(", ", scene.BuildProfile.OrderByDescending(k => k.Value).Take(8).Select(k => $"{k.Key} {k.Value:F0}ms")));
        }

        private static int Bench(string[] dirs)
        {
            var files = dirs.Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories))
                .Where(f => f.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var times = new List<(string f, double read, double build, long size)>();
            var failures = new List<string>();
            var unsupported = new Dictionary<string, (int count, int files)>();
            var fonts = new Dictionary<string, string>();
            int xrefMissing = 0;
            foreach (var f in files)
            {
                try
                {
                    var scene = DrawingLoader.Load(f);
                    times.Add((f, scene.ReadMilliseconds, scene.BuildMilliseconds, new FileInfo(f).Length));
                    foreach (var kv in scene.UnsupportedObjects)
                    {
                        var cur = unsupported.GetValueOrDefault(kv.Key);
                        unsupported[kv.Key] = (cur.count + kv.Value, cur.files + 1);
                    }
                    foreach (var kv in scene.MissingFonts) fonts.TryAdd(kv.Key, kv.Value);
                    xrefMissing += scene.MissingXrefs.Count;
                }
                catch (Exception ex)
                {
                    failures.Add($"{Path.GetFileName(f)}: {ex.GetType().Name} {ex.Message}");
                }
            }
            Console.WriteLine($"文件 {files.Count}，失败 {failures.Count}");
            if (times.Count > 0)
            {
                Console.WriteLine($"平均 读取 {times.Average(t => t.read):F0} ms + 构建 {times.Average(t => t.build):F0} ms；最大合计 {times.Max(t => t.read + t.build):F0} ms");
                foreach (var t in times.OrderByDescending(t => t.read + t.build).Take(6))
                {
                    Console.WriteLine($"  {t.read,6:F0} + {t.build,6:F0} ms  {t.size / 1024,7:N0} KB  {Path.GetFileName(t.f)}");
                }
            }
            Console.WriteLine("未显示对象（数量/文件数）: " + string.Join(", ", unsupported.OrderByDescending(k => k.Value.count).Take(25).Select(k => $"{k.Key} {k.Value.count}/{k.Value.files}")));
            Console.WriteLine("缺失字体: " + string.Join(", ", fonts.Select(k => $"{k.Key}→{k.Value}")));
            Console.WriteLine($"缺失外部参照次数: {xrefMissing}");
            foreach (var x in failures.Take(20)) Console.WriteLine("  失败 " + x);
            return 0;
        }
    }
}
