using System.Collections.Generic;
using CoboLoupe.Core.Fields;

namespace CoboLoupe.Core.Copybook
{
    public enum UsageKind { Display, National, Packed, Binary, NativeBinary }

    /// <summary>コピー句の 1 項目（構文木の節）。</summary>
    public sealed class DataItem
    {
        public int Level { get; set; }
        public string Name { get; set; } = "FILLER";
        public string? Picture { get; set; }
        public PictureInfo? Pic { get; set; }
        public UsageKind Usage { get; set; } = UsageKind.Display;
        internal bool UsageExplicit { get; set; }
        public int Occurs { get; set; } = 1;
        public string? DependingOn { get; set; }
        public string? Redefines { get; set; }
        public SignPosition Sign { get; set; } = SignPosition.None;
        internal SignPosition? SignClause { get; set; }
        public List<DataItem> Children { get; } = new List<DataItem>();
        public List<ConditionName> Conditions { get; } = new List<ConditionName>();
        public int Line { get; set; }
        public string SourceName { get; set; } = "";

        public bool IsGroup => Picture == null && Children.Count > 0;
        public bool IsFiller => Name == "FILLER";
        public override string ToString() => $"{Level:00} {Name}";
    }

    /// <summary>コピー句全体。Records はレベル 01 と 77。</summary>
    public sealed class CopybookDocument
    {
        public IReadOnlyList<DataItem> Records { get; }
        public CopybookDocument(IReadOnlyList<DataItem> records) { Records = records; }
    }
}
