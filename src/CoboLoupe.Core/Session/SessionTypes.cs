using System;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Core.Session
{
    /// <summary>セルの表示：文字／16進／文字＋16進（2 段）。</summary>
    public enum DisplayMode { Text, Hex, Both }

    [Flags]
    public enum CellFlags { None = 0, Error = 1, Edited = 2, Diff = 4, Added = 8, Deleted = 16 }

    /// <summary>1 セル分の表示内容。Text2 は 2 段表示の下段（16 進）。</summary>
    public readonly struct CellView
    {
        public CellView(string text, string? text2, CellFlags flags) { Text = text; Text2 = text2; Flags = flags; }
        public string Text { get; }
        public string? Text2 { get; }
        public CellFlags Flags { get; }
    }

    /// <summary>表の 1 列。幅は保存値（px）か、内容の文字数（半角換算）から画面側が決める。</summary>
    public sealed class ColumnView
    {
        public ColumnView(ColumnDef column, string tooltip, bool rightAlign, int widthChars, int? savedWidth)
        {
            Column = column; Tooltip = tooltip; RightAlign = rightAlign; WidthChars = widthChars; SavedWidth = savedWidth;
        }
        public ColumnDef Column { get; }
        public string Header => Column.DisplayName;
        public string Tooltip { get; }
        public bool RightAlign { get; }
        public int WidthChars { get; }
        public int? SavedWidth { get; }
    }

    /// <summary>Tick・編集の通知で、画面側が更新すべきもの。</summary>
    [Flags]
    public enum SessionChange
    {
        None = 0,
        /// <summary>表の行数が変わった（表示行数を設定し直す）。</summary>
        RowCount = 1,
        /// <summary>ステータスや絞り込みの状態表示が変わった。</summary>
        Status = 2,
        /// <summary>表の中身が変わった（描き直す）。</summary>
        Data = 4,
        /// <summary>列・レイアウトの選択肢が変わった。</summary>
        Columns = 8,
    }
}
