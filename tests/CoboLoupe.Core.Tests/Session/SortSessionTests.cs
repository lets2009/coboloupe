using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Export;
using CoboLoupe.Core.Tests.Export;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Session;
using CoboLoupe.Core.Settings;
using CoboLoupe.Core.Sorting;

namespace CoboLoupe.Core.Tests.Session;

/// <summary>並べ替えを表示に組み込む（sample.dat：行 0 = K001/12345、行 1 = K002/6789、行 2 = K003/17901）。</summary>
public class SortSessionTests
{
    private static ViewerSession OpenSample()
    {
        var s = new ViewerSession(new AppSettings());
        var set = LayoutSet.FromCopybook(CopybookParser.ParseFile(Fx.P("sample.cpy")));
        s.Open(Fx.P("sample.dat"), Fx.P("sample.cpy"), set, FileFormat.Fixed, set.MaxLength, SourceEncoding.Auto);
        return s;
    }

    private static int Col(ViewerSession s, string name) => s.Columns.ToList().FindIndex(c => c.Header == name);

    private static void WaitSort(ViewerSession s)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (s.Sorting) { Assert.True(DateTime.UtcNow < until); Thread.Sleep(5); s.Tick(); }
    }

    private static void WaitView(ViewerSession s)
    {
        Assert.True(s.View!.Wait(TimeSpan.FromSeconds(30)));
        s.Tick();
    }

    private static long[] Rows(ViewerSession s) => Enumerable.Range(0, (int)s.ViewCount).Select(i => s.MapRow(i)).ToArray();

    private static FilterCondition NotK002(ViewerSession s) => new(s.VisibleColumns[Col(s, "D-KOKYAKU-CD")], FilterOp.NotEquals, "K002");

    [Fact] public void ToggleSort_AscDescOff()
    {
        using var s = OpenSample();
        int c = Col(s, "D-KINGAKU");
        Assert.Null(s.ToggleSort(c)); WaitSort(s);
        Assert.Equal(new long[] { 1, 0, 2 }, Rows(s));
        Assert.False(s.SortKeys[0].Descending);
        Assert.Equal("表示中: 並べ替え：D-KINGAKU ▲", s.StatusView);
        Assert.Null(s.ToggleSort(c)); WaitSort(s);
        Assert.Equal(new long[] { 2, 0, 1 }, Rows(s));
        Assert.Null(s.ToggleSort(c)); WaitSort(s);
        Assert.Null(s.View);
        Assert.Empty(s.SortKeys);
    }

    [Fact] public void Sort_AppliesToFilterResult()
    {
        using var s = OpenSample();
        Assert.Null(s.RunFilter(new[] { NotK002(s) }, true)); WaitView(s);
        Assert.Null(s.Sort(new[] { new SortKey(s.VisibleColumns[Col(s, "D-KINGAKU")], true) })); WaitSort(s);
        Assert.Equal(new long[] { 2, 0 }, Rows(s));
        Assert.Equal("表示中: 絞り込み結果・並べ替え：D-KINGAKU ▼", s.StatusView);
        s.ClearSort();
        Assert.Equal(new long[] { 0, 2 }, Rows(s)); // 絞り込みの結果（元の順）に戻る
    }

    [Fact] public void MultipleKeys_StatusSaysOthers()
    {
        using var s = OpenSample();
        Assert.Null(s.Sort(new[] { new SortKey(s.VisibleColumns[Col(s, "D-KUBUN")]), new SortKey(s.VisibleColumns[Col(s, "D-KINGAKU")], true) })); WaitSort(s);
        Assert.Equal(new long[] { 2, 0, 1 }, Rows(s));
        Assert.Equal("表示中: 並べ替え：D-KUBUN ▲ ほか", s.StatusView);
    }

    [Fact] public void Filter_ClearsSort()
    {
        using var s = OpenSample();
        Assert.Null(s.ToggleSort(Col(s, "D-KINGAKU"))); WaitSort(s);
        Assert.Null(s.RunFilter(new[] { NotK002(s) }, true)); WaitView(s);
        Assert.Empty(s.SortKeys);
        Assert.Equal(new long[] { 0, 2 }, Rows(s));
    }

    [Fact] public void GoTo_WhenSorted_FindsViewPosition()
    {
        using var s = OpenSample();
        Assert.Null(s.Sort(new[] { new SortKey(s.VisibleColumns[Col(s, "D-KINGAKU")], true) })); WaitSort(s);
        Assert.Equal(2, s.GoToTarget(1));
        Assert.Equal(0, s.GoToTarget(2));

        Assert.Null(s.RunFilter(new[] { NotK002(s) }, true)); WaitView(s);
        Assert.Null(s.Sort(new[] { new SortKey(s.VisibleColumns[Col(s, "D-KINGAKU")], true) })); WaitSort(s);
        Assert.Equal(-1, s.GoToTarget(1));
    }

    [Fact] public async Task Sorted_View_IsWhatExportsIterate()
    {
        using var s = OpenSample(); using var o = new OutFile();
        Assert.Null(s.ToggleSort(Col(s, "D-KINGAKU"))); WaitSort(s);
        var view = s.View!;
        await RecordWriter.WriteAsync(s.Doc!, o, i => view.GetRow(i), view.Count, null, default);
        var src = File.ReadAllBytes(Fx.P("sample.dat"));
        var expected = new[] { 1, 0, 2 }.SelectMany(r => src.Skip(r * 100).Take(100)).ToArray();
        Assert.Equal(expected, File.ReadAllBytes(o));
    }

    [Fact] public void Sort_WhileFiltering_IsRefused()
    {
        using var s = OpenSample();
        Assert.Null(s.RunFilter(new[] { NotK002(s) }, true)); // Tick 前は実行中の扱い
        Assert.Equal("絞り込みが終わってから並べ替えてください", s.ToggleSort(Col(s, "D-KINGAKU")));
        Assert.Empty(s.SortKeys);
    }

    [Fact] public void DeletingRows_ClearsSort()
    {
        using var s = OpenSample();
        Assert.Null(s.ToggleSort(Col(s, "D-KINGAKU"))); WaitSort(s);
        s.Doc!.DeleteRows(new long[] { 0 });
        s.OnEditsChanged();
        Assert.Empty(s.SortKeys);
        Assert.Null(s.View);
    }

    [Fact] public void CancelSort_SaysCancelled_AndKeepsView()
    {
        using var s = OpenSample();
        Assert.Null(s.ToggleSort(Col(s, "D-KINGAKU")));
        s.CancelSort();
        Assert.False(s.Sorting);
        Assert.Equal("並べ替えを中止しました", s.FilterStatus.Text);
        Assert.Empty(s.SortKeys);
        Assert.Null(s.View);
    }

    // ---- レビューの指摘 ----
    [Fact] public void StructuralEdit_WhileWholeFileSortRuns_CancelsIt()
    {
        using var s = OpenSample();
        Assert.Null(s.ToggleSort(Col(s, "D-KINGAKU"))); // Tick 前なので並べ替えは実行中の扱い
        s.Doc!.DuplicateRow(0);
        s.OnEditsChanged();
        WaitSort(s);
        Assert.Empty(s.SortKeys);
        Assert.Null(s.View);
        Assert.Equal(4, s.ViewCount);
    }

    [Fact] public void EditedOnly_Sorted_EditResetsSort()
    {
        using var s = OpenSample();
        var kin = s.VisibleColumns[Col(s, "D-KINGAKU")];
        Assert.True(s.Doc!.TrySetCell(0, kin, "1", out _));
        Assert.True(s.Doc.TrySetCell(2, kin, "2", out _));
        s.OnEditsChanged();
        s.ToggleEditedOnly();
        Assert.Null(s.Sort(new[] { new SortKey(kin, true) })); WaitSort(s);
        Assert.Equal(new long[] { 2, 0 }, Rows(s));
        Assert.True(s.Doc.TrySetCell(1, kin, "3", out _));
        s.OnEditsChanged();
        Assert.Empty(s.SortKeys);
        Assert.Equal(new long[] { 0, 1, 2 }, Rows(s));
        Assert.DoesNotContain("並べ替え", s.StatusView);
    }

    [Fact] public void FindInView_IsExact()
    {
        using var s = OpenSample();
        Assert.Equal(1, s.FindInView(1));
        Assert.Null(s.RunFilter(new[] { NotK002(s) }, true)); WaitView(s);
        Assert.Equal(-1, s.FindInView(1));
        Assert.Equal(1, s.FindInView(2));
    }
}
