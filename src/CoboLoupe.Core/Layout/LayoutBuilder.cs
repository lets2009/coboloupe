using System.Collections.Generic;
using System.Linq;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Fields;

namespace CoboLoupe.Core.Layout
{
    /// <summary>構文木から位置と長さを計算し、列の一覧に平坦化する。</summary>
    public static class LayoutBuilder
    {
        public static RecordLayout Build(DataItem record)
        {
            var ctx = new Ctx();
            int size = SizeOf(record, ctx);
            var cols = new List<ColumnDef>();
            Flatten(record, 0, record.Name, new List<int>(), new List<(int, int)>(), cols, ctx);
            var groups = ctx.Groups.Values.Select(g => new RedefinesGroup(g.Id, g.Names)).OrderBy(g => g.Id).ToList();
            return new RecordLayout(record.Name, size * record.Occurs, cols, groups, record);
        }

        private sealed class GroupInfo { public int Id; public List<string> Names = new List<string>(); }

        private sealed class Ctx
        {
            public readonly Dictionary<DataItem, int> Sizes = new Dictionary<DataItem, int>();
            // 子のレコード内相対位置（親の 1 回分の先頭から）
            public readonly Dictionary<DataItem, int> RelOffsets = new Dictionary<DataItem, int>();
            // REDEFINES：元の項目 → グループ、各項目 → (グループ, 解釈番号)
            public readonly Dictionary<DataItem, GroupInfo> Groups = new Dictionary<DataItem, GroupInfo>();
            public readonly Dictionary<DataItem, (int, int)> Membership = new Dictionary<DataItem, (int, int)>();
        }

        private static CopybookException Err(DataItem it, string msg) => new CopybookException(it.SourceName, it.Line, msg);

        /// <summary>項目 1 回分のバイト数。子の相対位置と REDEFINES グループも記録する。</summary>
        private static int SizeOf(DataItem it, Ctx ctx)
        {
            if (ctx.Sizes.TryGetValue(it, out var known)) return known;
            int size;
            if (it.Children.Count == 0)
            {
                size = ElementarySize(it);
            }
            else
            {
                if (it.Picture != null) throw Err(it, $"PIC のある項目 {it.Name} に下位項目があります");
                int cursor = 0;
                var byName = new Dictionary<string, DataItem>(System.StringComparer.OrdinalIgnoreCase);
                foreach (var ch in it.Children)
                {
                    int chSize = SizeOf(ch, ctx) * ch.Occurs;
                    if (ch.Redefines != null)
                    {
                        if (!byName.TryGetValue(ch.Redefines, out var baseItem))
                            throw Err(ch, $"REDEFINES の対象 {ch.Redefines} が同じレベルに見つかりません");
                        // 元の項目が別の項目を REDEFINES している場合は、その大元を基準にする
                        while (baseItem.Redefines != null && byName.TryGetValue(baseItem.Redefines, out var b2)) baseItem = b2;
                        int start = ctx.RelOffsets[baseItem];
                        ctx.RelOffsets[ch] = start;
                        if (!ctx.Groups.TryGetValue(baseItem, out var g))
                        {
                            g = new GroupInfo { Id = ctx.Groups.Count };
                            g.Names.Add(baseItem.Name);
                            ctx.Groups[baseItem] = g;
                            ctx.Membership[baseItem] = (g.Id, 0);
                        }
                        ctx.Membership[ch] = (g.Id, g.Names.Count);
                        g.Names.Add(ch.Name);
                        if (start + chSize > cursor) cursor = start + chSize;
                    }
                    else
                    {
                        ctx.RelOffsets[ch] = cursor;
                        cursor += chSize;
                    }
                    if (ch.Name != "FILLER") byName[ch.Name] = ch;
                }
                size = cursor;
            }
            ctx.Sizes[it] = size;
            return size;
        }

        private static int ElementarySize(DataItem it)
        {
            var p = it.Pic ?? throw Err(it, $"項目 {it.Name} に PIC 句がありません");
            switch (it.Usage)
            {
                case UsageKind.National:
                    return p.DisplayLength;
                case UsageKind.Display:
                    if (p.Category == PicCategory.Numeric)
                        return p.Digits + (it.Sign == SignPosition.LeadingSeparate || it.Sign == SignPosition.TrailingSeparate ? 1 : 0);
                    return p.DisplayLength;
                case UsageKind.Packed:
                    RequireNumeric(it, p);
                    return p.Digits / 2 + 1;
                default:
                    RequireNumeric(it, p);
                    if (p.Digits <= 4) return 2;
                    if (p.Digits <= 9) return 4;
                    if (p.Digits <= 18) return 8;
                    throw Err(it, $"2 進項目 {it.Name} の桁数が多すぎます（18 桁まで）");
            }
        }

        private static void RequireNumeric(DataItem it, PictureInfo p)
        {
            if (p.Category != PicCategory.Numeric) throw Err(it, $"項目 {it.Name} は数字の PIC でないとこの USAGE にできません");
        }

        private static void Flatten(DataItem it, int offset, string path, List<int> indices, List<(int, int)> constraints, List<ColumnDef> cols, Ctx ctx)
        {
            int size = ctx.Sizes[it];
            bool pushed = false;
            if (ctx.Membership.TryGetValue(it, out var mem)) { constraints.Add(mem); pushed = true; }
            for (int k = 1; k <= it.Occurs; k++)
            {
                int occOffset = offset + (k - 1) * size;
                if (it.Occurs > 1) indices.Add(k);
                if (it.Children.Count == 0)
                {
                    var name = indices.Count == 0 ? it.Name : $"{it.Name}({string.Join(",", indices)})";
                    var fullPath = indices.Count == 0 ? path : $"{path}({string.Join(",", indices)})";
                    cols.Add(new ColumnDef(ToField(it, name, occOffset), name, fullPath, constraints.ToList(), it.IsFiller));
                }
                else
                {
                    foreach (var ch in it.Children)
                        Flatten(ch, occOffset + ctx.RelOffsets[ch], path + "." + ch.Name, indices, constraints, cols, ctx);
                }
                if (it.Occurs > 1) indices.RemoveAt(indices.Count - 1);
            }
            if (pushed) constraints.RemoveAt(constraints.Count - 1);
        }

        private static FieldDef ToField(DataItem it, string name, int offset)
        {
            var p = it.Pic!;
            FieldKind kind;
            string usageText = "";
            switch (it.Usage)
            {
                case UsageKind.National: kind = FieldKind.National; break;
                case UsageKind.Packed: kind = FieldKind.Packed; usageText = " COMP-3"; break;
                case UsageKind.Binary: kind = FieldKind.Binary; usageText = " COMP"; break;
                case UsageKind.NativeBinary: kind = FieldKind.NativeBinary; usageText = " COMP-5"; break;
                default: kind = p.Category == PicCategory.Numeric ? FieldKind.Zoned : FieldKind.Alphanumeric; break;
            }
            bool numeric = kind != FieldKind.Alphanumeric && kind != FieldKind.National;
            int len = ElementarySize(it);
            return new FieldDef(name, offset, len, kind,
                numeric ? p.Digits : 0, numeric ? p.Scale : 0, numeric && p.Signed,
                numeric && p.Signed ? it.Sign : SignPosition.None,
                it.Picture + usageText, it.Conditions.ToList());
        }
    }
}
