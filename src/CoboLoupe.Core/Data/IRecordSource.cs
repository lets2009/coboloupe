using System;

namespace CoboLoupe.Core.Data
{
    public enum FileFormat { Fixed, FixedWithNewline, LineSequential }

    /// <summary>データファイルからレコードを取り出す。スレッドセーフ（並列走査から同時に呼ばれる）。</summary>
    public interface IRecordSource : IDisposable
    {
        string Path { get; }
        FileFormat Format { get; }
        /// <summary>レイアウト上のレコード長（バイト）。</summary>
        int RecordLength { get; }
        /// <summary>現在わかっているレコード件数（行順は索引作成中に増える）。</summary>
        long Count { get; }
        bool IsCountFinal { get; }
        /// <summary>レコードに満たない末尾の端数バイト数。</summary>
        long TrailingBytes { get; }
        /// <summary>改行（固定長は空）。</summary>
        byte[] Newline { get; }
        /// <summary>末尾に EOF 記号 0x1A がある。</summary>
        bool HasEofMarker { get; }
        /// <summary>最終レコードに改行が付いている（固定長＋改行・行順で意味を持つ）。</summary>
        bool LastLineHasNewline { get; }
        /// <summary>そのレコードの実際のバイト数（改行を除く）。</summary>
        int GetRecordLength(long index);
        /// <summary>レコードを buffer に写す。写したバイト数を返す（buffer が短ければそこまで）。</summary>
        int ReadRecord(long index, Span<byte> buffer);
        /// <summary>行がレイアウト長より長い。</summary>
        bool IsLongLine(long index);
        byte[] ReadTrailingBytes();
        /// <summary>そのレコードの後ろに実際にある改行のバイト数（0: なし, 1: LF, 2: CR LF）。</summary>
        int TerminatorLength(long index);
        event EventHandler? CountChanged;
    }
}
