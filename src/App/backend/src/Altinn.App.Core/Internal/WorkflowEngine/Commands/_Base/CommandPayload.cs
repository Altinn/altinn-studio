using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskStart;
using Altinn.App.Core.Models.Notifications.Future;
using Altinn.App.Core.Models.Process;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

/// <summary>
/// Base class for command request payloads.
/// Request payloads are sent from app → engine → app callback.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(AcquireProcessingStatusPayload), typeDiscriminator: "acquireProcessingStatus")]
[JsonDerivedType(typeof(PreparedTransitionAcquirePayload), typeDiscriminator: "preparedTransitionAcquire")]
[JsonDerivedType(typeof(ExecuteServiceTaskPayload), typeDiscriminator: "executeServiceTask")]
[JsonDerivedType(typeof(ProcessStateChangePayload), typeDiscriminator: "processStateChange")]
[JsonDerivedType(typeof(CommonTaskInitializationPayload), typeDiscriminator: "commonTaskInitialization")]
[JsonDerivedType(
    typeof(NotifyInstanceOwnerOnInstantiationPayload),
    typeDiscriminator: "notifyInstanceOwnerOnInstantiation"
)]
[JsonDerivedType(typeof(EnqueueAuxiliaryWorkflowsPayload), typeDiscriminator: "enqueueAuxiliaryWorkflows")]
[JsonDerivedType(typeof(MintMailboxPayload), typeDiscriminator: "mintMailbox")]
[JsonDerivedType(typeof(ProcessTaskStagePayload), typeDiscriminator: "processTaskStage")]
internal abstract record CommandRequestPayload;

/// <summary>
/// Selects the one stage of a process task's lifecycle pipeline a <c>StartTask</c>, <c>EndTask</c> or
/// <c>AbandonTask</c> step runs. Absent when the step runs the whole pipeline.
/// </summary>
internal sealed record ProcessTaskStagePayload(int? StageIndex) : CommandRequestPayload;

/// <summary>
/// Process/next's prepared transition; instantiation carries no payload.
/// </summary>
internal record AcquireProcessingStatusPayload(ProcessStateChange ProcessStateChange) : CommandRequestPayload
{
    /// <summary>
    /// Whether the request made the ending task's form data final, so the transition's task end leaves it alone. False
    /// from an earlier version, whose task end makes it final.
    /// </summary>
    public bool RequestFinalizedTask { get; init; }
}

/// <summary>
/// Process/next's prepared transition, when the request prepared changes in Storage, which the acquire commits with
/// its claim. A type of its own, so a version that does not commit prepared changes refuses it before it claims the
/// instance, rather than move on without them.
/// </summary>
/// <param name="ProcessStateChange">The transition.</param>
/// <param name="PreparedMutationId">The mutation the request prepared.</param>
/// <param name="Deadline">When the acquire gives up, while the request still waits for it.</param>
internal sealed record PreparedTransitionAcquirePayload(
    ProcessStateChange ProcessStateChange,
    Guid PreparedMutationId,
    DateTimeOffset Deadline
) : AcquireProcessingStatusPayload(ProcessStateChange);

/// <summary>
/// Source-generated JSON serialization context for command payloads.
/// Provides AOT-compatible, high-performance serialization.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CommandRequestPayload))]
[JsonSerializable(typeof(AcquireProcessingStatusPayload))]
[JsonSerializable(typeof(PreparedTransitionAcquirePayload))]
[JsonSerializable(typeof(ExecuteServiceTaskPayload))]
[JsonSerializable(typeof(ProcessStateChangePayload))]
[JsonSerializable(typeof(CommonTaskInitializationPayload))]
[JsonSerializable(typeof(NotifyInstanceOwnerOnInstantiationPayload))]
[JsonSerializable(typeof(EnqueueAuxiliaryWorkflowsPayload))]
[JsonSerializable(typeof(MintMailboxPayload))]
[JsonSerializable(typeof(ProcessTaskStagePayload))]
[JsonSerializable(typeof(InstantiationNotification))]
[JsonSerializable(typeof(InstantiationNotificationReminder))]
[JsonSerializable(typeof(CustomSms))]
[JsonSerializable(typeof(CustomEmail))]
[JsonSerializable(typeof(CustomText))]
internal partial class CommandPayloadJsonContext : JsonSerializerContext { }

/// <summary>
/// Helper methods for serializing/deserializing command payloads.
/// Uses source-generated serialization for better performance and AOT compatibility.
/// </summary>
internal static class CommandPayloadSerializer
{
    public static string? Serialize<T>(T? payload)
        where T : CommandRequestPayload
    {
        return payload is null
            ? null
            : JsonSerializer.Serialize<CommandRequestPayload>(payload, CommandPayloadJsonContext.Default.Options);
    }

    public static T? Deserialize<T>(string? json)
        where T : CommandRequestPayload
    {
        return string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<T>(json, CommandPayloadJsonContext.Default.Options);
    }
}
