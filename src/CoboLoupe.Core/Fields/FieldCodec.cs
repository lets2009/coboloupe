using System;
using System.Text;
using System.Numerics;
using CoboLoupe.Core.Text;

namespace CoboLoupe.Core.Fields
{
    /// <summary>項目ごとのデコード（バイト→表示値）とエンコード（入力文字列→バイト）。</summary>
    public static class FieldCodec
    {
        public const string InvalidNumberText = "#不正";

        /// <summary>レコードから項目を取り出してデコードする。レコードが短い場合、足りない部分は空白とみなす。</summary>
        public static CellValue Decode(FieldDef f, ReadOnlySpan<byte> record)
        {
            if (f.Offset + f.Length <= record.Length)
                return DecodeField(f, record.Slice(f.Offset, f.Length));
            var tmp = new byte[f.Length];
            int avail = Math.Max(0, Math.Min(f.Length, record.Length - f.Offset));
            if (avail > 0) record.Slice(f.Offset, avail).CopyTo(tmp);
            if (f.Kind == FieldKind.National)
                for (int i = avail; i < tmp.Length; i++) tmp[i] = FullCodec.PadByte;
            else
                for (int i = avail; i < tmp.Length; i++) tmp[i] = 0x20;
            return DecodeField(f, tmp);
        }

        /// <summary>項目のバイト列そのもの（長さ = f.Length）をデコードする。</summary>
        public static CellValue DecodeField(FieldDef f, ReadOnlySpan<byte> b)
        {
            switch (f.Kind)
            {
                case FieldKind.Alphanumeric:
                case FieldKind.Group:
                {
                    var s = HalfCodec.Decode(b, out var bad).TrimEnd(' ');
                    return new CellValue(s, bad ? CellStatus.Unconvertible : CellStatus.Ok);
                }
                case FieldKind.National:
                    return DecodeNational(b);
                case FieldKind.Zoned:
                    return Num(f, DecodeZoned(f, b), b);
                case FieldKind.Packed:
                    return Num(f, DecodePacked(f, b), b);
                case FieldKind.Binary:
                    return Num(f, DecodeBinary(f, b, bigEndian: true), b);
                case FieldKind.NativeBinary:
                    return Num(f, DecodeBinary(f, b, bigEndian: false), b);
            }
            return new CellValue("", CellStatus.Unconvertible);
        }

        private static CellValue Num(FieldDef f, NumericValue? v, ReadOnlySpan<byte> raw)
        {
            if (v.HasValue) return new CellValue(FormatPadded(f, v.Value), CellStatus.Ok, v);
            return new CellValue(IsAllSpaces(raw) ? "" : InvalidNumberText, CellStatus.InvalidNumber);
        }

        /// <summary>
        /// PIC の桁数どおりに先頭の 0 を付けた表示（例：9(5) の 123 →「00123」、9(5)V99 の 1.5 →「00001.50」）。
        /// 整数部の桁が 0（V99 など）でも「0.05」のように 1 桁は出す。桁数を超える値（2 進項目など）は切らない。
        /// </summary>
        public static string FormatPadded(FieldDef f, NumericValue v)
        {
            int scale = Math.Max(0, v.Scale);
            int intDigits = Math.Max(1, f.Digits - f.Scale);
            var abs = BigInteger.Abs(v.Unscaled);
            if (v.Scale < 0) abs *= BigInteger.Pow(10, -v.Scale);
            var digits = abs.ToString().PadLeft(intDigits + scale, '0');
            var sb = new StringBuilder(digits.Length + 2);
            if (v.Unscaled.Sign < 0) sb.Append('-');
            sb.Append(digits, 0, digits.Length - scale);
            if (scale > 0) sb.Append('.').Append(digits, digits.Length - scale, scale);
            return sb.ToString();
        }

        public static bool IsAllSpaces(ReadOnlySpan<byte> b)
        {
            for (int i = 0; i < b.Length; i++) if (b[i] != 0x20) return false;
            return true;
        }

        private static CellValue DecodeNational(ReadOnlySpan<byte> b)
        {
            int n = b.Length / 2;
            var chars = new char[n + (b.Length & 1)];
            bool bad = false;
            for (int i = 0; i < n; i++)
            {
                byte b1 = b[i * 2], b2 = b[i * 2 + 1];
                // 半角空白 2 つは空白として扱う（INITIALIZE 等で日本語項目が 0x20 埋めされたデータ）。
                if (b1 == 0x20 && b2 == 0x20) { chars[i] = '　'; continue; }
                chars[i] = FullCodec.DecodePair(b1, b2, out var inv);
                bad |= inv;
            }
            if ((b.Length & 1) == 1) { chars[n] = FullCodec.InvalidChar; bad = true; }
            var s = new string(chars).TrimEnd('　', ' ');
            return new CellValue(s, bad ? CellStatus.Unconvertible : CellStatus.Ok);
        }

        // ---- ゾーン 10 進 ----

        private static int SignOfZone(int high)
        {
            switch (high)
            {
                case 0x3: case 0xC: case 0xF: return 1;
                case 0x7: case 0xD: return -1;
                default: return 0;
            }
        }

        private static NumericValue? DecodeZoned(FieldDef f, ReadOnlySpan<byte> b)
        {
            int start = 0, end = b.Length; // 数字部分 [start, end)
            int sign = 1;
            int overpunchIndex = -1;
            if (f.Signed)
            {
                switch (f.Sign)
                {
                    case SignPosition.LeadingSeparate:
                        if (b.Length == 0) return null;
                        if (b[0] == (byte)'-') sign = -1; else if (b[0] != (byte)'+') return null;
                        start = 1; break;
                    case SignPosition.TrailingSeparate:
                        if (b.Length == 0) return null;
                        if (b[b.Length - 1] == (byte)'-') sign = -1; else if (b[b.Length - 1] != (byte)'+') return null;
                        end = b.Length - 1; break;
                    case SignPosition.LeadingOverpunch:
                        overpunchIndex = 0; break;
                    default:
                        overpunchIndex = b.Length - 1; break;
                }
            }
            if (end <= start) return null;
            BigInteger v = BigInteger.Zero;
            for (int i = start; i < end; i++)
            {
                int high = b[i] >> 4, low = b[i] & 0x0F;
                if (low > 9) return null;
                if (i == overpunchIndex)
                {
                    int s = SignOfZone(high);
                    if (s == 0) return null;
                    sign = s;
                }
                else if (high != 0x3) return null;
                v = v * 10 + low;
            }
            return new NumericValue(sign < 0 ? -v : v, f.Scale);
        }

        // ---- パック 10 進 ----

        private static NumericValue? DecodePacked(FieldDef f, ReadOnlySpan<byte> b)
        {
            if (b.Length == 0) return null;
            BigInteger v = BigInteger.Zero;
            int sign = 1;
            for (int i = 0; i < b.Length; i++)
            {
                int high = b[i] >> 4, low = b[i] & 0x0F;
                if (high > 9) return null;
                v = v * 10 + high;
                if (i == b.Length - 1)
                {
                    if (low == 0xC || low == 0xF) sign = 1;
                    else if (low == 0xD) sign = -1;
                    else return null;
                }
                else
                {
                    if (low > 9) return null;
                    v = v * 10 + low;
                }
            }
            return new NumericValue(sign < 0 ? -v : v, f.Scale);
        }

        // ---- 2 進 ----

        private static NumericValue? DecodeBinary(FieldDef f, ReadOnlySpan<byte> b, bool bigEndian)
        {
            if (b.Length == 0) return null;
            var le = new byte[b.Length + 1]; // BigInteger はリトルエンディアン。最上位に 0 を足して符号なし扱いにできる。
            for (int i = 0; i < b.Length; i++) le[i] = bigEndian ? b[b.Length - 1 - i] : b[i];
            bool negative = f.Signed && (le[b.Length - 1] & 0x80) != 0;
            le[b.Length] = negative ? (byte)0xFF : (byte)0x00;
            return new NumericValue(new BigInteger(le), f.Scale);
        }

        // ---- エンコード ----

        public static bool TryEncode(FieldDef f, string text, out byte[] bytes, out string? error)
        {
            bytes = Array.Empty<byte>();
            switch (f.Kind)
            {
                case FieldKind.Alphanumeric:
                    return HalfCodec.TryEncode(text ?? "", f.Length, out bytes, out error);
                case FieldKind.National:
                    return FullCodec.TryEncode(text ?? "", f.Length, out bytes, out error);
                case FieldKind.Group:
                    error = "集団項目は編集できません";
                    return false;
            }
            if (!NumericValue.TryParse(text, out var v))
            {
                error = $"数値として読めません: '{text}'（桁区切りのカンマは使えません）";
                return false;
            }
            if (v.IsNegative && !f.Signed)
            {
                error = "符号なしの項目に負の値は入れられません";
                return false;
            }
            var scaled = v.Rescale(f.Scale, out var lost);
            if (lost)
            {
                error = f.Scale > 0 ? $"小数は {f.Scale} 桁までです" : "この項目の桁位置では表せない値です";
                return false;
            }
            var abs = BigInteger.Abs(scaled.Unscaled);
            var digits = abs.ToString();
            if (abs.IsZero) digits = "0";
            if (digits.Length > f.Digits)
            {
                error = $"桁数を超えています（{digits.Length} 桁 > {f.Digits} 桁）";
                return false;
            }
            bool neg = scaled.Unscaled.Sign < 0;
            switch (f.Kind)
            {
                case FieldKind.Zoned: bytes = EncodeZoned(f, digits, neg); break;
                case FieldKind.Packed: bytes = EncodePacked(f, digits, neg); break;
                case FieldKind.Binary:
                case FieldKind.NativeBinary:
                    if (!TryEncodeBinary(f, scaled.Unscaled, out bytes))
                    {
                        error = "2 進項目の範囲を超えています";
                        return false;
                    }
                    break;
                default:
                    error = "この項目は編集できません";
                    return false;
            }
            if (bytes.Length != f.Length)
            {
                error = $"内部エラー: 長さが合いません（{bytes.Length} ≠ {f.Length}）";
                return false;
            }
            error = null;
            return true;
        }

        private static byte[] EncodeZoned(FieldDef f, string digits, bool neg)
        {
            bool separate = f.Signed && (f.Sign == SignPosition.LeadingSeparate || f.Sign == SignPosition.TrailingSeparate);
            int nDigits = separate ? f.Length - 1 : f.Length;
            var d = digits.PadLeft(nDigits, '0');
            var buf = new byte[f.Length];
            int off = f.Signed && f.Sign == SignPosition.LeadingSeparate ? 1 : 0;
            for (int i = 0; i < nDigits; i++) buf[off + i] = (byte)(0x30 + (d[i] - '0'));
            if (f.Signed)
            {
                switch (f.Sign)
                {
                    case SignPosition.LeadingSeparate: buf[0] = (byte)(neg ? '-' : '+'); break;
                    case SignPosition.TrailingSeparate: buf[f.Length - 1] = (byte)(neg ? '-' : '+'); break;
                    case SignPosition.LeadingOverpunch: if (neg) buf[0] = (byte)(0x70 | (buf[0] & 0x0F)); break;
                    default: if (neg) buf[f.Length - 1] = (byte)(0x70 | (buf[f.Length - 1] & 0x0F)); break;
                }
            }
            return buf;
        }

        private static byte[] EncodePacked(FieldDef f, string digits, bool neg)
        {
            int nibbles = f.Length * 2 - 1;
            var d = digits.PadLeft(nibbles, '0');
            var buf = new byte[f.Length];
            int signNibble = !f.Signed ? 0xF : (neg ? 0xD : 0xC);
            for (int i = 0; i < f.Length; i++)
            {
                int high = d[i * 2] - '0';
                int low = i == f.Length - 1 ? signNibble : d[i * 2 + 1] - '0';
                buf[i] = (byte)((high << 4) | low);
            }
            return buf;
        }

        private static bool TryEncodeBinary(FieldDef f, BigInteger v, out byte[] bytes)
        {
            bytes = new byte[f.Length];
            int bits = f.Length * 8;
            BigInteger min = f.Signed ? -(BigInteger.One << (bits - 1)) : BigInteger.Zero;
            BigInteger max = f.Signed ? (BigInteger.One << (bits - 1)) - 1 : (BigInteger.One << bits) - 1;
            if (v < min || v > max) return false;
            if (v.Sign < 0) v += BigInteger.One << bits;
            var le = v.ToByteArray();
            for (int i = 0; i < f.Length; i++)
            {
                byte x = i < le.Length ? le[i] : (byte)0;
                if (f.Kind == FieldKind.Binary) bytes[f.Length - 1 - i] = x; else bytes[i] = x;
            }
            return true;
        }
    }
}
