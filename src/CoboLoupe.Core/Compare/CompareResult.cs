using System;
using System.Threading;

namespace CoboLoupe.Core.Compare
{
    /// <summary>違いの種類。変更＝両方にあって中身が違う、追加＝B だけ、削除＝A だけ。</summary>
    public enum DiffKind { Changed, Added, Deleted }

    /// <summary>違い 1 件。無い側の行番号は -1（どちらも 0 始まり）。</summary>
    public readonly struct DiffEntry
    {
        public DiffEntry(DiffKind kind, long aRow, long bRow) { Kind = kind; ARow = aRow; BRow = bRow; }
        public DiffKind Kind { get; }
        public long ARow { get; }
        public long BRow { get; }
    }

    /// <summary>比較の結果（違いの行の一覧と件数）。比べている途中も読める。</summary>
    public sealed class CompareResult
    {
        private const int BlockSize = 65536;
        private volatile DiffEntry[][] _blocks = new DiffEntry[16][];
        private long _count, _same, _changed, _added, _deleted, _scanned, _total;
        private volatile bool _complete, _cancelled, _stoppedAtLimit;
        private readonly ManualResetEventSlim _done = new ManualResetEventSlim(false);

        public long Count => Interlocked.Read(ref _count);
        public long SameCount => Interlocked.Read(ref _same);
        public long ChangedCount => Interlocked.Read(ref _changed);
        public long AddedCount => Interlocked.Read(ref _added);
        public long DeletedCount => Interlocked.Read(ref _deleted);
        /// <summary>読んだ行数（A と B の合計）と、全部の行数。</summary>
        public long Scanned => Interlocked.Read(ref _scanned);
        public long Total => Interlocked.Read(ref _total);
        public bool IsComplete => _complete;
        public bool IsCancelled => _cancelled;
        public bool StoppedAtLimit => _stoppedAtLimit;
        /// <summary>キーの順番違反などで止めたときの説明。</summary>
        public string? Error { get; private set; }
        public bool IsFinished => _done.IsSet;
        /// <summary>比べ始めたときの A の行の並び（EditSet.StructureVersion）。行の追加・削除で結果は古くなる。</summary>
        public int AStructureVersion { get; internal set; }
        public event EventHandler? Updated;

        public DiffEntry Get(long i)
        {
            if (i < 0 || i >= Count) throw new ArgumentOutOfRangeException(nameof(i));
            return _blocks[i / BlockSize][i % BlockSize];
        }

        public bool Wait(TimeSpan timeout) => _done.Wait(timeout);

        internal void AddSame() => Interlocked.Increment(ref _same);

        internal void AddDiff(DiffEntry e)
        {
            long n = Count;
            int bi = (int)(n / BlockSize);
            var blocks = _blocks;
            if (bi >= blocks.Length)
            {
                var bigger = new DiffEntry[blocks.Length * 2][];
                Array.Copy(blocks, bigger, blocks.Length);
                _blocks = blocks = bigger;
            }
            if (blocks[bi] == null) blocks[bi] = new DiffEntry[BlockSize];
            blocks[bi][n % BlockSize] = e;
            switch (e.Kind)
            {
                case DiffKind.Changed: Interlocked.Increment(ref _changed); break;
                case DiffKind.Added: Interlocked.Increment(ref _added); break;
                default: Interlocked.Increment(ref _deleted); break;
            }
            Interlocked.Exchange(ref _count, n + 1);
        }

        internal void SetProgress(long scanned, long total)
        {
            Interlocked.Exchange(ref _scanned, scanned);
            Interlocked.Exchange(ref _total, total);
        }

        internal void RaiseUpdated() => Updated?.Invoke(this, EventArgs.Empty);

        internal void Finish(bool cancelled, bool stoppedAtLimit, string? error)
        {
            Error = error;
            _cancelled = cancelled;
            _stoppedAtLimit = stoppedAtLimit;
            _complete = !cancelled && !stoppedAtLimit && error == null;
            _done.Set();
            RaiseUpdated();
        }
    }
}
