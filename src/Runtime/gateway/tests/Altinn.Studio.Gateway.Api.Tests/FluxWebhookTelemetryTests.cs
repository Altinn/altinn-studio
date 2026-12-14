using System.Diagnostics;
using System.Net;
using Altinn.Studio.Common.Telemetry;
using Altinn.Studio.Gateway.Api.Clients.K8s;
using Altinn.Studio.Gateway.Api.Endpoints.Internal;
using Altinn.Studio.Gateway.Api.Endpoints.Internal.Contracts;
using Altinn.Studio.Gateway.Api.Telemetry;
using k8s;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Altinn.Studio.Gateway.Api.Tests;

/// <summary>
/// Each relevant Flux event is counted once in altinn.gateway.deploy_events, with error.type when Designer didn't get
/// it, and the webhook's span says the same.
/// </summary>
public sealed class FluxWebhookTelemetryTests : IDisposable
{
    private const string ServiceOwnerApp = "ttd-my-app-staging";

    private readonly MetricRecorder _metrics = new();
    private readonly ActivitySource _testSource = new("flux-webhook-telemetry-tests");
    private readonly ActivityListener _activityListener;
    private readonly List<Activity> _spans = [];
    private int _designerRequests;
    private string? _designerRequestBody;

    public FluxWebhookTelemetryTests()
    {
        _activityListener = new ActivityListener
        {
            ShouldListenTo = source => source == _testSource || source.Name == ServiceTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (_spans)
                {
                    _spans.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(_activityListener);
    }

    public void Dispose()
    {
        _activityListener.Dispose();
        _testSource.Dispose();
        _metrics.Dispose();
    }

    [Fact]
    public async Task DesignerGetsTheEvent_CountsItWithoutErrorTypeAndTagsTheWebhookSpan()
    {
        using var webhookSpan = StartWebhookSpan();

        await Handle(FluxEventFor(ServiceOwnerApp), HttpStatusCode.NotFound, HttpStatusCode.OK);

        var measurement = Assert.Single(_metrics.Measurements);
        Assert.Equal(GatewayMetrics.DeployEventsMetricName, measurement.Name);
        Assert.Equal(
            new Dictionary<string, object?>
            {
                [ServiceTelemetry.Attributes.FluxReason] = "UpgradeSucceeded",
                [ServiceTelemetry.Attributes.OriginEnvironment] = "staging",
            },
            measurement.Tags
        );
        Assert.Equal("my-app", webhookSpan.GetTagItem(AltinnAttributes.App));
        Assert.Equal("staging", webhookSpan.GetTagItem(ServiceTelemetry.Attributes.OriginEnvironment));
        Assert.Equal(ActivityStatusCode.Unset, webhookSpan.Status);
    }

    [Fact]
    public async Task DesignerRejectsTheEvent_CountsItWithTheStatusCode()
    {
        using var webhookSpan = StartWebhookSpan();

        var result = await Handle(FluxEventFor(ServiceOwnerApp), HttpStatusCode.NotFound, HttpStatusCode.Unauthorized);

        Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok>(result);
        var measurement = Assert.Single(_metrics.Measurements);
        Assert.Equal("401", measurement.Tags[ServiceTelemetry.Attributes.ErrorType]);
        Assert.Equal("staging", measurement.Tags[ServiceTelemetry.Attributes.OriginEnvironment]);
        Assert.Equal(ActivityStatusCode.Error, webhookSpan.Status);
        Assert.Equal("401", webhookSpan.GetTagItem(ServiceTelemetry.Attributes.ErrorType));
    }

    [Fact]
    public async Task HelmReleaseNamesNoApp_CountsItAsUnresolved()
    {
        using var webhookSpan = StartWebhookSpan();

        await Handle(FluxEventFor("not-a-release-name"), HttpStatusCode.NotFound, HttpStatusCode.OK);

        var measurement = Assert.Single(_metrics.Measurements);
        Assert.Equal(
            new Dictionary<string, object?>
            {
                [ServiceTelemetry.Attributes.FluxReason] = "UpgradeSucceeded",
                [ServiceTelemetry.Attributes.ErrorType] = ServiceTelemetry.ErrorTypes.HelmReleaseUnresolved,
            },
            measurement.Tags
        );
        Assert.Equal(ActivityStatusCode.Error, webhookSpan.Status);
    }

    [Fact]
    public async Task KubernetesApiFails_CountsItWithTheExceptionTypeAndFailsTheRequest()
    {
        using var webhookSpan = StartWebhookSpan();

        await Assert.ThrowsAnyAsync<Exception>(() =>
            Handle(FluxEventFor(ServiceOwnerApp), HttpStatusCode.Forbidden, HttpStatusCode.OK)
        );

        var measurement = Assert.Single(_metrics.Measurements);
        Assert.Equal("k8s.Autorest.HttpOperationException", measurement.Tags[ServiceTelemetry.Attributes.ErrorType]);
        Assert.Equal(ActivityStatusCode.Error, webhookSpan.Status);
    }

    [Fact]
    public async Task HelmReleaseCarriesTheDeploysTrace_ContinuesItWithTheCorrelationKeysOnBothSpans()
    {
        var deployTrace = ActivityContext.Parse("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01", null);
        using var webhookSpan = StartWebhookSpan();

        await Handle(
            FluxEventFor(ServiceOwnerApp),
            HttpStatusCode.OK,
            HttpStatusCode.OK,
            kubernetesBody: HelmReleaseJson(
                buildId: "12345",
                traceParent: "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01"
            )
        );

        var consumerSpan = DeploySpan(deployTrace.TraceId);
        Assert.Equal(ActivityKind.Consumer, consumerSpan.Kind);
        Assert.Equal(deployTrace.TraceId, consumerSpan.TraceId);
        Assert.Equal(deployTrace.SpanId, consumerSpan.ParentSpanId);
        Assert.Equal(webhookSpan.Context, Assert.Single(consumerSpan.Links).Context);
        foreach (var span in new[] { webhookSpan, consumerSpan })
        {
            Assert.Equal("my-app", span.GetTagItem(AltinnAttributes.App));
            Assert.Equal("staging", span.GetTagItem(ServiceTelemetry.Attributes.OriginEnvironment));
            Assert.Equal("12345", span.GetTagItem(AltinnAttributes.AppDeployBuildId));
            Assert.Equal("UpgradeSucceeded", span.GetTagItem(ServiceTelemetry.Attributes.FluxReason));
        }
    }

    [Theory]
    [InlineData("UninstallSucceeded")]
    [InlineData("UninstallFailed")]
    public async Task UninstallWhileTheHelmReleaseIsKept_IsCountedAsSkippedAndNotPassedOn(string reason)
    {
        using var webhookSpan = StartWebhookSpan();

        var result = await Handle(
            FluxEventFor(ServiceOwnerApp, reason, uid: "uid-1"),
            HttpStatusCode.OK,
            HttpStatusCode.NotFound,
            kubernetesBody: HelmReleaseJson(buildId: "12345", uid: "uid-1")
        );

        Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok>(result);
        Assert.Equal(0, _designerRequests);
        var measurement = Assert.Single(_metrics.Measurements);
        Assert.Equal(
            new Dictionary<string, object?>
            {
                [ServiceTelemetry.Attributes.FluxReason] = reason,
                [ServiceTelemetry.Attributes.OriginEnvironment] = "staging",
                [ServiceTelemetry.Attributes.DeployEventSkipped] = "release_not_deleted",
            },
            measurement.Tags
        );
        Assert.Equal(ActivityStatusCode.Unset, webhookSpan.Status);
        Assert.Equal("release_not_deleted", webhookSpan.GetTagItem(ServiceTelemetry.Attributes.DeployEventSkipped));
        Assert.Equal("12345", webhookSpan.GetTagItem(AltinnAttributes.AppDeployBuildId));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "UninstallSucceeded", "succeeded")]
    [InlineData(HttpStatusCode.OK, "UninstallFailed", "failed: timed out")]
    [InlineData(HttpStatusCode.NotFound, "UninstallSucceeded", "succeeded")]
    public async Task RemediationUninstallThatArrivesWhenTheHelmReleaseIsBeingDeletedOrGone_IsNotPassedOn(
        HttpStatusCode kubernetesStatus,
        string reason,
        string outcome
    )
    {
        using var webhookSpan = StartWebhookSpan();

        await Handle(
            FluxEventFor(
                ServiceOwnerApp,
                reason,
                message: $"Helm uninstall remediation for release default/my-app with chart deployment@3.12.0 {outcome}"
            ),
            kubernetesStatus,
            HttpStatusCode.OK,
            kubernetesBody: HelmReleaseJson(buildId: "12345", deletionTimestamp: "2026-12-03T08:00:00Z")
        );

        Assert.Equal(0, _designerRequests);
        var measurement = Assert.Single(_metrics.Measurements);
        Assert.Equal("remediation", measurement.Tags[ServiceTelemetry.Attributes.DeployEventSkipped]);
        Assert.Equal("remediation", webhookSpan.GetTagItem(ServiceTelemetry.Attributes.DeployEventSkipped));
    }

    [Fact]
    public async Task UninstallOfAHelmReleaseThatAnotherOfTheSameNameReplaced_IsPassedOn()
    {
        await Handle(
            FluxEventFor(ServiceOwnerApp, "UninstallSucceeded", uid: "uid-of-the-deleted-one"),
            HttpStatusCode.OK,
            HttpStatusCode.OK,
            kubernetesBody: HelmReleaseJson(buildId: "12345", uid: "uid-of-the-new-one")
        );

        Assert.Equal(1, _designerRequests);
        var measurement = Assert.Single(_metrics.Measurements);
        Assert.DoesNotContain(ServiceTelemetry.Attributes.DeployEventSkipped, measurement.Tags.Keys);
    }

    [Fact]
    public async Task UninstallWhileTheHelmReleaseIsBeingDeleted_IsPassedOn()
    {
        await Handle(
            FluxEventFor(ServiceOwnerApp, "UninstallSucceeded"),
            HttpStatusCode.OK,
            HttpStatusCode.OK,
            kubernetesBody: HelmReleaseJson(buildId: "12345", deletionTimestamp: "2026-12-03T08:00:00Z")
        );

        Assert.Equal(1, _designerRequests);
        var measurement = Assert.Single(_metrics.Measurements);
        Assert.DoesNotContain(ServiceTelemetry.Attributes.DeployEventSkipped, measurement.Tags.Keys);
    }

    [Fact]
    public async Task UninstallOfADeletedHelmRelease_IsPassedOn()
    {
        await Handle(FluxEventFor(ServiceOwnerApp, "UninstallSucceeded"), HttpStatusCode.NotFound, HttpStatusCode.OK);

        Assert.Equal(1, _designerRequests);
        var measurement = Assert.Single(_metrics.Measurements);
        Assert.DoesNotContain(ServiceTelemetry.Attributes.DeployEventSkipped, measurement.Tags.Keys);
    }

    [Fact]
    public async Task InstallFailedWhileTheHelmReleaseIsKept_IsPassedOn()
    {
        await Handle(
            FluxEventFor(ServiceOwnerApp, "InstallFailed"),
            HttpStatusCode.OK,
            HttpStatusCode.OK,
            kubernetesBody: HelmReleaseJson(buildId: "12345")
        );

        Assert.Equal(1, _designerRequests);
    }

    [Fact]
    public async Task InstallFailedThatFluxRetriesWithoutLimit_TellsDesignerItWillRetry()
    {
        using var webhookSpan = StartWebhookSpan();

        await Handle(
            FluxEventFor(ServiceOwnerApp, "InstallFailed", uid: "uid-1"),
            HttpStatusCode.OK,
            HttpStatusCode.OK,
            kubernetesBody: HelmReleaseJson(buildId: "12345", uid: "uid-1", installRetries: -1)
        );

        Assert.Equal(1, _designerRequests);
        Assert.True(WillRetryInDesignerRequest());
        var measurement = Assert.Single(_metrics.Measurements);
        Assert.True(measurement.Tags[ServiceTelemetry.Attributes.DeployEventWillRetry] is true);
        Assert.DoesNotContain(ServiceTelemetry.Attributes.ErrorType, measurement.Tags.Keys);
        Assert.True(webhookSpan.GetTagItem(ServiceTelemetry.Attributes.DeployEventWillRetry) is true);
    }

    // Flux stops after a limited number of retries, the HelmRelease is going away, another one has its name, or it is
    // suspended.
    [Theory]
    [InlineData("InstallFailed", 1, null, "uid-1", false)]
    [InlineData("InstallFailed", null, null, "uid-1", false)]
    [InlineData("InstallFailed", -1, "2026-12-03T08:00:00Z", "uid-1", false)]
    [InlineData("InstallFailed", -1, null, "uid-of-the-new-one", false)]
    [InlineData("InstallFailed", -1, null, "uid-1", true)]
    [InlineData("UpgradeFailed", -1, null, "uid-1", false)]
    public async Task FailureThatEndsTheDeploy_TellsDesignerItWontRetry(
        string reason,
        int? installRetries,
        string? deletionTimestamp,
        string helmReleaseUid,
        bool suspended
    )
    {
        await Handle(
            FluxEventFor(ServiceOwnerApp, reason, uid: "uid-1"),
            HttpStatusCode.OK,
            HttpStatusCode.OK,
            kubernetesBody: HelmReleaseJson(
                buildId: "12345",
                deletionTimestamp: deletionTimestamp,
                uid: helmReleaseUid,
                installRetries: installRetries,
                suspended: suspended
            )
        );

        Assert.Equal(1, _designerRequests);
        Assert.False(WillRetryInDesignerRequest());
        var measurement = Assert.Single(_metrics.Measurements);
        Assert.DoesNotContain(ServiceTelemetry.Attributes.DeployEventWillRetry, measurement.Tags.Keys);
    }

    [Fact]
    public async Task EventThatIsNoInstallUpgradeOrUninstall_IsNotCounted()
    {
        await Handle(
            FluxEventFor(ServiceOwnerApp, reason: "ReconciliationSucceeded"),
            HttpStatusCode.OK,
            HttpStatusCode.OK
        );

        Assert.Empty(_metrics.Measurements);
    }

    private async Task<IResult> Handle(
        FluxEvent fluxEvent,
        HttpStatusCode kubernetesStatus,
        HttpStatusCode designerStatus,
        string kubernetesBody = "{}"
    )
    {
        using var kubernetes = new Kubernetes(
            new KubernetesClientConfiguration { Host = "http://kubernetes.test" },
            new StubHandler(kubernetesStatus, kubernetesBody)
        );
        using var designerHandler = new StubHandler(designerStatus);
        try
        {
            return await FluxWebhookEndpoints.HandleFluxWebhook(
                fluxEvent,
                new HelmReleaseClient(kubernetes),
                new StubHttpClientFactory(designerHandler),
                new StubHostEnvironment(),
                new GatewayMetrics(_metrics.MeterFactory),
                NullLogger<Program>.Instance,
                TestContext.Current.CancellationToken
            );
        }
        finally
        {
            _designerRequests = designerHandler.Requests;
            _designerRequestBody = designerHandler.LastRequestBody;
        }
    }

    private bool WillRetryInDesignerRequest()
    {
        Assert.NotNull(_designerRequestBody);
        using var body = System.Text.Json.JsonDocument.Parse(_designerRequestBody);
        return body.RootElement.GetProperty("WillRetry").GetBoolean();
    }

    // The webhook's server span, which the handler finds as the current activity.
    private Activity StartWebhookSpan() =>
        _testSource.StartActivity("POST /api/v1/flux/webhook")
        ?? throw new InvalidOperationException("The test's activity source has no listener.");

    // The listener sees every test's spans, so this one finds its own by trace.
    private Activity DeploySpan(ActivityTraceId traceId)
    {
        lock (_spans)
        {
            return Assert.Single(
                _spans,
                span => span.TraceId == traceId && span.OperationName == "FluxWebhook.ProcessEvent"
            );
        }
    }

    private static string HelmReleaseJson(
        string buildId,
        string traceParent = "",
        string? deletionTimestamp = null,
        string uid = "uid-1",
        int? installRetries = null,
        bool suspended = false
    )
    {
        string suspend = suspended ? "true" : "false";
        string spec = installRetries is null
            ? ""
            : $"\"spec\": {{ \"suspend\": {suspend}, \"install\": {{ \"remediation\": {{ \"retries\": {installRetries} }} }} }},";
        return $$"""
            {
              {{spec}}
              "metadata": {
                "uid": "{{uid}}",
                {{(deletionTimestamp is null ? "" : $"\"deletionTimestamp\": \"{deletionTimestamp}\",")}}
                "labels": {
                  "{{StudioLabels.BuildId}}": "{{buildId}}",
                  "{{StudioLabels.SourceEnvironment}}": "staging",
                  "{{StudioLabels.Org}}": "ttd",
                  "{{StudioLabels.App}}": "my-app"
                },
                "annotations": { "{{StudioLabels.TraceParent}}": "{{traceParent}}" }
              }
            }
            """;
    }

    private static FluxEvent FluxEventFor(
        string helmReleaseName,
        string reason = "UpgradeSucceeded",
        string message = "message",
        string? uid = null
    ) =>
        new()
        {
            InvolvedObject = new ObjectReference
            {
                Kind = "HelmRelease",
                Name = helmReleaseName,
                Namespace = "default",
                Uid = uid,
            },
            Severity = EventSeverity.Info,
            Timestamp = DateTimeOffset.UnixEpoch,
            Message = message,
            Reason = reason,
            ReportingController = "helm-controller",
        };

    /// <summary>
    /// Answers every request with one status code and body, without sending it anywhere.
    /// </summary>
    private sealed class StubHandler(HttpStatusCode statusCode, string body = "{}") : DelegatingHandler
    {
        public int Requests { get; private set; }

        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Requests++;
            if (request.Content is not null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }
            return new HttpResponseMessage(statusCode)
            {
                RequestMessage = request,
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(handler, disposeHandler: false) { BaseAddress = new Uri("http://designer.test/") };
    }

    private sealed class StubHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "tt02";
        public string ApplicationName { get; set; } = "gateway";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
