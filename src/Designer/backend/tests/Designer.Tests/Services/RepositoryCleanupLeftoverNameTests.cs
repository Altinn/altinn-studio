#nullable enable
using System;
using Altinn.Studio.Designer.Services.Implementation;
using Xunit;

namespace Designer.Tests.Services;

public class RepositoryCleanupLeftoverNameTests
{
    [Fact]
    public void TryParse_ReadsUtcTime()
    {
        bool parsed = RepositoryCleanupLeftoverName.TryParse(
            "ttd-gitops_SCHEDULED_FOR_DELETE_20261203235959",
            out RepositoryCleanupLeftoverKind kind,
            out DateTimeOffset renamedAt
        );

        Assert.True(parsed);
        Assert.Equal(RepositoryCleanupLeftoverKind.ScheduledForDelete, kind);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 23, 59, 59, TimeSpan.Zero), renamedAt);
    }

    [Fact]
    public void TryParse_ReadsTicks()
    {
        var expected = new DateTimeOffset(2021, 8, 12, 10, 30, 0, TimeSpan.Zero);

        bool parsed = RepositoryCleanupLeftoverName.TryParse(
            $"app_REPLACED_BY_NEW_CLONE_{expected.UtcTicks}",
            out RepositoryCleanupLeftoverKind kind,
            out DateTimeOffset renamedAt
        );

        Assert.True(parsed);
        Assert.Equal(RepositoryCleanupLeftoverKind.ReplacedByNewClone, kind);
        Assert.Equal(expected, renamedAt);
    }

    [Theory]
    [InlineData("app")]
    [InlineData("app_SCHEDULED_FOR_DELETE_")]
    [InlineData("app_SCHEDULED_FOR_DELETE_123abc")]
    [InlineData("app_scheduled_for_delete_20261203235959")]
    [InlineData("app_SCHEDULED_FOR_DELETE_20261399000000")]
    [InlineData("app_SCHEDULED_FOR_DELETE_99999999999999999999")]
    public void TryParse_RejectsOtherNames(string directoryName)
    {
        Assert.False(RepositoryCleanupLeftoverName.TryParse(directoryName, out _, out _));
    }

    [Theory]
    [InlineData("app_SCHEDULED_FOR_DELETE_99999999999999999999", true)]
    [InlineData("app_REPLACED_BY_NEW_CLONE_1", true)]
    [InlineData("app", false)]
    [InlineData("app_SCHEDULED_FOR_DELETE_", false)]
    public void HasLeftoverSuffix_MatchesSuffixWhetherOrNotTheTimeIsValid(string directoryName, bool expected)
    {
        Assert.Equal(expected, RepositoryCleanupLeftoverName.HasLeftoverSuffix(directoryName));
    }
}
