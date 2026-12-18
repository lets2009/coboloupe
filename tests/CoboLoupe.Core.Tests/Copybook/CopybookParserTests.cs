using System.Text;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Fields;

namespace CoboLoupe.Core.Tests.Copybook;

public class CopybookParserTests
{
    static CopybookDocument P(string text, Func<string, string?>? resolve = null) =>
        CopybookParser.Parse(text, "t.cpy", resolve ?? (_ => null));
    static DataItem R(string text, Func<string, string?>? resolve = null) => P(text, resolve).Records[0];

    [Fact] public void Parses_SampleFixture()
    {
        var d = CopybookParser.ParseFile(Fx.P("sample.cpy"));
        var r = Assert.Single(d.Records);
        Assert.Equal("DETAIL-REC", r.Name);
        Assert.Equal(new[] { "D-KUBUN", "D-KOKYAKU-CD", "D-KOKYAKU-NM", "D-KINGAKU", "D-OCCURS-AREA", "D-FILLER" }, r.Children.Select(c => c.Name));
        Assert.Equal(3, r.Children[4].Children[0].Occurs);
        Assert.Equal(UsageKind.Packed, r.Children[3].Usage);
        Assert.Equal("S9(11)", r.Children[3].Picture);
        Assert.Equal(SignPosition.TrailingOverpunch, r.Children[3].Sign);
        Assert.Equal(UsageKind.National, r.Children[2].Usage);
        Assert.Equal(5, r.Children[3].Line);
    }

    [Fact] public void FixedFormat_IgnoresSequenceAndCommentAndCol73()
    {
        var text =
            "000100 01  REC.                                                         XXXXXXXX\n" +
            "000200*    05  NOT-THIS PIC X.\n" +
            "000300/\n" +
            "000400     05  A        PIC X(2).                                       IGNORED.\n" +
            "000500     05  B        PIC 9(3).\n";
        var r = R(text);
        Assert.Equal(new[] { "A", "B" }, r.Children.Select(c => c.Name));
    }

    [Fact] public void FreeFormat_Works()
    {
        var r = R("01 A.\n05 B PIC X(2).\n05 C PIC 9.\n");
        Assert.Equal(new[] { "B", "C" }, r.Children.Select(c => c.Name));
    }

    [Fact] public void JapaneseDataNames_ShiftJis() // Review Focus 1
    {
        using var f = TempFile.Text("       01  顧客レコード.\r\n           05  顧客名  PIC N(10).\r\n           05  金額    PIC S9(9) COMP-3.\r\n", Fx.Sjis);
        var r = CopybookParser.ParseFile(f).Records[0];
        Assert.Equal("顧客レコード", r.Name);
        Assert.Equal("顧客名", r.Children[0].Name);
        Assert.Equal(UsageKind.Packed, r.Children[1].Usage);
    }

    [Fact] public void JapaneseFixedFormat_Col73CountsBytes()
    {
        // 日本語は 2 バイトとして桁を数える。73 桁目以降（バイト位置）は無視。
        var line = "       01  顧客.".PadRight(0);
        var body = "           05  顧客名称項目  PIC N(5).";
        int bytes = Fx.Sjis.GetByteCount(body);
        var padded = body + new string(' ', 72 - bytes) + "ZZZZ";
        using var f = TempFile.Text(line + "\r\n" + padded + "\r\n", Fx.Sjis);
        Assert.Equal("顧客名称項目", CopybookParser.ParseFile(f).Records[0].Children[0].Name);
    }

    [Fact] public void PicVariants()
    {
        var r = R("01 R.\n 05 A PIC S9(5)V9(2).\n 05 B PICTURE IS 9(3)V99.\n 05 C PIC X(5) VALUE SPACE.\n 05 D pic n(3) usage national.\n 05 E PIC S9(4) SIGN LEADING SEPARATE.\n 05 F PIC X(3) VALUE 'A.B'.\n");
        Assert.Equal(new[] { "S9(5)V9(2)", "9(3)V99", "X(5)", "N(3)", "S9(4)", "X(3)" }, r.Children.Select(c => c.Picture));
        Assert.Equal(SignPosition.LeadingSeparate, r.Children[4].Sign);
        Assert.Equal(6, r.Children.Count);
    }

    [Fact] public void Usage_AllForms()
    {
        var r = R("01 R.\n 05 A PIC 9(4) COMP.\n 05 B PIC 9(4) COMP-4.\n 05 C PIC 9(4) BINARY.\n 05 D PIC 9(3) COMP-3.\n 05 E PIC 9(3) PACKED-DECIMAL.\n 05 F PIC 9(4) COMP-5.\n 05 G PIC 9(3) USAGE IS DISPLAY.\n 05 H PIC 9(4) USAGE COMPUTATIONAL.\n");
        Assert.Equal(new[] { UsageKind.Binary, UsageKind.Binary, UsageKind.Binary, UsageKind.Packed, UsageKind.Packed, UsageKind.NativeBinary, UsageKind.Display, UsageKind.Binary },
            r.Children.Select(c => c.Usage));
    }

    [Fact] public void UsageOnGroup_InheritsToChildren()
    {
        var r = R("01 R.\n 05 G COMP-3.\n  10 A PIC 9(3).\n 05 B PIC 9(3).\n");
        Assert.Equal(UsageKind.Packed, r.Children[0].Children[0].Usage);
        Assert.Equal(UsageKind.Display, r.Children[1].Usage);
    }

    [Fact] public void Occurs_NestedAndDependingOn()
    {
        var r = R("01 R.\n 05 N PIC 9(2).\n 05 G OCCURS 2 TIMES.\n  10 X PIC X OCCURS 3.\n 05 V PIC X(2) OCCURS 1 TO 10 TIMES DEPENDING ON N.\n");
        Assert.Equal(2, r.Children[1].Occurs);
        Assert.Equal(3, r.Children[1].Children[0].Occurs);
        Assert.Equal(10, r.Children[2].Occurs);
        Assert.Equal("N", r.Children[2].DependingOn);
    }

    [Fact] public void Occurs_IndexedByAndKey_Ignored()
    {
        var r = R("01 R.\n 05 T OCCURS 5 TIMES ASCENDING KEY IS K INDEXED BY IX.\n  10 K PIC X.\n");
        Assert.Equal(5, r.Children[0].Occurs);
        Assert.Single(r.Children[0].Children);
    }

    [Fact] public void Redefines_And88_And66()
    {
        var r = R("01 R.\n 05 A PIC 9.\n  88 IS-ONE VALUE 1.\n  88 IS-LOW VALUES ARE 2 THRU 4.\n 05 B REDEFINES A PIC X.\n 66 RR RENAMES A.\n");
        Assert.Equal(new[] { "A", "B" }, r.Children.Select(c => c.Name));
        Assert.Equal("A", r.Children[1].Redefines);
        Assert.Equal(new[] { "IS-ONE", "IS-LOW" }, r.Children[0].Conditions.Select(c => c.Name));
        Assert.Equal("1", r.Children[0].Conditions[0].ValueText);
        Assert.Equal("2 THRU 4", r.Children[0].Conditions[1].ValueText);
    }

    [Fact] public void Filler_AndUnnamed()
    {
        var r = R("01 R.\n 05 FILLER PIC X.\n 05 PIC X(2).\n");
        Assert.Equal(new[] { "FILLER", "FILLER" }, r.Children.Select(c => c.Name));
    }

    [Fact] public void MultipleRecords_And77()
    {
        var d = P("01 H.\n 05 A PIC X.\n01 D.\n 05 B PIC X.\n77 W PIC 9.\n");
        Assert.Equal(new[] { "H", "D", "W" }, d.Records.Select(r => r.Name));
    }

    [Fact] public void CopyStatement_Nested()
    {
        var r = R("01 A.\n COPY INNER.\n 05 Z PIC X.\n", n => n == "INNER" ? "05 X PIC X.\n05 Y PIC X." : null);
        Assert.Equal(new[] { "X", "Y", "Z" }, r.Children.Select(c => c.Name));
    }

    [Fact] public void CopyReplacing_PseudoText()
    {
        var r = R("01 A.\n COPY INNER REPLACING ==:P:== BY ==AA==.\n", n => n == "INNER" ? "05 :P:-X PIC X." : null);
        Assert.Equal("AA-X", r.Children[0].Name);
    }

    [Fact] public void CopyStatement_ResolvedFromFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "coboloupe_cp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "INNER.cpy"), "05 X PIC X.\n");
            File.WriteAllText(Path.Combine(dir, "main.cpy"), "01 A.\n COPY INNER.\n");
            Assert.Equal("X", CopybookParser.ParseFile(Path.Combine(dir, "main.cpy")).Records[0].Children[0].Name);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact] public void MissingCopy_Throws() =>
        Assert.Throws<CopybookException>(() => P("01 A. COPY NOPE."));

    [Fact] public void BadPic_ThrowsWithLine()
    {
        var ex = Assert.Throws<CopybookException>(() => P("01 A.\n 05 B PIC 9(X)."));
        Assert.Equal(2, ex.Line);
        Assert.Contains("2 行目", ex.Message);
    }

    [Fact] public void FloatUsage_ThrowsUnsupported() =>
        Assert.Throws<CopybookException>(() => P("01 A.\n 05 B COMP-1."));

    [Fact] public void NoRecords_Throws() =>
        Assert.Throws<CopybookException>(() => P("      * only comment\n"));
}
