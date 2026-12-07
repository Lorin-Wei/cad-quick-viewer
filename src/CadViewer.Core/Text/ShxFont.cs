using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CadViewer.Core.Util;

namespace CadViewer.Core.Text
{
    public enum ShxType
    {
        Shapes,
        Unifont,
        BigFont,
    }

    /// <summary>
    /// AutoCAD SHX 字体解析（shapes 1.0/1.1、unifont 1.0、bigfont 1.0）。
    /// 字形按形定义字节码执行，输出笔画线段，坐标按"字高 = 1"归一化。
    /// </summary>
    public sealed class ShxFont : ICadFont
    {
        private readonly Dictionary<int, (int offset, int length)> _defs = new Dictionary<int, (int, int)>();
        private readonly byte[] _data;
        private readonly ConcurrentDictionary<int, Glyph> _cache = new ConcurrentDictionary<int, Glyph>();
        private readonly List<(int start, int end)> _escRanges = new List<(int, int)>();

        public string Name { get; }
        public string FilePath { get; }
        public ShxType Type { get; }
        public bool IsTrueType => false;

        /// <summary>字体信息中的字高（上部）</summary>
        public double Above { get; private set; } = 1;
        public double Below { get; private set; }
        public int Modes { get; private set; }
        public double Descent => Above > 0 ? Below / Above : 0;

        /// <summary>扩展大字体的字宽（0 表示非扩展）</summary>
        public double ExtendedWidth { get; private set; }

        public int ShapeCount => _defs.Count;

        private ShxFont(string path, byte[] data, ShxType type)
        {
            FilePath = path;
            Name = Path.GetFileName(path);
            _data = data;
            Type = type;
        }

        public static ShxFont Load(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            int hdrEnd = Array.IndexOf(data, (byte)0x1A, 0, Math.Min(data.Length, 64));
            if (hdrEnd < 0)
            {
                throw new InvalidDataException("不是 SHX 字体: " + path);
            }
            string header = Encoding.ASCII.GetString(data, 0, hdrEnd).ToLowerInvariant();
            ShxType type;
            if (header.Contains("bigfont")) type = ShxType.BigFont;
            else if (header.Contains("unifont")) type = ShxType.Unifont;
            else if (header.Contains("shapes")) type = ShxType.Shapes;
            else throw new InvalidDataException("未知 SHX 类型: " + header);

            var font = new ShxFont(path, data, type);
            int pos = hdrEnd + 1;
            switch (type)
            {
                case ShxType.Shapes:
                    font.ParseShapes(pos);
                    break;
                case ShxType.Unifont:
                    font.ParseUnifont(pos);
                    break;
                case ShxType.BigFont:
                    font.ParseBigFont(pos);
                    font.FixBigFontHeight();
                    break;
            }
            return font;
        }

        private ushort U16(int p) => (ushort)(_data[p] | (_data[p + 1] << 8));
        private int I32(int p) => _data[p] | (_data[p + 1] << 8) | (_data[p + 2] << 16) | (_data[p + 3] << 24);

        private void ParseShapes(int pos)
        {
            // ushort 首码, ushort 末码, ushort 数量；随后是 (码, 长度) 索引，再依次是定义数据
            int count = U16(pos + 4);
            pos += 6;
            var index = new List<(int code, int len)>();
            for (int i = 0; i < count && pos + 4 <= _data.Length; i++)
            {
                index.Add((U16(pos), U16(pos + 2)));
                pos += 4;
            }
            foreach (var (code, len) in index)
            {
                if (pos + len > _data.Length) break;
                _defs[code] = (pos, len);
                pos += len;
            }
            ReadFontInfo(0);
        }

        private void ParseUnifont(int pos)
        {
            int count = I32(pos);
            int infoLen = U16(pos + 4);
            pos += 6;
            ReadInfoBytes(pos, infoLen, true);
            pos += infoLen;
            for (int i = 0; i < count - 1 && pos + 4 <= _data.Length; i++)
            {
                int code = U16(pos);
                int len = U16(pos + 2);
                pos += 4;
                if (pos + len > _data.Length) break;
                _defs[code] = (pos, len);
                pos += len;
            }
        }

        private void ParseBigFont(int pos)
        {
            // ushort 索引项长度, ushort 形数量, ushort 前导字节范围数，随后范围表和 8 字节索引项
            int count = U16(pos + 2);
            int ranges = U16(pos + 4);
            pos += 6;
            for (int i = 0; i < ranges; i++)
            {
                _escRanges.Add((U16(pos), U16(pos + 2)));
                pos += 4;
            }
            for (int i = 0; i < count && pos + 8 <= _data.Length; i++)
            {
                int code = U16(pos);
                int len = U16(pos + 2);
                int off = I32(pos + 4);
                pos += 8;
                if (len == 0 || off <= 0 || off + len > _data.Length) continue;
                _defs[code] = (off, len);
            }
            ReadFontInfo(0);
        }

        private void ReadFontInfo(int code)
        {
            if (!_defs.TryGetValue(code, out var d)) return;
            ReadInfoBytes(d.offset, d.length, false);
        }

        private void ReadInfoBytes(int offset, int length, bool unifont)
        {
            int p = offset;
            int end = offset + length;
            while (p < end && _data[p] != 0) p++;
            p++;
            if (p + 2 >= end + 1) return;
            int above = _data[p];
            int below = p + 1 < end ? _data[p + 1] : 0;
            int modes = p + 2 < end ? _data[p + 2] : 0;
            if (Type == ShxType.BigFont && below == 0 && p + 3 < end && _data[p + 3] != 0)
            {
                // 扩展大字体：字高, 0, 模式, 字宽, 0
                ExtendedWidth = _data[p + 3];
            }
            Above = above > 0 ? above : 1;
            Below = below;
            Modes = modes;
        }

        /// <summary>
        /// 部分大字体（gbcbig、工程汉字等）字体信息里的字高为 0，字形靠首尾子形缩放。
        /// 这类字体用"中""国"等满格汉字的实际顶部高度作为字高，使汉字高度等于文字高度。
        /// </summary>
        private void FixBigFontHeight()
        {
            if (Above > 1) return;
            double top = 0;
            foreach (int code in new[] { 0xD6D0, 0xB9FA, 0xB0A1, 0xBFDA })
            {
                var g = GetGlyph(code);
                if (g == null) continue;
                for (int i = 1; i < g.Segments.Length; i += 2) top = Math.Max(top, g.Segments[i]);
            }
            _cache.Clear();
            Above = top > 0.5 ? top : 8;
        }

        public bool IsLeadByte(int b)
        {
            foreach (var (s, e) in _escRanges)
            {
                if (b >= s && b <= e) return true;
            }
            return false;
        }

        public bool HasGlyph(int code) => code != 0 && _defs.ContainsKey(code);

        public Glyph GetGlyph(int code)
        {
            if (!HasGlyph(code)) return null;
            return _cache.GetOrAdd(code, BuildGlyph);
        }

        private static readonly (double x, double y)[] Dirs =
        {
            (1, 0), (1, 0.5), (1, 1), (0.5, 1), (0, 1), (-0.5, 1), (-1, 1), (-1, 0.5),
            (-1, 0), (-1, -0.5), (-1, -1), (-0.5, -1), (0, -1), (0.5, -1), (1, -1), (1, -0.5),
        };

        private sealed class PenState
        {
            public double X, Y;
            public bool Down = true;
            public double Scale = 1;
            public readonly Stack<(double, double)> Stack = new Stack<(double, double)>();
            public readonly ValueList<float> Segs = new ValueList<float>(64);
        }

        private Glyph BuildGlyph(int code)
        {
            var st = new PenState();
            try
            {
                Exec(code, st, 0, 0, 0, 1);
            }
            catch (IndexOutOfRangeException)
            {
                // 损坏的形定义：保留已解析部分
            }
            double inv = 1.0 / Above;
            var segs = st.Segs.ToArray();
            for (int i = 0; i < segs.Length; i++)
            {
                segs[i] = (float)(segs[i] * inv);
            }
            return new Glyph { Segments = segs, Advance = st.X * inv, AdvanceY = st.Y * inv };
        }

        private void Move(PenState st, double dx, double dy)
        {
            double nx = st.X + dx, ny = st.Y + dy;
            if (st.Down && (dx != 0 || dy != 0))
            {
                st.Segs.Add((float)st.X);
                st.Segs.Add((float)st.Y);
                st.Segs.Add((float)nx);
                st.Segs.Add((float)ny);
            }
            st.X = nx;
            st.Y = ny;
        }

        private void Exec(int code, PenState st, int depth, double ox, double oy, double subScale)
        {
            if (depth > 8 || !_defs.TryGetValue(code, out var d)) return;
            int p = d.offset;
            int end = d.offset + d.length;
            // 跳过形名
            while (p < end && _data[p] != 0) p++;
            p++;
            bool skipNext = false;
            while (p < end)
            {
                int start = p;
                byte b = _data[p++];
                if (skipNext)
                {
                    // 代码 14：横排时跳过下一条指令
                    skipNext = false;
                    p = start + InstructionLength(start);
                    continue;
                }
                if (b == 0) break;
                if (b > 0x0F)
                {
                    int len = b >> 4;
                    var dir = Dirs[b & 0x0F];
                    Move(st, dir.x * len * st.Scale, dir.y * len * st.Scale);
                    continue;
                }
                switch (b)
                {
                    case 1: st.Down = true; break;
                    case 2: st.Down = false; break;
                    case 3: st.Scale /= Math.Max((int)_data[p++], 1); break;
                    case 4: st.Scale *= _data[p++]; break;
                    case 5:
                        if (st.Stack.Count < 16) st.Stack.Push((st.X, st.Y));
                        break;
                    case 6:
                        if (st.Stack.Count > 0)
                        {
                            var (x, y) = st.Stack.Pop();
                            st.X = x;
                            st.Y = y;
                        }
                        break;
                    case 7:
                        {
                            int sub;
                            if (Type == ShxType.Shapes)
                            {
                                sub = _data[p++];
                            }
                            else if (Type == ShxType.BigFont)
                            {
                                int b1 = _data[p++];
                                if (ExtendedWidth > 0 && b1 == 0)
                                {
                                    // 扩展大字体子形：0, 码(2), x, y, 宽, 高
                                    sub = (_data[p] << 8) | _data[p + 1];
                                    p += 6;
                                }
                                else if (b1 == 0 || IsLeadByte(b1))
                                {
                                    sub = (b1 << 8) | _data[p++];
                                }
                                else
                                {
                                    sub = b1;
                                }
                            }
                            else
                            {
                                sub = (_data[p] << 8) | _data[p + 1];
                                p += 2;
                            }
                            // 子形与当前形共用同一支笔：比例、位置、栈都延续（大字体靠首尾子形设置比例和前进量）
                            Exec(sub, st, depth + 1, ox, oy, subScale);
                            break;
                        }
                    case 8:
                        {
                            double dx = (sbyte)_data[p++], dy = (sbyte)_data[p++];
                            Move(st, dx * st.Scale, dy * st.Scale);
                            break;
                        }
                    case 9:
                        while (p + 1 < end)
                        {
                            double dx = (sbyte)_data[p++], dy = (sbyte)_data[p++];
                            if (dx == 0 && dy == 0) break;
                            Move(st, dx * st.Scale, dy * st.Scale);
                        }
                        break;
                    case 10:
                        {
                            double r = _data[p++] * st.Scale;
                            sbyte oc = (sbyte)_data[p++];
                            OctantArc(st, r, oc, 0, 0);
                            break;
                        }
                    case 11:
                        {
                            int so = _data[p++], eo = _data[p++];
                            double r = ((_data[p] << 8) | _data[p + 1]) * st.Scale;
                            p += 2;
                            sbyte oc = (sbyte)_data[p++];
                            OctantArc(st, r, oc, so, eo);
                            break;
                        }
                    case 12:
                        {
                            double dx = (sbyte)_data[p++], dy = (sbyte)_data[p++];
                            double bulge = (sbyte)_data[p++] / 127.0;
                            BulgeArc(st, dx * st.Scale, dy * st.Scale, bulge);
                            break;
                        }
                    case 13:
                        while (p + 1 < end)
                        {
                            double dx = (sbyte)_data[p++], dy = (sbyte)_data[p++];
                            if (dx == 0 && dy == 0) break;
                            double bulge = (sbyte)_data[p++] / 127.0;
                            BulgeArc(st, dx * st.Scale, dy * st.Scale, bulge);
                        }
                        break;
                    case 14:
                        skipNext = true;
                        break;
                    default:
                        break;
                }
            }
        }

        /// <summary>计算从 p 开始的一条指令的字节长度（用于代码 14 跳过）</summary>
        private int InstructionLength(int p)
        {
            byte b = _data[p];
            if (b > 0x0F) return 1;
            switch (b)
            {
                case 3:
                case 4:
                    return 2;
                case 7:
                    if (Type == ShxType.Shapes) return 2;
                    if (Type == ShxType.BigFont)
                    {
                        int b1 = _data[p + 1];
                        if (ExtendedWidth > 0 && b1 == 0) return 8;
                        return b1 == 0 || IsLeadByte(b1) ? 3 : 2;
                    }
                    return 3;
                case 8:
                    return 3;
                case 9:
                    {
                        int q = p + 1;
                        while (q + 1 < _data.Length)
                        {
                            bool zero = _data[q] == 0 && _data[q + 1] == 0;
                            q += 2;
                            if (zero) break;
                        }
                        return q - p;
                    }
                case 10:
                    return 3;
                case 11:
                    return 6;
                case 12:
                    return 4;
                case 13:
                    {
                        int q = p + 1;
                        while (q + 1 < _data.Length)
                        {
                            bool zero = _data[q] == 0 && _data[q + 1] == 0;
                            q += zero ? 2 : 3;
                            if (zero) break;
                        }
                        return q - p;
                    }
                case 14:
                    return 1 + InstructionLength(p + 1);
                default:
                    return 1;
            }
        }

        private void OctantArc(PenState st, double r, sbyte oc, int startOffset, int endOffset)
        {
            bool cw = oc < 0;
            int v = Math.Abs((int)oc);
            int so = (v >> 4) & 7;
            int count = v & 7;
            if (count == 0) count = 8;
            double a0 = cw ? so * 45.0 - startOffset * 45.0 / 256.0 : so * 45.0 + startOffset * 45.0 / 256.0;
            double sweep;
            if (endOffset == 0 && startOffset == 0)
            {
                sweep = count * 45.0;
            }
            else
            {
                double endAngle = (so + (cw ? -count : count)) * 45.0;
                if (endOffset != 0)
                {
                    endAngle = (so + (cw ? -(count - 1) : (count - 1))) * 45.0 + (cw ? -1 : 1) * endOffset * 45.0 / 256.0;
                }
                sweep = Math.Abs(endAngle - a0);
                if (sweep <= 0) sweep += 360;
            }
            double ar0 = a0 * Math.PI / 180;
            double cx = st.X - r * Math.Cos(ar0);
            double cy = st.Y - r * Math.Sin(ar0);
            double sw = sweep * Math.PI / 180 * (cw ? -1 : 1);
            int n = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / 15.0));
            for (int i = 1; i <= n; i++)
            {
                double a = ar0 + sw * i / n;
                double nx = cx + r * Math.Cos(a), ny = cy + r * Math.Sin(a);
                Move(st, nx - st.X, ny - st.Y);
            }
        }

        private void BulgeArc(PenState st, double dx, double dy, double bulge)
        {
            if (Math.Abs(bulge) < 1e-9)
            {
                Move(st, dx, dy);
                return;
            }
            double chord = Math.Sqrt(dx * dx + dy * dy);
            if (chord < 1e-9) return;
            double theta = 4 * Math.Atan(bulge);
            double r = chord / (2 * Math.Sin(Math.Abs(theta) / 2));
            // 圆心在弦中垂线上
            double mx = st.X + dx / 2, my = st.Y + dy / 2;
            double h = r * Math.Cos(Math.Abs(theta) / 2);
            double nx = -dy / chord, ny = dx / chord;
            double sgn = bulge > 0 ? 1 : -1;
            double cx = mx + nx * h * sgn, cy = my + ny * h * sgn;
            double a0 = Math.Atan2(st.Y - cy, st.X - cx);
            int n = Math.Max(2, (int)Math.Ceiling(Math.Abs(theta) / (Math.PI / 12)));
            double ex = st.X + dx, ey = st.Y + dy;
            for (int i = 1; i <= n; i++)
            {
                double a = a0 + theta * i / n;
                double px = i == n ? ex : cx + r * Math.Cos(a);
                double py = i == n ? ey : cy + r * Math.Sin(a);
                Move(st, px - st.X, py - st.Y);
            }
        }
    }
}
