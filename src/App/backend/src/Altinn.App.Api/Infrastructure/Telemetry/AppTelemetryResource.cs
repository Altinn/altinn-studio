using OpenTelemetry.Resources;

namespace Altinn.App.Api.Infrastructure.Telemetry;

/// <summary>
/// The resource every signal of an app carries, as <c>docs/observability.md</c> asks of every service.
/// </summary>
internal static class AppTelemetryResource
{
    /// <summary>
    /// <c>service.version</c> when the runtime gives the app no version, as in a local run.
    /// </summary>
    internal const string LocalServiceVersion = "dev";

    /// <summary>
    /// <c>service.instance.id</c>, unless the deployment sets one: a UUID per process, so a restart in the same pod
    /// gets a new one. It identifies a process, not an Altinn instance.
    /// </summary>
    internal static string InstanceId { get; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Builds the resource from the libraries' defaults, then lets <c>OTEL_SERVICE_NAME</c> and
    /// <c>OTEL_RESOURCE_ATTRIBUTES</c> override them, so that the runtime's <c>k8s.pod.uid</c> and anything else it
    /// sets reach the collectors.
    /// </summary>
    /// <param name="resource">The SDK's resource builder.</param>
    /// <param name="serviceOwner">The app's org, such as <c>ttd</c>.</param>
    /// <param name="app">The app's name without the org.</param>
    /// <param name="appVersion">The app's version from the runtime, if any.</param>
    internal static ResourceBuilder Configure(
        ResourceBuilder resource,
        string serviceOwner,
        string app,
        string? appVersion
    )
    {
        // service.name is the app's name without the org, as v8's Application Insights role name was, so that
        // cloud_RoleName and every query on it stay the same. No service.namespace: Application Insights would then
        // name the role "<namespace>.<name>".
        return resource
            .AddService(
                serviceName: app,
                serviceVersion: string.IsNullOrWhiteSpace(appVersion) ? LocalServiceVersion : appVersion,
                autoGenerateServiceInstanceId: false,
                serviceInstanceId: InstanceId
            )
            .AddAttributes([
                new(Core.Features.Telemetry.InternalLabels.ServiceOwner, serviceOwner),
                new(Core.Features.Telemetry.InternalLabels.App, app),
            ])
            // Detected again after the defaults above, so that the deployment's values win.
            .AddEnvironmentVariableDetector()
            // Except the libraries' own version, which only the libraries know for certain.
            .AddAttributes([
                new(Core.Features.Telemetry.InternalLabels.AppLibVersion, Core.Features.Telemetry.LibraryVersion),
            ]);
    }
}
