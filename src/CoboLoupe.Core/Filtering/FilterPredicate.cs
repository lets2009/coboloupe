using System;
using System.Collections.Generic;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Text;

namespace CoboLoupe.Core.Filtering
{
    /// <summary>条件を、レコードのバイト列を受け取って一致を返す関数にする。</summary>
    public static class FilterPredicate
    {
        public static bool TryCompile(IReadOnlyList<FilterCondition> conds, FilterOptions opt, DataDocument doc,
            out Func<ReadOnlyMemory<byte>, bool>? predicate, out string? error)
        {
            predicate = null;
            var parts = new List<Func<ReadOnlyMemory<byte>, bool>>();
            if (opt.LayoutIndex.HasValue)
            {
                var sel = doc.Selector;
                if (sel == null) { error = "種別で絞り込むには、先にレイアウトの切り替え規則を設定してください"; return false; }
                int li = opt.LayoutIndex.Value;
                parts.Add(m => sel.Select(m.Span) == li);
            }
            if (opt.ViewIndex.HasValue)
            {
                var sel = doc.Selector;
                if (sel == null) { error = "種別で絞り込むには、先にレイアウトの切り替え規則を設定してください"; return false; }
                int vi = opt.ViewIndex.Value;
                parts.Add(m => sel.SelectView(m.Span) == vi);
            }
            // 条件は「または」で区切った AND のグループの並び。どれかのグループが全部真なら一致
            var groups = new List<List<Func<ReadOnlyMemory<byte>, bool>>>();
            foreach (var c in conds)
            {
                if (!TryCompileOne(c, opt, out var p, out error)) return false;
                if (groups.Count == 0 || c.Connector == FilterConnector.Or) groups.Add(new List<Func<ReadOnlyMemory<byte>, bool>>());
                groups[groups.Count - 1].Add(p!);
            }
            var arr = parts.ToArray();
            var ors = groups.ConvertAll(g => g.ToArray()).ToArray();
            predicate = m =>
            {
                for (int i = 0; i < arr.Length; i++) if (!arr[i](m)) return false;
                if (ors.Length == 0) return true;
                for (int g = 0; g < ors.Length; g++)
                {
                    var grp = ors[g];
                    bool all = true;
                    for (int i = 0; i < grp.Length; i++) if (!grp[i](m)) { all = false; break; }
                    if (all) return true;
                }
                return false;
            };
            error = null;
            return true;
        }

        private static string TrimText(string s) => s.TrimEnd(' ', '　');

        private static bool IsBlankCell(FieldDef f, CellValue v) => v.Text.Length == 0;

        private static bool TryCompileOne(FilterCondition c, FilterOptions opt, out Func<ReadOnlyMemory<byte>, bool>? p, out string? error)
        {
            p = null;
            var f = c.Column.Field;
            var name = c.Column.DisplayName;
            error = null;
            switch (c.Op)
            {
                case FilterOp.IsBlank:
                    p = m => IsBlankCell(f, FieldCodec.Decode(f, m.Span));
                    return true;
                case FilterOp.IsNotBlank:
                    p = m => !IsBlankCell(f, FieldCodec.Decode(f, m.Span));
                    return true;
                case FilterOp.HasUnconvertible:
                    p = m =>
                    {
                        var v = FieldCodec.Decode(f, m.Span);
                        if ((v.Status & CellStatus.Unconvertible) != 0) return true;
                        return (v.Status & CellStatus.InvalidNumber) != 0 && v.Text.Length > 0;
                    };
                    return true;
                case FilterOp.Contains:
                case FilterOp.NotContains:
                case FilterOp.StartsWith:
                {
                    var needle = c.Value ?? "";
                    if (needle.Length == 0) { error = $"「{name}」の値を入れてください"; return false; }
                    if (c.Op == FilterOp.Contains) p = m => FieldCodec.Decode(f, m.Span).Text.IndexOf(needle, StringComparison.Ordinal) >= 0;
                    else if (c.Op == FilterOp.NotContains) p = m => FieldCodec.Decode(f, m.Span).Text.IndexOf(needle, StringComparison.Ordinal) < 0;
                    else p = m => FieldCodec.Decode(f, m.Span).Text.StartsWith(needle, StringComparison.Ordinal);
                    return true;
                }
            }

            // 比較（＝ ≠ ＞ ≧ ＜ ≦ 範囲）
            if (c.Op == FilterOp.Between && string.IsNullOrWhiteSpace(c.Value2))
            {
                error = $"「{name}」の範囲の上限を入れてください";
                return false;
            }
            if (f.IsNumeric)
            {
                if (!NumericValue.TryParse(c.Value, out var a)) { error = $"「{name}」は数値の項目です。値「{c.Value}」を数値として読めません"; return false; }
                NumericValue b = default;
                if (c.Op == FilterOp.Between && !NumericValue.TryParse(c.Value2, out b)) { error = $"「{name}」の上限「{c.Value2}」を数値として読めません"; return false; }
                Func<int, bool> test = CompareTest(c.Op);
                p = m =>
                {
                    var v = FieldCodec.Decode(f, m.Span);
                    if (!v.Number.HasValue) return c.Op == FilterOp.NotEquals;
                    if (c.Op == FilterOp.Between) return v.Number.Value.CompareTo(a) >= 0 && v.Number.Value.CompareTo(b) <= 0;
                    return test(v.Number.Value.CompareTo(a));
                };
                return true;
            }

            // 文字項目
            bool trim = opt.TrimTrailingSpaces;
            var value = trim ? TrimText(c.Value ?? "") : (c.Value ?? "");
            var value2 = trim ? TrimText(c.Value2 ?? "") : (c.Value2 ?? "");
            if ((c.Op == FilterOp.Equals || c.Op == FilterOp.NotEquals) && trim && TryEncodeForBytes(f, value, out var pattern))
            {
                // 値を項目の形（空白埋め）に変換してバイトで比べる（速い）。
                bool eq = c.Op == FilterOp.Equals;
                p = m =>
                {
                    var span = m.Span;
                    bool same = f.End <= span.Length
                        ? span.Slice(f.Offset, f.Length).SequenceEqual(pattern)
                        : FieldCodec.Decode(f, span).Text == value;
                    return same == eq;
                };
                return true;
            }
            Func<int, bool> cmp = CompareTest(c.Op);
            p = m =>
            {
                var text = trim ? FieldCodec.Decode(f, m.Span).Text : RawText(f, m.Span);
                if (c.Op == FilterOp.Between) return string.CompareOrdinal(text, value) >= 0 && string.CompareOrdinal(text, value2) <= 0;
                return cmp(string.CompareOrdinal(text, value));
            };
            return true;
        }

        private static Func<int, bool> CompareTest(FilterOp op)
        {
            switch (op)
            {
                case FilterOp.Equals: return r => r == 0;
                case FilterOp.NotEquals: return r => r != 0;
                case FilterOp.Greater: return r => r > 0;
                case FilterOp.GreaterOrEqual: return r => r >= 0;
                case FilterOp.Less: return r => r < 0;
                case FilterOp.LessOrEqual: return r => r <= 0;
                default: return r => r >= 0;
            }
        }

        private static bool TryEncodeForBytes(FieldDef f, string value, out byte[] pattern)
        {
            pattern = Array.Empty<byte>();
            if (f.Kind == FieldKind.Alphanumeric) return HalfCodec.TryEncode(value, f.Length, out pattern, out _);
            // 日本語項目は 0x20 埋めのデータもあるため、バイト比較はしない。
            return false;
        }

        /// <summary>末尾の空白を落とさない文字列（TrimTrailingSpaces=false 用）。</summary>
        private static string RawText(FieldDef f, ReadOnlySpan<byte> record)
        {
            if (f.Kind == FieldKind.Alphanumeric || f.Kind == FieldKind.National)
            {
                var buf = new byte[f.Length];
                int avail = Math.Max(0, Math.Min(f.Length, record.Length - f.Offset));
                if (avail > 0) record.Slice(f.Offset, avail).CopyTo(buf);
                for (int i = avail; i < buf.Length; i++) buf[i] = f.Kind == FieldKind.National ? FullCodec.PadByte : (byte)0x20;
                return f.Kind == FieldKind.National ? FullCodec.Decode(buf, out _) : HalfCodec.Decode(buf, out _);
            }
            return FieldCodec.Decode(f, record).Text;
        }
    }
}
