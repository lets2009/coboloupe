using System;
using System.IO;
using System.IO.MemoryMappedFiles;

namespace CoboLoupe.Core.Data
{
    /// <summary>読み取り専用のメモリマップ。他のプロセスの読み書き・削除を妨げない。</summary>
    internal sealed unsafe class MappedFile : IDisposable
    {
        private readonly MemoryMappedFile? _mmf;
        private readonly MemoryMappedViewAccessor? _view;
        private readonly byte* _ptr;
        public long Length { get; }

        public MappedFile(string path)
        {
            using (var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                Length = probe.Length;
            if (Length == 0) return;
            var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            _mmf = MemoryMappedFile.CreateFromFile(fs, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
            _view = _mmf.CreateViewAccessor(0, Length, MemoryMappedFileAccess.Read);
            byte* p = null;
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
            _ptr = p + _view.PointerOffset;
        }

        public byte this[long offset] => _ptr[offset];

        public ReadOnlySpan<byte> Span(long offset, int length)
        {
            if (offset < 0 || length < 0 || offset + length > Length) throw new ArgumentOutOfRangeException(nameof(offset));
            return length == 0 ? ReadOnlySpan<byte>.Empty : new ReadOnlySpan<byte>(_ptr + offset, length);
        }

        public void Dispose()
        {
            if (_view != null)
            {
                _view.SafeMemoryMappedViewHandle.ReleasePointer();
                _view.Dispose();
            }
            _mmf?.Dispose();
        }
    }
}
