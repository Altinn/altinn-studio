using System.Text.Json.Serialization;

namespace WorkflowEngine.Models;

/// <summary>
/// Body of a bulk resume: which failed workflows to resume, how many, and how fast to release them.
/// </summary>
/// <remarks>
/// <see cref="StepOperationId"/>, <see cref="StepLabels"/>, <see cref="HttpStatusCode"/> and <see cref="ErrorType"/>
/// are a failure group's key, as <see cref="WorkflowFailureGroupResponse"/> reports it. All four are compared, so a
/// <c>null</c> status or type selects the failures that recorded none, and no labels selects the steps without any.
/// </remarks>
public sealed record ResumeFailedWorkflowsRequest
{
    /// <summary>Most workflows one request resumes. A caller with more repeats the request.</summary>
    public const int MaxLimit = 1000;

    /// <summary>Longest accepted <see cref="MessageContains"/>, in characters.</summary>
    public const int MaxMessageContainsLength = 500;

    /// <summary>Longest <see cref="NormalizedMessage"/>, in characters. The engine cuts a longer one to this.</summary>
    public const int MaxNormalizedMessageLength = 500;

    /// <summary>How far ahead <see cref="ReleaseAfter"/> may lie.</summary>
    public static readonly TimeSpan MaxReleaseDelay = TimeSpan.FromHours(24);

    /// <summary>The operation id of the failed step. Required.</summary>
    [JsonPropertyName("stepOperationId")]
    public string? StepOperationId { get; init; }

    /// <summary>The labels of the failed step, all of them.</summary>
    [JsonPropertyName("stepLabels")]
    public Dictionary<string, string>? StepLabels { get; init; }

    /// <summary>The HTTP status of the failed step's last error.</summary>
    [JsonPropertyName("httpStatusCode")]
    public int? HttpStatusCode { get; init; }

    /// <summary>The error type of the failed step's last error.</summary>
    [JsonPropertyName("errorType")]
    public string? ErrorType { get; init; }

    /// <summary>
    /// Narrows the group to the failures whose last error message contains this text, compared case-sensitively.
    /// For telling apart two causes that share a step, status and error type.
    /// </summary>
    [JsonPropertyName("messageContains")]
    public string? MessageContains { get; init; }

    /// <summary>
    /// Narrows the group to one of its message variants: the
    /// <see cref="WorkflowFailureMessageVariantResponse.NormalizedMessage"/> the failure group list reported,
    /// unchanged. Empty selects the failures that recorded no message.
    /// </summary>
    [JsonPropertyName("normalizedMessage")]
    public string? NormalizedMessage { get; init; }

    /// <summary>Only workflows that failed at or after this instant.</summary>
    [JsonPropertyName("failedFrom")]
    public DateTimeOffset? FailedFrom { get; init; }

    /// <summary>
    /// Only workflows that failed before this instant. Required, and not in the future: a workflow this request
    /// resumes can then never match the same request again, however it ends.
    /// </summary>
    [JsonPropertyName("failedBefore")]
    public DateTimeOffset? FailedBefore { get; init; }

    /// <summary>
    /// How many workflows to resume, oldest failure first. Required, from 1 to <see cref="MaxLimit"/>. A small
    /// limit resumes a test batch before the rest.
    /// </summary>
    [JsonPropertyName("limit")]
    public int? Limit { get; init; }

    /// <summary>
    /// Releases the resumed workflows at this rate instead of all at once: each becomes runnable a fixed interval
    /// after the one before it.
    /// </summary>
    [JsonPropertyName("perMinute")]
    public int? PerMinute { get; init; }

    /// <summary>
    /// Continues the pacing of an earlier request: the <see cref="ResumeFailedWorkflowsResponse.LastReleaseAt"/> it
    /// returned. The first workflow of this request is released one interval after it. Needs
    /// <see cref="PerMinute"/>.
    /// </summary>
    [JsonPropertyName("releaseAfter")]
    public DateTimeOffset? ReleaseAfter { get; init; }
}
