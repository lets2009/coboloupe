using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using CoboLoupe.Core.Editing;

namespace CoboLoupe.Core.Filtering
{
    /// <summary>絞り込み結果（一致した行番号の昇順リスト）。走査中も読める。</summary>
    public sealed class FilterResult
    {
        private const int BlockSize = 65536;
        private volatile long[][] _blocks = new long[16][];
        private long _count;
        private long _scanned;
        private long _total;
        private volatile bool _complete, _cancelled;
        private readonly ManualResetEventSlim _done = new ManualResetEventSlim(false);

        public long Count => Interlocked.Read(ref _count);
        public long ScannedRows => Interlocked.Read(ref _scanned);
        public long TotalRows => Interlocked.Read(ref _total);
        public bool IsComplete => _complete;
        public bool IsCancelled => _cancelled;
        public Exception? Error { get; private set; }
        public event EventHandler? Updated;

        public long GetRow(long i)
        {
            if (i < 0 || i >= Count) throw new ArgumentOutOfRangeException(nameof(i));
            return _blocks[i / BlockSize][i % BlockSize];
        }

        public bool Wait(TimeSpan timeout) => _done.Wait(timeout);

        public static FilterResult FromRows(IEnumerable<long> rows, long totalRows)
        {
            var r = new FilterResult();
            foreach (var x in rows) r.Append(x);
            r.SetProgress(totalRows, totalRows);
            r.Finish(cancelled: false, null);
            return r;
        }

        internal void Append(long row)
        {
            long n = Count;
            int bi = (int)(n / BlockSize);
            var blocks = _blocks;
            if (bi >= blocks.Length)
            {
                var bigger = new long[blocks.Length * 2][];
                Array.Copy(blocks, bigger, blocks.Length);
                _blocks = blocks = bigger;
            }
            if (blocks[bi] == null) blocks[bi] = new long[BlockSize];
            blocks[bi][n % BlockSize] = row;
            Interlocked.Exchange(ref _count, n + 1);
        }

        internal void SetProgress(long scanned, long total)
        {
            Interlocked.Exchange(ref _scanned, scanned);
            Interlocked.Exchange(ref _total, total);
        }

        internal void RaiseUpdated() => Updated?.Invoke(this, EventArgs.Empty);

        internal void Finish(bool cancelled, Exception? error)
        {
            Error = error;
            _cancelled = cancelled;
            _complete = !cancelled && error == null;
            _done.Set();
            RaiseUpdated();
        }
    }

    /// <summary>全行をバックグラウンドで並列に走査する。結果は行番号の昇順に追加される。</summary>
    public static class FilterRunner
    {
        private const int ChunkRows = 65536;

        public static FilterResult Start(DataDocument doc, Func<ReadOnlyMemory<byte>, bool> predicate, CancellationToken ct)
        {
            var result = new FilterResult();
            IDisposable lease;
            try { lease = doc.AcquireReader(); }
            catch (ObjectDisposedException) { result.Finish(cancelled: true, null); return result; }
            Task.Run(() =>
            {
                // 閉じ始めたら止まる。読み終わるまで DataDocument.Dispose は待つ
                using (lease)
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, doc.Closing))
                    Run(doc, predicate, result, linked.Token);
            });
            return result;
        }

        private static void Run(DataDocument doc, Func<ReadOnlyMemory<byte>, bool> predicate, FilterResult result, CancellationToken ct)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                int par = Math.Max(1, Environment.ProcessorCount);
                // チャンクごとの一致行を入れる作業領域。使い回して大きな一時配列のごみを出さない
                var buffers = new long[par][];
                for (int i = 0; i < par; i++) buffers[i] = new long[ChunkRows];
                var counts = new int[par];
                long next = 0;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    long total = doc.RowCount;
                    if (next >= total)
                    {
                        if (doc.Source.IsCountFinal) { doc.Edits.SourceCountGrew(doc.Source.Count); if (next >= doc.RowCount) break; continue; }
                        Thread.Sleep(20);
                        continue;
                    }
                    // par 個のチャンクを並列に評価し、チャンク順に結果へ足す
                    int batch = (int)Math.Min(par, (total - next + ChunkRows - 1) / ChunkRows);
                    long batchStart = next;
                    Parallel.For(0, batch, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = par }, k =>
                    {
                        var buf = buffers[k];
                        int n = 0;
                        long from = batchStart + (long)k * ChunkRows;
                        long to = Math.Min(total, from + ChunkRows);
                        for (long row = from; row < to; row++)
                        {
                            if (((row - from) & 4095) == 0 && ct.IsCancellationRequested) return;
                            if (predicate(doc.ReadRow(row))) buf[n++] = row;
                        }
                        counts[k] = n;
                    });
                    ct.ThrowIfCancellationRequested();
                    for (int k = 0; k < batch; k++)
                    {
                        var buf = buffers[k];
                        for (int j = 0; j < counts[k]; j++) result.Append(buf[j]);
                    }
                    next = Math.Min(total, batchStart + (long)batch * ChunkRows);
                    result.SetProgress(next, Math.Max(total, doc.RowCount));
                    if (sw.ElapsedMilliseconds >= 200) { sw.Restart(); result.RaiseUpdated(); }
                }
                result.SetProgress(next, next);
                result.Finish(cancelled: false, null);
            }
            catch (OperationCanceledException) { result.Finish(cancelled: true, null); }
            catch (AggregateException ae) when (ae.InnerException is OperationCanceledException) { result.Finish(cancelled: true, null); }
            catch (Exception ex) { result.Finish(cancelled: false, ex); }
        }
    }
}
