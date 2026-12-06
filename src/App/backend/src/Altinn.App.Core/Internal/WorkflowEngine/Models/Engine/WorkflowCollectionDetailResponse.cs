using System.Text.Json.Serialization;

namespace Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;

/// <summary>
/// Detailed view of a workflow collection including head workflow statuses.
/// </summary>
internal sealed record WorkflowCollectionDetailResponse
{
    /// <summary>
    /// Gets the collection key unique within a namespace.
    /// </summary>
    [JsonPropertyName("key")]
    public required string Key { get; init; }

    /// <summary>
    /// Gets the namespace that owns the collection.
    /// </summary>
    [JsonPropertyName("namespace")]
    public required string Namespace { get; init; }

    /// <summary>
    /// Gets the current collection heads with their workflow statuses.
    /// </summary>
    [JsonPropertyName("heads")]
    public required IReadOnlyList<CollectionHeadStatus> Heads { get; init; }

    /// <summary>
    /// Gets the engine clock time when the response was assembled. Null for older engines.
    /// Compare with head creation times rather than the client clock.
    /// </summary>
    [JsonPropertyName("currentTime")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? CurrentTime { get; init; }

    /// <summary>
    /// Gets when the collection row was created.
    /// </summary>
    [JsonPropertyName("createdAt")]
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// Gets when the collection row was last updated, if it has been updated.
    /// </summary>
    [JsonPropertyName("updatedAt")]
    public DateTimeOffset? UpdatedAt { get; init; }
}

/// <summary>
/// Status of a single head workflow within a collection.
/// </summary>
internal sealed record CollectionHeadStatus
{
    /// <summary>
    /// Gets the database ID of the head workflow.
    /// </summary>
    [JsonPropertyName("databaseId")]
    public required Guid DatabaseId { get; init; }

    /// <summary>
    /// Gets the current persistent status of the head workflow.
    /// </summary>
    [JsonPropertyName("status")]
    public required PersistentItemStatus Status { get; init; }

    /// <summary>
    /// Gets the labels of the head workflow. Lets a consumer read a head's application labels (e.g.
    /// the process-next target task) directly from the collection, without a second per-workflow
    /// lookup. Null only when the head workflow carries no labels.
    /// </summary>
    [JsonPropertyName("labels")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Labels { get; init; }

    /// <summary>
    /// Gets the number of the head workflow's steps that have completed. Together with
    /// <see cref="StepsTotal"/> this gives a progress indication for an executing head directly
    /// from the collection view. Null when the engine predates the field - consumers must treat
    /// absence as "no progress information".
    /// </summary>
    [JsonPropertyName("stepsCompleted")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StepsCompleted { get; init; }

    /// <summary>
    /// Gets the total number of steps in the head workflow. Null when the engine predates the
    /// field.
    /// </summary>
    [JsonPropertyName("stepsTotal")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StepsTotal { get; init; }

    /// <summary>
    /// Gets when the head workflow was created (enqueued) - the engine-clock anchor for how long
    /// the head has been running. Null when the engine predates the field.
    /// </summary>
    [JsonPropertyName("createdAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>
    /// Gets when the head workflow was last resumed, by a caller or by the engine's dependency recovery. Resume reruns
    /// the workflow in place and keeps <see cref="CreatedAt"/>. Null when it was never resumed or the engine predates
    /// the field.
    /// </summary>
    [JsonPropertyName("resumedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ResumedAt { get; init; }

    /// <summary>
    /// Gets the waiting step's own words for what it is waiting for (its most recent deferral
    /// reason). The engine populates it only while <see cref="Status"/> is
    /// <see cref="PersistentItemStatus.Waiting"/>; also null when no reason was given or the engine
    /// predates the field.
    /// </summary>
    [JsonPropertyName("waitingReason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WaitingReason { get; init; }

    /// <summary>
    /// Gets how many consecutive attempts of the head's current step have failed and been
    /// scheduled for retry. Holds steady while a retry attempt executes. Null when the engine
    /// predates the field.
    /// </summary>
    [JsonPropertyName("failedAttempts")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FailedAttempts { get; init; }

    /// <summary>
    /// Gets when the first of the <see cref="FailedAttempts"/> failed, on the engine's clock. Null when no attempt of
    /// the head's current step has failed, or the engine predates the field.
    /// </summary>
    [JsonPropertyName("firstFailedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? FirstFailedAt { get; init; }
}
