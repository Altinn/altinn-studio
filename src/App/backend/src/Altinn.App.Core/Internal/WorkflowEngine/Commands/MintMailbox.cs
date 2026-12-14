using System.Diagnostics;
using System.Text.Json.Serialization;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

/// <summary>
/// Request payload for the MintMailbox command: the service task type and the item index of the external stage
/// whose mailbox this step opens, fixed at enqueue time and never re-derived.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MintMailboxPayload(string ServiceTaskType, int StageIndex) : CommandRequestPayload;

// A separate step starts the deadline just before the send and keeps the address stable across send retries.
internal sealed class MintMailbox(
    AppImplementationFactory appImplementationFactory,
    IWorkflowEngineClient workflowEngineClient
) : WorkflowEngineCommandBase<MintMailboxPayload>
{
    public static string Key => "MintMailbox";

    public override string GetKey() => Key;

    // Storage doesn't persist the mailbox address. Repeating the idempotent mint recovers it.
    public override Task<WorkflowEngineCommandResult> FollowCommittedRun(
        WorkflowEngineCommandContext context,
        MintMailboxPayload payload
    ) => Execute(context, payload);

    public override async Task<WorkflowEngineCommandResult> Execute(
        WorkflowEngineCommandContext context,
        MintMailboxPayload payload
    )
    {
        try
        {
            if (appImplementationFactory.FindServiceTask(payload.ServiceTaskType) is not { } serviceTask)
            {
                return UnreadableCallback.Defer(
                    context.Payload,
                    ExecuteServiceTask.NoServiceTask(payload.ServiceTaskType)
                );
            }

            ServiceTaskPipeline pipeline = serviceTask.ResolvePipeline();

            if (pipeline.Items.ElementAtOrDefault(payload.StageIndex) is not ServiceTaskItem.ExternalStage stage)
            {
                return FailedWorkflowEngineCommandResult.Permanent(
                    $"Service task '{payload.ServiceTaskType}' composed an external stage at index "
                        + $"{payload.StageIndex} when this workflow was enqueued, but its pipeline now composes none "
                        + "at that index — stages were inserted, reordered or removed since it was enqueued. Resume "
                        + "the workflow on the code that enqueued it, or abandon it deliberately.",
                    "MailboxDeclarationNotFound"
                );
            }

            MailboxMintResult result = await workflowEngineClient.MintMailbox(
                $"{context.AppId.Org}/{context.AppId.App}",
                new MailboxCreateRequest
                {
                    IdempotencyKey = context.Payload.StepId.ToString(),
                    Timeout = stage.Timeout,
                    CollectionKey = ProcessNextRequestFactory.CreateCollectionKey(context.InstanceId),
                },
                context.CancellationToken
            );

            switch (result)
            {
                case MailboxMintResult.Minted minted:
                    // The address must outlive this step: the send reads it from here and hands it to the first
                    // receiver, and neither can re-derive this mint's key.
                    context.StateCarry.RecordMailbox(payload.StageIndex, minted.Mailbox.Id, minted.Mailbox.Deadline);
                    return new SuccessfulWorkflowEngineCommandResult();

                case MailboxMintResult.Rejected rejected:
                    return FailedWorkflowEngineCommandResult.Permanent(
                        $"The workflow engine refused the mailbox of the external stage at index "
                            + $"{payload.StageIndex}: {rejected.Detail}",
                        "MailboxRejected"
                    );

                case MailboxMintResult.AtCapacity atCapacity:
                    return FailedWorkflowEngineCommandResult.Retryable(
                        $"The workflow engine could not open the mailbox for the external stage at index "
                            + $"{payload.StageIndex} yet: {atCapacity.Detail}",
                        "MailboxAtCapacity"
                    );

                default:
                    throw new UnreachableException($"Unknown mailbox mint result type: {result.GetType().Name}");
            }
        }
        catch (Exception ex)
        {
            // Safe to retry: the send after this step has not run, so nothing has been sent twice.
            return FailedWorkflowEngineCommandResult.Retryable(ex);
        }
    }
}
