using System;
using System.Numerics;
using System.Text;

namespace CoboLoupe.Core.Fields
{
    /// <summary>小数を正確に扱う数値。値 = Unscaled × 10^(-Scale)。Scale は負もあり（PIC の P による桁上げ）。</summary>
    public readonly struct NumericValue : IComparable<NumericValue>, IEquatable<NumericValue>
    {
        public BigInteger Unscaled { get; }
        public int Scale { get; }

        public NumericValue(BigInteger unscaled, int scale)
        {
            Unscaled = unscaled;
            Scale = scale;
        }

        public NumericValue(long unscaled, int scale) : this(new BigInteger(unscaled), scale) { }

        public bool IsNegative => Unscaled.Sign < 0;

        public override string ToString()
        {
            if (Scale <= 0)
            {
                var v = Scale == 0 ? Unscaled : Unscaled * BigInteger.Pow(10, -Scale);
                return v.ToString();
            }
            var abs = BigInteger.Abs(Unscaled).ToString().PadLeft(Scale + 1, '0');
            var sb = new StringBuilder();
            if (Unscaled.Sign < 0) sb.Append('-');
            sb.Append(abs, 0, abs.Length - Scale).Append('.').Append(abs, abs.Length - Scale, Scale);
            return sb.ToString();
        }

        /// <summary>符号・数字・小数点だけの表記を受け付ける（桁区切り・指数は不可）。前後の空白は無視。</summary>
        public static bool TryParse(string? text, out NumericValue value)
        {
            value = default;
            if (text == null) return false;
            var s = text.Trim();
            if (s.Length == 0) return false;
            int i = 0;
            bool neg = false;
            if (s[0] == '+' || s[0] == '-') { neg = s[0] == '-'; i = 1; }
            var digits = new StringBuilder();
            int scale = 0;
            bool dot = false;
            for (; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= '0' && c <= '9')
                {
                    digits.Append(c);
                    if (dot) scale++;
                }
                else if (c == '.' && !dot) dot = true;
                else return false;
            }
            if (digits.Length == 0) return false;
            var u = BigInteger.Parse(digits.ToString());
            value = new NumericValue(neg ? -u : u, scale);
            return true;
        }

        /// <summary>小数桁数を変える。切り捨てで 0 でない桁が失われたら lostDigits=true。</summary>
        public NumericValue Rescale(int scale, out bool lostDigits)
        {
            lostDigits = false;
            if (scale == Scale) return this;
            if (scale > Scale) return new NumericValue(Unscaled * BigInteger.Pow(10, scale - Scale), scale);
            var div = BigInteger.Pow(10, Scale - scale);
            var q = BigInteger.DivRem(Unscaled, div, out var rem);
            lostDigits = !rem.IsZero;
            return new NumericValue(q, scale);
        }

        public int CompareTo(NumericValue other)
        {
            int s = Math.Max(Scale, other.Scale);
            var a = Rescale(s, out _).Unscaled;
            var b = other.Rescale(s, out _).Unscaled;
            return a.CompareTo(b);
        }

        public bool Equals(NumericValue other) => CompareTo(other) == 0;
        public override bool Equals(object? obj) => obj is NumericValue n && Equals(n);
        public override int GetHashCode()
        {
            // 末尾の 0 を落とした正規形でハッシュ。
            var u = Unscaled; int sc = Scale;
            while (sc > 0 && !u.IsZero && (u % 10).IsZero) { u /= 10; sc--; }
            if (u.IsZero) sc = 0;
            return u.GetHashCode() ^ sc;
        }
    }
}
