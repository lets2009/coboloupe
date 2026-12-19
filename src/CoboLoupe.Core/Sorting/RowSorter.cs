using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Filtering;

namespace CoboLoupe.Core.Sorting
{
    /// <summary>表示中の行をキーで並べ替える。結果は表示の行の一覧（FilterResult）として返す。</summary>
    public static class RowSorter
    {
        public const long MaxRows = 20_000_000;
        private const long MaxKeyBytes = 0x7FFFFFC7; // 1 本の byte 配列の上限
        private const int ChunkRows = 65536;

        /// <summary>並べ替えられる件数か。だめなら画面に出す文言を返す。</summary>
        public static string? CheckSize(long count, IReadOnlyList<SortKey> keys)
        {
            long w = SortKeyEncoder.Width(keys);
            if (count > MaxRows || count * w > MaxKeyBytes) return $"先に絞り込んでください（{count:N0} 件）";
            return null;
        }

        /// <param name="rowSelector">表示の i 番目 → 元の行番号。null なら i そのもの。</param>
        /// <param name="progress">0〜1。</param>
        public static Task<FilterResult> SortAsync(DataDocument doc, Func<long, long>? rowSelector, long count, IReadOnlyList<SortKey> keys,
            IProgress<double>? progress, CancellationToken ct)
        {
            var err = CheckSize(count, keys);
            if (err != null) throw new ArgumentOutOfRangeException(nameof(count), err);
            var keyList = new List<SortKey>(keys);
            IDisposable lease = doc.AcquireReader();
            return Task.Run(() =>
            {
                using (lease)
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, doc.Closing))
                    return Run(doc, rowSelector, count, keyList, progress, linked.Token);
            });
        }

        private static FilterResult Run(DataDocument doc, Func<long, long>? sel, long count, List<SortKey> keys, IProgress<double>? progress, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (sel == null)
            {
                // 全件を並べるときは、行順ファイルの件数を数え終わるのを待ってから全件を対象にする
                while (!doc.Source.IsCountFinal) { ct.ThrowIfCancellationRequested(); Thread.Sleep(20); }
                doc.Edits.SourceCountGrew(doc.Source.Count);
                count = doc.RowCount;
                var tooMany = CheckSize(count, keys);
                if (tooMany != null) throw new InvalidOperationException(tooMany);
            }
            int n = (int)count;
            int w = SortKeyEncoder.Width(keys);
            var rows = new long[n];
            var keyBytes = new byte[(long)n * w];
            int chunks = (n + ChunkRows - 1) / ChunkRows;
            int done = 0;
            Parallel.For(0, chunks, new ParallelOptions { CancellationToken = ct }, c =>
            {
                int from = c * ChunkRows, to = Math.Min(n, from + ChunkRows);
                for (int i = from; i < to; i++)
                {
                    if (((i - from) & 4095) == 0) ct.ThrowIfCancellationRequested();
                    long row = sel == null ? i : sel(i);
                    rows[i] = row;
                    SortKeyEncoder.Encode(keys, doc.ReadRow(row).Span, new Span<byte>(keyBytes, i * w, w));
                }
                progress?.Report(0.5 * Interlocked.Increment(ref done) / chunks);
            });
            ct.ThrowIfCancellationRequested();

            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            int compares = 0;
            try
            {
                Array.Sort(order, (a, b) =>
                {
                    if ((++compares & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                    int r = new ReadOnlySpan<byte>(keyBytes, a * w, w).SequenceCompareTo(new ReadOnlySpan<byte>(keyBytes, b * w, w));
                    return r != 0 ? r : a.CompareTo(b); // 同じキーは元の順（安定）
                });
            }
            catch (InvalidOperationException ex) when (ex.InnerException is OperationCanceledException oce)
            {
                // Array.Sort は比較中の例外を包んで投げ直す
                throw oce;
            }
            ct.ThrowIfCancellationRequested();
            progress?.Report(1.0);
            return FilterResult.FromRows(Ordered(order, rows), doc.RowCount);
        }

        private static IEnumerable<long> Ordered(int[] order, long[] rows)
        {
            foreach (var i in order) yield return rows[i];
        }
    }
}
