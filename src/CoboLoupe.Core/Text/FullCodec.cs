using System;
using System.Collections.Generic;
using System.Text;

namespace CoboLoupe.Core.Text
{
    /// <summary>
    /// PIC N（日本語項目）の変換。2 バイト単位の EUC-JP。
    /// EUC→区点→Shift-JIS を計算で求め、Windows-31J（cp932）の文字集合で文字にする。
    /// NEC 特殊文字（13 区）・NEC 選定 IBM 拡張文字（89〜92 区）を含む。
    /// </summary>
    public static class FullCodec
    {
        /// <summary>変換できない文字の表示。</summary>
        public const char InvalidChar = '〓'; // 〓
        public const byte PadByte = 0xA1;          // 全角空白 A1A1

        // 区点（1..94 × 1..94）→ 文字。未定義は '\0'。
        private static readonly char[] Table = new char[94 * 94];
        private static readonly Dictionary<char, ushort> Reverse = new Dictionary<char, ushort>();

        static FullCodec()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var cp932 = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var two = new byte[2];
            for (int ku = 1; ku <= 94; ku++)
            {
                for (int ten = 1; ten <= 94; ten++)
                {
                    KutenToSjis(ku, ten, out two[0], out two[1]);
                    // .NET の cp932 は NEC 選定 IBM 拡張（ED40〜EEFC）を解読しないため、同じ文字の IBM 拡張（FA40〜FC4B）で引く。
                    int sj = (two[0] << 8) | two[1];
                    if (NecSelectedToIbm.TryGetValue(sj, out var ibm)) { two[0] = (byte)(ibm >> 8); two[1] = (byte)ibm; }
                    char c;
                    try
                    {
                        var s = cp932.GetString(two);
                        if (s.Length != 1) continue;
                        c = s[0];
                    }
                    catch (DecoderFallbackException) { continue; }
                    if (c == '�') continue;
                    int idx = (ku - 1) * 94 + (ten - 1);
                    Table[idx] = c;
                    // 同じ文字が複数の位置にある場合は区の小さい方（JIS 標準の位置）を書き込みに使う。
                    if (!Reverse.ContainsKey(c)) Reverse[c] = (ushort)idx;
                }
            }
        }

        private static readonly Dictionary<int, int> NecSelectedToIbm = BuildNecSelectedToIbm();

        /// <summary>NEC 選定 IBM 拡張（ED40〜EEFC）→ IBM 拡張（FA40〜FC4B）。両者は同じ文字を同じ順序で並べている。</summary>
        private static Dictionary<int, int> BuildNecSelectedToIbm()
        {
            var map = new Dictionary<int, int>();
            var nec = SjisRange(0xED40, 0xEEEC);
            var ibm = SjisRange(0xFA5C, 0xFC4B);
            for (int i = 0; i < nec.Count && i < ibm.Count; i++) map[nec[i]] = ibm[i];
            for (int i = 0; i < 10; i++) map[0xEEEF + i] = 0xFA40 + i; // ⅰ〜ⅹ
            map[0xEEF9] = 0xFA54; // ￢
            map[0xEEFA] = 0xFA55; // ￤
            map[0xEEFB] = 0xFA56; // ＇
            map[0xEEFC] = 0xFA57; // ＂
            return map;
        }

        private static List<int> SjisRange(int from, int to)
        {
            var list = new List<int>();
            for (int c = from; c <= to; c++)
            {
                int lo = c & 0xFF;
                if (lo < 0x40 || lo == 0x7F || lo > 0xFC) continue;
                list.Add(c);
            }
            return list;
        }

        internal static void KutenToSjis(int ku, int ten, out byte s1, out byte s2)
        {
            s1 = (byte)(ku <= 62 ? (ku + 1) / 2 + 0x80 : (ku + 1) / 2 + 0xC0);
            if ((ku & 1) == 1) s2 = (byte)(ten + (ten <= 63 ? 0x3F : 0x40));
            else s2 = (byte)(ten + 0x9E);
        }

        /// <summary>EUC 2 バイトを 1 文字に。変換できなければ false と 〓。</summary>
        public static char DecodePair(byte b1, byte b2, out bool invalid)
        {
            if (b1 >= 0xA1 && b1 <= 0xFE && b2 >= 0xA1 && b2 <= 0xFE)
            {
                var c = Table[(b1 - 0xA1) * 94 + (b2 - 0xA1)];
                if (c != '\0') { invalid = false; return c; }
            }
            invalid = true;
            return InvalidChar;
        }

        public static string Decode(ReadOnlySpan<byte> src, out bool hadInvalid)
        {
            hadInvalid = false;
            int n = src.Length / 2;
            bool odd = (src.Length & 1) == 1;
            var chars = new char[n + (odd ? 1 : 0)];
            for (int i = 0; i < n; i++)
            {
                chars[i] = DecodePair(src[i * 2], src[i * 2 + 1], out var bad);
                hadInvalid |= bad;
            }
            if (odd) { chars[n] = InvalidChar; hadInvalid = true; }
            return new string(chars);
        }

        public static bool TryEncodeChar(char c, out byte b1, out byte b2)
        {
            if (Reverse.TryGetValue(c, out var idx))
            {
                b1 = (byte)(idx / 94 + 0xA1);
                b2 = (byte)(idx % 94 + 0xA1);
                return true;
            }
            b1 = b2 = 0;
            return false;
        }

        public static bool TryEncode(string text, int length, out byte[] bytes, out string? error)
        {
            bytes = Array.Empty<byte>();
            if (text.Length * 2 > length)
            {
                error = $"桁数を超えています（{text.Length} 文字 > {length / 2} 文字）";
                return false;
            }
            var buf = new byte[length];
            for (int i = 0; i < text.Length; i++)
            {
                if (!TryEncodeChar(text[i], out buf[i * 2], out buf[i * 2 + 1]))
                {
                    error = $"日本語項目に使えない文字です: '{text[i]}'（半角文字や外字は入力できません）";
                    return false;
                }
            }
            for (int i = text.Length * 2; i < length; i++) buf[i] = PadByte;
            bytes = buf;
            error = null;
            return true;
        }
    }
}
