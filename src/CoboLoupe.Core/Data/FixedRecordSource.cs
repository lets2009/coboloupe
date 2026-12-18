using System;

namespace CoboLoupe.Core.Data
{
    /// <summary>固定長（改行なし）と固定長＋改行。レコード位置は計算で求める。</summary>
    public sealed class FixedRecordSource : IRecordSource
    {
        private readonly MappedFile _file;
        private readonly long _unit;
        private readonly long _dataLength;

        public string Path { get; }
        public FileFormat Format { get; }
        public int RecordLength { get; }
        public long Count { get; }
        public bool IsCountFinal => true;
        public long TrailingBytes { get; }
        public byte[] Newline { get; }
        public bool HasEofMarker { get; }
        public bool LastLineHasNewline => !_lastNoNewline;
        private readonly bool _lastNoNewline;
        public event EventHandler? CountChanged { add { } remove { } }

        public FixedRecordSource(string path, FileFormat format, int recordLength)
        {
            if (recordLength <= 0) throw new ArgumentOutOfRangeException(nameof(recordLength), "レコード長は 1 以上にしてください");
            Path = path;
            Format = format;
            RecordLength = recordLength;
            _file = new MappedFile(path);
            Newline = Array.Empty<byte>();
            long len = _file.Length;
            if (format == FileFormat.FixedWithNewline)
            {
                if (len > recordLength && _file[recordLength] == 0x0A) Newline = new byte[] { 0x0A };
                else Newline = new byte[] { 0x0D, 0x0A };
                _unit = recordLength + Newline.Length;
                if (len > 0 && _file[len - 1] == 0x1A && ((len - 1) % _unit == 0 || (len - 1) % _unit == recordLength)) { HasEofMarker = true; len--; }
            }
            else _unit = recordLength;
            _dataLength = len;
            Count = len / _unit;
            TrailingBytes = len % _unit;
            if (format == FileFormat.FixedWithNewline && TrailingBytes == recordLength)
            {
                // 最後のレコードに改行がない
                Count++;
                TrailingBytes = 0;
                _lastNoNewline = true;
            }
        }

        public int GetRecordLength(long index) => RecordLength;

        public int ReadRecord(long index, Span<byte> buffer)
        {
            if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
            int n = Math.Min(RecordLength, buffer.Length);
            _file.Span(index * _unit, n).CopyTo(buffer);
            return n;
        }

        public bool IsLongLine(long index) => false;

        public int TerminatorLength(long index) =>
            Format == FileFormat.Fixed || (_lastNoNewline && index == Count - 1) ? 0 : Newline.Length;

        public byte[] ReadTrailingBytes() =>
            TrailingBytes == 0 ? Array.Empty<byte>() : _file.Span(Count * _unit, (int)TrailingBytes).ToArray();

        public void Dispose() => _file.Dispose();
    }
}
