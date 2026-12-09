using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Repository.Models.PublishedApps;
using Designer.Tests.Fixtures;
using Designer.Tests.Utils;
using Microsoft.EntityFrameworkCore;
using Xunit;
using PublishedAppsRepositoryImplementation = Altinn.Studio.Designer.Repository.ORMImplementation.PublishedAppsRepository;

namespace Designer.Tests.DbIntegrationTests.PublishedAppsRepository;

public class PublishedAppsRepositoryIntegrationTests : DbIntegrationTestsBase
{
    private static readonly DateOnly s_firstDay = new(2026, 12, 1);

    // The environment is unique per test, since counts are read for a whole environment.
    private readonly string _environment = TestDataHelper.GenerateTestRepoName();
    private readonly string _org = TestDataHelper.GenerateTestRepoName();

    public PublishedAppsRepositoryIntegrationTests(DesignerDbFixture dbFixture)
        : base(dbFixture) { }

    [Fact]
    public async Task Upsert_FirstCountInTheEnvironment_ShouldStoreTheAppsWithoutCountingThemAsAdded()
    {
        await Upsert(s_firstDay, "app1", "app2");

        var count = Assert.Single(await GetCounts());
        Assert.Equal(_org, count.Org);
        Assert.Equal(s_firstDay, count.CountedOn);
        Assert.Equal(CountedAt(s_firstDay), count.CountedAt);
        Assert.Equal(2, count.AppCount);
        Assert.Equal(0, count.AddedCount);
        Assert.Equal(0, count.RemovedCount);
    }

    [Fact]
    public async Task Upsert_LaterCount_ShouldCountAppsThatAreNewOrGoneSinceThePreviousCount()
    {
        await Upsert(s_firstDay, "kept", "removed1", "removed2");

        // A missed night in between: the changes belong to the day they were seen.
        await Upsert(s_firstDay.AddDays(2), "kept", "added");

        var count = (await GetCounts())[1];
        Assert.Equal(s_firstDay.AddDays(2), count.CountedOn);
        Assert.Equal(2, count.AppCount);
        Assert.Equal(1, count.AddedCount);
        Assert.Equal(2, count.RemovedCount);
    }

    [Fact]
    public async Task Upsert_AllAppsGoneAndBackAgain_ShouldCountEveryAppAsRemovedAndThenAdded()
    {
        await Upsert(s_firstDay, "app1", "app2");
        await Upsert(s_firstDay.AddDays(1));
        await Upsert(s_firstDay.AddDays(2), "app1", "app2");

        var counts = await GetCounts();
        Assert.Equal([2, 0, 2], counts.Select(c => c.AppCount));
        Assert.Equal([0, 0, 2], counts.Select(c => c.AddedCount));
        Assert.Equal([0, 2, 0], counts.Select(c => c.RemovedCount));
    }

    [Fact]
    public async Task Upsert_SameDayAgain_ShouldReplaceTheCountAndCompareWithTheDayBefore()
    {
        await Upsert(s_firstDay, "app1");
        await Upsert(s_firstDay.AddDays(1), "app1", "app2");

        await Upsert(s_firstDay.AddDays(1), "app1", "app2", "app3");

        var counts = await GetCounts();
        Assert.Equal(2, counts.Count);
        Assert.Equal(3, counts[1].AppCount);
        Assert.Equal(2, counts[1].AddedCount);
    }

    [Fact]
    public async Task Upsert_FirstCountOfAServiceOwnerInACountedEnvironment_ShouldCountItsAppsAsAdded()
    {
        var repository = CreateRepository();
        await repository.Upsert(Snapshot(TestDataHelper.GenerateTestRepoName(), _environment, s_firstDay, "other"));

        await Upsert(s_firstDay.AddDays(1), "app1", "app2");

        var count = Assert.Single(await GetCounts(), c => c.Org == _org);
        Assert.Equal(2, count.AddedCount);
        Assert.Equal(0, count.RemovedCount);
    }

    [Fact]
    public async Task Upsert_ServiceOwnersCountedOnTheFirstDayOfTheEnvironment_ShouldCountNoAppsAsAdded()
    {
        var repository = CreateRepository();
        await repository.Upsert(Snapshot(TestDataHelper.GenerateTestRepoName(), _environment, s_firstDay, "other"));
        await repository.Upsert(Snapshot(_org, TestDataHelper.GenerateTestRepoName(), s_firstDay.AddDays(-1), "x"));

        await Upsert(s_firstDay, "app1", "app2");

        var count = Assert.Single(await GetCounts(), c => c.Org == _org);
        Assert.Equal(0, count.AddedCount);
    }

    [Fact]
    public async Task Upsert_ShouldOnlyCompareWithTheSameOrg()
    {
        var repository = CreateRepository();
        await repository.Upsert(Snapshot(TestDataHelper.GenerateTestRepoName(), _environment, s_firstDay, "app1"));
        await Upsert(s_firstDay, "app1");

        await Upsert(s_firstDay.AddDays(1), "app1");

        var count = Assert.Single(await GetCounts(), c => c.Org == _org && c.CountedOn == s_firstDay.AddDays(1));
        Assert.Equal(0, count.AddedCount);
        Assert.Equal(0, count.RemovedCount);
    }

    [Fact]
    public async Task GetDailyCounts_ShouldReturnCountsFromTheDayAndOnwardsOldestFirst()
    {
        await Upsert(s_firstDay, "app1");
        await Upsert(s_firstDay.AddDays(1), "app1");
        await Upsert(s_firstDay.AddDays(2), "app1");

        var counts = await CreateRepository().GetDailyCounts(_environment, s_firstDay.AddDays(1));

        Assert.Equal([s_firstDay.AddDays(1), s_firstDay.AddDays(2)], counts.Select(c => c.CountedOn));
    }

    [Fact]
    public async Task GetLatestCountedOn_ShouldReturnTheLatestDayOfTheEnvironmentOrNull()
    {
        var repository = CreateRepository();
        Assert.Null(await repository.GetLatestCountedOn(_environment));

        await Upsert(s_firstDay, "app1");
        await Upsert(s_firstDay.AddDays(3), "app1");

        Assert.Equal(s_firstDay.AddDays(3), await repository.GetLatestCountedOn(_environment));
    }

    [Fact]
    public async Task GetServiceOwnersWithApps_ShouldReturnTheOrgsWhoseLatestCountInTheEnvironmentHasApps()
    {
        var repository = CreateRepository();
        var emptied = $"{_org}-emptied";
        await Upsert(s_firstDay, "app1");
        await Upsert(s_firstDay.AddDays(1), "app1", "app2");
        await repository.Upsert(Snapshot(emptied, _environment, s_firstDay, "app1"));
        await repository.Upsert(Snapshot(emptied, _environment, s_firstDay.AddDays(1)));
        await repository.Upsert(Snapshot($"{_org}-elsewhere", $"{_environment}-other", s_firstDay, "app1"));

        Assert.Equal([_org], await repository.GetServiceOwnersWithApps(_environment));
    }

    [Fact]
    public async Task RemoveOldData_ShouldDeleteOldCountsAndEmptyOldAppNamesButKeepTheLatestNames()
    {
        var repository = CreateRepository();
        var quiet = $"{_org}-quiet";
        await Upsert(s_firstDay, "app1");
        await Upsert(s_firstDay.AddDays(1), "app1", "app2");
        await Upsert(s_firstDay.AddDays(2), "app1", "app2");
        await repository.Upsert(Snapshot(quiet, _environment, s_firstDay.AddDays(1), "app1"));

        await repository.RemoveOldData(countsBefore: s_firstDay.AddDays(1), appNamesBefore: s_firstDay.AddDays(2));

        var rows = await DbFixture
            .DbContext.PublishedAppsCounts.AsNoTracking()
            .Where(c => c.Environment == _environment)
            .OrderBy(c => c.Org)
            .ThenBy(c => c.CountedOn)
            .ToListAsync();
        Assert.Equal(
            [(_org, s_firstDay.AddDays(1)), (_org, s_firstDay.AddDays(2)), (quiet, s_firstDay.AddDays(1))],
            rows.Select(row => (row.Org, row.CountedOn))
        );
        Assert.Empty(rows[0].Apps);
        Assert.Equal(2, rows[0].AppCount);
        Assert.Equal(["app1", "app2"], rows[1].Apps);
        // The only count of a service owner keeps its names, whatever its age.
        Assert.Equal(["app1"], rows[2].Apps);
    }

    [Fact]
    public async Task GetCountedServiceOwners_ShouldReturnTheOrgsCountedInTheEnvironmentOnTheDay()
    {
        var repository = CreateRepository();
        await Upsert(s_firstDay, "app1");
        await repository.Upsert(Snapshot($"{_org}-earlier", _environment, s_firstDay.AddDays(-1), "app1"));
        await repository.Upsert(Snapshot($"{_org}-elsewhere", $"{_environment}-other", s_firstDay, "app1"));

        Assert.Equal([_org], await repository.GetCountedServiceOwners(_environment, s_firstDay));
    }

    [Fact]
    public async Task Upsert_ShouldStoreTheAppNamesForTheNextComparison()
    {
        await Upsert(s_firstDay, "b-app", "a-app", "a-app");

        var row = await DbFixture
            .DbContext.PublishedAppsCounts.AsNoTracking()
            .SingleAsync(c => c.Org == _org && c.Environment == _environment);
        Assert.Equal(["a-app", "b-app"], row.Apps);
        Assert.Equal(2, row.AppCount);
    }

    private Task Upsert(DateOnly day, params string[] apps) =>
        CreateRepository().Upsert(Snapshot(_org, _environment, day, apps));

    private async Task<IReadOnlyList<PublishedAppsDailyCount>> GetCounts() =>
        await CreateRepository().GetDailyCounts(_environment, s_firstDay);

    private static PublishedAppsSnapshot Snapshot(string org, string environment, DateOnly day, params string[] apps) =>
        new()
        {
            Org = org,
            Environment = environment,
            CountedOn = day,
            CountedAt = CountedAt(day),
            Apps = apps,
        };

    private static DateTimeOffset CountedAt(DateOnly day) => new(day, new TimeOnly(4, 0), TimeSpan.Zero);

    private PublishedAppsRepositoryImplementation CreateRepository() => new(DbFixture.DbContext);
}
