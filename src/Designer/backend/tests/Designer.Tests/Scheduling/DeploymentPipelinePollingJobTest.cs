#nullable enable
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Designer.Events;
using Altinn.Studio.Designer.Hubs.EntityUpdate;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.App;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Scheduling;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Telemetry;
using Altinn.Studio.Designer.TypedHttpClients.AltinnStorage;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Enums;
using Designer.Tests.Telemetry;
using MediatR;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Newtonsoft.Json;
using Quartz;
using Xunit;
using SchedulerConstants = Altinn.Studio.Designer.Scheduling.DeploymentPipelinePollingJobConstants.Arguments;

namespace Designer.Tests.Scheduling;

public class DeploymentPipelinePollingJobTest : IDisposable
{
    private static readonly DateTimeOffset s_now = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);

    private readonly AppDeployMetricsRecorder _metrics = new();
    private readonly FakeTimeProvider _timeProvider = new(s_now);

    public void Dispose() => _metrics.Dispose();

    [Fact]
    public async Task Execute_Undeploy_UpdatesJsonData_PassesPayloadToStorageClient()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        var jobExecutionContext = JobExecutionContextFactory(PipelineType.Undeploy);
        var appMetadata = new ApplicationMetadata("org/app");
        var capturedAppMetadataJson = string.Empty;

        fixture
            .MockStorageAppMetadataClient.Setup(x =>
                x.GetApplicationMetadataJsonAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(JsonConvert.SerializeObject(appMetadata));

        fixture
            .MockStorageAppMetadataClient.Setup(x =>
                x.UpsertApplicationMetadata(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>()
                )
            )
            .Callback(
                (string org, string app, string applicationMetadataJson, string envName) =>
                {
                    capturedAppMetadataJson = applicationMetadataJson;
                }
            );

        fixture
            .MockAzureDevOpsBuildClient.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BuildEntity { Status = BuildStatus.Completed, Result = BuildResult.Succeeded });

        fixture
            .MockDeploymentRepository.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new DeploymentEntity { Build = new BuildEntity { Status = BuildStatus.None } });

        // Act
        await fixture.Service.Execute(jobExecutionContext);

        // Assert
        var capturedAppMetadata = JsonConvert.DeserializeObject<ApplicationMetadata>(capturedAppMetadataJson);
        Assert.NotNull(capturedAppMetadata);
        Assert.False(capturedAppMetadata.CopyInstanceSettings.Enabled);
        Assert.Equal(
            nameof(AppStatus.Deprecated),
            JsonNode.Parse(capturedAppMetadataJson)?["status"]?.GetValue<string>()
        );
    }

    [Fact]
    public async Task Execute_UndeploySucceeded_SetsDeprecatedStatusInResourceRegistry()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        var jobExecutionContext = JobExecutionContextFactory(PipelineType.Undeploy);
        SetupCompletedBuild(fixture, BuildResult.Succeeded);

        // Act
        await fixture.Service.Execute(jobExecutionContext);

        // Assert
        fixture.MockApplicationInformationService.Verify(
            x => x.UpdateResourceRegistryStatusAsync("testorg", "testapp", "tt02", AppStatus.Deprecated),
            Times.Once
        );
    }

    [Fact]
    public async Task Execute_UndeploySucceeded_ResourceRegistryUpdateFails_StillPublishesCompletedEvent()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        var jobExecutionContext = JobExecutionContextFactory(PipelineType.Undeploy);
        SetupCompletedBuild(fixture, BuildResult.Succeeded);
        fixture
            .MockApplicationInformationService.Setup(x =>
                x.UpdateResourceRegistryStatusAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                )
            )
            .ReturnsAsync(new ResourceRegistryPublishResult(false, "Resource not found"));

        // Act
        await fixture.Service.Execute(jobExecutionContext);

        // Assert
        fixture.MockPublisher.Verify(
            x =>
                x.Publish(
                    It.Is<DeploymentPipelineCompleted>(e => e.PipelineType == PipelineType.Undeploy && e.Succeeded),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData(PipelineType.Deploy, BuildResult.Succeeded)]
    [InlineData(PipelineType.Undeploy, BuildResult.Failed)]
    public async Task Execute_NotSucceededUndeploy_DoesNotUpdateResourceRegistryStatus(
        PipelineType pipelineType,
        BuildResult buildResult
    )
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        var jobExecutionContext = JobExecutionContextFactory(pipelineType);
        SetupCompletedBuild(fixture, buildResult);

        // Act
        await fixture.Service.Execute(jobExecutionContext);

        // Assert
        fixture.MockApplicationInformationService.Verify(
            x =>
                x.UpdateResourceRegistryStatusAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_UndeploySucceeded_AppDeployedAgainAfterUndeploy_SkipsDeprecation()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        var jobExecutionContext = JobExecutionContextFactory(PipelineType.Undeploy);
        DateTime undeployRequested = DateTime.UtcNow.AddMinutes(-10);
        SetupCompletedBuild(fixture, BuildResult.Succeeded, decommissionCreated: undeployRequested);
        fixture
            .MockDeploymentRepository.Setup(x => x.GetLatestDeploy("testorg", "testapp", "tt02"))
            .ReturnsAsync(new DeploymentEntity { Created = undeployRequested.AddMinutes(5) });

        // Act
        await fixture.Service.Execute(jobExecutionContext);

        // Assert
        fixture.MockStorageAppMetadataClient.Verify(
            x =>
                x.UpsertApplicationMetadata(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>()
                ),
            Times.Never
        );
        fixture.MockApplicationInformationService.Verify(
            x =>
                x.UpdateResourceRegistryStatusAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<AppStatus>()
                ),
            Times.Never
        );
        fixture.MockPublisher.Verify(
            x =>
                x.Publish(
                    It.Is<DeploymentPipelineCompleted>(e => e.PipelineType == PipelineType.Undeploy && e.Succeeded),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Execute_UndeploySucceeded_LatestDeployBeforeUndeploy_SetsDeprecatedStatus()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        var jobExecutionContext = JobExecutionContextFactory(PipelineType.Undeploy);
        DateTime undeployRequested = DateTime.UtcNow.AddMinutes(-10);
        SetupCompletedBuild(fixture, BuildResult.Succeeded, decommissionCreated: undeployRequested);
        fixture
            .MockDeploymentRepository.Setup(x => x.GetLatestDeploy("testorg", "testapp", "tt02"))
            .ReturnsAsync(new DeploymentEntity { Created = undeployRequested.AddDays(-1) });

        // Act
        await fixture.Service.Execute(jobExecutionContext);

        // Assert
        fixture.MockApplicationInformationService.Verify(
            x => x.UpdateResourceRegistryStatusAsync("testorg", "testapp", "tt02", AppStatus.Deprecated),
            Times.Once
        );
    }

    [Fact]
    public async Task Execute_UndeploySucceeded_StorageUpdateFails_StillSetsDeprecatedStatusInResourceRegistry()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        var jobExecutionContext = JobExecutionContextFactory(PipelineType.Undeploy);
        SetupCompletedBuild(fixture, BuildResult.Succeeded);
        fixture
            .MockStorageAppMetadataClient.Setup(x =>
                x.UpsertApplicationMetadata(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>()
                )
            )
            .ThrowsAsync(new HttpRequestException("Storage unavailable"));

        // Act
        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Service.Execute(jobExecutionContext));

        // Assert
        fixture.MockApplicationInformationService.Verify(
            x => x.UpdateResourceRegistryStatusAsync("testorg", "testapp", "tt02", AppStatus.Deprecated),
            Times.Once
        );
    }

    private static void SetupCompletedBuild(
        Fixture fixture,
        BuildResult buildResult,
        DateTime? decommissionCreated = null
    )
    {
        fixture
            .MockStorageAppMetadataClient.Setup(x =>
                x.GetApplicationMetadataJsonAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(JsonConvert.SerializeObject(new ApplicationMetadata("testorg/testapp")));

        fixture
            .MockAzureDevOpsBuildClient.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BuildEntity { Status = BuildStatus.Completed, Result = buildResult });

        fixture
            .MockDeploymentRepository.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(
                new DeploymentEntity
                {
                    Build = new BuildEntity { Status = BuildStatus.None },
                    Created = decommissionCreated ?? DateTime.UtcNow,
                }
            );
    }

    [Fact]
    public async Task Execute_WithTraceParentWithoutTraceState_DoesNotThrow()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        var jobExecutionContext = JobExecutionContextFactory(
            PipelineType.Deploy,
            traceParent: CreateValidTraceParent()
        );

        fixture
            .MockAzureDevOpsBuildClient.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BuildEntity { Status = BuildStatus.Completed, Result = BuildResult.Succeeded });

        fixture
            .MockDeploymentRepository.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new DeploymentEntity { Build = new BuildEntity { Status = BuildStatus.None } });

        // Act
        await fixture.Service.Execute(jobExecutionContext);

        // Assert
        fixture.MockAzureDevOpsBuildClient.Verify(x => x.Get("12345", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Execute_WithInvalidTraceParent_DoesNotThrow()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        var jobExecutionContext = JobExecutionContextFactory(PipelineType.Deploy, traceParent: "invalid");

        fixture
            .MockAzureDevOpsBuildClient.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BuildEntity { Status = BuildStatus.Completed, Result = BuildResult.Succeeded });

        fixture
            .MockDeploymentRepository.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new DeploymentEntity { Build = new BuildEntity { Status = BuildStatus.None } });

        // Act
        await fixture.Service.Execute(jobExecutionContext);

        // Assert
        fixture.MockAzureDevOpsBuildClient.Verify(x => x.Get("12345", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Execute_WhenThePipelineFails_RecordsTheFailedDeploy()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        string traceParent = CreateValidTraceParent();
        using var spans = PollSpans(traceParent);
        SetupPoll(fixture, BuildResult.Failed, requestedAgo: TimeSpan.FromMinutes(7));

        // Act
        await fixture.Service.Execute(JobExecutionContextFactory(PipelineType.Deploy, traceParent: traceParent));

        // Assert
        RecordedAppDeployMeasurement pipeline = Assert.Single(
            _metrics.Measurements(AppDeployMetrics.PipelineDurationMetricName)
        );
        Assert.Equal(420, pipeline.Value);
        Assert.Equal("deploy", pipeline.Tags["altinn.designer.app_deploy.pipeline.type"]);
        Assert.Equal("tt02", pipeline.Tags["altinn.environment"]);
        Assert.Equal("failure", pipeline.Tags["cicd.pipeline.result"]);
        Assert.Equal("pipeline_failed", pipeline.Tags["error.type"]);

        RecordedAppDeployMeasurement deploy = Assert.Single(_metrics.Measurements(AppDeployMetrics.DurationMetricName));
        Assert.Equal(420, deploy.Value);
        Assert.Equal("testorg", deploy.Tags["altinn.service_owner"]);
        Assert.Equal("pipeline_failed", deploy.Tags["altinn.designer.app_deploy.result"]);
        Assert.Equal("pipeline_failed", deploy.Tags["error.type"]);
        Assert.Equal("testorg", pipeline.Tags["altinn.service_owner"]);

        Activity span = Assert.Single(spans.Stopped);
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("The pipeline's result is failure", span.StatusDescription);
        Assert.Equal("12345", span.GetTagItem("altinn.app_deploy.build.id"));
        Assert.Equal("testorg", span.GetTagItem("altinn.service_owner"));
        Assert.Equal("testapp", span.GetTagItem("altinn.app"));
        Assert.Equal("tt02", span.GetTagItem("altinn.environment"));
        Assert.Equal("deploy", span.GetTagItem("altinn.designer.app_deploy.pipeline.type"));
        Assert.Equal("completed", span.GetTagItem("altinn.designer.app_deploy.pipeline.status"));
        Assert.Equal("failure", span.GetTagItem("cicd.pipeline.result"));
        Assert.Equal("pipeline_failed", span.GetTagItem("altinn.designer.app_deploy.result"));
        Assert.Equal("pipeline_failed", span.GetTagItem("error.type"));
    }

    [Fact]
    public async Task Execute_WhenThePipelineSucceeds_RecordsOnlyThePipeline()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        string traceParent = CreateValidTraceParent();
        using var spans = PollSpans(traceParent);
        SetupPoll(fixture, BuildResult.Succeeded, requestedAgo: TimeSpan.FromMinutes(5));

        // Act
        await fixture.Service.Execute(
            JobExecutionContextFactory(PipelineType.Deploy, traceParent: traceParent, environment: "production")
        );

        // Assert
        RecordedAppDeployMeasurement pipeline = Assert.Single(
            _metrics.Measurements(AppDeployMetrics.PipelineDurationMetricName)
        );
        Assert.Equal(300, pipeline.Value);
        Assert.Equal("prod", pipeline.Tags["altinn.environment"]);
        Assert.Equal("success", pipeline.Tags["cicd.pipeline.result"]);
        Assert.False(pipeline.Tags.ContainsKey("error.type"));
        Assert.Empty(_metrics.Measurements(AppDeployMetrics.DurationMetricName));

        Activity span = Assert.Single(spans.Stopped);
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Null(span.GetTagItem("altinn.designer.app_deploy.result"));
    }

    [Fact]
    public async Task Execute_WhileThePipelineRuns_RecordsNoMetrics()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        string traceParent = CreateValidTraceParent();
        using var spans = PollSpans(traceParent);
        SetupPoll(fixture, BuildResult.None, requestedAgo: TimeSpan.FromMinutes(2), status: BuildStatus.InProgress);

        // Act
        await fixture.Service.Execute(JobExecutionContextFactory(PipelineType.Undeploy, traceParent: traceParent));

        // Assert
        Assert.Empty(_metrics.Measurements(AppDeployMetrics.PipelineDurationMetricName));
        Assert.Empty(_metrics.Measurements(AppDeployMetrics.DurationMetricName));
        Activity span = Assert.Single(spans.Stopped);
        Assert.Equal("undeploy", span.GetTagItem("altinn.designer.app_deploy.pipeline.type"));
        Assert.Equal("in_progress", span.GetTagItem("altinn.designer.app_deploy.pipeline.status"));
        Assert.Null(span.GetTagItem("cicd.pipeline.result"));
    }

    [Fact]
    public async Task Execute_WhenThePipelineIsCanceled_RecordsTheDeployWithoutAnError()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        string traceParent = CreateValidTraceParent();
        using var spans = PollSpans(traceParent);
        SetupPoll(fixture, BuildResult.Canceled, requestedAgo: TimeSpan.FromMinutes(3));

        // Act
        await fixture.Service.Execute(JobExecutionContextFactory(PipelineType.Deploy, traceParent: traceParent));

        // Assert
        RecordedAppDeployMeasurement pipeline = Assert.Single(
            _metrics.Measurements(AppDeployMetrics.PipelineDurationMetricName)
        );
        Assert.Equal("cancellation", pipeline.Tags["cicd.pipeline.result"]);
        Assert.False(pipeline.Tags.ContainsKey("error.type"));

        RecordedAppDeployMeasurement deploy = Assert.Single(_metrics.Measurements(AppDeployMetrics.DurationMetricName));
        Assert.Equal("pipeline_canceled", deploy.Tags["altinn.designer.app_deploy.result"]);
        Assert.False(deploy.Tags.ContainsKey("error.type"));

        Activity span = Assert.Single(spans.Stopped);
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Null(span.GetTagItem("error.type"));
    }

    [Fact]
    public async Task Execute_WhenThePipelineFailsAfterFluxReported_KeepsFluxResult()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        string traceParent = CreateValidTraceParent();
        using var spans = PollSpans(traceParent);
        SetupPoll(
            fixture,
            BuildResult.Failed,
            requestedAgo: TimeSpan.FromMinutes(8),
            events: [new DeployEvent { EventType = DeployEventType.InstallSucceeded }]
        );

        // Act
        await fixture.Service.Execute(JobExecutionContextFactory(PipelineType.Deploy, traceParent: traceParent));

        // Assert
        Assert.Single(_metrics.Measurements(AppDeployMetrics.PipelineDurationMetricName));
        Assert.Empty(_metrics.Measurements(AppDeployMetrics.DurationMetricName));
        Activity span = Assert.Single(spans.Stopped);
        Assert.Null(span.GetTagItem("altinn.designer.app_deploy.result"));
        Assert.Equal(ActivityStatusCode.Error, span.Status);
    }

    [Fact]
    public async Task Execute_WithoutTraceContext_SetsTheDeployOnTheJobSpan()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        SetupPoll(fixture, BuildResult.Failed, requestedAgo: TimeSpan.FromMinutes(4));
        using var jobSpan = new Activity("Quartz.Job.Execute").Start();

        // Act
        await fixture.Service.Execute(JobExecutionContextFactory(PipelineType.Deploy));

        // Assert
        Assert.Equal("12345", jobSpan.GetTagItem("altinn.app_deploy.build.id"));
        Assert.Equal("testorg", jobSpan.GetTagItem("altinn.service_owner"));
        Assert.Equal("testapp", jobSpan.GetTagItem("altinn.app"));
        Assert.Equal("tt02", jobSpan.GetTagItem("altinn.environment"));
        Assert.Equal("failure", jobSpan.GetTagItem("cicd.pipeline.result"));
        Assert.Equal("pipeline_failed", jobSpan.GetTagItem("error.type"));
        Assert.Equal(ActivityStatusCode.Error, jobSpan.Status);
    }

    [Fact]
    public async Task Execute_WhenThePipelineFinishes_RecordsItsQueueAndRunTimes()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        DateTime queued = s_now.UtcDateTime.AddMinutes(-6);
        SetupPoll(
            fixture,
            BuildResult.Succeeded,
            requestedAgo: TimeSpan.FromMinutes(6),
            build: new BuildEntity
            {
                Status = BuildStatus.Completed,
                Result = BuildResult.Succeeded,
                Queued = queued,
                Started = queued.AddSeconds(45),
                Finished = queued.AddSeconds(345),
                PipelineName = "gitops-manager",
            }
        );

        // Act
        await fixture.Service.Execute(JobExecutionContextFactory(PipelineType.Deploy));

        // Assert
        var runs = _metrics.Measurements(AppDeployMetrics.PipelineRunDurationMetricName);
        Assert.Equal(2, runs.Count);
        RecordedAppDeployMeasurement pending = Assert.Single(
            runs,
            r => (string?)r.Tags["cicd.pipeline.run.state"] == "pending"
        );
        RecordedAppDeployMeasurement executing = Assert.Single(
            runs,
            r => (string?)r.Tags["cicd.pipeline.run.state"] == "executing"
        );
        Assert.Equal(45, pending.Value);
        Assert.Equal(300, executing.Value);
        Assert.False(pending.Tags.ContainsKey("cicd.pipeline.result"));
        Assert.Equal("gitops-manager", pending.Tags["cicd.pipeline.name"]);
        Assert.Equal("gitops-manager", executing.Tags["cicd.pipeline.name"]);
        Assert.Equal("success", executing.Tags["cicd.pipeline.result"]);
        Assert.Equal("tt02", executing.Tags["altinn.environment"]);
        Assert.False(executing.Tags.ContainsKey("altinn.service_owner"));
    }

    [Fact]
    public async Task Execute_WhenTheRunIsCanceledBeforeItStarts_RecordsOnlyTheWaitWithItsResult()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        DateTime queued = s_now.UtcDateTime.AddMinutes(-3);
        SetupPoll(
            fixture,
            BuildResult.Canceled,
            requestedAgo: TimeSpan.FromMinutes(3),
            build: new BuildEntity
            {
                Status = BuildStatus.Completed,
                Result = BuildResult.Canceled,
                Queued = queued,
                Finished = queued.AddSeconds(90),
                PipelineName = "gitops-manager",
            }
        );

        // Act
        await fixture.Service.Execute(JobExecutionContextFactory(PipelineType.Deploy));

        // Assert
        RecordedAppDeployMeasurement pending = Assert.Single(
            _metrics.Measurements(AppDeployMetrics.PipelineRunDurationMetricName)
        );
        Assert.Equal("pending", pending.Tags["cicd.pipeline.run.state"]);
        Assert.Equal(90, pending.Value);
        Assert.Equal("cancellation", pending.Tags["cicd.pipeline.result"]);
        Assert.False(pending.Tags.ContainsKey("error.type"));
    }

    [Fact]
    public async Task Execute_WhenAzureDevOpsReturnsNoPipelineName_RecordsNoRunDuration()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        DateTime queued = s_now.UtcDateTime.AddMinutes(-6);
        SetupPoll(
            fixture,
            BuildResult.Succeeded,
            requestedAgo: TimeSpan.FromMinutes(6),
            build: new BuildEntity
            {
                Status = BuildStatus.Completed,
                Result = BuildResult.Succeeded,
                Queued = queued,
                Started = queued.AddSeconds(45),
                Finished = queued.AddSeconds(345),
            }
        );

        // Act
        await fixture.Service.Execute(JobExecutionContextFactory(PipelineType.Deploy));

        // Assert
        Assert.Empty(_metrics.Measurements(AppDeployMetrics.PipelineRunDurationMetricName));
        Assert.Single(_metrics.Measurements(AppDeployMetrics.PipelineDurationMetricName));
    }

    [Fact]
    public async Task Execute_WhenThePipelineEnds_WaitsForTheJobToBeDeleted()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        SetupPoll(fixture, BuildResult.Succeeded, requestedAgo: TimeSpan.FromMinutes(2));
        var deleted = new TaskCompletionSource<bool>();
        var scheduler = new Mock<IScheduler>();
        scheduler.Setup(x => x.DeleteJob(It.IsAny<JobKey>(), It.IsAny<CancellationToken>())).Returns(deleted.Task);

        // Act
        Task poll = fixture.Service.Execute(
            JobExecutionContextFactory(PipelineType.Deploy, scheduler: scheduler.Object)
        );

        // Assert
        scheduler.Verify(x => x.DeleteJob(JobKey.Create("testjob"), It.IsAny<CancellationToken>()), Times.Once);
        Assert.False(poll.IsCompleted);
        deleted.SetResult(true);
        await poll;
        VerifyWarning(fixture, "", Times.Never());
    }

    [Fact]
    public async Task Execute_WhenTheJobCannotBeDeleted_LogsAWarning()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        SetupPoll(fixture, BuildResult.Succeeded, requestedAgo: TimeSpan.FromMinutes(2));
        var scheduler = new Mock<IScheduler>();
        scheduler
            .Setup(x => x.DeleteJob(It.IsAny<JobKey>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new JobPersistenceException("Couldn't remove job"));

        // Act
        await fixture.Service.Execute(JobExecutionContextFactory(PipelineType.Deploy, scheduler: scheduler.Object));

        // Assert
        VerifyWarning(fixture, "Could not delete the polling job DEFAULT.testjob for the pipeline 12345", Times.Once());
    }

    [Fact]
    public async Task Execute_WhenTheJobIsNotFound_LogsAWarning()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        SetupPoll(fixture, BuildResult.Succeeded, requestedAgo: TimeSpan.FromMinutes(2));
        var scheduler = new Mock<IScheduler>();
        scheduler.Setup(x => x.DeleteJob(It.IsAny<JobKey>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        // Act
        await fixture.Service.Execute(JobExecutionContextFactory(PipelineType.Deploy, scheduler: scheduler.Object));

        // Assert
        VerifyWarning(fixture, "was not found when deleting it", Times.Once());
    }

    [Fact]
    public async Task Execute_AfterThePipelineEnded_LogsAWarningAndDeletesTheJobAgain()
    {
        // Arrange
        var fixture = Fixture.Create(_metrics.Metrics, _timeProvider);
        fixture
            .MockAzureDevOpsBuildClient.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BuildEntity { Status = BuildStatus.Completed, Result = BuildResult.Succeeded });
        fixture
            .MockDeploymentRepository.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new DeploymentEntity { Build = new BuildEntity { Status = BuildStatus.Completed } });
        var scheduler = DeletingScheduler();

        // Act
        await fixture.Service.Execute(JobExecutionContextFactory(PipelineType.Deploy, scheduler: scheduler.Object));

        // Assert
        VerifyWarning(
            fixture,
            "Polled the pipeline 12345 for testorg/testapp in tt02 after it had ended, so its polling job was not deleted",
            Times.Once()
        );
        scheduler.Verify(x => x.DeleteJob(JobKey.Create("testjob"), It.IsAny<CancellationToken>()), Times.Once);
        fixture.MockDeploymentRepository.Verify(x => x.Update(It.IsAny<DeploymentEntity>()), Times.Never);
        Assert.Empty(_metrics.Measurements(AppDeployMetrics.PipelineDurationMetricName));
    }

    [Fact]
    public void PollsOfOneBuild_DoNotOverlap()
    {
        // Quartz runs one job key at a time, and each build has its own key, so only polls of the same build wait.
        Assert.NotNull(typeof(DeploymentPipelinePollingJob).GetCustomAttribute<DisallowConcurrentExecutionAttribute>());
        var context = AltinnRepoEditingContext.FromOrgRepoDeveloper("ttd", "app", "testUser");
        Assert.Equal(
            DeploymentPipelinePollingJobConstants.JobIdentity(context, 1),
            DeploymentPipelinePollingJobConstants.JobIdentity(context, 1)
        );
        Assert.NotEqual(
            DeploymentPipelinePollingJobConstants.JobIdentity(context, 1),
            DeploymentPipelinePollingJobConstants.JobIdentity(context, 2)
        );
    }

    private void SetupPoll(
        Fixture fixture,
        BuildResult result,
        TimeSpan requestedAgo,
        BuildStatus status = BuildStatus.Completed,
        DeployEvent[]? events = null,
        BuildEntity? build = null
    )
    {
        fixture
            .MockAzureDevOpsBuildClient.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(build ?? new BuildEntity { Status = status, Result = result });

        fixture
            .MockDeploymentRepository.Setup(x => x.Get(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(
                new DeploymentEntity
                {
                    Created = (s_now - requestedAgo).UtcDateTime,
                    Build = new BuildEntity { Status = BuildStatus.None },
                    Events = [.. events ?? []],
                }
            );
    }

    /// <summary>
    /// Collects the poll spans in one trace, so that tests running in parallel don't see each other's.
    /// </summary>
    private static SpanCollector PollSpans(string traceParent) => new(ActivityContext.Parse(traceParent, null).TraceId);

    private sealed class SpanCollector : IDisposable
    {
        private readonly ActivityListener _listener;
        private readonly ConcurrentQueue<Activity> _stopped = new();

        public SpanCollector(ActivityTraceId traceId)
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == ServiceTelemetry.MeterName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    if (activity.TraceId == traceId)
                    {
                        _stopped.Enqueue(activity);
                    }
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public Activity[] Stopped => [.. _stopped];

        public void Dispose() => _listener.Dispose();
    }

    private sealed record Fixture(
        DeploymentPipelinePollingJob DeploymentPipelinePollingJob,
        Mock<IAltinnStorageAppMetadataClient> MockStorageAppMetadataClient,
        Mock<IDeploymentRepository> MockDeploymentRepository,
        Mock<IAzureDevOpsBuildClient> MockAzureDevOpsBuildClient,
        Mock<IApplicationInformationService> MockApplicationInformationService,
        Mock<IPublisher> MockPublisher,
        Mock<ILogger<DeploymentPipelinePollingJob>> MockLogger
    )
    {
        public DeploymentPipelinePollingJob Service => DeploymentPipelinePollingJob;

        public static Fixture Create(AppDeployMetrics metrics, TimeProvider timeProvider)
        {
            var mockStorageAppMetadataClient = new Mock<IAltinnStorageAppMetadataClient>();
            var mockDeploymentRepository = new Mock<IDeploymentRepository>();
            var mockDeployEventRepository = new Mock<IDeployEventRepository>();
            var mockAzureDevOpsBuildClient = new Mock<IAzureDevOpsBuildClient>();
            var mockHubContext = MockHubContextFactory<EntityUpdatedHub, IEntityUpdateClient>();
            var mockLogger = new Mock<ILogger<DeploymentPipelinePollingJob>>();
            var mockPublisher = new Mock<IPublisher>();
            var mockApplicationInformationService = new Mock<IApplicationInformationService>();
            mockApplicationInformationService
                .Setup(x =>
                    x.UpdateResourceRegistryStatusAsync(
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<AppStatus>()
                    )
                )
                .ReturnsAsync(new ResourceRegistryPublishResult(true));

            var service = new DeploymentPipelinePollingJob(
                mockAzureDevOpsBuildClient.Object,
                mockDeploymentRepository.Object,
                mockDeployEventRepository.Object,
                mockStorageAppMetadataClient.Object,
                mockApplicationInformationService.Object,
                mockHubContext.Object,
                mockPublisher.Object,
                mockLogger.Object,
                timeProvider,
                metrics
            );

            return new Fixture(
                service,
                mockStorageAppMetadataClient,
                mockDeploymentRepository,
                mockAzureDevOpsBuildClient,
                mockApplicationInformationService,
                mockPublisher,
                mockLogger
            );
        }
    }

    private static IJobExecutionContext JobExecutionContextFactory(
        PipelineType pipelineType,
        string? traceParent = null,
        string? traceState = null,
        string environment = "tt02",
        IScheduler? scheduler = null
    )
    {
        var mockJobExecutionContext = new Mock<IJobExecutionContext>();
        var mockJobDetail = new Mock<IJobDetail>();
        var jobDataMap = new JobDataMap
        {
            [SchedulerConstants.Org] = "testorg",
            [SchedulerConstants.App] = "testapp",
            [SchedulerConstants.Developer] = "testdeveloper",
            [SchedulerConstants.BuildId] = "12345",
            [SchedulerConstants.PipelineType] = pipelineType.ToString(),
            [SchedulerConstants.Environment] = environment,
        };

        if (!string.IsNullOrWhiteSpace(traceParent))
        {
            jobDataMap[SchedulerConstants.TraceParent] = traceParent;
        }

        if (!string.IsNullOrWhiteSpace(traceState))
        {
            jobDataMap[SchedulerConstants.TraceState] = traceState;
        }

        mockJobDetail.Setup(x => x.Key).Returns(JobKey.Create("testjob"));
        mockJobDetail.Setup(x => x.JobDataMap).Returns(jobDataMap);

        mockJobExecutionContext.Setup(x => x.JobDetail).Returns(mockJobDetail.Object);
        mockJobExecutionContext.Setup(x => x.Scheduler).Returns(scheduler ?? DeletingScheduler().Object);

        return mockJobExecutionContext.Object;
    }

    private static Mock<IScheduler> DeletingScheduler()
    {
        var scheduler = new Mock<IScheduler>();
        scheduler.Setup(x => x.DeleteJob(It.IsAny<JobKey>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        return scheduler;
    }

    private static void VerifyWarning(Fixture fixture, string message, Times times)
    {
        fixture.MockLogger.Verify(
            x =>
                x.Log(
                    LogLevel.Warning,
                    It.IsAny<EventId>(),
                    It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains(message)),
                    It.IsAny<Exception?>(),
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                ),
            times
        );
    }

    private static Mock<IHubContext<THub, T>> MockHubContextFactory<THub, T>()
        where THub : Hub<T>
        where T : class
    {
        var mockEntityUpdateClient = new Mock<T>();
        var mockClients = new Mock<IHubClients<T>>();
        mockClients.Setup(c => c.Group(It.IsAny<string>())).Returns(mockEntityUpdateClient.Object);

        var mockHubContext = new Mock<IHubContext<THub, T>>();
        mockHubContext.Setup(h => h.Clients).Returns(mockClients.Object);

        return mockHubContext;
    }

    private static string CreateValidTraceParent()
    {
        using var activity = new Activity(nameof(DeploymentPipelinePollingJobTest));
        activity.SetIdFormat(ActivityIdFormat.W3C);
        activity.Start();
        var traceParent = activity.Id;
        if (string.IsNullOrWhiteSpace(traceParent))
        {
            throw new InvalidOperationException("Expected a non-empty W3C activity id.");
        }

        return traceParent;
    }
}
