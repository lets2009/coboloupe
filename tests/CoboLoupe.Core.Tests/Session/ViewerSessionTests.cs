using System.Text;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Session;
using CoboLoupe.Core.Settings;

namespace CoboLoupe.Core.Tests.Session;

/// <summary>画面に依存しない状態管理（WinForms の MainForm から切り出したもの）。</summary>
public class ViewerSessionTests
{
    private static ViewerSession OpenSample(AppSettings? settings = null)
    {
        var s = new ViewerSession(settings ?? new AppSettings());
        var set = LayoutSet.FromCopybook(CopybookParser.ParseFile(Fx.P("sample.cpy")));
        s.Open(Fx.P("sample.dat"), Fx.P("sample.cpy"), set, FileFormat.Fixed, set.MaxLength, SourceEncoding.Auto);
        return s;
    }

    private static int Col(ViewerSession s, string name) => s.Columns.ToList().FindIndex(c => c.Header == name);

    private static void WaitView(ViewerSession s)
    {
        Assert.True(s.View!.Wait(TimeSpan.FromSeconds(30)));
        s.Tick();
    }

    // 区分で DATA-A / DATA-B（REDEFINES）を読み分けるレコードと、別の 01（TRL）
    private const string RedefCpy =
        "       01 REC.\n         05 KBN PIC X.\n         05 DATA-A PIC X(4).\n         05 DATA-B REDEFINES DATA-A.\n           10 B1 PIC 9(2).\n           10 B2 PIC X(2).\n" +
        "       01 TRL.\n         05 KBN PIC X.\n         05 CNT PIC 9(4).\n";

    private sealed class RedefFiles : IDisposable
    {
        public readonly TempFile Data = new(Encoding.ASCII.GetBytes("AabcdB12ef90003"));
        public readonly TempFile Cpy = TempFile.Text(RedefCpy, Encoding.ASCII, ".cpy");
        public void Dispose() { Data.Dispose(); Cpy.Dispose(); }
    }

    private static ViewerSession OpenRedef(RedefFiles f, AppSettings settings)
    {
        var s = new ViewerSession(settings);
        var set = LayoutSet.FromCopybook(CopybookParser.ParseFile(f.Cpy));
        s.Open(f.Data, f.Cpy, set, FileFormat.Fixed, 5, SourceEncoding.Auto);
        return s;
    }

    [Fact] public void Open_ColumnsCountAndStatus()
    {
        var settings = new AppSettings();
        using var s = OpenSample(settings);
        Assert.Equal(new[] { "D-KUBUN", "D-KOKYAKU-CD", "D-KOKYAKU-NM", "D-KINGAKU" }, s.Columns.Take(4).Select(c => c.Header));
        Assert.Equal(3, s.ViewCount);
        Assert.Equal(new[] { "DETAIL-REC" }, s.LayoutChoices);
        Assert.Equal("固定長 100 バイト", s.StatusFile);
        Assert.Equal("3 件", s.StatusCount);
        Assert.Equal("編集なし", s.StatusEdits);
        Assert.Equal(Fx.P("sample.dat"), settings.Recent[0].DataPath);
        Assert.Equal(FileFormat.Fixed, settings.GetPair(Fx.P("sample.dat"), Fx.P("sample.cpy")).Format);
        Assert.Contains("PIC X(10)", s.Columns[1].Tooltip);
        Assert.True(s.Columns[Col(s, "D-KINGAKU")].RightAlign);
        Assert.False(s.Columns[Col(s, "D-KOKYAKU-CD")].RightAlign);
    }

    [Fact] public void Closed_Status()
    {
        using var s = new ViewerSession(new AppSettings());
        Assert.Null(s.Doc);
        Assert.Equal(0, s.ViewCount);
        Assert.Contains("データを開いてください", s.StatusFile);
    }

    [Fact] public void GetCell_TextHexBoth()
    {
        using var s = OpenSample();
        Assert.Equal("山田太郎", s.GetCell(0, Col(s, "D-KOKYAKU-NM")).Text);
        Assert.Equal("1", s.RowHeader(0));
        s.SetMode(DisplayMode.Hex);
        Assert.Equal("32", s.GetCell(0, Col(s, "D-KUBUN")).Text);
        Assert.False(s.Columns[Col(s, "D-KINGAKU")].RightAlign);
        s.SetMode(DisplayMode.Both);
        var c = s.GetCell(0, Col(s, "D-KUBUN"));
        Assert.Equal("2", c.Text);
        Assert.Equal("32", c.Text2);
    }

    [Fact] public void Tooltip_ShowsHexForInvalidOrHexMode()
    {
        using var s = OpenSample();
        Assert.Null(s.GetTooltip(0, Col(s, "D-KOKYAKU-CD")));
        s.SetMode(DisplayMode.Both);
        Assert.Contains("16進: 4B 30 30 31", s.GetTooltip(0, Col(s, "D-KOKYAKU-CD")));
    }

    [Fact] public void RunFilter_AndClear()
    {
        using var s = OpenSample();
        var col = s.CurrentLayout!.Find("D-KOKYAKU-CD")!;
        Assert.Null(s.RunFilter(new[] { new FilterCondition(col, FilterOp.Equals, "K002") }, true));
        Assert.True(s.FilterRunning);
        WaitView(s);
        Assert.False(s.FilterRunning);
        Assert.Equal(1, s.ViewCount);
        Assert.Equal(1, s.MapRow(0));
        Assert.Equal("2", s.RowHeader(0));
        Assert.Contains("一致 1 件", s.FilterStatus.Text);
        Assert.Equal("表示中: 絞り込み結果", s.StatusView);
        s.ClearView();
        Assert.Null(s.View);
        Assert.Equal(3, s.ViewCount);
        Assert.Equal("", s.StatusView);
    }

    [Fact] public void RunFilter_BadValue_ReturnsError()
    {
        using var s = OpenSample();
        var col = s.CurrentLayout!.Find("D-KINGAKU")!;
        var err = s.RunFilter(new[] { new FilterCondition(col, FilterOp.Equals, "abc") }, true);
        Assert.NotNull(err);
        Assert.Null(s.View);
        Assert.True(s.FilterStatus.IsError);
    }

    [Fact] public void RunFilter_NoConditions_Clears()
    {
        using var s = OpenSample();
        Assert.Null(s.RunFilter(Array.Empty<FilterCondition>(), true));
        Assert.Null(s.View);
    }

    [Fact] public void FilterByValue_UsesFocusedCell()
    {
        using var s = OpenSample();
        Assert.Null(s.FilterByValue(1, Col(s, "D-KOKYAKU-CD")));
        WaitView(s);
        Assert.Equal(1, s.ViewCount);
        Assert.Equal("D-KOKYAKU-CD ＝ 「K002」", s.ViewLabel);
    }

    [Fact] public void GoToTarget_InFilter_FirstMatchAtOrAfter()
    {
        using var s = OpenSample();
        var col = s.CurrentLayout!.Find("D-KOKYAKU-CD")!;
        s.RunFilter(new[] { new FilterCondition(col, FilterOp.Between, "K002", "K003") }, true);
        WaitView(s);
        Assert.Equal(2, s.ViewCount);
        Assert.Equal(0, s.GoToTarget(0));
        Assert.Equal(1, s.GoToTarget(2));
        Assert.Equal(1, s.GoToTarget(99));
        s.ClearView();
        Assert.Equal(2, s.GoToTarget(99));
    }

    [Fact] public void Edit_MarksCellAndStatus()
    {
        using var s = OpenSample();
        int nm = Col(s, "D-KOKYAKU-NM");
        Assert.Null(s.CommitEdit(0, nm, "田中"));
        s.OnEditsChanged();
        var c = s.GetCell(0, nm);
        Assert.Equal("田中", c.Text);
        Assert.True((c.Flags & CellFlags.Edited) != 0);
        Assert.StartsWith("編集 1 件", s.StatusEdits);
        Assert.True(s.HasUnsavedEdits);
        Assert.NotNull(s.CommitEdit(0, Col(s, "D-KINGAKU"), "abc"));
    }

    [Fact] public void Edit_InHexMode_Refused()
    {
        using var s = OpenSample();
        s.SetMode(DisplayMode.Hex);
        Assert.Contains("16進表示では編集できません", s.CommitEdit(0, 0, "1"));
    }

    [Fact] public void DeleteDuringFilter_ClearsView()
    {
        using var s = OpenSample();
        var col = s.CurrentLayout!.Find("D-KOKYAKU-CD")!;
        s.RunFilter(new[] { new FilterCondition(col, FilterOp.Equals, "K002") }, true);
        WaitView(s);
        s.Doc!.DeleteRows(s.DocRows(0, 0));
        var change = s.OnEditsChanged();
        Assert.True((change & SessionChange.RowCount) != 0);
        Assert.Null(s.View);
        Assert.Equal(2, s.ViewCount);
        Assert.Contains("絞り込みを解除しました", s.FilterStatus.Text);
    }

    [Fact] public void EditedOnly_FollowsEdits()
    {
        using var s = OpenSample();
        Assert.Null(s.CommitEdit(2, Col(s, "D-KOKYAKU-NM"), "Ｘ"));
        s.OnEditsChanged();
        s.ToggleEditedOnly();
        Assert.True(s.EditedOnly);
        Assert.Equal(1, s.ViewCount);
        Assert.Equal(2, s.MapRow(0));
        Assert.Null(s.CommitEdit(0, Col(s, "D-KOKYAKU-NM"), "Ｙ")); // 表示行 0 = 元の 3 行目
        s.OnEditsChanged();
        Assert.Equal(1, s.ViewCount);
        s.ToggleEditedOnly();
        Assert.False(s.EditedOnly);
        Assert.Equal(3, s.ViewCount);
    }

    [Fact] public void BuildCopy_WithAndWithoutHeader()
    {
        using var s = OpenSample();
        var c = s.BuildCopy(0, 1, 1, 2, true)!.Value;
        Assert.Equal("D-KOKYAKU-CD\tD-KOKYAKU-NM\r\nK001\t山田太郎\r\nK002\t鈴木花子\r\n", c.Tsv);
        Assert.Equal(2, c.Rows);
        Assert.Equal(2, c.Cols);
        Assert.Contains("<table>", c.Html);
        Assert.Equal("K001\r\n", s.BuildCopy(0, 0, 1, 1, false)!.Value.Tsv);
    }

    [Fact] public void Hidden_And_Filler()
    {
        var settings = new AppSettings();
        using var s = OpenSample(settings);
        s.SetHidden(new[] { "D-FILLER" });
        Assert.DoesNotContain(s.Columns, c => c.Header == "D-FILLER");
        Assert.Contains("D-FILLER", s.Pair.HiddenColumns);

        using var data = new TempFile(Encoding.ASCII.GetBytes("ab"));
        using var cpy = TempFile.Text("       01 R.\n         05 A PIC X.\n         05 FILLER PIC X.\n", Encoding.ASCII, ".cpy");
        using var s2 = new ViewerSession(settings);
        var set = LayoutSet.FromCopybook(CopybookParser.ParseFile(cpy));
        s2.Open(data, cpy, set, FileFormat.Fixed, 2, SourceEncoding.Auto);
        Assert.Equal(2, s2.Columns.Count);
        s2.SetShowFiller(false);
        Assert.Single(s2.Columns);
        Assert.False(s2.Pair.ShowFiller);
    }

    [Fact] public void ChooseRedefines_SavedPerLayout()
    {
        using var f = new RedefFiles();
        var settings = new AppSettings();
        using var s = OpenRedef(f, settings);
        Assert.Contains(s.Columns, c => c.Header == "DATA-A");
        var g = s.CurrentLayout!.Groups[0].Id;
        s.ChooseRedefines(g, 1);
        Assert.Contains(s.Columns, c => c.Header == "B1");
        Assert.Equal(1, s.Pair.RedefinesSelection[g]);
    }

    [Fact] public void Rules_ViewChoice_FiltersAndForcesRedefines()
    {
        using var f = new RedefFiles();
        var settings = new AppSettings();
        using var s = OpenRedef(f, settings);
        Assert.Null(s.ApplyRules(new List<LayoutRule>
        {
            new("KBN", "A", "REC"), new("KBN", "B", "REC", "DATA-B"), new("KBN", "9", "TRL"),
        }));
        Assert.Equal(new[] { "全種別（先頭の解釈で表示）", "REC", "REC（DATA-B）", "TRL" }, s.LayoutChoices);
        Assert.True(s.ChooseLayout(2));
        WaitView(s);
        Assert.Equal(1, s.ViewCount);
        Assert.Equal(1, s.MapRow(0));
        Assert.Contains(s.Columns, c => c.Header == "B1");
        Assert.Empty(s.Pair.RedefinesSelection); // 規則で決まる分は保存しない
        Assert.Contains("種別", s.ViewLabel);
        var hex = s.HexFor(0, 0)!.Value;
        Assert.Contains("種別: REC（DATA-B）", hex.Caption);

        Assert.True(s.ChooseLayout(3));
        WaitView(s);
        Assert.Equal(2, s.MapRow(0));
        Assert.Contains(s.Columns, c => c.Header == "CNT");

        s.ChooseLayout(0);
        Assert.Null(s.View);
        Assert.Equal(3, s.ViewCount);
    }

    [Fact] public void ApplyRules_Bad_ReturnsMessageAndDropsSelector()
    {
        using var f = new RedefFiles();
        using var s = OpenRedef(f, new AppSettings());
        var msg = s.ApplyRules(new List<LayoutRule> { new("KBN", "B", "REC", "NOPE") });
        Assert.NotNull(msg);
        Assert.Null(s.Doc!.Selector);
    }

    [Fact] public void HexFor_CaptionAndHighlight()
    {
        using var s = OpenSample();
        var h = s.HexFor(0, Col(s, "D-KOKYAKU-CD"))!.Value;
        Assert.Equal(100, h.Rec.Length);
        Assert.Equal(1, h.HlOffset);
        Assert.Equal(10, h.HlLength);
        Assert.StartsWith("レコード 1（100 バイト）", h.Caption);
        Assert.Contains("選択セル D-KOKYAKU-CD", h.Caption);
    }

    [Fact] public void ColumnWidths_FromPairSettings()
    {
        var settings = new AppSettings();
        using (var s = OpenSample(settings)) s.SetColumnWidth("D-KOKYAKU-CD", 222);
        using var s2 = OpenSample(settings);
        Assert.Equal(222, s2.Columns[1].SavedWidth);
        Assert.Null(s2.Columns[0].SavedWidth);
        Assert.True(s2.Columns[2].WidthChars >= 20);
    }
}
