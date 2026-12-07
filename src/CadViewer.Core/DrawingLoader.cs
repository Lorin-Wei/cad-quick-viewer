using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using ACadSharp;
using ACadSharp.IO;
using CadViewer.Core.Scene;

namespace CadViewer.Core
{
    /// <summary>读取 DWG/DXF 并生成场景</summary>
    public static class DrawingLoader
    {
        /// <summary>读取 CAD 文档（保留代理图形和未知实体）</summary>
        public static CadDocument ReadDocument(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            // 先读入内存再解析，避免网盘同步目录上的小块随机读
            byte[] bytes = File.ReadAllBytes(path);
            using var ms = new MemoryStream(bytes, writable: false);
            if (ext == ".dxf")
            {
#pragma warning disable CS0618
                var cfg = new DxfReaderConfiguration { KeepUnknownEntities = true, Failsafe = true, IgnoreProxyGraphics = false };
#pragma warning restore CS0618
                return DxfReader.Read(ms, cfg, null);
            }
            return DwgReader.Read(ms, CreateDwgConfig(), null);
        }

        /// <summary>
        /// 看图用的 DWG 读取配置：保留代理图形和未知实体（天正等），跳过扩展数据和未识别的非图形对象以加快读取。
        /// </summary>
        public static DwgReaderConfiguration CreateDwgConfig()
        {
#pragma warning disable CS0618
            return new DwgReaderConfiguration
            {
                KeepUnknownEntities = true,
                Failsafe = true,
                IgnoreProxyGraphics = false,
                SkipExtendedData = true,
                SkipUnknownNonGraphicalObjects = true,
            };
#pragma warning restore CS0618
        }

        /// <summary>读取并构建场景</summary>
        public static DrawingScene Load(string path, SceneBuildOptions options = null)
        {
            var sw = Stopwatch.StartNew();
            var doc = ReadDocument(path);
            double readMs = sw.Elapsed.TotalMilliseconds;
            return Build(doc, path, options, readMs);
        }

        /// <summary>图纸是否引用了外部参照</summary>
        public static bool HasXrefs(CadDocument doc)
        {
            try
            {
                foreach (var br in doc.BlockRecords)
                {
                    if (br.Flags.HasFlag(ACadSharp.Blocks.BlockTypeFlags.XRef) || br.Flags.HasFlag(ACadSharp.Blocks.BlockTypeFlags.XRefOverlay)) return true;
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        /// <summary>开始在后台并行读取外部参照，返回供构建使用的读取委托</summary>
        public static Func<string, CadDocument> PrefetchXrefs(CadDocument doc, string path)
        {
            var options = new SceneBuildOptions();
            Prepare(doc, path, options);
            return options.XrefReader;
        }

        /// <summary>由已读取的文档构建场景</summary>
        public static DrawingScene Build(CadDocument doc, string path, SceneBuildOptions options, double readMs)
        {
            options ??= new SceneBuildOptions();
            Prepare(doc, path, options);
            var builder = new SceneBuilder(doc, path, options);
            var scene = builder.Build();
            scene.ReadMilliseconds = readMs;
            return scene;
        }

        private static void Prepare(CadDocument doc, string path, SceneBuildOptions options)
        {
            if (options.XrefReader == null && options.LoadXrefs)
            {
                // 外部参照在后台并行读取，主图构建同时进行，用到时再等待
                var tasks = new ConcurrentDictionary<string, Lazy<System.Threading.Tasks.Task<CadDocument>>>(StringComparer.OrdinalIgnoreCase);
                Lazy<System.Threading.Tasks.Task<CadDocument>> Start(string p) =>
                    tasks.GetOrAdd(Path.GetFullPath(p), q => new Lazy<System.Threading.Tasks.Task<CadDocument>>(() => System.Threading.Tasks.Task.Run(() => ReadDocument(q))));
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                try
                {
                    foreach (var br in doc.BlockRecords)
                    {
                        bool isXref;
                        try { isXref = br.Flags.HasFlag(ACadSharp.Blocks.BlockTypeFlags.XRef) || br.Flags.HasFlag(ACadSharp.Blocks.BlockTypeFlags.XRefOverlay); }
                        catch (Exception) { continue; }
                        string xp = br.BlockEntity?.XRefPath;
                        if (!isXref || string.IsNullOrWhiteSpace(xp)) continue;
                        string resolved = SceneBuilder.ResolveXrefPath(xp, dir);
                        if (resolved != null && !string.Equals(Path.GetFullPath(resolved), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                        {
                            _ = Start(resolved).Value;
                        }
                    }
                }
                catch (Exception)
                {
                }
                options.XrefReader = p => Start(p).Value.GetAwaiter().GetResult();
            }
        }

        /// <summary>读取 DWG 文件版本号（AC1018 等），无效返回 null</summary>
        public static string PeekVersion(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                var b = new byte[6];
                if (fs.Read(b, 0, 6) != 6) return null;
                return System.Text.Encoding.ASCII.GetString(b);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
