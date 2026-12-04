using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Infrastructure.Maskinporten;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Scheduling;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Telemetry;
using Designer.Tests.Controllers.ApiTests;
using Designer.Tests.Controllers.ControlPlaneController.Base;
using Designer.Tests.DbIntegrationTests;
using Designer.Tests.Fixtures;
using Designer.Tests.Telemetry;
using Designer.Tests.Utils;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Quartz;
using Xunit;

namespace Designer.Tests.Controllers.DeploymentWebhooksController;

public class ReceiveDeployEventTests
    : DbDesignerEndpointsTestsBase<ReceiveDeployEventTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private const string MaskinportenTestScheme = "MaskinportenTest";
    private const string RequiredScope = "altinn:studio/designer";

    private static string WebhookUrl(string org, string app) =>
        $"/designer/api/v1/{org}/{app}/deployments/webhooks/events";

    public ReceiveDeployEventTests(WebApplicationFactory<Program> factory, DesignerDbFixture designerDbFixture)
        : base(factory, designerDbFixture)
    {
        JsonConfigOverrides.Add(
            $$"""
            {
                "FeatureManagement": {
                    "{{StudioFeatureFlags.Maskinporten}}": true
                },
                "Maskinporten": {
                    "MetadataAddresses": ["http://localhost/.well-known/oauth-authorization-server"],
                    "RequiredScope": "{{RequiredScope}}"
                }
            }
            """
        );
    }

    private HttpClient CreateClientWithMaskinportenAuth(
        bool shouldAuthenticate,
        string scope = null,
        AppDeployMetrics metrics = null,
        INotificationService notifications = null,
        IScheduler scheduler = null
    )
    {
        string configPath = GetConfigPath();
        IConfiguration configuration = new ConfigurationBuilder()
            .AddJsonFile(configPath, false, false)
            .AddJsonStream(GenerateJsonOverrideConfig())
            .AddEnvironmentVariables()
            .Build();

        return CreateTestClient(
            builder =>
            {
                builder.UseConfiguration(configuration);
                builder.ConfigureAppConfiguration(
                    (_, conf) =>
                    {
                        conf.AddJsonFile(configPath);
                        conf.AddJsonStream(GenerateJsonOverrideConfig());
                    }
                );
                builder.ConfigureTestServices(ConfigureTestServices);
                builder.ConfigureTestServices(services =>
                {
                    if (metrics is not null)
                    {
                        services.Replace(ServiceDescriptor.Singleton(metrics));
                    }

                    if (notifications is not null)
                    {
                        services.Replace(ServiceDescriptor.Singleton(notifications));
                    }

                    if (scheduler is not null)
                    {
                        var schedulerFactory = new Mock<ISchedulerFactory>();
                        schedulerFactory
                            .Setup(f => f.GetScheduler(It.IsAny<CancellationToken>()))
                            .ReturnsAsync(scheduler);
                        services.Replace(ServiceDescriptor.Singleton(schedulerFactory.Object));
                    }

                    // Remove the IssuerSchemeCacheInitializer to avoid HTTP calls during test startup
                    ServiceDescriptor initializerDescriptor = services.FirstOrDefault(d =>
                        d.ImplementationType == typeof(IssuerSchemeCacheInitializer)
                    );
                    if (initializerDescriptor is not null)
                    {
                        services.Remove(initializerDescriptor);
                    }

                    services
                        .AddAuthentication(MaskinportenTestScheme)
                        .AddScheme<MaskinportenTestAuthOptions, MaskinportenTestAuthHandler>(
                            MaskinportenTestScheme,
                            options =>
                            {
                                options.ShouldAuthenticate = shouldAuthenticate;
                                options.Scope = scope;
                                options.TimeProvider = TimeProvider.System;
                            }
                        );

                    services
                        .AddAuthorizationBuilder()
                        .AddPolicy(
                            MaskinportenConstants.AuthorizationPolicy,
                            policy =>
                            {
                                policy.AddAuthenticationSchemes(MaskinportenTestScheme);
                                policy.RequireAuthenticatedUser();
                                policy.RequireAssertion(context =>
                                {
                                    var scopeClaim = context.User.FindFirst(MaskinportenConstants.ScopeClaimType);
                                    if (scopeClaim is null)
                                    {
                                        return false;
                                    }

                                    string[] scopes = scopeClaim.Value.Split(
                                        ' ',
                                        StringSplitOptions.RemoveEmptyEntries
                                    );
                                    return scopes.Contains(RequiredScope);
                                });
                            }
                        );
                });
            },
            new CookieContainerHandler()
        );
    }

    [Theory]
    [InlineData("ttd", "at22", "InstallSucceeded", "Install succeeded")]
    [InlineData("ttd", "at22", "InstallFailed", "Install failed")]
    [InlineData("ttd", "at22", "UpgradeSucceeded", "Upgrade succeeded")]
    [InlineData("ttd", "at22", "UpgradeFailed", "Upgrade failed")]
    [InlineData("ttd", "at22", "PipelineScheduled", "Pipeline scheduled")]
    [InlineData("ttd", "at22", "PipelineSucceeded", "Pipeline succeeded")]
    [InlineData("ttd", "at22", "PipelineFailed", "Pipeline failed")]
    public async Task ReceiveDeployEvent_ForDeployment_ShouldCreateEvent(
        string org,
        string envName,
        string eventType,
        string message
    )
    {
        // Arrange
        string app = TestDataHelper.GenerateTestRepoName();
        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(
            org,
            app,
            envName: envName,
            deploymentType: DeploymentType.Deploy
        );
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);

        var request = new DeployEventRequest
        {
            BuildId = deploymentEntity.Build.Id,
            EventType = eventType,
            Message = message,
            Timestamp = DateTimeOffset.UtcNow,
            Environment = envName,
        };

        using var client = CreateClientWithMaskinportenAuth(shouldAuthenticate: true, scope: RequiredScope);
        using var httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, WebhookUrl(org, app))
        {
            Content = JsonContent.Create(request),
        };

        // Act
        using var response = await client.SendAsync(httpRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var events = await DesignerDbFixture
            .DbContext.DeployEvents.AsNoTracking()
            .Where(e => e.Deployment.Buildid == deploymentEntity.Build.Id)
            .ToListAsync();

        Assert.Single(events);
        Assert.Equal(eventType, events[0].EventType);
        Assert.Equal(message, events[0].Message);
    }

    [Theory]
    [InlineData("ttd", "at22", "UninstallSucceeded", "Uninstall succeeded")]
    [InlineData("ttd", "at22", "UninstallFailed", "Uninstall failed")]
    public async Task ReceiveDeployEvent_ForDecommission_ShouldCreateEvent(
        string org,
        string envName,
        string eventType,
        string message
    )
    {
        // Arrange
        string app = TestDataHelper.GenerateTestRepoName();
        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(
            org,
            app,
            envName: envName,
            deploymentType: DeploymentType.Decommission
        );
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);

        var request = new DeployEventRequest
        {
            BuildId = null, // BuildId is not required for uninstall events
            EventType = eventType,
            Message = message,
            Timestamp = DateTimeOffset.UtcNow,
            Environment = envName,
        };

        using var client = CreateClientWithMaskinportenAuth(shouldAuthenticate: true, scope: RequiredScope);
        using var httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, WebhookUrl(org, app))
        {
            Content = JsonContent.Create(request),
        };

        // Act
        using var response = await client.SendAsync(httpRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var events = await DesignerDbFixture
            .DbContext.DeployEvents.AsNoTracking()
            .Where(e => e.Deployment.Buildid == deploymentEntity.Build.Id)
            .ToListAsync();

        Assert.Single(events);
        Assert.Equal(eventType, events[0].EventType);
        Assert.Equal(message, events[0].Message);
    }

    [Theory]
    [InlineData("InstallSucceeded", DeploymentType.Deploy, "deploy", "install_succeeded", null)]
    [InlineData("UpgradeFailed", DeploymentType.Deploy, "deploy", "upgrade_failed", "upgrade_failed")]
    [InlineData("UninstallSucceeded", DeploymentType.Decommission, "undeploy", "uninstall_succeeded", null)]
    public async Task ReceiveDeployEvent_WithFluxResult_RecordsHowTheDeployEnded(
        string eventType,
        DeploymentType deploymentType,
        string expectedPipelineType,
        string expectedResult,
        string expectedErrorType
    )
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();
        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(
            org,
            app,
            envName: "at22",
            deploymentType: deploymentType
        );
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);
        using var metrics = new AppDeployMetricsRecorder();
        using var client = CreateClientWithMaskinportenAuth(
            shouldAuthenticate: true,
            scope: RequiredScope,
            metrics: metrics.Metrics
        );
        var request = new DeployEventRequest
        {
            BuildId = deploymentType == DeploymentType.Deploy ? deploymentEntity.Build.Id : null,
            EventType = eventType,
            Message = eventType,
            Timestamp = new DateTimeOffset(deploymentEntity.Created).AddMinutes(9),
            Environment = "at22",
        };

        var pipelineSucceeded = new DeployEventRequest
        {
            BuildId = deploymentEntity.Build.Id,
            EventType = "PipelineSucceeded",
            Message = "Pipeline succeeded",
            Timestamp = new DateTimeOffset(deploymentEntity.Created).AddMinutes(6),
            Environment = "at22",
        };
        using var pipelineResponse = await client.PostAsync(
            WebhookUrl(org, app),
            JsonContent.Create(pipelineSucceeded)
        );
        Assert.Equal(HttpStatusCode.OK, pipelineResponse.StatusCode);

        // Act
        using var response = await client.PostAsync(WebhookUrl(org, app), JsonContent.Create(request));
        using var repeated = await client.PostAsync(WebhookUrl(org, app), JsonContent.Create(request));

        // Assert
        // The repeated event is ignored: 200 for a deploy, and 404 for an undeploy, which is no longer pending.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            deploymentType == DeploymentType.Deploy ? HttpStatusCode.OK : HttpStatusCode.NotFound,
            repeated.StatusCode
        );
        RecordedAppDeployMeasurement deploy = Assert.Single(metrics.Measurements(AppDeployMetrics.DurationMetricName));
        Assert.InRange(deploy.Value, 539.99, 540.01);
        Assert.Equal(expectedPipelineType, deploy.Tags["altinn.designer.app_deploy.pipeline.type"]);
        Assert.Equal("at22", deploy.Tags["altinn.environment"]);
        Assert.Equal("ttd", deploy.Tags["altinn.service_owner"]);
        Assert.Equal(expectedResult, deploy.Tags["altinn.designer.app_deploy.result"]);
        Assert.Equal(expectedErrorType, deploy.Tags.GetValueOrDefault("error.type"));

        RecordedAppDeployMeasurement flux = Assert.Single(
            metrics.Measurements(AppDeployMetrics.FluxDurationMetricName)
        );
        Assert.InRange(flux.Value, 179.99, 180.01);
        Assert.Equal(expectedResult, flux.Tags["altinn.designer.app_deploy.result"]);
        Assert.Equal("ttd", flux.Tags["altinn.service_owner"]);
    }

    [Fact]
    public async Task ReceiveDeployEvent_WithFluxResultAfterAFailedPipeline_KeepsThePipelineResult()
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();
        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(org, app, envName: "at22");
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);
        using var metrics = new AppDeployMetricsRecorder();
        using var client = CreateClientWithMaskinportenAuth(
            shouldAuthenticate: true,
            scope: RequiredScope,
            metrics: metrics.Metrics
        );
        DeployEventRequest Event(string eventType) =>
            new()
            {
                BuildId = deploymentEntity.Build.Id,
                EventType = eventType,
                Message = eventType,
                Timestamp = DateTimeOffset.UtcNow,
                Environment = "at22",
            };

        // Act
        using var pipelineFailed = await client.PostAsync(
            WebhookUrl(org, app),
            JsonContent.Create(Event("PipelineFailed"))
        );
        using var installSucceeded = await client.PostAsync(
            WebhookUrl(org, app),
            JsonContent.Create(Event("InstallSucceeded"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, pipelineFailed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, installSucceeded.StatusCode);
        Assert.Empty(metrics.Measurements(AppDeployMetrics.DurationMetricName));
    }

    [Fact]
    public async Task ReceiveDeployEvent_WithFluxResultBeforeThePipelineSucceeded_RecordsNoFluxDuration()
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();
        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(org, app, envName: "at22");
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);
        using var metrics = new AppDeployMetricsRecorder();
        using var client = CreateClientWithMaskinportenAuth(
            shouldAuthenticate: true,
            scope: RequiredScope,
            metrics: metrics.Metrics
        );
        DateTimeOffset created = new(deploymentEntity.Created);
        DeployEventRequest Event(string eventType, int minutes) =>
            new()
            {
                BuildId = deploymentEntity.Build.Id,
                EventType = eventType,
                Message = eventType,
                Timestamp = created.AddMinutes(minutes),
                Environment = "at22",
            };

        // Act: Flux reconciled on its own at 7 minutes, before Designer saw the pipeline succeed at 8.
        using var pipelineSucceeded = await client.PostAsync(
            WebhookUrl(org, app),
            JsonContent.Create(Event("PipelineSucceeded", 8))
        );
        using var upgradeSucceeded = await client.PostAsync(
            WebhookUrl(org, app),
            JsonContent.Create(Event("UpgradeSucceeded", 7))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, upgradeSucceeded.StatusCode);
        Assert.Single(metrics.Measurements(AppDeployMetrics.DurationMetricName));
        Assert.Empty(metrics.Measurements(AppDeployMetrics.FluxDurationMetricName));
    }

    [Fact]
    public async Task ReceiveDeployEvent_WithPipelineEvent_RecordsNoResult()
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();
        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(org, app, envName: "at22");
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);
        using var metrics = new AppDeployMetricsRecorder();
        using var client = CreateClientWithMaskinportenAuth(
            shouldAuthenticate: true,
            scope: RequiredScope,
            metrics: metrics.Metrics
        );
        var request = new DeployEventRequest
        {
            BuildId = deploymentEntity.Build.Id,
            EventType = "PipelineSucceeded",
            Message = "Pipeline succeeded",
            Timestamp = DateTimeOffset.UtcNow,
            Environment = "at22",
        };

        // Act
        using var response = await client.PostAsync(WebhookUrl(org, app), JsonContent.Create(request));

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(metrics.Measurements(AppDeployMetrics.DurationMetricName));
    }

    [Fact]
    public async Task ReceiveDeployEvent_WithInstallFailedThatFluxRetries_KeepsTheDeployOpenUntilAnAttemptSucceeds()
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();
        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(
            org,
            app,
            envName: "at22",
            deploymentType: DeploymentType.Deploy
        );
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);
        var notifications = new Mock<INotificationService>();
        using var metrics = new AppDeployMetricsRecorder();
        using var client = CreateClientWithMaskinportenAuth(
            shouldAuthenticate: true,
            scope: RequiredScope,
            metrics: metrics.Metrics,
            notifications: notifications.Object
        );
        DateTimeOffset firstAttempt = new DateTimeOffset(deploymentEntity.Created).AddMinutes(10);

        // Act
        using var retrying = await client.PostAsync(
            WebhookUrl(org, app),
            JsonContent.Create(FluxEvent(deploymentEntity, "InstallFailed", firstAttempt, willRetry: true))
        );
        using var succeeded = await client.PostAsync(
            WebhookUrl(org, app),
            JsonContent.Create(FluxEvent(deploymentEntity, "InstallSucceeded", firstAttempt.AddMinutes(6)))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, retrying.StatusCode);
        Assert.Equal(HttpStatusCode.OK, succeeded.StatusCode);
        Assert.Equal(["InstallRetrying", "InstallSucceeded"], await StoredEventTypes(deploymentEntity));
        RecordedAppDeployMeasurement deploy = Assert.Single(metrics.Measurements(AppDeployMetrics.DurationMetricName));
        Assert.Equal("install_succeeded", deploy.Tags["altinn.designer.app_deploy.result"]);
        notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReceiveDeployEvent_WithInstallFailedThatFluxRetries_SchedulesOneNoticeForHalfAnHourAfterTheFirstAttempt()
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();
        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(
            org,
            app,
            envName: "at22",
            deploymentType: DeploymentType.Deploy
        );
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);
        var notifications = new Mock<INotificationService>();
        var scheduler = new Mock<IScheduler>();
        using var client = CreateClientWithMaskinportenAuth(
            shouldAuthenticate: true,
            scope: RequiredScope,
            notifications: notifications.Object,
            scheduler: scheduler.Object
        );
        DateTimeOffset firstAttempt = new DateTimeOffset(deploymentEntity.Created).AddMinutes(10);

        // Act
        foreach (int minutes in new[] { 0, 10, 29, 31, 50 })
        {
            using var response = await client.PostAsync(
                WebhookUrl(org, app),
                JsonContent.Create(
                    FluxEvent(deploymentEntity, "InstallFailed", firstAttempt.AddMinutes(minutes), willRetry: true)
                )
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        // Assert
        Assert.Equal(Enumerable.Repeat("InstallRetrying", 5), await StoredEventTypes(deploymentEntity));
        string buildId = deploymentEntity.Build.Id;
        scheduler.Verify(
            s =>
                s.ScheduleJob(
                    It.Is<IJobDetail>(j =>
                        j.Key.Equals(InstallRetryNoticeJobConstants.JobKey(org, app, buildId))
                        && j.JobType == typeof(InstallRetryNoticeJob)
                        && (string)j.JobDataMap[InstallRetryNoticeJobConstants.Arguments.BuildId] == buildId
                        && (string)j.JobDataMap[InstallRetryNoticeJobConstants.Arguments.Environment] == "at22"
                    ),
                    It.Is<ITrigger>(t => t.StartTimeUtc == firstAttempt.AddMinutes(30)),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        scheduler.VerifyNoOtherCalls();
        notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReceiveDeployEvent_WithInstallFailedThatFluxWontRetry_EndsTheDeploy()
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();
        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(
            org,
            app,
            envName: "at22",
            deploymentType: DeploymentType.Deploy
        );
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);
        using var client = CreateClientWithMaskinportenAuth(shouldAuthenticate: true, scope: RequiredScope);
        DateTimeOffset failed = new DateTimeOffset(deploymentEntity.Created).AddMinutes(10);

        // Act
        using var failure = await client.PostAsync(
            WebhookUrl(org, app),
            JsonContent.Create(FluxEvent(deploymentEntity, "InstallFailed", failed))
        );
        using var later = await client.PostAsync(
            WebhookUrl(org, app),
            JsonContent.Create(FluxEvent(deploymentEntity, "InstallSucceeded", failed.AddMinutes(6)))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, failure.StatusCode);
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        Assert.Equal(["InstallFailed"], await StoredEventTypes(deploymentEntity));
    }

    private static DeployEventRequest FluxEvent(
        DeploymentEntity deployment,
        string eventType,
        DateTimeOffset timestamp,
        bool willRetry = false
    ) =>
        new()
        {
            BuildId = deployment.Build.Id,
            EventType = eventType,
            Message = eventType,
            Timestamp = timestamp,
            Environment = deployment.EnvName,
            WillRetry = willRetry,
        };

    private async Task<List<string>> StoredEventTypes(DeploymentEntity deployment) =>
        await DesignerDbFixture
            .DbContext.DeployEvents.AsNoTracking()
            .Where(e => e.Deployment.Buildid == deployment.Build.Id)
            .OrderBy(e => e.Timestamp)
            .Select(e => e.EventType)
            .ToListAsync();

    [Fact]
    public async Task ReceiveDeployEvent_WithInvalidEventType_ShouldReturnBadRequest()
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();

        var request = new DeployEventRequest
        {
            BuildId = "12345",
            EventType = "InvalidEventType",
            Message = "Some message",
            Timestamp = DateTimeOffset.UtcNow,
            Environment = "at22",
        };

        using var client = CreateClientWithMaskinportenAuth(shouldAuthenticate: true, scope: RequiredScope);
        using var httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, WebhookUrl(org, app))
        {
            Content = JsonContent.Create(request),
        };

        // Act
        using var response = await client.SendAsync(httpRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("Invalid event type", content);
    }

    [Fact]
    public async Task ReceiveDeployEvent_ForDeployment_WithoutBuildId_ShouldReturnBadRequest()
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();

        var request = new DeployEventRequest
        {
            BuildId = null,
            EventType = "InstallSucceeded",
            Message = "Install succeeded",
            Timestamp = DateTimeOffset.UtcNow,
            Environment = "at22",
        };

        using var client = CreateClientWithMaskinportenAuth(shouldAuthenticate: true, scope: RequiredScope);
        using var httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, WebhookUrl(org, app))
        {
            Content = JsonContent.Create(request),
        };

        // Act
        using var response = await client.SendAsync(httpRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("BuildId is required", content);
    }

    [Fact]
    public async Task ReceiveDeployEvent_ForDecommission_WithNoPendingDecommission_ShouldReturnNotFound()
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();
        string envName = "at22";

        // Create a regular deployment, not a decommission
        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(
            org,
            app,
            envName: envName,
            deploymentType: DeploymentType.Deploy
        );
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);

        var request = new DeployEventRequest
        {
            BuildId = null,
            EventType = "UninstallSucceeded",
            Message = "Uninstall succeeded",
            Timestamp = DateTimeOffset.UtcNow,
            Environment = envName,
        };

        using var client = CreateClientWithMaskinportenAuth(shouldAuthenticate: true, scope: RequiredScope);
        using var httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, WebhookUrl(org, app))
        {
            Content = JsonContent.Create(request),
        };

        // Act
        using var response = await client.SendAsync(httpRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("No pending decommission deployment found", content);
    }

    [Theory]
    [InlineData("InstallSucceeded")]
    [InlineData("InstallFailed")]
    [InlineData("UpgradeSucceeded")]
    [InlineData("UpgradeFailed")]
    public async Task ReceiveDeployEvent_ForDeployment_WhenHasFinalEvent_ShouldReturnOkWithoutAddingEvent(
        string finalEventType
    )
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();
        string envName = "at22";

        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(
            org,
            app,
            envName: envName,
            deploymentType: DeploymentType.Deploy
        );
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);

        // Add the final event first
        var existingFinalEvent = new DeployEvent
        {
            EventType = Enum.Parse<DeployEventType>(finalEventType),
            Message = "Final event",
            Timestamp = DateTimeOffset.UtcNow.AddMinutes(-1),
            Created = DateTimeOffset.UtcNow.AddMinutes(-1),
            Origin = DeployEventOrigin.Webhook,
        };
        await DesignerDbFixture.PrepareDeployEventInDatabase(org, deploymentEntity.Build.Id, existingFinalEvent);

        // Try to add another event
        var request = new DeployEventRequest
        {
            BuildId = deploymentEntity.Build.Id,
            EventType = "PipelineSucceeded",
            Message = "This should not be added",
            Timestamp = DateTimeOffset.UtcNow,
            Environment = envName,
        };

        using var client = CreateClientWithMaskinportenAuth(shouldAuthenticate: true, scope: RequiredScope);
        using var httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, WebhookUrl(org, app))
        {
            Content = JsonContent.Create(request),
        };

        // Act
        using var response = await client.SendAsync(httpRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Verify only the original final event exists
        var events = await DesignerDbFixture
            .DbContext.DeployEvents.AsNoTracking()
            .Where(e => e.Deployment.Buildid == deploymentEntity.Build.Id)
            .ToListAsync();

        Assert.Single(events);
        Assert.Equal(finalEventType, events[0].EventType);
    }

    [Theory]
    [InlineData("UninstallSucceeded")]
    [InlineData("UninstallFailed")]
    public async Task ReceiveDeployEvent_ForDecommission_WhenHasFinalEvent_ShouldReturnNotFound(string finalEventType)
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();
        string envName = "at22";

        var deploymentEntity = EntityGenerationUtils.Deployment.GenerateDeploymentEntity(
            org,
            app,
            envName: envName,
            deploymentType: DeploymentType.Decommission
        );
        await DesignerDbFixture.PrepareEntityInDatabase(deploymentEntity);

        // Add the final event first - this makes the decommission no longer "pending"
        var existingFinalEvent = new DeployEvent
        {
            EventType = Enum.Parse<DeployEventType>(finalEventType),
            Message = "Final event",
            Timestamp = DateTimeOffset.UtcNow.AddMinutes(-1),
            Created = DateTimeOffset.UtcNow.AddMinutes(-1),
            Origin = DeployEventOrigin.Webhook,
        };
        await DesignerDbFixture.PrepareDeployEventInDatabase(org, deploymentEntity.Build.Id, existingFinalEvent);

        // Try to add another uninstall event - GetPendingDecommission will return null
        // because the decommission already has a final event
        var request = new DeployEventRequest
        {
            BuildId = null,
            EventType = "UninstallSucceeded",
            Message = "This should not be added",
            Timestamp = DateTimeOffset.UtcNow,
            Environment = envName,
        };

        using var client = CreateClientWithMaskinportenAuth(shouldAuthenticate: true, scope: RequiredScope);
        using var httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, WebhookUrl(org, app))
        {
            Content = JsonContent.Create(request),
        };

        // Act
        using var response = await client.SendAsync(httpRequestMessage);

        // Assert - Returns NotFound because GetPendingDecommission excludes deployments with final events
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        // Verify only the original final event exists (no new event was added)
        var events = await DesignerDbFixture
            .DbContext.DeployEvents.AsNoTracking()
            .Where(e => e.Deployment.Buildid == deploymentEntity.Build.Id)
            .ToListAsync();

        Assert.Single(events);
        Assert.Equal(finalEventType, events[0].EventType);
    }

    [Fact]
    public async Task ReceiveDeployEvent_WithoutAuthentication_ShouldReturnUnauthorized()
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();

        var request = new DeployEventRequest
        {
            BuildId = "12345",
            EventType = "InstallSucceeded",
            Message = "Install succeeded",
            Timestamp = DateTimeOffset.UtcNow,
            Environment = "at22",
        };

        using var client = CreateClientWithMaskinportenAuth(shouldAuthenticate: false);
        using var httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, WebhookUrl(org, app))
        {
            Content = JsonContent.Create(request),
        };

        // Act
        using var response = await client.SendAsync(httpRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ReceiveDeployEvent_WithWrongScope_ShouldReturnForbidden()
    {
        // Arrange
        string org = "ttd";
        string app = TestDataHelper.GenerateTestRepoName();

        var request = new DeployEventRequest
        {
            BuildId = "12345",
            EventType = "InstallSucceeded",
            Message = "Install succeeded",
            Timestamp = DateTimeOffset.UtcNow,
            Environment = "at22",
        };

        using var client = CreateClientWithMaskinportenAuth(shouldAuthenticate: true, scope: "wrong:scope");
        using var httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, WebhookUrl(org, app))
        {
            Content = JsonContent.Create(request),
        };

        // Act
        using var response = await client.SendAsync(httpRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
