using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

// A missing index must fail validation instead of dispatching the first item.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ExecuteServiceTaskPayload(string ServiceTaskType, int? ItemIndex = null) : CommandRequestPayload;

internal sealed class ExecuteServiceTask(
    AppImplementationFactory appImplementationFactory,
    MailboxDeliveryEnvelope deliveryEnvelope,
    Telemetry? telemetry = null
) : UnitOfWorkCommandBase<ExecuteServiceTaskPayload>
{
    public static string Key => "ExecuteServiceTask";

    internal static readonly TimeSpan DefaultServiceTaskTimeout = TimeSpan.FromMinutes(10);

    public override string GetKey() => Key;

    public override ProcessStepOptions? DefaultStepOptions { get; } =
        new() { MaxExecutionTime = DefaultServiceTaskTimeout };

    public override Task<WorkflowEngineCommandResult> Execute(
        UnitOfWorkCommandContext context,
        ExecuteServiceTaskPayload payload
    ) => Run(context, payload, followCommitted: false);

    public override Task<WorkflowEngineCommandResult> FollowCommittedRun(
        UnitOfWorkCommandContext context,
        ExecuteServiceTaskPayload payload
    ) => Run(context, payload, followCommitted: true);

    private async Task<WorkflowEngineCommandResult> Run(
        UnitOfWorkCommandContext context,
        ExecuteServiceTaskPayload payload,
        bool followCommitted
    )
    {
        Instance instance = context.InstanceDataMutator.Instance;
        ProcessState? processState = instance.Process;
        if (processState is null)
        {
            return FailedWorkflowEngineCommandResult.Permanent(
                "Executing a service task requires an active process state.",
                nameof(InvalidOperationException)
            );
        }
        string serviceTaskType = payload.ServiceTaskType;

        using Activity? activity = telemetry?.StartProcessExecuteServiceTaskActivity(instance, serviceTaskType);

        if (payload.ItemIndex is not { } itemIndex)
        {
            return MissingItemIndex(serviceTaskType);
        }

        try
        {
            if (appImplementationFactory.FindServiceTask(serviceTaskType) is not { } serviceTask)
            {
                return UnreadableCallback.Defer(context.Payload, NoServiceTask(serviceTaskType));
            }

            ServiceTaskPipeline pipeline = serviceTask.ResolvePipeline();

            return ResolveItem(context, pipeline, itemIndex, serviceTaskType) switch
            {
                ResolvedItem.Refused refused => refused.Failure,
                ResolvedItem.Step step when followCommitted => FollowCommittedStep(context, itemIndex, step),
                ResolvedItem.Step step => ServiceTaskRelay.Decide(
                    await step.RunHandler(),
                    serviceTaskType,
                    step.Derive
                ),
                { } other => throw new UnreachableException($"Unknown resolution: {other.GetType().Name}"),
            };
        }
        catch (MailboxDeliveryEnvelopeException ex) when (context.Payload.Mailbox is { } receipt)
        {
            return DeliveryEnvelopeInvalid(serviceTaskType, receipt, ex);
        }
        catch (Exception ex)
        {
            // A concurrent run can have committed this step. The callback resolves that conflict.
            if (ex is not DataElementContentConflictException)
                activity?.Errored(ex);
            return FailedWorkflowEngineCommandResult.FromException(ex);
        }
    }

    private static WorkflowEngineCommandResult FollowCommittedStep(
        UnitOfWorkCommandContext context,
        int itemIndex,
        ResolvedItem.Step step
    )
    {
        // The delivery code can expire after commit. The signed state still identifies the mailbox.
        if (context.Payload.Mailbox is { } receipt && context.StateCarry.FindMailbox(itemIndex)?.Id != receipt.Id)
        {
            return FailedWorkflowEngineCommandResult.Permanent(
                $"The mailbox for the committed reply does not match the mailbox in the callback state at index {itemIndex}.",
                "MailboxReceiptMismatch"
            );
        }

        return new CommittedRunWorkflowEngineCommandResult { Derive = step.Derive };
    }

    private abstract record ResolvedItem
    {
        private ResolvedItem() { }

        public sealed record Step(
            Func<Task<ServiceTaskReplyResult>> RunHandler,
            Func<ServiceTaskVerdict, WorkflowEngineCommandResult> Derive
        ) : ResolvedItem;

        public sealed record Refused(FailedWorkflowEngineCommandResult Failure) : ResolvedItem;
    }

    private ResolvedItem ResolveItem(
        UnitOfWorkCommandContext context,
        ServiceTaskPipeline pipeline,
        int itemIndex,
        string serviceTaskType
    )
    {
        StageContext serviceTaskContext = StageExecution.CreateContext(context);

        // The send and receive steps share an index. Only a receive carries a rendezvous.
        AppCallbackMailbox? rendezvous = context.Payload.Mailbox;
        return pipeline.Items.ElementAtOrDefault(itemIndex) switch
        {
            null => new ResolvedItem.Refused(PipelineItemNotFound(serviceTaskType, itemIndex)),

            ServiceTaskItem.Stage when rendezvous is not null => new ResolvedItem.Refused(
                MailboxReceiptOnStage(serviceTaskType, itemIndex)
            ),

            ServiceTaskItem.Stage stage => new ResolvedItem.Step(
                async () => await stage.Work(serviceTaskContext),
                ServiceTaskRelay.DeriveStage(serviceTaskType, context.StateCarry, itemIndex, pipeline)
            ),

            ServiceTaskItem.ExternalStage external when rendezvous is { } receipt => ResolveReply(
                context,
                external,
                receipt,
                itemIndex,
                serviceTaskType,
                serviceTaskContext,
                pipeline
            ),

            ServiceTaskItem.ExternalStage external => ResolveSend(
                context,
                external,
                itemIndex,
                serviceTaskType,
                serviceTaskContext
            ),

            { } item => throw new UnreachableException($"Unknown pipeline item type: {item.GetType().Name}"),
        };
    }

    private static ResolvedItem ResolveSend(
        UnitOfWorkCommandContext context,
        ServiceTaskItem.ExternalStage stage,
        int stageIndex,
        string serviceTaskType,
        StageContext serviceTaskContext
    )
    {
        if (context.StateCarry.FindMailbox(stageIndex) is not { } carried)
        {
            return new ResolvedItem.Refused(
                FailedWorkflowEngineCommandResult.Permanent(
                    $"The external stage at index {stageIndex} of service task '{serviceTaskType}' sends with a reply "
                        + "address, but no mailbox id for it reached this step in the workflow state. Either this "
                        + "workflow was enqueued before the item was an external stage — its step list was fixed then, "
                        + "and holds no mint step to record an id — or the mint step ran immediately before this step "
                        + "and its record did not survive into this step's state.",
                    "MailboxIdMissingFromState"
                )
            );
        }

        ReplyAddress address = new() { Id = carried.Id, Deadline = carried.Deadline };
        return new ResolvedItem.Step(
            async () => await stage.Send(serviceTaskContext, address),
            ServiceTaskRelay.DeriveSend(serviceTaskType, context.StateCarry, carried, stage, stageIndex)
        );
    }

    private ResolvedItem ResolveReply(
        UnitOfWorkCommandContext context,
        ServiceTaskItem.ExternalStage stage,
        AppCallbackMailbox receipt,
        int stageIndex,
        string serviceTaskType,
        StageContext serviceTaskContext,
        ServiceTaskPipeline pipeline
    )
    {
        if ((receipt.Delivery is null) == (receipt.DisposedReason is null))
        {
            return new ResolvedItem.Refused(
                FailedWorkflowEngineCommandResult.Permanent(
                    $"Service task '{serviceTaskType}' was handed a mailbox rendezvous carrying "
                        + (
                            receipt.Delivery is null
                                ? "neither a message nor a reason the mailbox closed"
                                : "both a message and a reason the mailbox closed"
                        )
                        + ". Exactly one of the two is always present, so this callback cannot be answered.",
                    "MailboxReceiptAmbiguous"
                )
            );
        }

        Func<ServiceTaskVerdict, WorkflowEngineCommandResult> derive = ServiceTaskRelay.DeriveReply(
            serviceTaskType,
            receipt,
            context.StateCarry,
            stage,
            stageIndex,
            pipeline
        );

        if (receipt.Delivery is { } delivery)
        {
            return new ResolvedItem.Step(RunReply, derive);

            Task<ServiceTaskReplyResult> RunReply()
            {
                var reply = new ServiceTaskReply
                {
                    Payload = deliveryEnvelope.Unwrap(
                        delivery.Payload,
                        receipt.Id,
                        serviceTaskType,
                        delivery.IdempotencyKey
                    ),
                    IdempotencyKey = delivery.IdempotencyKey,
                    AcceptedAt = delivery.AcceptedAt,
                    Position = receipt.Seq,
                };
                return stage.OnReply(serviceTaskContext, reply);
            }
        }

        if (stage.OnTimeout is { } onTimeout)
        {
            return new ResolvedItem.Step(async () => await onTimeout(serviceTaskContext), derive);
        }

        return new ResolvedItem.Refused(NoReplyInTime(serviceTaskType, stage, stageIndex));
    }

    private static FailedWorkflowEngineCommandResult NoReplyInTime(
        string serviceTaskType,
        ServiceTaskItem.ExternalStage stage,
        int stageIndex
    ) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"Service task '{serviceTaskType}' failed: the reply address of "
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

    private static FailedWorkflowEngineCommandResult PipelineItemNotFound(string serviceTaskType, int itemIndex) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"Service task '{serviceTaskType}' composes no pipeline item at index {itemIndex}. A pipeline's "
                + "indexes are positions in its composition: if stages were inserted, reordered or removed since "
                + "this workflow was enqueued, every index behind the change has "
                + "moved. Resume the workflow on the code that enqueued it.",
            "PipelineItemNotFound"
        );

    private static FailedWorkflowEngineCommandResult MailboxReceiptOnStage(string serviceTaskType, int itemIndex) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"The stage at index {itemIndex} of service task '{serviceTaskType}' was handed a mailbox message, "
                + "but only an external stage handles replies. Either the pipeline was reshaped since this "
                + "workflow was enqueued, so the index this step carries now lands on a stage, or the workflow "
                + "was not built by this application's pipeline expansion.",
            "MailboxReceiptOnStage"
        );

    private static FailedWorkflowEngineCommandResult MissingItemIndex(string serviceTaskType) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"A step of service task '{serviceTaskType}' names no pipeline item. Every step of a pipeline — "
                + "its stages, and an external stage's send and replies alike — names the one item it runs by "
                + "that item's index, so this workflow was enqueued by a version of this app-lib that "
                + "identified steps differently. Resume it on the version that enqueued it.",
            "InvalidPayloadException"
        );

    private static FailedWorkflowEngineCommandResult DeliveryEnvelopeInvalid(
        string serviceTaskType,
        AppCallbackMailbox receipt,
        MailboxDeliveryEnvelopeException ex
    ) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"The message delivered to service task '{serviceTaskType}' at position {receipt.Seq} of "
                + $"mailbox {receipt.Id} cannot be opened as one this application sealed: it was never "
                + "sealed by IServiceTaskReplyForwarder, was altered after forwarding, was sealed for a "
                + "different mailbox, service task or message id, or was sealed with a WorkflowEngineCallback "
                + "app code that has since expired or been unmounted. The last is reachable without anything "
                + "being wrong with the message: a message can wait unread at its position while the replies "
                + "before it are handled, so a long wait can outlive the code that sealed one of its "
                + "messages. "
                + ex.Message,
            "MailboxDeliveryEnvelopeInvalid"
        );

    internal static string NoServiceTask(string serviceTaskType) =>
        $"This pod has no service task '{serviceTaskType}'.";

    internal const string FailedReasonCode = "ServiceTaskFailedException";

    internal static string FailedMessage(string serviceTaskType, string errorMessage) =>
        $"Service task '{serviceTaskType}' failed: {errorMessage}";
}
