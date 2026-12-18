using System.Text;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Settings;
using CoboLoupe.Core.Tests.Settings;
using CoboLoupe.Core.Text;

namespace CoboLoupe.Core.Tests.Copybook;

/// <summary>コピー句の文字コード（自動判定：UTF-8 → EUC / Shift-JIS、手動指定）。</summary>
public class CopybookEncodingTests
{
    /// <summary>テスト用の EUC 化：ASCII はそのまま、全角は 2 バイト、半角カナは 8E ＋ 1 バイト。</summary>
    private static byte[] Euc(string s)
    {
        var list = new List<byte>();
        foreach (var c in s)
        {
            if (c < 0x80) list.Add((byte)c);
            else if (HalfCodec.TryEncodeChar(c, out var k) && k >= 0xA1) { list.Add(0x8E); list.Add(k); }
            else { Assert.True(FullCodec.TryEncodeChar(c, out var b1, out var b2), $"{c}"); list.Add(b1); list.Add(b2); }
        }
        return list.ToArray();
    }

    private const string Text =
        "      * 顧客マスタのレコード定義（ｶﾅ名を含む）\r\n" +
        "       01  顧客レコード.\r\n" +
        "           05  顧客番号      PIC X(10).\r\n" +
        "           05  顧客名        PIC N(20).\r\n" +
        "           05  請求金額      PIC S9(9) COMP-3.\r\n";

    [Fact] public void Detect_ShiftJis() => Assert.Equal(SourceEncoding.ShiftJis, CopybookParser.DetectEncoding(Fx.Sjis.GetBytes(Text)));

    [Fact] public void Detect_Euc() => Assert.Equal(SourceEncoding.Euc, CopybookParser.DetectEncoding(Euc(Text)));

    [Fact] public void Detect_Utf8_AndAscii()
    {
        Assert.Equal(SourceEncoding.Utf8, CopybookParser.DetectEncoding(Encoding.UTF8.GetBytes(Text)));
        Assert.Equal(SourceEncoding.Utf8, CopybookParser.DetectEncoding(Encoding.ASCII.GetBytes("       01  A.\r\n")));
    }

    [Fact] public void Detect_ShortJapanese_BothValid()
    {
        // EUC としても Shift-JIS としても文法上は読めてしまう短い例でも、自然な方を選ぶ
        Assert.Equal(SourceEncoding.Euc, CopybookParser.DetectEncoding(Euc("       01  明細.\n")));
        Assert.Equal(SourceEncoding.ShiftJis, CopybookParser.DetectEncoding(Fx.Sjis.GetBytes("       01  明細.\n")));
    }

    [Theory]
    [InlineData("       01  ｺｷｬｸ-REC.\r\n           05  ｺｷｬｸ-NO  PIC X(6).\r\n           05  ｺｷｬｸ-ﾒｲ  PIC X(20).\r\n")]
    [InlineData("       01  ﾃﾞｰﾀ.\r\n")]
    [InlineData("      * ｺｷｬｸ ﾏｽﾀ\r\n       01  ｺｷｬｸ-REC.\r\n")]
    [InlineData("       01  ｳﾘｱｹﾞ.\r\n           05  ｷﾝｶﾞｸ  PIC 9(9).\r\n")]
    [InlineData("       01  ｼｮｳﾋﾝ.\r\n           05  ｺｰﾄﾞ PIC X(4).\r\n")]
    public void Detect_ShiftJisHalfKanaOnly(string text)
    {
        // 半角カナだけの Shift-JIS は EUC の漢字としても読めてしまうことがある。濁点・拗音・長音の付き方で見分ける
        Assert.Equal(SourceEncoding.ShiftJis, CopybookParser.DetectEncoding(Fx.Sjis.GetBytes(text)));
    }

    [Theory]
    [InlineData("       01  明細.\n")]
    [InlineData("       01  顧客.\n           05  氏名 PIC N(10).\n")]
    [InlineData("       01  売上.\n           05  金額 PIC 9(9).\n")]
    [InlineData("       01  受注.\n")]
    [InlineData("       01  商品.\n           05  単価 PIC 9(7).\n")]
    public void Detect_EucKanjiNames(string text)
    {
        Assert.Equal(SourceEncoding.Euc, CopybookParser.DetectEncoding(Euc(text)));
        Assert.Equal(SourceEncoding.ShiftJis, CopybookParser.DetectEncoding(Fx.Sjis.GetBytes(text)));
    }

    [Fact] public void ReadSource_Euc_DecodesKanjiAndHalfKana()
    {
        using var f = new TempFile(Euc(Text), ".cpy");
        Assert.Equal(Text, CopybookParser.ReadSource(f));
    }

    [Fact] public void ParseFile_EucJapaneseNames()
    {
        using var f = new TempFile(Euc(Text), ".cpy");
        var r = CopybookParser.ParseFile(f).Records[0];
        Assert.Equal("顧客レコード", r.Name);
        Assert.Equal(new[] { "顧客番号", "顧客名", "請求金額" }, r.Children.Select(c => c.Name));
    }

    [Fact] public void ParseFile_EucCopyMember()
    {
        using var dir = new TempDir();
        File.WriteAllBytes(Path.Combine(dir.Path, "main.cpy"), Encoding.UTF8.GetBytes("       01  R.\r\n           COPY 明細項目.\r\n"));
        File.WriteAllBytes(Path.Combine(dir.Path, "明細項目.cpy"), Euc("           05  品名  PIC N(10).\r\n"));
        Assert.Equal("品名", CopybookParser.ParseFile(Path.Combine(dir.Path, "main.cpy")).Records[0].Children[0].Name);
    }

    [Fact] public void ReadSource_ForcedEncoding_Wins()
    {
        using var f = new TempFile(Euc(Text), ".cpy");
        Assert.NotEqual(Text, CopybookParser.ReadSource(f, SourceEncoding.ShiftJis));
        Assert.Equal(Text, CopybookParser.ReadSource(f, SourceEncoding.Euc));
        var r = CopybookParser.ParseFile(f, SourceEncoding.Euc).Records[0];
        Assert.Equal("顧客レコード", r.Name);
    }

    [Fact] public void Settings_RoundTripCopybookEncoding()
    {
        using var exe = new TempDir(); using var app = new TempDir();
        var store = new SettingsStore(exe.Path, app.Path);
        var s = store.Load();
        s.GetPair("a", "b").CopybookEncoding = SourceEncoding.Euc;
        store.Save(s);
        Assert.Equal(SourceEncoding.Euc, new SettingsStore(exe.Path, app.Path).Load().GetPair("a", "b").CopybookEncoding);
        Assert.Equal(SourceEncoding.Auto, new AppSettings().GetPair("x", "y").CopybookEncoding);
    }
}
