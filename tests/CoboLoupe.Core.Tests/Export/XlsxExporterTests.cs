using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Export;

namespace CoboLoupe.Core.Tests.Export;

/// <summary>表示中の列・行を Excel（.xlsx）に書き出す。</summary>
public class XlsxExporterTests
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>書き出した .xlsx をシートごとの行に読み戻す。数値セルは「#値」、文字列セルはその文字列。</summary>
    private static List<(string Name, List<string[]> Rows)> ReadBack(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        XDocument Load(string n) { using var s = zip.GetEntry(n)!.Open(); return XDocument.Load(s); }
        Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
        var wb = Load("xl/workbook.xml");
        var rels = Load("xl/_rels/workbook.xml.rels");
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var result = new List<(string, List<string[]>)>();
        foreach (var sh in wb.Descendants(S + "sheet"))
        {
            var id = (string)sh.Attribute(r + "id")!;
            var target = (string)rels.Root!.Elements().First(e => (string)e.Attribute("Id")! == id).Attribute("Target")!;
            var doc = Load("xl/" + target);
            var rows = doc.Descendants(S + "row").Select(row => row.Elements(S + "c").Select(Cell).ToArray()).ToList();
            result.Add(((string)sh.Attribute("name")!, rows));
        }
        return result;
    }

    private static string Cell(XElement c)
    {
        var t = (string?)c.Attribute("t");
        if (t == null || t == "n") return "#" + (string?)c.Element(S + "v");
        Assert.Equal("inlineStr", t);
        return string.Concat(c.Descendants(S + "t").Select(x => x.Value));
    }

    [Fact] public async Task HeaderAndTextAsDisplayed()
    {
        using var d = Docs.Sample(); using var o = new OutFile();
        var cols = new[] { d.Col("D-KOKYAKU-CD"), d.Col("D-KOKYAKU-NM"), d.Col("D-KINGAKU") };
        await XlsxExporter.WriteAsync(d, cols, null, d.RowCount, o, null, default);
        var sheets = ReadBack(o);
        Assert.Single(sheets);
        var rows = sheets[0].Rows;
        Assert.Equal(new[] { "D-KOKYAKU-CD", "D-KOKYAKU-NM", "D-KINGAKU" }, rows[0]);
        Assert.Equal(new[] { "K001", "山田太郎", "#12345" }, rows[1]);
        Assert.Equal(d.RowCount + 1, rows.Count);
    }

    [Fact] public async Task Numbers_AsNumberCells_TextAsDisplayed()
    {
        // 数値項目は数値セル（小数・符号つき）、文字項目は画面の表示どおり（先頭の空白は残る）
        using var f = new TempFile(Encoding.ASCII.GetBytes("00123  ab 1234p"));
        using var d = Docs.FromText(f, FileFormat.Fixed, "01 R.\n 05 A PIC 9(5).\n 05 B PIC X(5).\n 05 C PIC S9(3)V99.\n");
        using var o = new OutFile();
        await XlsxExporter.WriteAsync(d, d.Layouts.Layouts[0].AllColumns, null, d.RowCount, o, null, default);
        Assert.Equal(new[] { "#123", "  ab", "#-123.40" }, ReadBack(o)[0].Rows[1]);
    }

    [Fact] public async Task OverFifteenDigits_AndInvalidNumbers_StayText()
    {
        // 16 桁以上は Excel で丸まるので文字列、数値として読めない値も文字列（表示どおり）
        using var f = new TempFile(Encoding.ASCII.GetBytes("1234567890123456" + "12A45"));
        using var d = Docs.FromText(f, FileFormat.Fixed, "01 R.\n 05 A PIC 9(16).\n 05 B PIC 9(5).\n");
        using var o = new OutFile();
        var cols = d.Layouts.Layouts[0].AllColumns;
        await XlsxExporter.WriteAsync(d, cols, null, d.RowCount, o, null, default);
        var row = ReadBack(o)[0].Rows[1];
        Assert.Equal("1234567890123456", row[0]);
        Assert.Equal(CoboLoupe.Core.Fields.FieldCodec.Decode(cols[1].Field, d.ReadRow(0).Span).Text, row[1]);
    }

    [Fact] public async Task OnlySelectedRows()
    {
        using var d = Docs.Sample(); using var o = new OutFile();
        var cols = new[] { d.Col("D-KOKYAKU-CD") };
        await XlsxExporter.WriteAsync(d, cols, i => new long[] { 2, 0 }[i], 2, o, null, default);
        var rows = ReadBack(o)[0].Rows;
        Assert.Equal(3, rows.Count);
        Assert.Equal(FieldText(d, 2), rows[1][0]);
        Assert.Equal("K001", rows[2][0]);
    }

    private static string FieldText(DataDocument d, long row) =>
        CoboLoupe.Core.Fields.FieldCodec.Decode(d.Col("D-KOKYAKU-CD").Field, d.ReadRow(row).Span).Text;

    [Fact] public async Task SplitsSheets_WhenOverRowLimit()
    {
        using var d = Docs.Sample(); using var o = new OutFile();
        Assert.True(d.RowCount >= 3);
        var cols = new[] { d.Col("D-KOKYAKU-CD") };
        await XlsxExporter.WriteAsync(d, cols, null, 3, o, null, default, maxRowsPerSheet: 2);
        var sheets = ReadBack(o);
        Assert.Equal(2, sheets.Count);
        Assert.Equal(3, sheets[0].Rows.Count);   // 見出し＋2 行
        Assert.Equal(2, sheets[1].Rows.Count);   // 見出し＋1 行
        Assert.Equal("D-KOKYAKU-CD", sheets[1].Rows[0][0]);
        Assert.NotEqual(sheets[0].Name, sheets[1].Name);
    }

    [Fact] public async Task ControlCharacters_DoNotBreakXml()
    {
        using var f = new TempFile(new byte[] { (byte)'a', 0x01, 0x1F, (byte)'b', (byte)' ' });
        using var d = Docs.FromText(f, FileFormat.Fixed, "01 R.\n 05 A PIC X(5).\n");
        using var o = new OutFile();
        await XlsxExporter.WriteAsync(d, d.Layouts.Layouts[0].AllColumns, null, d.RowCount, o, null, default);
        var v = ReadBack(o)[0].Rows[1][0];
        Assert.StartsWith("a", v);
        Assert.DoesNotContain(v, c => c < 0x20);
    }

    [Fact] public async Task RefusesToOverwriteSource()
    {
        using var d = Docs.Sample();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            XlsxExporter.WriteAsync(d, new[] { d.Col("D-KOKYAKU-CD") }, null, d.RowCount, d.Source.Path, null, default));
    }
}
