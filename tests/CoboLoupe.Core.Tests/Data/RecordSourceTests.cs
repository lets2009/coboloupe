using System.Text;
using CoboLoupe.Core.Data;

namespace CoboLoupe.Core.Tests.Data;

public class RecordSourceTests
{
    static byte[] A(string s) => Encoding.ASCII.GetBytes(s);
    static string Rec(IRecordSource s, long i)
    {
        var buf = new byte[Math.Max(s.RecordLength, s.GetRecordLength(i))];
        int n = s.ReadRecord(i, buf);
        return Encoding.ASCII.GetString(buf, 0, n);
    }
    static void WaitFinal(IRecordSource s)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!s.IsCountFinal && DateTime.UtcNow < until) Thread.Sleep(10);
        Assert.True(s.IsCountFinal);
    }

    [Fact] public void Fixed_SampleFixture()
    {
        using var s = RecordSourceFactory.Open(Fx.P("sample.dat"), FileFormat.Fixed, 100);
        Assert.Equal(3, s.Count);
        Assert.True(s.IsCountFinal);
        Assert.Equal(0, s.TrailingBytes);
        var b = new byte[100];
        Assert.Equal(100, s.ReadRecord(2, b));
        Assert.Equal((byte)'2', b[0]);
        Assert.Equal(100, s.GetRecordLength(1));
    }

    [Fact] public void Fixed_TrailingFraction()
    {
        using var f = new TempFile(new byte[250]);
        using var s = RecordSourceFactory.Open(f, FileFormat.Fixed, 100);
        Assert.Equal(2, s.Count);
        Assert.Equal(50, s.TrailingBytes);
        Assert.Equal(50, s.ReadTrailingBytes().Length);
    }

    [Fact] public void Fixed_EmptyAndTiny() // Review Focus 3
    {
        using (var f0 = new TempFile(Array.Empty<byte>()))
        using (var s0 = RecordSourceFactory.Open(f0, FileFormat.Fixed, 100))
        {
            Assert.Equal(0, s0.Count);
            Assert.Equal(0, s0.TrailingBytes);
        }
        using var f = new TempFile(new byte[30]);
        using var s = RecordSourceFactory.Open(f, FileFormat.Fixed, 100);
        Assert.Equal(0, s.Count);
        Assert.Equal(30, s.TrailingBytes);
    }

    [Fact] public void Line_Empty()
    {
        using var f = new TempFile(Array.Empty<byte>());
        using var s = RecordSourceFactory.Open(f, FileFormat.LineSequential, 4);
        WaitFinal(s);
        Assert.Equal(0, s.Count);
    }

    [Fact] public void Fixed_OpensWhileWriterHoldsFile() // Review Focus 2
    {
        using var f = new TempFile(new byte[200]);
        using var w = new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        using var s = RecordSourceFactory.Open(f, FileFormat.Fixed, 100);
        Assert.Equal(2, s.Count);
    }

    [Fact] public void Fixed_DoesNotLockFileForOthers()
    {
        using var f = new TempFile(new byte[200]);
        using var s = RecordSourceFactory.Open(f, FileFormat.Fixed, 100);
        using var r = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.Equal(200, r.Length);
    }

    [Fact] public void FixedWithNewline_CountsAndStrips()
    {
        using var f = new TempFile(A("AAA\r\nBBB\r\n"));
        using var s = RecordSourceFactory.Open(f, FileFormat.FixedWithNewline, 3);
        Assert.Equal(2, s.Count);
        Assert.Equal(A("\r\n"), s.Newline);
        Assert.Equal("BBB", Rec(s, 1));
    }

    [Fact] public void FixedWithNewline_LfAndEof()
    {
        using var f = new TempFile(A("AAA\nBBB\n\x1A"));
        using var s = RecordSourceFactory.Open(f, FileFormat.FixedWithNewline, 3);
        Assert.Equal(2, s.Count);
        Assert.Equal(A("\n"), s.Newline);
        Assert.True(s.HasEofMarker);
        Assert.Equal(0, s.TrailingBytes);
    }

    [Fact] public void Line_ShortAndLongLines()
    {
        using var f = new TempFile(A("AB\nABCDE\n"));
        using var s = RecordSourceFactory.Open(f, FileFormat.LineSequential, 4);
        WaitFinal(s);
        Assert.Equal(2, s.Count);
        var buf = new byte[4];
        Assert.Equal(2, s.ReadRecord(0, buf));
        Assert.Equal(4, s.ReadRecord(1, buf));
        Assert.Equal(5, s.GetRecordLength(1));
        Assert.True(s.IsLongLine(1));
        Assert.False(s.IsLongLine(0));
        Assert.Equal("ABCDE", Rec(s, 1));
    }

    [Fact] public void Line_EofMarker()
    {
        using var f = new TempFile(A("AB\r\nCD\r\n\x1A"));
        using var s = RecordSourceFactory.Open(f, FileFormat.LineSequential, 4);
        WaitFinal(s);
        Assert.Equal(2, s.Count);
        Assert.True(s.HasEofMarker);
        Assert.Equal(A("\r\n"), s.Newline);
        Assert.Equal("CD", Rec(s, 1));
    }

    [Fact] public void Line_LastLineWithoutNewline()
    {
        using var f = new TempFile(A("AB\nCD"));
        using var s = RecordSourceFactory.Open(f, FileFormat.LineSequential, 4);
        WaitFinal(s);
        Assert.Equal(2, s.Count);
        Assert.Equal("CD", Rec(s, 1));
        Assert.False(s.LastLineHasNewline);
    }

    [Fact] public void Line_ManyLines_IndexCompletes()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 10_000; i++) sb.Append("L").Append(i.ToString("D5")).Append("\r\n");
        using var f = new TempFile(A(sb.ToString()));
        using var s = RecordSourceFactory.Open(f, FileFormat.LineSequential, 6);
        WaitFinal(s);
        Assert.Equal(10_000, s.Count);
        Assert.Equal("L09999", Rec(s, 9_999));
        Assert.Equal("L05000", Rec(s, 5_000));
        Assert.Equal("L01025", Rec(s, 1_025));
        Assert.Equal("L00000", Rec(s, 0));
    }

    [Fact] public void Line_ParallelReads_AreConsistent()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 5_000; i++) sb.Append(i.ToString("D6")).Append('\n');
        using var f = new TempFile(A(sb.ToString()));
        using var s = RecordSourceFactory.Open(f, FileFormat.LineSequential, 6);
        WaitFinal(s);
        Parallel.For(0, 5_000, i => Assert.Equal(i.ToString("D6"), Rec(s, i)));
    }

    [Fact] public void Detect_Rules()
    {
        using var crlf = new TempFile(A("AAA\r\nBBB\r\nCCC\r\n"));
        Assert.Equal(FileFormat.FixedWithNewline, RecordSourceFactory.Detect(crlf, 3, false).Format);
        using var text = new TempFile(A("A\nBBBB\nCC\n"));
        Assert.Equal(FileFormat.LineSequential, RecordSourceFactory.Detect(text, 4, false).Format);
        Assert.NotEqual(FileFormat.LineSequential, RecordSourceFactory.Detect(text, 4, true).Format);
        Assert.Equal(FileFormat.Fixed, RecordSourceFactory.Detect(Fx.P("sample.dat"), 100, true).Format);
        Assert.False(string.IsNullOrEmpty(RecordSourceFactory.Detect(Fx.P("sample.dat"), 100, true).Reason));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(5_000_000_000L)]
    [InlineData(9_999_999_999L)]
    public void ScrollMapper_RoundTripsWithinOneStep(long row)
    {
        const long n = 10_000_000_000;
        var r = ScrollMapper.ToRow(ScrollMapper.ToScroll(row, n), n);
        Assert.InRange(r, row - n / ScrollMapper.Max, row);
    }

    [Fact] public void ScrollMapper_SmallCountsAreExact()
    {
        Assert.Equal(12345, ScrollMapper.ToScroll(12345, 100_000));
        Assert.Equal(12345, ScrollMapper.ToRow(12345, 100_000));
        Assert.Equal(0, ScrollMapper.ToScroll(0, 0));
    }
}
