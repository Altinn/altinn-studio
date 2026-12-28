using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Process;

/// <summary>
/// Class representing the result of a process change
/// </summary>
public class ProcessChangeResult
{
    /// <summary>
    /// Gets or sets a value indicating whether the process change was successful
    /// </summary>
    [MemberNotNullWhen(true, nameof(ProcessStateChange))]
    [MemberNotNullWhen(false, nameof(ErrorMessage), nameof(ErrorType))]
    public bool Success { get; init; }

    /// <summary>
    /// Gets or sets the error title if the process change was not successful
    /// </summary>
    public string? ErrorTitle { get; set; }

    /// <summary>
    /// Gets or sets the error message if the process change was not successful
    /// </summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Validation issues that occurred during the process change
    /// </summary>
    public List<ValidationIssueWithSource>? ValidationIssues { get; set; }

    /// <summary>
    /// Gets or sets the error type if the process change was not successful
    /// </summary>
    public ProcessErrorType? ErrorType { get; init; }

    // ProcessController.GetResultForError returns 500 for every error type it doesn't map to a 4xx.
    internal bool IsServerError =>
        !Success
        && ErrorType is not (ProcessErrorType.Conflict or ProcessErrorType.Unauthorized or ProcessErrorType.BadRequest);

    /// <summary>
    /// Gets or sets the process state change if the process change was successful
    /// </summary>
    public ProcessStateChange? ProcessStateChange { get; init; }

    /// <summary>
    /// Structured workflow failure details when the async workflow execution failed.
    /// </summary>
    internal WorkflowFailure? WorkflowFailure { get; init; }

    /// <summary>
    /// Frontend-oriented status for the current task when a normal process-next call is blocked.
    /// </summary>
    internal ProcessNextState? ProcessNextState { get; init; }

    /// <summary>
    /// The persisted process state when a workflow failure happened after the process state was committed.
    /// </summary>
    internal ProcessState? ProcessStateOnFailure { get; init; }

    /// <summary>
    /// Initializes a new <see cref="ProcessChangeResult"/> instance.
    /// </summary>
    public ProcessChangeResult() { }

    /// <summary>
    /// The mutated instance after the process change, if applicable
    /// </summary>
    internal Instance? MutatedInstance { get; init; }

    /// <summary>
    /// The storage versions associated with <see cref="MutatedInstance"/>.
    /// </summary>
    internal StorageVersionMetadata MutatedInstanceVersions { get; init; } = StorageVersionMetadata.Empty;

    /// <summary>
    /// The process moved on, but the workflow chain the change started is parked: a service task deferred, or a
    /// mailbox step waits for its message. The chain goes on without this request.
    /// </summary>
    internal bool WorkflowParked { get; init; }

    /// <summary>
    /// The exact non-idle process status that blocked this user-facing request, if applicable.
    /// </summary>
    internal ProcessStatus? BlockingProcessStatus { get; init; }

    /// <summary>
    /// Initializes a new <see cref="ProcessChangeResult"/> instance with a mutated instance.
    /// </summary>
    internal ProcessChangeResult(Instance mutatedInstance, StorageVersionMetadata mutatedInstanceVersions)
    {
        MutatedInstance = mutatedInstance;
        MutatedInstanceVersions = mutatedInstanceVersions;
    }
}

/// <summary>
/// Types of errors that can occur during a process change
/// </summary>
public enum ProcessErrorType
{
    /// <summary>
    /// The process change was not allowed due to the current state of the process
    /// </summary>
    Conflict,

    /// <summary>
    /// The process change lead to an internal error
    /// </summary>
    Internal,

    /// <summary>
    /// The user is not authorized to perform the process change
    /// </summary>
    Unauthorized,

    /// <summary>
    /// The request was not valid
    /// </summary>
    BadRequest,
}

/// <summary>
/// Minimal state information for clients when a task cannot continue with a normal process-next.
/// </summary>
internal enum ProcessNextState
{
    /// <summary>
    /// A workflow for the current task is still running or waiting for automatic retry.
    /// </summary>
    Retrying,

    /// <summary>
    /// The workflow for the current task failed and must be resumed before continuing.
    /// </summary>
    ResumeRequired,

    /// <summary>
    /// The instance changed after the request read it, so the process did not move on.
    /// Refresh the instance and try again.
    /// </summary>
    InstanceChanged,

    /// <summary>
    /// Another call on the same instance version had already submitted a different transition, so this call did
    /// nothing. Refresh the instance and try again.
    /// </summary>
    ConcurrentTransition,
}

/// <summary>
/// Structured information about a workflow failure while moving process to the next task.
/// </summary>
internal sealed record WorkflowFailure
{
    /// <summary>
    /// The failure classification.
    /// </summary>
    public WorkflowFailureKind Kind { get; init; }

    /// <summary>
    /// The workflow ID that failed, if known.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? WorkflowId { get; init; }

    /// <summary>
    /// The workflow operation ID, if known.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkflowOperationId { get; init; }

    /// <summary>
    /// The step operation ID that failed, if known.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StepOperationId { get; init; }

    /// <summary>
    /// The failing command type, if known.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CommandType { get; init; }

    /// <summary>
    /// The retry count recorded on the failing step, if known.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RetryCount { get; init; }

    /// <summary>
    /// The latest error recorded for the failing step, if known. Never serialized on the failed
    /// process action responses (the controller strips it - the message originates from
    /// exception/callback text); still populated on internal results and the instantiation /
    /// process-start recovery contract.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkflowFailureError? LastError { get; init; }

    /// <summary>
    /// Suggested retry action, if any.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RetryAction { get; init; }

    /// <summary>
    /// The workflow ID to target for retry, if any.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RetryTargetWorkflowId { get; init; }
}

/// <summary>
/// <see cref="JsonStringEnumConverter"/> that emits camelCase member names, matching the casing used
/// for the rest of the JSON contract.
/// </summary>
internal sealed class JsonCamelCaseEnumConverter : JsonStringEnumConverter
{
    public JsonCamelCaseEnumConverter()
        : base(System.Text.Json.JsonNamingPolicy.CamelCase) { }
}

/// <summary>
/// Failure classifications for workflow-backed process-next operations.
/// </summary>
[JsonConverter(typeof(JsonCamelCaseEnumConverter))]
public enum WorkflowFailureKind
{
    /// <summary>
    /// A workflow step failed.
    /// </summary>
    StepFailed,

    /// <summary>
    /// A workflow failed because one of its dependencies failed.
    /// </summary>
    DependencyFailed,

    /// <summary>
    /// The workflow engine or orchestration failed without a concrete failed step.
    /// </summary>
    EngineFault,

    /// <summary>
    /// Polling timed out before the workflow dependency graph reached a terminal state.
    /// </summary>
    Timeout,
}

/// <summary>
/// Why the workflow engine did not accept a submitted workflow.
/// </summary>
[JsonConverter(typeof(JsonCamelCaseEnumConverter))]
internal enum WorkflowSubmissionFailureKind
{
    /// <summary>
    /// The workflow engine explicitly rejected the submission.
    /// </summary>
    NotAccepted,

    /// <summary>
    /// Runtime could not determine whether the submission was accepted.
    /// </summary>
    Unknown,
}

/// <summary>
/// The latest error captured for a workflow failure.
/// </summary>
internal sealed class WorkflowFailureError
{
    /// <summary>
    /// When the error happened.
    /// </summary>
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>
    /// The error message.
    /// </summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>
    /// The HTTP status code observed for the error, if any.
    /// </summary>
    public int? HttpStatusCode { get; init; }

    /// <summary>
    /// Whether the engine treated the error as retryable.
    /// </summary>
    public bool WasRetryable { get; init; }
}
