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
            out string originalRepository,
            out DateTimeOffset renamedAt
        );

        Assert.True(parsed);
        Assert.Equal(RepositoryCleanupLeftoverKind.ScheduledForDelete, kind);
        Assert.Equal("ttd-gitops", originalRepository);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 23, 59, 59, TimeSpan.Zero), renamedAt);
    }

    [Theory]
    [InlineData("app_SCHEDULED_FOR_DELETE_", true)]
    [InlineData("app_REPLACED_BY_NEW_CLONE_", false)]
    public void TryParse_ReadsTicksAsTheLatestUtcTimeTheyCanBe(string prefix, bool scheduledForDelete)
    {
        var localTime = new DateTime(2021, 8, 12, 10, 30, 0);

        bool parsed = RepositoryCleanupLeftoverName.TryParse(
            $"{prefix}{localTime.Ticks}",
            out RepositoryCleanupLeftoverKind kind,
            out string originalRepository,
            out DateTimeOffset renamedAt
        );

        Assert.True(parsed);
        Assert.Equal(
            scheduledForDelete
                ? RepositoryCleanupLeftoverKind.ScheduledForDelete
                : RepositoryCleanupLeftoverKind.ReplacedByNewClone,
            kind
        );
        Assert.Equal("app", originalRepository);
        Assert.Equal(new DateTimeOffset(2021, 8, 12, 22, 30, 0, TimeSpan.Zero), renamedAt);
    }

    [Theory]
    [InlineData("app")]
    [InlineData("app_SCHEDULED_FOR_DELETE_")]
    [InlineData("_SCHEDULED_FOR_DELETE_637642944000000000")]
    [InlineData("_REPLACED_BY_NEW_CLONE_1")]
    [InlineData("App_SCHEDULED_FOR_DELETE_637642944000000000")]
    [InlineData("app_scheduled_for_delete_20261203235959")]
    [InlineData("app_SCHEDULED_FOR_DELETE_2026120323595")]
    [InlineData("app_SCHEDULED_FOR_DELETE_20261399000000")]
    [InlineData("app_SCHEDULED_FOR_DELETE_63764294400000000")]
    [InlineData("app_REPLACED_BY_NEW_CLONE_20261203235959")]
    [InlineData("app_REPLACED_BY_NEW_CLONE_000000000000000001")]
    [InlineData("app_SCHEDULED_FOR_DELETE_20261203235959\n")]
    public void TryParse_RejectsNamesDesignerDidNotWrite(string directoryName)
    {
        Assert.False(RepositoryCleanupLeftoverName.TryParse(directoryName, out _, out _, out _));
    }

    [Theory]
    [InlineData("test-user", "ttd", true)]
    [InlineData(".template-cache", "ttd", false)]
    [InlineData("test-user", "-ttd", false)]
    public void TryParseInFolders_RequiresValidDeveloperAndOrganization(
        string developer,
        string organization,
        bool expected
    )
    {
        bool parsed = RepositoryCleanupLeftoverName.TryParseInFolders(
            developer,
            organization,
            "app_SCHEDULED_FOR_DELETE_20261203235959",
            out _,
            out _
        );

        Assert.Equal(expected, parsed);
    }
}
