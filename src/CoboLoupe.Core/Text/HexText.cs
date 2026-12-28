using System;
using System.Collections.Generic;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Core.Text
{
    /// <summary>16 進表示の「文字」欄。</summary>
    public static class HexText
    {
        /// <summary>
        /// 1 バイトを 1 文字にする。ASCII はそのまま、半角カナは英数字項目（PIC X）の中だけ。ほかは「.」。
        /// 日本語項目（EUC）や 2 進の項目のバイトは、同じ値でも半角カナではないため。
        /// </summary>
        public static string Of(ReadOnlySpan<byte> record, IEnumerable<ColumnDef> columns)
        {
            var chars = new char[record.Length];
            for (int i = 0; i < chars.Length; i++) chars[i] = record[i] >= 0x20 && record[i] <= 0x7E ? (char)record[i] : '.';
            foreach (var c in columns)
            {
                if (c.Field.Kind != FieldKind.Alphanumeric) continue;
                for (int i = c.Field.Offset; i < Math.Min(c.Field.End, record.Length); i++)
                {
                    var ch = HalfCodec.DecodeByte(record[i], out var invalid);
                    if (!invalid) chars[i] = ch;
                }
            }
            return new string(chars);
        }
    }
}
