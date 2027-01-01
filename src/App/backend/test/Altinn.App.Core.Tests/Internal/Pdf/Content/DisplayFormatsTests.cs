using System.Globalization;
using Altinn.App.Core.Internal.Pdf.Content;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

public class DisplayFormatsTests
{
    [Theory]
    [InlineData("2026-06-05", null, "nb", "05.06.2026")]
    [InlineData("2026-06-05", null, "nn", "05.06.2026")]
    [InlineData("2026-06-05", null, "en", "5 Jun 2026")]
    [InlineData("2026-06-05", "", "en", "5 Jun 2026")]
    [InlineData("2026-06-05", "yyyy/MM/dd", "en", "2026/06/05")]
    [InlineData("2026-07-01T22:30:00Z", "dd.MM.yyyy HH:mm", "nb", "02.07.2026 00:30")]
    [InlineData("ikke en dato", null, "nb", "ikke en dato")]
    public void Date(string value, string? format, string language, string expected) =>
        Assert.Equal(expected, DisplayFormats.Date(value, format, language));

    [Theory]
    [InlineData("nb", "02.07.2026 kl. 00:30")]
    [InlineData("en", "2 Jul 2026 kl. 00:30")]
    public void Moment_IsInNorwegianTime(string language, string expected)
    {
        var moment = new DateTimeOffset(2026, 7, 1, 22, 30, 0, TimeSpan.Zero);

        Assert.Equal(expected, DisplayFormats.Moment(moment, " kl. ", language));
    }

    [Fact]
    public void TimeZoneThatTheServerDoesNotHave_IsUtc() =>
        Assert.Equal(TimeZoneInfo.Utc, DisplayFormats.FindTimeZoneOrUtc("No/SuchPlace"));

    [Theory]
    [InlineData("12499.5", "nb", "12\u00a0499,50")]
    [InlineData("12499.5", "en", "12,499.50")]
    [InlineData("1234567", "nn", "1\u00a0234\u00a0567")]
    [InlineData("250.00", "nb", "250")]
    [InlineData("-0.125", "nb", "-0,13")]
    public void Amount(string amount, string language, string expected) =>
        Assert.Equal(expected, DisplayFormats.Amount(decimal.Parse(amount, CultureInfo.InvariantCulture), language));

    [Theory]
    [InlineData("vedtak\u202A\u202B\u202C\u202D\u202Efdp\u2066\u2067\u2068\u2069.exe", "vedtakfdp.exe")]
    [InlineData("قرار 12\u200F.pdf", "قرار 12\u200F.pdf")]
    [InlineData(null, null)]
    public void FileName_LacksOnlyTheCharactersThatTurnText(string? name, string? expected) =>
        Assert.Equal(expected, DisplayFormats.FileName(name));

    [Theory]
    [InlineData(192, 2, "nb", "192 B")]
    [InlineData(1536, 0, "nb", "2 KB")]
    [InlineData(1536, 2, "nb", "1,50 KB")]
    [InlineData(1536, 2, "en", "1.50 KB")]
    [InlineData(3 * 1024 * 1024, 0, "nb", "3 MB")]
    public void FileSize(long bytes, int decimals, string language, string expected) =>
        Assert.Equal(expected, DisplayFormats.FileSize(bytes, decimals, language));
}
