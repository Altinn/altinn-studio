using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

// Authentication is added at execution time to keep it out of the parent workflow's fingerprint. The engine request
// types it carries reject unknown fields too, except RetryStrategy, which the app also reads from engine responses.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record EnqueueAuxiliaryWorkflowsPayload(WorkflowEnqueueRequest EnqueueRequest) : CommandRequestPayload;

// The engine accepts the entire batch atomically under a single step ID.
internal sealed class EnqueueAuxiliaryWorkflows(
    IWorkflowEngineClient workflowEngineClient,
    IWorkflowCallbackTokenGenerator callbackTokenGenerator
) : WorkflowEngineCommandBase<EnqueueAuxiliaryWorkflowsPayload>
{
    public static string Key => "EnqueueAuxiliaryWorkflows";

    public override string GetKey() => Key;

    public override async Task<WorkflowEngineCommandResult> Execute(
        WorkflowEngineCommandContext context,
        EnqueueAuxiliaryWorkflowsPayload payload
    )
    {
        if (payload.EnqueueRequest.Workflows.Count == 0)
        {
            return FailedWorkflowEngineCommandResult.Permanent(
                $"{Key} expects at least one workflow in the pre-assembled enqueue request, got none",
                "InvalidPayloadException"
            );
        }

        try
        {
            List<WorkflowRequest> auxiliaryWorkflows = payload
                .EnqueueRequest.Workflows.Select(workflow =>
                    workflow with
                    {
                        State = context.Payload.State,
                        Links = [WorkflowRef.FromDatabaseId(context.Payload.WorkflowId)],
                    }
                )
                .ToList();

            await workflowEngineClient.EnqueueWorkflows(
                ns: $"{context.AppId.Org}/{context.AppId.App}",
                idempotencyKey: context.Payload.StepId.ToString(),
                collectionKey: ProcessNextRequestFactory.CreateCollectionKey(context.InstanceId),
                request: payload.EnqueueRequest with
                {
                    Context = JsonSerializer.SerializeToElement(
                        new AppWorkflowContext
                        {
                            Org = context.AppId.Org,
                            App = context.AppId.App,
                            InstanceOwnerPartyId = context.InstanceId.InstanceOwnerPartyId,
                            InstanceGuid = context.InstanceId.InstanceGuid,
                            CallbackToken = callbackTokenGenerator.GenerateToken(
                                context.InstanceId.InstanceGuid,
                                context.Actor,
                                auxiliaryWorkflows
                            ),
                        }
                    ),
                    Workflows = auxiliaryWorkflows,
                },
                cancellationToken: context.CancellationToken
            );

            return new SuccessfulWorkflowEngineCommandResult();
        }
        catch (Exception ex)
        {
            return FailedWorkflowEngineCommandResult.Retryable(ex);
        }
    }
}
