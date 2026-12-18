using System;
using System.Collections.Generic;
using System.Threading;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Core.Editing
{
    /// <summary>開いているデータ一式（元ファイル＋レイアウト＋編集差分）の窓口。</summary>
    public sealed class DataDocument : IDisposable
    {
        public IRecordSource Source { get; }
        public LayoutSet Layouts { get; }
        public EditSet Edits { get; }
        public LayoutSelector? Selector { get; set; }
        /// <summary>レコードを読むのに必要な最小のバッファ長。</summary>
        public int BufferLength { get; }

        [ThreadStatic] private static byte[]? _tls;

        public DataDocument(IRecordSource source, LayoutSet layouts)
        {
            Source = source;
            Layouts = layouts;
            BufferLength = Math.Max(1, Math.Max(source.RecordLength, layouts.MaxLength));
            Edits = new EditSet(source.Count);
            source.CountChanged += (_, __) => Edits.SourceCountGrew(source.Count);
            if (source.Count > Edits.RowCount) Edits.SourceCountGrew(source.Count);
        }

        public long RowCount => Edits.RowCount;

        /// <summary>行順ファイルの索引作成が終わるまで待つ（主にテスト・書き出し前）。</summary>
        public void WaitForIndex()
        {
            while (!Source.IsCountFinal) Thread.Sleep(5);
            Edits.SourceCountGrew(Source.Count);
        }

        private byte[] Buffer()
        {
            var b = _tls;
            if (b == null || b.Length < BufferLength) _tls = b = new byte[BufferLength];
            return b;
        }

        /// <summary>行の内容を buffer に写し、写した長さを返す（buffer の長さまで）。</summary>
        public int GetRecord(long row, Span<byte> buffer)
        {
            var r = Edits.Resolve(row);
            if (Edits.TryGetPatched(r, out var rec))
            {
                int n = Math.Min(rec.Length, buffer.Length);
                rec.AsSpan(0, n).CopyTo(buffer);
                return n;
            }
            return Source.ReadRecord(r.SourceIndex, buffer);
        }

        /// <summary>行の実際のバイト列（長い行も切らずに全部）。</summary>
        public byte[] GetRecordBytes(long row)
        {
            var r = Edits.Resolve(row);
            if (Edits.TryGetPatched(r, out var rec)) return rec;
            var buf = new byte[Source.GetRecordLength(r.SourceIndex)];
            Source.ReadRecord(r.SourceIndex, buf);
            return buf;
        }

        /// <summary>
        /// 画面・絞り込み用に行を読む。返す Memory はこのスレッド専用の一時領域で、次の呼び出しで上書きされる。
        /// </summary>
        public ReadOnlyMemory<byte> ReadRow(long row)
        {
            var b = Buffer();
            int n = GetRecord(row, b);
            return new ReadOnlyMemory<byte>(b, 0, n);
        }

        public CellValue GetCell(long row, ColumnDef c) => FieldCodec.Decode(c.Field, ReadRow(row).Span);

        public bool TrySetCell(long row, ColumnDef c, string text, out string? error)
        {
            var f = c.Field;
            if (Source.Format != FileFormat.LineSequential && f.End > Source.RecordLength)
            {
                error = $"この項目（位置 {f.Offset + 1}〜{f.End}）はレコード長 {Source.RecordLength} バイトを超えるため編集できません。レコード長の指定を確認してください。";
                return false;
            }
            var current = GetRecordBytes(row);
            // 表示どおりの値のまま確定したときは何もしない（符号の表し方や空白の種類などを勝手に正規化しない）
            if (FieldCodec.Decode(f, current).Text == text) { error = null; return true; }
            if (!FieldCodec.TryEncode(f, text, out var bytes, out error)) return false;
            Edits.SetField(row, f, bytes, current);
            return true;
        }

        public void DeleteRows(IReadOnlyList<long> rows) => Edits.DeleteRows(rows);

        public void DuplicateRow(long row) => Edits.DuplicateRow(row, GetRecordBytes(row));

        /// <summary>切り替え規則で決まる解釈の添字。規則がなければ -1。</summary>
        public int LayoutOf(long row) => Selector?.Select(ReadRow(row).Span) ?? -1;

        // ---- 背景で読んでいる処理（絞り込み・書き出し）が終わるまで閉じない ----
        private readonly CancellationTokenSource _closing = new CancellationTokenSource();
        private readonly object _readersGate = new object();
        private int _readers;
        private bool _disposed;

        /// <summary>閉じ始めたら取り消される。背景処理はこれと自分の取り消しを両方見る。</summary>
        public CancellationToken Closing => _closing.Token;

        /// <summary>背景で読む処理の開始時に取り、終了時に Dispose する。閉じた後なら ObjectDisposedException。</summary>
        public IDisposable AcquireReader()
        {
            lock (_readersGate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(DataDocument));
                _readers++;
            }
            return new ReaderLease(this);
        }

        private sealed class ReaderLease : IDisposable
        {
            private DataDocument? _doc;
            public ReaderLease(DataDocument doc) => _doc = doc;
            public void Dispose()
            {
                var d = Interlocked.Exchange(ref _doc, null);
                if (d == null) return;
                lock (d._readersGate) { d._readers--; Monitor.PulseAll(d._readersGate); }
            }
        }

        public void Dispose()
        {
            lock (_readersGate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            _closing.Cancel();
            lock (_readersGate)
            {
                while (_readers > 0) Monitor.Wait(_readersGate);
            }
            Source.Dispose();
            _closing.Dispose();
        }
    }
}
