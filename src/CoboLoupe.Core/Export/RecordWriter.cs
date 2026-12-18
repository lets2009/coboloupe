using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;

namespace CoboLoupe.Core.Export
{
    public sealed record WriteSummary(long Written, int Changed, long Deleted, int Inserted);

    /// <summary>元と同じ形式で別ファイルに書き出す。編集していないバイトはそのまま写す。</summary>
    public static class RecordWriter
    {
        private const int BufferSize = 1 << 20;

        /// <param name="rowSelector">null なら全行。抽出なら i 番目に書く行番号を返す関数。</param>
        public static Task<WriteSummary> WriteAsync(DataDocument doc, string destPath, Func<long, long>? rowSelector, long rowCountToWrite,
            IProgress<long>? progress, CancellationToken ct) =>
            Task.Run(() => { using (doc.AcquireReader()) return Write(doc, destPath, rowSelector, rowCountToWrite, progress, ct); }, ct);

        /// <summary>同じファイルか。パスの文字列が違っても同じ実体なら true（<see cref="SameFile"/>）。</summary>
        public static bool IsSameFile(string a, string b) => SameFile.Check(a, b);

        private static WriteSummary Write(DataDocument doc, string destPath, Func<long, long>? rowSelector, long count,
            IProgress<long>? progress, CancellationToken ct)
        {
            var src = doc.Source;
            if (IsSameFile(destPath, src.Path)) throw new InvalidOperationException("元のファイルには上書きできません。別の名前を指定してください。");
            ct.ThrowIfCancellationRequested();
            doc.WaitForIndex();
            bool full = rowSelector == null;
            if (full) count = doc.RowCount;
            var tmp = destPath + ".tmp";
            int changed = 0, inserted = 0;
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize))
                {
                    var nl = src.Format == FileFormat.Fixed ? Array.Empty<byte>() : src.Newline;
                    byte[] crlf = { 0x0D, 0x0A }, lf = { 0x0A };
                    var buf = new byte[Math.Max(1, src.RecordLength)];
                    for (long i = 0; i < count; i++)
                    {
                        if ((i & 4095) == 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            if ((i & 65535) == 0) progress?.Report(i);
                        }
                        long row = rowSelector == null ? i : rowSelector(i);
                        var r = doc.Edits.Resolve(row);
                        if (doc.Edits.TryGetPatched(r, out var rec))
                        {
                            fs.Write(rec, 0, rec.Length);
                            if (r.IsInserted) inserted++; else changed++;
                        }
                        else
                        {
                            int len = src.GetRecordLength(r.SourceIndex);
                            if (buf.Length < len) buf = new byte[len];
                            int n = src.ReadRecord(r.SourceIndex, buf);
                            fs.Write(buf, 0, n);
                        }
                        if (nl.Length > 0)
                        {
                            // 元のレコードは元の改行（CR LF / LF / なし）をそのまま使う。混在していても同じバイトになる
                            bool lastOut = i == count - 1;
                            int tl = r.IsInserted ? -1 : src.TerminatorLength(r.SourceIndex);
                            if (tl == 2) fs.Write(crlf, 0, 2);
                            else if (tl == 1) fs.Write(lf, 0, 1);
                            else if (tl == 0) { if (!lastOut) fs.Write(nl, 0, nl.Length); }
                            else if (!(lastOut && full && !src.LastLineHasNewline)) fs.Write(nl, 0, nl.Length);
                        }
                    }
                    if (full)
                    {
                        var trailing = src.ReadTrailingBytes();
                        if (trailing.Length > 0) fs.Write(trailing, 0, trailing.Length);
                        if (src.HasEofMarker) fs.WriteByte(0x1A);
                    }
                }
                ct.ThrowIfCancellationRequested();
                if (File.Exists(destPath)) File.Replace(tmp, destPath, null);
                else File.Move(tmp, destPath);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
            progress?.Report(count);
            return new WriteSummary(count, changed, full ? doc.Edits.DeletedCount : 0, inserted);
        }
    }
}
