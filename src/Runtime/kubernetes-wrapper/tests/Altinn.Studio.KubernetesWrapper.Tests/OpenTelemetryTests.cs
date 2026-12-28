using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace Altinn.Studio.KubernetesWrapper.Tests;

/// <summary>
/// The wrapper's telemetry, on the shared Altinn Studio setup.
/// </summary>
internal sealed class OpenTelemetryTests
{
    [Test]
    public async Task Resource_HasTheServiceTheProcessAndTheBuild()
    {
        await using var factory = new WebApplicationFactory<Program>();

        var attributes = factory
            .Services.GetRequiredService<TracerProvider>()
            .GetResource()
            .Attributes.ToDictionary(attribute => attribute.Key, attribute => attribute.Value);

        await Assert.That(attributes["service.name"]).IsEqualTo("kubernetes-wrapper");
        // The project's InformationalVersion, which the image build replaces with BUILD_VERSION.
        await Assert.That(attributes["service.version"]).IsEqualTo("dev");
        await Assert.That(Guid.TryParse(attributes["service.instance.id"] as string, out _)).IsTrue();
    }

    [Test]
    public async Task Logs_AreExportedAtWarningAndAbove()
    {
        await using var factory = new WebApplicationFactory<Program>();

        var rules = factory.Services.GetRequiredService<IOptions<LoggerFilterOptions>>().Value.Rules;

        await Assert
            .That(
                rules.Any(rule =>
                    rule.ProviderName == typeof(OpenTelemetryLoggerProvider).FullName
                    && rule.CategoryName is null
                    && rule.LogLevel == LogLevel.Warning
                )
            )
            .IsTrue();
    }
}
