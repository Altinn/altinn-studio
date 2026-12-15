using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

public class UnreadableCallbackTests
{
    [Theory]
    [InlineData(0, 5)]
    [InlineData(1, 10)]
    [InlineData(5, 160)]
    [InlineData(6, 300)]
    [InlineData(100, 300)]
    public void Defer_WaitsLongerWithEachDeferralOfTheStep(int deferCount, int expectedSeconds)
    {
        DeferredWorkflowEngineCommandResult deferred = UnreadableCallback.Defer(Payload(deferCount), "reason");

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), deferred.Delay);
        Assert.Equal("reason", deferred.Reason);
    }

    /// <summary>
    /// A field this pod does not know comes from a newer version, so reading a payload or callback state with one
    /// fails and the pod defers. A payload type added later must reject them too.
    /// </summary>
    [Fact]
    public void OwnStateAndPayloadTypes_RejectFieldsTheyDoNotKnow()
    {
        IEnumerable<Type> payloadTypes = typeof(CommandRequestPayload)
            .GetCustomAttributes<JsonDerivedTypeAttribute>()
            .Select(derived => derived.DerivedType);
        Type[] stateTypes = [typeof(WorkflowCallbackState), typeof(CarriedMailbox), typeof(FormDataEntry)];
        Type[] enqueueRequestTypes =
        [
            typeof(WorkflowEnqueueRequest),
            typeof(WorkflowRequest),
            typeof(StepRequest),
            typeof(CommandDefinition),
            typeof(MailboxReference),
        ];

        Assert.All(
            payloadTypes.Concat(stateTypes).Concat(enqueueRequestTypes),
            type =>
                Assert.Equal(
                    JsonUnmappedMemberHandling.Disallow,
                    type.GetCustomAttribute<JsonUnmappedMemberHandlingAttribute>()?.UnmappedMemberHandling
                )
        );
    }

    [Fact]
    public void CallbackState_WithAFieldThisPodDoesNotKnow_CannotBeRead()
    {
        JsonObject state = CallbackState();
        state["fromANewerVersion"] = true;

        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<WorkflowCallbackState>(state.ToJsonString()));
    }

    /// <summary>
    /// Storage owns its types and adds fields to them, which a pod reads past.
    /// </summary>
    [Fact]
    public void CallbackState_WithAFieldStorageAddedToTheInstance_IsRead()
    {
        JsonObject state = CallbackState();
        state["instance"]!["fromANewerStorage"] = true;

        Assert.NotNull(JsonSerializer.Deserialize<WorkflowCallbackState>(state.ToJsonString()));
    }

    [Theory]
    [InlineData("""{"$type":"mintMailbox","serviceTaskType":"t","stageIndex":0,"fromANewerVersion":true}""")]
    [InlineData("""{"$type":"mintMailbox","serviceTaskType":"t"}""")]
    [InlineData("""{"$type":"fromANewerVersion"}""")]
    [InlineData(
        """{"$type":"enqueueAuxiliaryWorkflows","enqueueRequest":{"workflows":[{"operationId":"o","steps":[],"fromANewerVersion":1}]}}"""
    )]
    [InlineData(
        """{"$type":"enqueueAuxiliaryWorkflows","enqueueRequest":{"workflows":[{"operationId":"o","steps":[{"operationId":"s","command":{"type":"app"},"retryStrategy":{"fromANewerVersion":1}}]}]}}"""
    )]
    public void Payload_ThisPodCannotRead_Throws(string json)
    {
        Assert.ThrowsAny<JsonException>(() => CommandPayloadSerializer.Deserialize<CommandRequestPayload>(json));
    }

    /// <summary>
    /// A field a pod can do without has a default, so a payload from before it existed is read.
    /// </summary>
    [Theory]
    [InlineData("""{"$type":"executeServiceTask","serviceTaskType":"t"}""")]
    [InlineData("""{"$type":"processTaskStage"}""")]
    [InlineData("""{"$type":"commonTaskInitialization"}""")]
    public void Payload_WithoutAFieldAPodCanDoWithout_IsRead(string json)
    {
        Assert.NotNull(CommandPayloadSerializer.Deserialize<CommandRequestPayload>(json));
    }

    /// <summary>
    /// A pod reads the callback token's actor and the signed envelope before it can tell that it cannot read the rest,
    /// so both stay readable by the previous version: their fields stay, and the encrypted values keep their format.
    /// </summary>
    [Fact]
    public void EnvelopeAndCallbackToken_KeepWhatThePreviousVersionReads()
    {
        Assert.Equal(["payload", "secretId", "signature"], JsonFieldNames(typeof(SignedWorkflowState)));
        Assert.Subset(
            JsonFieldNames(typeof(Actor)),
            new HashSet<string>([
                "authenticationLevel",
                "language",
                "nationalIdentityNumber",
                "orgId",
                "systemUserId",
                "systemUserName",
                "systemUserOwnerOrgNo",
                "userId",
            ])
        );
        Assert.Equal("enc.v1.", WorkflowDataEncryptor.Marker);
    }

    private static SortedSet<string> JsonFieldNames(Type type) =>
        new(
            type.GetProperties()
                .Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
                .OfType<string>(),
            StringComparer.Ordinal
        );

    private static JsonObject CallbackState() =>
        Assert.IsType<JsonObject>(
            JsonSerializer.SerializeToNode(
                new WorkflowCallbackState
                {
                    Instance = new Instance { Id = $"1337/{Guid.NewGuid()}", AppId = "ttd/test-app" },
                    InstanceVersion = 1,
                    ProcessStateVersion = 1,
                    FormData = [],
                }
            )
        );

    private static AppCallbackPayload Payload(int deferCount) =>
        new()
        {
            CommandKey = "AnyCommand",
            WorkflowId = Guid.NewGuid(),
            StepId = Guid.NewGuid(),
            State = "state",
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            DeferCount = deferCount,
        };
}
