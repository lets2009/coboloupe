using System;
using System.Text;

namespace CoboLoupe.Core.Copybook
{
    public enum PicCategory { Alphanumeric, National, Numeric, Edited }

    /// <summary>PIC 句を解釈した結果。</summary>
    public sealed class PictureInfo
    {
        public PicCategory Category { get; private set; }
        /// <summary>数値項目の桁数（9 の数）。</summary>
        public int Digits { get; private set; }
        /// <summary>小数桁数。P による桁上げは負。</summary>
        public int Scale { get; private set; }
        public bool Signed { get; private set; }
        /// <summary>USAGE DISPLAY のときのバイト数（S は含めない。N は 1 文字 2 バイト）。</summary>
        public int DisplayLength { get; private set; }

        /// <summary>PIC 句を解釈する。解釈できなければ FormatException（日本語メッセージ）。</summary>
        public static PictureInfo Parse(string pic)
        {
            if (string.IsNullOrEmpty(pic)) throw new FormatException("PIC 句が空です");
            var s = Expand(pic.ToUpperInvariant(), pic);
            var info = new PictureInfo();
            bool hasNational = false, hasAlpha = false, hasEdit = false;
            int positions = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case 'N': case 'G': hasNational = true; positions += 2; break;
                    case 'X': case 'A': hasAlpha = true; positions++; break;
                    case '9': positions++; break;
                    case 'S': case 'V': case 'P': break;
                    case 'Z': case '*': case ',': case '.': case '+': case '-': case 'B': case '0': case '/': case '$':
                        hasEdit = true; positions++; break;
                    case 'C':
                    case 'D':
                        if (i + 1 < s.Length && ((c == 'C' && s[i + 1] == 'R') || (c == 'D' && s[i + 1] == 'B')))
                        { hasEdit = true; positions += 2; i++; break; }
                        throw new FormatException($"PIC 句を解釈できません: {pic}");
                    default:
                        throw new FormatException($"PIC 句を解釈できません: {pic}");
                }
            }
            info.DisplayLength = positions;
            if (hasNational)
            {
                if (hasAlpha || s.IndexOf('9') >= 0) throw new FormatException($"日本語(N)と英数字の混在した PIC 句には対応していません: {pic}");
                info.Category = PicCategory.National;
                return info;
            }
            if (hasEdit) { info.Category = PicCategory.Edited; return info; }
            if (hasAlpha) { info.Category = PicCategory.Alphanumeric; return info; }

            // 数値
            info.Category = PicCategory.Numeric;
            int sIdx = s.IndexOf('S');
            if (sIdx > 0 || (sIdx >= 0 && s.IndexOf('S', sIdx + 1) >= 0)) throw new FormatException($"S は PIC 句の先頭に 1 つだけ書けます: {pic}");
            info.Signed = sIdx == 0;
            int vIdx = s.IndexOf('V');
            if (vIdx >= 0 && s.IndexOf('V', vIdx + 1) >= 0) throw new FormatException($"V が 2 つあります: {pic}");
            int digits = 0, afterV = 0, pCount = 0;
            int first9 = -1, last9 = -1, firstP = -1;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '9') { digits++; if (vIdx >= 0 && i > vIdx) afterV++; if (first9 < 0) first9 = i; last9 = i; }
                else if (s[i] == 'P') { pCount++; if (firstP < 0) firstP = i; }
            }
            if (digits == 0) throw new FormatException($"数字(9)がありません: {pic}");
            if (digits > 38) throw new FormatException($"桁数が多すぎます（38 桁まで）: {pic}");
            info.Digits = digits;
            if (pCount == 0) info.Scale = afterV;
            else if (firstP > last9) info.Scale = -pCount;           // 9(3)PP：右に桁上げ
            else if (firstP < first9) info.Scale = digits + pCount;  // PP99 / VPP99：すべて小数
            else throw new FormatException($"P の位置を解釈できません: {pic}");
            return info;
        }

        private static string Expand(string up, string original)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < up.Length; i++)
            {
                char c = up[i];
                if (c == '(')
                {
                    int close = up.IndexOf(')', i + 1);
                    if (close < 0 || sb.Length == 0) throw new FormatException($"PIC 句を解釈できません: {original}");
                    var num = up.Substring(i + 1, close - i - 1);
                    if (!int.TryParse(num, out var n) || n <= 0 || n > 100000) throw new FormatException($"PIC 句を解釈できません: {original}");
                    char prev = sb[sb.Length - 1];
                    sb.Append(prev, n - 1);
                    i = close;
                }
                else if (c == ')') throw new FormatException($"PIC 句を解釈できません: {original}");
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
