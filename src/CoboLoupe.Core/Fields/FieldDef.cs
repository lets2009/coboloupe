using System.Collections.Generic;

namespace CoboLoupe.Core.Fields
{
    public enum FieldKind { Alphanumeric, National, Zoned, Packed, Binary, NativeBinary, Group }

    public enum SignPosition { None, TrailingOverpunch, LeadingOverpunch, TrailingSeparate, LeadingSeparate }

    /// <summary>88 レベルの条件名。</summary>
    public sealed record ConditionName(string Name, string ValueText);

    /// <summary>
    /// 1 つの基本項目の定義。Offset は 0 始まりのバイト位置。Scale は小数桁数（P による桁上げは負）。
    /// Digits は数値項目の桁数（文字項目は 0）。
    /// </summary>
    public sealed record FieldDef(
        string Name,
        int Offset,
        int Length,
        FieldKind Kind,
        int Digits,
        int Scale,
        bool Signed,
        SignPosition Sign,
        string Picture,
        IReadOnlyList<ConditionName> Conditions)
    {
        public bool IsNumeric => Kind == FieldKind.Zoned || Kind == FieldKind.Packed || Kind == FieldKind.Binary || Kind == FieldKind.NativeBinary;
        public int End => Offset + Length;
    }
}
