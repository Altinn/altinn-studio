using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models.PublishedApps;
using Altinn.Studio.Designer.Scheduling;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;
using Altinn.Studio.Designer.TypedHttpClients.RuntimeGateway;
using Altinn.Studio.Designer.TypedHttpClients.RuntimeGateway.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Quartz;
using Xunit;
using ResourceRegistryOrg = Altinn.ResourceRegistry.Core.Models.Org;

namespace Designer.Tests.Scheduling;

public class PublishedAppsCountJobTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 3, 4, 0, 0, TimeSpan.Zero);

    private readonly Mock<IOrgService> _orgService = new();
    private readonly Mock<IEnvironmentsService> _environmentsService = new();
    private readonly Mock<IRuntimeGatewayClient> _runtimeGatewayClient = new();
    private readonly Mock<IPublishedAppsRepository> _repository = new();
    private readonly List<PublishedAppsSnapshot> _snapshots = [];

    public PublishedAppsCountJobTests()
    {
        _repository
            .Setup(r => r.Upsert(It.IsAny<PublishedAppsSnapshot>(), It.IsAny<CancellationToken>()))
            .Callback<PublishedAppsSnapshot, CancellationToken>((snapshot, _) => _snapshots.Add(snapshot))
            .Returns(Task.CompletedTask);
        _repository
            .Setup(r => r.GetServiceOwnersWithApps(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
    }

    [Fact]
    public async Task Execute_WhenAServiceOwnerIsNoLongerListedWithTheEnvironment_ShouldStoreItWithoutApps()
    {
        SetupOrgs("ttd");
        SetupEnvironments("ttd", "tt02", "production");
        SetupDeployments("ttd", "tt02", "app1");
        SetupDeployments("ttd", "production", "app1");
        SetupServiceOwnersWithApps("tt02", "gone", "ttd");

        await CreateJob().Execute(CreateContext());

        var removed = Assert.Single(_snapshots, s => s.Org == "gone");
        Assert.Equal("tt02", removed.Environment);
        Assert.Empty(removed.Apps);
        Assert.Equal(new DateOnly(2026, 12, 3), removed.CountedOn);
    }

    [Fact]
    public async Task Execute_WhenTheEnvironmentsOfAServiceOwnerCannotBeRead_ShouldKeepItsCount()
    {
        SetupOrgs("broken", "ttd");
        _environmentsService
            .Setup(s => s.GetOrganizationEnvironments("broken", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("cdn down"));
        SetupEnvironments("ttd", "tt02");
        SetupDeployments("ttd", "tt02", "app1");
        SetupServiceOwnersWithApps("tt02", "broken");

        await CreateJob().Execute(CreateContext());

        Assert.DoesNotContain(_snapshots, s => s.Org == "broken");
    }

    [Fact]
    public async Task Execute_WhenNoServiceOwnerIsListedWithAnEnvironment_ShouldKeepTheCountsOfIt()
    {
        SetupOrgs("ttd");
        SetupEnvironments("ttd", "tt02");
        SetupDeployments("ttd", "tt02", "app1");
        SetupServiceOwnersWithApps("production", "skd");

        await CreateJob().Execute(CreateContext());

        Assert.DoesNotContain(_snapshots, s => s.Environment == "production");
    }

    [Fact]
    public async Task Execute_ShouldStoreTheRunningAppsOfProductionAndTt02Only()
    {
        SetupOrgs("ttd");
        SetupEnvironments("ttd", "at22", "tt02", "production");
        SetupDeployments("ttd", "tt02", "app1", "app2");
        SetupDeployments("ttd", "production", "app1");

        await CreateJob().Execute(CreateContext());

        Assert.Equal(["tt02", "production"], _snapshots.Select(s => s.Environment));
        var tt02 = _snapshots[0];
        Assert.Equal("ttd", tt02.Org);
        Assert.Equal(new DateOnly(2026, 12, 3), tt02.CountedOn);
        Assert.Equal(s_now, tt02.CountedAt);
        Assert.Equal(["app1", "app2"], tt02.Apps);
        _runtimeGatewayClient.Verify(
            c => c.GetAppDeployments("ttd", AltinnEnvironment.FromName("at22"), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_WhenAnEnvironmentFails_ShouldStoreNothingForItAndCountTheRest()
    {
        SetupOrgs("broken", "ttd");
        SetupEnvironments("broken", "production");
        SetupEnvironments("ttd", "production");
        _runtimeGatewayClient
            .Setup(c =>
                c.GetAppDeployments("broken", AltinnEnvironment.FromName("production"), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new HttpRequestException("gateway down"));
        SetupDeployments("ttd", "production", "app1");

        await CreateJob().Execute(CreateContext());

        Assert.Equal("ttd", Assert.Single(_snapshots).Org);
    }

    [Fact]
    public async Task Execute_WhenEnvironmentsOfAnOrgCannotBeRead_ShouldCountTheOtherOrgs()
    {
        SetupOrgs("broken", "ttd");
        _environmentsService
            .Setup(s => s.GetOrganizationEnvironments("broken", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("cdn down"));
        SetupEnvironments("ttd", "tt02");
        SetupDeployments("ttd", "tt02", "app1");

        await CreateJob().Execute(CreateContext());

        Assert.Equal("ttd", Assert.Single(_snapshots).Org);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Execute_WhenNoAppsAreListedRightAfterAppsWereCounted_ShouldNotStoreTheEmptyList(int nightsAgo)
    {
        SetupOrgs("ttd");
        SetupEnvironments("ttd", "tt02");
        SetupDeployments("ttd", "tt02");
        SetupLatestCount("ttd", "tt02", appCount: 12, nightsAgo);

        await CreateJob().Execute(CreateContext());

        Assert.Empty(_snapshots);
    }

    [Fact]
    public async Task Execute_WhenNoAppsAreListedForSeveralNights_ShouldStoreZero()
    {
        SetupOrgs("ttd");
        SetupEnvironments("ttd", "tt02");
        SetupDeployments("ttd", "tt02");
        SetupLatestCount("ttd", "tt02", appCount: 12, PublishedAppsCountJobConstants.EmptyListConfirmNights);

        await CreateJob().Execute(CreateContext());

        Assert.Empty(Assert.Single(_snapshots).Apps);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public async Task Execute_WhenNoAppsAreListedAndNoneWereCountedBefore_ShouldStoreZero(int? latestAppCount)
    {
        SetupOrgs("ttd");
        SetupEnvironments("ttd", "tt02");
        SetupDeployments("ttd", "tt02");
        if (latestAppCount is not null)
        {
            SetupLatestCount("ttd", "tt02", latestAppCount.Value, nightsAgo: 1);
        }

        await CreateJob().Execute(CreateContext());

        Assert.Empty(Assert.Single(_snapshots).Apps);
    }

    [Fact]
    public async Task Execute_ShouldStoreTheEnvironmentUnderTheNameThePageReads()
    {
        SetupOrgs("ttd");
        SetupEnvironments("ttd", "TT02");
        SetupDeployments("ttd", "tt02", "app1");

        await CreateJob().Execute(CreateContext());

        Assert.Equal("tt02", Assert.Single(_snapshots).Environment);
    }

    [Fact]
    public async Task Execute_WhenACallTimesOut_ShouldCountTheRest()
    {
        SetupOrgs("slow", "ttd");
        SetupEnvironments("slow", "production");
        SetupEnvironments("ttd", "production");
        _runtimeGatewayClient
            .Setup(c =>
                c.GetAppDeployments("slow", AltinnEnvironment.FromName("production"), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new TaskCanceledException("The request timed out."));
        SetupDeployments("ttd", "production", "app1");

        await CreateJob().Execute(CreateContext());

        Assert.Equal("ttd", Assert.Single(_snapshots).Org);
    }

    [Fact]
    public async Task Execute_WhenTheHostStops_ShouldStopCounting()
    {
        using var hostStopping = new CancellationTokenSource();
        SetupOrgs("first", "second");
        SetupEnvironments("first", "production");
        SetupEnvironments("second", "production");
        _runtimeGatewayClient
            .Setup(c =>
                c.GetAppDeployments("first", AltinnEnvironment.FromName("production"), It.IsAny<CancellationToken>())
            )
            .Returns(
                async (string _, AltinnEnvironment _, CancellationToken cancellationToken) =>
                {
                    await hostStopping.CancelAsync();
                    cancellationToken.ThrowIfCancellationRequested();
                    return [];
                }
            );
        SetupDeployments("second", "production", "app1");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateJob().Execute(CreateContext(hostStopping.Token))
        );

        Assert.Empty(_snapshots);
    }

    [Fact]
    public async Task Execute_WhenTheOrgListCannotBeRead_ShouldFail()
    {
        _orgService
            .Setup(s => s.GetOrgList(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("cdn down"));

        await Assert.ThrowsAsync<HttpRequestException>(() => CreateJob().Execute(CreateContext()));
    }

    private PublishedAppsCountJob CreateJob()
    {
        return new PublishedAppsCountJob(
            _orgService.Object,
            _environmentsService.Object,
            _runtimeGatewayClient.Object,
            _repository.Object,
            new FakeTimeProvider(s_now),
            NullLogger<PublishedAppsCountJob>.Instance
        );
    }

    private static IJobExecutionContext CreateContext(CancellationToken cancellationToken = default)
    {
        var context = new Mock<IJobExecutionContext>();
        context.Setup(c => c.CancellationToken).Returns(cancellationToken);
        return context.Object;
    }

    private void SetupServiceOwnersWithApps(string environment, params string[] orgs)
    {
        _repository
            .Setup(r => r.GetServiceOwnersWithApps(environment, It.IsAny<CancellationToken>()))
            .ReturnsAsync(orgs);
    }

    private void SetupLatestCount(string org, string environment, int appCount, int nightsAgo)
    {
        var countedAt = s_now.AddDays(-nightsAgo);
        _repository
            .Setup(r => r.GetLatestCount(org, environment, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new PublishedAppsDailyCount
                {
                    Org = org,
                    CountedOn = DateOnly.FromDateTime(countedAt.UtcDateTime),
                    CountedAt = countedAt,
                    AppCount = appCount,
                    AddedCount = 0,
                    RemovedCount = 0,
                }
            );
    }

    private void SetupOrgs(params string[] orgs)
    {
        _orgService
            .Setup(s => s.GetOrgList(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OrgList { Orgs = orgs.ToDictionary(org => org, _ => new ResourceRegistryOrg()) });
    }

    private void SetupEnvironments(string org, params string[] environments)
    {
        _environmentsService
            .Setup(s => s.GetOrganizationEnvironments(org, It.IsAny<CancellationToken>()))
            .ReturnsAsync(environments.Select(name => new EnvironmentModel { Name = name }));
    }

    private void SetupDeployments(string org, string environment, params string[] apps)
    {
        _runtimeGatewayClient
            .Setup(c =>
                c.GetAppDeployments(org, AltinnEnvironment.FromName(environment), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(apps.Select(app => new AppDeployment(org, environment, app, "production", "1", "v1")));
    }
}
