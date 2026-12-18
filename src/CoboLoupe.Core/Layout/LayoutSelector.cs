using System;
using System.Collections.Generic;
using CoboLoupe.Core.Fields;

namespace CoboLoupe.Core.Layout
{
    /// <summary>レイアウト切り替え規則：「項目 = 値 のとき、この解釈」。</summary>
    public sealed record LayoutRule(string FieldDisplayName, string Value, string LayoutName);

    /// <summary>レコードごとに、どの解釈（LayoutSet の添字）で見るかを決める。</summary>
    public sealed class LayoutSelector
    {
        private readonly List<(FieldDef Field, string Value, int Layout)> _rules = new List<(FieldDef, string, int)>();

        public IReadOnlyList<LayoutRule> Rules { get; }

        public LayoutSelector(LayoutSet set, IReadOnlyList<LayoutRule> rules)
        {
            Rules = rules;
            foreach (var r in rules)
            {
                int li = set.IndexOf(r.LayoutName);
                if (li < 0) throw new ArgumentException($"解釈「{r.LayoutName}」がありません");
                var col = set.Layouts[li].Find(r.FieldDisplayName);
                if (col == null)
                    foreach (var l in set.Layouts) { col = l.Find(r.FieldDisplayName); if (col != null) break; }
                if (col == null) throw new ArgumentException($"項目「{r.FieldDisplayName}」がありません");
                _rules.Add((col.Field, r.Value.TrimEnd(' ', '　'), li));
            }
        }

        /// <summary>最初に当てはまった規則の解釈の添字。どれにも当てはまらなければ -1。</summary>
        public int Select(ReadOnlySpan<byte> record)
        {
            foreach (var (f, v, li) in _rules)
                if (FieldCodec.Decode(f, record).Text == v) return li;
            return -1;
        }
    }
}
