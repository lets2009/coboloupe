using System;
using System.IO;

namespace CoboLoupe.Core.Data
{
    public static class RecordSourceFactory
    {
        public static IRecordSource Open(string path, FileFormat format, int recordLength) =>
            format == FileFormat.LineSequential
                ? new LineRecordSource(path, recordLength)
                : (IRecordSource)new FixedRecordSource(path, format, recordLength);

        /// <summary>先頭 1 MB を見てファイル形式を推定する。Reason はステータスバーに出す日本語。</summary>
        public static (FileFormat Format, string Reason) Detect(string path, int recordLength, bool layoutHasBinary)
        {
            byte[] head;
            long size;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                size = fs.Length;
                head = new byte[(int)Math.Min(size, 1024 * 1024)];
                int read = 0;
                while (read < head.Length) { int n = fs.Read(head, read, head.Length - read); if (n <= 0) break; read += n; }
            }
            if (recordLength > 0)
            {
                foreach (var nl in new[] { new byte[] { 0x0D, 0x0A }, new byte[] { 0x0A } })
                    if (EveryRecordEndsWith(head, recordLength, nl))
                        return (FileFormat.FixedWithNewline, $"{recordLength} バイトごとに改行（{(nl.Length == 2 ? "CR LF" : "LF")}）があるため、固定長＋改行と判断しました");
            }
            bool hasLf = Array.IndexOf(head, (byte)0x0A) >= 0;
            if (hasLf && !layoutHasBinary)
                return (FileFormat.LineSequential, "改行で区切られているため、行順ファイルと判断しました");
            if (recordLength > 0 && size % recordLength == 0)
                return (FileFormat.Fixed, $"ファイルの大きさが {recordLength} バイトで割り切れるため、固定長と判断しました");
            return (FileFormat.Fixed, hasLf
                ? "パック10進・2進の項目があり改行で区切れないため、固定長として開きます（大きさが割り切れません）"
                : $"固定長として開きます（大きさが {recordLength} バイトで割り切れません）");
        }

        private static bool EveryRecordEndsWith(byte[] head, int recordLength, byte[] nl)
        {
            int unit = recordLength + nl.Length;
            int checkedCount = 0;
            for (long p = recordLength; p + nl.Length <= head.Length && checkedCount < 1000; p += unit)
            {
                for (int k = 0; k < nl.Length; k++) if (head[p + k] != nl[k]) return false;
                checkedCount++;
            }
            if (checkedCount == 0) return false;
            // 1 MB の中にさらに改行が紛れていないか（短すぎるレコード長の誤判定を防ぐ）
            return true;
        }
    }
}
