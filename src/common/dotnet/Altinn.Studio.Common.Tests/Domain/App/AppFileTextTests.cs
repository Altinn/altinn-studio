using System;
using System.Text;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class AppFileTextTests
{
    [Theory]
    [InlineData("å\r\n")]
    [InlineData("\uFEFFå\n")]
    public void ReadingASlicePreservesTheExactContent(string text)
    {
        var expected = Encoding.UTF8.GetBytes(text);
        byte[] buffer = [0xff, .. expected, 0xff];
        var decoded = AppFileText.Decode(buffer.AsMemory(1, expected.Length));
        Assert.Equal(text, decoded);
        Assert.Equal(expected, AppFileText.Encode(decoded));
    }

    [Fact]
    public void InvalidInputIsNeverReplacedSilently()
    {
        Assert.Throws<DecoderFallbackException>(() => AppFileText.Decode(new byte[] { 0xff }));
        Assert.Throws<EncoderFallbackException>(() => AppFileText.Encode("\ud800"));
    }
}
