using CoboLoupe.Core.Layout;

namespace CoboLoupe.Core.Filtering
{
    public enum FilterOp
    {
        Equals, NotEquals, Contains, NotContains, StartsWith,
        Greater, GreaterOrEqual, Less, LessOrEqual, Between,
        IsBlank, IsNotBlank, HasUnconvertible,
    }

    /// <summary>前の条件とのつなぎ方。「かつ」が「または」より先に結び付く。先頭の条件では使わない。</summary>
    public enum FilterConnector { And, Or }

    public sealed record FilterCondition(ColumnDef Column, FilterOp Op, string Value, string? Value2 = null, FilterConnector Connector = FilterConnector.And);

    /// <summary>
    /// TrimTrailingSpaces：文字項目の比較で末尾の空白を無視する。
    /// LayoutIndex：01 の種別で絞り込み。ViewIndex：切り替え規則の種別（Selector.Views の添字）で絞り込み。どちらも DataDocument.Selector で判定。
    /// </summary>
    public sealed record FilterOptions(bool TrimTrailingSpaces = true, int? LayoutIndex = null, int? ViewIndex = null);

    public static class FilterOpText
    {
        public static string Label(FilterOp op)
        {
            switch (op)
            {
                case FilterOp.Equals: return "＝";
                case FilterOp.NotEquals: return "≠";
                case FilterOp.Contains: return "含む";
                case FilterOp.NotContains: return "含まない";
                case FilterOp.StartsWith: return "で始まる";
                case FilterOp.Greater: return "＞";
                case FilterOp.GreaterOrEqual: return "≧";
                case FilterOp.Less: return "＜";
                case FilterOp.LessOrEqual: return "≦";
                case FilterOp.Between: return "範囲（以上〜以下）";
                case FilterOp.IsBlank: return "空白";
                case FilterOp.IsNotBlank: return "空白でない";
                case FilterOp.HasUnconvertible: return "変換不能を含む";
            }
            return op.ToString();
        }

        public static bool NeedsValue(FilterOp op) => op != FilterOp.IsBlank && op != FilterOp.IsNotBlank && op != FilterOp.HasUnconvertible;
    }
}
