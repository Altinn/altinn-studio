#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Helpers;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Clients;
using Altinn.Platform.Storage.Configuration;
using Altinn.Platform.Storage.Exceptions;
using Altinn.Platform.Storage.Extensions;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Newtonsoft.Json;
using Substatus = Altinn.Platform.Storage.Interface.Models.Substatus;

namespace Altinn.Platform.Storage.Controllers;

/// <summary>
/// Handles operations for the application instance resource
/// </summary>
[Route("storage/api/v1/instances")]
[ApiController]
public class InstancesController : StorageControllerBase
{
    private readonly IInstanceRepository _instanceRepository;
    private readonly IPartiesWithInstancesClient _partiesWithInstancesClient;
    private readonly ILogger _logger;
    private readonly IAuthorization _authorizationService;
    private readonly IInstanceEventService _instanceEventService;
    private readonly string _storageBaseAndHost;
    private readonly GeneralSettings _generalSettings;
    private readonly IRegisterService _registerService;
    private readonly IApplicationService _applicationService;
    private readonly IProcessAuthorizer _processAuthorizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="InstancesController"/> class
    /// </summary>
    /// <param name="instanceRepository">the instance repository handler</param>
    /// <param name="partiesWithInstancesClient">An implementation of <see cref="IPartiesWithInstancesClient"/> that can be used to send information to SBL.</param>
    /// <param name="logger">the logger</param>
    /// <param name="authorizationService">the authorization service.</param>
    /// <param name="instanceEventService">the instance event service.</param>
    /// <param name="registerService">the instance register service.</param>
    /// <param name="applicationService">the application service.</param>
    /// <param name="settings">the general settings.</param>
    /// <param name="processAuthorizer">the process authorizer.</param>
    public InstancesController(
        IInstanceRepository instanceRepository,
        IPartiesWithInstancesClient partiesWithInstancesClient,
        ILogger<InstancesController> logger,
        IAuthorization authorizationService,
        IInstanceEventService instanceEventService,
        IRegisterService registerService,
        IApplicationService applicationService,
        IOptions<GeneralSettings> settings,
        IProcessAuthorizer processAuthorizer
    )
    {
        _instanceRepository = instanceRepository;
        _partiesWithInstancesClient = partiesWithInstancesClient;
        _logger = logger;
        _storageBaseAndHost = $"{settings.Value.Hostname}/storage/api/v1/";
        _authorizationService = authorizationService;
        _instanceEventService = instanceEventService;
        _registerService = registerService;
        _applicationService = applicationService;
        _generalSettings = settings.Value;
        _processAuthorizer = processAuthorizer;
    }

    /// <summary>
    /// Retrieves all instances that match the specified query parameters. Parameters can be combined. Invalid or unknown parameter values will result in a 400 Bad Request response.
    /// </summary>
    /// <param name="queryParameters">The query parameters to retrieve instance data.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>A <seealso cref="List{T}"/> contains all instances for given instance owner.</returns>
    /// <!-- GET /instances?org=tdd or GET /instances?appId=tdd/app2 -->
    [Authorize]
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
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
    public async Task<ActionResult<QueryResponse<Instance>>> GetInstances(
        InstanceQueryParameters queryParameters,
        CancellationToken cancellationToken
    )
    {
        if (queryParameters.IsInvalidInstanceOwnerCombination())
        {
            return Problem(
                detail: "Both InstanceOwner.PartyId and InstanceOwnerIdentifier cannot be present at the same time.",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        bool hasSyncAdapterScope = _authorizationService.HasSyncAdapterScope();

        if (await AuthorizeCaller(queryParameters, hasSyncAdapterScope) is { } authResult)
        {
            return authResult;
        }

        if (await ResolvePartyFromIdentifier(queryParameters) is { } identifierResult)
        {
            return identifierResult;
        }

        string selfContinuationToken = NormalizeContinuationToken(queryParameters);

        bool appOwnerOrSyncAdapterRequestingInstances =
            hasSyncAdapterScope || User.HasServiceOwnerScope();

        if (
            ApplyHardDeleteFilter(
                queryParameters,
                appOwnerOrSyncAdapterRequestingInstances,
                selfContinuationToken
            ) is
            { } hardDeleteResult
        )
        {
            return hardDeleteResult;
        }

        try
        {
            queryParameters = ApplyQueryDefaults(queryParameters);
        }
        catch (ArgumentException e)
        {
            return Problem(detail: e.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        return await ExecuteQueryAndBuildResponse(
            queryParameters,
            appOwnerOrSyncAdapterRequestingInstances,
            selfContinuationToken,
            cancellationToken
        );
    }

    /// <summary>
    /// Executes the instance query against the repository, applies end-user visibility and
    /// authorization filtering when required, and builds the paged <see cref="QueryResponse{T}"/>
    /// with self and next links.
    /// </summary>
    private async Task<ActionResult<QueryResponse<Instance>>> ExecuteQueryAndBuildResponse(
        InstanceQueryParameters queryParameters,
        bool appOwnerOrSyncAdapterRequestingInstances,
        string selfContinuationToken,
        CancellationToken cancellationToken
    )
    {
        try
        {
            InstanceQueryResult result = await _instanceRepository.GetInstancesFromQuery(
                queryParameters,
                cancellationToken
            );

            if (!string.IsNullOrEmpty(result.Exception))
            {
                _logger.LogError(
                    "Unable to perform query on instances: {Exception}",
                    result.Exception
                );
                return StatusCode(
                    cancellationToken.IsCancellationRequested ? 499 : 500,
                    result.Exception
                );
            }

            if (!appOwnerOrSyncAdapterRequestingInstances)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException("Request was cancelled.");
                }

                (List<InstanceInternal> authorizedInstances, ProblemDetails problem) =
                    await _authorizationService.AuthorizeInstances(result.Instances);
                if (problem is not null)
                {
                    return Problem(problem);
                }

                result.Instances = authorizedInstances;
            }

            string nextContinuationToken = HttpUtility.UrlEncode(result.ContinuationToken);

            List<Instance> responseInstances =
            [
                .. result.Instances.Select(instance => instance.ToApiModel()),
            ];

            if (!appOwnerOrSyncAdapterRequestingInstances)
            {
                responseInstances.ForEach(FilterOutDeletedDataElements);
            }

            QueryResponse<Instance> response = new()
            {
                Instances = responseInstances,
                Count = responseInstances.Count,
                Self = BuildRequestLink(selfContinuationToken),
            };

            if (!string.IsNullOrEmpty(nextContinuationToken))
            {
                response.Next = BuildRequestLink(nextContinuationToken);
            }

            // add self links to platform
            response.Instances.ForEach(i => i.SetPlatformSelfLinks(_storageBaseAndHost));

            return Ok(response);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Unable to perform query on instances");
            return StatusCode(
                cancellationToken.IsCancellationRequested ? 499 : 500,
                $"Unable to perform query on instances due to: {e.Message}"
            );
        }
    }

    /// <summary>
    /// Gets a specific instance with the given instance id.
    /// This endpoint is maintained for backwards compatibility but requires an unnecessary instanceOwnerPartyId parameter.
    /// Prefer using GetByGuid which only requires the instance GUID.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance to retrieve.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>The information about the specific instance.</returns>
    [Authorize]
    [HttpGet("{instanceOwnerPartyId:int}/{instanceGuid:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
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
    public async Task<ActionResult<Instance>> Get(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        return await GetInstanceResponseAsync(instanceGuid, cancellationToken);
    }

    /// <summary>
    /// Gets a specific instance with the given instance guid.
    /// Prefer this endpoint over Get which requires an unnecessary instanceOwnerPartyId parameter.
    /// </summary>
    /// <param name="instanceGuid">The id of the instance to retrieve.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>The information about the specific instance.</returns>
    [Authorize]
    [HttpGet("{instanceGuid:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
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
    public async Task<ActionResult<Instance>> GetByGuid(
        Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        return await GetInstanceResponseAsync(instanceGuid, cancellationToken);
    }

    /// <summary>
    /// Inserts new instance into the instance collection.
    /// </summary>
    /// <param name="appId">the application id</param>
    /// <param name="instance">The instance details to store.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>The stored instance.</returns>
    /// <!-- POST /instances?appId={appId} -->
    [Authorize]
    [HttpPost]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status400BadRequest,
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
    public async Task<ActionResult<Instance>> Post(
        string appId,
        [FromBody] Instance instance,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(instance.InstanceOwner.PartyId))
        {
            return Problem(
                detail: "Cannot create an instance without an instanceOwner.PartyId.",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        int instanceOwnerPartyId = int.Parse(instance.InstanceOwner.PartyId);

        appId = ValidateAppId(appId);

        (Application appInfo, ProblemDetails appInfoProblem) =
            await _applicationService.GetApplicationOrErrorAsync(appId);

        if (appInfoProblem is not null)
        {
            return Problem(appInfoProblem);
        }

        // Checking that user is authorized to instantiate.
        XacmlJsonRequestRoot request;
        try
        {
            request = DecisionHelper.CreateDecisionRequest(
                appInfo.Org,
                appInfo.Id.Split('/')[1],
                HttpContext.User,
                AuthorizationActions.Instantiate,
                instanceOwnerPartyId,
                null
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Something went wrong during CreateDecisionRequest for application id: {appId} AppInfo: {appInfo}",
                appId,
                appInfo.ToString()
            );
            throw;
        }

        XacmlJsonResponse response;
        try
        {
            response = await _authorizationService.GetDecisionForRequest(request);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Something went wrong during GetDecisionForRequest for application id: {appId} AppInfo: {appInfo}",
                appId,
                appInfo.ToString()
            );
            throw;
        }

        if (!AuthorizationProblems.HasDecision(response))
        {
            // The request is left out, because its subject holds the caller's identifiers.
            _logger.LogWarning(
                "// Instances Controller // Authorization of instantiation got no decision for app {AppId}.",
                appInfo.Id
            );
            return Problem(AuthorizationProblems.AuthorizationUnavailable());
        }

        bool authorized;
        try
        {
            authorized = DecisionHelper.ValidatePdpDecision(response.Response, HttpContext.User);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Something went wrong during ValidatePdpDecision for application id: {appId} AppInfo: {appInfo}",
                appId,
                appInfo.ToString()
            );
            throw;
        }

        if (!authorized)
        {
            return Problem(AuthorizationProblems.Forbidden());
        }

        InstanceInternal storedInstance = null;
        try
        {
            DateTime creationTime = DateTime.UtcNow;

            Instance instanceToCreate = CreateInstanceFromTemplate(
                appInfo,
                instance,
                creationTime,
                User.GetUserOrOrgNo()
            );

            storedInstance = await _instanceRepository.Create(
                instanceToCreate.FromApiModel(),
                cancellationToken
            );
            await _instanceEventService.DispatchEvent(InstanceEventType.Created, storedInstance);
            _logger.LogInformation("Created instance: {InstanceId}", storedInstance.Id);
            Instance responseInstance = storedInstance.ToApiModel();
            responseInstance.SetPlatformSelfLinks(_storageBaseAndHost);

            await _partiesWithInstancesClient.SetHasAltinn3Instances(instanceOwnerPartyId);
            VersionPreconditionHelper.WriteVersionResponseHeaders(Response, storedInstance);
            return Created(responseInstance.SelfLinks.Platform, responseInstance);
        }
        catch (Exception storageException)
        {
            _logger.LogError(
                storageException,
                "Unable to create {AppId} instance for {PartyId}",
                appId.RemoveNewlines(),
                instance.InstanceOwner.PartyId?.RemoveNewlines()
            );

            // compensating action - delete instance
            if (storedInstance != null)
            {
                await _instanceRepository.Delete(storedInstance.Id, cancellationToken);
            }

            _logger.LogError("Deleted instance {InstanceId}", storedInstance?.Id);
            return Problem(
                detail: $"Unable to create {appId} instance for {instance.InstanceOwner?.PartyId} due to {storageException.Message}",
                statusCode: StatusCodes.Status500InternalServerError
            );
        }
    }

    /// <summary>
    /// Delete an instance.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that should be deleted.</param>
    /// <param name="hard">if true hard delete will take place. if false, the instance gets its status.softDelete attribute set to current date and time.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    /// <returns>Information from the deleted instance.</returns>
    [Authorize]
    [HttpDelete("{instanceOwnerPartyId:int}/{instanceGuid:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status404NotFound,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status409Conflict,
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
    public async Task<ActionResult<Instance>> Delete(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        [FromQuery] bool hard,
        CancellationToken cancellationToken,
        [FromHeader(Name = StorageHeaders.IfInstanceVersionMatch)]
            string ifInstanceVersionMatch = null,
        [FromHeader(Name = StorageHeaders.IfProcessStateVersionMatch)]
            string ifProcessStateVersionMatch = null
    )
    {
        (VersionPreconditions preconditions, ProblemDetails preconditionProblem) =
            VersionPreconditionHelper.TryParse(ifInstanceVersionMatch, ifProcessStateVersionMatch);
        if (preconditionProblem is not null)
        {
            return Problem(preconditionProblem);
        }

        (InstanceInternal instance, ProblemDetails problem) =
            await _authorizationService.GetAuthorizedInstance(
                instanceOwnerPartyId,
                instanceGuid,
                AuthorizationActions.Delete,
                includeElements: false,
                cancellationToken,
                syncAdapterBypass: true
            );
        if (problem is not null)
        {
            return Problem(problem);
        }

        instance.Status ??= new InstanceStatus();

        (Application appInfo, ProblemDetails appInfoProblem) =
            await _applicationService.GetApplicationOrErrorAsync(instance.AppId);

        if (appInfoProblem is not null)
        {
            return Problem(appInfoProblem);
        }

        if (InstanceHelper.IsPreventedFromDeletion(instance.Status, appInfo))
        {
            return Problem(AuthorizationProblems.DeletionPrevented());
        }

        DateTime now = DateTime.UtcNow;

        List<string> updateProperties = [];
        updateProperties.Add(nameof(instance.Status));
        updateProperties.Add(nameof(instance.Status.IsSoftDeleted));
        updateProperties.Add(nameof(instance.Status.SoftDeleted));
        if (hard)
        {
            instance.Status.IsHardDeleted = true;
            instance.Status.IsSoftDeleted = true;
            instance.Status.HardDeleted = now;
            instance.Status.SoftDeleted ??= now;
            updateProperties.Add(nameof(instance.Status.IsHardDeleted));
            updateProperties.Add(nameof(instance.Status.HardDeleted));
        }
        else
        {
            instance.Status.IsSoftDeleted = true;
            instance.Status.SoftDeleted = now;
        }

        instance.LastChangedBy = User.GetUserOrOrgNo();
        instance.LastChanged = now;
        updateProperties.Add(nameof(instance.LastChanged));
        updateProperties.Add(nameof(instance.LastChangedBy));

        try
        {
            InstanceInternal deletedInstance = await _instanceRepository.Update(
                instance,
                updateProperties,
                preconditions.InstanceVersion,
                preconditions.ProcessStateVersion,
                cancellationToken
            );

            await _instanceEventService.DispatchEvent(InstanceEventType.Deleted, deletedInstance);

            VersionPreconditionHelper.WriteVersionResponseHeaders(Response, deletedInstance);
            return Ok(deletedInstance.ToApiModel());
        }
        catch (StorageVersionMismatchException e)
        {
            return Problem(VersionPreconditionHelper.VersionMismatch(Response, e));
        }
        catch (ProcessStatusConflictException e)
        {
            return Problem(InstanceProblems.ProcessStatusConflict(e));
        }
        catch (RepositoryException e) when (e.StatusCodeSuggestion.HasValue)
        {
            return Problem(InstanceProblems.Repository(e));
        }
        catch (Exception e)
        {
            _logger.LogError(
                e,
                "Unexpected exception when deleting instance {InstanceId}",
                instance.Id
            );
            return Problem(
                detail: $"Unexpected exception when deleting instance {instance.Id}: {e.Message}",
                statusCode: StatusCodes.Status500InternalServerError
            );
        }
    }

    /// <summary>
    /// Add complete confirmation.
    /// </summary>
    /// <remarks>
    /// Add to an instance that a given stakeholder considers the instance as no longer needed by them. The stakeholder has
    /// collected all the data and information they needed from the instance and expect no additional data to be added to it.
    /// The body of the request isn't used for anything despite this being a POST operation.
    /// </remarks>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance to confirm as complete.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    /// <returns>Returns a list of the process events.</returns>
    [Authorize]
    [HttpPost("{instanceOwnerPartyId:int}/{instanceGuid:guid}/complete")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status404NotFound,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status409Conflict,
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
    public async Task<ActionResult<Instance>> AddCompleteConfirmation(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        CancellationToken cancellationToken,
        [FromHeader(Name = StorageHeaders.IfInstanceVersionMatch)]
            string ifInstanceVersionMatch = null,
        [FromHeader(Name = StorageHeaders.IfProcessStateVersionMatch)]
            string ifProcessStateVersionMatch = null
    )
    {
        (VersionPreconditions preconditions, ProblemDetails preconditionProblem) =
            VersionPreconditionHelper.TryParse(ifInstanceVersionMatch, ifProcessStateVersionMatch);
        if (preconditionProblem is not null)
        {
            return Problem(preconditionProblem);
        }

        List<string> updateProperties = [];
        (InstanceInternal instance, ProblemDetails problem) =
            await _authorizationService.GetAuthorizedInstance(
                instanceOwnerPartyId,
                instanceGuid,
                AuthorizationActions.Complete,
                includeElements: true,
                cancellationToken
            );
        if (problem is not null)
        {
            return Problem(problem);
        }

        string org = User.GetOrg();

        instance.CompleteConfirmations ??= new List<CompleteConfirmation>();
        if (instance.CompleteConfirmations.Exists(cc => cc.StakeholderId == org))
        {
            Instance responseInstance = instance.ToApiModel();
            responseInstance.SetPlatformSelfLinks(_storageBaseAndHost);
            VersionPreconditionHelper.WriteVersionResponseHeaders(Response, instance);
            return Ok(responseInstance);
        }

        instance.CompleteConfirmations.Add(
            new CompleteConfirmation { StakeholderId = org, ConfirmedOn = DateTime.UtcNow }
        );
        instance.LastChanged = DateTime.UtcNow;
        instance.LastChangedBy = User.GetUserOrOrgNo();

        updateProperties.Add(nameof(instance.CompleteConfirmations));
        updateProperties.Add(nameof(instance.LastChanged));
        updateProperties.Add(nameof(instance.LastChangedBy));

        InstanceInternal updatedInstance;
        try
        {
            updatedInstance = await _instanceRepository.Update(
                instance,
                updateProperties,
                preconditions.InstanceVersion,
                preconditions.ProcessStateVersion,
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
        catch (RepositoryException e) when (e.StatusCodeSuggestion.HasValue)
        {
            return Problem(InstanceProblems.Repository(e));
        }
        catch (Exception e)
        {
            _logger.LogError(
                e,
                "Unable to update instance {instanceOwnerPartyId}/{instanceGuid}",
                instanceOwnerPartyId,
                instanceGuid
            );
            return StatusCode(StatusCodes.Status500InternalServerError);
        }

        await _instanceEventService.DispatchEvent(
            InstanceEventType.ConfirmedComplete,
            updatedInstance
        );

        Instance mappedInstance = updatedInstance.ToApiModel();
        mappedInstance.SetPlatformSelfLinks(_storageBaseAndHost);
        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, updatedInstance);
        return Ok(mappedInstance);
    }

    /// <summary>
    /// Update instance read status.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance to confirm as complete.</param>
    /// <param name="status">The updated read status.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>Returns the updated instance.</returns>
    [Authorize]
    [HttpPut("{instanceOwnerPartyId:int}/{instanceGuid:guid}/readstatus")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status400BadRequest,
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
    public async Task<ActionResult<Instance>> UpdateReadStatus(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromQuery] string status,
        CancellationToken cancellationToken
    )
    {
        if (!Enum.TryParse(status, true, out ReadStatus newStatus))
        {
            return Problem(
                detail: $"Invalid read status: {status}. Accepted types include: {string.Join(", ", Enum.GetNames<ReadStatus>())}",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        (InstanceInternal instance, ProblemDetails problem) =
            await _authorizationService.GetAuthorizedInstance(
                instanceOwnerPartyId,
                instanceGuid,
                AuthorizationActions.Read,
                includeElements: true,
                cancellationToken,
                syncAdapterBypass: true
            );
        if (problem is not null)
        {
            return Problem(problem);
        }

        InstanceInternal updatedInstance;
        try
        {
            ReadStatus? oldStatus = null;
            if (instance.Status == null)
            {
                instance.Status = new InstanceStatus();
            }
            else
            {
                oldStatus = instance.Status.ReadStatus;
            }

            instance.Status.ReadStatus = newStatus;

            updatedInstance =
                (oldStatus == null || oldStatus != newStatus)
                    ? await _instanceRepository.UpdateReadStatus(instance, cancellationToken)
                    : instance;
        }
        catch (Exception e)
        {
            _logger.LogError(
                e,
                "Unable to update read status for instance {instanceOwnerPartyId}/{instanceGuid}",
                instanceOwnerPartyId,
                instanceGuid
            );
            return StatusCode(StatusCodes.Status500InternalServerError);
        }

        Instance mappedInstance = updatedInstance.ToApiModel();
        mappedInstance.SetPlatformSelfLinks(_storageBaseAndHost);
        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, updatedInstance);
        return Ok(mappedInstance);
    }

    /// <summary>
    /// Update instance sub status.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance to confirm as complete.</param>
    /// <param name="substatus">The updated sub status.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    /// <returns>Returns the updated instance.</returns>
    [Authorize]
    [HttpPut("{instanceOwnerPartyId:int}/{instanceGuid:guid}/substatus")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status404NotFound,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status409Conflict,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status403Forbidden,
        "application/problem+json"
    )]
    [Produces("application/json")]
    public async Task<ActionResult<Instance>> UpdateSubstatus(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromBody] Substatus substatus,
        CancellationToken cancellationToken,
        [FromHeader(Name = StorageHeaders.IfInstanceVersionMatch)]
            string ifInstanceVersionMatch = null,
        [FromHeader(Name = StorageHeaders.IfProcessStateVersionMatch)]
            string ifProcessStateVersionMatch = null
    )
    {
        (VersionPreconditions preconditions, ProblemDetails preconditionProblem) =
            VersionPreconditionHelper.TryParse(ifInstanceVersionMatch, ifProcessStateVersionMatch);
        if (preconditionProblem is not null)
        {
            return Problem(preconditionProblem);
        }

        DateTime creationTime = DateTime.UtcNow;

        if (substatus == null || string.IsNullOrEmpty(substatus.Label))
        {
            return Problem(
                detail: $"Invalid sub status: {JsonConvert.SerializeObject(substatus)}. Substatus must be defined and include a label.",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        InstanceInternal instance = await _instanceRepository.GetOne(
            instanceGuid,
            true,
            cancellationToken
        );
        if (instance is null)
        {
            return Problem(
                InstanceProblems.InstanceNotFound($"Unable to find instance {instanceGuid}.")
            );
        }

        string org = User.GetOrg();
        if (!instance.Org.Equals(org))
        {
            return Problem(AuthorizationProblems.Forbidden());
        }

        InstanceInternal updatedInstance;
        try
        {
            List<string> updateProperties =
            [
                nameof(instance.Status.Substatus),
                nameof(instance.LastChanged),
                nameof(instance.LastChangedBy),
            ];
            if (instance.Status == null)
            {
                instance.Status = new InstanceStatus();
            }

            instance.Status.Substatus = substatus;
            instance.LastChanged = creationTime;
            instance.LastChangedBy = User.GetOrgNumber();

            updatedInstance = await _instanceRepository.Update(
                instance,
                updateProperties,
                preconditions.InstanceVersion,
                preconditions.ProcessStateVersion,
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
        catch (RepositoryException e) when (e.StatusCodeSuggestion.HasValue)
        {
            return Problem(InstanceProblems.Repository(e));
        }
        catch (Exception e)
        {
            _logger.LogError(
                e,
                "Unable to update sub status for instance {instanceOwnerPartyId}/{instanceGuid}",
                instanceOwnerPartyId,
                instanceGuid
            );
            return StatusCode(StatusCodes.Status500InternalServerError);
        }

        await _instanceEventService.DispatchEvent(
            InstanceEventType.SubstatusUpdated,
            updatedInstance
        );
        Instance mappedInstance = updatedInstance.ToApiModel();
        mappedInstance.SetPlatformSelfLinks(_storageBaseAndHost);
        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, updatedInstance);
        return Ok(mappedInstance);
    }

    /// <summary>
    /// Updates the presentation texts on an instance
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance to confirm as complete.</param>
    /// <param name="presentationTexts">Collection of changes to the presentation texts collection.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    /// <returns>The instance that was updated with an updated collection of presentation texts.</returns>
    [Authorize]
    [HttpPut("{instanceOwnerPartyId:int}/{instanceGuid:guid}/presentationtexts")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status404NotFound,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status409Conflict,
        "application/problem+json"
    )]
    [Consumes("application/json")]
    [Produces("application/json")]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status403Forbidden,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status503ServiceUnavailable,
        "application/problem+json"
    )]
    public async Task<ActionResult<Instance>> UpdatePresentationTexts(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromBody] PresentationTexts presentationTexts,
        CancellationToken cancellationToken,
        [FromHeader(Name = StorageHeaders.IfInstanceVersionMatch)]
            string ifInstanceVersionMatch = null,
        [FromHeader(Name = StorageHeaders.IfProcessStateVersionMatch)]
            string ifProcessStateVersionMatch = null
    )
    {
        (VersionPreconditions preconditions, ProblemDetails preconditionProblem) =
            VersionPreconditionHelper.TryParse(ifInstanceVersionMatch, ifProcessStateVersionMatch);
        if (preconditionProblem is not null)
        {
            return Problem(preconditionProblem);
        }

        if (presentationTexts?.Texts == null)
        {
            return Problem(
                detail: $"Missing parameter value: presentationTexts is malformed or empty",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        InstanceInternal instance = await _instanceRepository.GetOne(
            instanceGuid,
            true,
            cancellationToken
        );
        if (instance is null)
        {
            return Problem(
                InstanceProblems.InstanceNotFound($"Unable to find instance {instanceGuid}.")
            );
        }

        if (await _processAuthorizer.AuthorizePresentationTextsUpdate(instance) is { } problem)
        {
            return Problem(problem);
        }

        if (instance.PresentationTexts == null)
        {
            instance.PresentationTexts = new Dictionary<string, string>();
        }

        List<string> updateProperties = [];
        updateProperties.Add(nameof(instance.PresentationTexts));
        foreach (KeyValuePair<string, string> entry in presentationTexts.Texts)
        {
            if (string.IsNullOrEmpty(entry.Value))
            {
                instance.PresentationTexts.Remove(entry.Key);
            }
            else
            {
                instance.PresentationTexts[entry.Key] = entry.Value;
            }
        }

        InstanceInternal updatedInstance;
        try
        {
            updatedInstance = await _instanceRepository.Update(
                instance,
                updateProperties,
                preconditions.InstanceVersion,
                preconditions.ProcessStateVersion,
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
        catch (RepositoryException e) when (e.StatusCodeSuggestion.HasValue)
        {
            return Problem(InstanceProblems.Repository(e));
        }

        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, updatedInstance);
        return updatedInstance.ToApiModel();
    }

    /// <summary>
    /// Updates the data values on an instance.
    /// </summary>
    /// <remarks>
    /// Applies only the supplied keys, including while the process is processing, without advancing
    /// either storage version. Optional preconditions check versioned changes; they do not detect
    /// other standalone data-values updates. Null or empty values remove keys.
    /// </remarks>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance to confirm as complete.</param>
    /// <param name="dataValues">Collection of changes to the data values collection.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    /// <returns>The instance that was updated with an updated collection of data values.</returns>
    [Authorize]
    [HttpPut("{instanceOwnerPartyId:int}/{instanceGuid:guid}/datavalues")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status404NotFound,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status412PreconditionFailed,
        "application/problem+json"
    )]
    [Consumes("application/json")]
    [Produces("application/json")]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status403Forbidden,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status503ServiceUnavailable,
        "application/problem+json"
    )]
    public async Task<ActionResult<Instance>> UpdateDataValues(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromBody] DataValues dataValues,
        CancellationToken cancellationToken,
        [FromHeader(Name = StorageHeaders.IfInstanceVersionMatch)]
            string ifInstanceVersionMatch = null,
        [FromHeader(Name = StorageHeaders.IfProcessStateVersionMatch)]
            string ifProcessStateVersionMatch = null
    )
    {
        (VersionPreconditions preconditions, ProblemDetails preconditionProblem) =
            VersionPreconditionHelper.TryParse(ifInstanceVersionMatch, ifProcessStateVersionMatch);
        if (preconditionProblem is not null)
        {
            return Problem(preconditionProblem);
        }

        if (dataValues?.Values == null)
        {
            return Problem(
                detail: $"Missing parameter value: dataValues is malformed or empty",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        InstanceInternal instance = await _instanceRepository.GetOne(
            instanceGuid,
            true,
            cancellationToken
        );
        if (instance is null)
        {
            return Problem(
                InstanceProblems.InstanceNotFound($"Unable to find instance {instanceGuid}.")
            );
        }

        if (
            await _processAuthorizer.AuthorizeDataValuesUpdate(instance, syncAdapterBypass: true) is
            { } problem
        )
        {
            return Problem(problem);
        }

        InstanceInternal updatedInstance;
        try
        {
            updatedInstance = await _instanceRepository.UpdateDataValues(
                instanceGuid,
                dataValues.Values,
                preconditions.InstanceVersion,
                preconditions.ProcessStateVersion,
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

        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, updatedInstance);
        return Ok(updatedInstance.ToApiModel());
    }

    private static Instance CreateInstanceFromTemplate(
        Application appInfo,
        Instance instanceTemplate,
        DateTime creationTime,
        string performedBy
    )
    {
        Instance createdInstance = new Instance
        {
            InstanceOwner = instanceTemplate.InstanceOwner,
            CreatedBy = performedBy,
            Created = creationTime,
            LastChangedBy = performedBy,
            LastChanged = creationTime,
            AppId = appInfo.Id,
            Org = appInfo.Org,
            VisibleAfter = DateTimeHelper.ConvertToUniversalTime(instanceTemplate.VisibleAfter)
                ?? creationTime,
            Status = instanceTemplate.Status ?? new InstanceStatus(),
            DueBefore = DateTimeHelper.ConvertToUniversalTime(instanceTemplate.DueBefore),
            Data = new List<DataElement>(),
            Process = instanceTemplate.Process,
            DataValues = instanceTemplate.DataValues,

            // An empty value removes the text in UpdatePresentationTexts, so it is not stored on creation either
            PresentationTexts = instanceTemplate
                .PresentationTexts?.Where(text => !string.IsNullOrEmpty(text.Value))
                .ToDictionary(text => text.Key, text => text.Value),
        };

        return createdInstance;
    }

    /// <summary>
    /// Authorizes the caller for the requested query and validates that the required identifying
    /// parameters are present. Handles three cases: an org/service owner (scope and org/appId
    /// checks, including a cross-org PDP decision), an end user or system user (must identify an
    /// instance owner), and any other caller (rejected).
    /// </summary>
    /// <returns>
    /// <c>null</c> when the caller is authorized and processing should continue; otherwise an
    /// <see cref="ActionResult"/> the caller must return immediately.
    /// </returns>
    private async Task<ActionResult> AuthorizeCaller(
        InstanceQueryParameters queryParameters,
        bool hasSyncAdapterScope
    )
    {
        string orgClaim = User.GetOrg();

        if (orgClaim != null)
        {
            return await AuthorizeOrgCaller(queryParameters, hasSyncAdapterScope, orgClaim);
        }

        if (User.GetUserId() is not null || User.GetSystemUser() is not null)
        {
            if (
                queryParameters.InstanceOwnerPartyId == null
                && string.IsNullOrEmpty(queryParameters.InstanceOwnerIdentifier)
            )
            {
                return Problem(
                    detail: "Either InstanceOwnerPartyId or InstanceOwnerIdentifier need to be defined.",
                    statusCode: StatusCodes.Status400BadRequest
                );
            }

            return null;
        }

        return BadRequest();
    }

    /// <summary>
    /// Authorizes an org/service owner caller, resolving the org from the query parameters and
    /// verifying scope and cross-org access.
    /// </summary>
    /// <returns>
    /// <c>null</c> when access is granted and processing should continue; otherwise an
    /// <see cref="ActionResult"/> the caller must return immediately.
    /// </returns>
    private async Task<ActionResult> AuthorizeOrgCaller(
        InstanceQueryParameters queryParameters,
        bool hasSyncAdapterScope,
        string orgClaim
    )
    {
        if (
            !hasSyncAdapterScope
            && !_authorizationService.UserHasRequiredScope(_generalSettings.InstanceReadScope)
        )
        {
            return Problem(AuthorizationProblems.Forbidden());
        }

        if (
            string.IsNullOrEmpty(queryParameters.Org) && string.IsNullOrEmpty(queryParameters.AppId)
        )
        {
            return Problem(
                detail: "Org or AppId must be defined.",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        if (string.IsNullOrEmpty(queryParameters.Org))
        {
            queryParameters.Org = queryParameters.AppId.Split('/')[0];
        }

        if (
            !hasSyncAdapterScope
            && !orgClaim.Equals(queryParameters.Org, StringComparison.InvariantCultureIgnoreCase)
        )
        {
            return await AuthorizeCrossOrgAccess(queryParameters);
        }

        return null;
    }

    /// <summary>
    /// Runs a PDP decision to authorize an org/service owner reading instances belonging to a
    /// different org than the one in its claim.
    /// </summary>
    /// <returns>
    /// <c>null</c> when access is granted and processing should continue; otherwise an
    /// <see cref="ActionResult"/> the caller must return immediately.
    /// </returns>
    private async Task<ActionResult> AuthorizeCrossOrgAccess(
        InstanceQueryParameters queryParameters
    )
    {
        if (string.IsNullOrEmpty(queryParameters.AppId))
        {
            return Problem(
                detail: "AppId must be defined.",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        var appId = ValidateAppId(queryParameters.AppId).Split("/")[1];

        XacmlJsonRequestRoot request = DecisionHelper.CreateDecisionRequest(
            queryParameters.Org,
            appId,
            HttpContext.User,
            AuthorizationActions.Read
        );
        XacmlJsonResponse response;
        try
        {
            response = await _authorizationService.GetDecisionForRequest(request);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Something went wrong during GetDecisionForRequest for org: {Org}",
                queryParameters.Org.Clean()
            );
            throw;
        }

        if (!AuthorizationProblems.HasDecision(response))
        {
            _logger.LogWarning(
                "// Instances Controller // Cross-org instance query got no decision for org: {Org}",
                queryParameters.Org.Clean()
            );
            return Problem(AuthorizationProblems.AuthorizationUnavailable());
        }

        if (!DecisionHelper.ValidatePdpDecision(response.Response, HttpContext.User))
        {
            return Problem(AuthorizationProblems.Forbidden());
        }

        return null;
    }

    /// <summary>
    /// Decodes the continuation token in <paramref name="queryParameters"/> for use against the
    /// repository, returning the original (still URL-encoded) token so it can be echoed back in
    /// the response self link.
    /// </summary>
    private static string NormalizeContinuationToken(InstanceQueryParameters queryParameters)
    {
        if (string.IsNullOrEmpty(queryParameters.ContinuationToken))
        {
            return null;
        }

        string selfContinuationToken = queryParameters.ContinuationToken;
        queryParameters.ContinuationToken = HttpUtility.UrlDecode(
            queryParameters.ContinuationToken
        );

        return selfContinuationToken;
    }

    /// <summary>
    /// Applies hard-delete visibility rules for callers that are neither the app owner nor the
    /// sync adapter: such callers may never see hard deleted instances.
    /// </summary>
    /// <returns>
    /// <c>null</c> when processing should continue; otherwise an empty result the caller must
    /// return immediately (when the caller explicitly requested hard deleted instances).
    /// </returns>
    private OkObjectResult ApplyHardDeleteFilter(
        InstanceQueryParameters queryParameters,
        bool appOwnerOrSyncAdapterRequestingInstances,
        string selfContinuationToken
    )
    {
        // filter out hard deleted instances if it isn't the appOwner or the sync adapter requesting instances
        if (!appOwnerOrSyncAdapterRequestingInstances)
        {
            if (queryParameters.IsHardDeleted.HasValue && queryParameters.IsHardDeleted.Value)
            {
                return Ok(
                    new QueryResponse<Instance>()
                    {
                        Instances = [],
                        Self = BuildRequestLink(selfContinuationToken),
                    }
                );
            }

            queryParameters.IsHardDeleted = false;
        }

        return null;
    }

    /// <summary>
    /// Resolves <see cref="InstanceQueryParameters.InstanceOwnerPartyId"/> from the
    /// <see cref="InstanceQueryParameters.InstanceOwnerIdentifier"/> when present.
    /// </summary>
    /// <returns>
    /// <c>null</c> when processing should continue; otherwise an <see cref="ActionResult"/> the
    /// caller must return immediately (a bad request for an invalid identifier, or an empty
    /// result when the party could not be found).
    /// </returns>
    private async Task<ActionResult> ResolvePartyFromIdentifier(
        InstanceQueryParameters queryParameters
    )
    {
        if (string.IsNullOrEmpty(queryParameters.InstanceOwnerIdentifier))
        {
            return null;
        }

        InstanceOwnerIdentifierParseResult parseResult =
            queryParameters.ParseInstanceOwnerIdentifier();

        if (!parseResult.IsValid)
        {
            return Problem(
                detail: parseResult.ErrorMessage,
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        try
        {
            queryParameters.InstanceOwnerPartyId = await _registerService.PartyLookup(
                parseResult.Person,
                parseResult.OrgNo
            );
        }
        catch (PlatformHttpException e) when (e.Response.StatusCode == HttpStatusCode.BadRequest)
        {
            // Register applies stricter rules than the format check above, such as check digits.
            _logger.LogWarning(
                "Register rejected the instance owner identifier in party lookup: {RegisterResponse}",
                e.Message
            );
            return Problem(
                detail: parseResult.OrgNo is not null
                    ? "Organization number is not valid."
                    : "Person number is not valid.",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        if (queryParameters.InstanceOwnerPartyId < 0)
        {
            return Ok(new QueryResponse<Instance> { Instances = [] });
        }

        return null;
    }

    /// <summary>
    /// Applies default values to the query parameters that are not explicitly set by the caller:
    /// sort order, Altinn main version filtering, and page size.
    /// </summary>
    private static InstanceQueryParameters ApplyQueryDefaults(
        InstanceQueryParameters queryParameters
    )
    {
        if (string.IsNullOrEmpty(queryParameters.SortBy))
        {
            queryParameters.SortBy = "desc:lastChanged";
        }

        // The A3 reference is only available on Altinn 3 instances, this enables the partial index on the reference.
        if (!string.IsNullOrEmpty(queryParameters.A3Ref))
        {
            if (queryParameters.A3Ref.Length != 12)
            {
                throw new ArgumentException(
                    "The A3 reference needs to be exactly 12 characters long."
                );
            }

            queryParameters.MainVersionInclude = 3;
            queryParameters.MainVersionExclude = null;
        }
        // The A2 archive reference only exists on migrated Altinn 2 instances, so a query for it
        // must target altinn main version 2 (this also enables the partial index on the reference).
        else if (!string.IsNullOrEmpty(queryParameters.DataValuesA2ArchRef))
        {
            queryParameters.MainVersionInclude = 2;
            queryParameters.MainVersionExclude = null;
        }
        // Default is to exclude migrated altinn 1 and 2 instances
        else if (
            queryParameters.MainVersionExclude == null
            && queryParameters.MainVersionInclude == null
        )
        {
            queryParameters.MainVersionInclude = 3;
        }

        queryParameters.Size ??= 100;

        return queryParameters;
    }

    /// <summary>
    /// Shared implementation of the instance read endpoints: authorizes the read, then returns the
    /// instance as seen by the caller.
    /// </summary>
    private async Task<ActionResult<Instance>> GetInstanceResponseAsync(
        Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        InstanceInternal instance = await _instanceRepository.GetOne(
            instanceGuid,
            true,
            cancellationToken
        );

        if (instance is null)
        {
            return Problem(
                InstanceProblems.InstanceNotFound($"Unable to find instance {instanceGuid}")
            );
        }

        ProblemDetails problem = await _authorizationService.AuthorizeInstanceRequest(
            instance,
            AuthorizationActions.Read,
            syncAdapterBypass: true,
            cancellationToken
        );
        if (problem is not null)
        {
            return Problem(problem);
        }

        Instance mappedInstance = instance.ToApiModel();
        bool isSyncAdapter = _authorizationService.HasSyncAdapterScope();
        if (User.GetOrg() != instance.Org && !isSyncAdapter)
        {
            FilterOutDeletedDataElements(mappedInstance);
        }

        mappedInstance.SetPlatformSelfLinks(_storageBaseAndHost);
        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, instance);
        return Ok(mappedInstance);
    }

    private static void FilterOutDeletedDataElements(Instance instance)
    {
        if (instance?.Data != null)
        {
            instance.Data = instance
                .Data.Where(e => e.DeleteStatus?.IsHardDeleted != true)
                .ToList();
        }
    }

    private string BuildRequestLink(string continuationToken)
    {
        string url = Request.Path;
        string queryString = Request.QueryString.Value;
        string host = $"https://platform.{_generalSettings.Hostname}";

        if (string.IsNullOrEmpty(continuationToken))
        {
            return $"{host}{url}{queryString}";
        }

        Dictionary<string, StringValues> queryParams = QueryHelpers.ParseQuery(queryString);

        var flattenedQueryParams = queryParams
            .SelectMany(
                x => x.Value,
                (col, value) => new KeyValuePair<string, string>(col.Key, value)
            )
            .Where(e => e.Key != "continuationToken");

        var queryBuilder = new QueryBuilder(flattenedQueryParams)
        {
            { "continuationToken", continuationToken },
        };

        var newQueryString = queryBuilder.ToQueryString().Value;

        return $"{host}{url}{newQueryString}";
    }

    /// <summary>
    /// Validates app id
    /// </summary>
    private static string ValidateAppId(string app)
    {
        if (string.IsNullOrEmpty(app) || !app.Contains('/'))
        {
            throw new ArgumentException("App id can not be null or empty and must contain a slash");
        }

        // To make sonarcloud happy
        return app.Replace(Environment.NewLine, null);
    }
}
