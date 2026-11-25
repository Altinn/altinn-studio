using System.Diagnostics;
using System.Text.Json.Serialization;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

/// <summary>
/// Request payload for the MintMailbox command: the pipeline and the item index of the external stage whose mailbox
/// this step opens, fixed at enqueue time and never re-derived.
/// </summary>
internal sealed record MintMailboxPayload(
    [property: JsonPropertyName("serviceTaskType")] string TaskType,
    int StageIndex,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Action = null
) : CommandRequestPayload
{
    [JsonIgnore]
    public PipelineId Pipeline => new(TaskType, Action);
}

/// <summary>
/// Opens the mailbox an external stage's send publishes as its reply address, as its own engine step immediately
/// before the send. A step of its own because the mint's outcome is durable and the send's is not: a send that
/// fails or defers re-runs against the mailbox this step published, and this step never runs again. Its
/// position is load-bearing in both directions — the deadline clock starts here, so nothing may mint before
/// the stages that precede the send, and the send must never go without an address.
/// </summary>
internal sealed class MintMailbox(
    AppImplementationFactory appImplementationFactory,
    IWorkflowEngineClient workflowEngineClient
) : WorkflowEngineCommandBase<MintMailboxPayload>
{
    public static string Key => "MintMailbox";

    public override string GetKey() => Key;

    public override async Task<WorkflowEngineCommandResult> Execute(
        WorkflowEngineCommandContext context,
        MintMailboxPayload payload
    )
    {
        PipelineId pipelineId = payload.Pipeline;
        try
        {
            ServiceTaskPipeline pipeline =
                appImplementationFactory.ResolvePipeline(pipelineId)
                ?? throw new ProcessException($"{pipelineId} is not registered");

            if (pipeline.Items.ElementAtOrDefault(payload.StageIndex) is not ServiceTaskItem.ExternalStage stage)
            {
                return FailedWorkflowEngineCommandResult.Permanent(
                    $"{pipelineId} composed an external stage at index "
                        + $"{payload.StageIndex} when this workflow was enqueued, but its pipeline now composes none "
                        + "at that index — stages were inserted, reordered or removed since it was enqueued. Resume "
                        + "the workflow on the code that enqueued it, or abandon it deliberately.",
                    "MailboxDeclarationNotFound"
                );
            }

            if (context.Payload.StepId == Guid.Empty)
            {
                return FailedWorkflowEngineCommandResult.Permanent(
                    $"The external stage at index {payload.StageIndex} opens a mailbox, but the workflow engine supplied no "
                        + "step id to key it on. A mailbox keyed on an empty id would be shared by every task in "
                        + "this application. Upgrade the workflow engine to a version that sends stepId.",
                    "MailboxStepIdMissing"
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
