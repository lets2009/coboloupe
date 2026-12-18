using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CoboLoupe.Core.Fields;

namespace CoboLoupe.Core.Editing
{
    /// <summary>行の参照：元ファイルのレコード番号か、追加（複製）した行の番号。</summary>
    public readonly struct RowRef
    {
        public long SourceIndex { get; }
        public int InsertedId { get; }
        public bool IsInserted => SourceIndex < 0;
        public RowRef(long sourceIndex, int insertedId) { SourceIndex = sourceIndex; InsertedId = insertedId; }
        internal long Key => IsInserted ? -1L - InsertedId : SourceIndex;
    }

    /// <summary>
    /// 編集内容（差分）。元ファイルには触れない。
    /// 行の並びはピーステーブル（元ファイルの範囲と追加行の並び）、値の変更はレコード単位のパッチで持つ。
    /// 読み取りは並列に呼ばれてよい（状態は差し替え式）。状態の書き換えは _gate で直列化する
    /// （件数の増加は索引・絞り込みのスレッドから来る）。
    /// </summary>
    public sealed class EditSet
    {
        private readonly struct Piece
        {
            public readonly long Start;     // 元ファイルの先頭番号（追加行は -1）
            public readonly long Count;
            public readonly int InsertedId;
            public Piece(long start, long count, int insertedId) { Start = start; Count = count; InsertedId = insertedId; }
            public bool IsInserted => Start < 0;
        }

        private sealed class Table
        {
            public readonly Piece[] Pieces;
            public readonly long[] Prefix; // Prefix[i] = Pieces[i] の先頭の行番号
            public readonly long Total;
            public readonly long SourceCountAtBuild;
            public Table(Piece[] pieces, long sourceCount)
            {
                Pieces = pieces;
                Prefix = new long[pieces.Length];
                long t = 0;
                for (int i = 0; i < pieces.Length; i++) { Prefix[i] = t; t += pieces[i].Count; }
                Total = t;
                SourceCountAtBuild = sourceCount;
            }
        }

        internal sealed class Patch
        {
            public readonly byte[] Record;
            public readonly (int Offset, int Length)[] Ranges;
            public Patch(byte[] record, (int, int)[] ranges) { Record = record; Ranges = ranges; }
        }

        private sealed class Op
        {
            public Table? TableBefore, TableAfter;
            public readonly List<(long Key, Patch? Before, Patch? After)> Patches = new List<(long, Patch?, Patch?)>();
        }

        private volatile Table _table;
        private long _sourceCount;
        private int _nextInsertedId;
        private int _structureVersion;
        private readonly object _gate = new object();
        private readonly ConcurrentDictionary<long, Patch> _patches = new ConcurrentDictionary<long, Patch>();
        private readonly Stack<Op> _undo = new Stack<Op>();
        private readonly Stack<Op> _redo = new Stack<Op>();

        public event EventHandler? Changed;
        /// <summary>元ファイルの件数が増えた（索引作成中）。編集ではないので Changed は出さない。</summary>
        public event EventHandler? SourceGrew;
        /// <summary>行の並び（削除・複製・その取り消し）が変わるたびに増える。件数の増加では変わらない。</summary>
        public int StructureVersion => Volatile.Read(ref _structureVersion);

        public EditSet(long sourceCount)
        {
            _sourceCount = sourceCount;
            _table = new Table(sourceCount > 0 ? new[] { new Piece(0, sourceCount, -1) } : new Piece[0], sourceCount);
        }

        public long RowCount => _table.Total;
        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;
        public int ChangedRecordCount => _patches.Keys.Count(k => k >= 0);
        public long DeletedCount { get { var t = _table; return t.SourceCountAtBuild - t.Pieces.Where(p => !p.IsInserted).Sum(p => p.Count); } }
        public int InsertedCount => _table.Pieces.Count(p => p.IsInserted);
        public bool HasChanges => ChangedRecordCount > 0 || DeletedCount > 0 || InsertedCount > 0;

        public RowRef Resolve(long row)
        {
            var t = _table;
            if (row < 0 || row >= t.Total) throw new ArgumentOutOfRangeException(nameof(row));
            int i = Array.BinarySearch(t.Prefix, row);
            if (i < 0) i = ~i - 1;
            var p = t.Pieces[i];
            return p.IsInserted ? new RowRef(-1, p.InsertedId) : new RowRef(p.Start + (row - t.Prefix[i]), 0);
        }

        public bool TryGetPatched(RowRef r, out byte[] record)
        {
            if (_patches.TryGetValue(r.Key, out var p)) { record = p.Record; return true; }
            record = Array.Empty<byte>();
            return false;
        }

        public bool IsRowEdited(long row) => _patches.ContainsKey(Resolve(row).Key);

        public bool IsFieldEdited(long row, FieldDef f)
        {
            var r = Resolve(row);
            if (!_patches.TryGetValue(r.Key, out var p)) return false;
            if (r.IsInserted) return true;
            foreach (var (off, len) in p.Ranges)
                if (off < f.End && f.Offset < off + len) return true;
            return false;
        }

        /// <summary>項目の値を書き換える。currentRecord は今の行の内容（改行を除く実際のバイト）。</summary>
        public void SetField(long row, FieldDef f, byte[] bytes, ReadOnlySpan<byte> currentRecord)
        {
            if (bytes.Length != f.Length) throw new ArgumentException("項目の長さと値の長さが違います");
            var current = currentRecord.ToArray();
            Commit(() => BuildSetField(row, f, bytes, current));
        }

        private Op BuildSetField(long row, FieldDef f, byte[] bytes, byte[] currentRecord)
        {
            var key = Resolve(row).Key;
            _patches.TryGetValue(key, out var before);
            var baseRec = before?.Record ?? currentRecord;
            var rec = new byte[Math.Max(baseRec.Length, f.End)];
            baseRec.CopyTo(rec, 0);
            for (int i = baseRec.Length; i < f.Offset; i++) rec[i] = 0x20;
            Buffer.BlockCopy(bytes, 0, rec, f.Offset, bytes.Length);
            var ranges = (before?.Ranges ?? new (int, int)[0]).Concat(new[] { (f.Offset, f.Length) }).ToArray();
            var after = new Patch(rec, ranges);
            var op = new Op();
            op.Patches.Add((key, before, after));
            return op;
        }

        public void DeleteRows(IReadOnlyList<long> rows)
        {
            if (rows.Count == 0) return;
            Commit(() => BuildDelete(rows));
        }

        private Op BuildDelete(IReadOnlyList<long> rows)
        {
            var t = _table;
            var sorted = rows.Distinct().OrderBy(r => r).ToArray();
            var result = new List<Piece>(t.Pieces.Length + 4);
            int si = 0;
            for (int i = 0; i < t.Pieces.Length; i++)
            {
                var p = t.Pieces[i];
                long first = t.Prefix[i], last = first + p.Count; // [first, last)
                long cursor = first;
                while (si < sorted.Length && sorted[si] < last)
                {
                    long del = sorted[si];
                    if (del >= cursor)
                    {
                        if (del > cursor) result.Add(Sub(p, cursor - first, del - cursor));
                        cursor = del + 1;
                    }
                    si++;
                }
                if (cursor < last) result.Add(Sub(p, cursor - first, last - cursor));
            }
            // 追加行の内容（パッチ）は削除後も残す。元に戻すときに必要になる。
            // 新しい表は元の表と同じ件数の時点で作る（その後に増えた分は Apply の Extend で足す）
            return new Op { TableBefore = t, TableAfter = new Table(Merge(result), t.SourceCountAtBuild) };
        }

        private static Piece Sub(Piece p, long offset, long count) =>
            p.IsInserted ? p : new Piece(p.Start + offset, count, -1);

        private static Piece[] Merge(List<Piece> list)
        {
            var merged = new List<Piece>(list.Count);
            foreach (var p in list)
            {
                if (p.Count <= 0) continue;
                if (merged.Count > 0)
                {
                    var last = merged[merged.Count - 1];
                    if (!last.IsInserted && !p.IsInserted && last.Start + last.Count == p.Start)
                    {
                        merged[merged.Count - 1] = new Piece(last.Start, last.Count + p.Count, -1);
                        continue;
                    }
                }
                merged.Add(p);
            }
            return merged.ToArray();
        }

        /// <summary>row の直後に、同じ内容（currentRecord）の行を追加する。</summary>
        public void DuplicateRow(long row, ReadOnlySpan<byte> currentRecord)
        {
            var copy = currentRecord.ToArray();
            Commit(() => BuildDuplicate(row, copy));
        }

        private Op BuildDuplicate(long row, byte[] currentRecord)
        {
            var t = _table;
            if (row < 0 || row >= t.Total) throw new ArgumentOutOfRangeException(nameof(row));
            int id = _nextInsertedId++;
            var result = new List<Piece>(t.Pieces.Length + 2);
            for (int i = 0; i < t.Pieces.Length; i++)
            {
                var p = t.Pieces[i];
                long first = t.Prefix[i];
                if (row >= first && row < first + p.Count)
                {
                    long split = row - first + 1;
                    if (p.IsInserted) result.Add(p);
                    else result.Add(new Piece(p.Start, split, -1));
                    result.Add(new Piece(-1, 1, id));
                    if (!p.IsInserted && split < p.Count) result.Add(new Piece(p.Start + split, p.Count - split, -1));
                }
                else result.Add(p);
            }
            var op = new Op { TableBefore = t, TableAfter = new Table(result.ToArray(), t.SourceCountAtBuild) };
            long key = -1L - id;
            op.Patches.Add((key, null, new Patch(currentRecord, new (int, int)[0])));
            return op;
        }

        /// <summary>行順ファイルの索引作成中に件数が増えたら呼ぶ。</summary>
        public void SourceCountGrew(long newCount)
        {
            lock (_gate)
            {
                if (newCount <= _sourceCount) return;
                _sourceCount = newCount;
                _table = Extend(_table);
            }
            SourceGrew?.Invoke(this, EventArgs.Empty);
        }

        private Table Extend(Table t)
        {
            if (t.SourceCountAtBuild >= _sourceCount) return t;
            var list = t.Pieces.ToList();
            list.Add(new Piece(t.SourceCountAtBuild, _sourceCount - t.SourceCountAtBuild, -1));
            return new Table(Merge(list), _sourceCount);
        }

        /// <summary>操作を組み立てて適用する。組み立てから適用まで _gate の中で行う（件数の増加と競合させない）。</summary>
        private void Commit(Func<Op> build)
        {
            lock (_gate)
            {
                var op = build();
                Apply(op, forward: true);
                _undo.Push(op);
                _redo.Clear();
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public bool Undo()
        {
            lock (_gate)
            {
                if (_undo.Count == 0) return false;
                var op = _undo.Pop();
                Apply(op, forward: false);
                _redo.Push(op);
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        public bool Redo()
        {
            lock (_gate)
            {
                if (_redo.Count == 0) return false;
                var op = _redo.Pop();
                Apply(op, forward: true);
                _undo.Push(op);
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        private void Apply(Op op, bool forward)
        {
            foreach (var (key, before, after) in op.Patches)
            {
                var v = forward ? after : before;
                if (v == null) _patches.TryRemove(key, out _); else _patches[key] = v;
            }
            var table = forward ? op.TableAfter : op.TableBefore;
            if (table != null) { _table = Extend(table); Interlocked.Increment(ref _structureVersion); }
        }

        /// <summary>編集（値の変更・追加）した行の行番号を昇順に返す。</summary>
        public IEnumerable<long> EditedRowNumbers()
        {
            var t = _table;
            var sourceKeys = _patches.Keys.Where(k => k >= 0).OrderBy(k => k).ToArray();
            for (int i = 0; i < t.Pieces.Length; i++)
            {
                var p = t.Pieces[i];
                if (p.IsInserted) { yield return t.Prefix[i]; continue; }
                int lo = Array.BinarySearch(sourceKeys, p.Start);
                if (lo < 0) lo = ~lo;
                for (int k = lo; k < sourceKeys.Length && sourceKeys[k] < p.Start + p.Count; k++)
                    yield return t.Prefix[i] + (sourceKeys[k] - p.Start);
            }
        }
    }
}
