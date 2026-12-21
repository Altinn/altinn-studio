using System.Diagnostics;
using Altinn.Studio.Common.Telemetry;
using Altinn.Studio.Gateway.Api.Endpoints.Public;
using Altinn.Studio.Gateway.Api.Telemetry;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace Altinn.Studio.Gateway.Api.Hosting;

internal static class OpenTelemetryExtensions
{
    public static WebApplicationBuilder AddOpenTelemetry(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<OpenTelemetryLoggerOptions>(options => options.IncludeScopes = true);

        builder
            .Services.AddAltinnStudioOpenTelemetry(builder.Configuration, TelemetryOptions)
            .WithTracing(tracing => tracing.AddProcessor(new AlwaysSampleProcessor()));

        return builder;
    }

    internal static AltinnStudioOpenTelemetryOptions TelemetryOptions =>
        new()
        {
            InstrumentationName = ServiceTelemetry.Name,
            ServiceAssembly = typeof(OpenTelemetryExtensions).Assembly,
            ExcludeRequestFromTraces = HealthEndpoints.IsHealthCheck,
            EnrichRequestSpan = RequestTelemetry.Enrich,
        };

    /// <summary>
    /// Keeps every trace the gateway takes part in. Its callers are Designer, Flux and Grafana, at a low rate, and a
    /// trace often continues one of Designer's, such as a deploy, which this cluster's sampler can't see.
    /// </summary>
    private sealed class AlwaysSampleProcessor : BaseProcessor<Activity>
    {
        public override void OnStart(Activity data) => data.SetAlwaysSample();
    }
}
