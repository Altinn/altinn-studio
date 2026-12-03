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
            .Setup(r => r.UpsertAsync(It.IsAny<PublishedAppsSnapshot>(), It.IsAny<CancellationToken>()))
            .Callback<PublishedAppsSnapshot, CancellationToken>((snapshot, _) => _snapshots.Add(snapshot))
            .Returns(Task.CompletedTask);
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

    [Fact]
    public async Task Execute_WhenNoAppsAreListedButAppsWereCountedBefore_ShouldNotStoreTheEmptyList()
    {
        SetupOrgs("ttd");
        SetupEnvironments("ttd", "tt02");
        SetupDeployments("ttd", "tt02");
        _repository.Setup(r => r.GetLatestAppCountAsync("ttd", "tt02", It.IsAny<CancellationToken>())).ReturnsAsync(12);

        await CreateJob().Execute(CreateContext());

        Assert.Empty(_snapshots);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public async Task Execute_WhenNoAppsAreListedAndNoneWereCountedBefore_ShouldStoreZero(int? latestAppCount)
    {
        SetupOrgs("ttd");
        SetupEnvironments("ttd", "tt02");
        SetupDeployments("ttd", "tt02");
        _repository
            .Setup(r => r.GetLatestAppCountAsync("ttd", "tt02", It.IsAny<CancellationToken>()))
            .ReturnsAsync(latestAppCount);

        await CreateJob().Execute(CreateContext());

        Assert.Empty(Assert.Single(_snapshots).Apps);
    }

    private PublishedAppsCountJob CreateJob()
    {
        return new PublishedAppsCountJob(
            _orgService.Object,
            _environmentsService.Object,
            _runtimeGatewayClient.Object,
            _repository.Object,
            new FakeTimeProvider(s_now)
        );
    }

    private static IJobExecutionContext CreateContext()
    {
        var context = new Mock<IJobExecutionContext>();
        context.Setup(c => c.CancellationToken).Returns(CancellationToken.None);
        context.Setup(c => c.MergedJobDataMap).Returns(new JobDataMap());
        return context.Object;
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
