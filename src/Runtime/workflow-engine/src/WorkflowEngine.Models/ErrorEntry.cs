using System.Text.Json.Serialization;

namespace WorkflowEngine.Models;

/// <summary>
/// A single error occurrence recorded during step execution.
/// </summary>
/// <param name="Timestamp">When the attempt failed.</param>
/// <param name="Message">The command's description of the failure. Often unique per attempt, since it can carry a response body.</param>
/// <param name="HttpStatusCode">The HTTP status the command got, when the failure came over HTTP.</param>
/// <param name="WasRetryable">Whether the engine scheduled another attempt after this one.</param>
/// <param name="ErrorType">
/// The command's short name for the kind of failure, such as an exception type. Unlike <paramref name="Message"/> it
/// is the same for every failure with the same cause, so failures can be grouped and selected by it.
/// <c>null</c> when the command named none, and on entries written before the field existed.
/// </param>
public sealed record ErrorEntry(
    DateTimeOffset Timestamp,
    string Message,
    int? HttpStatusCode,
    bool WasRetryable,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorType = null
)
{
    /// <summary>
    /// The longest <see cref="ErrorType"/> the engine stores. A longer one is cut to this length.
    /// </summary>
    public const int MaxErrorTypeLength = 200;

    /// <summary>
    /// The <see cref="ErrorType"/> of the entry the engine itself writes when it fails a workflow whose worker
    /// stopped responding on every attempt the engine allows. The entry is on the step the workflow was on.
    /// </summary>
    public const string WorkerLostErrorType = "WorkflowEngine.WorkerLost";
}
