using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Export;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Tests.Export;
using CoboLoupe.Core.Tests.Layout;
using static CoboLoupe.Core.Fields.FieldKind;
using static CoboLoupe.Core.Fields.SignPosition;

namespace CoboLoupe.Core.Tests.Fields;

/// <summary>数値項目は PIC の桁数どおりに先頭の 0 を出す（画面・コピー・CSV・Excel 共通）。</summary>
public class LeadingZeroTests
{
    static FieldDef F(FieldKind k, int len, int digits, int scale, bool signed, SignPosition sign) =>
        new("T", 0, len, k, digits, scale, signed, sign, "", Array.Empty<ConditionName>());
    static string Dec(FieldDef f, params byte[] b) => FieldCodec.Decode(f, b).Text;

    [Fact] public void Zoned_Integer() => Assert.Equal("00123", Dec(F(Zoned, 5, 5, 0, false, None), Encoding.ASCII.GetBytes("00123")));
    [Fact] public void Zoned_Zero() => Assert.Equal("00000", Dec(F(Zoned, 5, 5, 0, false, None), Encoding.ASCII.GetBytes("00000")));
    [Fact] public void Zoned_Decimal() => Assert.Equal("00001.50", Dec(F(Zoned, 7, 7, 2, false, None), Encoding.ASCII.GetBytes("0000150")));
    [Fact] public void Zoned_Decimal_UnderOne() => Assert.Equal("000.05", Dec(F(Zoned, 5, 5, 2, false, None), Encoding.ASCII.GetBytes("00005")));
    [Fact] public void Zoned_Negative() => Assert.Equal("-00123", Dec(F(Zoned, 5, 5, 0, true, TrailingOverpunch), 0x30, 0x30, 0x31, 0x32, 0x73));
    [Fact] public void Zoned_AllDecimal_V99() => Assert.Equal("0.05", Dec(F(Zoned, 2, 2, 2, false, None), Encoding.ASCII.GetBytes("05")));
    [Fact] public void Packed_Integer() => Assert.Equal("00123", Dec(F(Packed, 3, 5, 0, false, None), 0x00, 0x12, 0x3F));
    [Fact] public void Packed_NegativeDecimal() => Assert.Equal("-001.20", Dec(F(Packed, 3, 5, 2, true, None), 0x00, 0x12, 0x0D));
    [Fact] public void Binary_Comp() => Assert.Equal("0012", Dec(F(FieldKind.Binary, 2, 4, 0, false, None), 0x00, 0x0C));
    [Fact] public void Binary_OverDigits_NotTruncated() => Assert.Equal("12345", Dec(F(FieldKind.Binary, 2, 4, 0, false, None), 0x30, 0x39));
    [Fact] public void NegativeScaleP() => Assert.Equal("00100", Dec(F(Zoned, 3, 3, -2, false, None), Encoding.ASCII.GetBytes("001")));

    [Fact] public void Number_StillNumeric()
    {
        var c = FieldCodec.Decode(F(Zoned, 5, 5, 0, false, None), Encoding.ASCII.GetBytes("00123"));
        Assert.Equal(new NumericValue(123, 0), c.Number);
    }

    [Fact] public void EditingPaddedText_IsNoChange()
    {
        var f = F(Zoned, 5, 5, 0, false, None);
        Assert.True(FieldCodec.TryEncode(f, "00123", out var b, out var e), e);
        Assert.Equal("00123", Encoding.ASCII.GetString(b));
        Assert.True(FieldCodec.TryEncode(f, "123", out b, out e), e);
        Assert.Equal("00123", Encoding.ASCII.GetString(b));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("01")]
    public void SelectorRule_NumericField_MatchesWithOrWithoutZeros(string ruleValue)
    {
        var set = L.FromText("01 A.\n 05 KBN PIC 9(2).\n 05 X PIC X(3).\n01 B.\n 05 KBN2 PIC 9(2).\n 05 Y PIC X(3).\n");
        var sel = new LayoutSelector(set, new[] { new LayoutRule("KBN", ruleValue, "B") });
        Assert.Equal(1, sel.Select(Encoding.ASCII.GetBytes("01abc")));
        Assert.Equal(-1, sel.Select(Encoding.ASCII.GetBytes("02abc")));
    }

    [Fact] public async Task Xlsx_NumberCellsHaveZeroPaddedFormat()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("001230000150"));
        using var d = Docs.FromText(f, FileFormat.Fixed, "01 R.\n 05 A PIC 9(5).\n 05 B PIC 9(5)V99.\n");
        using var o = new OutFile();
        await XlsxExporter.WriteAsync(d, d.Layouts.Layouts[0].AllColumns, null, d.RowCount, o, null, default);

        XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var zip = ZipFile.OpenRead(o);
        XDocument Load(string n) { using var st = zip.GetEntry(n)!.Open(); return XDocument.Load(st); }
        var styles = Load("xl/styles.xml");
        var fmts = styles.Descendants(s + "numFmt").ToDictionary(e => (int)e.Attribute("numFmtId")!, e => (string)e.Attribute("formatCode")!);
        var xfs = styles.Root!.Element(s + "cellXfs")!.Elements(s + "xf").ToList();
        var cells = Load("xl/worksheets/sheet1.xml").Descendants(s + "row").ElementAt(1).Elements(s + "c").ToList();
        string Fmt(XElement c) => fmts[(int)xfs[(int)c.Attribute("s")!].Attribute("numFmtId")!];
        Assert.Equal("123", (string)cells[0].Element(s + "v")!);
        Assert.Equal("00000", Fmt(cells[0]));
        Assert.Equal("1.50", (string)cells[1].Element(s + "v")!);
        Assert.Equal("00000.00", Fmt(cells[1]));
    }
}
