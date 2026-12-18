using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Internal.WorkflowEngine;

// A step enqueues at most one successor, so its ID identifies the enqueue across retries.
internal sealed class ServiceTaskRelay
{
    private readonly IWorkflowEngineClient _workflowEngineClient;
    private readonly IWorkflowCallbackTokenGenerator _callbackTokenGenerator;
    private readonly ProcessStepOptionsResolver _stepOptionsResolver;
    private readonly WorkflowDataEncryptor _encryptor;
    private readonly IProcessEngine _processEngine;

    public ServiceTaskRelay(
        IWorkflowEngineClient workflowEngineClient,
        IWorkflowCallbackTokenGenerator callbackTokenGenerator,
        ProcessStepOptionsResolver stepOptionsResolver,
        WorkflowDataEncryptor encryptor,
        IProcessEngine processEngine
    )
    {
        _workflowEngineClient = workflowEngineClient;
        _callbackTokenGenerator = callbackTokenGenerator;
        _stepOptionsResolver = stepOptionsResolver;
        _encryptor = encryptor;
        _processEngine = processEngine;
    }

    internal static Func<ServiceTaskVerdict, WorkflowEngineCommandResult> DeriveStage(
        string serviceTaskType,
        WorkflowCallbackStateCarry carry,
        int stageIndex,
        ServiceTaskPipeline pipeline
    ) =>
        verdict =>
            verdict switch
            {
                ServiceTaskVerdict.Completed => CarryOn(serviceTaskType, carry, stageIndex, pipeline, closing: null),
                ServiceTaskVerdict.EndTask end => EndTask(end.Action, carry),
                _ => VerdictDoesNotFit(serviceTaskType, verdict, $"the stage at index {stageIndex}"),
            };

    internal static Func<ServiceTaskVerdict, WorkflowEngineCommandResult> DeriveSend(
        string serviceTaskType,
        WorkflowCallbackStateCarry carry,
        CarriedMailbox mailbox,
        ServiceTaskItem.ExternalStage stage,
        int stageIndex
    ) =>
        verdict =>
            verdict switch
            {
                ServiceTaskVerdict.Completed => new SuccessfulWorkflowEngineCommandResult
                {
                    ServiceTaskContinuation = new ServiceTaskContinuation.ContinueAfterStage(
                        new ServiceTaskHandover(
                            stageIndex,
                            WorkflowStepSet.PlanReceive(serviceTaskType, stage, stageIndex),
                            new MailboxTarget(mailbox.Id, stageIndex)
                        )
                    ),
                },
                ServiceTaskVerdict.EndTask end => EndTask(end.Action, carry),
                _ => VerdictDoesNotFit(serviceTaskType, verdict, $"the send of the stage at index {stageIndex}"),
            };

    internal static Func<ServiceTaskVerdict, WorkflowEngineCommandResult> DeriveReply(
        string serviceTaskType,
        AppCallbackMailbox receipt,
        WorkflowCallbackStateCarry carry,
        ServiceTaskItem.ExternalStage stage,
        int stageIndex,
        ServiceTaskPipeline pipeline
    ) =>
        verdict =>
            verdict switch
            {
                ServiceTaskVerdict.AwaitNextReply => new SuccessfulWorkflowEngineCommandResult
                {
                    ServiceTaskContinuation = new ServiceTaskContinuation.AwaitNextMessage(
                        receipt.Id,
                        serviceTaskType,
                        stageIndex,
                        receipt.Seq,
                        stage.StepOptions,
                        stage.ReplyDisplayName
                    ),
                },
                ServiceTaskVerdict.Completed => CarryOn(
                    serviceTaskType,
                    carry,
                    stageIndex,
                    pipeline,
                    closing: receipt.Id
                ),
                ServiceTaskVerdict.EndTask end => EndTask(end.Action, carry),
                _ => VerdictDoesNotFit(
                    serviceTaskType,
                    verdict,
                    $"the reply handler of the stage at index {stageIndex}"
                ),
            };

    internal static WorkflowEngineCommandResult Decide(
        ServiceTaskReplyResult result,
        string serviceTaskType,
        Func<ServiceTaskVerdict, WorkflowEngineCommandResult> derive
    )
    {
        ServiceTaskVerdict? verdict = result switch
        {
            ServiceTaskAwaitNextReplyResult => new ServiceTaskVerdict.AwaitNextReply(),
            CompletedServiceTaskResult => new ServiceTaskVerdict.Completed(),
            EndedServiceTaskResult ended => new ServiceTaskVerdict.EndTask(ended.Action),
            _ => null,
        };

        return verdict is null
            ? DeferOrFail(result, serviceTaskType)
            : new DecidedWorkflowEngineCommandResult { Verdict = verdict, Derive = derive };
    }

    private static WorkflowEngineCommandResult CarryOn(
        string serviceTaskType,
        WorkflowCallbackStateCarry carry,
        int itemIndex,
        ServiceTaskPipeline pipeline,
        Guid? closing
    )
    {
        if (pipeline.IsLast(itemIndex))
        {
            return EndTask(action: null, carry);
        }

        var handover = new ServiceTaskHandover(
            itemIndex,
            WorkflowStepSet.PlanItem(serviceTaskType, pipeline, itemIndex + 1)
        );
        if (closing is not { } mailboxId)
        {
            return new SuccessfulWorkflowEngineCommandResult
            {
                ServiceTaskContinuation = new ServiceTaskContinuation.ContinueAfterStage(handover),
            };
        }

        return new SuccessfulWorkflowEngineCommandResult
        {
            ServiceTaskContinuation = new ServiceTaskContinuation.CloseAndContinue(mailboxId, handover),
        };
    }

    private static WorkflowEngineCommandResult EndTask(string? action, WorkflowCallbackStateCarry carry)
    {
        // A task has at most one open mailbox.
        if (carry.OpenMailbox is not { } open)
        {
            return new SuccessfulWorkflowEngineCommandResult { ProcessNextContinuation = new(action) };
        }

        return new SuccessfulWorkflowEngineCommandResult
        {
            ProcessNextContinuation = new(action),
            ServiceTaskContinuation = new ServiceTaskContinuation.CloseAndEndTask(open.Id),
        };
    }

    private static WorkflowEngineCommandResult DeferOrFail(ServiceTaskReplyResult result, string serviceTaskType) =>
        result switch
        {
            DeferredServiceTaskResult deferred => new DeferredWorkflowEngineCommandResult
            {
                Delay = deferred.Delay,
                Reason = deferred.Reason,
            },
            FailedServiceTaskResult { Kind: FailureKind.Permanent } failed =>
                FailedWorkflowEngineCommandResult.Permanent(
                    ExecuteServiceTask.FailedMessage(serviceTaskType, failed.ErrorMessage),
                    ExecuteServiceTask.FailedReasonCode
                ),
            FailedServiceTaskResult failed => FailedWorkflowEngineCommandResult.Retryable(
                ExecuteServiceTask.FailedMessage(serviceTaskType, failed.ErrorMessage),
                ExecuteServiceTask.FailedReasonCode
            ),
            // Reachable from app code: the result roots declare no callable constructor, but they are records,
            // and C# forbids narrowing a record's synthesized copy constructor, so chaining it still compiles.
            // Permanent, not a throw — the outer catch in ExecuteServiceTask would retry an author error forever.
            _ => FailedWorkflowEngineCommandResult.Permanent(
                $"Service task '{serviceTaskType}' returned {StageExecution.DescribeResult(result)}, which this "
                    + "version of the app-lib cannot act on. Return one of the results the factory methods of "
                    + $"{nameof(ServiceTaskResult)} and {nameof(ServiceTaskReplyResult)} produce "
                    + $"({nameof(ServiceTaskResult.Completed)}, {nameof(ServiceTaskResult.EndTask)}, "
                    + $"{nameof(ServiceTaskResult.Defer)}, {nameof(ServiceTaskResult.FailedRetryable)}, "
                    + $"{nameof(ServiceTaskResult.FailedPermanent)} or {nameof(ServiceTaskReplyResult.AwaitNextReply)} "
                    + "from a reply handler) — never a type of your own, and never null.",
                "ServiceTaskResultUnknown"
            ),
        };

    internal static FailedWorkflowEngineCommandResult VerdictDoesNotFit(
        string serviceTaskType,
        ServiceTaskVerdict verdict,
        string item
    ) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"A run of this step of service task '{serviceTaskType}' committed a result of kind "
                + $"'{ServiceTaskVerdictFormat.KindOf(verdict)}', which {item} cannot return. The pipeline was "
                + "reshaped since that run. Resume the workflow on the code that enqueued it, or abandon it "
                + "deliberately.",
            "ServiceTaskResultMismatch"
        );

    public async Task Continue(
        ServiceTaskContinuation continuation,
        ServiceTaskRelayRequest request,
        CancellationToken cancellationToken
    )
    {
        // Close the mailbox before starting a successor so late messages cannot land in it.
        switch (continuation)
        {
            case ServiceTaskContinuation.AwaitNextMessage awaitNext:
                await EnqueueSuccessor(
                    ReceiveOperationId(
                        request,
                        "after message " + awaitNext.Position.ToString(CultureInfo.InvariantCulture)
                    ),
                    [
                        WorkflowStepSet.CreateItemStep(
                            awaitNext.ServiceTaskType,
                            awaitNext.StageIndex,
                            awaitNext.HandlerStepOptions,
                            awaitNext.HandlerStepName
                        ),
                    ],
                    awaitNext.MailboxId,
                    request,
                    cancellationToken
                );
                return;

            case ServiceTaskContinuation.ContinueAfterStage afterStage:
                await HandOver(afterStage.Handover, request, cancellationToken);
                return;

            case ServiceTaskContinuation.CloseAndEndTask conclude:
                await _workflowEngineClient.CloseMailbox(
                    GetNamespace(request.AppId),
                    conclude.MailboxId,
                    cancellationToken
                );
                await EnqueueAfterWorkflow(request, cancellationToken);
                return;

            case ServiceTaskContinuation.CloseAndContinue continuing:
                await _workflowEngineClient.CloseMailbox(
                    GetNamespace(request.AppId),
                    continuing.MailboxId,
                    cancellationToken
                );
                await HandOver(continuing.Handover, request, cancellationToken);
                return;

            default:
                throw new UnreachableException(
                    $"Unknown service task continuation type: {continuation.GetType().Name}"
                );
        }
    }

    private Task HandOver(
        ServiceTaskHandover handover,
        ServiceTaskRelayRequest request,
        CancellationToken cancellationToken
    ) =>
        handover.Target is { } target
            ? EnqueueSuccessor(
                ReceiveOperationId(request, target.StageIndex.ToString(CultureInfo.InvariantCulture)),
                handover.Steps,
                target.MailboxId,
                request,
                cancellationToken
            )
            : EnqueueSuccessor(
                // Named for the item it runs, as that item's ExecuteServiceTask step is.
                $"{ProcessNextRequestFactory.ServiceTaskStageOperationIdPrefix} {CurrentTaskId(request)} · "
                    + (handover.AfterItemIndex + 1).ToString(CultureInfo.InvariantCulture),
                handover.Steps,
                mailboxId: null,
                request,
                cancellationToken
            );

    private async Task EnqueueSuccessor(
        string operationId,
        IReadOnlyList<PlannedStep> steps,
        Guid? mailboxId,
        ServiceTaskRelayRequest request,
        CancellationToken cancellationToken
    )
    {
        var workflow = new WorkflowRequest
        {
            OperationId = operationId,
            Steps = [.. steps.ToStepRequests(_stepOptionsResolver, _encryptor, request.InstanceId.InstanceGuid)],
            Mailbox = mailboxId is { } id ? new MailboxReference { Id = id } : null,
            State = request.State,
            IsHead = true,
            DependsOnHeads = true,
        };

        var context = new AppWorkflowContext
        {
            Org = request.AppId.Org,
            App = request.AppId.App,
            InstanceOwnerPartyId = request.InstanceId.InstanceOwnerPartyId,
            InstanceGuid = request.InstanceId.InstanceGuid,
            CallbackToken = _callbackTokenGenerator.GenerateToken(
                request.InstanceId.InstanceGuid,
                request.Actor,
                [workflow]
            ),
        };

        var enqueueRequest = new WorkflowEnqueueRequest
        {
            Labels = CreateSuccessorLabels(request),
            Context = JsonSerializer.SerializeToElement(context),
            Workflows = [workflow],
        };

        string ns = GetNamespace(request.AppId);
        string idempotencyKey = request.Payload.StepId.ToString();
        string collectionKey = ProcessNextRequestFactory.CreateCollectionKey(request.InstanceId);
        try
        {
            await _workflowEngineClient.EnqueueWorkflows(
                ns: ns,
                idempotencyKey: idempotencyKey,
                collectionKey: collectionKey,
                request: enqueueRequest,
                cancellationToken: cancellationToken
            );
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            // Key rotation can change the fingerprint after an earlier enqueue succeeded.
            IReadOnlyList<WorkflowStatusResponse> workflows = await _workflowEngineClient.ListWorkflows(
                ns,
                collectionKey,
                cancellationToken: cancellationToken
            );
            if (
                !workflows.Any(workflow =>
                    workflow.IdempotencyKey == idempotencyKey
                    && workflow.OverallStatus != PersistentItemStatus.Abandoned
                )
            )
            {
                throw;
            }
        }
    }

    private static string ReceiveOperationId(ServiceTaskRelayRequest request, string suffix) =>
        $"{ProcessNextRequestFactory.MailboxReceiveOperationIdPrefix} {CurrentTaskId(request)} · {suffix}";

    private static string? CurrentTaskId(ServiceTaskRelayRequest request) =>
        request.DataAccessor.Instance.Process?.CurrentTask?.ElementId;

    // Target labels let workflow status reads identify the successor's destination.
    private static Dictionary<string, string> CreateSuccessorLabels(ServiceTaskRelayRequest request) =>
        ProcessNextRequestFactory.CreateProcessNextLabels(
            request.InstanceId,
            sourceTask: null,
            request.DataAccessor.Instance.Process?.CurrentTask?.ElementId
        );

    private Task EnqueueAfterWorkflow(ServiceTaskRelayRequest request, CancellationToken cancellationToken) =>
        _processEngine.EnqueueProcessNext(
            request.DataAccessor,
            request.Actor,
            request.Payload.WorkflowId,
            // Derived, not read from the Collection-Key header: a header the engine forgot must not decide
            // whether the process advances.
            ProcessNextRequestFactory.CreateCollectionKey(request.InstanceId),
            request.State,
            request.Payload.ExecutionReferenceTime,
            request.AutoAdvanceAction,
            request.Payload.StepId.ToString(),
            cancellationToken
        );

    private static string GetNamespace(AppIdentifier appId) => $"{appId.Org}/{appId.App}";
}

internal readonly record struct ServiceTaskRelayRequest
{
    public required AppIdentifier AppId { get; init; }

    public required InstanceIdentifier InstanceId { get; init; }

    public required AppCallbackPayload Payload { get; init; }

    public required Actor Actor { get; init; }

    public required IInstanceDataAccessor DataAccessor { get; init; }

    public required string State { get; init; }

    public required string? AutoAdvanceAction { get; init; }
}
