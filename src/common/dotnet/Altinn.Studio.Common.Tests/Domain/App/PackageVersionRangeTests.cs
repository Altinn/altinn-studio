using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;
using SemanticVersion = Altinn.Studio.Common.Domain.SemanticVersion;

// NuGet decides which version of the library an app gets, so the model reads and compares versions as NuGet's own
// library does. The comparisons in src/common/app-contract/testdata/library-versions.json are checked here against
// NuGet, and the model's order against them.
public sealed class PackageVersionRangeTests
{
    private static readonly string[] s_spellings =
    [
        "8",
        "8.11",
        "08.11.1",
        "8.11.1.0",
        " 8.11.1 ",
        "8.11-beta",
        "8.11.1+meta",
        "9.0.0-RC.1",
        "9.0.0-rc.1",
        "[8.11.1.0]",
        "[ 8.0.0 ]",
        "[9.0.0,10.0.0)",
        "(,9.0.0)",
        "(,9.0.0]",
        "[8.0.0,)",
        "(8.0.0,9.0.0]",
        "[ 8.0.0 , 9.0.0 )",
        "[8.0.0,8.0.0]",
        "*",
        "*-*",
        "8.*",
        "8.11.*",
        "8.11.1.*",
        "8.*-*",
        "9.*-rc.*",
        "9.0.*-rc.*",
        "9.0.0-*",
        "9.0.0-preview.*",
        "9.0.0-preview*",
        "9.0.0-rc1*",
        "1234567.0",
        "00000000008.11.1",
        "2147483647.*",
        "9.2147483647.*",
        "9.0.2147483647.*",
        "[9.0,9.0.0]",
        "[9.0.0-rc.1,9.0.0-RC.1]",
        "9.0.0-rc.-1",
        // NuGet reads none of these.
        "9.0.0-.*",
        "9.*.0",
        "9.0.*-rc",
        "(8.0.0)",
        "[9.0.0,8.0.0]",
        "[8.0.0,8.0.0)",
        "[]",
        "latest",
        "v8.0.0",
        "9.0.0-",
        "9..0",
        "9.",
        "9.0.0.0.0",
        "9.*+build",
        "9.0.0-*+build",
        "9+",
    ];

    // What NuGet reads and the model does not: a fourth number other than 0, which no Altinn.App version has, and a
    // range with a floating bound.
    private static readonly string[] s_notRead = ["8.5.0.1", "[8.*,9.0.0)"];

    // Versions that exist, for the floating versions to resolve to.
    private static readonly NuGetVersion[] s_published =
    [
        .. new[]
        {
            "7.9.0",
            "8.0.0-preview.1",
            "8.0.0",
            "8.11.0",
            "8.11.1",
            "8.12.1",
            "9.0.0-preview.17",
            "9.0.0-rc.1",
            "9.0.0-rc1",
            "9.0.0",
            "9.1.0-rc.1",
            "9.1.0",
            "10.0.0-preview.1",
        }.Select(NuGetVersion.Parse),
    ];

    [Theory]
    [InlineData("[8,9.0.0-0)", false)]
    [InlineData("[8,9)", true)]
    public void AnExclusiveNextStableMajorStillAllowsPreReleases(string declaration, bool permitsPreview)
    {
        var range = Assert.IsType<PackageVersionRange>(PackageVersionRange.Read(declaration));

        Assert.Equal(permitsPreview, VersionRange.Parse(declaration).Satisfies(NuGetVersion.Parse("9.0.0-preview.17")));
        Assert.Equal(permitsPreview ? null : 8, range.SingleMajor);
        Assert.Equal(8, range.TargetMajor);
    }

    public static TheoryData<string, string, int> Comparisons()
    {
        using JsonDocument table = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "AppContract", "library-versions.json"))
        );
        var data = new TheoryData<string, string, int>();
        foreach (JsonElement comparison in table.RootElement.GetProperty("comparisons").EnumerateArray())
        {
            data.Add(
                comparison.GetProperty("left").GetString()!,
                comparison.GetProperty("right").GetString()!,
                comparison.GetProperty("order").GetInt32()
            );
        }

        return data;
    }

    public static TheoryData<string> Spellings() => [.. s_spellings];

    public static TheoryData<string> NotRead() => [.. s_notRead];

    [Theory]
    [MemberData(nameof(Comparisons))]
    public void Compare_OrdersAsNuGetDoes(string left, string right, int order)
    {
        Assert.Equal(
            order,
            Math.Sign(VersionComparer.Default.Compare(NuGetVersion.Parse(left), NuGetVersion.Parse(right)))
        );

        SemanticVersion leftVersion = Assert.IsType<SemanticVersion>(PackageVersionRange.Read(left)?.Exact);
        SemanticVersion rightVersion = Assert.IsType<SemanticVersion>(PackageVersionRange.Read(right)?.Exact);
        Assert.Equal(order, Math.Sign(leftVersion.CompareTo(rightVersion)));
    }

    [Theory]
    [MemberData(nameof(Spellings))]
    public void Read_ReadsWhatNuGetReads(string text)
    {
        bool nuget = VersionRange.TryParse(text, allowFloating: true, out VersionRange? range);
        PackageVersionRange? read = PackageVersionRange.Read(text);

        Assert.Equal(nuget, read is not null);
        if (range is null || read is null)
        {
            return;
        }

        // A version without brackets is the lowest NuGet accepts, and the model takes it for the version.
        if (range.IsFloating)
        {
            Assert.Equal(Normalized(range.Float.MinVersion), WithoutBuild(read.Lowest));
            return;
        }

        Assert.Equal(Normalized(range.MinVersion), WithoutBuild(read.Lowest));
        Assert.Equal(range.MinVersion is null || range.IsMinInclusive, read.Lowest is null || read.LowestIncluded);
        if (text.TrimStart()[0] is '[' or '(')
        {
            Assert.Equal(Normalized(range.MaxVersion), WithoutBuild(read.Highest));
            Assert.Equal(
                range.MaxVersion is null || range.IsMaxInclusive,
                read.Highest is null || read.HighestIncluded
            );
        }
        else
        {
            Assert.Equal(read.Lowest, read.Exact);
        }
    }

    [Theory]
    [MemberData(nameof(NotRead))]
    public void Read_LeavesWhatNoAltinnAppVersionIs(string text)
    {
        Assert.True(VersionRange.TryParse(text, allowFloating: true, out _));
        Assert.Null(PackageVersionRange.Read(text));
    }

    // When a version a floating one matches exists, NuGet takes one within the range the model reads.
    [Theory]
    [MemberData(nameof(Spellings))]
    public void Read_HoldsWhatAFloatingVersionResolvesTo(string text)
    {
        if (!VersionRange.TryParse(text, allowFloating: true, out VersionRange? range) || !range.IsFloating)
        {
            return;
        }

        NuGetVersion[] matching = [.. s_published.Where(range.Float.Satisfies)];
        PackageVersionRange read = Assert.IsType<PackageVersionRange>(PackageVersionRange.Read(text));
        Assert.Null(read.Exact);
        if (matching.Length == 0)
        {
            return;
        }

        SemanticVersion resolved = SemanticVersion.Parse(range.FindBestMatch(s_published)!.ToNormalizedString());
        Assert.True(read.Lowest is null || resolved >= read.Lowest, $"{text} gives {resolved}");
        Assert.True(
            read.Highest is null || (read.HighestIncluded ? resolved <= read.Highest : resolved < read.Highest),
            $"{text} gives {resolved}"
        );
    }

    [Theory]
    [InlineData("8.12.1", "Below")]
    [InlineData("[8.11.1.0]", "Below")]
    [InlineData("8.*", "Below")]
    [InlineData("8.*-*", "Below")]
    [InlineData("8.12.0-*", "Below")]
    [InlineData("[8.0.0,9.0.0-0)", "Below")]
    [InlineData("[8.0.0,9.0.0)", "Either")]
    [InlineData("(,9.0.0-rc.1)", "Below")]
    [InlineData("9.0.0-RC.1", "AtOrAbove")]
    [InlineData("[9.0.0,10.0.0)", "AtOrAbove")]
    [InlineData("9.*", "AtOrAbove")]
    [InlineData("9.0.0-rc.1*", "AtOrAbove")]
    [InlineData("9.0.0-preview.*", "Either")]
    [InlineData("9.0.0-rc.*", "Either")]
    [InlineData("[8.0.0,10.0.0)", "Either")]
    [InlineData("[8.0.0,)", "Either")]
    [InlineData("*", "Either")]
    public void RelativeTo_SaysWhichSideOfTheFirstVersionAllVersionsAreOn(string text, string side)
    {
        PackageVersionRange read = Assert.IsType<PackageVersionRange>(PackageVersionRange.Read(text));

        Assert.Equal(side, read.RelativeTo(SemanticVersion.Parse("9.0.0-rc.1")).ToString());
    }

    [Theory]
    [InlineData("*-*", true)]
    [InlineData("*", true)]
    [InlineData("9.*", true)]
    [InlineData("[8.0.0,9.0.0)", true)]
    [InlineData("9.0.0-rc.*", true)]
    [InlineData("[9.4.0,)", true)]
    [InlineData("(,9.0.0-rc.1]", true)]
    [InlineData("8.*", false)]
    [InlineData("(,9.0.0-rc.1)", false)]
    [InlineData("10.*", false)]
    [InlineData("[10.0.0,)", false)]
    public void Holds_SaysWhetherAnyVersionIsInTheRange(string text, bool holds)
    {
        PackageVersionRange read = Assert.IsType<PackageVersionRange>(PackageVersionRange.Read(text));

        Assert.Equal(holds, read.Holds(SemanticVersion.Parse("9.0.0-rc.1"), SemanticVersion.Parse("10.0.0-0")));
    }

    [Theory]
    [InlineData("[9.0,9.0.0]", "9.0")]
    [InlineData("[9.0.0-rc.1,9.0.0-RC.1]", "9.0.0-rc.1")]
    [InlineData("[ 9.0.0 ]", "09.0.0.0")]
    public void IsSameAs_ComparesWhatTheyGiveNotHowTheyAreWritten(string left, string right)
    {
        PackageVersionRange l = Assert.IsType<PackageVersionRange>(PackageVersionRange.Read(left));
        PackageVersionRange r = Assert.IsType<PackageVersionRange>(PackageVersionRange.Read(right));

        Assert.True(l.IsSameAs(r));
        Assert.NotNull(l.Exact);
        Assert.False(l.IsSameAs(Assert.IsType<PackageVersionRange>(PackageVersionRange.Read("9.0.1"))));
    }

    // Reading never throws on an app's files, whatever the version says.
    [Fact]
    public void Read_NeverThrows()
    {
        const string Alphabet = "0123456789.*-+[](), rRcC";
        string[] edges = ["2147483647", "2147483648", "99999999999", "0000000000000001", "-1"];
        var random = new Random(9);
        for (int i = 0; i < 50_000; i++)
        {
            var text = new System.Text.StringBuilder();
            int length = random.Next(1, 16);
            while (text.Length < length)
            {
                text.Append(
                    random.Next(6) == 0 ? edges[random.Next(edges.Length)] : Alphabet[random.Next(Alphabet.Length)]
                );
            }

            string version = text.ToString();
            PackageVersionRange? read = PackageVersionRange.Read(version);
            _ = read?.Exact;
            _ = read?.RelativeTo(SemanticVersion.Parse("9.0.0-rc.1"));
        }
    }

    private static string? Normalized(NuGetVersion? version) => version?.ToNormalizedString();

    // NuGet writes a version without its build.
    private static string? WithoutBuild(SemanticVersion? version) => version?.Value.Split('+')[0];
}
