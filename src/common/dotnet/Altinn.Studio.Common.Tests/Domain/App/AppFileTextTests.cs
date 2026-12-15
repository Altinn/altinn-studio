using System;
using System.Text;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class AppFileTextTests
{
    [Theory]
    [InlineData("å\r\n", false)]
    [InlineData("å\n", true)]
    public void ReadingASlicePreservesExactContentAndBomState(string body, bool withBom)
    {
        var expected = AppFileText.Encode(body, withBom);
        byte[] buffer = [0xff, .. expected, 0xff];
        var slice = buffer.AsMemory(1, expected.Length);

        Assert.True(AppFileText.TryDecode(slice.Span, out var decoded, out var hadBom));
        Assert.Equal(body, decoded);
        Assert.Equal(withBom, hadBom);
        Assert.Equal(expected, AppFileText.Encode(decoded, hadBom));

        Assert.True(AppFileText.TryDecodeRaw(slice, out var raw));
        Assert.Equal(withBom ? "\uFEFF" + body : body, raw);
        Assert.True(AppFileText.IsValidUtf8(slice.Span));
    }

    [Fact]
    public void InvalidInputReturnsFalseInsteadOfReplacingBytes()
    {
        byte[] invalid = [0xff];
        Assert.False(AppFileText.TryDecode(invalid, out var decoded, out var hadBom));
        Assert.Equal(string.Empty, decoded);
        Assert.False(hadBom);
        Assert.False(AppFileText.TryDecodeRaw(invalid, out var raw));
        Assert.Equal(string.Empty, raw);
        Assert.False(AppFileText.IsValidUtf8(invalid));
        Assert.Throws<EncoderFallbackException>(() => AppFileText.Encode("\ud800"));
    }
}
