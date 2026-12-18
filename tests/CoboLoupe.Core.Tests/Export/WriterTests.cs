using System.Text;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Export;
using CoboLoupe.Core.Filtering;

namespace CoboLoupe.Core.Tests.Export;

public sealed class OutFile : IDisposable
{
    public string Path { get; } = Fx.NewOutPath();
    public void Dispose() { try { File.Delete(Path); } catch { } try { File.Delete(Path + ".tmp"); } catch { } }
    public static implicit operator string(OutFile o) => o.Path;
}

public class RecordWriterTests
{
    [Fact] public async Task Unedited_IsByteIdentical()
    {
        using var d = Docs.Sample(); using var o = new OutFile();
        var s = await RecordWriter.WriteAsync(d, o, null, d.RowCount, null, default);
        Assert.Equal(File.ReadAllBytes(Fx.P("sample.dat")), File.ReadAllBytes(o));
        Assert.Equal(new WriteSummary(3, 0, 0, 0), s);
        Assert.False(File.Exists(o.Path + ".tmp"));
    }

    [Fact] public async Task Broken_Unedited_IsByteIdentical()
    {
        using var d = Docs.Open(Fx.P("sample_broken.dat"), FileFormat.Fixed); using var o = new OutFile();
        await RecordWriter.WriteAsync(d, o, null, d.RowCount, null, default);
        Assert.Equal(File.ReadAllBytes(Fx.P("sample_broken.dat")), File.ReadAllBytes(o));
    }

    [Fact] public async Task Edited_OnlyFieldBytesChange()
    {
        using var d = Docs.Sample(); using var o = new OutFile();
        Assert.True(d.TrySetCell(1, d.Col("D-KINGAKU"), "-1", out _));
        await RecordWriter.WriteAsync(d, o, null, d.RowCount, null, default);
        var a = File.ReadAllBytes(Fx.P("sample.dat"));
        var b = File.ReadAllBytes(o);
        Assert.Equal(a.Length, b.Length);
        var diff = Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]).ToArray();
        Assert.NotEmpty(diff);
        Assert.All(diff, i => Assert.InRange(i, 100 + 51, 100 + 56));
    }

    [Fact] public async Task Summary_Counts()
    {
        using var d = Docs.Sample(); using var o = new OutFile();
        d.TrySetCell(0, d.Col("D-KINGAKU"), "1", out _);
        d.DeleteRows(new long[] { 1 });
        d.DuplicateRow(1);
        var s = await RecordWriter.WriteAsync(d, o, null, d.RowCount, null, default);
        Assert.Equal(new WriteSummary(3, 1, 1, 1), s);
        Assert.Equal(300, new FileInfo(o).Length);
    }

    [Fact] public async Task SameAsSource_Refused()
    {
        using var d = Docs.Sample();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RecordWriter.WriteAsync(d, OperatingSystem.IsLinux() ? Fx.P("sample.dat") : Fx.P("sample.dat").ToUpperInvariant(), null, 3, null, default));
        Assert.Contains("上書き", ex.Message);
    }

    [Fact] public async Task Cancel_LeavesNoFiles()
    {
        using var f = new TempFile(new byte[4 * 500_000]);
        using var d = Docs.FromText(f, FileFormat.Fixed, "01 R.\n 05 A PIC X(4).\n");
        using var o = new OutFile();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RecordWriter.WriteAsync(d, o, null, d.RowCount, null, cts.Token));
        Assert.False(File.Exists(o.Path));
        Assert.False(File.Exists(o.Path + ".tmp"));
    }

    [Fact] public async Task ExistingDestination_IsReplaced()
    {
        using var d = Docs.Sample(); using var o = new OutFile();
        File.WriteAllText(o, "old");
        await RecordWriter.WriteAsync(d, o, null, d.RowCount, null, default);
        Assert.Equal(300, new FileInfo(o).Length);
    }

    [Theory]
    [InlineData("AB\r\nCDE\r\n\x1A")]
    [InlineData("AB\nCDEFGH\nX")]
    [InlineData("AB\r\n\r\nCD\r\n")]
    public async Task LineSequential_IsByteIdentical(string content)
    {
        var bytes = Encoding.ASCII.GetBytes(content);
        using var f = new TempFile(bytes); using var o = new OutFile();
        using var d = Docs.FromText(f, FileFormat.LineSequential, "01 R.\n 05 A PIC X(4).\n");
        await RecordWriter.WriteAsync(d, o, null, d.RowCount, null, default);
        Assert.Equal(bytes, File.ReadAllBytes(o));
    }

    [Fact] public async Task FixedWithNewline_IsByteIdentical()
    {
        var bytes = Encoding.ASCII.GetBytes("AAAA\r\nBBBB\r\n\x1A");
        using var f = new TempFile(bytes); using var o = new OutFile();
        using var d = Docs.FromText(f, FileFormat.FixedWithNewline, "01 R.\n 05 A PIC X(4).\n");
        await RecordWriter.WriteAsync(d, o, null, d.RowCount, null, default);
        Assert.Equal(bytes, File.ReadAllBytes(o));
    }

    [Fact] public async Task Fixed_PreservesTrailingFraction()
    {
        var bytes = Enumerable.Range(0, 250).Select(i => (byte)i).ToArray();
        using var f = new TempFile(bytes); using var o = new OutFile();
        using var d = Docs.FromText(f, FileFormat.Fixed, "01 R.\n 05 A PIC X(100).\n");
        await RecordWriter.WriteAsync(d, o, null, d.RowCount, null, default);
        Assert.Equal(bytes, File.ReadAllBytes(o));
    }

    [Fact] public async Task FilteredExtract_IncludesEdits() // Review Focus 4
    {
        using var d = Docs.Sample(); using var o = new OutFile();
        Assert.True(d.TrySetCell(1, d.Col("D-KINGAKU"), "99", out _));
        Assert.True(FilterPredicate.TryCompile(new[] { new FilterCondition(d.Col("D-KINGAKU"), FilterOp.Less, "100") }, new FilterOptions(), d, out var pred, out _));
        var r = FilterRunner.Start(d, pred!, default);
        r.Wait(TimeSpan.FromSeconds(10));
        var s = await RecordWriter.WriteAsync(d, o, i => r.GetRow(i), r.Count, null, default);
        var b = File.ReadAllBytes(o);
        Assert.Equal(100, b.Length);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x09, 0x9C }, b.Skip(51).Take(6));
        Assert.Equal(1, s.Written);
        Assert.Equal(1, s.Changed);
    }

    [Fact] public async Task LineExtract_AddsNewlineToEveryRow()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("AB\r\nCD\r\nEF"));
        using var d = Docs.FromText(f, FileFormat.LineSequential, "01 R.\n 05 A PIC X(4).\n");
        using var o = new OutFile();
        await RecordWriter.WriteAsync(d, o, i => new long[] { 2, 0 }[i], 2, null, default);
        Assert.Equal(Encoding.ASCII.GetBytes("EF\r\nAB\r\n"), File.ReadAllBytes(o));
    }
}

public class CsvExporterTests
{
    [Fact] public async Task QuotesHeaderAndBom()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("a,\"b\"x    "));
        using var d = Docs.FromText(f, FileFormat.Fixed, "01 R.\n 05 A PIC X(5).\n 05 B PIC X(5).\n");
        using var o = new OutFile();
        var cols = d.Layouts.Layouts[0].AllColumns;
        await CsvExporter.WriteAsync(d, cols, null, d.RowCount, o, ',', CsvEncoding.Utf8Bom, null, default);
        var bytes = File.ReadAllBytes(o);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3));
        Assert.Equal("A,B\r\n\"a,\"\"b\"\"\",x\r\n", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
    }

    [Fact] public async Task Tsv_ShiftJis_Japanese()
    {
        using var d = Docs.Sample(); using var o = new OutFile();
        var cols = new[] { d.Col("D-KOKYAKU-CD"), d.Col("D-KOKYAKU-NM"), d.Col("D-KINGAKU") };
        await CsvExporter.WriteAsync(d, cols, null, d.RowCount, o, '\t', CsvEncoding.ShiftJis, null, default);
        var text = Fx.Sjis.GetString(File.ReadAllBytes(o));
        Assert.StartsWith("D-KOKYAKU-CD\tD-KOKYAKU-NM\tD-KINGAKU\r\nK001\t山田太郎\t00000012345\r\n", text);
    }
}
