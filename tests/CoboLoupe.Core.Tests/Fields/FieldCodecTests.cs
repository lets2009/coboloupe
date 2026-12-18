using CoboLoupe.Core.Fields;
using static CoboLoupe.Core.Fields.FieldKind;
using static CoboLoupe.Core.Fields.SignPosition;

namespace CoboLoupe.Core.Tests.Fields;

public class FieldCodecTests
{
    static FieldDef F(FieldKind k, int len, int digits, int scale, bool signed, SignPosition sign) =>
        new("T", 0, len, k, digits, scale, signed, sign, "", Array.Empty<ConditionName>());
    static CellValue DecCell(FieldDef f, params byte[] b) => FieldCodec.Decode(f, b);
    static string Dec(FieldDef f, params byte[] b) => FieldCodec.Decode(f, b).Text;
    static byte[] Enc(FieldDef f, string s) { Assert.True(FieldCodec.TryEncode(f, s, out var b, out var e), e); return b; }

    [Fact] public void Zoned_Positive() => Assert.Equal("123", Dec(F(Zoned, 3, 3, 0, true, TrailingOverpunch), 0x31, 0x32, 0x33));
    [Fact] public void Zoned_Negative_Hitachi() => Assert.Equal("-12.3", Dec(F(Zoned, 3, 3, 1, true, TrailingOverpunch), 0x31, 0x32, 0x73));
    [Fact] public void Zoned_Negative_DNibbleAccepted() => Assert.Equal("-123", Dec(F(Zoned, 3, 3, 0, true, TrailingOverpunch), 0x31, 0x32, 0xD3));
    [Fact] public void Zoned_LeadingOverpunch() => Assert.Equal("-123", Dec(F(Zoned, 3, 3, 0, true, LeadingOverpunch), 0x71, 0x32, 0x33));
    [Fact] public void Zoned_LeadingSeparate() => Assert.Equal("-45", Dec(F(Zoned, 3, 2, 0, true, LeadingSeparate), 0x2D, 0x34, 0x35));
    [Fact] public void Zoned_TrailingSeparate() => Assert.Equal("45", Dec(F(Zoned, 3, 2, 0, true, TrailingSeparate), 0x34, 0x35, 0x2B));
    [Fact] public void Zoned_NonDigit_Invalid() => Assert.Equal(CellStatus.InvalidNumber, DecCell(F(Zoned, 2, 2, 0, false, None), 0x31, 0x41).Status);
    [Fact] public void Zoned_AllSpaces_BlankAndInvalid()
    {
        var c = DecCell(F(Zoned, 2, 2, 0, false, None), 0x20, 0x20);
        Assert.Equal("", c.Text);
        Assert.Equal(CellStatus.InvalidNumber, c.Status);
    }
    [Fact] public void Zoned_NegativeScaleP() => Assert.Equal("12300", Dec(F(Zoned, 3, 3, -2, false, None), 0x31, 0x32, 0x33));
    [Fact] public void Packed_Positive() => Assert.Equal("12345", Dec(F(Packed, 3, 5, 0, true, None), 0x12, 0x34, 0x5C));
    [Fact] public void Packed_Negative_Scaled() => Assert.Equal("-123.45", Dec(F(Packed, 3, 5, 2, true, None), 0x12, 0x34, 0x5D));
    [Fact] public void Packed_BadSign_Invalid() => Assert.Equal("#不正", Dec(F(Packed, 2, 3, 0, true, None), 0x12, 0x3A));
    [Fact] public void Packed_BadDigit_Invalid() => Assert.Equal(CellStatus.InvalidNumber, DecCell(F(Packed, 2, 3, 0, true, None), 0x1A, 0x3C).Status);
    [Fact] public void Binary_BigEndianSigned() => Assert.Equal("-0002", Dec(F(Binary, 2, 4, 0, true, None), 0xFF, 0xFE));
    [Fact] public void Binary_Unsigned() => Assert.Equal("65534", Dec(F(Binary, 2, 4, 0, false, None), 0xFF, 0xFE));
    [Fact] public void Binary_8Bytes_Scaled() => Assert.Equal("0000000000000000.01", Dec(F(Binary, 8, 18, 2, true, None), 0, 0, 0, 0, 0, 0, 0, 1));
    [Fact] public void NativeBinary_LittleEndian() => Assert.Equal("0258", Dec(F(NativeBinary, 2, 4, 0, false, None), 0x02, 0x01));
    [Fact] public void Alnum_TrimsTrailingSpaces() => Assert.Equal("AB", Dec(F(Alphanumeric, 4, 0, 0, false, None), 0x41, 0x42, 0x20, 0x20));
    [Fact] public void Alnum_Invalid_Flagged() => Assert.Equal(CellStatus.Unconvertible, DecCell(F(Alphanumeric, 2, 0, 0, false, None), 0x41, 0x00).Status);
    [Fact] public void National_TrimsZenkakuSpaces() => Assert.Equal("山", Dec(F(National, 4, 0, 0, false, None), 0xBB, 0xB3, 0xA1, 0xA1));
    [Fact] public void National_HalfSpacePairsAreBlank()
    {
        var c = DecCell(F(National, 4, 0, 0, false, None), 0xBB, 0xB3, 0x20, 0x20);
        Assert.Equal("山", c.Text);
        Assert.Equal(CellStatus.Ok, c.Status);
    }
    [Fact] public void ShortRecord_PadsWithSpaces() => Assert.Equal("AB", Dec(F(Alphanumeric, 5, 0, 0, false, None), 0x41, 0x42));
    [Fact] public void ShortRecord_National_IsBlank() => Assert.Equal(CellStatus.Ok, DecCell(F(National, 4, 0, 0, false, None), 0xBB, 0xB3).Status);
    [Fact] public void Decode_UsesOffset()
    {
        var f = new FieldDef("T", 2, 2, Alphanumeric, 0, 0, false, None, "", Array.Empty<ConditionName>());
        Assert.Equal("CD", FieldCodec.Decode(f, new byte[] { 0x41, 0x42, 0x43, 0x44, 0x45 }).Text);
    }

    [Fact] public void Encode_Zoned_Negative() => Assert.Equal(new byte[] { 0x31, 0x32, 0x73 }, Enc(F(Zoned, 3, 3, 1, true, TrailingOverpunch), "-12.3"));
    [Fact] public void Encode_Zoned_Positive_PadsZeros() => Assert.Equal(new byte[] { 0x30, 0x30, 0x37 }, Enc(F(Zoned, 3, 3, 0, true, TrailingOverpunch), "7"));
    [Fact] public void Encode_Zoned_LeadingSeparate() => Assert.Equal(new byte[] { 0x2D, 0x30, 0x35 }, Enc(F(Zoned, 3, 2, 0, true, LeadingSeparate), "-5"));
    [Fact] public void Encode_Packed_Unsigned_UsesF() => Assert.Equal(new byte[] { 0x00, 0x7F }, Enc(F(Packed, 2, 3, 0, false, None), "7"));
    [Fact] public void Encode_Packed_Signed_UsesC() => Assert.Equal(new byte[] { 0x00, 0x7C }, Enc(F(Packed, 2, 3, 0, true, None), "7"));
    [Fact] public void Encode_Packed_Negative_UsesD() => Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x09, 0x9D }, Enc(F(Packed, 6, 11, 0, true, None), "-99"));
    [Fact] public void Encode_Binary_Negative() => Assert.Equal(new byte[] { 0xFF, 0xFE }, Enc(F(Binary, 2, 4, 0, true, None), "-2"));
    [Fact] public void Encode_NativeBinary() => Assert.Equal(new byte[] { 0x02, 0x01, 0, 0 }, Enc(F(NativeBinary, 4, 9, 0, false, None), "258"));
    [Fact] public void Encode_Alnum_And_National()
    {
        Assert.Equal(new byte[] { 0x41, 0x20 }, Enc(F(Alphanumeric, 2, 0, 0, false, None), "A"));
        Assert.Equal(new byte[] { 0xBB, 0xB3, 0xA1, 0xA1 }, Enc(F(National, 4, 0, 0, false, None), "山"));
    }
    [Fact] public void Encode_RejectsOverflow() => Assert.False(FieldCodec.TryEncode(F(Packed, 2, 3, 0, true, None), "1234", out _, out _));
    [Fact] public void Encode_RejectsNegativeForUnsigned() => Assert.False(FieldCodec.TryEncode(F(Zoned, 2, 2, 0, false, None), "-1", out _, out _));
    [Fact] public void Encode_RejectsExtraDecimals() => Assert.False(FieldCodec.TryEncode(F(Zoned, 3, 3, 1, true, TrailingOverpunch), "1.25", out _, out _));
    [Fact] public void Encode_RejectsNonNumber() => Assert.False(FieldCodec.TryEncode(F(Zoned, 3, 3, 0, true, TrailingOverpunch), "abc", out _, out var e) && e != null);
    [Fact] public void Encode_RejectsGroup() => Assert.False(FieldCodec.TryEncode(F(Group, 3, 0, 0, false, None), "abc", out _, out _));

    [Theory]
    [InlineData(Zoned, 3, TrailingOverpunch)]
    [InlineData(Packed, 2, None)]
    [InlineData(Binary, 2, None)]
    [InlineData(NativeBinary, 2, None)]
    public void RoundTrip_AllKinds(FieldKind k, int len, SignPosition sign)
    {
        var f = F(k, len, 3, 1, true, sign);
        foreach (var (s, shown) in new[] { ("-9.9", "-09.9"), ("0.0", "00.0"), ("12.3", "12.3") })
            Assert.Equal(shown, FieldCodec.Decode(f, Enc(f, s)).Text);
    }
}
