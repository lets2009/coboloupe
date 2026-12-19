using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Sorting;

namespace CoboLoupe.Core.Compare
{
    /// <summary>
    /// 開いているデータ（A、未書き出しの編集を含む）と別のファイル（B）を端から突き合わせる。
    /// キーなし：i 行目どうし。キーあり：両方がキーの昇順に並んでいる前提で突き合わせ、同じキーは出てきた順に 1 対 1。
    /// 中身はレコードのバイト全体で比べる。メモリは違いの一覧のぶんだけ使う。
    /// </summary>
    public static class DataComparer
    {
        public const long MaxDiffs = 10_000_000;

        /// <param name="b">読み取り専用のソース。比較が終わる（Wait が返る）まで閉じないこと。</param>
        /// <param name="keys">null か空なら行の順番どおり。Descending は使わない（常に昇順として突き合わせる）。</param>
        public static CompareResult Start(DataDocument a, IRecordSource b, IReadOnlyList<SortKey>? keys, CancellationToken ct, long maxDiffs = MaxDiffs)
        {
            var result = new CompareResult { AStructureVersion = a.Edits.StructureVersion };
            IDisposable lease;
            try { lease = a.AcquireReader(); }
            catch (ObjectDisposedException) { result.Finish(true, false, null); return result; }
            var keyList = new List<SortKey>();
            if (keys != null) foreach (var k in keys) keyList.Add(k with { Descending = false });
            Task.Run(() =>
            {
                using (lease)
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, a.Closing))
                {
                    try
                    {
                        new Runner(a, b, keyList, result, maxDiffs, linked.Token).Run();
                    }
                    catch (OperationCanceledException) { result.Finish(true, false, null); }
                    catch (Exception ex) { result.Finish(false, false, "エラー: " + ex.Message); }
                }
            });
            return result;
        }

        private sealed class LimitReached : Exception { }
        private sealed class OutOfOrder : Exception { public OutOfOrder(string m) : base(m) { } }

        private sealed class Runner
        {
            private readonly DataDocument _a;
            private readonly IRecordSource _b;
            private readonly List<SortKey> _keys;
            private readonly CompareResult _r;
            private readonly long _max;
            private readonly CancellationToken _ct;
            private readonly byte[] _bufA, _bufB;
            private int _lenA, _lenB;
            private readonly Stopwatch _sw = Stopwatch.StartNew();
            private long _steps, _nA, _nB;

            public Runner(DataDocument a, IRecordSource b, List<SortKey> keys, CompareResult r, long max, CancellationToken ct)
            {
                _a = a; _b = b; _keys = keys; _r = r; _max = max; _ct = ct;
                int len = Math.Max(a.BufferLength, b.RecordLength);
                _bufA = new byte[len];
                _bufB = new byte[len];
            }

            public void Run()
            {
                _ct.ThrowIfCancellationRequested();
                // 行順ファイルは件数が決まるまで待つ
                while (!_a.Source.IsCountFinal || !_b.IsCountFinal) { _ct.ThrowIfCancellationRequested(); Thread.Sleep(20); }
                _a.Edits.SourceCountGrew(_a.Source.Count);
                _nA = _a.RowCount;
                _nB = _b.Count;
                try
                {
                    if (_keys.Count == 0) ByOrder(); else ByKey();
                }
                catch (LimitReached) { _r.SetProgress(_r.Scanned, _nA + _nB); _r.Finish(false, true, null); return; }
                catch (OutOfOrder ex) { _r.Finish(false, false, ex.Message); return; }
                _r.SetProgress(_nA + _nB, _nA + _nB);
                _r.Finish(false, false, null);
            }

            private void ReadA(long i) => _lenA = _a.GetRecord(i, _bufA);
            private void ReadB(long j) => _lenB = _b.ReadRecord(j, _bufB);

            private bool SameRecord() => _lenA == _lenB && new ReadOnlySpan<byte>(_bufA, 0, _lenA).SequenceEqual(new ReadOnlySpan<byte>(_bufB, 0, _lenB));

            private void Diff(DiffKind kind, long ai, long bj)
            {
                if (_r.Count >= _max) throw new LimitReached();
                _r.AddDiff(new DiffEntry(kind, ai, bj));
            }

            private void Step(long i, long j)
            {
                if ((++_steps & 4095) != 0) return;
                _ct.ThrowIfCancellationRequested();
                _r.SetProgress(i + j, _nA + _nB);
                if (_sw.ElapsedMilliseconds >= 200) { _sw.Restart(); _r.RaiseUpdated(); }
            }

            private void ByOrder()
            {
                long common = Math.Min(_nA, _nB);
                for (long i = 0; i < common; i++)
                {
                    Step(i, i);
                    ReadA(i); ReadB(i);
                    if (SameRecord()) _r.AddSame(); else Diff(DiffKind.Changed, i, i);
                }
                for (long i = common; i < _nA; i++) { Step(i, common); Diff(DiffKind.Deleted, i, -1); }
                for (long j = common; j < _nB; j++) { Step(_nA, j); Diff(DiffKind.Added, -1, j); }
            }

            private void ByKey()
            {
                int w = SortKeyEncoder.Width(_keys);
                byte[] keyA = new byte[w], keyB = new byte[w], prevA = new byte[w], prevB = new byte[w];
                long i = 0, j = 0;
                if (i < _nA) LoadA(i, keyA, prevA, w);
                if (j < _nB) LoadB(j, keyB, prevB, w);
                while (i < _nA && j < _nB)
                {
                    Step(i, j);
                    int c = new ReadOnlySpan<byte>(keyA).SequenceCompareTo(keyB);
                    if (c == 0)
                    {
                        if (SameRecord()) _r.AddSame(); else Diff(DiffKind.Changed, i, j);
                        if (++i < _nA) LoadA(i, keyA, prevA, w);
                        if (++j < _nB) LoadB(j, keyB, prevB, w);
                    }
                    else if (c < 0)
                    {
                        Diff(DiffKind.Deleted, i, -1);
                        if (++i < _nA) LoadA(i, keyA, prevA, w);
                    }
                    else
                    {
                        Diff(DiffKind.Added, -1, j);
                        if (++j < _nB) LoadB(j, keyB, prevB, w);
                    }
                }
                for (; i < _nA; i++) { Step(i, j); Diff(DiffKind.Deleted, i, -1); }
                for (; j < _nB; j++) { Step(i, j); Diff(DiffKind.Added, -1, j); }
            }

            private void LoadA(long i, byte[] key, byte[] prev, int w)
            {
                ReadA(i);
                Load(new ReadOnlySpan<byte>(_bufA, 0, _lenA), i, key, prev, "A");
            }

            private void LoadB(long j, byte[] key, byte[] prev, int w)
            {
                ReadB(j);
                Load(new ReadOnlySpan<byte>(_bufB, 0, _lenB), j, key, prev, "B");
            }

            /// <summary>キーを作り、前の行のキーより小さければ（順番が逆なら）止める。</summary>
            private void Load(ReadOnlySpan<byte> rec, long row, byte[] key, byte[] prev, string side)
            {
                Buffer.BlockCopy(key, 0, prev, 0, key.Length);
                SortKeyEncoder.Encode(_keys, rec, key);
                if (row > 0 && new ReadOnlySpan<byte>(key).SequenceCompareTo(prev) < 0)
                    throw new OutOfOrder($"{side} の {row + 1:N0} 行目でキーの順番が逆になっています。並べ替えて書き出したファイル同士で比べてください");
            }
        }
    }
}
