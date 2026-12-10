using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Configuration;
using Altinn.Platform.Storage.Extensions;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Altinn.Platform.Storage.Controllers;

/// <summary>
/// Handles operations for the application instance process resource
/// </summary>
[Route("storage/api/v1/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}/process")]
[ApiController]
public class ProcessController : StorageControllerBase
{
    private readonly IInstanceRepository _instanceRepository;
    private readonly IInstanceEventRepository _instanceEventRepository;
    private readonly IInstanceMutationRepository _instanceMutationRepository;
    private readonly string _storageBaseAndHost;
    private readonly IProcessAuthorizer _processAuthorizer;
    private readonly IInstanceEventService _instanceEventService;
    private readonly IProcessDataCleanupService _processDataCleanupService;
    private readonly IApplicationService _applicationService;
    private readonly IDataService _dataService;
    private readonly IAuthorization _authorizationService;
    private readonly ILogger<ProcessController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessController"/> class
    /// </summary>
    /// <param name="instanceRepository">the instance repository handler</param>
    /// <param name="instanceEventRepository">the instance event repository service</param>
    /// <param name="instanceMutationRepository">the aggregate instance mutation repository</param>
    /// <param name="generalsettings">the general settings</param>
    /// <param name="processAuthorizer">the process authorizer</param>
    /// <param name="instanceEventService">the instance event service</param>
    /// <param name="processDataCleanupService">the process data cleanup service</param>
    /// <param name="applicationService">the application service</param>
    /// <param name="dataService">the data service</param>
    /// <param name="authorizationService">the authorization service</param>
    /// <param name="logger">the logger</param>
    public ProcessController(
        IInstanceRepository instanceRepository,
        IInstanceEventRepository instanceEventRepository,
        IInstanceMutationRepository instanceMutationRepository,
        IOptions<GeneralSettings> generalsettings,
        IProcessAuthorizer processAuthorizer,
        IInstanceEventService instanceEventService,
        IProcessDataCleanupService processDataCleanupService,
        IApplicationService applicationService,
        IDataService dataService,
        IAuthorization authorizationService,
        ILogger<ProcessController>? logger = null
    )
    {
        _instanceRepository = instanceRepository;
        _instanceEventRepository = instanceEventRepository;
        _instanceMutationRepository = instanceMutationRepository;
        _storageBaseAndHost = $"{generalsettings.Value.Hostname}/storage/api/v1/";
        _processAuthorizer = processAuthorizer;
        _instanceEventService = instanceEventService;
        _processDataCleanupService = processDataCleanupService;
        _applicationService = applicationService;
        _dataService = dataService;
        _authorizationService = authorizationService;
        _logger = logger ?? NullLogger<ProcessController>.Instance;
    }

    /// <summary>
    /// Updates the process of an instance.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that should have its process updated.</param>
    /// <param name="processState">The new process state of the instance.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    /// <returns>The updated instance</returns>
    [Authorize]
    [HttpPut]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status409Conflict,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status404NotFound,
        "application/problem+json"
    )]
    [Produces("application/json")]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status403Forbidden,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status503ServiceUnavailable,
        "application/problem+json"
    )]
    public async Task<ActionResult<Instance>> PutProcess(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        [FromBody] ProcessState processState,
        CancellationToken cancellationToken,
        [FromHeader(Name = StorageHeaders.IfInstanceVersionMatch)]
            string? ifInstanceVersionMatch = null,
        [FromHeader(Name = StorageHeaders.IfProcessStateVersionMatch)]
            string? ifProcessStateVersionMatch = null
    )
    {
        (VersionPreconditions preconditions, ProblemDetails? preconditionProblem) =
            VersionPreconditionHelper.TryParse(ifInstanceVersionMatch, ifProcessStateVersionMatch);
        if (preconditionProblem is not null)
        {
            return Problem(preconditionProblem);
        }

        InstanceInternal existingInstance = await _instanceRepository.GetOne(
            instanceGuid,
            true,
            cancellationToken
        );

        if (existingInstance is null)
        {
            return NotFound();
        }

        StorageVersions currentVersions = existingInstance.Versions;
        if (
            preconditions.InstanceVersion is not null
            && preconditions.InstanceVersion != currentVersions.InstanceVersion
        )
        {
            return Problem(
                VersionPreconditionHelper.VersionMismatch(
                    Response,
                    new InstanceVersionMismatchException(
                        currentVersions.InstanceVersion,
                        currentVersions.ProcessStateVersion
                    )
                )
            );
        }

        if (
            preconditions.ProcessStateVersion is not null
            && preconditions.ProcessStateVersion != currentVersions.ProcessStateVersion
        )
        {
            return Problem(
                VersionPreconditionHelper.VersionMismatch(
                    Response,
                    new ProcessStateVersionMismatchException(
                        currentVersions.InstanceVersion,
                        currentVersions.ProcessStateVersion
                    )
                )
            );
        }

        if (
            await _processAuthorizer.AuthorizeProcessNext(existingInstance, processState) is
            { } processNextProblem
        )
        {
            return Problem(processNextProblem);
        }

        UpdateInstance(existingInstance, processState, out var updateProperties);

        InstanceInternal updatedInstance;
        try
        {
            updatedInstance = await _instanceRepository.Update(
                existingInstance,
                updateProperties,
                preconditions.InstanceVersion,
                currentVersions.ProcessStateVersion,
                cancellationToken
            );
        }
        catch (StorageVersionMismatchException e)
        {
            return Problem(VersionPreconditionHelper.VersionMismatch(Response, e));
        }
        catch (ProcessStatusConflictException e)
        {
            return Problem(InstanceProblems.ProcessStatusConflict(e));
        }

        if (processState?.CurrentTask?.AltinnTaskType == "signing")
        {
            await _instanceEventService.DispatchEvent(
                InstanceEventType.SentToSign,
                updatedInstance
            );
        }

        Instance responseInstance = updatedInstance.ToApiModel();
        responseInstance.SetPlatformSelfLinks(_storageBaseAndHost);
        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, updatedInstance);
        return Ok(responseInstance);
    }

    /// <summary>
    /// Updates the process state of an instance.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that should have its process updated.</param>
    /// <param name="processStateUpdate">The new process state of the instance (including instance events).</param>
    /// <param name="deleteGeneratedElements">
    /// Optional <c>deleteGeneratedElements</c> query parameter, bound as a nullable boolean. Defaults to
    /// <c>true</c> when absent: on task entry this controller deletes the data elements generated from the
    /// entered task, exactly as it always has. A caller that manages its own task-generated data cleanup
    /// (e.g. a v9 app, which prunes those elements at task start) opts out with <c>deleteGeneratedElements=false</c>
    /// so this controller does not delete elements it just created. A non-boolean value is rejected with
    /// <c>400 Bad Request</c> by model binding - a caller sending this deliberate parameter is expected to
    /// encode a valid boolean.
    /// </param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    /// <returns></returns>
    [Authorize]
    [HttpPut("instanceandevents")]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status409Conflict,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status404NotFound,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json"
    )]
    [Produces("application/json")]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status403Forbidden,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status503ServiceUnavailable,
        "application/problem+json"
    )]
    public async Task<ActionResult<Instance>> PutInstanceAndEvents(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        [FromBody] ProcessStateUpdate processStateUpdate,
        [FromQuery] bool? deleteGeneratedElements,
        CancellationToken cancellationToken,
        [FromHeader(Name = StorageHeaders.IfInstanceVersionMatch)]
            string? ifInstanceVersionMatch = null,
        [FromHeader(Name = StorageHeaders.IfProcessStateVersionMatch)]
            string? ifProcessStateVersionMatch = null
    )
    {
        (VersionPreconditions preconditions, ProblemDetails? preconditionProblem) =
            VersionPreconditionHelper.TryParse(ifInstanceVersionMatch, ifProcessStateVersionMatch);
        if (preconditionProblem is not null)
        {
            return Problem(preconditionProblem);
        }

        if (processStateUpdate?.State is null)
        {
            return Problem(
                detail: "Invalid instance state",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        InstanceInternal existingInstance = await _instanceRepository.GetOne(
            instanceGuid,
            true,
            cancellationToken
        );

        if (existingInstance is null)
        {
            return NotFound();
        }

        StorageVersions currentVersions = existingInstance.Versions;
        if (
            preconditions.InstanceVersion is not null
            && preconditions.InstanceVersion != currentVersions.InstanceVersion
        )
        {
            return Problem(
                VersionPreconditionHelper.VersionMismatch(
                    Response,
                    new InstanceVersionMismatchException(
                        currentVersions.InstanceVersion,
                        currentVersions.ProcessStateVersion
                    )
                )
            );
        }

        if (
            preconditions.ProcessStateVersion is not null
            && preconditions.ProcessStateVersion != currentVersions.ProcessStateVersion
        )
        {
            return Problem(
                VersionPreconditionHelper.VersionMismatch(
                    Response,
                    new ProcessStateVersionMismatchException(
                        currentVersions.InstanceVersion,
                        currentVersions.ProcessStateVersion
                    )
                )
            );
        }

        try
        {
            ProcessStatusHelper.EnsureExpectedStatus(existingInstance);
        }
        catch (ProcessStatusConflictException exception)
        {
            return Problem(InstanceProblems.ProcessStatusConflict(exception));
        }

        foreach (InstanceEvent instanceEvent in processStateUpdate.Events ?? [])
        {
            PlatformUser? user = instanceEvent.User;
            bool validUserObject = ValidateInstanceEventUserObject(
                user?.UserId,
                user?.OrgId,
                user?.SystemUserId,
                user?.SystemUserOwnerOrgNo,
                user?.EndUserSystemId
            );
            if (!validUserObject)
            {
                return Problem(
                    detail: $"Invalid user object in {nameof(instanceEvent.User)}",
                    statusCode: StatusCodes.Status400BadRequest
                );
            }

            if (string.IsNullOrWhiteSpace(instanceEvent.InstanceId))
            {
                return Problem(
                    detail: "Missing instance ID in InstanceEvent",
                    statusCode: StatusCodes.Status400BadRequest
                );
            }
            else if (instanceEvent.InstanceId != $"{instanceOwnerPartyId}/{instanceGuid}")
            {
                return Problem(
                    detail: "Instance ID in InstanceEvent does not match the Instance ID",
                    statusCode: StatusCodes.Status400BadRequest
                );
            }

            instanceEvent.Created ??= DateTime.UtcNow;
        }

        ProcessState processState = processStateUpdate.State;

        if (
            await _processAuthorizer.AuthorizeProcessNext(existingInstance, processState) is
            { } processNextProblem
        )
        {
            return Problem(processNextProblem);
        }

        // When the instance is entering a task, remove any data elements that were generated by previous
        // visits to that same task (e.g. stale PDFs, signatures) - unless the caller manages its own
        // task-generated data cleanup and has opted out with deleteGeneratedElements=false.
        string? targetTaskId = processState.CurrentTask?.ElementId;
        IReadOnlyList<DataElementInternal> generatedDataElementsToDelete = [];
        if (!string.IsNullOrWhiteSpace(targetTaskId) && (deleteGeneratedElements ?? true))
        {
            generatedDataElementsToDelete =
                _processDataCleanupService.GetGeneratedFromTaskDataElements(
                    existingInstance,
                    targetTaskId
                );
        }

        processStateUpdate.Events ??= [];
        UpdateInstance(existingInstance, processState, out var updateProperties);
        if (processState?.CurrentTask?.AltinnTaskType == "signing")
        {
            InstanceEvent instanceEvent = _instanceEventService.BuildInstanceEvent(
                InstanceEventType.SentToSign,
                existingInstance
            );
            processStateUpdate.Events.Add(instanceEvent);
        }

        foreach (DataElementInternal dataElement in generatedDataElementsToDelete)
        {
            processStateUpdate.Events.Add(
                _instanceEventService.BuildInstanceEvent(
                    InstanceEventType.Deleted,
                    existingInstance,
                    dataElement
                )
            );
        }

        InstanceMutationApplyResult applyResult;
        try
        {
            string lastChangedBy = User.GetUserOrOrgNo() ?? string.Empty;
            foreach (DataElementInternal dataElement in generatedDataElementsToDelete)
            {
                dataElement.LastChangedBy = lastChangedBy;
            }

            InstanceMutationCommit mutation = new(
                [],
                [],
                [
                    .. generatedDataElementsToDelete.Select(
                        dataElement => new InstanceMutationDataElementDelete(
                            dataElement,
                            IgnoreLock: true
                        )
                    ),
                ],
                existingInstance,
                updateProperties,
                preconditions.InstanceVersion,
                currentVersions.ProcessStateVersion,
                processStateUpdate.Events
            );

            applyResult = await _instanceMutationRepository.Apply(
                instanceGuid,
                existingInstance.InternalId,
                mutation,
                cancellationToken
            );
        }
        catch (StorageVersionMismatchException e)
        {
            return Problem(VersionPreconditionHelper.VersionMismatch(Response, e));
        }
        catch (RepositoryException e) when (e.StatusCodeSuggestion.HasValue)
        {
            return Problem(InstanceProblems.Repository(e));
        }

        InstanceInternal updatedInstance = applyResult.Instance;

        int? cleanupStorageAccountNumber = null;
        if (generatedDataElementsToDelete.Count > 0)
        {
            try
            {
                (Application application, _) = await _applicationService.GetApplicationOrErrorAsync(
                    updatedInstance.AppId
                );
                cleanupStorageAccountNumber = application?.StorageAccountNumber;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    exception,
                    "Failed to resolve application {AppId} for post-commit generated-data blob cleanup.",
                    updatedInstance.AppId
                );
            }
        }

        foreach (DataElementInternal dataElementInternal in generatedDataElementsToDelete)
        {
            await _dataService.CleanupDeletedDataElementBlobs(
                updatedInstance,
                dataElementInternal,
                cleanupStorageAccountNumber,
                CancellationToken.None
            );
        }

        Instance responseInstance = updatedInstance.ToApiModel();
        responseInstance.SetPlatformSelfLinks(_storageBaseAndHost);
        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, updatedInstance);
        return Ok(responseInstance);
    }

    /// <summary>
    /// Get the process history for an instance.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance whose process history to retrieve.</param>
    /// <returns>Returns a list of the process events.</returns>
    [HttpGet("history")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Produces("application/json")]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status404NotFound,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status403Forbidden,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status503ServiceUnavailable,
        "application/problem+json"
    )]
    public async Task<ActionResult<ProcessHistoryList>> GetProcessHistory(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid
    )
    {
        (_, ProblemDetails? problem) = await _authorizationService.GetAuthorizedInstance(
            instanceOwnerPartyId,
            instanceGuid,
            AuthorizationActions.Read,
            includeElements: false,
            CancellationToken.None,
            syncAdapterBypass: true
        );
        if (problem is not null)
        {
            return Problem(problem);
        }

        string[] eventTypes = Enum.GetNames<InstanceEventType>()
            .Where(x => x.StartsWith("process"))
            .ToArray();
        ProcessHistoryList processHistoryList = new ProcessHistoryList();

        List<InstanceEvent> processEvents = await _instanceEventRepository.ListInstanceEvents(
            instanceGuid,
            eventTypes,
            null,
            null
        );
        processHistoryList.ProcessHistory = ProcessHelper.MapInstanceEventsToProcessHistory(
            processEvents
        );

        return Ok(processHistoryList);
    }

    /// <summary>
    /// Gets process info relevant to authorization
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance to retrieve.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>Authorization info.</returns>
    [HttpGet("authinfo")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status404NotFound,
        "application/problem+json"
    )]
    [Produces("application/json")]
    [ApiExplorerSettings(IgnoreApi = true)]
    public async Task<ActionResult<AuthInfo>> GetForAuth(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        string? message = null;
        try
        {
            InstanceInternal? instance = await _instanceRepository.GetOne(
                instanceGuid,
                false,
                cancellationToken
            );
            // Altinn Authorization takes the resource party from the instance id it asks about, so the
            // process state is only given for the instance's own party.
            if (instance?.InstanceOwner.PartyId == instanceOwnerPartyId.ToString())
            {
                VersionPreconditionHelper.WriteVersionResponseHeaders(Response, instance);
                return Ok(new AuthInfo() { Process = instance.Process, AppId = instance.AppId });
            }
        }
        catch (Exception e)
        {
            message = e.Message;
        }

        return Problem(
            detail: $"Unable to find instance {instanceGuid}: {message}",
            statusCode: StatusCodes.Status404NotFound
        );
    }

    private void UpdateInstance(
        InstanceInternal existingInstance,
        ProcessState processState,
        out List<string> updateProperties
    )
    {
        // Archiving instance if process was ended
        updateProperties =
        [
            nameof(existingInstance.Process),
            nameof(existingInstance.LastChanged),
            nameof(existingInstance.LastChangedBy),
        ];
        if (existingInstance.Process?.Ended is null && processState?.Ended is not null)
        {
            existingInstance.Status ??= new InstanceStatus();
            existingInstance.Status.IsArchived = true;
            existingInstance.Status.Archived = processState.Ended;
            updateProperties.Add(nameof(existingInstance.Status));
            updateProperties.Add(nameof(existingInstance.Status.IsArchived));
            updateProperties.Add(nameof(existingInstance.Status.Archived));
        }

        existingInstance.Process = processState;
        existingInstance.LastChangedBy = User.GetUserOrOrgNo();
        existingInstance.LastChanged = DateTime.UtcNow;
    }

    internal static bool ValidateInstanceEventUserObject(
        int? userId,
        string? orgId,
        Guid? systemUserId,
        string? systemUserOwnerOrgNo,
        int? endUserSystemId
    )
    {
        if (
            userId is null
            && string.IsNullOrWhiteSpace(orgId)
            && systemUserId is null
            && endUserSystemId is null
        )
        {
            return false;
        }
        if (systemUserId is not null && string.IsNullOrWhiteSpace(systemUserOwnerOrgNo))
        {
            return false;
        }

        return true;
    }
}
