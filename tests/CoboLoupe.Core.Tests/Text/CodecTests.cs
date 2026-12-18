using CoboLoupe.Core.Text;

namespace CoboLoupe.Core.Tests.Text;

public class HalfCodecTests
{
    [Fact] public void Decode_AsciiAndKana()
    {
        Assert.Equal("AB ｱｲ", HalfCodec.Decode(new byte[] { 0x41, 0x42, 0x20, 0xB1, 0xB2 }, out var bad));
        Assert.False(bad);
    }
    [Fact] public void Decode_InvalidBytes_ShowDot()
    {
        Assert.Equal("A·Z·", HalfCodec.Decode(new byte[] { 0x41, 0x09, 0x5A, 0x82 }, out var bad));
        Assert.True(bad);
    }
    [Fact] public void Encode_PadsWithSpace()
    {
        Assert.True(HalfCodec.TryEncode("ｶﾅ1", 5, out var b, out _));
        Assert.Equal(new byte[] { 0xB6, 0xC5, 0x31, 0x20, 0x20 }, b);
    }
    [Fact] public void Encode_RejectsFullWidthAndOverflow()
    {
        Assert.False(HalfCodec.TryEncode("山", 4, out _, out var e1)); Assert.NotNull(e1);
        Assert.False(HalfCodec.TryEncode("ABCDE", 4, out _, out var e2)); Assert.NotNull(e2);
    }
    [Fact] public void Encode_RejectsMiddleDot() => Assert.False(HalfCodec.TryEncode("·", 1, out _, out _));
}

public class FullCodecTests
{
    [Fact] public void Decode_Kanji() // 山田 = EUC BBB3 C5C4
        => Assert.Equal("山田", FullCodec.Decode(new byte[] { 0xBB, 0xB3, 0xC5, 0xC4 }, out _));
    [Fact] public void Decode_NecSpecial() // ① = 13区1点 = EUC ADA1, ㈱ = 13区74点 = EUC ADEA
    {
        Assert.Equal("①㈱", FullCodec.Decode(new byte[] { 0xAD, 0xA1, 0xAD, 0xEA }, out var bad));
        Assert.False(bad);
    }
    [Fact] public void Decode_IbmExtension_Row89() // 89区1点 = SJIS ED40 = 纊
    {
        Assert.Equal("纊", FullCodec.Decode(new byte[] { 0xF9, 0xA1 }, out var bad));
        Assert.False(bad);
    }
    [Fact] public void Decode_Unmappable_ShowsGeta() // 85区 = 外字領域 EUC F5A1
    {
        Assert.Equal("〓山", FullCodec.Decode(new byte[] { 0xF5, 0xA1, 0xBB, 0xB3 }, out var bad));
        Assert.True(bad);
    }
    [Fact] public void Decode_Ss2Ss3_Invalid()
    {
        FullCodec.Decode(new byte[] { 0x8E, 0xB1 }, out var bad);
        Assert.True(bad);
    }
    [Fact] public void Decode_OddTrailingByte_Invalid()
    {
        Assert.Equal("山〓", FullCodec.Decode(new byte[] { 0xBB, 0xB3, 0xA1 }, out var bad));
        Assert.True(bad);
    }
    [Fact] public void Encode_PadsWithZenkakuSpace()
    {
        Assert.True(FullCodec.TryEncode("①", 6, out var b, out _));
        Assert.Equal(new byte[] { 0xAD, 0xA1, 0xA1, 0xA1, 0xA1, 0xA1 }, b);
    }
    [Fact] public void Encode_RejectsHalfWidth() => Assert.False(FullCodec.TryEncode("A", 2, out _, out _));
    [Fact] public void Encode_RejectsOverflow() => Assert.False(FullCodec.TryEncode("山田", 2, out _, out _));
    [Fact] public void RoundTrip_Kanji()
    {
        Assert.True(FullCodec.TryEncode("鈴木花子", 8, out var b, out _));
        Assert.Equal("鈴木花子", FullCodec.Decode(b, out _));
    }
}
