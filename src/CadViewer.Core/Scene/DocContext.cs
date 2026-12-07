using System;
using System.Collections.Generic;
using ACadSharp;
using ACadSharp.Tables;
using CadViewer.Core.Text;

namespace CadViewer.Core.Scene
{
    /// <summary>
    /// 一个 CAD 文档（主图或外部参照）在场景中的映射：图层索引、颜色、线型、文字样式字体。
    /// </summary>
    internal sealed class DocContext
    {
        public CadDocument Doc;
        public string Directory;
        public string XrefPrefix; // 外部参照图层前缀，主图为 null
        public double LtScale = 1;
        public int PdMode;
        public double PdSize;
        public bool FillMode = true;

        private readonly Dictionary<string, int> _layerMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public readonly List<Layer> LayerTable = new List<Layer>();
        private readonly Dictionary<string, StyleFonts> _styleFonts = new Dictionary<string, StyleFonts>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(ulong, long), LinePattern> _patterns = new Dictionary<(ulong, long), LinePattern>();

        public int Layer0 = 0;

        public bool TryGetLayer(string name, out int idx) => _layerMap.TryGetValue(name ?? "0", out idx);

        public void MapLayer(string name, int idx) => _layerMap[name] = idx;

        public StyleFonts Fonts(TextStyle style, FontManager fm, Dictionary<string, string> missing)
        {
            string name = style?.Name ?? "Standard";
            if (_styleFonts.TryGetValue(name, out var sf)) return sf;
            string file = style?.Filename;
            string big = style?.BigFontFilename;
            sf = fm.Resolve(file, big, Directory);
            if (sf.Substitution != null && !string.IsNullOrWhiteSpace(file) && missing != null)
            {
                lock (missing) missing.TryAdd(file, sf.Substitution);
            }
            if (!string.IsNullOrWhiteSpace(big) && sf.Big == null && missing != null)
            {
                lock (missing) missing.TryAdd(big, fm.CjkFallback?.Name ?? "-");
            }
            _styleFonts[name] = sf;
            return sf;
        }

        public LinePattern Pattern(LineType lt, double scale)
        {
            if (lt == null) return null;
            string n = lt.Name ?? string.Empty;
            if (n.Equals("Continuous", StringComparison.OrdinalIgnoreCase) || n.Equals("ByLayer", StringComparison.OrdinalIgnoreCase) ||
                n.Equals("ByBlock", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            long sk = BitConverter.DoubleToInt64Bits(Math.Round(scale, 9));
            var key = (lt.Handle, sk);
            if (_patterns.TryGetValue(key, out var p)) return p;
            p = LinePattern.Create(lt, scale);
            _patterns[key] = p;
            return p;
        }
    }
}
