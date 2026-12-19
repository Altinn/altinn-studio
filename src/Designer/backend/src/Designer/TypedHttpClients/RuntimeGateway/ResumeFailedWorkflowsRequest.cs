using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Altinn.Studio.Designer.TypedHttpClients.RuntimeGateway;

/// <summary>
/// Body of the bulk resume: which failure group of an app to resume, how many of its workflows, and
/// how fast the engine releases them. The engine validates the values. These fields are all that is
/// forwarded, and they are what the admin audit log records for the request.
/// </summary>
public sealed record ResumeFailedWorkflowsRequest
{
    /// <summary>The operation id of the failed step.</summary>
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

    /// <summary>Text the last error's message must contain.</summary>
    [JsonPropertyName("messageContains")]
    public string? MessageContains { get; init; }

    /// <summary>
    /// One message variant of the group: the <c>normalizedMessage</c> the failure group list returned, unchanged.
    /// </summary>
    [JsonPropertyName("normalizedMessage")]
    public string? NormalizedMessage { get; init; }

    /// <summary>Only workflows that failed at or after this instant.</summary>
    [JsonPropertyName("failedFrom")]
    public DateTimeOffset? FailedFrom { get; init; }

    /// <summary>Only workflows that failed before this instant.</summary>
    [JsonPropertyName("failedBefore")]
    public DateTimeOffset? FailedBefore { get; init; }

    /// <summary>How many workflows to resume, oldest failure first.</summary>
    [JsonPropertyName("limit")]
    public int? Limit { get; init; }

    /// <summary>How many of the resumed workflows the engine releases each minute.</summary>
    [JsonPropertyName("perMinute")]
    public int? PerMinute { get; init; }

    /// <summary>The <c>lastReleaseAt</c> of an earlier request, to continue its pace.</summary>
    [JsonPropertyName("releaseAfter")]
    public DateTimeOffset? ReleaseAfter { get; init; }
}
