using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace CoboLoupe.Core.Data
{
    /// <summary>
    /// 行順ファイル。改行位置の索引をバックグラウンドで作る。索引は 1,024 行ごとの開始位置だけを持つ（疎な索引）。
    /// </summary>
    public sealed class LineRecordSource : IRecordSource
    {
        private const int Stride = 1024;
        private const int StrideShift = 10;
        private const int SearchChunk = 64 * 1024 * 1024;

        private readonly MappedFile _file;
        private readonly long _dataEnd;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly ThreadLocal<long[]> _cursor = new ThreadLocal<long[]>(() => new long[] { -1, 0 });
        private volatile long[] _index = new long[1024];
        private long _count;
        private volatile bool _final;
        private volatile bool _crlf;
        private volatile bool _lastHasNewline = true;

        public string Path { get; }
        public FileFormat Format => FileFormat.LineSequential;
        public int RecordLength { get; }
        public long Count => Interlocked.Read(ref _count);
        public bool IsCountFinal => _final;
        public long TrailingBytes => 0;
        public byte[] Newline => _crlf ? new byte[] { 0x0D, 0x0A } : new byte[] { 0x0A };
        public bool HasEofMarker { get; }
        public bool LastLineHasNewline => _lastHasNewline;
        public event EventHandler? CountChanged;
        public Task IndexTask { get; }

        public LineRecordSource(string path, int recordLength)
        {
            Path = path;
            RecordLength = recordLength;
            _file = new MappedFile(path);
            long end = _file.Length;
            if (end > 0 && _file[end - 1] == 0x1A) { HasEofMarker = true; end--; }
            _dataEnd = end;
            IndexTask = Task.Run(() => BuildIndex(_cts.Token));
        }

        private void BuildIndex(CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            long pos = 0, lines = 0;
            bool newlineKnown = false;
            try
            {
                while (pos < _dataEnd)
                {
                    ct.ThrowIfCancellationRequested();
                    if ((lines & (Stride - 1)) == 0) AddIndex(lines >> StrideShift, pos);
                    long lf = FindLf(pos);
                    if (lf < 0)
                    {
                        _lastHasNewline = false;
                        Interlocked.Exchange(ref _count, lines + 1);
                        break;
                    }
                    if (!newlineKnown) { _crlf = lf > 0 && _file[lf - 1] == 0x0D; newlineKnown = true; }
                    pos = lf + 1;
                    lines++;
                    if ((lines & 0xFFFF) == 0)
                    {
                        Interlocked.Exchange(ref _count, lines);
                        if (sw.ElapsedMilliseconds > 200) { sw.Restart(); CountChanged?.Invoke(this, EventArgs.Empty); }
                    }
                    else if (pos >= _dataEnd) Interlocked.Exchange(ref _count, lines);
                }
            }
            catch (OperationCanceledException) { return; }
            _final = true;
            CountChanged?.Invoke(this, EventArgs.Empty);
        }

        private void AddIndex(long slot, long pos)
        {
            var idx = _index;
            if (slot >= idx.Length)
            {
                var bigger = new long[idx.Length * 2];
                Array.Copy(idx, bigger, idx.Length);
                bigger[slot] = pos;
                _index = bigger;
            }
            else idx[slot] = pos;
        }

        private long FindLf(long from)
        {
            long p = from;
            while (p < _dataEnd)
            {
                int n = (int)Math.Min(SearchChunk, _dataEnd - p);
                int i = _file.Span(p, n).IndexOf((byte)0x0A);
                if (i >= 0) return p + i;
                p += n;
            }
            return -1;
        }

        private long StartOf(long index)
        {
            if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
            var cur = _cursor.Value!;
            long pos, at;
            if (cur[0] >= 0 && cur[0] <= index && index - cur[0] < Stride) { at = cur[0]; pos = cur[1]; }
            else { at = (index >> StrideShift) << StrideShift; pos = _index[index >> StrideShift]; }
            while (at < index)
            {
                long lf = FindLf(pos);
                pos = lf + 1;
                at++;
            }
            cur[0] = index; cur[1] = pos;
            return pos;
        }

        private (long Start, int Length) Locate(long index)
        {
            long start = StartOf(index);
            long lf = FindLf(start);
            long end = lf < 0 ? _dataEnd : lf;
            if (lf >= 0 && end > start && _file[end - 1] == 0x0D) end--;
            long len = end - start;
            if (len > int.MaxValue) throw new InvalidOperationException("1 行が長すぎます");
            return (start, (int)len);
        }

        public int GetRecordLength(long index) => Locate(index).Length;

        public int ReadRecord(long index, Span<byte> buffer)
        {
            var (start, len) = Locate(index);
            int n = Math.Min(len, buffer.Length);
            _file.Span(start, n).CopyTo(buffer);
            return n;
        }

        public bool IsLongLine(long index) => Locate(index).Length > RecordLength;

        public int TerminatorLength(long index)
        {
            var (start, len) = Locate(index);
            long end = start + len;
            if (end >= _dataEnd) return 0;
            return _file[end] == 0x0D ? 2 : 1;
        }

        public byte[] ReadTrailingBytes() => Array.Empty<byte>();

        public void Dispose()
        {
            _cts.Cancel();
            try { IndexTask.Wait(2000); } catch (AggregateException) { }
            _file.Dispose();
            _cursor.Dispose();
        }
    }
}
