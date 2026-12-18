using System.Diagnostics;
using Altinn.App.Api.Extensions;
using Altinn.App.Core.Internal.ProvisionedSecrets;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Altinn.App.Api.Infrastructure.Health;

/// <summary>
/// <para>The paths the runtime checks the app's health on, as runtime version 9's contract names them, and which
/// health checks each one runs. An app's own health check reaches a probe only when the app tags it <c>ready</c> or
/// <c>live</c>, as in <c>AddCheck("database", ..., tags: ["ready"])</c>.</para>
/// <list type="bullet">
/// <item><description><see cref="Startup"/>: the app has started. The runtime holds off the other checks until it
/// passes.</description></item>
/// <item><description><see cref="Ready"/>: the app has started, in a deployed app every file the libraries host is
/// there and usable, and every check the app tags <c>ready</c> passes. The runtime sends the app traffic only while it
/// passes.</description></item>
/// <item><description><see cref="Live"/>: every check the app tags <c>live</c> passes, and the process answers. The
/// runtime restarts the app when it fails, and a restart mends no dependency, so the libraries add no check to
/// it.</description></item>
/// <item><description><see cref="Health"/>: every check the app adds, tagged or not, and none of the libraries', for
/// whatever else calls it.</description></item>
/// </list>
/// </summary>
internal static class HealthPaths
{
    /// <summary>The path that passes once the app has started.</summary>
    internal const string Startup = "/health/startup";

    /// <summary>The path that passes while the app can take traffic.</summary>
    internal const string Ready = "/health/ready";

    /// <summary>The path that passes while the process answers.</summary>
    internal const string Live = "/health/live";

    /// <summary>The path that runs the app's own checks.</summary>
    internal const string Health = "/health";

    /// <summary>The tag of the checks only <see cref="Startup"/> and <see cref="Ready"/> run.</summary>
    internal const string StartupTag = "altinn-startup";

    /// <summary>The tag of the checks only <see cref="Ready"/> runs.</summary>
    internal const string ReadinessTag = "altinn-readiness";

    /// <summary>The tag of the app's own checks that <see cref="Ready"/> runs.</summary>
    internal const string AppReadyTag = "ready";

    /// <summary>The tag of the app's own checks that <see cref="Live"/> runs.</summary>
    internal const string AppLiveTag = "live";

    /// <summary>
    /// Adds the libraries' health checks, which only <see cref="Startup"/> and <see cref="Ready"/> run.
    /// </summary>
    /// <param name="services">The app's services.</param>
    private static void AddHealthChecks(IServiceCollection services) =>
        services
            .AddHealthChecks()
            .AddCheck<StartedHealthCheck>("started", tags: [StartupTag])
            .AddCheck<ProvisionedSecretsHealthCheck>("provisioned_secrets", tags: [ReadinessTag]);

    /// <summary>
    /// Adds the libraries' health checks, and answers <see cref="Startup"/>, <see cref="Ready"/> and
    /// <see cref="Live"/> through <see cref="ProbesStartupFilter"/>.
    /// </summary>
    /// <param name="services">The app's services.</param>
    internal static void Add(IServiceCollection services)
    {
        AddHealthChecks(services);
        services.TryAddEnumerable(ServiceDescriptor.Transient<IStartupFilter, ProbesStartupFilter>());
    }

    /// <summary>
    /// Answers <see cref="Startup"/>, <see cref="Ready"/> and <see cref="Live"/> ahead of the app's own middleware, so
    /// every app answers them whatever its pipeline, and no route of the app, such as <c>{org}/{app}</c>, takes them.
    /// </summary>
    /// <param name="app">The app.</param>
    internal static void UseProbes(IApplicationBuilder app)
    {
        // Exclude probes from traces and request metrics before any app middleware runs.
        app.Use(
            (context, next) =>
            {
                if (ServiceCollectionExtensions.IsProbe(context.Request))
                {
                    if (context.Features.Get<IHttpActivityFeature>()?.Activity is { } request)
                    {
                        request.IsAllDataRequested = false;
                        request.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
                    }

                    var metrics = context.Features.Get<IHttpMetricsTagsFeature>();
                    if (metrics is not null)
                    {
                        metrics.MetricsDisabled = true;
                    }
                }

                return next(context);
            }
        );
        app.UseHealthChecks(Startup, Runs(check => check.Tags.Contains(StartupTag)));
        app.UseHealthChecks(
            Ready,
            Runs(check =>
                check.Tags.Contains(StartupTag) || check.Tags.Contains(ReadinessTag) || check.Tags.Contains(AppReadyTag)
            )
        );
        app.UseHealthChecks(Live, Runs(check => check.Tags.Contains(AppLiveTag)));
    }

    /// <summary>
    /// Answers <see cref="Health"/> as before the three paths: every check without a tag of the libraries'.
    /// </summary>
    /// <param name="app">The app.</param>
    internal static void Use(IApplicationBuilder app) =>
        app.UseHealthChecks(
            Health,
            Runs(check => !check.Tags.Contains(StartupTag) && !check.Tags.Contains(ReadinessTag))
        );

    private static HealthCheckOptions Runs(Func<HealthCheckRegistration, bool> predicate) =>
        new() { Predicate = predicate };
}

/// <summary>
/// Puts <see cref="HealthPaths.UseProbes"/> in front of the app's own pipeline.
/// </summary>
internal sealed class ProbesStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            HealthPaths.UseProbes(app);
            next(app);
        };
}

/// <summary>
/// Passes once the host has started every hosted service, which includes the libraries' checks of the app's files and
/// configuration.
/// </summary>
/// <param name="lifetime">The host's lifetime.</param>
internal sealed class StartedHealthCheck(IHostApplicationLifetime lifetime) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default
    ) =>
        Task.FromResult(
            lifetime.ApplicationStarted.IsCancellationRequested
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("The app has not started.")
        );
}

/// <summary>
/// Fails while a deployed app waits for the platform to provision a file the libraries host, or holds one it cannot
/// use, and passes once every one is there and usable. See <see cref="ProvisionedSecretsWait"/>.
/// </summary>
/// <param name="wait">The files the app waits for.</param>
internal sealed class ProvisionedSecretsHealthCheck(ProvisionedSecretsWait wait) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default
    )
    {
        string? whyNotReady = wait.WhyNotReady();
        return Task.FromResult(
            whyNotReady is null ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy(whyNotReady)
        );
    }
}
