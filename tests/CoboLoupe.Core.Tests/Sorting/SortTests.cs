using System.Text;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Sorting;

namespace CoboLoupe.Core.Tests.Sorting;

public class SortTests
{
    // K: 文字 3 バイト、N: パック 10 進 3 バイト（S9(3)V9）、Z: ゾーン 3 バイト
    private const string Cpy = "01 R.\n 05 K PIC X(3).\n 05 N PIC S9(3)V9 COMP-3.\n 05 Z PIC 9(3).\n";

    private static byte[] Rec(string k, byte[] n, string z) =>
        Encoding.ASCII.GetBytes(k.PadRight(3)).Concat(n).Concat(Encoding.ASCII.GetBytes(z)).ToArray();

    private static readonly byte[] Zero = { 0x00, 0x00, 0x0C };

    private static (TempFile File, DataDocument Doc) Make(params byte[][] recs)
    {
        var f = new TempFile(recs.SelectMany(r => r).ToArray());
        return (f, Docs.FromText(f.Path, FileFormat.Fixed, Cpy));
    }

    private static long[] Sort(DataDocument d, params SortKey[] keys) => Sort(d, null, d.RowCount, keys);

    private static long[] Sort(DataDocument d, Func<long, long>? sel, long count, params SortKey[] keys)
    {
        var r = RowSorter.SortAsync(d, sel, count, keys, null, CancellationToken.None).Result;
        return Enumerable.Range(0, (int)r.Count).Select(i => r.GetRow(i)).ToArray();
    }

    [Fact] public void Encode_Numeric_OrdersNegativesInvalidAndDecimals()
    {
        var (f, d) = Make(
            Rec("a", new byte[] { 0x00, 0x12, 0x5D }, "000"), // -12.5
            Rec("b", new byte[] { 0x00, 0x00, 0x5C }, "000"), // 0.5
            Rec("c", new byte[] { 0x20, 0x20, 0x20 }, "000"), // 空白
            Rec("d", new byte[] { 0x00, 0x01, 0x0D }, "000"), // -1.0
            Rec("e", Zero, "000"),                            // 0.0
            Rec("f", new byte[] { 0xFF, 0xFF, 0xFF }, "000"), // 不正
            Rec("g", new byte[] { 0x00, 0x03, 0x5C }, "000")); // 3.5
        using (f) using (d)
        {
            var n = d.Col("N");
            var rows = Sort(d, new SortKey(n));
            Assert.Equal(new[] { "", "#不正", "-012.5", "-001.0", "000.0", "000.5", "003.5" }, rows.Select(r => d.GetCell(r, n).Text));
        }
    }

    [Fact] public void Text_SortsByBytes_ShortValuesFirst()
    {
        var (f, d) = Make(Rec("B", Zero, "000"), Rec("AB", Zero, "000"), Rec("A", Zero, "000"));
        using (f) using (d) Assert.Equal(new long[] { 2, 1, 0 }, Sort(d, new SortKey(d.Col("K"))));
    }

    [Fact] public void Descending_Reverses_AndIsStable()
    {
        var (f, d) = Make(Rec("A", Zero, "001"), Rec("B", Zero, "002"), Rec("C", Zero, "001"), Rec("D", Zero, "002"));
        using (f) using (d) Assert.Equal(new long[] { 1, 3, 0, 2 }, Sort(d, new SortKey(d.Col("Z"), Descending: true)));
    }

    [Fact] public void MultipleKeys_SecondBreaksTies()
    {
        var (f, d) = Make(Rec("B", Zero, "001"), Rec("A", Zero, "001"), Rec("A", Zero, "005"), Rec("B", Zero, "003"));
        using (f) using (d) Assert.Equal(new long[] { 2, 1, 3, 0 }, Sort(d, new SortKey(d.Col("K")), new SortKey(d.Col("Z"), true)));
    }

    [Fact] public void SortsOnlyTheGivenRows()
    {
        var (f, d) = Make(Rec("C", Zero, "000"), Rec("A", Zero, "000"), Rec("B", Zero, "000"));
        var only = new long[] { 2, 0 };
        using (f) using (d) Assert.Equal(new long[] { 2, 0 }, Sort(d, i => only[i], 2, new SortKey(d.Col("K"))));
    }

    [Fact] public void UsesUnsavedEdits()
    {
        var (f, d) = Make(Rec("A", Zero, "000"), Rec("B", Zero, "000"));
        using (f) using (d)
        {
            Assert.True(d.TrySetCell(0, d.Col("K"), "Z", out _));
            Assert.Equal(new long[] { 1, 0 }, Sort(d, new SortKey(d.Col("K"))));
        }
    }

    [Fact] public void CheckSize_RejectsOverLimit()
    {
        var (f, d) = Make(Rec("A", Zero, "000"));
        using (f) using (d)
        {
            var keys = new[] { new SortKey(d.Col("K")) };
            Assert.Null(RowSorter.CheckSize(20_000_000, keys));
            Assert.Equal("先に絞り込んでください（20,000,001 件）", RowSorter.CheckSize(20_000_001, keys));
        }
    }

    [Fact] public void Cancel_Throws_OperationCanceled()
    {
        var (f, d) = Make(Rec("A", Zero, "000"), Rec("B", Zero, "000"));
        using (f) using (d)
        {
            var cts = new CancellationTokenSource();
            cts.Cancel();
            var t = RowSorter.SortAsync(d, null, d.RowCount, new[] { new SortKey(d.Col("K")) }, null, cts.Token);
            var ex = Assert.ThrowsAny<Exception>(() => t.Wait());
            Assert.True(ex is OperationCanceledException || ex.InnerException is OperationCanceledException);
        }
    }
}
