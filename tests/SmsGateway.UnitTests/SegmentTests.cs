using SmsGateway.Application.Queue;
using SmsGateway.Domain;

namespace SmsGateway.UnitTests;

public sealed class SegmentTests
{
    [Theory]
    [InlineData("a", 160, SmsEncoding.Gsm7, 1)]
    [InlineData("a", 161, SmsEncoding.Gsm7, 2)]
    [InlineData("{", 80, SmsEncoding.Gsm7, 1)]
    [InlineData("{", 153, SmsEncoding.Gsm7, 3)]
    [InlineData("ś", 70, SmsEncoding.Unicode, 1)]
    [InlineData("ś", 71, SmsEncoding.Unicode, 2)]
    [InlineData("😀", 35, SmsEncoding.Unicode, 1)]
    [InlineData("😀", 67, SmsEncoding.Unicode, 3)]
    public void EstimatesEncodingAndSegmentsWithoutSplittingEncodedCharacters(string unit, int repetitions, SmsEncoding encoding, int parts)
    {
        var result = SmsSegments.Estimate(string.Concat(Enumerable.Repeat(unit, repetitions)));
        Assert.Equal(encoding, result.Encoding);
        Assert.Equal(parts, result.Count);
    }

    [Fact]
    public void TransliterationIsExplicit()
    {
        Assert.Equal("Zazolc gesla jazn", SmsSegments.TransliteratePolish("Zażółć gęślą jaźń"));
    }
}
