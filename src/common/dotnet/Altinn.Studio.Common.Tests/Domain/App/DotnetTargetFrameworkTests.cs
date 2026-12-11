using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class DotnetTargetFrameworkTests
{
    [Theory]
    [InlineData("net11.0", 11, 0)]
    [InlineData("NET12.1", 12, 1)]
    [InlineData("net5.0", 5, 0)]
    public void TryParse_ReadsTheVersionOfDotnet(string moniker, int major, int minor)
    {
        Assert.True(DotnetTargetFramework.TryParse(moniker, out DotnetTargetFramework? framework));
        Assert.Equal(major, framework.Major);
        Assert.Equal(minor, framework.Minor);
        Assert.Equal($"{major}.{minor}", framework.Version);
        Assert.Equal($"net{major}.{minor}", framework.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("net48")]
    [InlineData("net4.8")]
    [InlineData("netstandard2.0")]
    [InlineData("netcoreapp3.1")]
    [InlineData("net11.0-windows")]
    [InlineData("net11")]
    [InlineData("net11.0.1")]
    [InlineData("net+11.0")]
    [InlineData("net 11.0")]
    [InlineData("net11.")]
    public void TryParse_RefusesWhatIsNotDotnetWithoutAPlatform(string? moniker)
    {
        Assert.False(DotnetTargetFramework.TryParse(moniker, out _));
    }
}
