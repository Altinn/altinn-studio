using System.Globalization;
using System.Net;
using Altinn.App.Api.Extensions;
using Altinn.App.Api.Helpers;
using Altinn.App.Api.Infrastructure.Filters;
using Altinn.App.Api.Models;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using AppProcessState = Altinn.App.Core.Internal.Process.Elements.AppProcessState;

namespace Altinn.App.Api.Controllers;

/// <summary>
/// Controller for setting and moving process flow of an instance.
/// </summary>
[Route("{org}/{app}/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}/process")]
[ApiController]
[Authorize]
[AutoValidateAntiforgeryTokenIfAuthCookie]
internal class ProcessController : ControllerBase
{
    private readonly ILogger<ProcessController> _logger;
    private readonly IInstanceClient _instanceClient;
    private readonly IInstanceClientWithStorageMetadata _instanceClientWithStorageMetadata;
    private readonly IProcessClient _processClient;
    private readonly IProcessEngine _processEngine;
    private readonly ProcessStateEnricher _processStateEnricher;
    private readonly IRegisterClient _registerClient;
    private readonly IDataElementAccessChecker _dataElementAccessChecker;
    private readonly NationalIdentityNumberVisibility _nationalIdentityNumberVisibility;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessController"/>
    /// </summary>
    public ProcessController(
        ILogger<ProcessController> logger,
        IInstanceClient instanceClient,
        IProcessClient processClient,
        IServiceProvider serviceProvider,
        ProcessStateEnricher processStateEnricher
    )
    {
        _logger = logger;
        _instanceClient = instanceClient;
        _processClient = processClient;
        _instanceClientWithStorageMetadata = serviceProvider.GetRequiredService<IInstanceClientWithStorageMetadata>();
        _processEngine = serviceProvider.GetRequiredService<IProcessEngine>();
        _processStateEnricher = processStateEnricher;
        _registerClient = serviceProvider.GetRequiredService<IRegisterClient>();
        _dataElementAccessChecker = serviceProvider.GetRequiredService<IDataElementAccessChecker>();
        _nationalIdentityNumberVisibility = serviceProvider.GetRequiredService<NationalIdentityNumberVisibility>();
    }

    /// <summary>
    /// Get the process state of an instance.
    /// </summary>
    /// <param name="org">unique identifier of the organization responsible for the app</param>
    /// <param name="app">application identifier which is unique within an organization</param>
    /// <param name="instanceOwnerPartyId">unique id of the party that is the owner of the instance</param>
    /// <param name="instanceGuid">unique id to identify the instance</param>
    /// <param name="includeWorkflowStatus">
    /// When false, the live <c>workflow</c> annotation is omitted from the response and the read
    /// does not consult the workflow engine. Opt-out for bulk/machine-to-machine consumers that
    /// don't need liveness.
    /// </param>
    /// <param name="cancellationToken">cancellation token</param>
    /// <returns>the instance's process state</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [Authorize(Policy = AuthzConstants.POLICY_INSTANCE_READ)]
    public async Task<ActionResult<AppProcessState>> GetProcessState(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromQuery] bool includeWorkflowStatus = true,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            Instance instance = await _instanceClient.GetInstance(
                app,
                org,
                instanceOwnerPartyId,
                instanceGuid,
                authenticationMethod: null,
                cancellationToken
            );
            AppProcessState appProcessState = await _processStateEnricher.Enrich(
                instance,
                instance.Process,
                User,
                includeWorkflowStatus,
                cancellationToken
            );

            return Ok(appProcessState);
        }
        catch (PlatformHttpException e)
        {
            return HandlePlatformHttpException(
                e,
                $"Failed to access process for {instanceOwnerPartyId}/{instanceGuid}"
            );
        }
        catch (Exception exception)
        {
            return ExceptionResponse(exception, $"Failed to access process for {instanceOwnerPartyId}/{instanceGuid}");
        }
    }

    /// <summary>
    /// Change the instance's process state to next process element in accordance with process definition.
    /// </summary>
    /// <returns>new process state, or the full enriched instance when <paramref name="returnInstance"/> is true</returns>
    /// <param name="org">unique identifier of the organization responsible for the app</param>
    /// <param name="app">application identifier which is unique within an organization</param>
    /// <param name="instanceOwnerPartyId">unique id of the party that is the owner of the instance</param>
    /// <param name="instanceGuid">unique id to identify the instance</param>
    /// <param name="cancellationToken">Cancellation token, populated by the framework</param>
    /// <param name="elementId">obsolete: alias for action</param>
    /// <param name="language">Signal the language to use for pdf generation, error messages...</param>
    /// <param name="returnInstance">When true, the response body is <see cref="EnrichedInstanceResponse"/> reflecting the post-transition instance state. Defaults to false for backward compatibility.</param>
    /// <param name="processNext">The body of the request containing possible actions to perform before advancing the process</param>
    [HttpPut("next")]
    [ProducesResponseType(typeof(AppProcessState), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(EnrichedInstanceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(AppProcessState), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(EnrichedInstanceResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(
        typeof(ProblemDetails),
        StatusCodes.Status409Conflict,
        ProcessStatusProblemResult.ContentType,
        "application/json"
    )]
    public async Task<ActionResult> NextElement(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        CancellationToken cancellationToken,
        [FromQuery] string? elementId = null,
        [FromQuery] string? language = null,
        [FromQuery] bool returnInstance = false,
        [FromBody] ProcessNext? processNext = null
    )
    {
        try
        {
            var fetchedInstance = await _instanceClientWithStorageMetadata.GetInstanceWithStorageMetadata(
                app,
                org,
                instanceOwnerPartyId,
                instanceGuid,
                null,
                cancellationToken
            );
            Instance instance = fetchedInstance.Instance;

            var processNextRequest = new ProcessNextRequest
            {
                User = User,
                Instance = instance,
                InstanceVersions = fetchedInstance.Metadata,
                Action = processNext?.Action,
                ActionOnBehalfOf = processNext?.ActionOnBehalfOf,
                Language = language ?? GetLangQueryAlias(),
            };

            ProcessChangeResult result = await _processEngine.Next(processNextRequest, cancellationToken);

            if (!result.Success)
            {
                return GetResultForError(result);
            }

            if (returnInstance)
            {
                // Reload the instance so data elements, dataValues, presentationTexts etc.
                // reflect any mutations the process engine made (e.g. generated PDF).
                instance = await _instanceClient.GetInstance(
                    app,
                    org,
                    instanceOwnerPartyId,
                    instanceGuid,
                    authenticationMethod: null,
                    cancellationToken
                );
                SelfLinkHelper.SetInstanceAppSelfLinks(instance, Request);

                var instanceOwnerPartyTask = _registerClient.GetPartyUnchecked(
                    instanceOwnerPartyId,
                    cancellationToken: cancellationToken
                );
                // The workflow can move on before the reload, so describe the reloaded process.
                var processStateTask = _processStateEnricher.Enrich(
                    instance,
                    instance.Process,
                    User,
                    cancellationToken: cancellationToken
                );
                await Task.WhenAll(instanceOwnerPartyTask, processStateTask);

                var dto = EnrichedInstanceResponse.From(
                    await instance.WithOnlyAccessibleDataElements(_dataElementAccessChecker),
                    await instanceOwnerPartyTask,
                    await processStateTask,
                    _nationalIdentityNumberVisibility
                );

                return ProcessChangeResponse(result, dto);
            }

            // The instance after the transition, so the workflow annotation describes the process it answers with.
            AppProcessState appProcessState = await _processStateEnricher.Enrich(
                result.MutatedInstance ?? instance,
                result.ProcessStateChange.NewProcessState,
                User,
                cancellationToken: cancellationToken
            );

            return ProcessChangeResponse(result, appProcessState);
        }
        catch (WorkflowSubmissionFailedException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            return ConcurrentTransitionConflict(exception);
        }
        catch (PlatformHttpException e)
        {
            return HandlePlatformHttpException(e, "Process next failed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not InstanceStateConflictException)
        {
            return ExceptionResponse(exception, "Process next failed.");
        }
    }

    /// <summary>
    /// Resumes the workflow that established the instance's current task.
    /// </summary>
    [HttpPost("resume")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(AppProcessState), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AppProcessState>> ResumeCurrentTask(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var fetchedInstance = await _instanceClientWithStorageMetadata.GetInstanceWithStorageMetadata(
                app,
                org,
                instanceOwnerPartyId,
                instanceGuid,
                null,
                cancellationToken
            );
            Instance instance = fetchedInstance.Instance;

            ProcessChangeResult result = await _processEngine.ResumeCurrentTask(
                new ProcessNextRequest
                {
                    User = User,
                    Instance = instance,
                    InstanceVersions = fetchedInstance.Metadata,
                    Action = null,
                    Language = null,
                },
                cancellationToken
            );

            if (!result.Success)
            {
                return GetResultForError(result);
            }

            Instance freshInstance = result.MutatedInstance ?? instance;
            AppProcessState appProcessState = await _processStateEnricher.Enrich(
                freshInstance,
                freshInstance.Process,
                User,
                cancellationToken: cancellationToken
            );

            return ProcessChangeResponse(result, appProcessState);
        }
        catch (WorkflowSubmissionFailedException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            return ConcurrentTransitionConflict(exception);
        }
        catch (PlatformHttpException e)
        {
            return HandlePlatformHttpException(e, "Resume current task failed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not InstanceStateConflictException)
        {
            return ExceptionResponse(exception, "Resume current task failed.");
        }
    }

    /// <summary>
    /// Get the process history for an instance.
    /// </summary>
    /// <returns>Returns a list of the process events.</returns>
    [HttpGet("history")]
    [Authorize(Policy = AuthzConstants.POLICY_INSTANCE_READ)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ProcessHistoryList>> GetProcessHistory(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        try
        {
            ProcessHistoryList history = await _processClient.GetProcessHistory(
                instanceGuid.ToString(),
                instanceOwnerPartyId.ToString(CultureInfo.InvariantCulture),
                cancellationToken: cancellationToken
            );
            return Ok(_nationalIdentityNumberVisibility.MaskIfRequired(history));
        }
        catch (PlatformHttpException e)
        {
            return HandlePlatformHttpException(e, "Failed to retrieve process history.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception processException)
        {
            return ExceptionResponse(processException, "Failed to retrieve process history.");
        }
    }

    /// <summary>
    /// The <c>lang</c> query parameter, which process/next honored as the language while PDFs were generated inside
    /// the request and the PDF service read either name from the query.
    /// </summary>
    private string? GetLangQueryAlias() =>
        HttpContext is not null && HttpContext.Request.Query.TryGetValue("lang", out StringValues lang)
            ? lang.ToString()
            : null;

    private ActionResult GetResultForError(ProcessChangeResult result)
    {
        if (result.BlockingProcessStatus is { } blockingProcessStatus)
        {
            return ProcessStatusProblemResult.Create(blockingProcessStatus);
        }

        if (result.WorkflowFailure is not null)
        {
            int statusCode = result.WorkflowFailure.Kind switch
            {
                WorkflowFailureKind.Timeout => StatusCodes.Status504GatewayTimeout,
                _ => StatusCodes.Status500InternalServerError,
            };

            var problemDetails = new ProblemDetails
            {
                Detail = CreateClientWorkflowFailureDetail(result.WorkflowFailure.Kind),
                Status = statusCode,
                Title = "Something went wrong while moving to the next task.",
            };
            problemDetails.Extensions["workflowFailure"] = SanitizeWorkflowFailureForClient(result.WorkflowFailure);
            if (result.ProcessStateOnFailure is not null)
            {
                problemDetails.Extensions["processStateChanged"] = true;
                problemDetails.Extensions["processState"] = result.ProcessStateOnFailure;
            }

            return StatusCode(statusCode, problemDetails);
        }

        switch (result.ErrorType)
        {
            case ProcessErrorType.Conflict:
                Dictionary<string, object?> extensions = new() { { "validationIssues", result.ValidationIssues } };
                if (result.ProcessNextState is { } processNextState)
                {
                    extensions["processNextState"] = ToProcessNextStateValue(processNextState);
                }

                return Conflict(
                    new ProblemDetails()
                    {
                        Detail = result.ErrorMessage,
                        Status = StatusCodes.Status409Conflict,
                        Title = result.ErrorTitle,
                        Extensions = extensions,
                    }
                );
            case ProcessErrorType.Internal:
                return StatusCode(
                    500,
                    new ProblemDetails()
                    {
                        Detail = result.ErrorMessage,
                        Status = StatusCodes.Status500InternalServerError,
                        Title = result.ErrorTitle ?? "Internal server error",
                    }
                );
            case ProcessErrorType.Unauthorized:
                return StatusCode(
                    403,
                    new ProblemDetails()
                    {
                        Detail = result.ErrorMessage,
                        Status = StatusCodes.Status403Forbidden,
                        Title = result.ErrorTitle ?? "Unauthorized",
                    }
                );
            case ProcessErrorType.BadRequest:
                return BadRequest(
                    new ProblemDetails()
                    {
                        Detail = result.ErrorMessage,
                        Status = StatusCodes.Status400BadRequest,
                        Title = result.ErrorTitle ?? "Bad request",
                    }
                );
            default:
                return StatusCode(
                    500,
                    new ProblemDetails()
                    {
                        Detail = $"Unknown ProcessErrorType {result.ErrorType}",
                        Status = StatusCodes.Status500InternalServerError,
                        Title = result.ErrorTitle ?? "Internal server error",
                    }
                );
        }
    }

    // A parked chain goes on without the request, so the change is accepted rather than done. The body is the same
    // process state, whose workflow annotation says the task is processing; GET process tells when it is done.
    private ObjectResult ProcessChangeResponse(ProcessChangeResult result, object body) =>
        result.WorkflowParked ? Accepted(body) : Ok(body);

    private ObjectResult ConcurrentTransitionConflict(WorkflowSubmissionFailedException exception)
    {
        _logger.LogWarning(
            exception,
            "Workflow engine rejected a process transition because the enqueue idempotency key was already used with different transition content."
        );
        var problem = new ProblemDetails
        {
            Title = "Concurrent process transition attempt.",
            Detail =
                "Another process transition was submitted from the same instance version. Refresh the instance and try again.",
            Status = StatusCodes.Status409Conflict,
        };
        problem.Extensions["processNextState"] = ToProcessNextStateValue(ProcessNextState.ConcurrentTransition);
        return Conflict(problem);
    }

    private ObjectResult ExceptionResponse(Exception exception, string message)
    {
        int statusCode = exception switch
        {
            PlatformHttpException platform => (int)platform.StatusCode,
            ServiceException service => (int)service.StatusCode,
            _ => StatusCodes.Status500InternalServerError,
        };
        if (statusCode >= StatusCodes.Status500InternalServerError)
        {
            _logger.LogError(exception, "Process request failed with status {http.response.status_code}", statusCode);
        }

        return StatusCode(
            statusCode,
            new ProblemDetails
            {
                Detail = exception is PlatformHttpException platformException
                    ? platformException.ClientDetail
                    : exception.Message,
                Status = statusCode,
                Title = message,
            }
        );
    }

    private ActionResult HandlePlatformHttpException(PlatformHttpException e, string defaultMessage)
    {
        if (e.Response.StatusCode == HttpStatusCode.Forbidden)
        {
            return Forbid();
        }

        if (e.Response.StatusCode == HttpStatusCode.NotFound)
        {
            return NotFound();
        }

        if (e.Response.StatusCode == HttpStatusCode.Conflict)
        {
            return Conflict();
        }

        return ExceptionResponse(e, defaultMessage);
    }

    private static string ToProcessNextStateValue(ProcessNextState processNextState) =>
        processNextState switch
        {
            ProcessNextState.Retrying => "retrying",
            ProcessNextState.ResumeRequired => "resumeRequired",
            ProcessNextState.InstanceChanged => "instanceChanged",
            ProcessNextState.ConcurrentTransition => "concurrentTransition",
            _ => throw new ArgumentOutOfRangeException(nameof(processNextState), processNextState, null),
        };

    /// <summary>
    /// A stable, generic <c>detail</c> for a failed process action, derived only from the coarse
    /// failure classification. The underlying error message is deliberately not used: it can carry
    /// internal infrastructure text.
    /// </summary>
    private static string CreateClientWorkflowFailureDetail(WorkflowFailureKind kind) =>
        kind switch
        {
            WorkflowFailureKind.Timeout => "Timeout while waiting for workflows to complete.",
            WorkflowFailureKind.DependencyFailed => "A workflow failed because a workflow it depends on failed.",
            WorkflowFailureKind.EngineFault => "The workflow engine failed while performing the process action.",
            _ => "A workflow step failed while performing the process action.",
        };

    /// <summary>
    /// Projects a workflow failure for client serialization: the recorded error
    /// (<see cref="WorkflowFailure.LastError"/>) is stripped because its message originates from
    /// exception/callback text that can carry internal detail - clients get only the coarse
    /// classification and the structured retry metadata. Full detail stays in the engine's step error history.
    /// </summary>
    private static WorkflowFailure SanitizeWorkflowFailureForClient(WorkflowFailure workflowFailure) =>
        new()
        {
            Kind = workflowFailure.Kind,
            WorkflowId = workflowFailure.WorkflowId,
            WorkflowOperationId = workflowFailure.WorkflowOperationId,
            StepOperationId = workflowFailure.StepOperationId,
            CommandType = workflowFailure.CommandType,
            RetryCount = workflowFailure.RetryCount,
            LastError = null,
            RetryAction = workflowFailure.RetryAction,
            RetryTargetWorkflowId = workflowFailure.RetryTargetWorkflowId,
        };
}
