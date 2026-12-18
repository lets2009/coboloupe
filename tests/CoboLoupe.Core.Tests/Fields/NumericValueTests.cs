using System.Numerics;
using CoboLoupe.Core.Fields;

namespace CoboLoupe.Core.Tests.Fields;

public class NumericValueTests
{
    [Theory]
    [InlineData(12345, 2, "123.45")]
    [InlineData(-5, 2, "-0.05")]
    [InlineData(0, 0, "0")]
    [InlineData(123, -2, "12300")]
    [InlineData(-1200, 3, "-1.200")]
    public void ToString_Formats(long unscaled, int scale, string expected) =>
        Assert.Equal(expected, new NumericValue(unscaled, scale).ToString());

    [Fact] public void Compare_DifferentScales() =>
        Assert.True(new NumericValue(150, 2).CompareTo(new NumericValue(1, 0)) > 0);

    [Fact] public void Compare_EqualAcrossScales() =>
        Assert.Equal(0, new NumericValue(1500, 3).CompareTo(new NumericValue(15, 1)));

    [Theory]
    [InlineData("1,234.5", false)]
    [InlineData(" -12.30 ", true)]
    [InlineData("+7", true)]
    [InlineData("1e3", false)]
    [InlineData("", false)]
    [InlineData(".5", true)]
    [InlineData("-", false)]
    public void TryParse_AcceptsPlainDecimalsOnly(string s, bool ok) =>
        Assert.Equal(ok, NumericValue.TryParse(s, out _));

    [Fact] public void TryParse_KeepsScale()
    {
        Assert.True(NumericValue.TryParse("-12.30", out var v));
        Assert.Equal(new BigInteger(-1230), v.Unscaled);
        Assert.Equal(2, v.Scale);
    }

    [Fact] public void Rescale_DetectsLostDigits()
    {
        new NumericValue(12345, 3).Rescale(2, out var lost);
        Assert.True(lost);
    }

    [Fact] public void Rescale_UpAndTrailingZero()
    {
        var v = new NumericValue(1230, 3).Rescale(2, out var lost);
        Assert.False(lost);
        Assert.Equal(new BigInteger(123), v.Unscaled);
        Assert.Equal(new BigInteger(12300), new NumericValue(123, 2).Rescale(4, out _).Unscaled);
    }
}
