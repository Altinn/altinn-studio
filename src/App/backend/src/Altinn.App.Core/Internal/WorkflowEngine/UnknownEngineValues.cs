using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.WorkflowEngine;

/// <summary>
/// The engine enum values this process read as <c>Unknown</c>, kept so that each is logged once.
/// </summary>
/// <remarks>
/// <see cref="Models.Engine.TolerantEnumConverter{TEnum}"/> is the only place that sees an unknown value, and a JSON
/// converter has no logger. It records the value here. The engine client logs what is new after each response it
/// reads, and the callback controller after it binds a callback. Status reads are polled, so a warning per read would
/// flood the log. One warning per value tells the operator that the engine is ahead of this version of the app.
/// </remarks>
internal sealed class UnknownEngineValues
{
    // Bounds the memory a misbehaving engine could take by sending ever-new values.
    private const int MaxValues = 100;
    private const int MaxNameLength = 64;

    private readonly Lock _lock = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _unlogged = new();

    /// <summary>The values the engine enum converters record into.</summary>
    internal static UnknownEngineValues Shared { get; } = new();

    internal void Record(string enumName, string value)
    {
        // Only a value that could be a name or a number is logged as it came. Any other text could hold line breaks
        // or data that does not belong in the log.
        string qualified = IsPlainName(value) ? $"{enumName}.{value}" : $"a {enumName} that is not a plain name";
        lock (_lock)
        {
            if (_seen.Count < MaxValues && _seen.Add(qualified))
            {
                _unlogged.Enqueue(qualified);
            }
        }
    }

    /// <summary>Logs a warning for each value recorded since the last call, so each value is logged once.</summary>
    internal void LogNew(ILogger logger)
    {
        string[] values;
        lock (_lock)
        {
            if (_unlogged.Count == 0)
            {
                return;
            }

            values = [.. _unlogged];
            _unlogged.Clear();
        }

        foreach (string value in values)
        {
            logger.LogWarning(
                "The workflow engine sent {EngineValue}, which this version of the app does not know, so the app "
                    + "reads it as unknown. A newer version of the app libraries may know it.",
                value
            );
        }
    }

    private static bool IsPlainName(string value) =>
        value.Length is > 0 and <= MaxNameLength
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');
}
