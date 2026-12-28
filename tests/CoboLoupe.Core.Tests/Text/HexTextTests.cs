using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Session;
using CoboLoupe.Core.Settings;

namespace CoboLoupe.Core.Tests.Text;

/// <summary>16 進欄の「文字」：半角カナは英数字項目の中だけに出す。</summary>
public class HexTextTests
{
    // X(3) = ｱﾞ と空白、N(1) = EUC の「亜」(B0 A1)、COMP = B1 B2、X(2) = 変換できない 80 と A
    private static readonly byte[] Record = { 0xB1, 0xDE, 0x20, 0xB0, 0xA1, 0xB1, 0xB2, 0x80, 0x41 };
    private const string Copybook = """
       01  R.
           05  A PIC X(3).
           05  B PIC N(1).
           05  C PIC 9(4) COMP.
           05  D PIC X(2).
""";

    private static ViewerSession Open(byte[] record, string copybook, out string path)
    {
        path = Path.GetTempFileName();
        File.WriteAllBytes(path, record);
        var set = LayoutSet.FromCopybook(CopybookParser.Parse(copybook, "t.cpy", _ => null));
        var s = new ViewerSession(new AppSettings());
        s.Open(path, "t.cpy", set, FileFormat.Fixed, record.Length, SourceEncoding.Auto);
        return s;
    }

    [Fact]
    public void Kana_OnlyInsideAlphanumericFields()
    {
        var s = Open(Record, Copybook, out var path);
        try { Assert.Equal("ｱﾞ .....A", s.HexText(Record)); }
        finally { s.Dispose(); File.Delete(path); }
    }

    [Fact]
    public void Kana_InHiddenFields_IsStillShown()
    {
        var s = Open(Record, Copybook, out var path);
        try
        {
            s.SetHidden(new[] { "A" });
            Assert.Equal("ｱﾞ .....A", s.HexText(Record));
        }
        finally { s.Dispose(); File.Delete(path); }
    }

    [Fact]
    public void ShortRecord_AndRedefines()
    {
        const string cpy = """
       01  R.
           05  A PIC X(2).
           05  B REDEFINES A PIC N(1).
""";
        var s = Open(new byte[] { 0xB1, 0xB2 }, cpy, out var path);
        try
        {
            Assert.Equal("ｱ", s.HexText(new byte[] { 0xB1 }));
            s.ChooseRedefines(s.CurrentLayout!.Groups[0].Id, 1);
            Assert.Equal("..", s.HexText(new byte[] { 0xB1, 0xB2 }));
        }
        finally { s.Dispose(); File.Delete(path); }
    }
}
