using System.Text;
using System.Text.RegularExpressions;
using CoboLoupe.Core.Export;

namespace CoboLoupe.Core.Tests.Export;

public class ClipboardFormatterTests
{
    [Fact] public void Tsv_WithHeader() =>
        Assert.Equal("A\tB\r\n001\tｱ\r\n", ClipboardFormatter.Build(new[] { "A", "B" }, new[] { new[] { "001", "ｱ" } }).Tsv);

    [Fact] public void Tsv_ControlCharsDoNotBreakCells() // Review Focus 5
    {
        var t = ClipboardFormatter.Build(null, new[] { new[] { "a\tb", "c\r\nd" } }).Tsv;
        Assert.Equal("a b\tc  d\r\n", t);
    }

    [Fact] public void Html_OffsetsPointToMarkers()
    {
        var h = ClipboardFormatter.Build(null, new[] { new[] { "0012", "<&>" }, new[] { "山田", "" } }).CfHtml;
        var bytes = Encoding.UTF8.GetBytes(h);
        int Off(string key) => int.Parse(Regex.Match(h, key + @":(\d{10})").Groups[1].Value);
        Assert.StartsWith("<html", Encoding.UTF8.GetString(bytes, Off("StartHTML"), 5));
        Assert.StartsWith("<table", Encoding.UTF8.GetString(bytes, Off("StartFragment"), 6));
        Assert.Equal("<!--EndFragment-->", Encoding.UTF8.GetString(bytes, Off("EndFragment"), 18));
        Assert.Equal(bytes.Length, Off("EndHTML"));
        Assert.Contains("mso-number-format", h);
        Assert.Contains("&lt;&amp;&gt;", h);
        Assert.Contains(">0012<", h);
        Assert.Contains(">山田<", h);
    }

    [Fact] public void Html_HeaderRow()
    {
        var h = ClipboardFormatter.Build(new[] { "金額" }, new[] { new[] { "1" } }).CfHtml;
        Assert.Contains(">金額<", h);
    }

    [Fact] public void CfHtmlBytes_AreUtf8WithTerminator() // Windows の CF_HTML は UTF-8 バイト列（UTF-16 だと Excel が読めない）
    {
        var h = ClipboardFormatter.Build(null, new[] { new[] { "山田" } }).CfHtml;
        var b = ClipboardFormatter.ToCfHtmlBytes(h);
        Assert.Equal((byte)'V', b[0]);
        Assert.Equal((byte)'e', b[1]);
        Assert.Equal(0, b[^1]);
        Assert.Equal(h, Encoding.UTF8.GetString(b, 0, b.Length - 1));
    }
}
