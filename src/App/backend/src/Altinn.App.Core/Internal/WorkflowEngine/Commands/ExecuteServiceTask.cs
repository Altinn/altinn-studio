using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

/// <summary>
/// Request payload for the ExecuteServiceTask command: the pipeline, and the one pipeline item this engine step runs,
/// named by its position in <see cref="ServiceTaskPipeline.Items"/>. That item is the whole payload — a step says what
/// it runs, never what runs after it, which the step derives from the pipeline it resolves when it runs. An external
/// stage's send and its receive steps carry the same index.
/// </summary>
/// <remarks>
/// <see cref="ItemIndex"/> is semantically required but nullable: deserialization runs outside any handler, so
/// a non-nullable <c>int</c> would either throw an old index-less payload out as an unhandled callback
/// exception or bind <c>0</c> and silently dispatch the pipeline's first item. Guarded in
/// <see cref="ExecuteServiceTask.Execute"/> so the refusal is a legible permanent failure.
/// <see cref="TaskType"/> keeps the JSON name <c>serviceTaskType</c>, here and in <see cref="MintMailboxPayload"/>:
/// steps enqueued before action pipelines carry it, and the workflow engine's dashboard titles steps by it.
/// </remarks>
internal sealed record ExecuteServiceTaskPayload(
    [property: JsonPropertyName("serviceTaskType")] string TaskType,
    int? ItemIndex = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Action = null
) : CommandRequestPayload
{
    [JsonIgnore]
    public PipelineId Pipeline => new(TaskType, Action);
}

internal sealed class ExecuteServiceTask(
    AppImplementationFactory appImplementationFactory,
    MailboxDeliveryEnvelope deliveryEnvelope,
    Telemetry? telemetry = null
) : WorkflowEngineCommandBase<ExecuteServiceTaskPayload>
{
    public static string Key => "ExecuteServiceTask";

    /// <summary>
    /// Service tasks routinely call slow external systems, so they get a far more generous default timeout
    /// than the engine's. A task overrides it per step, where its pipeline composes the step.
    /// </summary>
    internal static readonly TimeSpan DefaultServiceTaskTimeout = TimeSpan.FromMinutes(10);

    public override string GetKey() => Key;

    public override ProcessStepOptions? DefaultStepOptions { get; } =
        new() { MaxExecutionTime = DefaultServiceTaskTimeout };

    public override async Task<WorkflowEngineCommandResult> Execute(
        WorkflowEngineCommandContext context,
        ExecuteServiceTaskPayload payload
    )
    {
        IInstanceDataMutator instanceDataMutator = context.InstanceDataMutator;
        Instance instance = context.InstanceDataMutator.Instance;
        ProcessState? processState = instance.Process;
        if (processState is null)
        {
            return FailedWorkflowEngineCommandResult.Permanent(
                "Executing a service task requires an active process state.",
                nameof(InvalidOperationException)
            );
        }
        PipelineId pipelineId = payload.Pipeline;

        using Activity? activity = telemetry?.StartProcessExecuteServiceTaskActivity(instance, pipelineId);

        // Refused before task resolution: inside the try below, a resolution throw becomes a retryable
        // failure, and no retry fixes a payload.
        if (payload.ItemIndex is not { } itemIndex)
        {
            return MissingItemIndex(pipelineId);
        }

        try
        {
            ServiceTaskPipeline pipeline =
                appImplementationFactory.ResolvePipeline(pipelineId)
                ?? throw new ProcessException($"{pipelineId} is not registered");

            StageContext serviceTaskContext = StageExecution.CreateContext(context);

            // A receive step carries the same item index as its stage's send; the engine's rendezvous, present on a
            // receive workflow's step and never on another, is what tells the two apart.
            AppCallbackMailbox? rendezvous = context.Payload.Mailbox;
            WorkflowEngineCommandResult result = pipeline.Items.ElementAtOrDefault(itemIndex) switch
            {
                null => PipelineItemNotFound(pipelineId, itemIndex),

                ServiceTaskItem.Stage when rendezvous is not null => MailboxReceiptOnStage(pipelineId, itemIndex),

                ServiceTaskItem.Stage stage => ServiceTaskRelay.DecideStage(
                    await stage.Work(serviceTaskContext),
                    pipelineId,
                    context.Payload.StepId,
                    context.StateCarry,
                    itemIndex,
                    pipeline
                ),

                ServiceTaskItem.ExternalStage external when rendezvous is { } receipt => await ExecuteReply(
                    context,
                    external,
                    receipt,
                    itemIndex,
                    pipelineId,
                    serviceTaskContext,
                    pipeline
                ),

                ServiceTaskItem.ExternalStage external => await ExecuteSend(
                    context,
                    external,
                    itemIndex,
                    pipelineId,
                    serviceTaskContext
                ),

                { } item => throw new UnreachableException($"Unknown pipeline item type: {item.GetType().Name}"),
            };

            return result;
        }
        catch (Exception ex)
        {
            activity?.Errored(ex);
            return FailedWorkflowEngineCommandResult.Retryable(ex);
        }
    }

    /// <summary>
    /// An external stage's send: handed the reply address the mint step right before it opened, so it can publish
    /// it.
    /// </summary>
    private static async Task<WorkflowEngineCommandResult> ExecuteSend(
        WorkflowEngineCommandContext context,
        ServiceTaskItem.ExternalStage stage,
        int stageIndex,
        PipelineId pipelineId,
        StageContext serviceTaskContext
    )
    {
        if (context.StateCarry.FindMailbox(stageIndex) is not { } carried)
        {
            return FailedWorkflowEngineCommandResult.Permanent(
                $"{pipelineId} sends with a reply address from the external stage at index {stageIndex}, "
                    + "but no mailbox id for it reached this step in the workflow state. Either this "
                    + "workflow was enqueued before the item was an external stage — its step list was fixed then, "
                    + "and holds no mint step to record an id — or the mint step ran immediately before this step "
                    + "and its record did not survive into this step's state.",
                "MailboxIdMissingFromState"
            );
        }

        ReplyAddress address = new() { Id = carried.Id, Deadline = carried.Deadline };
        return ServiceTaskRelay.DecideSend(
            await stage.Send(serviceTaskContext, address),
            pipelineId,
            context.Payload.StepId,
            context.StateCarry,
            carried,
            stage,
            stageIndex
        );
    }

    /// <summary>
    /// One receive step of an external stage: exactly one reply, or the news that the reply address closed. Every
    /// disagreement between the engine's rendezvous and this pipeline is a permanent failure — either wrong answer
    /// would end the wait falsely.
    /// </summary>
    private async Task<WorkflowEngineCommandResult> ExecuteReply(
        WorkflowEngineCommandContext context,
        ServiceTaskItem.ExternalStage stage,
        AppCallbackMailbox receipt,
        int stageIndex,
        PipelineId pipelineId,
        StageContext serviceTaskContext,
        ServiceTaskPipeline pipeline
    )
    {
        if ((receipt.Delivery is null) == (receipt.DisposedReason is null))
        {
            return FailedWorkflowEngineCommandResult.Permanent(
                $"{pipelineId} was handed a mailbox rendezvous carrying "
                    + (
                        receipt.Delivery is null
                            ? "neither a message nor a reason the mailbox closed"
                            : "both a message and a reason the mailbox closed"
                    )
                    + ". Exactly one of the two is always present, so this callback cannot be answered.",
                "MailboxReceiptAmbiguous"
            );
        }

        ServiceTaskReplyResult result;
        // An action pipeline that ends here moves the process as the message's sender, or as the service owner when
        // the message has none or the mailbox closed. A service task ends as the workflow's actor, the caller that
        // entered the task.
        Actor endingActor;
        if (receipt.Delivery is { } delivery)
        {
            // Opening the envelope is what makes the mailbox id, pipeline, idempotency key and sender
            // trustworthy — all are read from the delivered callback.
            MailboxDelivery opened;
            try
            {
                opened = deliveryEnvelope.Unwrap(delivery.Payload, receipt.Id, pipelineId, delivery.IdempotencyKey);
            }
            catch (MailboxDeliveryEnvelopeException ex)
            {
                return DeliveryEnvelopeInvalid(pipelineId, receipt, ex);
            }

            endingActor = opened.Sender ?? ServiceOwner(context);
            result = await stage.OnReply(
                serviceTaskContext,
                new ServiceTaskReply
                {
                    Payload = opened.Body,
                    IdempotencyKey = delivery.IdempotencyKey,
                    AcceptedAt = delivery.AcceptedAt,
                    Position = receipt.Seq,
                    Sender = opened.Sender,
                }
            );
        }
        else if (stage.OnTimeout is { } onTimeout)
        {
            endingActor = ServiceOwner(context);
            result = await onTimeout(serviceTaskContext);
        }
        else
        {
            return NoReplyInTime(pipelineId, stage, stageIndex);
        }

        return ServiceTaskRelay.DecideReply(
            result,
            pipelineId,
            context.Payload.StepId,
            receipt,
            context.StateCarry,
            stage,
            stageIndex,
            pipeline,
            endingActor: pipelineId.IsActionPipeline ? endingActor : null
        );
    }

    /// <summary>
    /// The service owner, in the language of the caller that started the action pipeline, which every hop of it
    /// runs as. No authentication level, so the events it writes record level 0.
    /// </summary>
    private static Actor ServiceOwner(WorkflowEngineCommandContext context) =>
        new() { OrgId = context.AppId.Org, Language = context.Payload.Actor.Language };

    /// <summary>
    /// The reply address of an external stage with no <c>onTimeout</c> closed before its reply handler was done:
    /// the task fails, naming the stage and its timeout.
    /// </summary>
    private static FailedWorkflowEngineCommandResult NoReplyInTime(
        PipelineId pipelineId,
        ServiceTaskItem.ExternalStage stage,
        int stageIndex
    ) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"{pipelineId} failed: the reply address of "
                + (
                    stage.DisplayName is { } name
                        ? $"its stage '{name}' (index {stageIndex})"
                        : $"its stage at index {stageIndex}"
                )
                + " closed before the replies were handled, because its timeout of "
                + $"{stage.Timeout.ToString("c", CultureInfo.InvariantCulture)} ran out or an operator closed it. "
                + "The stage composes no onTimeout to carry on without the replies.",
            "ServiceTaskReplyTimedOut"
        );

    private static FailedWorkflowEngineCommandResult PipelineItemNotFound(PipelineId pipelineId, int itemIndex) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"{pipelineId} composes no pipeline item at index {itemIndex}. A pipeline's "
                + "indexes are positions in its composition: if stages were inserted, reordered or removed since "
                + "this workflow was enqueued, every index behind the change has "
                + "moved. Resume the workflow on the code that enqueued it, or abandon it deliberately.",
            "PipelineItemNotFound"
        );

    private static FailedWorkflowEngineCommandResult MailboxReceiptOnStage(PipelineId pipelineId, int itemIndex) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"{pipelineId} was handed a mailbox message at the stage at index {itemIndex}, "
                + "but only an external stage handles replies. Either the pipeline was reshaped since this "
                + "workflow was enqueued, so the index this step carries now lands on a stage, or the workflow "
                + "was not built by this application's pipeline expansion.",
            "MailboxReceiptOnStage"
        );

    private static FailedWorkflowEngineCommandResult MissingItemIndex(PipelineId pipelineId) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"{pipelineId} has a step that names no pipeline item. Every step of a pipeline — "
                + "its stages, and an external stage's send and replies alike — names the one item it runs by "
                + "that item's index, so this workflow was enqueued by a version of this app-lib that "
                + "identified steps differently. Resume it on the version that enqueued it, or abandon it "
                + "deliberately.",
            "InvalidPayloadException"
        );

    private static FailedWorkflowEngineCommandResult DeliveryEnvelopeInvalid(
        PipelineId pipelineId,
        AppCallbackMailbox receipt,
        MailboxDeliveryEnvelopeException ex
    ) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"{pipelineId} was delivered a message at position {receipt.Seq} of "
                + $"mailbox {receipt.Id} that cannot be opened as one this application sealed: it was never "
                + "sealed by IServiceTaskReplyForwarder, was altered after forwarding, was sealed for a "
                + "different mailbox, pipeline or message id, or was sealed with a WorkflowEngineCallback "
                + "app code that has since expired or been unmounted. The last is reachable without anything "
                + "being wrong with the message: a message can wait unread at its position while the replies "
                + "before it are handled, so a long wait can outlive the code that sealed one of its "
                + "messages. "
                + ex.Message,
            "MailboxDeliveryEnvelopeInvalid"
        );

    /// <summary>
    /// Reason code for every failure a service task's own code reported, whichever step reported it. One
    /// definition, shared with <see cref="ServiceTaskRelay"/> — the code is operator-visible.
    /// </summary>
    internal const string FailedReasonCode = "ServiceTaskFailedException";

    /// <summary>The sentence such a failure is reported as, shared with <see cref="ServiceTaskRelay"/>.</summary>
    internal static string FailedMessage(PipelineId pipelineId, string errorMessage) =>
        $"{pipelineId} failed: {errorMessage}";
}
