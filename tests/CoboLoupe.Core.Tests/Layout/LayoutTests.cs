using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Core.Tests.Layout;

public static class L
{
    public static readonly IReadOnlyDictionary<int, int> Empty = new Dictionary<int, int>();
    public static LayoutSet FromText(string text) => LayoutSet.FromCopybook(CopybookParser.Parse(text, "t.cpy", _ => null));
    public static LayoutSet Sample() => LayoutSet.FromCopybook(CopybookParser.ParseFile(Fx.P("sample.cpy")));
}

public class LayoutBuilderTests
{
    [Fact] public void Sample_OffsetsAndLength()
    {
        var l = L.Sample().Layouts[0];
        Assert.Equal("DETAIL-REC", l.Name);
        Assert.Equal(100, l.Length);
        var c = l.Columns(L.Empty).ToDictionary(x => x.DisplayName);
        Assert.Equal((0, 1), (c["D-KUBUN"].Field.Offset, c["D-KUBUN"].Field.Length));
        Assert.Equal((11, 40, FieldKind.National), (c["D-KOKYAKU-NM"].Field.Offset, c["D-KOKYAKU-NM"].Field.Length, c["D-KOKYAKU-NM"].Field.Kind));
        Assert.Equal((51, 6, FieldKind.Packed, 11), (c["D-KINGAKU"].Field.Offset, c["D-KINGAKU"].Field.Length, c["D-KINGAKU"].Field.Kind, c["D-KINGAKU"].Field.Digits));
        Assert.True(c["D-KINGAKU"].Field.Signed);
        Assert.Equal(57, c["D-ITEM(1)"].Field.Offset);
        Assert.Equal(67, c["D-ITEM(3)"].Field.Offset);
        Assert.Equal(72, c["D-FILLER"].Field.Offset);
        Assert.Equal("DETAIL-REC.D-OCCURS-AREA.D-ITEM(2)", c["D-ITEM(2)"].Path);
        Assert.Equal("S9(11) COMP-3", c["D-KINGAKU"].Field.Picture);
    }

    [Theory]
    [InlineData("9(4) COMP", 2)]
    [InlineData("S9(9) COMP", 4)]
    [InlineData("9(10) COMP", 8)]
    [InlineData("S9(7)V99 COMP-3", 5)]
    [InlineData("N(3)", 6)]
    [InlineData("S9(3) SIGN LEADING SEPARATE", 4)]
    [InlineData("9(3)PP", 3)]
    [InlineData("ZZ,ZZ9.99", 9)]
    [InlineData("S9(5)", 5)]
    public void FieldLengths(string pic, int len)
    {
        var l = L.FromText($"01 R.\n 05 A PIC {pic}.\n").Layouts[0];
        Assert.Equal(len, l.Length);
        Assert.Equal(len, l.AllColumns[0].Field.Length);
    }

    [Fact] public void PScaling_IsNegativeScale() =>
        Assert.Equal(-2, L.FromText("01 R.\n 05 A PIC 9(3)PP.\n").Layouts[0].AllColumns[0].Field.Scale);

    [Fact] public void EditedPicture_IsAlphanumeric() =>
        Assert.Equal(FieldKind.Alphanumeric, L.FromText("01 R.\n 05 A PIC ZZ9.\n").Layouts[0].AllColumns[0].Field.Kind);

    [Fact] public void Occurs_Nested_Names()
    {
        var l = L.FromText("01 R.\n 05 G OCCURS 2.\n  10 X OCCURS 3 PIC X.\n").Layouts[0];
        var cols = l.Columns(L.Empty);
        Assert.Equal(new[] { "X(1,1)", "X(1,2)", "X(1,3)", "X(2,1)", "X(2,2)", "X(2,3)" }, cols.Select(c => c.DisplayName));
        Assert.Equal(3, cols.First(c => c.DisplayName == "X(2,1)").Field.Offset);
        Assert.Equal(6, l.Length);
    }

    [Fact] public void Redefines_GroupsAndSelection()
    {
        var l = L.FromText("01 R.\n 05 A PIC X(4).\n 05 B REDEFINES A.\n  10 B1 PIC 9(2).\n  10 B2 PIC 9(2).\n 05 C PIC X.\n").Layouts[0];
        var g = Assert.Single(l.Groups);
        Assert.Equal(new[] { "A", "B" }, g.AlternativeNames);
        Assert.Equal(new[] { "A", "C" }, l.Columns(L.Empty).Select(c => c.DisplayName));
        Assert.Equal(new[] { "B1", "B2", "C" }, l.Columns(new Dictionary<int, int> { [g.Id] = 1 }).Select(c => c.DisplayName));
        Assert.Equal(5, l.Length);
        Assert.Equal(4, l.Find("C")!.Field.Offset);
        Assert.Equal(2, l.Find("B2")!.Field.Offset);
    }

    [Fact] public void Redefines_LongerAlternative_TakesMax()
    {
        var l = L.FromText("01 R.\n 05 A PIC X(2).\n 05 B REDEFINES A PIC X(5).\n 05 C PIC X.\n").Layouts[0];
        Assert.Equal(6, l.Length);
        Assert.Equal(5, l.Find("C")!.Field.Offset);
    }

    [Fact] public void Redefines_Nested_HiddenByOuterSelection()
    {
        var l = L.FromText("01 R.\n 05 A PIC X(4).\n 05 B REDEFINES A.\n  10 B1 PIC X(2).\n  10 B2 REDEFINES B1 PIC 9(2).\n  10 B3 PIC X(2).\n").Layouts[0];
        Assert.Equal(2, l.Groups.Count);
        var outer = l.Groups.First(g => g.AlternativeNames[0] == "A");
        var inner = l.Groups.First(g => g.AlternativeNames[0] == "B1");
        Assert.Equal(new[] { "A" }, l.Columns(new Dictionary<int, int> { [inner.Id] = 1 }).Select(c => c.DisplayName));
        Assert.Equal(new[] { "B2", "B3" }, l.Columns(new Dictionary<int, int> { [outer.Id] = 1, [inner.Id] = 1 }).Select(c => c.DisplayName));
    }

    [Fact] public void MultipleRecords_MaxLength()
    {
        var s = L.FromText("01 H.\n 05 A PIC X(10).\n01 D.\n 05 B PIC X(30).\n");
        Assert.Equal(2, s.Layouts.Count);
        Assert.Equal(30, s.MaxLength);
    }

    [Fact] public void DependingOn_UsesMaxOccurs() =>
        Assert.Equal(12, L.FromText("01 R.\n 05 N PIC 9(2).\n 05 V PIC X(2) OCCURS 1 TO 5 DEPENDING ON N.\n").Layouts[0].Length);

    [Fact] public void FillerColumn_Flagged() =>
        Assert.True(L.FromText("01 R.\n 05 FILLER PIC X.\n").Layouts[0].AllColumns[0].IsFiller);

    [Fact] public void Conditions_CarriedToField() =>
        Assert.Equal("IS-ONE", L.FromText("01 R.\n 05 A PIC 9.\n  88 IS-ONE VALUE 1.\n").Layouts[0].AllColumns[0].Field.Conditions[0].Name);

    [Fact] public void HasBinaryFields()
    {
        Assert.True(L.Sample().Layouts[0].HasBinaryFields);
        Assert.False(L.FromText("01 R.\n 05 A PIC X.\n").Layouts[0].HasBinaryFields);
    }

    [Fact] public void ElementaryWithoutPic_Throws() =>
        Assert.Throws<CopybookException>(() => L.FromText("01 R.\n 05 A COMP-3.\n"));

    [Fact] public void PackedWithAlphaPic_Throws() =>
        Assert.Throws<CopybookException>(() => L.FromText("01 R.\n 05 A PIC X(3) COMP-3.\n"));

    [Fact] public void TooManyBinaryDigits_Throws() =>
        Assert.Throws<CopybookException>(() => L.FromText("01 R.\n 05 A PIC 9(19) COMP.\n"));
}

public class LegacyXlsxLayoutReaderTests
{
    [Fact] public void ReadsSample()
    {
        var l = LegacyXlsxLayoutReader.Read(Fx.P("sample_layout.xlsx"));
        Assert.Equal("明細", l.Name);
        Assert.Equal(100, l.Length);
        var c = l.Columns(L.Empty).ToDictionary(x => x.DisplayName);
        Assert.Equal((51, 6, FieldKind.Packed, 11, true), (c["金額"].Field.Offset, c["金額"].Field.Length, c["金額"].Field.Kind, c["金額"].Field.Digits, c["金額"].Field.Signed));
        Assert.Equal(FieldKind.National, c["顧客名"].Field.Kind);
        Assert.Equal(FieldKind.Zoned, c["区分"].Field.Kind);
    }

    [Fact] public void DecodesSameAsCopybook()
    {
        var a = LegacyXlsxLayoutReader.Read(Fx.P("sample_layout.xlsx")).Find("金額")!;
        var b = L.Sample().Layouts[0].Find("D-KINGAKU")!;
        var rec = File.ReadAllBytes(Fx.P("sample.dat")).AsSpan(0, 100).ToArray();
        Assert.Equal(FieldCodec.Decode(b.Field, rec).Text, FieldCodec.Decode(a.Field, rec).Text);
        Assert.Equal("00000012345", FieldCodec.Decode(a.Field, rec).Text);
    }
}

public class LayoutSelectorTests
{
    [Fact] public void PicksByValue()
    {
        var set = L.FromText("01 H.\n 05 K PIC X.\n 05 HA PIC X(3).\n01 D.\n 05 K PIC X.\n 05 DA PIC 9(3).\n");
        var sel = new LayoutSelector(set, new[] { new LayoutRule("K", "H", "H"), new LayoutRule("K", "D", "D") });
        Assert.Equal(0, sel.Select("Habc"u8));
        Assert.Equal(1, sel.Select("D123"u8));
        Assert.Equal(-1, sel.Select("Z123"u8));
    }

    [Fact] public void TrimsTrailingSpacesOfValue()
    {
        var set = L.FromText("01 H.\n 05 K PIC X(2).\n");
        var sel = new LayoutSelector(set, new[] { new LayoutRule("K", "A ", "H") });
        Assert.Equal(0, sel.Select("A "u8));
    }

    [Fact] public void UnknownField_Throws()
    {
        var set = L.FromText("01 H.\n 05 K PIC X.\n");
        Assert.Throws<ArgumentException>(() => new LayoutSelector(set, new[] { new LayoutRule("NOPE", "1", "H") }));
    }
}
