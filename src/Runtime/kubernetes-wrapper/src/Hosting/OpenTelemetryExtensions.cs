using Altinn.Studio.Common.Telemetry;

namespace Altinn.Studio.KubernetesWrapper.Hosting;

internal static class OpenTelemetryExtensions
{
    internal const string ServiceName = "kubernetes-wrapper";

    public static WebApplicationBuilder AddOpenTelemetry(this WebApplicationBuilder builder)
    {
        builder.Services.AddAltinnStudioOpenTelemetry(
            builder.Configuration,
            new AltinnStudioOpenTelemetryOptions
            {
                InstrumentationName = ServiceName,
                ServiceAssembly = typeof(OpenTelemetryExtensions).Assembly,
                DefaultServiceName = ServiceName,
            }
        );

        return builder;
    }
}
