using System.Text.Json;
using Altinn.Studio.Gateway.Api.Tests.Models;
using k8s;
using k8s.Models;

namespace Altinn.Studio.Gateway.Api.Tests;

/// <summary>
/// Integration tests that verify Flux notification events are correctly delivered to the webhook endpoint.
/// These tests require a running kind cluster with notification-controller installed.
/// </summary>
[Trait("Category", "Kubernetes")]
public sealed class FluxEventIntegrationTests : IAsyncLifetime
{
    private const string TestNamespace = "default";
    private static readonly TimeSpan FluxEventTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan FluxEventPollInterval = TimeSpan.FromSeconds(1);

    private readonly IKubernetes _client;
    private readonly List<string> _helmReleasesToCleanup = [];

    public FluxEventIntegrationTests()
    {
        _client = KindKubernetesClient.Create();
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var name in _helmReleasesToCleanup)
        {
            try
            {
                await _client.CustomObjects.DeleteNamespacedCustomObjectAsync(
                    group: FluxApi.HelmReleaseGroup,
                    version: FluxApi.V2,
                    namespaceParameter: TestNamespace,
                    plural: FluxApi.HelmReleasePlural,
                    name: name
                );
            }
            catch
            {
                // Best effort cleanup
            }
        }

        _client.Dispose();
    }

    [Fact]
    public async Task FluxWebhook_WhenHelmReleaseCreated_ReceivesEvent()
    {
        var ct = TestContext.Current.CancellationToken;
        var (helmReleaseName, _) = await CreateMetricsServerHelmReleaseAsync(new HelmReleaseInstall(), ct);

        await WaitForHelmReleaseReasonAsync(helmReleaseName, "InstallFailed", ct);

        // The webhook should log the InstallFailed event after Flux notification-controller delivers it.
        await WaitForGatewayLogAsync($"Received Flux event: InstallFailed for HelmRelease/{helmReleaseName}", ct);
    }

    [Fact]
    public async Task FluxWebhook_WhenAFailedInstallIsUninstalledToRetry_DoesNotPassTheUninstallOn()
    {
        var ct = TestContext.Current.CancellationToken;
        // As for apps: helm-controller uninstalls each failed install and tries again, without a limit.
        var (_, appName) = await CreateMetricsServerHelmReleaseAsync(
            new HelmReleaseInstall { Remediation = new HelmReleaseInstallRemediation { Retries = -1 } },
            ct
        );

        await WaitForGatewayLogAsync(
            $"Not passing on UninstallSucceeded for ttd/{appName}, which ends no undeploy: remediation",
            ct
        );
    }

    [Fact]
    public async Task FluxWebhook_WhenADeletedHelmReleaseIsUninstalled_PassesTheUninstallOn()
    {
        var ct = TestContext.Current.CancellationToken;
        var (helmReleaseName, appName) = await CreateMetricsServerHelmReleaseAsync(
            new HelmReleaseInstall { DisableWait = true },
            ct
        );
        await WaitForHelmReleaseReasonAsync(helmReleaseName, "InstallSucceeded", ct);
        // The install's event is passed on first, so that the log of passing on that follows the uninstall's event is
        // the uninstall's.
        await WaitForGatewayLogsAsync(
            logs => PassedOn(logs, $"Received Flux event: InstallSucceeded for HelmRelease/{helmReleaseName}", appName),
            $"the install of HelmRelease/{helmReleaseName} passed on",
            ct
        );

        await _client.CustomObjects.DeleteNamespacedCustomObjectAsync(
            group: FluxApi.HelmReleaseGroup,
            version: FluxApi.V2,
            namespaceParameter: TestNamespace,
            plural: FluxApi.HelmReleasePlural,
            name: helmReleaseName,
            cancellationToken: ct
        );

        var logs = await WaitForGatewayLogsAsync(
            logs =>
                PassedOn(logs, $"Received Flux event: UninstallSucceeded for HelmRelease/{helmReleaseName}", appName),
            $"the uninstall of HelmRelease/{helmReleaseName} passed on",
            ct
        );
        Assert.DoesNotContain($"Not passing on UninstallSucceeded for ttd/{appName}", logs, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether the gateway logged that it passed an event on to Designer after it logged receiving it. Designer may not
    /// run in the test cluster, so passing it on can fail.
    /// </summary>
    private static bool PassedOn(string logs, string received, string appName)
    {
        int receivedAt = logs.IndexOf(received, StringComparison.Ordinal);
        return receivedAt >= 0
            && (
                logs.IndexOf(
                    $"Successfully sent deploy event to Designer for ttd/{appName}",
                    receivedAt,
                    StringComparison.Ordinal
                ) >= 0
                || logs.IndexOf($"Failed to send deploy event for ttd/{appName}", receivedAt, StringComparison.Ordinal)
                    >= 0
            );
    }

    /// <summary>
    /// Creates a HelmRelease of the metrics-server chart, which flux-system already has a HelmRepository for. Its pods
    /// never become ready in the test cluster, so an install that waits for them fails after 10 seconds.
    /// </summary>
    private async Task<(string HelmReleaseName, string AppName)> CreateMetricsServerHelmReleaseAsync(
        HelmReleaseInstall install,
        CancellationToken ct
    )
    {
        var org = "ttd";
        var appName = "app-" + Guid.NewGuid().ToString("N")[..5];
        // Named as the deploy pipeline names them, so that the gateway finds the same app from the name alone when the
        // HelmRelease is already gone.
        var helmReleaseName = $"{org}-{appName}-staging";
        _helmReleasesToCleanup.Add(helmReleaseName);
        install.Timeout ??= "10s";

        var helmRelease = new HelmRelease
        {
            Metadata = new V1ObjectMeta
            {
                Name = helmReleaseName,
                NamespaceProperty = TestNamespace,
                Labels = new Dictionary<string, string>
                {
                    ["altinn.studio/managed-by"] = "altinn-studio",
                    ["altinn.studio/build-id"] = "12345",
                    ["altinn.studio/source-environment"] = "staging",
                    ["altinn.studio/org"] = org,
                    ["altinn.studio/app"] = appName,
                },
            },
            Spec = new HelmReleaseSpec
            {
                Interval = "5m",
                Timeout = "10s",
                Install = install,
                Chart = new HelmChartTemplate
                {
                    Spec = new HelmChartTemplateSpec
                    {
                        Chart = "metrics-server",
                        Version = "3.x",
                        SourceRef = new CrossNamespaceObjectReference
                        {
                            Kind = "HelmRepository",
                            Name = "metrics-server",
                            Namespace = FluxApi.FluxSystemNamespace,
                        },
                    },
                },
                // The APIService is cluster-wide and has a fixed name, so releases of the chart would conflict on it.
                Values = new System.Text.Json.Nodes.JsonObject
                {
                    ["apiService"] = new System.Text.Json.Nodes.JsonObject { ["create"] = false },
                },
            },
        };

        await _client.CustomObjects.CreateNamespacedCustomObjectAsync(
            body: helmRelease,
            group: FluxApi.HelmReleaseGroup,
            version: FluxApi.V2,
            namespaceParameter: TestNamespace,
            plural: FluxApi.HelmReleasePlural,
            cancellationToken: ct
        );

        return (helmReleaseName, appName);
    }

    private async Task WaitForHelmReleaseReasonAsync(string helmReleaseName, string reason, CancellationToken ct)
    {
        var deadline = TimeProvider.System.GetUtcNow() + FluxEventTimeout;
        string? lastStatus = null;

        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            var result = await _client.CustomObjects.GetNamespacedCustomObjectAsync(
                group: FluxApi.HelmReleaseGroup,
                version: FluxApi.V2,
                namespaceParameter: TestNamespace,
                plural: FluxApi.HelmReleasePlural,
                name: helmReleaseName,
                cancellationToken: ct
            );

            if (result is JsonElement element)
            {
                lastStatus = DescribeHelmReleaseStatus(element);
                if (HelmReleaseHasReason(element, reason))
                {
                    return;
                }
            }

            await Task.Delay(FluxEventPollInterval, ct);
        }

        throw new TimeoutException(
            $"Timed out waiting for HelmRelease/{helmReleaseName} reason {reason}. Last status: {lastStatus ?? "<none>"}"
        );
    }

    private async Task<string> WaitForGatewayLogAsync(string expectedLogEntry, CancellationToken ct)
    {
        var logs = await WaitForGatewayLogsAsync(
            logs => logs.Contains(expectedLogEntry, StringComparison.Ordinal),
            $"gateway log entry '{expectedLogEntry}'",
            ct
        );
        Assert.Contains(expectedLogEntry, logs, StringComparison.Ordinal);
        return logs;
    }

    private async Task<string> WaitForGatewayLogsAsync(
        Func<string, bool> condition,
        string description,
        CancellationToken ct
    )
    {
        var deadline = TimeProvider.System.GetUtcNow() + FluxEventTimeout;
        string? lastLogs = null;

        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            lastLogs = await ReadGatewayLogsAsync(ct);
            if (condition(lastLogs))
            {
                return lastLogs;
            }

            await Task.Delay(FluxEventPollInterval, ct);
        }

        throw new TimeoutException($"Timed out waiting for {description}. Last logs: {lastLogs ?? "<none>"}");
    }

    private async Task<string> ReadGatewayLogsAsync(CancellationToken ct)
    {
        var pods = await _client.CoreV1.ListNamespacedPodAsync(
            namespaceParameter: "runtime-gateway",
            labelSelector: "app=gateway",
            cancellationToken: ct
        );

        var gatewayPod = pods.Items.FirstOrDefault();
        Assert.NotNull(gatewayPod);

        // Read logs from the gateway pod
        await using var logStream = await _client.CoreV1.ReadNamespacedPodLogAsync(
            name: gatewayPod.Metadata.Name,
            namespaceParameter: "runtime-gateway",
            container: "gateway",
            sinceSeconds: 120,
            cancellationToken: ct
        );

        using var reader = new StreamReader(logStream);
        return await reader.ReadToEndAsync(ct);
    }

    private static bool HelmReleaseHasReason(JsonElement element, string reason)
    {
        if (
            !element.TryGetProperty("status", out var status)
            || !status.TryGetProperty("conditions", out var conditions)
            || conditions.ValueKind != JsonValueKind.Array
        )
        {
            return false;
        }

        foreach (var condition in conditions.EnumerateArray())
        {
            if (condition.TryGetProperty("reason", out var conditionReason) && conditionReason.GetString() == reason)
            {
                return true;
            }
        }

        return false;
    }

    private static string? DescribeHelmReleaseStatus(JsonElement element)
    {
        return element.TryGetProperty("status", out var status) ? status.GetRawText() : null;
    }

    [Fact]
    public async Task NotificationController_IsRunning()
    {
        var ct = TestContext.Current.CancellationToken;
        var deployment = await _client.AppsV1.ReadNamespacedDeploymentAsync(
            name: "notification-controller",
            namespaceParameter: FluxApi.FluxSystemNamespace,
            cancellationToken: ct
        );

        Assert.NotNull(deployment);
        Assert.Equal(1, deployment.Status.ReadyReplicas);
    }

    [Fact]
    public async Task FluxAlert_IsConfigured()
    {
        var ct = TestContext.Current.CancellationToken;
        var alert = await _client.CustomObjects.GetNamespacedCustomObjectAsync(
            group: FluxApi.NotificationGroup,
            version: FluxApi.V1Beta3,
            namespaceParameter: FluxApi.FluxSystemNamespace,
            plural: FluxApi.AlertsPlural,
            name: "helm-releases",
            cancellationToken: ct
        );

        Assert.NotNull(alert);
    }

    [Fact]
    public async Task FluxProvider_IsConfigured()
    {
        var ct = TestContext.Current.CancellationToken;
        var provider = await _client.CustomObjects.GetNamespacedCustomObjectAsync(
            group: FluxApi.NotificationGroup,
            version: FluxApi.V1Beta3,
            namespaceParameter: FluxApi.FluxSystemNamespace,
            plural: FluxApi.ProvidersPlural,
            name: "generic-webhook",
            cancellationToken: ct
        );

        Assert.NotNull(provider);
    }
}
