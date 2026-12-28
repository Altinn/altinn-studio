using Altinn.App.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal const string DiagnosticsCategory = LibraryInstrumentationName + ".Diagnostics";

    private readonly ILogger _processEvents = NullLogger.Instance;
    private readonly ILogger _correspondenceEvents = NullLogger.Instance;
    private readonly ILogger _authorizationEvents = NullLogger.Instance;
    private readonly ILogger _registerEvents = NullLogger.Instance;
    private readonly ILogger _validationEvents = NullLogger.Instance;

    internal Telemetry(AppIdentifier appIdentifier, ILoggerFactory loggers)
        : this(appIdentifier)
    {
        _processEvents = loggers.CreateLogger(DiagnosticsCategory + ".Process");
        _correspondenceEvents = loggers.CreateLogger(DiagnosticsCategory + ".Correspondence");
        _authorizationEvents = loggers.CreateLogger(DiagnosticsCategory + ".Authorization");
        _registerEvents = loggers.CreateLogger(DiagnosticsCategory + ".Register");
        _validationEvents = loggers.CreateLogger(DiagnosticsCategory + ".Validation");
    }

    private static void LogEvent(
        ILogger logger,
        int id,
        string name,
        string message,
        List<KeyValuePair<string, object?>> fields
    )
    {
        // An attribute without a value is left out rather than exported empty.
        fields.RemoveAll(field => field.Value is null);
        fields.Add(new("{OriginalFormat}", message));
        logger.Log(LogLevel.Information, new EventId(id, name), fields, null, (_, _) => message);
    }

    // Timestamps go out in ISO 8601, in UTC, rather than in the current culture's format.
    private static string? FormatTimestamp(DateTime? timestamp) =>
        timestamp?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
}
