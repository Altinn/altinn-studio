using System;
using System.Text;
using Altinn.Studio.Common.Domain;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain;

using Assert = Xunit.Assert;

public sealed class TextContentTests
{
    [Theory]
    [InlineData(false, "{\"a\":1}")]
    [InlineData(false, "{\"a\":1}\n")]
    [InlineData(false, "{\r\n  \"a\": 1\r\n}")]
    [InlineData(false, "{\r\n  \"a\": 1\r\n}\r\n")]
    [InlineData(true, "{\"a\":1}\n")]
    [InlineData(true, "{\r\n  \"a\": 1\r\n}\r\n")]
    [InlineData(true, "{\r\n  \"a\": 1\r\n}")]
    public void TryDecode_PreservesVerbatimTextAndBom(bool hasBom, string diskText)
    {
        byte[] originalBytes = TextContent.From(diskText, hasBom).Encode();

        Assert.True(TextContent.TryDecode(originalBytes, out TextContent? content));
        Assert.Equal(hasBom, content.HasBom);
        Assert.Equal(diskText, content.Value);
        Assert.Equal(originalBytes, content.Encode());
    }

    [Fact]
    public void MixedLineEndings_WithTextPreservesUntouchedEndingsAndBom()
    {
        byte[] mixedBytes = TextContent.From("line1\r\nline2\nline3\n", hasBom: true).Encode();

        Assert.True(TextContent.TryDecode(mixedBytes, out TextContent? content));
        Assert.Equal("line1\r\nline2\nline3\n", content.Value);

        TextContent surgical = content.WithText("line1\r\nLINE2\nline3\n");
        Assert.Equal(TextContent.From("line1\r\nLINE2\nline3\n", hasBom: true).Encode(), surgical.Encode());
        Assert.Same(content, content.WithText("line1\r\nline2\nline3\n"));
    }

    [Fact]
    public void ToString_DoesNotDumpFileContents()
    {
        TextContent content = TextContent.From("secret body text", hasBom: true);
        string summary = content.ToString();

        Assert.DoesNotContain("secret body text", summary, StringComparison.Ordinal);
        Assert.Contains("Length = 16", summary, StringComparison.Ordinal);
        Assert.Contains("HasBom = True", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Equals_OnlyIgnoresBomAndLineEndingsWhenRequested()
    {
        TextContent crlfWithBom = TextContent.From("a\r\nb\r\n", hasBom: true);
        TextContent lfNoBom = TextContent.From("a\nb\n", hasBom: false);
        TextContent lfNoTrailing = TextContent.From("a\nb", hasBom: false);

        Assert.False(crlfWithBom.Equals(lfNoBom));
        Assert.True(crlfWithBom.Equals(TextContent.From("a\r\nb\r\n", hasBom: true)));
        Assert.Equal(crlfWithBom.GetHashCode(), TextContent.From("a\r\nb\r\n", hasBom: true).GetHashCode());

        Assert.True(crlfWithBom.EqualsIgnoringBomAndLineEndings(lfNoBom));
        Assert.False(crlfWithBom.EqualsIgnoringBomAndLineEndings(lfNoTrailing));

        Assert.False(TextContent.From("a\rb").EqualsIgnoringBomAndLineEndings(TextContent.From("a\nb")));
        Assert.False(TextContent.From("a\r\r\nb").EqualsIgnoringBomAndLineEndings(TextContent.From("a\r\nb")));
        Assert.False(
            TextContent.From("a\u2028b\u2029c\n").EqualsIgnoringBomAndLineEndings(TextContent.From("a\nb\nc\n"))
        );
    }

    [Fact]
    public void TryDecodeAndEncode_ValidateStrictUtf8AndEnforceInvariantsAtConstruction()
    {
        byte[] invalid = [0xFF, 0xFE];
        Assert.False(TextContent.TryDecode(invalid, out TextContent? decoded));
        Assert.Null(decoded);

        byte[] valid = TextContent.From("hei æøå", hasBom: true).Encode();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, valid[..3]);

        // Unpaired UTF-16 surrogates are rejected at construction rather than failing later on Encode().
        foreach (string illFormed in new[] { "\ud800", "\udc00", "\udc00\ud800", "ok\ud800end", "ok\udc00end" })
        {
            Assert.Throws<ArgumentException>(() => TextContent.From(illFormed));
            Assert.Throws<ArgumentException>(() => TextContent.Empty.WithText(illFormed));
        }

        // Leading U+FEFF is rejected when hasBom is false so TryDecode(Encode()) stays a bijection.
        Assert.Throws<ArgumentException>(() => TextContent.From("\uFEFFhello"));
        Assert.Throws<ArgumentException>(() => TextContent.Empty.WithText("\uFEFFhello"));

        // Mid-text U+FEFF is allowed without BOM and round-trips cleanly.
        TextContent midFeff = TextContent.From("a\uFEFFb");
        Assert.True(TextContent.TryDecode(midFeff.Encode(), out TextContent? roundTrippedMidFeff));
        Assert.Equal(midFeff, roundTrippedMidFeff);

        // Double BOM (hasBom: true with leading U+FEFF in Value) round-trips cleanly.
        TextContent doubleBom = TextContent.From("\uFEFFhello", hasBom: true);
        var editedDoubleBom = doubleBom.WithText("\uFEFFworld");
        Assert.Equal("\uFEFFworld", editedDoubleBom.Value);
    }

    [Fact]
    public void TryDecodeAndEncode_AreExactByteForByteBijectionAcrossEdgeCases()
    {
        byte[][] payloads =
        [
            [],
            [0xEF, 0xBB, 0xBF],
            [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, (byte)'a'],
            Encoding.UTF8.GetBytes("nul\0byte"),
            Encoding.UTF8.GetBytes("\u00E9 vs e\u0301"),
            Encoding.UTF8.GetBytes("emoji \U0001F600 and \U0001D11E"),
            Encoding.UTF8.GetBytes("separators \u2028 \u2029 \u0085"),
            Encoding.UTF8.GetBytes("bare\rcr\r\ncrlf\nlf"),
            [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("a\uFEFFb\r\nc\n")],
        ];

        foreach (byte[] raw in payloads)
        {
            Assert.True(TextContent.TryDecode(raw, out TextContent? decoded));
            byte[] reencoded = decoded.Encode();
            Assert.Equal(raw, reencoded);

            Assert.True(TextContent.TryDecode(reencoded, out TextContent? redecoded));
            Assert.Equal(decoded, redecoded);
        }
    }
}
