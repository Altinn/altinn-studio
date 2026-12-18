using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models.PublishedApps;
using Altinn.Studio.Designer.Services.Implementation;
using Moq;
using Xunit;

namespace Designer.Tests.Services;

public class PlatformPublishedAppsServiceTests
{
    private const string Environment = "production";
    private static readonly DateOnly s_latest = new(2026, 12, 10);

    private readonly Mock<IPublishedAppsRepository> _repository = new();

    [Fact]
    public async Task GetPublishedApps_WhenNothingIsCounted_ShouldReturnAnEmptyResult()
    {
        _repository
            .Setup(r => r.GetLatestCountedOn(Environment, It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateOnly?)null);

        var result = await CreateService().GetPublishedApps(Environment, 6);

        Assert.Equal(0, result.AppCount);
        Assert.Null(result.CountedAt);
        Assert.Null(result.PeriodStart);
        Assert.Empty(result.ServiceOwners);
        Assert.Empty(result.History);
    }

    [Fact]
    public async Task GetPublishedApps_ShouldSumServiceOwnersPerDayAndMeasureChangeFromThePeriodStart()
    {
        SetupCounts(
            Count("skd", s_latest.AddDays(-1), 4),
            Count("ssb", s_latest.AddDays(-1), 140),
            Count("skd", s_latest, 4, added: 1, removed: 1),
            Count("ssb", s_latest, 142, added: 3, removed: 1)
        );

        var result = await CreateService().GetPublishedApps(Environment, 6);

        Assert.Equal(146, result.AppCount);
        // A count describes the day before the night it was made.
        Assert.Equal(s_latest.AddDays(-2), result.PeriodStart);
        Assert.False(result.CoversPeriod);
        Assert.Equal([s_latest.AddDays(-2), s_latest.AddDays(-1)], result.History.Select(day => day.Date));
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 4, 0, 0, TimeSpan.Zero), result.CountedAt);
        Assert.Equal([144, 146], result.History.Select(day => day.AppCount));
        Assert.Equal(4, result.History[1].AddedCount);
        Assert.Equal(2, result.History[1].RemovedCount);
        Assert.Equal(["skd", "ssb"], result.ServiceOwners.Select(owner => owner.Org));
        Assert.Equal(142, result.ServiceOwners[1].AppCount);
        Assert.Equal(140, result.ServiceOwners[1].AppCountAtPeriodStart);
    }

    [Fact]
    public async Task GetPublishedApps_WhenAServiceOwnerMissesANight_ShouldKeepItsLastCount()
    {
        SetupCounts(
            Count("skd", s_latest.AddDays(-2), 4),
            Count("ssb", s_latest.AddDays(-2), 140),
            Count("skd", s_latest.AddDays(-1), 4),
            Count("skd", s_latest, 5)
        );

        var result = await CreateService().GetPublishedApps(Environment, 6);

        Assert.Equal([144, 144, 145], result.History.Select(day => day.AppCount));
        Assert.Empty(result.History[0].NotCounted);
        Assert.Equal(["ssb"], result.History[1].NotCounted);
        Assert.Equal(["ssb"], result.History[2].NotCounted);
        var ssb = Assert.Single(result.ServiceOwners, owner => owner.Org == "ssb");
        Assert.Equal(140, ssb.AppCount);
        Assert.Equal(s_latest.AddDays(-2), ssb.CountedOn);
    }

    [Fact]
    public async Task GetPublishedApps_WhenACountIsTooOld_ShouldLeaveTheServiceOwnerOut()
    {
        var lastCountOfGone = s_latest.AddDays(-PlatformPublishedAppsService.CountValidDays - 1);
        SetupCounts(Count("gone", lastCountOfGone, 10), Count("skd", lastCountOfGone, 4), Count("skd", s_latest, 4));

        var result = await CreateService().GetPublishedApps(Environment, 6);

        Assert.Equal(14, result.History[0].AppCount);
        Assert.Equal(14, result.History[^2].AppCount);
        Assert.Equal(4, result.AppCount);
        Assert.Equal("skd", Assert.Single(result.ServiceOwners).Org);
    }

    [Fact]
    public async Task GetPublishedApps_WhenCountingStartedBeforeThePeriod_ShouldStartAtThePeriodWithCountsCarriedIn()
    {
        var requestedStart = s_latest.AddMonths(-1);
        SetupCounts(
            Count("skd", requestedStart.AddDays(-2), 3),
            Count("skd", requestedStart.AddDays(1), 4),
            Count("skd", s_latest, 6)
        );

        var result = await CreateService().GetPublishedApps(Environment, 1);

        _repository.Verify(r =>
            r.GetDailyCounts(
                Environment,
                requestedStart.AddDays(-PlatformPublishedAppsService.CountValidDays),
                It.IsAny<CancellationToken>()
            )
        );
        Assert.Equal(requestedStart.AddDays(-1), result.PeriodStart);
        Assert.True(result.CoversPeriod);
        Assert.Equal([3, 4], result.History.Take(2).Select(day => day.AppCount));
        Assert.Equal(3, Assert.Single(result.ServiceOwners).AppCountAtPeriodStart);
    }

    [Fact]
    public async Task GetPublishedApps_WhenAServiceOwnerIsNewInThePeriod_ShouldHaveNoCountAtThePeriodStart()
    {
        SetupCounts(Count("skd", s_latest.AddDays(-1), 4), Count("skd", s_latest, 4), Count("new", s_latest, 2));

        var result = await CreateService().GetPublishedApps(Environment, 6);

        Assert.Null(Assert.Single(result.ServiceOwners, owner => owner.Org == "new").AppCountAtPeriodStart);
    }

    [Fact]
    public async Task GetPublishedApps_WhenAServiceOwnerWithoutAppsWasNotCountedAtTheLatestCount_ShouldLeaveItOut()
    {
        SetupCounts(
            Count("left", s_latest.AddDays(-2), 3),
            Count("skd", s_latest.AddDays(-2), 4),
            Count("empty", s_latest.AddDays(-1), 0),
            Count("left", s_latest.AddDays(-1), 0, removed: 3),
            Count("skd", s_latest.AddDays(-1), 4),
            Count("empty", s_latest, 0),
            Count("skd", s_latest, 4)
        );

        var result = await CreateService().GetPublishedApps(Environment, 6);

        Assert.Equal(["empty", "skd"], result.ServiceOwners.Select(owner => owner.Org));
        Assert.Equal([7, 4, 4], result.History.Select(day => day.AppCount));
        Assert.Equal(3, result.History[1].RemovedCount);
        Assert.All(result.History, day => Assert.Empty(day.NotCounted));
    }

    private void SetupCounts(params PublishedAppsDailyCount[] counts)
    {
        _repository
            .Setup(r => r.GetLatestCountedOn(Environment, It.IsAny<CancellationToken>()))
            .ReturnsAsync(counts.Max(c => c.CountedOn));
        _repository
            .Setup(r => r.GetDailyCounts(Environment, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (string _, DateOnly from, CancellationToken _) =>
                    counts.Where(c => c.CountedOn >= from).OrderBy(c => c.CountedOn).ThenBy(c => c.Org).ToList()
            );
    }

    private static PublishedAppsDailyCount Count(string org, DateOnly day, int apps, int added = 0, int removed = 0) =>
        new()
        {
            Org = org,
            CountedOn = day,
            CountedAt = new DateTimeOffset(day, new TimeOnly(4, 0), TimeSpan.Zero),
            AppCount = apps,
            AddedCount = added,
            RemovedCount = removed,
        };

    private PlatformPublishedAppsService CreateService() => new(_repository.Object);
}
