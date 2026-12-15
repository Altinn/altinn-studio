using System;
using System.Text;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class TextContentTests
{
    [Theory]
    [InlineData(false, false, false, "{\"a\":1}", "{\"a\":2}", "{\"a\":2}")]
    [InlineData(false, false, true, "{\"a\":1}\n", "{\"a\":2}", "{\"a\":2}\n")]
    [InlineData(false, true, false, "{\r\n  \"a\": 1\r\n}", "{\n  \"a\": 2\n}", "{\r\n  \"a\": 2\r\n}")]
    [InlineData(false, true, true, "{\r\n  \"a\": 1\r\n}\r\n", "{\n  \"a\": 2\n}", "{\r\n  \"a\": 2\r\n}\r\n")]
    [InlineData(true, false, true, "{\"a\":1}\n", "{\"a\":2}\n", "{\"a\":2}\n")]
    [InlineData(true, true, true, "{\r\n  \"a\": 1\r\n}\r\n", "{\n  \"a\": 2\n}\n", "{\r\n  \"a\": 2\r\n}\r\n")]
    [InlineData(true, true, false, "{\r\n  \"a\": 1\r\n}", "{\n  \"a\": 2\n}\n", "{\r\n  \"a\": 2\r\n}")]
    public void TryDecode_PreservesVerbatimTextAndWithFormatRestoresConventions(
        bool hasBom,
        bool isCrLf,
        bool expectedTrailing,
        string diskText,
        string updatedLf,
        string expectedDiskText
    )
    {
        byte[] originalBytes = TextContent.From(diskText, hasBom).Encode();

        Assert.True(TextContent.TryDecode(originalBytes, out TextContent? content));
        Assert.Equal(hasBom, content.HasBom);
        Assert.Equal(isCrLf ? LineEnding.CrLf : LineEnding.Lf, content.DominantLineEnding);
        Assert.Equal(expectedTrailing, content.HasTrailingNewline);
        Assert.Equal(
            new TextFormat(hasBom, isCrLf ? LineEnding.CrLf : LineEnding.Lf, expectedTrailing),
            content.Format
        );
        Assert.Equal(diskText, content.Value);
        Assert.Equal(originalBytes, content.Encode());

        TextContent reformatted = TextContent.Create(updatedLf, content.Format);
        Assert.Equal(TextContent.From(expectedDiskText, hasBom).Encode(), reformatted.Encode());
    }

    [Fact]
    public void LineEndingObservation_DistinguishesNoneLfCrLfAndMixedMajority()
    {
        Assert.Equal(ObservedLineEnding.None, TextContent.Empty.LineEndings);
        Assert.Equal(LineEnding.Lf, TextContent.Empty.DominantLineEnding);
        Assert.False(TextContent.Empty.HasTrailingNewline);
        Assert.True(TextContent.Empty.Format.HasTrailingNewline);

        TextContent singleLine = TextContent.From("single line");
        Assert.Equal(ObservedLineEnding.None, singleLine.LineEndings);
        Assert.Equal(LineEnding.Lf, singleLine.DominantLineEnding);
        Assert.False(singleLine.HasTrailingNewline);

        TextContent mostlyLf = TextContent.From("a\nb\nc\r\nd\n");
        Assert.Equal(ObservedLineEnding.Mixed, mostlyLf.LineEndings);
        Assert.Equal(LineEnding.Lf, mostlyLf.DominantLineEnding);

        TextContent mostlyCrLf = TextContent.From("a\r\nb\r\nc\nd\r\n", hasBom: true);
        Assert.Equal(ObservedLineEnding.Mixed, mostlyCrLf.LineEndings);
        Assert.Equal(LineEnding.CrLf, mostlyCrLf.DominantLineEnding);
        Assert.True(mostlyCrLf.HasBom);

        TextContent tied = TextContent.From("a\r\nb\n");
        Assert.Equal(ObservedLineEnding.Mixed, tied.LineEndings);
        Assert.Equal(LineEnding.Lf, tied.DominantLineEnding);
    }

    [Fact]
    public void MixedLineEndings_WithTextPreservesUntouchedEndingsAndExplicitTransformsWork()
    {
        byte[] mixedBytes = TextContent.From("line1\r\nline2\nline3\n", hasBom: true).Encode();

        Assert.True(TextContent.TryDecode(mixedBytes, out TextContent? content));
        Assert.Equal(ObservedLineEnding.Mixed, content.LineEndings);
        Assert.Equal("line1\r\nline2\nline3\n", content.Value);

        TextContent surgical = content.WithText("line1\r\nLINE2\nline3\n");
        Assert.Equal(TextContent.From("line1\r\nLINE2\nline3\n", hasBom: true).Encode(), surgical.Encode());
        Assert.Equal(ObservedLineEnding.Mixed, surgical.LineEndings);

        TextContent normalized = content.WithFormat(TextFormat.Default);
        Assert.Equal(TextContent.From("line1\nline2\nline3\n", hasBom: false).Encode(), normalized.Encode());
        Assert.Equal(ObservedLineEnding.Lf, normalized.LineEndings);
        Assert.Same(normalized, normalized.WithFormat(TextFormat.Default));
        Assert.False(content.Equals(normalized));
        Assert.True(content.Equals(normalized, TextComparisonOptions.Formatting));

        TextContent bomStripped = content.WithBom(false);
        Assert.Equal(TextContent.From("line1\r\nline2\nline3\n", hasBom: false).Encode(), bomStripped.Encode());
        Assert.False(content.Equals(bomStripped));
        Assert.True(content.Equals(bomStripped, TextComparisonOptions.IgnoreBom));
    }

    [Fact]
    public void EmptyText_RemainsEmptyAndPopulatingWithFormatAddsTrailingNewline()
    {
        byte[] emptyWithBom = TextContent.From(string.Empty, hasBom: true).Encode();

        Assert.True(TextContent.TryDecode(emptyWithBom, out TextContent? content));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, emptyWithBom);
        Assert.False(content.HasTrailingNewline);
        Assert.True(content.Format.HasTrailingNewline);
        Assert.Equal(ObservedLineEnding.None, content.LineEndings);
        Assert.Equal(string.Empty, content.WithTrailingNewline(false).Value);
        Assert.Equal(string.Empty, content.WithTrailingNewline(true).Value);
        Assert.Empty(TextContent.Empty.Encode());

        TextContent populated = TextContent.Create("{}", content.Format);
        Assert.Equal(TextContent.From("{}\n", hasBom: true).Encode(), populated.Encode());
    }

    [Fact]
    public void WithFormat_SingleLineToCrLfAppendsCrLfTrailingNewline()
    {
        TextFormat crlfWithTrailing = new(HasBom: true, LineEnding.CrLf, HasTrailingNewline: true);
        TextContent formatted = TextContent.From("hello").WithFormat(crlfWithTrailing);

        Assert.Equal("hello\r\n", formatted.Value);
        Assert.True(formatted.HasBom);
        Assert.Equal(ObservedLineEnding.CrLf, formatted.LineEndings);
        Assert.Same(formatted, formatted.WithFormat(crlfWithTrailing));
        Assert.Equal(TextContent.From("hello\r\n", hasBom: true).Encode(), formatted.Encode());
    }

    [Fact]
    public void WithLineEnding_PreservesUnicodeLineSeparatorsInJsonStrings()
    {
        string json = "{\"text\":\"a\u2028b\u2029c\u0085d\"}\r\n";
        TextContent original = TextContent.From(json);

        TextContent lf = original.WithLineEnding(LineEnding.Lf);
        Assert.Equal("{\"text\":\"a\u2028b\u2029c\u0085d\"}\n", lf.Value);

        TextContent backToCrLf = lf.WithLineEnding(LineEnding.CrLf);
        Assert.Equal(json, backToCrLf.Value);

        Assert.True(original.Equals(lf, TextComparisonOptions.IgnoreLineEndings));
        Assert.False(
            original.Equals(
                TextContent.From("{\"text\":\"a\nb\nc\u0085d\"}\n"),
                TextComparisonOptions.IgnoreLineEndings
            )
        );
    }

    [Fact]
    public void Equals_RespectsExplicitComparisonOptions()
    {
        TextContent crlfWithBom = TextContent.From("a\r\nb\r\n", hasBom: true);
        TextContent lfNoBom = TextContent.From("a\nb\n", hasBom: false);
        TextContent lfNoTrailing = TextContent.From("a\nb", hasBom: false);
        TextContent lfExtraBlank = TextContent.From("a\nb\n\n", hasBom: false);

        Assert.False(crlfWithBom.Equals(lfNoBom));
        Assert.False(crlfWithBom.Equals(lfNoBom, TextComparisonOptions.None));
        Assert.True(crlfWithBom.Equals(TextContent.From("a\r\nb\r\n", hasBom: true)));
        Assert.Equal(crlfWithBom.GetHashCode(), TextContent.From("a\r\nb\r\n", hasBom: true).GetHashCode());

        Assert.True(crlfWithBom.Equals(TextContent.From("a\r\nb\r\n", hasBom: false), TextComparisonOptions.IgnoreBom));
        Assert.False(crlfWithBom.Equals(lfNoBom, TextComparisonOptions.IgnoreBom));

        Assert.True(crlfWithBom.Equals(lfNoBom, TextComparisonOptions.Content));
        Assert.False(crlfWithBom.Equals(lfNoTrailing, TextComparisonOptions.Content));

        Assert.True(crlfWithBom.Equals(lfNoTrailing, TextComparisonOptions.Formatting));
        Assert.False(crlfWithBom.Equals(lfExtraBlank, TextComparisonOptions.Formatting));

        Assert.False(TextContent.Empty.Equals(TextContent.From("\n"), TextComparisonOptions.Formatting));
        Assert.True(
            TextContent.Empty.Equals(TextContent.From(string.Empty, hasBom: true), TextComparisonOptions.Formatting)
        );

        Assert.False(
            TextContent.From("a\rb").Equals(TextContent.From("a\nb"), TextComparisonOptions.IgnoreLineEndings)
        );
        Assert.False(
            TextContent.From("a\r\r\nb").Equals(TextContent.From("a\r\nb"), TextComparisonOptions.IgnoreLineEndings)
        );
    }

    [Fact]
    public void TryDecodeAndEncode_ValidateStrictUtf8AndEnforceInvariantsAtConstruction()
    {
        byte[] invalid = [0xFF, 0xFE];
        Assert.False(TextContent.TryDecode(invalid, out TextContent? decoded));
        Assert.Null(decoded);
        Assert.False(TextContent.IsValidUtf8(invalid));

        byte[] valid = TextContent.From("hei æøå", hasBom: true).Encode();
        Assert.True(TextContent.IsValidUtf8(valid));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, valid[..3]);

        // Unpaired UTF-16 surrogates are rejected at construction rather than failing later on Encode().
        foreach (string illFormed in new[] { "\ud800", "\udc00", "\udc00\ud800", "ok\ud800end", "ok\udc00end" })
        {
            Assert.Throws<ArgumentException>(() => TextContent.From(illFormed));
            Assert.False(TextContent.TryFrom(illFormed, out TextContent? failed));
            Assert.Null(failed);
            Assert.Throws<ArgumentException>(() => TextContent.Empty.WithText(illFormed));
            Assert.False(TextContent.Empty.TryWithText(illFormed, out TextContent? failedEdit));
            Assert.Null(failedEdit);
        }

        Assert.False(TextContent.TryFrom(null, out _));
        Assert.False(TextContent.Empty.TryWithText(null, out _));

        // Leading U+FEFF is rejected when hasBom is false so TryDecode(Encode()) stays a bijection.
        Assert.Throws<ArgumentException>(() => TextContent.From("\uFEFFhello"));
        Assert.False(TextContent.TryFrom("\uFEFFhello", out _));
        Assert.Throws<ArgumentException>(() => TextContent.Empty.WithText("\uFEFFhello"));
        Assert.False(TextContent.Empty.TryWithText("\uFEFFhello", out _));
        Assert.Throws<ArgumentException>(() => TextContent.Create("\uFEFFhello", TextFormat.Default));

        // Mid-text U+FEFF is allowed without BOM and round-trips cleanly.
        TextContent midFeff = TextContent.From("a\uFEFFb");
        Assert.True(TextContent.TryDecode(midFeff.Encode(), out TextContent? roundTrippedMidFeff));
        Assert.Equal(midFeff, roundTrippedMidFeff);

        // Double BOM (hasBom: true with leading U+FEFF in Value) is valid, but clearing HasBom is rejected.
        TextContent doubleBom = TextContent.From("\uFEFFhello", hasBom: true);
        Assert.True(TextContent.TryFrom("\uFEFFhello", hasBom: true, out TextContent? parsedDoubleBom));
        Assert.Equal(doubleBom, parsedDoubleBom);
        Assert.True(doubleBom.TryWithText("\uFEFFworld", out TextContent? editedDoubleBom));
        Assert.Equal("\uFEFFworld", editedDoubleBom.Value);
        Assert.Equal(
            "\uFEFFhello\n",
            TextContent.Create("\uFEFFhello", new TextFormat(HasBom: true, LineEnding.Lf, true)).Value
        );
        Assert.Throws<InvalidOperationException>(() => doubleBom.WithBom(false));
        Assert.Throws<InvalidOperationException>(() => doubleBom.WithFormat(TextFormat.Default));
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
            Encoding.UTF8.GetBytes("caf\u00E9 vs cafe\u0301"),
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
