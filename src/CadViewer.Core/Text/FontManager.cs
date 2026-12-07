using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace CadViewer.Core.Text
{
    /// <summary>某个文字样式解析后的字体组合</summary>
    public sealed class StyleFonts
    {
        public ICadFont Main;
        public ShxFont Big;
        /// <summary>主字体缺失时实际使用的替换说明（为空表示未替换）</summary>
        public string Substitution;
    }

    /// <summary>
    /// 字体管理：在本机已安装的 CAD 软件字体目录和 Windows 字体目录中查找 SHX / TTF，
    /// 缺失时按常见习惯替换（英文 simplex/txt，中文大字体 gbcbig/hztxt，TrueType 宋体）。
    /// </summary>
    public sealed class FontManager
    {
        public static FontManager Default { get; } = new FontManager();

        private readonly object _indexLock = new object();
        private Dictionary<string, string> _fileIndex;
        private readonly List<string> _extraDirs = new List<string>();
        private readonly ConcurrentDictionary<string, ShxFont> _shx = new ConcurrentDictionary<string, ShxFont>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, TrueTypeFont> _ttf = new ConcurrentDictionary<string, TrueTypeFont>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, StyleFonts> _styles = new ConcurrentDictionary<string, StyleFonts>(StringComparer.OrdinalIgnoreCase);
        private static readonly Encoding Gbk;

        static FontManager()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Gbk = Encoding.GetEncoding(936);
        }

        /// <summary>首选的英文替换字体</summary>
        public string FallbackShx { get; set; } = "simplex.shx";

        /// <summary>首选的中文大字体替换</summary>
        public string FallbackBigFont { get; set; } = "gbcbig.shx";

        /// <summary>TrueType 替换家族</summary>
        public string FallbackTrueType { get; set; } = "SimSun";

        public IReadOnlyList<string> SearchDirectories { get; private set; } = Array.Empty<string>();

        /// <summary>添加额外字体目录（例如程序自带 Fonts 目录或用户设置）</summary>
        public void AddDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            lock (_indexLock)
            {
                if (!_extraDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                {
                    _extraDirs.Add(dir);
                    _fileIndex = null;
                }
            }
        }

        private Dictionary<string, string> Index
        {
            get
            {
                var idx = _fileIndex;
                if (idx != null) return idx;
                lock (_indexLock)
                {
                    if (_fileIndex != null) return _fileIndex;
                    var dirs = new List<string>(_extraDirs);
                    dirs.AddRange(DetectFontDirectories());
                    string win = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                    if (Directory.Exists(win)) dirs.Add(win);
                    string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
                    if (Directory.Exists(local)) dirs.Add(local);
                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var used = new List<string>();
                    foreach (var d in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        try
                        {
                            foreach (var f in Directory.EnumerateFiles(d))
                            {
                                string ext = Path.GetExtension(f).ToLowerInvariant();
                                if (ext != ".shx" && ext != ".ttf" && ext != ".ttc" && ext != ".otf") continue;
                                string name = Path.GetFileName(f);
                                map.TryAdd(name, f);
                            }
                            used.Add(d);
                        }
                        catch (Exception)
                        {
                            // 目录不可访问
                        }
                    }
                    SearchDirectories = used;
                    _fileIndex = map;
                    return map;
                }
            }
        }

        /// <summary>自动发现本机 CAD 软件的字体目录</summary>
        public static IEnumerable<string> DetectFontDirectories()
        {
            var result = new List<string>();
            string appFonts = Path.Combine(AppContext.BaseDirectory, "Fonts");
            if (Directory.Exists(appFonts)) result.Add(appFonts);

            var roots = new List<string>();
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed) continue;
                string r = drive.RootDirectory.FullName;
                roots.Add(Path.Combine(r, "Program Files"));
                roots.Add(Path.Combine(r, "Program Files (x86)"));
                roots.Add(r);
            }
            string[] keys = { "autocad", "autodesk", "tarch", "tangent", "天正", "浩辰", "gstarcad", "zwcad", "中望", "cadreader", "cad" };
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                IEnumerable<string> subs;
                try { subs = Directory.EnumerateDirectories(root).ToList(); }
                catch (Exception) { continue; }
                foreach (var sub in subs)
                {
                    string n = Path.GetFileName(sub).ToLowerInvariant();
                    if (!keys.Any(k => n.Contains(k))) continue;
                    CollectFontDirs(sub, 0, result);
                }
            }
            return result;
        }

        private static void CollectFontDirs(string dir, int depth, List<string> result)
        {
            if (depth > 2) return;
            try
            {
                string n = Path.GetFileName(dir).ToLowerInvariant();
                if ((n == "fonts" || n == "sys" || n == "font") && Directory.EnumerateFiles(dir, "*.shx").Any())
                {
                    result.Add(dir);
                }
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    CollectFontDirs(sub, depth + 1, result);
                }
            }
            catch (Exception)
            {
            }
        }

        private string FindFile(string name, string drawingDir)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            name = name.Trim();
            if (Path.IsPathRooted(name) && File.Exists(name)) return name;
            string file = Path.GetFileName(name);
            if (!string.IsNullOrEmpty(drawingDir))
            {
                string p = Path.Combine(drawingDir, file);
                if (File.Exists(p)) return p;
            }
            return Index.TryGetValue(file, out var path) ? path : null;
        }

        /// <summary>
        /// 字体名的常见变体：去掉竖排前缀 @、各种 0/!/~/_ 前缀，去掉 "_4" 之类的副本后缀。
        /// </summary>
        private static IEnumerable<string> NameVariants(string file)
        {
            yield return file;
            string ext = Path.GetExtension(file);
            string stem = Path.GetFileNameWithoutExtension(file);
            string trimmed = stem.TrimStart('@', '!', '~', '_', '0', '.', '#', '$');
            if (trimmed.Length > 0 && trimmed != stem) yield return trimmed + ext;
            int us = trimmed.LastIndexOf('_');
            if (us > 0 && us < trimmed.Length - 1 && trimmed.Substring(us + 1).All(char.IsDigit))
            {
                yield return trimmed.Substring(0, us) + ext;
            }
        }

        private string FindWithVariants(string file, string drawingDir)
        {
            foreach (var v in NameVariants(file))
            {
                string p = FindFile(v, drawingDir);
                if (p != null) return p;
            }
            return null;
        }

        public ShxFont GetShx(string name, string drawingDir = null)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string n = name.Trim();
            if (!n.EndsWith(".shx", StringComparison.OrdinalIgnoreCase)) n += ".shx";
            string path = FindWithVariants(n, drawingDir);
            if (path == null) return null;
            return _shx.GetOrAdd(path, p =>
            {
                try { return ShxFont.Load(p); }
                catch (Exception) { return null; }
            });
        }

        public TrueTypeFont GetTrueType(string fileOrFamily, string drawingDir = null)
        {
            if (string.IsNullOrWhiteSpace(fileOrFamily)) return null;
            string key = fileOrFamily.Trim();
            return _ttf.GetOrAdd(key, k =>
            {
                string ext = Path.GetExtension(k).ToLowerInvariant();
                if (ext == ".ttf" || ext == ".ttc" || ext == ".otf")
                {
                    string path = FindWithVariants(Path.GetFileName(k), drawingDir);
                    if (path == null)
                    {
                        // 常见别名：simsun.ttf → simsun.ttc
                        foreach (var v in NameVariants(Path.GetFileName(k)))
                        {
                            string alt = Path.ChangeExtension(v, ext == ".ttf" ? ".ttc" : ".ttf");
                            path = FindFile(alt, drawingDir);
                            if (path != null) break;
                        }
                    }
                    if (path != null)
                    {
                        var f = TrueTypeFont.FromFile(path);
                        if (f != null) return f;
                    }
                    foreach (var v in NameVariants(Path.GetFileNameWithoutExtension(k)))
                    {
                        var byFamily = TrueTypeFont.FromFamily(KnownFamily(v));
                        if (byFamily != null && byFamily.HasGlyph('A')) return byFamily;
                    }
                    return null;
                }
                return TrueTypeFont.FromFamily(KnownFamily(k));
            });
        }

        private static string KnownFamily(string baseName)
        {
            switch (baseName.ToLowerInvariant())
            {
                case "simsun":
                case "宋体":
                case "新宋体":
                case "nsimsun":
                    return "SimSun";
                case "simhei":
                case "黑体":
                    return "SimHei";
                case "simfang":
                case "仿宋":
                case "仿宋_gb2312":
                    return "FangSong";
                case "simkai":
                case "楷体":
                case "楷体_gb2312":
                    return "KaiTi";
                case "msyh":
                case "微软雅黑":
                    return "Microsoft YaHei";
                case "simyou":
                case "幼圆":
                    return "YouYuan";
                case "arial":
                    return "Arial";
                case "times":
                case "timesnewroman":
                    return "Times New Roman";
                default:
                    return baseName;
            }
        }

        /// <summary>解析文字样式的字体（结果缓存）</summary>
        public StyleFonts Resolve(string fileName, string bigFontName, string drawingDir)
        {
            string key = (fileName ?? "") + "|" + (bigFontName ?? "") + "|" + (drawingDir ?? "");
            return _styles.GetOrAdd(key, _ => ResolveCore(fileName, bigFontName, drawingDir));
        }

        private StyleFonts ResolveCore(string fileName, string bigFontName, string drawingDir)
        {
            var sf = new StyleFonts();
            string fn = (fileName ?? "").Trim();
            string ext = Path.GetExtension(fn).ToLowerInvariant();
            if (ext == ".ttf" || ext == ".ttc" || ext == ".otf")
            {
                sf.Main = GetTrueType(fn, drawingDir);
                if (sf.Main == null)
                {
                    // TrueType 缺失用宋体替换，保持中文字形风格
                    sf.Main = TrueTypeFallback;
                    sf.Substitution = sf.Main?.Name;
                }
            }
            else if (fn.Length > 0)
            {
                sf.Main = GetShx(fn, drawingDir);
                if (sf.Main == null && ext != ".shx")
                {
                    // 可能是 TrueType 家族名（如"宋体"）
                    var tt = GetTrueType(fn, drawingDir);
                    if (tt != null && tt.HasGlyph('A')) sf.Main = tt;
                }
            }
            if (sf.Main == null)
            {
                sf.Main = GetShx(FallbackShx, drawingDir) ?? GetShx("txt.shx", drawingDir) ?? (ICadFont)GetTrueType(FallbackTrueType);
                sf.Substitution = sf.Main?.Name;
            }

            if (!string.IsNullOrWhiteSpace(bigFontName))
            {
                sf.Big = GetShx(bigFontName, drawingDir);
                if (sf.Big != null && sf.Big.Type != ShxType.BigFont) sf.Big = null;
            }
            return sf;
        }

        private ShxFont _cjkFallback;
        private bool _cjkFallbackResolved;

        /// <summary>中文替换大字体</summary>
        public ShxFont CjkFallback
        {
            get
            {
                if (!_cjkFallbackResolved)
                {
                    _cjkFallback = GetShx(FallbackBigFont) ?? GetShx("hztxt.shx") ?? GetShx("gbcbig0.shx");
                    _cjkFallbackResolved = true;
                }
                return _cjkFallback;
            }
        }

        private TrueTypeFont _ttFallback;

        public TrueTypeFont TrueTypeFallback => _ttFallback ??= GetTrueType(FallbackTrueType) ?? GetTrueType("Microsoft YaHei");

        /// <summary>把 Unicode 字符转成 GBK 双字节码（大字体用），失败返回 0</summary>
        public static int ToDbcs(int code)
        {
            if (code < 0x80 || code > 0xFFFF) return 0;
            Span<char> c = stackalloc char[1];
            c[0] = (char)code;
            Span<byte> b = stackalloc byte[4];
            int n;
            try { n = Gbk.GetBytes(c, b); }
            catch (Exception) { return 0; }
            if (n == 2) return (b[0] << 8) | b[1];
            return 0;
        }

        /// <summary>按 AutoCAD 习惯查找字符：主字体 → 大字体 → 中文替换 → TrueType 替换</summary>
        public Glyph GetGlyph(StyleFonts sf, int code, out double scaleY)
        {
            scaleY = 1;
            Glyph g = TryFont(sf.Main, code);
            if (g != null) return g;

            if (code >= 0x80)
            {
                int dbcs = ToDbcs(code);
                if (dbcs != 0)
                {
                    if (sf.Big != null && (g = sf.Big.GetGlyph(dbcs)) != null) return g;
                    var cjk = CjkFallback;
                    if (cjk != null && (g = cjk.GetGlyph(dbcs)) != null) return g;
                }
            }

            var tt = TrueTypeFallback;
            if (tt != null && !ReferenceEquals(tt, sf.Main) && (g = tt.GetGlyph(code)) != null) return g;
            return null;
        }

        private static Glyph TryFont(ICadFont f, int code)
        {
            if (f == null) return null;
            Glyph g = f.GetGlyph(code);
            if (g != null) return g;
            if (f is ShxFont shx && shx.Type != ShxType.BigFont)
            {
                // 特殊符号：°、±、直径
                switch (code)
                {
                    case 0x00B0: return shx.GetGlyph(127) ?? shx.GetGlyph(0x2218);
                    case 0x00B1: return shx.GetGlyph(128);
                    case 0x2205:
                    case 0x2300:
                    case 0x00D8:
                    case 0x00F8:
                        return shx.GetGlyph(129) ?? shx.GetGlyph(0x2205) ?? shx.GetGlyph(0x2300) ?? shx.GetGlyph(0x00D8);
                }
            }
            else if (f is TrueTypeFont tt)
            {
                if (code == 0x2205) return tt.GetGlyph(0x00D8) ?? tt.GetGlyph(0x2300);
            }
            return null;
        }
    }
}
