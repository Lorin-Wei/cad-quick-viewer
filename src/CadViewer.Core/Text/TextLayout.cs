using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using CadViewer.Core.Geometry;

namespace CadViewer.Core.Text
{
    /// <summary>排好版的一个字形（局部坐标，基线 y=0）</summary>
    public struct PlacedGlyph
    {
        public Glyph Glyph;
        public double X, Y;
        /// <summary>字形单位 → 局部单位的缩放（x 已含宽度因子）</summary>
        public double Sx, Sy;
        /// <summary>倾斜：x += y * Shear</summary>
        public double Shear;
        /// <summary>0 表示使用实体颜色，否则为 ACI 颜色号（1..255）或 RGB（高位 1）</summary>
        public int ColorOverride;
    }

    public sealed class TextLayoutResult
    {
        public readonly List<PlacedGlyph> Glyphs = new List<PlacedGlyph>();
        /// <summary>装饰线（下划线、上划线、分数线），局部坐标</summary>
        public readonly List<(Vec2 a, Vec2 b, int color)> Lines = new List<(Vec2, Vec2, int)>();
        public double Width;
        public double Height;
        public Box2 Bounds = Box2.Empty;
    }

    /// <summary>
    /// 单行文字（TEXT/ATTRIB）与多行文字（MTEXT）的排版。
    /// 处理 %%c/%%d/%%p/%%nnn、\U+XXXX、MTEXT 格式码、自动换行和对齐。
    /// </summary>
    public sealed class TextLayout
    {
        private readonly FontManager _fm;

        public TextLayout(FontManager fm)
        {
            _fm = fm;
        }

        private struct CharItem
        {
            public int Code;
            public bool Underline, Overline, Strike;
        }

        /// <summary>解析单行文字控制码</summary>
        private static List<CharItem> ParseSingleLine(string s)
        {
            var list = new List<CharItem>(s.Length);
            bool ul = false, ol = false, st = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '%' && i + 2 < s.Length && s[i + 1] == '%')
                {
                    char k = char.ToLowerInvariant(s[i + 2]);
                    int code = -1;
                    switch (k)
                    {
                        case 'c': code = 0x2205; break;
                        case 'd': code = 0x00B0; break;
                        case 'p': code = 0x00B1; break;
                        case '%': code = '%'; break;
                        case 'u': ul = !ul; i += 2; continue;
                        case 'o': ol = !ol; i += 2; continue;
                        case 'k': st = !st; i += 2; continue;
                    }
                    if (code >= 0)
                    {
                        list.Add(new CharItem { Code = code, Underline = ul, Overline = ol, Strike = st });
                        i += 2;
                        continue;
                    }
                    if (char.IsDigit(s[i + 2]))
                    {
                        int j = i + 2, v = 0, n = 0;
                        while (j < s.Length && n < 3 && char.IsDigit(s[j]))
                        {
                            v = v * 10 + (s[j] - '0');
                            j++;
                            n++;
                        }
                        list.Add(new CharItem { Code = v, Underline = ul, Overline = ol, Strike = st });
                        i = j - 1;
                        continue;
                    }
                }
                if (c == '\\' && i + 6 < s.Length + 1 && TryUnicodeEscape(s, i, out int uc, out int len))
                {
                    list.Add(new CharItem { Code = uc, Underline = ul, Overline = ol, Strike = st });
                    i += len - 1;
                    continue;
                }
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    list.Add(new CharItem { Code = char.ConvertToUtf32(c, s[i + 1]), Underline = ul, Overline = ol, Strike = st });
                    i++;
                    continue;
                }
                list.Add(new CharItem { Code = c, Underline = ul, Overline = ol, Strike = st });
            }
            return list;
        }

        /// <summary>\U+XXXX 或 \M+NXXXX</summary>
        private static bool TryUnicodeEscape(string s, int i, out int code, out int len)
        {
            code = 0;
            len = 0;
            if (i + 6 < s.Length + 1 && i + 2 < s.Length && (s[i + 1] == 'U' || s[i + 1] == 'u') && s[i + 2] == '+')
            {
                if (i + 7 <= s.Length && int.TryParse(s.AsSpan(i + 3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                {
                    len = 7;
                    return true;
                }
            }
            if (i + 8 <= s.Length && (s[i + 1] == 'M' || s[i + 1] == 'm') && s[i + 2] == '+')
            {
                if (int.TryParse(s.AsSpan(i + 4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int mb))
                {
                    int cp = s[i + 3] switch { '1' => 932, '2' => 950, '3' => 949, '4' => 1361, '5' => 936, _ => 936 };
                    try
                    {
                        var enc = Encoding.GetEncoding(cp);
                        string str = enc.GetString(new[] { (byte)(mb >> 8), (byte)(mb & 0xFF) });
                        if (str.Length > 0)
                        {
                            code = str[0];
                            len = 8;
                            return true;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return false;
        }

        /// <summary>单行文字转纯文本（查找文字用）</summary>
        public static string PlainText(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length);
            foreach (var ch in ParseSingleLine(s))
            {
                if (ch.Code > 0xFFFF) sb.Append(char.ConvertFromUtf32(ch.Code));
                else if (ch.Code >= 32) sb.Append((char)ch.Code);
            }
            return sb.ToString();
        }

        /// <summary>多行文字去掉格式码转纯文本</summary>
        public static string PlainMText(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '{' || c == '}') continue;
                if (c == '\\' && i + 1 < s.Length)
                {
                    char f = s[i + 1];
                    switch (f)
                    {
                        case 'P':
                        case 'N':
                        case 'X':
                            sb.Append(' ');
                            i++;
                            continue;
                        case '~':
                            sb.Append(' ');
                            i++;
                            continue;
                        case '\\':
                        case '{':
                        case '}':
                            sb.Append(f);
                            i++;
                            continue;
                        case 'L':
                        case 'l':
                        case 'O':
                        case 'o':
                        case 'K':
                        case 'k':
                            i++;
                            continue;
                        case 'U':
                        case 'u':
                        case 'M':
                        case 'm':
                            if (TryUnicodeEscape(s, i, out int uc, out int len))
                            {
                                sb.Append((char)uc);
                                i += len - 1;
                            }
                            else
                            {
                                i++;
                            }
                            continue;
                        case 'S':
                            {
                                int end = FindArgEnd(s, i + 2);
                                int len2 = Math.Clamp(end - i - 2, 0, Math.Max(0, s.Length - i - 2));
                                sb.Append(s, i + 2, len2);
                                i = end;
                                continue;
                            }
                        default:
                            i = FindArgEnd(s, i + 2);
                            continue;
                    }
                }
                sb.Append(c);
            }
            return PlainText(sb.ToString());
        }

        private Glyph Lookup(StyleFonts sf, int code)
        {
            Glyph g = _fm.GetGlyph(sf, code, out _);
            if (g == null && code > 32)
            {
                g = _fm.GetGlyph(sf, '?', out _);
            }
            return g;
        }

        /// <summary>
        /// 单行文字排版。返回的局部坐标以插入基点为原点（未做对齐），Width 为总宽。
        /// </summary>
        public TextLayoutResult LayoutLine(string text, StyleFonts sf, double height, double widthFactor, double obliqueRad)
        {
            var r = new TextLayoutResult();
            if (string.IsNullOrEmpty(text) || height <= 0) return r;
            var chars = ParseSingleLine(text);
            double sx = height * (widthFactor > 0 ? widthFactor : 1);
            double shear = Math.Tan(obliqueRad);
            double x = 0;
            double ulStart = double.NaN, olStart = double.NaN;
            for (int i = 0; i < chars.Count; i++)
            {
                var ch = chars[i];
                Glyph g = ch.Code == ' ' ? (_fm.GetGlyph(sf, ' ', out _) ?? Glyph.Empty) : Lookup(sf, ch.Code);
                double adv = g == null ? 0.5 : g.Advance;
                if (g == null && ch.Code == ' ') adv = 0.5;
                if (ch.Underline && double.IsNaN(ulStart)) ulStart = x;
                if (ch.Overline && double.IsNaN(olStart)) olStart = x;
                if (g != null && (g.Segments.Length > 0 || g.Triangles.Length > 0))
                {
                    r.Glyphs.Add(new PlacedGlyph { Glyph = g, X = x, Y = 0, Sx = sx, Sy = height, Shear = shear });
                }
                x += adv * sx;
                bool nextUl = i + 1 < chars.Count && chars[i + 1].Underline;
                bool nextOl = i + 1 < chars.Count && chars[i + 1].Overline;
                if (ch.Underline && !nextUl)
                {
                    r.Lines.Add((new Vec2(ulStart, -0.2 * height), new Vec2(x, -0.2 * height), 0));
                    ulStart = double.NaN;
                }
                if (ch.Overline && !nextOl)
                {
                    r.Lines.Add((new Vec2(olStart, 1.2 * height), new Vec2(x, 1.2 * height), 0));
                    olStart = double.NaN;
                }
            }
            r.Width = x;
            r.Height = height;
            return r;
        }

        // ---------------------------- MTEXT ----------------------------

        private sealed class MState
        {
            public StyleFonts Fonts;
            public double Height;
            public double WidthFactor = 1;
            public double Oblique;
            public double Tracking = 1;
            public int Color;
            public bool Underline, Overline, Strike;

            public MState Clone() => (MState)MemberwiseClone();
        }

        private struct MItem
        {
            public int Code;          // 字符；-1 换段；-2 堆叠
            public MState State;
            public string StackTop, StackBottom;
            public char StackType;
        }

        public sealed class MTextParams
        {
            public string Value;
            public StyleFonts Fonts;
            public double Height;
            public double WidthFactor = 1;
            public double Oblique;
            public double RectWidth;
            public double LineSpacingFactor = 1;
            /// <summary>1..9：上左、上中、上右、中左……下右</summary>
            public int Attachment = 1;
            public string DrawingDir;
        }

        private List<MItem> ParseMText(MTextParams p)
        {
            var items = new List<MItem>();
            var stack = new Stack<MState>();
            var cur = new MState { Fonts = p.Fonts, Height = p.Height, WidthFactor = p.WidthFactor > 0 ? p.WidthFactor : 1, Oblique = p.Oblique };
            string s = p.Value ?? string.Empty;
            int i = 0;
            void Add(int code) => items.Add(new MItem { Code = code, State = cur });

            while (i < s.Length)
            {
                char c = s[i];
                if (c == '{')
                {
                    stack.Push(cur);
                    cur = cur.Clone();
                    i++;
                    continue;
                }
                if (c == '}')
                {
                    if (stack.Count > 0) cur = stack.Pop();
                    i++;
                    continue;
                }
                if (c == '\r')
                {
                    i++;
                    continue;
                }
                if (c == '\n')
                {
                    Add(-1);
                    i++;
                    continue;
                }
                if (c == '%' && i + 2 < s.Length && s[i + 1] == '%')
                {
                    char k = char.ToLowerInvariant(s[i + 2]);
                    int code = k switch { 'c' => 0x2205, 'd' => 0x00B0, 'p' => 0x00B1, '%' => '%', _ => -1 };
                    if (code >= 0)
                    {
                        Add(code);
                        i += 3;
                        continue;
                    }
                    if (char.IsDigit(s[i + 2]))
                    {
                        int j = i + 2, v = 0, n = 0;
                        while (j < s.Length && n < 3 && char.IsDigit(s[j]))
                        {
                            v = v * 10 + (s[j] - '0');
                            j++;
                            n++;
                        }
                        Add(v);
                        i = j;
                        continue;
                    }
                }
                if (c != '\\' || i + 1 >= s.Length)
                {
                    if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                    {
                        Add(char.ConvertToUtf32(c, s[i + 1]));
                        i += 2;
                        continue;
                    }
                    Add(c);
                    i++;
                    continue;
                }

                char f = s[i + 1];
                switch (f)
                {
                    case 'P':
                        Add(-1);
                        i += 2;
                        break;
                    case 'N':
                    case 'X':
                        Add(-1);
                        i += 2;
                        break;
                    case '~':
                        Add(0xA0);
                        i += 2;
                        break;
                    case '\\':
                    case '{':
                    case '}':
                        Add(f);
                        i += 2;
                        break;
                    case 'L': cur = cur.Clone(); cur.Underline = true; i += 2; break;
                    case 'l': cur = cur.Clone(); cur.Underline = false; i += 2; break;
                    case 'O': cur = cur.Clone(); cur.Overline = true; i += 2; break;
                    case 'o': cur = cur.Clone(); cur.Overline = false; i += 2; break;
                    case 'K': cur = cur.Clone(); cur.Strike = true; i += 2; break;
                    case 'k': cur = cur.Clone(); cur.Strike = false; i += 2; break;
                    case 'U':
                    case 'u':
                    case 'M':
                    case 'm':
                        if (TryUnicodeEscape(s, i, out int uc, out int len))
                        {
                            Add(uc);
                            i += len;
                        }
                        else
                        {
                            i += 2;
                        }
                        break;
                    case 'S':
                        {
                            int end = FindArgEnd(s, i + 2);
                            string arg = s.Substring(i + 2, end - (i + 2));
                            int sep = arg.IndexOfAny(new[] { '^', '/', '#' });
                            var it = new MItem { Code = -2, State = cur };
                            if (sep >= 0)
                            {
                                it.StackTop = Unescape(arg.Substring(0, sep));
                                it.StackBottom = Unescape(arg.Substring(sep + 1));
                                it.StackType = arg[sep];
                            }
                            else
                            {
                                it.StackTop = Unescape(arg);
                                it.StackBottom = string.Empty;
                                it.StackType = '^';
                            }
                            items.Add(it);
                            i = Math.Min(s.Length, end + 1);
                            break;
                        }
                    default:
                        {
                            // 带参数的格式码，参数以 ';' 结束
                            int end = FindArgEnd(s, i + 2);
                            string arg = s.Substring(i + 2, Math.Max(0, end - (i + 2)));
                            ApplyCode(f, arg, ref cur, p);
                            i = Math.Min(s.Length, end + 1);
                            break;
                        }
                }
            }
            return items;
        }

        private static string Unescape(string s) => s.Replace("\\;", ";").Replace("\\^", "^").Replace("\\/", "/").Replace("\\#", "#");

        private static int FindArgEnd(string s, int start)
        {
            for (int j = start; j < s.Length; j++)
            {
                if (s[j] == '\\' && j + 1 < s.Length && s[j + 1] == ';')
                {
                    j++;
                    continue;
                }
                if (s[j] == ';') return j;
            }
            return s.Length;
        }

        private static bool TryNum(string a, out double v)
        {
            return double.TryParse(a.Trim().TrimEnd('x', 'X'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        private void ApplyCode(char f, string arg, ref MState cur, MTextParams p)
        {
            switch (f)
            {
                case 'H':
                    if (TryNum(arg, out double h) && h > 0)
                    {
                        cur = cur.Clone();
                        cur.Height = arg.TrimEnd().EndsWith("x", StringComparison.OrdinalIgnoreCase) ? cur.Height * h : h;
                    }
                    break;
                case 'W':
                    if (TryNum(arg, out double w) && w > 0)
                    {
                        cur = cur.Clone();
                        cur.WidthFactor = arg.TrimEnd().EndsWith("x", StringComparison.OrdinalIgnoreCase) ? cur.WidthFactor * w : w;
                    }
                    break;
                case 'Q':
                    if (TryNum(arg, out double q))
                    {
                        cur = cur.Clone();
                        cur.Oblique = q * Math.PI / 180;
                    }
                    break;
                case 'T':
                    if (TryNum(arg, out double t) && t > 0)
                    {
                        cur = cur.Clone();
                        cur.Tracking = t;
                    }
                    break;
                case 'C':
                    if (int.TryParse(arg.Trim(), out int ci))
                    {
                        cur = cur.Clone();
                        cur.Color = ci;
                    }
                    break;
                case 'c':
                    if (int.TryParse(arg.Trim(), out int rgb))
                    {
                        cur = cur.Clone();
                        cur.Color = unchecked((int)0x80000000 | (rgb & 0xFFFFFF));
                    }
                    break;
                case 'F':
                case 'f':
                    {
                        string name = arg;
                        int bar = name.IndexOf('|');
                        if (bar >= 0) name = name.Substring(0, bar);
                        name = name.Trim();
                        if (name.Length == 0) break;
                        cur = cur.Clone();
                        if (f == 'f' || name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase))
                        {
                            var tt = _fm.GetTrueType(name, p.DrawingDir);
                            if (tt != null) cur.Fonts = new StyleFonts { Main = tt, Big = p.Fonts.Big };
                        }
                        else
                        {
                            // \F 可能带大字体：\Fmain.shx,big.shx;
                            string big = null;
                            int comma = name.IndexOf(',');
                            if (comma >= 0)
                            {
                                big = name.Substring(comma + 1);
                                name = name.Substring(0, comma);
                            }
                            cur.Fonts = _fm.Resolve(name, big ?? (p.Fonts.Big?.Name), p.DrawingDir);
                        }
                        break;
                    }
                default:
                    // \A 对齐、\p 段落等暂不影响几何
                    break;
            }
        }

        private struct LineItem
        {
            public Glyph Glyph;
            public double Width;
            public MItem Item;
        }

        /// <summary>多行文字排版。局部坐标以插入点为原点，已按附着点对齐</summary>
        public TextLayoutResult LayoutMText(MTextParams p)
        {
            var r = new TextLayoutResult();
            if (string.IsNullOrEmpty(p.Value) || p.Height <= 0) return r;
            var items = ParseMText(p);

            // 按段落和宽度断行
            var lines = new List<List<LineItem>>();
            var cur = new List<LineItem>();
            double curW = 0;
            int lastBreak = -1;
            double limit = p.RectWidth > 0 ? p.RectWidth * 1.0001 : double.MaxValue;

            foreach (var it in items)
            {
                if (it.Code == -1)
                {
                    lines.Add(cur);
                    cur = new List<LineItem>();
                    curW = 0;
                    lastBreak = -1;
                    continue;
                }
                var li = new LineItem { Item = it };
                var st = it.State;
                double sx = st.Height * st.WidthFactor;
                if (it.Code == -2)
                {
                    li.Width = Math.Max(MeasureRaw(it.StackTop, st), MeasureRaw(it.StackBottom, st)) * 0.7;
                }
                else
                {
                    Glyph g = it.Code == ' ' || it.Code == 0xA0 ? (_fm.GetGlyph(st.Fonts, ' ', out _) ?? Glyph.Empty) : Lookup(st.Fonts, it.Code);
                    li.Glyph = g;
                    li.Width = (g?.Advance ?? 0.5) * sx * st.Tracking;
                }
                if (curW + li.Width > limit && cur.Count > 0)
                {
                    bool cjk = it.Code >= 0x2E80;
                    if (it.Code == ' ')
                    {
                        lines.Add(cur);
                        cur = new List<LineItem>();
                        curW = 0;
                        lastBreak = -1;
                        continue;
                    }
                    if (!cjk && lastBreak > 0)
                    {
                        var rest = cur.GetRange(lastBreak, cur.Count - lastBreak);
                        cur.RemoveRange(lastBreak, cur.Count - lastBreak);
                        lines.Add(cur);
                        cur = rest;
                        curW = 0;
                        foreach (var x in cur) curW += x.Width;
                    }
                    else
                    {
                        lines.Add(cur);
                        cur = new List<LineItem>();
                        curW = 0;
                    }
                    lastBreak = -1;
                }
                cur.Add(li);
                curW += li.Width;
                if (it.Code == ' ' || it.Code >= 0x2E80) lastBreak = cur.Count;
            }
            lines.Add(cur);

            // 行高：基准字高的 5/3 倍 × 行距系数
            double factor = p.LineSpacingFactor > 0 ? p.LineSpacingFactor : 1;
            double y = 0;
            double maxW = 0;
            var lineWidths = new double[lines.Count];
            var lineY = new double[lines.Count];
            for (int li = 0; li < lines.Count; li++)
            {
                double hmax = p.Height;
                double w = 0;
                foreach (var x in lines[li])
                {
                    hmax = Math.Max(hmax, x.Item.State.Height);
                    w += x.Width;
                }
                // 去掉行尾空格
                for (int k = lines[li].Count - 1; k >= 0 && lines[li][k].Item.Code == ' '; k--) w -= lines[li][k].Width;
                if (li == 0)
                {
                    y = -hmax;
                }
                else
                {
                    y -= Math.Max(hmax, p.Height) * 5.0 / 3.0 * factor;
                }
                lineY[li] = y;
                lineWidths[li] = w;
                maxW = Math.Max(maxW, w);
            }
            double totalH = lines.Count > 0 ? -lineY[lines.Count - 1] : 0;

            int att = p.Attachment < 1 || p.Attachment > 9 ? 1 : p.Attachment;
            int col = (att - 1) % 3;   // 0 左 1 中 2 右
            int row = (att - 1) / 3;   // 0 上 1 中 2 下
            double boxW = p.RectWidth > 0 ? p.RectWidth : maxW;
            double dy = row == 0 ? 0 : row == 1 ? totalH / 2 : totalH;

            for (int li = 0; li < lines.Count; li++)
            {
                double lw = lineWidths[li];
                double x0 = col == 0 ? 0 : col == 1 ? -lw / 2 : -lw;
                if (p.RectWidth > 0)
                {
                    x0 = col == 0 ? 0 : col == 1 ? -lw / 2 : -lw;
                }
                double x = x0;
                double by = lineY[li] + dy;
                double ulStart = double.NaN;
                for (int k = 0; k < lines[li].Count; k++)
                {
                    var e = lines[li][k];
                    var st = e.Item.State;
                    if (e.Item.Code == -2)
                    {
                        EmitStack(r, e.Item, x, by, e.Width);
                    }
                    else if (e.Glyph != null && (e.Glyph.Segments.Length > 0 || e.Glyph.Triangles.Length > 0))
                    {
                        r.Glyphs.Add(new PlacedGlyph
                        {
                            Glyph = e.Glyph,
                            X = x,
                            Y = by,
                            Sx = st.Height * st.WidthFactor,
                            Sy = st.Height,
                            Shear = Math.Tan(st.Oblique),
                            ColorOverride = st.Color,
                        });
                    }
                    if (st.Underline && double.IsNaN(ulStart)) ulStart = x;
                    x += e.Width;
                    bool nextUl = k + 1 < lines[li].Count && lines[li][k + 1].Item.State.Underline;
                    if (st.Underline && !nextUl && !double.IsNaN(ulStart))
                    {
                        r.Lines.Add((new Vec2(ulStart, by - 0.2 * st.Height), new Vec2(x, by - 0.2 * st.Height), st.Color));
                        ulStart = double.NaN;
                    }
                    if (st.Overline)
                    {
                        r.Lines.Add((new Vec2(x - e.Width, by + 1.2 * st.Height), new Vec2(x, by + 1.2 * st.Height), st.Color));
                    }
                    if (st.Strike)
                    {
                        r.Lines.Add((new Vec2(x - e.Width, by + 0.5 * st.Height), new Vec2(x, by + 0.5 * st.Height), st.Color));
                    }
                }
            }
            r.Width = boxW;
            r.Height = totalH;
            return r;
        }

        private double MeasureRaw(string s, MState st)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            double w = 0;
            foreach (var ch in ParseSingleLine(s))
            {
                Glyph g = Lookup(st.Fonts, ch.Code);
                w += (g?.Advance ?? 0.5) * st.Height * st.WidthFactor;
            }
            return w;
        }

        private void EmitStack(TextLayoutResult r, MItem it, double x, double by, double width)
        {
            var st = it.State;
            double h = st.Height * 0.7;
            void Run(string s, double yy)
            {
                if (string.IsNullOrEmpty(s)) return;
                double w = MeasureRaw(s, st) * 0.7;
                double xx = x + (width - w) / 2;
                foreach (var ch in ParseSingleLine(s))
                {
                    Glyph g = Lookup(st.Fonts, ch.Code);
                    if (g != null)
                    {
                        r.Glyphs.Add(new PlacedGlyph { Glyph = g, X = xx, Y = yy, Sx = h * st.WidthFactor, Sy = h, Shear = Math.Tan(st.Oblique), ColorOverride = st.Color });
                    }
                    xx += (g?.Advance ?? 0.5) * h * st.WidthFactor;
                }
            }
            if (it.StackType == '^')
            {
                Run(it.StackTop, by + st.Height * 0.45);
                Run(it.StackBottom, by - st.Height * 0.25);
            }
            else
            {
                Run(it.StackTop, by + st.Height * 0.55);
                Run(it.StackBottom, by - st.Height * 0.35);
                r.Lines.Add((new Vec2(x, by + st.Height * 0.4), new Vec2(x + width, by + st.Height * 0.4), st.Color));
            }
        }
    }
}
