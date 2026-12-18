using System.Text;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Export;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Tests.Export;

namespace CoboLoupe.Core.Tests;

/// <summary>最終レビューの指摘（C1〜C3・I1〜I4）を再現するテスト。</summary>
public class ReviewFixTests
{
    private static DataDocument Open(string path, FileFormat format, int recordLength, string copybook)
    {
        var set = LayoutSet.FromCopybook(CopybookParser.Parse(copybook, "t.cpy", _ => null));
        var doc = new DataDocument(RecordSourceFactory.Open(path, format, recordLength), set);
        doc.WaitForIndex();
        return doc;
    }

    // C1: 索引作成中（件数が増えている最中）に行を削除しても行が消えない
    [Fact] public void C1_DeleteWhileSourceGrows_LosesNoRows()
    {
        for (int run = 0; run < 200; run++)
        {
            var e = new EditSet(1000);
            var grow = Task.Run(() => { for (long n = 1001; n <= 3000; n++) e.SourceCountGrew(n); });
            for (int i = 0; i < 50; i++) e.DeleteRows(new long[] { 0 });
            grow.Wait();
            Assert.Equal(3000 - 50, e.RowCount);
            Assert.Equal(50, e.DeletedCount);
        }
    }

    // I3: 件数の増加は「編集」ではない（Changed を出さず SourceGrew を出す）
    [Fact] public void I3_SourceGrowth_RaisesSourceGrewNotChanged()
    {
        var e = new EditSet(10);
        int changed = 0, grew = 0;
        e.Changed += (_, _) => changed++;
        e.SourceGrew += (_, _) => grew++;
        int v = e.StructureVersion;
        e.SourceCountGrew(20);
        Assert.Equal(0, changed);
        Assert.Equal(1, grew);
        Assert.Equal(v, e.StructureVersion);
        e.DeleteRows(new long[] { 0 });
        Assert.NotEqual(v, e.StructureVersion);
    }

    // C2: レコード長を短く指定した固定長で、はみ出す項目は編集させない（後ろのレコードがずれる）
    [Fact] public void C2_Fixed_FieldBeyondRecordLength_Rejected()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("AAAAAAAAAABBBBBBBBBBCCCCCCCCCC"));
        using var d = Open(f, FileFormat.Fixed, 10, "01 R.\n 05 A PIC X(8).\n 05 B PIC X(4).\n");
        Assert.False(d.TrySetCell(0, d.Col("B"), "ZZZZ", out var err));
        Assert.Contains("レコード長", err);
        Assert.False(d.Edits.HasChanges);
    }

    // I1: 表示どおりの値で確定しても、バイトは変えない（変更扱いにしない）
    [Theory]
    [InlineData(new byte[] { 0x31, 0xC2 }, "01 R.\n 05 A PIC S9(2).\n")]          // C 符号のゾーン
    [InlineData(new byte[] { 0x12, 0x3F }, "01 R.\n 05 A PIC S9(3) COMP-3.\n")]  // F 符号のパック
    [InlineData(new byte[] { 0x20, 0x20 }, "01 R.\n 05 A PIC N(1).\n")]          // 半角空白の全角項目
    public void I1_CommitUnchangedText_KeepsBytes(byte[] data, string cpy)
    {
        using var f = new TempFile(data);
        using var d = Open(f, FileFormat.Fixed, data.Length, cpy);
        var text = d.GetCell(0, d.Col("A")).Text;
        Assert.True(d.TrySetCell(0, d.Col("A"), text, out _));
        Assert.False(d.Edits.HasChanges);
        Assert.Equal(data, d.Rec(0));
    }

    [Fact] public void I1_LineSequential_BlankPastShortLine_NotExtended()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("1\n"));
        using var d = Open(f, FileFormat.LineSequential, 3, "01 R.\n 05 A PIC X.\n 05 B PIC X(2).\n");
        Assert.True(d.TrySetCell(0, d.Col("B"), "", out _));
        Assert.False(d.Edits.HasChanges);
    }

    // I2: 改行が混在した行順ファイルも、そのまま書き出せばバイト単位で同じ
    [Fact] public async Task I2_MixedNewlines_RoundTripIdentical()
    {
        var bytes = Encoding.ASCII.GetBytes("abc\r\ndef\nghi\r\njkl");
        using var f = new TempFile(bytes); using var o = new OutFile();
        using var d = Open(f, FileFormat.LineSequential, 3, "01 R.\n 05 A PIC X(3).\n");
        Assert.True(d.TrySetCell(1, d.Col("A"), "XYZ", out _));
        await RecordWriter.WriteAsync(d, o, null, d.RowCount, null, default);
        Assert.Equal(Encoding.ASCII.GetBytes("abc\r\nXYZ\nghi\r\njkl"), File.ReadAllBytes(o));
    }

    [Fact] public async Task I2_Extract_LastLineWithoutNewline_GetsNewlineWhenNotLast()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("abc\ndef"));
        using var o = new OutFile();
        using var d = Open(f, FileFormat.LineSequential, 3, "01 R.\n 05 A PIC X(3).\n");
        var order = new long[] { 1, 0 };
        await RecordWriter.WriteAsync(d, o, i => order[i], 2, null, default);
        Assert.Equal(Encoding.ASCII.GetBytes("def\nabc\n"), File.ReadAllBytes(o));
    }

    // I4: 固定長＋改行で、最後のレコードに改行がなくてもレコードとして読む
    [Fact] public async Task I4_FixedWithNewline_LastRecordWithoutNewline()
    {
        var bytes = Encoding.ASCII.GetBytes("abc\r\ndef\r\nghi");
        using var f = new TempFile(bytes); using var o = new OutFile();
        using var d = Open(f, FileFormat.FixedWithNewline, 3, "01 R.\n 05 A PIC X(3).\n");
        Assert.Equal(3, d.RowCount);
        Assert.Equal(0, d.Source.TrailingBytes);
        Assert.Equal("ghi", d.GetCell(2, d.Col("A")).Text);
        await RecordWriter.WriteAsync(d, o, null, d.RowCount, null, default);
        Assert.Equal(bytes, File.ReadAllBytes(o));
    }

    // I5: 全行の CSV は、件数を数え終わってから全行を書く（渡された件数が古くても欠けない）
    [Fact] public async Task I5_CsvAllRows_UsesFinalRowCount()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("a\nb\nc\n"));
        using var o = new OutFile();
        using var d = Open(f, FileFormat.LineSequential, 1, "01 R.\n 05 A PIC X.\n");
        await CsvExporter.WriteAsync(d, new[] { d.Col("A") }, null, 1, o, ',', CsvEncoding.Utf8Bom, null, default);
        Assert.Equal("A\r\na\r\nb\r\nc\r\n", File.ReadAllText(o));
    }

    // C3: 絞り込み中に中止してすぐ閉じても落ちない（マップ解除後に読まない）
    [Fact] public void C3_DisposeWhileFiltering_DoesNotCrash()
    {
        var data = new byte[100 * 400_000];
        Array.Fill(data, (byte)0x41);
        using var f = new TempFile(data);
        for (int run = 0; run < 5; run++)
        {
            var d = Open(f, FileFormat.Fixed, 100, "01 R.\n 05 A PIC X(100).\n");
            using var cts = new CancellationTokenSource();
            var r = FilterRunner.Start(d, m => { Thread.SpinWait(50); return m.Span[99] == 0x41; }, cts.Token);
            Thread.Sleep(30);
            cts.Cancel();
            d.Dispose();
            Thread.Sleep(100);
            Assert.True(r.IsCancelled || r.IsComplete || r.Error != null);
        }
    }
}
