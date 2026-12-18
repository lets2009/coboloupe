using System.Text;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;

namespace CoboLoupe.Core.Tests.Editing;

public class DataDocumentTests
{
    [Fact] public void Reads_SampleValues()
    {
        using var d = Docs.Sample();
        Assert.Equal(3, d.RowCount);
        Assert.Equal("K002", d.GetCell(1, d.Col("D-KOKYAKU-CD")).Text);
        Assert.Equal("鈴木花子", d.GetCell(1, d.Col("D-KOKYAKU-NM")).Text);
        Assert.Equal("00000006789", d.GetCell(1, d.Col("D-KINGAKU")).Text);
    }

    [Fact] public void SetField_PatchesOnlyThatField()
    {
        using var d = Docs.Sample();
        var c = d.Col("D-KINGAKU");
        Assert.True(d.TrySetCell(1, c, "-500", out _));
        Assert.Equal("-00000000500", d.GetCell(1, c).Text);
        var before = Docs.Raw("sample.dat", 1);
        var after = d.Rec(1);
        Assert.Equal(before.Take(51), after.Take(51));
        Assert.Equal(before.Skip(57), after.Skip(57));
        Assert.True(d.Edits.IsFieldEdited(1, c.Field));
        Assert.False(d.Edits.IsFieldEdited(1, d.Col("D-KUBUN").Field));
        Assert.False(d.Edits.IsRowEdited(0));
        Assert.True(d.Edits.HasChanges);
        Assert.Equal(1, d.Edits.ChangedRecordCount);
    }

    [Fact] public void SetCell_InvalidRejected()
    {
        using var d = Docs.Sample();
        Assert.False(d.TrySetCell(0, d.Col("D-KUBUN"), "AB", out var err));
        Assert.NotNull(err);
        Assert.False(d.Edits.HasChanges);
    }

    [Fact] public void Delete_And_Duplicate_ShiftRows()
    {
        using var d = Docs.Sample();
        var cd = d.Col("D-KOKYAKU-CD");
        d.DuplicateRow(0);
        Assert.Equal(4, d.RowCount);
        Assert.Equal("K001", d.GetCell(1, cd).Text);
        Assert.Equal("K002", d.GetCell(2, cd).Text);
        Assert.True(d.Edits.IsRowEdited(1));
        d.DeleteRows(new long[] { 2 });
        Assert.Equal(3, d.RowCount);
        Assert.Equal("K003", d.GetCell(2, cd).Text);
        Assert.Equal(1, d.Edits.DeletedCount);
        Assert.Equal(1, d.Edits.InsertedCount);
    }

    [Fact] public void Undo_Redo_EachOperation()
    {
        using var d = Docs.Sample();
        var c = d.Col("D-KINGAKU");
        d.TrySetCell(0, c, "1", out _);
        d.DeleteRows(new long[] { 1 });
        Assert.Equal(2, d.RowCount);
        Assert.True(d.Edits.Undo());
        Assert.Equal(3, d.RowCount);
        Assert.Equal("00000000001", d.GetCell(0, c).Text);
        Assert.True(d.Edits.Undo());
        Assert.Equal("00000012345", d.GetCell(0, c).Text);
        Assert.False(d.Edits.CanUndo);
        Assert.False(d.Edits.HasChanges);
        Assert.True(d.Edits.Redo());
        Assert.Equal("00000000001", d.GetCell(0, c).Text);
        Assert.True(d.Edits.CanRedo);
        d.TrySetCell(2, c, "2", out _);
        Assert.False(d.Edits.CanRedo);
    }

    [Fact] public void Edit_DuplicatedRow_IndependentOfOriginal()
    {
        using var d = Docs.Sample();
        var c = d.Col("D-KINGAKU");
        d.DuplicateRow(0);
        d.TrySetCell(1, c, "7", out _);
        Assert.Equal("00000000007", d.GetCell(1, c).Text);
        Assert.Equal("00000012345", d.GetCell(0, c).Text);
        Assert.Equal(0, d.Edits.ChangedRecordCount);
    }

    [Fact] public void LineSequential_EditBeyondShortLine_Extends()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("1\nXYZW\n"));
        using var d = Docs.FromText(f, FileFormat.LineSequential, "01 R.\n 05 A PIC X.\n 05 B PIC X(2).\n 05 C PIC X(2).\n");
        Assert.True(d.TrySetCell(0, d.Col("C"), "AB", out _));
        Assert.Equal(Encoding.ASCII.GetBytes("1  AB"), d.Rec(0));
        Assert.True(d.TrySetCell(0, d.Col("A"), "2", out _));
        Assert.Equal(Encoding.ASCII.GetBytes("2  AB"), d.Rec(0));
    }

    [Fact] public void LineSequential_EditInsideShortLine_KeepsLength()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("12\n"));
        using var d = Docs.FromText(f, FileFormat.LineSequential, "01 R.\n 05 A PIC X.\n 05 B PIC X(4).\n");
        Assert.True(d.TrySetCell(0, d.Col("A"), "9", out _));
        Assert.Equal(Encoding.ASCII.GetBytes("92"), d.Rec(0));
    }

    [Fact] public void EditedRowNumbers_ListsPatchedAndInserted()
    {
        using var d = Docs.Sample();
        d.TrySetCell(2, d.Col("D-KINGAKU"), "1", out _);
        d.DuplicateRow(0);
        Assert.Equal(new long[] { 1, 3 }, d.Edits.EditedRowNumbers().ToArray());
    }
}

public class EditSetTests
{
    [Fact] public void LargeSource_ResolveIsFast()
    {
        var e = new EditSet(10_000_000_000);
        e.DeleteRows(new long[] { 5 });
        Assert.Equal(9_999_999_999, e.RowCount);
        Assert.Equal(6, e.Resolve(5).SourceIndex);
        Assert.Equal(4, e.Resolve(4).SourceIndex);
        Assert.Equal(9_999_999_999, e.Resolve(9_999_999_998).SourceIndex);
    }

    [Fact] public void DeleteManyRows_MergesRanges()
    {
        var e = new EditSet(100);
        e.DeleteRows(Enumerable.Range(10, 50).Select(i => (long)i).ToList());
        Assert.Equal(50, e.RowCount);
        Assert.Equal(60, e.Resolve(10).SourceIndex);
        Assert.Equal(50, e.DeletedCount);
    }

    [Fact] public void SourceCountGrew_AppendsRows_SurvivesUndo()
    {
        var e = new EditSet(10);
        e.DeleteRows(new long[] { 0 });
        e.SourceCountGrew(20);
        Assert.Equal(19, e.RowCount);
        Assert.Equal(19, e.Resolve(18).SourceIndex);
        e.Undo();
        Assert.Equal(20, e.RowCount);
        e.Redo();
        Assert.Equal(19, e.RowCount);
    }
}
