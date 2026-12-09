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
    private readonly List<ITrigger> _scheduledTriggers = [];

    public PublishedAppsCountJobTests()
    {
        _repository
            .Setup(r => r.Upsert(It.IsAny<PublishedAppsSnapshot>(), It.IsAny<CancellationToken>()))
            .Callback<PublishedAppsSnapshot, CancellationToken>((snapshot, _) => _snapshots.Add(snapshot))
            .Returns(Task.CompletedTask);
        _repository
            .Setup(r => r.GetServiceOwnersWithApps(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _repository
            .Setup(r =>
                r.GetCountedServiceOwners(It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync([]);
    }

    [Fact]
    public async Task Execute_WhenAServiceOwnerIsNoLongerListedWithTheEnvironment_ShouldStoreItWithoutApps()
    {
        SetupOrgs("skd");
        SetupEnvironments("skd", "tt02", "production");
        SetupDeployments("skd", "tt02", "app1");
        SetupDeployments("skd", "production", "app1");
        SetupServiceOwnersWithApps("tt02", "gone", "skd");

        await CreateJob().Execute(CreateContext());

        var removed = Assert.Single(_snapshots, s => s.Org == "gone");
        Assert.Equal("tt02", removed.Environment);
        Assert.Empty(removed.Apps);
        Assert.Equal(new DateOnly(2026, 12, 3), removed.CountedOn);
    }

    [Fact]
    public async Task Execute_WhenTheEnvironmentsOfAServiceOwnerCannotBeRead_ShouldKeepItsCount()
    {
        SetupOrgs("broken", "skd");
        _environmentsService
            .Setup(s => s.GetOrganizationEnvironments("broken", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("cdn down"));
        SetupEnvironments("skd", "tt02");
        SetupDeployments("skd", "tt02", "app1");
        SetupServiceOwnersWithApps("tt02", "broken");

        await CreateJob().Execute(CreateContext());

        Assert.DoesNotContain(_snapshots, s => s.Org == "broken");
    }

    [Fact]
    public async Task Execute_WhenNoServiceOwnerIsListedWithAnEnvironment_ShouldKeepTheCountsOfIt()
    {
        SetupOrgs("skd");
        SetupEnvironments("skd", "tt02");
        SetupDeployments("skd", "tt02", "app1");
        SetupServiceOwnersWithApps("production", "skd");

        await CreateJob().Execute(CreateContext());

        Assert.DoesNotContain(_snapshots, s => s.Environment == "production");
    }

    [Fact]
    public async Task Execute_ShouldStoreTheRunningAppsOfProductionAndTt02Only()
    {
        SetupOrgs("skd");
        SetupEnvironments("skd", "at22", "tt02", "production");
        SetupDeployments("skd", "tt02", "app1", "app2");
        SetupDeployments("skd", "production", "app1");

        await CreateJob().Execute(CreateContext());

        Assert.Equal(["tt02", "production"], _snapshots.Select(s => s.Environment));
        var tt02 = _snapshots[0];
        Assert.Equal("skd", tt02.Org);
        Assert.Equal(new DateOnly(2026, 12, 3), tt02.CountedOn);
        Assert.Equal(s_now, tt02.CountedAt);
        Assert.Equal(["app1", "app2"], tt02.Apps);
        _runtimeGatewayClient.Verify(
            c => c.GetAppDeployments("skd", AltinnEnvironment.FromName("at22"), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_WhenAnEnvironmentFails_ShouldStoreNothingForItAndCountTheRest()
    {
        SetupOrgs("broken", "skd");
        SetupEnvironments("broken", "production");
        SetupEnvironments("skd", "production");
        _runtimeGatewayClient
            .Setup(c =>
                c.GetAppDeployments("broken", AltinnEnvironment.FromName("production"), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new HttpRequestException("gateway down"));
        SetupDeployments("skd", "production", "app1");

        await CreateJob().Execute(CreateContext());

        Assert.Equal("skd", Assert.Single(_snapshots).Org);
    }

    [Fact]
    public async Task Execute_WhenEnvironmentsOfAnOrgCannotBeRead_ShouldCountTheOtherOrgs()
    {
        SetupOrgs("broken", "skd");
        _environmentsService
            .Setup(s => s.GetOrganizationEnvironments("broken", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("cdn down"));
        SetupEnvironments("skd", "tt02");
        SetupDeployments("skd", "tt02", "app1");

        await CreateJob().Execute(CreateContext());

        Assert.Equal("skd", Assert.Single(_snapshots).Org);
    }

    [Fact]
    public async Task Execute_WhenNoAppsAreListed_ShouldStoreZero()
    {
        SetupOrgs("skd");
        SetupEnvironments("skd", "tt02");
        SetupDeployments("skd", "tt02");

        await CreateJob().Execute(CreateContext());

        Assert.Empty(Assert.Single(_snapshots).Apps);
    }

    [Fact]
    public async Task Execute_ShouldRemoveCountsOlderThanThreeYearsAndAppNamesOlderThanThirtyDays()
    {
        SetupOrgs("skd");
        SetupEnvironments("skd", "tt02");
        SetupDeployments("skd", "tt02", "app1");

        await CreateJob().Execute(CreateContext());

        _repository.Verify(r =>
            r.RemoveOldData(new DateOnly(2023, 12, 3), new DateOnly(2026, 11, 3), It.IsAny<CancellationToken>())
        );
    }

    [Fact]
    public async Task Execute_WhenOldCountsCannotBeRemoved_ShouldNotFailOrRunAgain()
    {
        SetupOrgs("skd");
        SetupEnvironments("skd", "tt02");
        SetupDeployments("skd", "tt02", "app1");
        _repository
            .Setup(r => r.RemoveOldData(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database busy"));

        await CreateJob().Execute(CreateContext());

        Assert.Single(_snapshots);
        Assert.Empty(_scheduledTriggers);
    }

    [Fact]
    public async Task Execute_ShouldLeaveOutTheTestDepartment()
    {
        SetupOrgs("skd", "ttd");
        SetupEnvironments("skd", "tt02");
        SetupEnvironments("ttd", "tt02");
        SetupDeployments("skd", "tt02", "app1");
        SetupDeployments("ttd", "tt02", "test-app");

        await CreateJob().Execute(CreateContext());

        Assert.Equal("skd", Assert.Single(_snapshots).Org);
    }

    [Fact]
    public async Task Execute_WhenEverythingIsCounted_ShouldNotScheduleANewAttempt()
    {
        SetupOrgs("skd");
        SetupEnvironments("skd", "tt02");
        SetupDeployments("skd", "tt02", "app1");

        await CreateJob().Execute(CreateContext());

        Assert.Empty(_scheduledTriggers);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(3, 180)]
    public async Task Execute_WhenAnEnvironmentFails_ShouldScheduleANewAttemptWithAGrowingWait(
        int attempt,
        int expectedMinutes
    )
    {
        SetupOrgs("broken");
        SetupEnvironments("broken", "production");
        SetupFailingDeployments("broken", "production");

        await CreateJob().Execute(CreateContext(attempt: attempt));

        var trigger = Assert.Single(_scheduledTriggers);
        Assert.Equal(PublishedAppsCountJobConstants.JobKey, trigger.JobKey);
        Assert.Equal(s_now.AddMinutes(expectedMinutes), trigger.StartTimeUtc);
        Assert.Equal(attempt + 1, trigger.JobDataMap.GetInt(PublishedAppsCountJobConstants.JobDataAttemptKey));
    }

    [Fact]
    public async Task Execute_WhenTheLastAttemptFails_ShouldLeaveItToTheNextNight()
    {
        SetupOrgs("broken");
        SetupEnvironments("broken", "production");
        SetupFailingDeployments("broken", "production");

        await CreateJob().Execute(CreateContext(attempt: PublishedAppsCountJobConstants.RetryDelays.Count));

        Assert.Empty(_scheduledTriggers);
    }

    [Fact]
    public async Task Execute_WhenTheOrgListCannotBeRead_ShouldScheduleANewAttempt()
    {
        _orgService
            .Setup(s => s.GetOrgList(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("cdn down"));

        await Assert.ThrowsAsync<HttpRequestException>(() => CreateJob().Execute(CreateContext()));

        Assert.Single(_scheduledTriggers);
    }

    [Fact]
    public async Task Execute_OnANewAttempt_ShouldOnlyCountWhatIsNotCountedToday()
    {
        SetupOrgs("nav", "skd");
        SetupEnvironments("nav", "production");
        SetupEnvironments("skd", "production");
        SetupDeployments("nav", "production", "app1");
        SetupDeployments("skd", "production", "app1");
        _repository
            .Setup(r =>
                r.GetCountedServiceOwners("production", new DateOnly(2026, 12, 3), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(["nav"]);

        await CreateJob().Execute(CreateContext(attempt: 1));

        Assert.Equal("skd", Assert.Single(_snapshots).Org);
        _runtimeGatewayClient.Verify(
            c => c.GetAppDeployments("nav", It.IsAny<AltinnEnvironment>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_ShouldStoreTheEnvironmentUnderTheNameThePageReads()
    {
        SetupOrgs("skd");
        SetupEnvironments("skd", "TT02");
        SetupDeployments("skd", "tt02", "app1");

        await CreateJob().Execute(CreateContext());

        Assert.Equal("tt02", Assert.Single(_snapshots).Environment);
    }

    [Fact]
    public async Task Execute_WhenACallTimesOut_ShouldCountTheRest()
    {
        SetupOrgs("slow", "skd");
        SetupEnvironments("slow", "production");
        SetupEnvironments("skd", "production");
        _runtimeGatewayClient
            .Setup(c =>
                c.GetAppDeployments("slow", AltinnEnvironment.FromName("production"), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new TaskCanceledException("The request timed out."));
        SetupDeployments("skd", "production", "app1");

        await CreateJob().Execute(CreateContext());

        Assert.Equal("skd", Assert.Single(_snapshots).Org);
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

    private IJobExecutionContext CreateContext(CancellationToken cancellationToken = default, int attempt = 0)
    {
        var scheduler = new Mock<IScheduler>();
        scheduler
            .Setup(s => s.ScheduleJob(It.IsAny<ITrigger>(), It.IsAny<CancellationToken>()))
            .Callback<ITrigger, CancellationToken>((trigger, _) => _scheduledTriggers.Add(trigger))
            .ReturnsAsync(s_now);
        var jobData = new JobDataMap();
        if (attempt > 0)
        {
            jobData[PublishedAppsCountJobConstants.JobDataAttemptKey] = attempt;
        }

        var context = new Mock<IJobExecutionContext>();
        context.Setup(c => c.CancellationToken).Returns(cancellationToken);
        context.Setup(c => c.MergedJobDataMap).Returns(jobData);
        context.Setup(c => c.Scheduler).Returns(scheduler.Object);
        return context.Object;
    }

    private void SetupFailingDeployments(string org, string environment)
    {
        _runtimeGatewayClient
            .Setup(c =>
                c.GetAppDeployments(org, AltinnEnvironment.FromName(environment), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new HttpRequestException("gateway down"));
    }

    private void SetupServiceOwnersWithApps(string environment, params string[] orgs)
    {
        _repository
            .Setup(r => r.GetServiceOwnersWithApps(environment, It.IsAny<CancellationToken>()))
            .ReturnsAsync(orgs);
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
