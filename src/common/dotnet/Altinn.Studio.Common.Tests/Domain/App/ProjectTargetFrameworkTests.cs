using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class ProjectTargetFrameworkTests
{
    [Fact]
    public void Read_TakesTargetFrameworkAsMSBuildDoesWhenBothAreSet()
    {
        var dotnet = Assert.IsType<ProjectTargetFramework.Dotnet>(
            ProjectTargetFramework.Read(" net11.0 ", "net10.0;net11.0")
        );

        Assert.Equal(11, dotnet.Framework.Major);
    }

    [Theory]
    [InlineData("netstandard2.0")]
    [InlineData("net11.0-windows")]
    [InlineData("net$(Unresolved)")]
    public void Read_KeepsAnotherFrameworkAsWritten(string moniker)
    {
        Assert.Equal(
            moniker,
            Assert.IsType<ProjectTargetFramework.Other>(ProjectTargetFramework.Read(moniker, null)).Moniker
        );
    }

    [Theory]
    [InlineData("net11.0", new[] { "net11.0" })]
    [InlineData(" net10.0 ; ;net11.0", new[] { "net10.0", "net11.0" })]
    public void Read_GivesSeveralForTargetFrameworksAlone(string targetFrameworks, string[] monikers)
    {
        var several = Assert.IsType<ProjectTargetFramework.Several>(ProjectTargetFramework.Read("", targetFrameworks));

        Assert.Equal(monikers, several.Monikers);
        Assert.Equal(monikers[0], several.First);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(" ", ";")]
    public void Read_GivesNotSetForNeither(string? targetFramework, string? targetFrameworks)
    {
        var notSet = Assert.IsType<ProjectTargetFramework.NotSet>(
            ProjectTargetFramework.Read(targetFramework, targetFrameworks)
        );

        Assert.Null(notSet.First);
    }
}
