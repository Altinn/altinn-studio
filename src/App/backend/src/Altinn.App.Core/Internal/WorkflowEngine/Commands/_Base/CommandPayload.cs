using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskStart;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models.Notifications.Future;
using Altinn.App.Core.Models.Process;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

/// <summary>
/// Base class for command request payloads.
/// Request payloads are sent from app → engine → app callback.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(AcquireProcessingStatusPayload), typeDiscriminator: "acquireProcessingStatus")]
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
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProcessTaskStagePayload(int? StageIndex = null) : CommandRequestPayload;

/// <summary>
/// Process/next's prepared transition; instantiation carries no payload.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record AcquireProcessingStatusPayload(ProcessStateChange ProcessStateChange) : CommandRequestPayload;

/// <summary>
/// Source-generated JSON serialization context for command payloads.
/// Provides AOT-compatible, high-performance serialization.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(CommandRequestPayload))]
[JsonSerializable(typeof(AcquireProcessingStatusPayload))]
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
    /// <summary>
    /// Reads <see cref="RetryStrategy"/> strictly too, as the payload types are. It has no attribute for that because
    /// the app also reads it from the engine's step status responses, which a newer engine may add fields to.
    /// </summary>
    private static readonly JsonSerializerOptions _readOptions = new(CommandPayloadJsonContext.Default.Options)
    {
        TypeInfoResolver = CommandPayloadJsonContext.Default.WithAddedModifier(typeInfo =>
        {
            if (typeInfo.Type == typeof(RetryStrategy))
            {
                typeInfo.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            }
        }),
    };

    public static string? Serialize<T>(T? payload)
        where T : CommandRequestPayload
    {
        return payload is null
            ? null
            : JsonSerializer.Serialize<CommandRequestPayload>(payload, CommandPayloadJsonContext.Default.Options);
    }

    /// <summary>
    /// Reads a payload as <see cref="Serialize{T}"/> writes it, through <see cref="CommandRequestPayload"/>, so its
    /// type discriminator is read as such and not as an unknown field. <c>null</c> for a payload of another type.
    /// </summary>
    public static T? Deserialize<T>(string? json)
        where T : CommandRequestPayload
    {
        return string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<CommandRequestPayload>(json, _readOptions) as T;
    }
}
