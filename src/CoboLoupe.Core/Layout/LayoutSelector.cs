using System;
using System.Collections.Generic;
using System.Linq;
using CoboLoupe.Core.Fields;

namespace CoboLoupe.Core.Layout
{
    /// <summary>
    /// レイアウト切り替え規則：「項目 = 値 のとき、この 01（と REDEFINES の定義）で読む」。
    /// Redefines は REDEFINES の定義名。複数はカンマ区切り（例 "DATA-B, ITEM-X"）。null・空なら 01 だけ切り替える。
    /// </summary>
    public sealed record LayoutRule(string FieldDisplayName, string Value, string LayoutName, string? Redefines = null)
    {
        public IReadOnlyList<string> RedefinesNames =>
            (Redefines ?? "").Split(new[] { ',', '、', ' ', '　' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
    }

    /// <summary>種別の見え方 1 つ分：どの 01 を、どの REDEFINES の定義で表示するか。</summary>
    public sealed class SelectorView
    {
        public int LayoutIndex { get; }
        /// <summary>この種別で強制する REDEFINES の選択（グループ ID → 解釈番号）。空なら利用者の選択のまま。</summary>
        public IReadOnlyDictionary<int, int> Redefines { get; }
        public string Label { get; }
        internal SelectorView(int layoutIndex, IReadOnlyDictionary<int, int> redefines, string label)
        {
            LayoutIndex = layoutIndex; Redefines = redefines; Label = label;
        }
        public override string ToString() => Label;
    }

    /// <summary>レコードごとに、どの解釈（LayoutSet の添字）・どの種別（Views の添字）で見るかを決める。</summary>
    public sealed class LayoutSelector
    {
        private readonly List<(FieldDef Field, string Value, NumericValue? Number, int Layout, int View)> _rules = new List<(FieldDef, string, NumericValue?, int, int)>();
        private readonly List<SelectorView> _views = new List<SelectorView>();

        public IReadOnlyList<LayoutRule> Rules { get; }
        /// <summary>規則から作った種別の一覧（同じ 01・同じ REDEFINES 指定の規則は 1 つにまとめる。規則の順）。</summary>
        public IReadOnlyList<SelectorView> Views => _views;

        public LayoutSelector(LayoutSet set, IReadOnlyList<LayoutRule> rules)
        {
            Rules = rules;
            var viewKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rules)
            {
                int li = set.IndexOf(r.LayoutName);
                if (li < 0) throw new ArgumentException($"解釈「{r.LayoutName}」がありません");
                var col = set.Layouts[li].Find(r.FieldDisplayName);
                if (col == null)
                    foreach (var l in set.Layouts) { col = l.Find(r.FieldDisplayName); if (col != null) break; }
                if (col == null) throw new ArgumentException($"項目「{r.FieldDisplayName}」がありません");

                var names = r.RedefinesNames;
                var selection = set.Layouts[li].ResolveRedefines(names);
                string key = li + "|" + string.Join(",", names.Select(n => n.ToUpperInvariant()).OrderBy(n => n, StringComparer.Ordinal));
                if (!viewKeys.TryGetValue(key, out int vi))
                {
                    vi = _views.Count;
                    viewKeys[key] = vi;
                    string name = set.Layouts[li].Name;
                    _views.Add(new SelectorView(li, selection, names.Count == 0 ? name : $"{name}（{string.Join("・", names)}）"));
                }
                var value = r.Value.TrimEnd(' ', '　');
                // 数値項目は値で比べる（「1」でも「01」でも当てはまる）
                NumericValue? number = col.Field.IsNumeric && NumericValue.TryParse(value, out var n) ? n : (NumericValue?)null;
                _rules.Add((col.Field, value, number, li, vi));
            }
        }

        /// <summary>最初に当てはまった規則の解釈の添字。どれにも当てはまらなければ -1。</summary>
        public int Select(ReadOnlySpan<byte> record)
        {
            foreach (var (f, v, n, li, _) in _rules)
                if (Matches(f, v, n, record)) return li;
            return -1;
        }

        /// <summary>最初に当てはまった規則の種別（Views の添字）。どれにも当てはまらなければ -1。</summary>
        public int SelectView(ReadOnlySpan<byte> record)
        {
            foreach (var (f, v, n, _, vi) in _rules)
                if (Matches(f, v, n, record)) return vi;
            return -1;
        }

        private static bool Matches(FieldDef f, string value, NumericValue? number, ReadOnlySpan<byte> record)
        {
            var cell = FieldCodec.Decode(f, record);
            if (number.HasValue && cell.Number.HasValue) return cell.Number.Value.CompareTo(number.Value) == 0;
            return cell.Text == value;
        }
    }
}
