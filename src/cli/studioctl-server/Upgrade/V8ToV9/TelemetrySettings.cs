using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the telemetry settings v9 does not read. A v9 app exports its telemetry only over OpenTelemetry (OTLP), to
/// the collectors of the runtime, which forward it to the service owner's Application Insights. The runtime, and
/// studioctl for a local run, set where it goes with the OpenTelemetry SDK's <c>OTEL_*</c> environment variables. So
/// the switches between Application Insights and OpenTelemetry go, and so do the settings of the Application Insights
/// SDK and logger provider, and the <c>OTEL_*</c> settings of the app's own.
/// </summary>
internal sealed class TelemetrySettings : IMigration
{
    private const string Why =
        "v9 apps export telemetry only over OpenTelemetry, to the runtime's collectors, which forward it to the service owner's Application Insights";

    // What the app template has always given the settings of the Application Insights SDK.
    private const string TemplatePlaceholder = "retrieved from environment at runtime";

    public string Id => "app.telemetrySettings";
    public string Name => "Telemetry settings";
    public string CleanMessage => "No Application Insights or OpenTelemetry settings";

    public void Define(MigrationBuilder migration)
    {
        var settings = migration.Edits(FormsAppFiles.AppSettings);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(settings))
            {
                var parser = new AppSettingsParser(file.Document);
                var writer = new AppSettingsWriter(file.Document, file.Edit);

                Remove(
                    V8Settings.UseOpenTelemetry.Key,
                    IsOn(V8Settings.UseOpenTelemetry)
                        ? (Removed, ": every v9 app exports its telemetry with OpenTelemetry.")
                        : (
                            Review,
                            $", which did not have it on: {Why}, so the app now exports with OpenTelemetry like every v9 app."
                        )
                );
                Remove(
                    V8Settings.UseOpenTelemetryCollector.Key,
                    (Removed, $": {Why}. The runtime and studioctl set where it goes.")
                );
                Remove(
                    V8Settings.ApplicationInsightsSection,
                    HoldsAKey()
                        ? (
                            Review,
                            $": {Why}. The runtime sets the exporter's settings, so the instrumentation key or connection string it held is not read."
                        )
                        : (Removed, $": {Why}."),
                    "the ApplicationInsights section"
                );
                Remove(
                    V8Settings.ApplicationInsightsLogging,
                    (
                        Review,
                        $"{LogLevel()}: v9 has no Application Insights logger provider. The app exports logs from Information over OpenTelemetry, and the runtime decides which levels reach Application Insights."
                    )
                );
                foreach (var key in parser.Keys().Where(IsOpenTelemetrySdkKey))
                    Remove(
                        key,
                        (
                            Review,
                            ": the runtime, and studioctl for a local run, set the OpenTelemetry SDK's OTEL_* settings as environment variables, which override the file. The collectors set the environment's name (deployment.environment.name)."
                        )
                    );

                // Removes what the file gives a key, whatever it is, and says why after what was removed.
                void Remove(string key, (string Code, string Why) removal, string? described = null)
                {
                    var line = Line(key);
                    if (writer.RemoveAll(key))
                        run.Report(
                            Finding.Changed(
                                removal.Code,
                                $"Removed {described ?? key} from {file.Path}{removal.Why}",
                                [new Evidence(file.Path, line, key)],
                                needsReview: removal.Code == Review
                            )
                        );
                }

                // Where the file gives a key a section or a value, or the file as a whole when it writes it otherwise.
                int Line(string key)
                {
                    if (parser.TryFindSection(key, out var section))
                        return section.Range.Start.Line;
                    return parser.TryParse(AppSetting.Text(key), out var value, out _) && value is not null
                        ? value.Range.Start.Line
                        : 0;
                }

                bool IsOn(AppSetting<bool> setting) =>
                    parser.TryParse(setting, out var value, out _) && value is { Value: true };

                // Whether the section gives an instrumentation key or a connection string, and not the template's text.
                bool HoldsAKey() =>
                    new[]
                    {
                        V8Settings.ApplicationInsightsInstrumentationKey,
                        V8Settings.ApplicationInsightsConnectionString,
                    }.Any(setting =>
                        parser.TryParse(setting, out var value, out _)
                        && value is { Value: var text }
                        && !string.IsNullOrWhiteSpace(text)
                        && !text.Trim().Equals(TemplatePlaceholder, StringComparison.OrdinalIgnoreCase)
                    );

                // The lowest level the logger provider sent, such as " (Default was Information)", or nothing.
                string LogLevel() =>
                    parser.TryParse(V8Settings.ApplicationInsightsLogLevel, out var value, out _) && value is { } level
                        ? $" (Default was {level.Value})"
                        : "";
            }
        });
    }

    // A key of the OpenTelemetry SDK at the root of the configuration.
    private static bool IsOpenTelemetrySdkKey(string key) =>
        !key.Contains(':', StringComparison.Ordinal)
        && key.StartsWith(V8Settings.OpenTelemetrySdkPrefix, StringComparison.OrdinalIgnoreCase);

    // A setting that only goes, and one whose going changes what the app does, which a person may want to look at.
    private const string Removed = "settings.removed";
    private const string Review = "settings.review";
}
