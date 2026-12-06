using System.Collections.Concurrent;
using System.Diagnostics;
using WorkflowEngine.Models;

namespace WorkflowEngine.TestApp;

/// <summary>
/// Test command that answers each attempt as its script says and records the
/// <see cref="CommandExecutionContext.PreviousAttemptUnsettled"/> each attempt was given, per
/// <see cref="ScriptedCommandData.Key"/>.
/// </summary>
public sealed class ScriptedCommand : Command<ScriptedCommandData>
{
    private static readonly ConcurrentDictionary<string, ConcurrentQueue<bool>> _attempts = new(StringComparer.Ordinal);

    /// <summary>The flag each attempt for the key was given, in order.</summary>
    public static IReadOnlyList<bool> PreviousAttemptUnsettledFlags(string key) =>
        _attempts.TryGetValue(key, out var flags) ? [.. flags] : [];

    /// <inheritdoc/>
    public override string CommandType => "test-script";

    /// <inheritdoc/>
    protected override CommandValidationResult Validate(ScriptedCommandData? commandData) =>
        commandData is null || string.IsNullOrWhiteSpace(commandData.Key) || commandData.Outcomes.Count == 0
            ? new CommandValidationResult.Invalid("test-script requires a 'key' and at least one outcome")
            : new CommandValidationResult.Valid();

    /// <inheritdoc/>
    protected override async Task<ExecutionResult> Execute(
        CommandExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var data = context.GetCommandData<ScriptedCommandData>();
        var flags = _attempts.GetOrAdd(data.Key, _ => new ConcurrentQueue<bool>());
        var attempt = flags.Count;
        flags.Enqueue(context.PreviousAttemptUnsettled);

        switch (data.Outcomes[Math.Min(attempt, data.Outcomes.Count - 1)])
        {
            case ScriptedOutcome.Succeed:
                return ExecutionResult.Success();
            case ScriptedOutcome.Fail:
                return ExecutionResult.RetryableError("scripted failure");
            case ScriptedOutcome.Defer:
                return ExecutionResult.Defer(TimeSpan.FromMilliseconds(100), "scripted deferral");
            case ScriptedOutcome.Hang:
                await Task.Delay(Timeout.Infinite, cancellationToken);
                throw new UnreachableException();
            case var outcome:
                return ExecutionResult.CriticalError($"Unknown scripted outcome {outcome}");
        }
    }
}

/// <summary>What a <see cref="ScriptedCommand"/> attempt does.</summary>
public enum ScriptedOutcome
{
    /// <summary>Returns success.</summary>
    Succeed,

    /// <summary>Returns a retryable error.</summary>
    Fail,

    /// <summary>Defers for 100 ms.</summary>
    Defer,

    /// <summary>Runs until it is cancelled, by the attempt timeout or a shutdown.</summary>
    Hang,
}

/// <summary>Command data for <see cref="ScriptedCommand"/>.</summary>
public sealed record ScriptedCommandData
{
    /// <summary>Identity for the recorded attempts, unique per test.</summary>
    public required string Key { get; init; }

    /// <summary>One outcome per attempt; the last one repeats.</summary>
    public required IReadOnlyList<ScriptedOutcome> Outcomes { get; init; }
}
