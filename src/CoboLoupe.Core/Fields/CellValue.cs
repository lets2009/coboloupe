using System;

namespace CoboLoupe.Core.Fields
{
    [Flags]
    public enum CellStatus { Ok = 0, Unconvertible = 1, InvalidNumber = 2 }

    /// <summary>1 セル分の表示値。</summary>
    public readonly struct CellValue
    {
        public string Text { get; }
        public CellStatus Status { get; }
        public NumericValue? Number { get; }

        public CellValue(string text, CellStatus status = CellStatus.Ok, NumericValue? number = null)
        {
            Text = text;
            Status = status;
            Number = number;
        }

        public bool IsOk => Status == CellStatus.Ok;
        public override string ToString() => Text;
    }
}
