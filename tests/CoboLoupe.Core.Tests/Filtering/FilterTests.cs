using System.Text;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Core.Tests.Filtering;

public class FilterTests
{
    static FilterCondition C(DataDocument d, string col, FilterOp op, string v, string? v2 = null) => new(d.Col(col), op, v, v2);

    static long[] Run(DataDocument d, FilterOptions opt, params FilterCondition[] conds)
    {
        Assert.True(FilterPredicate.TryCompile(conds, opt, d, out var pred, out var err), err);
        var r = FilterRunner.Start(d, pred!, CancellationToken.None);
        Assert.True(r.Wait(TimeSpan.FromSeconds(30)));
        Assert.True(r.IsComplete);
        return Enumerable.Range(0, (int)r.Count).Select(i => r.GetRow(i)).ToArray();
    }
    static long[] Run(DataDocument d, params FilterCondition[] conds) => Run(d, new FilterOptions(), conds);

    [Fact] public void Equals_Text_TrimsTrailing() { using var d = Docs.Sample(); Assert.Equal(new long[] { 1 }, Run(d, C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K002"))); }
    [Fact] public void Equals_Text_NoTrim_RequiresPadding()
    {
        using var d = Docs.Sample();
        Assert.Empty(Run(d, new FilterOptions(TrimTrailingSpaces: false), C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K002")));
        Assert.Equal(new long[] { 1 }, Run(d, new FilterOptions(TrimTrailingSpaces: false), C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K002      ")));
    }
    [Fact] public void NotEquals_Text() { using var d = Docs.Sample(); Assert.Equal(new long[] { 0, 2 }, Run(d, C(d, "D-KOKYAKU-CD", FilterOp.NotEquals, "K002"))); }
    [Fact] public void Numeric_Range() { using var d = Docs.Sample(); Assert.Equal(new long[] { 0, 2 }, Run(d, C(d, "D-KINGAKU", FilterOp.Between, "10000", "20000"))); }
    [Fact] public void Numeric_ComparesByValueNotText() { using var d = Docs.Sample(); Assert.Equal(new long[] { 0, 2 }, Run(d, C(d, "D-KINGAKU", FilterOp.Greater, "6789.0"))); }
    [Fact] public void Numeric_GreaterOrEqual_And_Less()
    {
        using var d = Docs.Sample();
        Assert.Equal(new long[] { 0, 1, 2 }, Run(d, C(d, "D-KINGAKU", FilterOp.GreaterOrEqual, "6789")));
        Assert.Equal(new long[] { 1 }, Run(d, C(d, "D-KINGAKU", FilterOp.LessOrEqual, "6789")));
    }
    [Fact] public void Numeric_Equals_IgnoresScaleDifference() { using var d = Docs.Sample(); Assert.Equal(new long[] { 1 }, Run(d, C(d, "D-KINGAKU", FilterOp.Equals, "6789.00"))); }
    [Fact] public void Contains_National() { using var d = Docs.Sample(); Assert.Equal(new long[] { 1 }, Run(d, C(d, "D-KOKYAKU-NM", FilterOp.Contains, "花"))); }
    [Fact] public void NotContains_And_StartsWith()
    {
        using var d = Docs.Sample();
        Assert.Equal(new long[] { 0, 2 }, Run(d, C(d, "D-KOKYAKU-NM", FilterOp.NotContains, "花")));
        Assert.Equal(new long[] { 2 }, Run(d, C(d, "D-KOKYAKU-NM", FilterOp.StartsWith, "佐藤")));
    }
    [Fact] public void Equals_National() { using var d = Docs.Sample(); Assert.Equal(new long[] { 0 }, Run(d, C(d, "D-KOKYAKU-NM", FilterOp.Equals, "山田太郎"))); }
    [Fact] public void And_OfMultipleConditions()
    {
        using var d = Docs.Sample();
        Assert.Equal(new long[] { 1 }, Run(d, C(d, "D-KUBUN", FilterOp.Equals, "2"), C(d, "D-KINGAKU", FilterOp.Less, "10000")));
    }
    [Fact] public void IsBlank_And_IsNotBlank()
    {
        using var d = Docs.Sample();
        Assert.Equal(new long[] { 0, 1, 2 }, Run(d, C(d, "D-ITEM(1)", FilterOp.IsBlank, "")));
        Assert.Empty(Run(d, C(d, "D-ITEM(1)", FilterOp.IsNotBlank, "")));
    }
    [Fact] public void HasUnconvertible_FindsBrokenRows()
    {
        using var d = Docs.Open(Fx.P("sample_broken.dat"), FileFormat.Fixed);
        Assert.Equal(new long[] { 0 }, Run(d, C(d, "D-KINGAKU", FilterOp.HasUnconvertible, "")));
    }
    [Fact] public void NonNumericValue_ForNumericColumn_IsError()
    {
        using var d = Docs.Sample();
        Assert.False(FilterPredicate.TryCompile(new[] { C(d, "D-KINGAKU", FilterOp.Greater, "abc") }, new FilterOptions(), d, out _, out var e));
        Assert.NotNull(e);
    }
    [Fact] public void Between_RequiresSecondValue()
    {
        using var d = Docs.Sample();
        Assert.False(FilterPredicate.TryCompile(new[] { C(d, "D-KINGAKU", FilterOp.Between, "1") }, new FilterOptions(), d, out _, out _));
    }
    [Fact] public void UsesEditedValues()
    {
        using var d = Docs.Sample();
        d.TrySetCell(0, d.Col("D-KINGAKU"), "1", out _);
        Assert.Equal(new long[] { 0 }, Run(d, C(d, "D-KINGAKU", FilterOp.Less, "100")));
    }
    [Fact] public void LayoutIndex_FiltersBySelector()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("H001D123D456"));
        using var d = Docs.FromText(f, FileFormat.Fixed, "01 H.\n 05 K PIC X.\n 05 HA PIC X(3).\n01 D.\n 05 K PIC X.\n 05 DA PIC 9(3).\n");
        d.Selector = new LayoutSelector(d.Layouts, new[] { new LayoutRule("K", "H", "H"), new LayoutRule("K", "D", "D") });
        Assert.Equal(new long[] { 1, 2 }, Run(d, new FilterOptions(LayoutIndex: 1)));
    }

    [Fact] public void Large_ResultsAscending_AndCancellable()
    {
        const int n = 2_000_000;
        var bytes = new byte[n * 4];
        for (int i = 0; i < n; i++) Encoding.ASCII.GetBytes((i % 7 == 0 ? 1 : 0).ToString() + (i % 1000).ToString("D3"), 0, 4, bytes, i * 4);
        using var f = new TempFile(bytes);
        using var d = Docs.FromText(f, FileFormat.Fixed, "01 R.\n 05 A PIC 9.\n 05 B PIC 9(3).\n");
        var rows = Run(d, new FilterCondition(d.Col("A"), FilterOp.Equals, "1"));
        Assert.Equal((n + 6) / 7, rows.Length);
        Assert.True(rows.Zip(rows.Skip(1)).All(p => p.First < p.Second));
        Assert.Equal(7L * 1000, rows[1000]);

        using var cts = new CancellationTokenSource();
        Assert.True(FilterPredicate.TryCompile(new[] { new FilterCondition(d.Col("A"), FilterOp.Equals, "1") }, new FilterOptions(), d, out var pred, out _));
        cts.Cancel();
        var r = FilterRunner.Start(d, pred!, cts.Token);
        r.Wait(TimeSpan.FromSeconds(10));
        Assert.True(r.IsCancelled);
        Assert.False(r.IsComplete);
    }

    [Fact] public void FromRows_MakesStaticResult()
    {
        var r = FilterResult.FromRows(new long[] { 3, 9 }, 10);
        Assert.True(r.IsComplete);
        Assert.Equal(2, r.Count);
        Assert.Equal(9, r.GetRow(1));
    }

    // ---- 「または」 ----
    static FilterCondition Or(FilterCondition c) => c with { Connector = FilterConnector.Or };

    [Fact] public void Or_EitherMatches()
    {
        using var d = Docs.Sample();
        Assert.Equal(new long[] { 0, 1 }, Run(d, C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K001"), Or(C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K002"))));
    }

    [Fact] public void And_BindsTighterThanOr()
    {
        using var d = Docs.Sample();
        // (K001 かつ 金額<0) または K003 → 行 2 だけ
        Assert.Equal(new long[] { 2 }, Run(d, C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K001"), C(d, "D-KINGAKU", FilterOp.Less, "0"), Or(C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K003"))));
    }

    [Fact] public void FirstConnector_IsIgnored()
    {
        using var d = Docs.Sample();
        Assert.Equal(new long[] { 1 }, Run(d, Or(C(d, "D-KOKYAKU-CD", FilterOp.Equals, "K002"))));
    }
}
