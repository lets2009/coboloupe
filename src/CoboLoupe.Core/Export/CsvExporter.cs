using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Core.Export
{
    public enum CsvEncoding { Utf8Bom, ShiftJis }

    /// <summary>表示中の列・行を CSV / TSV に書き出す（RFC 4180 の引用）。</summary>
    public static class CsvExporter
    {
        public static Task WriteAsync(DataDocument doc, IReadOnlyList<ColumnDef> columns, Func<long, long>? rowSelector, long rowCount,
            string destPath, char delimiter, CsvEncoding enc, IProgress<long>? progress, CancellationToken ct) =>
            Task.Run(() => { using (doc.AcquireReader()) Write(doc, columns, rowSelector, rowCount, destPath, delimiter, enc, progress, ct); }, ct);

        private static Encoding GetEncoding(CsvEncoding enc)
        {
            if (enc == CsvEncoding.Utf8Bom) return new UTF8Encoding(true);
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(932, new EncoderReplacementFallback("?"), DecoderFallback.ReplacementFallback);
        }

        public static string Quote(string v, char delimiter)
        {
            if (v.IndexOf(delimiter) < 0 && v.IndexOf('"') < 0 && v.IndexOf('\r') < 0 && v.IndexOf('\n') < 0) return v;
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }

        private static void Write(DataDocument doc, IReadOnlyList<ColumnDef> columns, Func<long, long>? rowSelector, long rowCount,
            string destPath, char delimiter, CsvEncoding enc, IProgress<long>? progress, CancellationToken ct)
        {
            if (RecordWriter.IsSameFile(destPath, doc.Source.Path)) throw new InvalidOperationException("元のファイルには上書きできません。別の名前を指定してください。");
            if (rowSelector == null)
            {
                // 全行のときは、行順ファイルの数え上げを待って最終の件数で書く
                doc.WaitForIndex();
                rowCount = doc.RowCount;
            }
            var tmp = destPath + ".tmp";
            try
            {
                using (var w = new StreamWriter(new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20), GetEncoding(enc)))
                {
                    w.NewLine = "\r\n";
                    w.WriteLine(string.Join(delimiter.ToString(), columns.Select(c => Quote(c.DisplayName, delimiter))));
                    var sb = new StringBuilder();
                    for (long i = 0; i < rowCount; i++)
                    {
                        if ((i & 4095) == 0) { ct.ThrowIfCancellationRequested(); if ((i & 65535) == 0) progress?.Report(i); }
                        long row = rowSelector == null ? i : rowSelector(i);
                        var span = doc.ReadRow(row).Span;
                        sb.Clear();
                        for (int c = 0; c < columns.Count; c++)
                        {
                            if (c > 0) sb.Append(delimiter);
                            sb.Append(Quote(FieldCodec.Decode(columns[c].Field, span).Text, delimiter));
                        }
                        w.WriteLine(sb.ToString());
                    }
                }
                if (File.Exists(destPath)) File.Replace(tmp, destPath, null);
                else File.Move(tmp, destPath);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
            progress?.Report(rowCount);
        }
    }
}
