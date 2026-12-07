using System;
using System.Collections.Generic;
using System.Linq;
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadViewer.Core.Geometry;

namespace CadViewer.Core.Scene
{
    /// <summary>块数量统计结果</summary>
    public sealed class BlockCount
    {
        public string Name { get; init; }
        /// <summary>直接放在空间中的数量</summary>
        public int TopLevel { get; set; }
        /// <summary>含嵌套在其他块里的总数量</summary>
        public long Total { get; set; }
        /// <summary>直接放置的插入点（用于定位）</summary>
        public List<Vec2> Positions { get; } = new List<Vec2>();
    }

    /// <summary>
    /// 统计模型空间中各个块的使用数量（含嵌套）。动态块的匿名副本归到原块名下，尺寸、表格等匿名块不计。
    /// </summary>
    public static class BlockStats
    {
        public static List<BlockCount> Compute(CadDocument doc)
        {
            var result = new Dictionary<string, BlockCount>(StringComparer.OrdinalIgnoreCase);
            var memo = new Dictionary<BlockRecord, Dictionary<string, long>>(ReferenceEqualityComparer.Instance);

            foreach (var e in doc.ModelSpace.Entities)
            {
                if (e is not Insert ins || ins is TableEntity || ins.Block == null) continue;
                string name = DisplayName(ins.Block);
                long mult = Math.Max(1, (int)ins.RowCount) * (long)Math.Max(1, (int)ins.ColumnCount);
                if (name != null)
                {
                    var bc = Get(result, name);
                    bc.TopLevel += (int)mult;
                    bc.Total += mult;
                    if (bc.Positions.Count < 5000) bc.Positions.Add(new Vec2(ins.InsertPoint.X, ins.InsertPoint.Y));
                }
                foreach (var kv in Nested(ins.Block, memo, new HashSet<BlockRecord>(ReferenceEqualityComparer.Instance)))
                {
                    Get(result, kv.Key).Total += kv.Value * mult;
                }
            }
            return result.Values.OrderByDescending(b => b.Total).ThenBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static BlockCount Get(Dictionary<string, BlockCount> d, string name)
        {
            if (!d.TryGetValue(name, out var bc))
            {
                bc = new BlockCount { Name = name };
                d[name] = bc;
            }
            return bc;
        }

        /// <summary>块显示名：匿名动态块取原块名，其他匿名块返回 null</summary>
        public static string DisplayName(BlockRecord b)
        {
            string n = b.Name ?? string.Empty;
            try
            {
                if (b.Flags.HasFlag(BlockTypeFlags.XRef) || b.Flags.HasFlag(BlockTypeFlags.XRefOverlay)) return null;
            }
            catch (Exception)
            {
            }
            if (n.StartsWith("*", StringComparison.Ordinal))
            {
                var src = b.Source;
                if (src != null && !string.IsNullOrEmpty(src.Name) && !src.Name.StartsWith("*", StringComparison.Ordinal)) return src.Name;
                return n.StartsWith("*U", StringComparison.OrdinalIgnoreCase) ? n : null;
            }
            return n;
        }

        private static Dictionary<string, long> Nested(BlockRecord block, Dictionary<BlockRecord, Dictionary<string, long>> memo, HashSet<BlockRecord> stack)
        {
            if (memo.TryGetValue(block, out var cached)) return cached;
            var res = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (!stack.Add(block)) return res;
            foreach (var e in block.Entities)
            {
                if (e is not Insert ins || ins is TableEntity || ins.Block == null) continue;
                long mult = Math.Max(1, (int)ins.RowCount) * (long)Math.Max(1, (int)ins.ColumnCount);
                string name = DisplayName(ins.Block);
                if (name != null) res[name] = res.GetValueOrDefault(name) + mult;
                foreach (var kv in Nested(ins.Block, memo, stack))
                {
                    res[kv.Key] = res.GetValueOrDefault(kv.Key) + kv.Value * mult;
                }
            }
            stack.Remove(block);
            memo[block] = res;
            return res;
        }
    }
}
