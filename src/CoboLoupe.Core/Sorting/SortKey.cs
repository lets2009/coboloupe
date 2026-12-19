using System;
using System.Collections.Generic;
using System.Numerics;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Text;

namespace CoboLoupe.Core.Sorting
{
    /// <summary>並べ替えのキー 1 項目。</summary>
    public sealed record SortKey(ColumnDef Column, bool Descending = false);

    /// <summary>
    /// キーを「前からバイトで比べれば順序どおり」の固定長のバイト列にする（並べ替え・比較のキー突き合わせで使う）。
    /// 文字項目：項目のバイトそのまま（英数字は ASCII 順、日本語は EUC＝JIS 順）。
    /// 数値項目：[区分 1 バイト：不正・空白 0／負 1／0 以上 2]＋絶対値を D 桁の数字（負は 9 の補数）。降順はその項目のバイトを反転。
    /// </summary>
    public static class SortKeyEncoder
    {
        /// <summary>数値の桁数（PIC の桁数と、格納できる桁数の大きいほう）。</summary>
        private static int NumericDigits(FieldDef f)
        {
            int storage;
            switch (f.Kind)
            {
                case FieldKind.Zoned: storage = f.Length; break;
                case FieldKind.Packed: storage = 2 * f.Length - 1; break;
                default: storage = f.Length * 3; break; // 2 進：256^L < 10^(3L)
            }
            return Math.Max(Math.Max(1, f.Digits), storage);
        }

        public static int Width(FieldDef f) => f.IsNumeric ? 1 + NumericDigits(f) : f.Length;

        public static int Width(IReadOnlyList<SortKey> keys)
        {
            int w = 0;
            foreach (var k in keys) w += Width(k.Column.Field);
            return w;
        }

        /// <summary>レコードからキーを作って dest（長さ Width(keys) 以上）に書く。</summary>
        public static void Encode(IReadOnlyList<SortKey> keys, ReadOnlySpan<byte> record, Span<byte> dest)
        {
            int pos = 0;
            foreach (var k in keys)
            {
                var f = k.Column.Field;
                int w = Width(f);
                var part = dest.Slice(pos, w);
                if (f.IsNumeric) EncodeNumeric(f, record, part);
                else EncodeText(f, record, part);
                if (k.Descending) for (int i = 0; i < part.Length; i++) part[i] = (byte)(0xFF ^ part[i]);
                pos += w;
            }
        }

        private static void EncodeText(FieldDef f, ReadOnlySpan<byte> record, Span<byte> dest)
        {
            int avail = Math.Max(0, Math.Min(f.Length, record.Length - f.Offset));
            if (avail > 0) record.Slice(f.Offset, avail).CopyTo(dest);
            byte pad = f.Kind == FieldKind.National ? FullCodec.PadByte : (byte)0x20;
            for (int i = avail; i < dest.Length; i++) dest[i] = pad;
        }

        private static void EncodeNumeric(FieldDef f, ReadOnlySpan<byte> record, Span<byte> dest)
        {
            var v = FieldCodec.Decode(f, record).Number;
            if (!v.HasValue)
            {
                dest.Clear();
                return;
            }
            var u = v.Value.Rescale(f.Scale, out _).Unscaled;
            bool neg = u.Sign < 0;
            dest[0] = neg ? (byte)1 : (byte)2;
            var digits = BigInteger.Abs(u).ToString();
            int d = dest.Length - 1;
            if (digits.Length > d) digits = new string('9', d); // 桁を超える値（あり得ないが念のため）は最大として扱う
            int lead = d - digits.Length;
            for (int i = 0; i < d; i++)
            {
                int digit = i < lead ? 0 : digits[i - lead] - '0';
                dest[1 + i] = (byte)('0' + (neg ? 9 - digit : digit));
            }
        }
    }
}
