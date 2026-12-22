using Altinn.Studio.Common.Telemetry;
using Altinn.Studio.Designer.Hubs;
using Altinn.Studio.Designer.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace Altinn.Studio.Designer.Hosting;

internal static class TelemetryExtensions
{
    public static WebApplicationBuilder AddOpenTelemetry(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<OpenTelemetryLoggerOptions>(options => options.IncludeScopes = true);

        builder
            .Services.AddAltinnStudioOpenTelemetry(
                builder.Configuration,
                new AltinnStudioOpenTelemetryOptions
                {
                    InstrumentationName = ServiceTelemetry.MeterName,
                    ServiceAssembly = typeof(TelemetryExtensions).Assembly,
                    ExcludeRequestFromTraces = HubsEndpointExtensions.IsHubConnection,
                    EnrichRequestSpan = RootSpan.Enrich,
                    SpanProcessors = [new SecretUrlPath.Processor(), new RootSpan.JobErrorTypeProcessor()],
                }
            )
            .WithTracing(tracing =>
                tracing
                    .AddEntityFrameworkCoreInstrumentation()
                    .AddQuartzInstrumentation(options => options.Enrich = RootSpan.EnrichJobRun)
            );

        return builder;
    }
}
