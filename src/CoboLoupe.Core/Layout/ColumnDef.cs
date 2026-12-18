using System;
using System.Collections.Generic;
using System.Linq;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Fields;

namespace CoboLoupe.Core.Layout
{
    /// <summary>表の 1 列。OCCURS は添字ごとに別の列になる。</summary>
    public sealed class ColumnDef
    {
        public FieldDef Field { get; }
        public string DisplayName { get; }
        public string Path { get; }
        /// <summary>この列を含む最も内側の REDEFINES グループ（なければ null）。</summary>
        public int? RedefinesGroupId => Constraints.Count == 0 ? (int?)null : Constraints[Constraints.Count - 1].GroupId;
        public int AlternativeIndex => Constraints.Count == 0 ? 0 : Constraints[Constraints.Count - 1].Alternative;
        /// <summary>表示されるための条件（外側から順に：グループ ID と選ばれているべき解釈番号）。</summary>
        public IReadOnlyList<(int GroupId, int Alternative)> Constraints { get; }
        public bool IsFiller { get; }

        public ColumnDef(FieldDef field, string displayName, string path, IReadOnlyList<(int, int)> constraints, bool isFiller)
        {
            Field = field;
            DisplayName = displayName;
            Path = path;
            Constraints = constraints;
            IsFiller = isFiller;
        }

        public bool IsVisible(IReadOnlyDictionary<int, int> selection)
        {
            foreach (var (g, alt) in Constraints)
            {
                selection.TryGetValue(g, out var sel);
                if (sel != alt) return false;
            }
            return true;
        }

        public override string ToString() => DisplayName;
    }

    /// <summary>REDEFINES で重なる項目の組。AlternativeNames[0] が元の項目。</summary>
    public sealed class RedefinesGroup
    {
        public int Id { get; }
        public IReadOnlyList<string> AlternativeNames { get; }
        public RedefinesGroup(int id, IReadOnlyList<string> names) { Id = id; AlternativeNames = names; }
    }

    /// <summary>1 つのレコード解釈（01 レベル 1 つ分）。</summary>
    public sealed class RecordLayout
    {
        public string Name { get; }
        public int Length { get; }
        public IReadOnlyList<ColumnDef> AllColumns { get; }
        public IReadOnlyList<RedefinesGroup> Groups { get; }
        /// <summary>項目の木（画面の項目一覧用）。前身の Excel から読んだ場合は null。</summary>
        public DataItem? Root { get; }

        public RecordLayout(string name, int length, IReadOnlyList<ColumnDef> columns, IReadOnlyList<RedefinesGroup> groups, DataItem? root = null)
        {
            Name = name;
            Length = length;
            AllColumns = columns;
            Groups = groups;
            Root = root;
        }

        public bool HasBinaryFields => AllColumns.Any(c =>
            c.Field.Kind == FieldKind.Packed || c.Field.Kind == FieldKind.Binary || c.Field.Kind == FieldKind.NativeBinary);

        public IReadOnlyList<ColumnDef> Columns(IReadOnlyDictionary<int, int> selection) =>
            AllColumns.Where(c => c.IsVisible(selection)).ToList();

        /// <summary>
        /// REDEFINES の定義名（例 "DATA-B"）から、選択（グループ ID → 解釈番号）を作る。元の項目名を書けば元の定義。
        /// 知らない名前は ArgumentException。
        /// </summary>
        public Dictionary<int, int> ResolveRedefines(IEnumerable<string> names)
        {
            var sel = new Dictionary<int, int>();
            foreach (var n in names)
            {
                var g = Groups.FirstOrDefault(x => x.AlternativeNames.Any(a => string.Equals(a, n, StringComparison.OrdinalIgnoreCase)));
                if (g == null) throw new ArgumentException($"01 {Name} に REDEFINES の定義「{n}」がありません");
                int alt = 0;
                for (int i = 0; i < g.AlternativeNames.Count; i++)
                    if (string.Equals(g.AlternativeNames[i], n, StringComparison.OrdinalIgnoreCase)) { alt = i; break; }
                sel[g.Id] = alt;
            }
            return sel;
        }

        public ColumnDef? Find(string displayName) =>
            AllColumns.FirstOrDefault(c => string.Equals(c.DisplayName, displayName, StringComparison.OrdinalIgnoreCase));

        public override string ToString() => Name;
    }

    /// <summary>コピー句から作ったレイアウト一式。</summary>
    public sealed class LayoutSet
    {
        public IReadOnlyList<RecordLayout> Layouts { get; }
        public int MaxLength => Layouts.Count == 0 ? 0 : Layouts.Max(l => l.Length);

        public LayoutSet(IReadOnlyList<RecordLayout> layouts) { Layouts = layouts; }

        public static LayoutSet FromCopybook(CopybookDocument doc) =>
            new LayoutSet(doc.Records.Select(LayoutBuilder.Build).ToList());

        public int IndexOf(string name)
        {
            for (int i = 0; i < Layouts.Count; i++)
                if (string.Equals(Layouts[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }
    }
}
