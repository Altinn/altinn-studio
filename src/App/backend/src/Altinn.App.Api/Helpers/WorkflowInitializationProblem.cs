using System.Net;
using Altinn.App.Api.Models;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.App.Api.Helpers;

/// <summary>
/// Builds the <see cref="WorkflowInitializationProblemDetails"/> response returned when the workflow
/// engine rejects or fails the initial process workflow of a new instance.
/// </summary>
internal static class WorkflowInitializationProblem
{
    public static ObjectResult Create(
        ILogger logger,
        Exception exception,
        string message,
        WorkflowInitializationState state,
        Instance? instance,
        WorkflowRecommendedAction recommendedAction,
        bool? instanceDeleted = null,
        WorkflowResumeEndpoint? resumeEndpoint = null,
        WorkflowFailure? workflowFailure = null,
        bool? workflowAccepted = null,
        WorkflowSubmissionFailureKind? submissionFailureKind = null,
        HttpStatusCode? submissionStatusCode = null,
        string? collectionKey = null,
        bool processStateChanged = false,
        int statusCode = StatusCodes.Status500InternalServerError
    )
    {
        logger.LogError(exception, message);

        InstanceIdentifier? identifier = instance?.Id is null ? null : new InstanceIdentifier(instance);

        var problem = new WorkflowInitializationProblemDetails
        {
            Title = "Instance initialization failed.",
            Status = statusCode,
            Detail = CreateDetail(
                state,
                recommendedAction,
                instanceDeleted,
                workflowAccepted,
                processStateChanged,
                submissionStatusCode
            ),
            InitializationState = state,
            RecommendedAction = recommendedAction,
            InstanceDeleted = instanceDeleted,
            ResumeEndpoint = resumeEndpoint,
            WorkflowAccepted = workflowAccepted,
            WorkflowFailure = workflowFailure,
            WorkflowSubmissionFailureKind = submissionFailureKind,
            WorkflowSubmissionStatusCode = submissionStatusCode is null ? null : (int)submissionStatusCode.Value,
            WorkflowCollectionKey = string.IsNullOrWhiteSpace(collectionKey) ? null : collectionKey,
            // Only meaningful (and only emitted) when the process may actually have advanced.
            ProcessStateChanged = processStateChanged ? true : null,
            InstanceId = instance?.Id,
            InstanceOwnerPartyId = identifier?.InstanceOwnerPartyId,
            InstanceGuid = identifier?.InstanceGuid,
        };

        return new ObjectResult(problem) { StatusCode = statusCode };
    }

    public static WorkflowResumeEndpoint CreateProcessResumeEndpoint(string org, string app, Instance instance)
    {
        var identifier = new InstanceIdentifier(instance);
        return new WorkflowResumeEndpoint(
            "POST",
            $"/{org}/{app}/instances/{identifier.InstanceOwnerPartyId}/{identifier.InstanceGuid}/process/resume"
        );
    }

    private static string CreateDetail(
        WorkflowInitializationState state,
        WorkflowRecommendedAction recommendedAction,
        bool? instanceDeleted,
        bool? workflowAccepted,
        bool processStateChanged,
        HttpStatusCode? submissionStatusCode
    ) =>
        (state, recommendedAction, instanceDeleted, workflowAccepted, processStateChanged, submissionStatusCode) switch
        {
            (WorkflowInitializationState.WorkflowNotAccepted, _, _, _, _, HttpStatusCode.Conflict) =>
                "Another initial workflow was submitted from the same instance version with different content. Inspect the instance before retrying.",
            (
                WorkflowInitializationState.WorkflowNotAccepted,
                WorkflowRecommendedAction.RetryInstanceCreation,
                true,
                _,
                _,
                _
            ) =>
                "Runtime created the instance, but the initial workflow was not accepted by the workflow engine. The created instance was deleted, so the client can safely retry instance creation.",
            (WorkflowInitializationState.WorkflowNotAccepted, _, false, _, _, _) =>
                "Runtime created the instance, but the initial workflow was not accepted by the workflow engine. Runtime could not delete the created instance, so inspect the instance before retrying instance creation.",
            (WorkflowInitializationState.WorkflowAcceptanceUnknown, _, _, _, _, _) =>
                "Runtime submitted the initial workflow, but could not determine whether the workflow engine accepted it. Inspect the instance and workflow state before retrying instance creation.",
            (WorkflowInitializationState.WorkflowNotFinished, _, _, _, _, _) =>
                "The workflow engine accepted the initial workflow, but it had not finished when the request stopped waiting. Unless the instance starts in a service task, the engine runs none of it after its deadline, a minute after it started. Inspect the instance before retrying instance creation.",
            (
                WorkflowInitializationState.WorkflowFailed,
                WorkflowRecommendedAction.RetryInstanceCreation,
                true,
                _,
                _,
                _
            ) =>
                "The workflow engine accepted the initial workflow, but the workflow failed before the instance was created. Runtime deleted the instance, so the client can retry instance creation once the workflow failure is resolved.",
            (
                WorkflowInitializationState.WorkflowTimedOut,
                WorkflowRecommendedAction.RetryInstanceCreation,
                true,
                _,
                _,
                _
            ) =>
                "The workflow engine accepted the initial workflow, but the instance was not created in time. Runtime gave the creation up and deleted the instance, so the client can retry instance creation.",
            (
                WorkflowInitializationState.WorkflowTimedOut
                    or WorkflowInitializationState.WorkflowFailed,
                WorkflowRecommendedAction.InspectInstance,
                false,
                _,
                _,
                _
            ) =>
                "The workflow engine accepted the initial workflow, but the instance was not created, and Runtime did not delete it. The workflow does not hold the instance, which may be incomplete, and resuming it would not finish the instance. Inspect the instance, and delete it if it is incomplete, before retrying instance creation.",
            (WorkflowInitializationState.WorkflowTimedOut, _, _, _, _, _) =>
                "The workflow engine accepted the initial workflow, but the instance was not created in time. Runtime gave the creation up, but did not delete the instance. Do not create a duplicate instance; call the resume endpoint to finish creating the instance, or delete it.",
            (WorkflowInitializationState.WorkflowFailed, _, false, true, false, _) =>
                "The workflow engine accepted the initial workflow, but the workflow failed before the instance was created, and Runtime did not delete the instance. Do not create a duplicate instance; resolve the workflow failure and call the resume endpoint, or delete the instance.",
            (WorkflowInitializationState.WorkflowFailed, _, _, true, true, _) =>
                "The workflow engine accepted the initial workflow, but the workflow failed after process state may have been updated in Storage. Do not create a duplicate instance; resolve the workflow failure and call the resume endpoint.",
            (WorkflowInitializationState.WorkflowFailed, _, _, true, _, _) =>
                "The workflow engine accepted the initial workflow, but the workflow failed before instance initialization completed. Do not create a duplicate instance; resolve the workflow failure and call the resume endpoint.",
            _ => "Runtime could not complete instance initialization. Inspect the response details before retrying.",
        };
}
