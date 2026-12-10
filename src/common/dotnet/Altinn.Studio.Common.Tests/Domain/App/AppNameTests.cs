using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Tests.Domain;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed partial class AppNameTests
{
    public static TheoryData<string, bool> Names() => SharedCases.Read("app-names.json");

    [Theory]
    [MemberData(nameof(Names))]
    public void TryParse_FollowsTheSharedCases(string value, bool valid)
    {
        Assert.Equal(valid, AppName.TryParse(value, out AppName app));
        Assert.Equal(valid ? value : string.Empty, app.ToString());
    }

    // The rule's $ also matches before a final line break, which TryParse refuses. The routes take a name with --,
    // so that a repository with one opens in Studio.
    [Theory]
    [MemberData(nameof(Names))]
    public void TryParse_FollowsDesignersRouteRule(string value, bool valid)
    {
        bool routesOnly = value.EndsWith('\n') || value.Contains("--", System.StringComparison.Ordinal);
        Assert.Equal(valid || routesOnly, DesignersRouteRule().IsMatch(value));
    }

    [Theory]
    [InlineData(null)]
    public void TryParse_RejectsWhatTheRegularExpressionWouldLetThrough(string? value)
    {
        Assert.False(AppName.TryParse(value, out _));
    }

    [Fact]
    public void Value_ThrowsForTheDefaultValue()
    {
        Assert.Throws<System.InvalidOperationException>(() => default(AppName).Value);
        Assert.Equal(default(AppName), default(AppName));
        Assert.NotEqual(default, AppName.Parse("apps-test"));
    }

    [Fact]
    public void Parse_ThrowsOnAnInvalidName()
    {
        Assert.Equal("apps-test", AppName.Parse("apps-test").ToString());
        Assert.Throws<System.ArgumentException>(() => AppName.Parse("App"));
    }

    [GeneratedRegex("^(?!datamodels$)[a-z][a-z0-9-]{1,28}[a-z0-9]$")]
    private static partial Regex DesignersRouteRule();
}
