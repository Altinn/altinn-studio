using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using static Altinn.Studio.Cli.Upgrade.Forms.ApiUses;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// The telemetry code v9 has no place for. A v9 app exports its telemetry only over OpenTelemetry (OTLP), to the
/// collectors of the runtime, which forward it to the service owner's Application Insights. What replaces code of the
/// Application Insights SDK depends on what it was for, recording, enriching or scrubbing telemetry, so a person
/// replaces it.
/// </summary>
internal static class RemovedTelemetryApis
{
    private const string Sdk = "Microsoft.ApplicationInsights";
    private const string AzureMonitor = "Azure.Monitor.OpenTelemetry";

    // The types of the SDK whose names an app's own types hardly have, and the telemetry filters of v8, which used the
    // SDK. CustomTelemetryInitializer of v8 is one of the classes InternalClasses names.
    private static readonly IReadOnlySet<string> _types = Names(
        "TelemetryClient",
        "ITelemetryInitializer",
        "ITelemetryProcessor",
        "RequestTelemetry",
        "DependencyTelemetry",
        "ExceptionTelemetry",
        "TraceTelemetry",
        "EventTelemetry",
        "MetricTelemetry",
        "IdentityTelemetryFilter",
        "HealthTelemetryFilter"
    );

    // Types of the SDK whose names an app's own types can have, which are the SDK's only where the file imports its
    // namespace.
    private static readonly IReadOnlyDictionary<string, string> _commonTypes = new Dictionary<string, string>(
        StringComparer.Ordinal
    )
    {
        ["ITelemetry"] = Sdk + ".Channel",
        ["TelemetryConfiguration"] = Sdk + ".Extensibility",
    };

    // The methods that register the SDK, or an Azure Monitor exporter.
    private static readonly IReadOnlySet<string> _registrations = Names(
        "AddApplicationInsightsTelemetry",
        "AddApplicationInsightsTelemetryProcessor",
        "AddApplicationInsightsTelemetryWorkerService",
        "AddAzureMonitorTraceExporter",
        "AddAzureMonitorMetricExporter",
        "AddAzureMonitorLogExporter",
        "UseAzureMonitor",
        "UseAzureMonitorExporter"
    );

    private static readonly IReadOnlySet<string> _commonTypeNames = _commonTypes.Keys.ToHashSet(StringComparer.Ordinal);
    private static readonly IReadOnlySet<string> _otlpExporter = Names("UseOtlpExporter");

    /// <summary>
    /// The SDK no longer comes with the app library. Code that uses it does not compile in v9, or, where the project
    /// references the SDK itself, sends nothing: v9 gives it no connection string. Nor does it give one to an Azure
    /// Monitor exporter of the app's own.
    /// </summary>
    public static readonly RemovedApi ApplicationInsights = new(
        "v9.api.replaceApplicationInsights",
        "v9 apps export telemetry only over OpenTelemetry (OTLP), to the runtime's collectors, which forward it to the "
            + "service owner's Application Insights. The app libraries no longer bring in the Application Insights SDK, "
            + "so code that uses it does not compile, or, where the app references the SDK itself, sends nothing. "
            + "Record telemetry with ILogger, or with System.Diagnostics (ActivitySource and Activity tags, Meter); the "
            + "app libraries export both. A telemetry initializer or processor that enriches or scrubs telemetry "
            + "becomes an OpenTelemetry BaseProcessor<Activity>, registered with "
            + "services.ConfigureOpenTelemetryTracerProvider(b => b.AddProcessor<...>()), and for logs a "
            + "BaseProcessor<LogRecord> registered with ConfigureOpenTelemetryLoggerProvider. One that removes national "
            + "identity numbers must keep doing that. An Azure Monitor exporter of the app's own gets no connection "
            + "string in v9: remove it. Then remove the package references to the SDK and the exporter, and the using "
            + "directives nothing uses. Found at:",
        Uses
    )
    {
        InProject = project =>
            project
                .References.Packages.Where(package =>
                    package.Operation == ProjectReferenceItems.Operation.Include
                    && (
                        package.Name.StartsWith(Sdk, StringComparison.OrdinalIgnoreCase)
                        || package.Name.StartsWith(AzureMonitor, StringComparison.OrdinalIgnoreCase)
                    )
                )
                .Select(package => $"PackageReference {package.Name}"),
    };

    /// <summary>
    /// The OpenTelemetry SDK refuses <c>UseOtlpExporter()</c> next to the exporter the app libraries register, so the
    /// app does not start where the runtime gives it a collector. A named exporter of the app's own is allowed.
    /// </summary>
    public static readonly RemovedApi OtlpExporter = new(
        "v9.api.removeUseOtlpExporter",
        "UseOtlpExporter() stops a v9 app from starting wherever the runtime gives it a collector: the OpenTelemetry "
            + "SDK does not allow it next to the app libraries' own OTLP exporter. Remove it; the libraries already "
            + "export over OTLP. To send telemetry to a destination of the app's own as well, add a named exporter, such "
            + "as AddOtlpExporter(\"my-backend\", options => ...), with ConfigureOpenTelemetryTracerProvider. Found at:",
        file => Calls(file.Root, _otlpExporter)
    );

    // A name written with the namespace of the SDK is found once, as a whole.
    private static IEnumerable<ApiUse> Uses(ApiFile file)
    {
        var qualified = Qualified(file.Root, Sdk).ToList();
        var named = Types(file.Root, _types)
            .Concat(CommonTypes(file))
            .Concat(Calls(file.Root, _registrations))
            .Where(use => !qualified.Any(whole => whole.At.Span.Contains(use.At.Span)));
        return Usings(file.Root, Sdk).Concat(Usings(file.Root, AzureMonitor)).Concat(qualified).Concat(named);
    }

    private static IEnumerable<ApiUse> CommonTypes(ApiFile file)
    {
        bool Imports(ApiUse use)
        {
            var @namespace = _commonTypes[Class(use.Symbol)];
            return file.GlobalUsings.Contains(@namespace) || file.Names.Imports(use.At, @namespace);
        }

        return Types(file.Root, _commonTypeNames).Where(Imports);
    }

    // The type a use names: the name, or for a declaration Type : Name, the name in the base list.
    private static string Class(string symbol) =>
        symbol.LastIndexOf(" : ", StringComparison.Ordinal) is var colon and >= 0 ? symbol[(colon + 3)..] : symbol;
}
