namespace CoboLoupe.Core.Copybook
{
    /// <summary>コピー句ファイルの文字コード。</summary>
    public enum SourceEncoding
    {
        /// <summary>自動判定（UTF-8 → EUC／Shift-JIS）。</summary>
        Auto = 0,
        ShiftJis = 1,
        Euc = 2,
        Utf8 = 3,
    }
}
