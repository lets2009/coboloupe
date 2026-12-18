using System;

namespace CoboLoupe.Core.Data
{
    /// <summary>64 ビットの行番号と、32 ビットのスクロールバー値を対応させる。</summary>
    public static class ScrollMapper
    {
        public const int Max = 1_000_000_000;

        public static int ToScroll(long row, long rowCount)
        {
            if (rowCount <= 1 || row <= 0) return 0;
            long last = rowCount - 1;
            if (row >= last) row = last;
            if (last <= Max) return (int)row;
            return (int)Math.Min(Max, Math.Floor(row * (double)Max / last));
        }

        public static long ToRow(int scroll, long rowCount)
        {
            if (rowCount <= 1 || scroll <= 0) return 0;
            long last = rowCount - 1;
            if (last <= Max) return Math.Min(scroll, last);
            if (scroll >= Max) return last;
            return Math.Min(last, (long)Math.Floor(scroll * (double)last / Max));
        }
    }
}
