using System;

namespace CoboLoupe.Core.Text
{
    /// <summary>PIC X（英数字項目）の変換。1 バイト＝1 文字。ASCII ＋ SJIS 式 1 バイト半角カナ。</summary>
    public static class HalfCodec
    {
        /// <summary>変換できないバイトの表示文字。</summary>
        public const char InvalidChar = '·';

        public static char DecodeByte(byte b, out bool invalid)
        {
            invalid = false;
            if (b >= 0x20 && b <= 0x7E) return (char)b;
            if (b >= 0xA1 && b <= 0xDF) return (char)(0xFF61 + (b - 0xA1));
            invalid = true;
            return InvalidChar;
        }

        public static string Decode(ReadOnlySpan<byte> src, out bool hadInvalid)
        {
            hadInvalid = false;
            var chars = new char[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                chars[i] = DecodeByte(src[i], out var bad);
                hadInvalid |= bad;
            }
            return new string(chars);
        }

        public static bool TryEncodeChar(char c, out byte b)
        {
            if (c >= 0x20 && c <= 0x7E) { b = (byte)c; return true; }
            if (c >= 0xFF61 && c <= 0xFF9F) { b = (byte)(0xA1 + (c - 0xFF61)); return true; }
            b = 0;
            return false;
        }

        public static bool TryEncode(string text, int length, out byte[] bytes, out string? error)
        {
            bytes = Array.Empty<byte>();
            if (text.Length > length)
            {
                error = $"桁数を超えています（{text.Length} 文字 > {length} 桁）";
                return false;
            }
            var buf = new byte[length];
            for (int i = 0; i < text.Length; i++)
            {
                if (!TryEncodeChar(text[i], out buf[i]))
                {
                    error = $"英数字項目に使えない文字です: '{text[i]}'（全角文字は入力できません）";
                    return false;
                }
            }
            for (int i = text.Length; i < length; i++) buf[i] = 0x20;
            bytes = buf;
            error = null;
            return true;
        }
    }
}
