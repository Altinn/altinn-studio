#nullable disable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Clients;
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
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Altinn.Platform.Storage.Controllers;

/// <summary>
/// API for managing the data elements of an instance
/// </summary>
[Route("storage/api/v1/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}")]
[ApiController]
public class DataController : StorageControllerBase
{
    private const long RequestSizeLimit = 2000 * 1024 * 1024;

    private static readonly FormOptions _defaultFormOptions = new();

    private readonly IDataRepository _dataRepository;
    private readonly IBlobRepository _blobRepository;
    private readonly IInstanceRepository _instanceRepository;
    private readonly IInstanceMutationRepository _instanceMutationRepository;
    private readonly IApplicationRepository _applicationRepository;
    private readonly IDataService _dataService;
    private readonly IInstanceEventService _instanceEventService;
    private readonly IOnDemandClient _onDemandClient;
    private readonly string _storageBaseAndHost;
    private readonly GeneralSettings _generalSettings;
    private readonly IAuthorization _authorizationService;

    /// <summary>
    /// Initializes a new instance of the <see cref="DataController"/> class
    /// </summary>
    /// <param name="dataRepository">the data repository handler</param>
    /// <param name="blobRepository">the blob repository handler</param>
    /// <param name="instanceRepository">the instance repository</param>
    /// <param name="instanceMutationRepository">the aggregate instance mutation repository.</param>
    /// <param name="applicationRepository">the application repository</param>
    /// <param name="dataService">A data service with data element related business logic.</param>
    /// <param name="instanceEventService">An instance event service with event related business logic.</param>
    /// <param name="generalSettings">the general settings.</param>
    /// <param name="onDemandClient">the ondemand client</param>
    /// <param name="authorizationService">The authorization service</param>
    public DataController(
        IDataRepository dataRepository,
        IBlobRepository blobRepository,
        IInstanceRepository instanceRepository,
        IInstanceMutationRepository instanceMutationRepository,
        IApplicationRepository applicationRepository,
        IDataService dataService,
        IInstanceEventService instanceEventService,
        IOptions<GeneralSettings> generalSettings,
        IOnDemandClient onDemandClient,
        IAuthorization authorizationService
    )
    {
        _dataRepository = dataRepository;
        _blobRepository = blobRepository;
        _instanceRepository = instanceRepository;
        _instanceMutationRepository = instanceMutationRepository;
        _applicationRepository = applicationRepository;
        _dataService = dataService;
        _instanceEventService = instanceEventService;
        _storageBaseAndHost = $"{generalSettings.Value.Hostname}/storage/api/v1/";
        _onDemandClient = onDemandClient;
        _generalSettings = generalSettings.Value;
        _authorizationService = authorizationService;
    }

    /// <summary>
    /// Deletes a specific data element.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that the data element is associated with.</param>
    /// <param name="dataGuid">The id of the data element to delete.</param>
    /// <param name="delay">A boolean to indicate if the delete should be immediate or delayed following Altinn's business logic</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    /// <returns>The metadata of the deleted data element.</returns>
    [Authorize]
    [HttpDelete("data/{dataGuid:guid}")]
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
    [Produces("application/json")]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status403Forbidden,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status503ServiceUnavailable,
        "application/problem+json"
    )]
    public async Task<ActionResult<DataElement>> Delete(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataGuid,
        [FromQuery] bool delay,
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
                AuthorizationActions.Write,
                includeElements: false,
                cancellationToken,
                syncAdapterBypass: true
            );
        if (problem is not null)
        {
            return Problem(problem);
        }

        (DataElementInternal dataElement, ActionResult dataElementError) =
            await GetDataElementAsync(instanceGuid, dataGuid, cancellationToken);
        if (dataElement == null)
        {
            return dataElementError;
        }

        bool appOwnerDeletingElement = User.GetOrg() == instance.Org;

        if (!appOwnerDeletingElement && dataElement.DeleteStatus?.IsHardDeleted == true)
        {
            return NotFound();
        }
        else if (
            delay
            && appOwnerDeletingElement
            && dataElement.DeleteStatus?.IsHardDeleted == true
        )
        {
            return dataElement.ToApiModel();
        }

        (Application application, ActionResult applicationError) = await GetApplicationAsync(
            instance.AppId,
            instance.Org,
            cancellationToken
        );
        if (application == null)
        {
            return applicationError;
        }

        (DataType dataTypeDefinition, ActionResult dataTypeError) = GetDataType(
            application,
            dataElement.DataType
        );
        if (dataTypeDefinition == null)
        {
            return dataTypeError;
        }

        if (
            await dataTypeDefinition.AuthorizeWrite(_authorizationService, instance) is
            { } dataTypeProblem
        )
        {
            return Problem(dataTypeProblem);
        }

        if (dataTypeDefinition.GetTaskBindingConflict(instance, isDelete: true) is { } conflict)
        {
            return Problem(conflict);
        }

        DateTime deletedTime = DateTime.UtcNow;
        dataElement.LastChanged = deletedTime;
        dataElement.LastChangedBy = User.GetUserOrOrgNo();

        if (delay)
        {
            if (dataTypeDefinition.AppLogic?.AutoDeleteOnProcessEnd != true)
            {
                return Problem(
                    detail: $"DataType {dataElement.DataType} does not support delayed deletion",
                    statusCode: StatusCodes.Status400BadRequest
                );
            }

            return await InitiateDelayedDelete(
                instance,
                dataElement,
                preconditions,
                cancellationToken
            );
        }

        try
        {
            ProcessStatusHelper.EnsureExpectedStatus(instance);

            InstanceEvent deletedEvent = _instanceEventService.BuildInstanceEvent(
                InstanceEventType.Deleted,
                instance,
                dataElement
            );
            InstanceMutationCommit mutation = new(
                [],
                [],
                [new InstanceMutationDataElementDelete(dataElement, IgnoreLock: true)],
                instance,
                [],
                preconditions.InstanceVersion,
                preconditions.ProcessStateVersion,
                InstanceEvents: [deletedEvent],
                LastChanged: deletedTime,
                LastChangedBy: dataElement.LastChangedBy
            );

            InstanceMutationApplyResult applyResult = await _instanceMutationRepository.Apply(
                instanceGuid,
                instance.InternalId,
                mutation,
                cancellationToken
            );

            await _dataService.CleanupDeletedDataElementBlobs(
                instance,
                dataElement,
                application.StorageAccountNumber,
                CancellationToken.None
            );

            VersionPreconditionHelper.WriteVersionResponseHeaders(Response, applyResult.Instance);
        }
        catch (StorageVersionMismatchException exception)
        {
            return Problem(VersionPreconditionHelper.VersionMismatch(Response, exception));
        }
        catch (RepositoryException exception) when (exception.StatusCodeSuggestion.HasValue)
        {
            return Problem(InstanceProblems.Repository(exception));
        }

        return Ok(dataElement.ToApiModel());
    }

    /// <summary>
    /// Gets a data file from storage. The content type is the same as the file was stored with.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that the data element is associated with.</param>
    /// <param name="dataGuid">The id of the data element to retrieve.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>The data file as a stream.</returns>
    [Authorize]
    [HttpGet("data/{dataGuid:guid}")]
    [RequestSizeLimit(RequestSizeLimit)]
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
    [Produces("application/json")]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status403Forbidden,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status503ServiceUnavailable,
        "application/problem+json"
    )]
    public async Task<ActionResult> Get(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataGuid,
        CancellationToken cancellationToken
    )
    {
        if (instanceOwnerPartyId == 0)
        {
            return Problem(
                detail: "Missing parameter value: instanceOwnerPartyId can not be empty",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        (InstanceInternal instance, ProblemDetails problem) =
            await _authorizationService.GetAuthorizedInstance(
                instanceOwnerPartyId,
                instanceGuid,
                AuthorizationActions.Read,
                includeElements: false,
                cancellationToken,
                syncAdapterBypass: true
            );
        if (problem is not null)
        {
            return Problem(problem);
        }

        (DataElementInternal dataElement, ActionResult dataElementError) =
            await GetDataElementAsync(instanceGuid, dataGuid, cancellationToken);
        if (dataElement == null)
        {
            return dataElementError;
        }

        (Application application, ActionResult applicationError) = await GetApplicationAsync(
            instance.AppId,
            instance.Org,
            cancellationToken
        );
        if (application == null)
        {
            return applicationError;
        }

        (DataType dataTypeDefinition, ActionResult dataTypeError) = GetDataType(
            application,
            dataElement.DataType
        );
        if (dataTypeDefinition == null)
        {
            return dataTypeError;
        }

        if (
            await dataTypeDefinition.AuthorizeRead(_authorizationService, instance) is
            { } dataTypeProblem
        )
        {
            return Problem(dataTypeProblem);
        }

        bool appOwnerRequestingElement = User.GetOrg() == instance.Org;

        if (dataElement.DeleteStatus?.IsHardDeleted == true && !appOwnerRequestingElement)
        {
            VersionPreconditionHelper.WriteVersionResponseHeaders(Response, instance);
            return NotFound();
        }

        (string expectedBlobVersionId, ActionResult ifMatchError) = TryGetIfMatchBlobVersion();
        if (ifMatchError is not null)
        {
            return ifMatchError;
        }

        if (
            expectedBlobVersionId is not null
            && !string.Equals(
                expectedBlobVersionId,
                dataElement.BlobVersionId,
                StringComparison.Ordinal
            )
        )
        {
            return StatusCode(StatusCodes.Status412PreconditionFailed);
        }

        if (!dataElement.IsRead && !appOwnerRequestingElement)
        {
            try
            {
                await _dataRepository.UpdateReadStatus(
                    instanceGuid,
                    dataGuid,
                    true,
                    cancellationToken
                );
            }
            catch (RepositoryException exception)
                when (exception.StatusCodeSuggestion == HttpStatusCode.NotFound)
            {
                VersionPreconditionHelper.WriteVersionResponseHeaders(Response, instance);
                return Problem(InstanceProblems.DataElementNotFound(dataGuid));
            }
        }

        if (
            (instance.AppId.Contains(@"/a1-") || instance.AppId.Contains(@"/a2-"))
            && _generalSettings.A2UseTtdAsServiceOwner
        )
        {
            instance.Org = "ttd";
        }

        if (dataElement.BlobStoragePath.StartsWith("ondemand"))
        {
            var contentDispositionHeader = new ContentDispositionHeaderValue("inline");
            contentDispositionHeader.SetHttpFileName(dataElement.Filename);
            Response.Headers.Append(
                HeaderNames.ContentDisposition,
                contentDispositionHeader.ToString()
            );

            Stream onDemandStream = await _onDemandClient.GetStreamAsync(
                $"ondemand/{instance.AppId}/{instance.InstanceOwner.PartyId}/{instanceGuid}/{dataGuid}/"
                    + $"{LanguageHelper.GetCurrentUserLanguage(Request)}/{dataElement.BlobStoragePath.Split('/')[1]}"
            );

            VersionPreconditionHelper.WriteVersionResponseHeaders(Response, instance);
            return File(onDemandStream, dataElement.ContentType);
        }

        EnsureExpectedBlobStoragePath(dataElement, instance.AppId, instanceGuid, dataGuid);

        Stream dataStream = await _blobRepository.ReadBlob(
            instance.Org,
            dataElement.BlobStoragePath,
            application.StorageAccountNumber,
            cancellationToken
        );

        if (dataStream == null)
        {
            VersionPreconditionHelper.WriteVersionResponseHeaders(Response, instance);
            return Problem(
                detail: $"Unable to read data element from blob storage for {dataGuid}",
                statusCode: StatusCodes.Status404NotFound
            );
        }

        SetBlobVersionETag(dataElement.BlobVersionId);
        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, instance);

        // Migrated Altinn 2 Websa main forms should be shown inline in the browser
        if (
            instance.AppId.Contains(@"/a2-")
            && dataElement.DataType == "ref-data-as-pdf"
            && dataElement.ContentType == "text/html"
        )
        {
            var contentDispositionHeader = new ContentDispositionHeaderValue("inline");
            contentDispositionHeader.SetHttpFileName(dataElement.Filename);
            Response.Headers.Append(
                HeaderNames.ContentDisposition,
                contentDispositionHeader.ToString()
            );
            return File(dataStream, dataElement.ContentType);
        }

        return File(dataStream, dataElement.ContentType, dataElement.Filename);
    }

    /// <summary>
    /// Gets the content of one blob version of a data element, for the instance's own service owner.
    /// </summary>
    /// <remarks>
    /// The version may be current, superseded, or belong to a deleted element. Detached versions remain readable until
    /// orphan cleanup. Aggregate mutations keep a deleted element's versions; other deletes remove them immediately.
    /// Reading a version requires the same access to its data type as reading the element, using the application's
    /// current metadata.
    /// </remarks>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that the data element is associated with.</param>
    /// <param name="dataGuid">The id of the data element.</param>
    /// <param name="blobVersionId">The blob version to retrieve.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>The content of the blob version.</returns>
    [Authorize]
    [HttpGet("data/{dataGuid:guid}/versions/{blobVersionId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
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
    public async Task<ActionResult> GetBlobVersion(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataGuid,
        string blobVersionId,
        CancellationToken cancellationToken
    )
    {
        (InstanceInternal instance, ActionResult instanceError) = await GetInstanceAsync(
            instanceGuid,
            false,
            cancellationToken
        );
        if (instance is null)
        {
            return instanceError;
        }

        // Only the app owner reads blob versions.
        ProblemDetails problem =
            User.GetOrg() != instance.Org
                ? AuthorizationProblems.Forbidden()
                : await _authorizationService.AuthorizeInstanceRequest(
                    instance,
                    AuthorizationActions.Read,
                    cancellationToken: cancellationToken
                );
        if (problem is not null)
        {
            return Problem(problem);
        }

        DataElementBlobVersion blobVersion = await _dataRepository.ReadBlobVersion(
            instanceGuid,
            dataGuid,
            blobVersionId,
            cancellationToken
        );
        if (blobVersion is null)
        {
            return Problem(
                detail: $"Unable to find blob version {blobVersionId} of data element {dataGuid}.",
                statusCode: StatusCodes.Status404NotFound
            );
        }

        // Versions attached before the data type column existed have none recorded. They are authorized by
        // their element's data type, which is gone once the element is deleted.
        string dataTypeId = blobVersion.DataType;
        if (dataTypeId is null)
        {
            (DataElementInternal dataElement, ActionResult dataElementError) =
                await GetDataElementAsync(instanceGuid, dataGuid, cancellationToken);
            if (dataElement is null)
            {
                return dataElementError;
            }

            dataTypeId = dataElement.DataType;
        }

        (Application application, ActionResult applicationError) = await GetApplicationAsync(
            instance.AppId,
            instance.Org,
            cancellationToken
        );
        if (application is null)
        {
            return applicationError;
        }

        (DataType dataTypeDefinition, ActionResult dataTypeError) = GetDataType(
            application,
            dataTypeId
        );
        if (dataTypeDefinition is null)
        {
            return dataTypeError;
        }

        if (
            await dataTypeDefinition.AuthorizeRead(_authorizationService, instance) is
            { } dataTypeProblem
        )
        {
            return Problem(dataTypeProblem);
        }

        Stream dataStream = await _blobRepository.ReadBlob(
            blobVersion.BlobStorageOrg,
            DataElementHelper.GetVersionedBlobPath(blobVersion.AppId, instanceGuid, blobVersionId),
            blobVersion.StorageAccountNumber,
            cancellationToken
        );
        if (dataStream is null)
        {
            return Problem(
                detail: $"Unable to read blob version {blobVersionId} of data element {dataGuid}.",
                statusCode: StatusCodes.Status404NotFound
            );
        }

        return File(dataStream, "application/octet-stream");
    }

    /// <summary>
    /// Returns a list of data elements of an instance.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that the data element is associated with.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>The list of data elements</returns>
    [Authorize]
    [HttpGet("dataelements")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json"
    )]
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
    public async Task<ActionResult<DataElementList>> GetMany(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        if (instanceOwnerPartyId == 0)
        {
            return Problem(
                detail: "Missing parameter value: instanceOwnerPartyId can not be empty",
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

        bool appOwnerRequestingElement = User.GetOrg() == instance.Org;
        IEnumerable<DataElementInternal> visibleDataElements = appOwnerRequestingElement
            ? instance.Data
            : instance.Data.Where(de => de.DeleteStatus is not { IsHardDeleted: true });

        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, instance);

        return Ok(
            new DataElementList()
            {
                DataElements = [.. visibleDataElements.Select(de => de.ToApiModel())],
            }
        );
    }

    /// <summary>
    /// Create and save the data element. The StreamContent.Headers.ContentDisposition.FileName property shall be used to set the filename on client side
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that the data element is associated with.</param>
    /// <param name="dataType">The data type identifier for the data being uploaded.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="refs">An optional array of data element references.</param>
    /// <param name="generatedFromTask">An optional id of the task the data element was generated from</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    /// <returns>The metadata of the new data element.</returns>
    [Authorize]
    [HttpPost("data")]
    [DisableFormValueModelBinding]
    [RequestSizeLimit(RequestSizeLimit)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status409Conflict,
        "application/problem+json"
    )]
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
    public async Task<ActionResult<DataElement>> CreateAndUploadData(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromQuery] string dataType,
        CancellationToken cancellationToken,
        [FromQuery(Name = "refs")] List<Guid> refs = null,
        [FromQuery(Name = "generatedFromTask")] string generatedFromTask = null,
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

        if (instanceOwnerPartyId == 0 || string.IsNullOrEmpty(dataType) || Request.Body == null)
        {
            return Problem(
                detail: "Missing parameter values: instanceId, elementType or attached file content cannot be null",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        (InstanceInternal instance, ProblemDetails problem) =
            await _authorizationService.GetAuthorizedInstance(
                instanceOwnerPartyId,
                instanceGuid,
                AuthorizationActions.Write,
                includeElements: false,
                cancellationToken,
                syncAdapterBypass: true
            );
        if (problem is not null)
        {
            return Problem(problem);
        }

        (Application application, ActionResult applicationError) = await GetApplicationAsync(
            instance.AppId,
            instance.Org,
            cancellationToken
        );
        if (application == null)
        {
            return applicationError;
        }

        (DataType dataTypeDefinition, ActionResult dataTypeError) = GetDataType(
            application,
            dataType
        );
        if (dataTypeDefinition == null)
        {
            return dataTypeError;
        }

        if (
            await dataTypeDefinition.AuthorizeWrite(_authorizationService, instance) is
            { } dataTypeProblem
        )
        {
            return Problem(dataTypeProblem);
        }

        if (dataTypeDefinition.GetTaskBindingConflict(instance, isDelete: false) is { } conflict)
        {
            return Problem(conflict);
        }

        DateTime creationTime = DateTime.UtcNow;
        (Stream stream, string contentType, string contentFileName, _) =
            await DataElementHelper.GetStream(
                Request,
                _defaultFormOptions.MultipartBoundaryLengthLimit
            );

        if (stream is null)
        {
            return Problem(
                detail: "No data attachments found",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        Guid dataGuid = Guid.NewGuid();
        string user = User.GetUserOrOrgNo();
        DataElementCreateOptions createOptions = new()
        {
            DataElementId = dataGuid,
            DataType = dataType,
            ContentType = contentType,
            Filename = HttpUtility.UrlDecode(contentFileName),
            Refs = refs,
            GeneratedFromTask = generatedFromTask,
            Created = creationTime,
            CreatedBy = user,
            FileScanResult = dataTypeDefinition.EnableFileScan
                ? FileScanResult.Pending
                : FileScanResult.NotApplicable,
            IsRead = User.GetOrg() != instance.Org,
        };

        DataElementInternal dataElement;
        DateTimeOffset blobTimestamp;
        StorageVersions versions;
        try
        {
            DataUploadResult uploadResult = await _dataService.UploadDataAndCreateDataElement(
                instance,
                stream,
                createOptions,
                instance.InternalId,
                application.StorageAccountNumber,
                preconditions.InstanceVersion,
                preconditions.ProcessStateVersion,
                cancellationToken
            );

            dataElement = uploadResult.DataElement;
            blobTimestamp = uploadResult.BlobTimestamp;
            versions = uploadResult.Versions;
        }
        catch (InvalidDataException exception)
        {
            return Problem(detail: exception.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (StorageVersionMismatchException exception)
        {
            return Problem(VersionPreconditionHelper.VersionMismatch(Response, exception));
        }
        catch (RepositoryException exception) when (exception.StatusCodeSuggestion.HasValue)
        {
            return Problem(InstanceProblems.Repository(exception));
        }

        await _dataService.StartFileScan(
            instance,
            dataTypeDefinition,
            dataElement,
            blobTimestamp,
            application.StorageAccountNumber,
            CancellationToken.None
        );

        await _instanceEventService.DispatchEvent(InstanceEventType.Created, instance, dataElement);

        DataElement responseDataElement = dataElement.ToApiModel();
        responseDataElement.SetPlatformSelfLinks(
            _storageBaseAndHost,
            int.Parse(instance.InstanceOwner.PartyId)
        );
        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, versions);
        return Created(responseDataElement.SelfLinks.Platform, responseDataElement);
    }

    /// <summary>
    /// Replaces an existing data element with the attached file. The StreamContent.Headers.ContentDisposition.FileName property shall be used to set the filename on client side
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that the data element is associated with.</param>
    /// <param name="dataGuid">The id of the data element to replace.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="refs">An optional array of data element references.</param>
    /// <param name="generatedFromTask">An optional id of the task the data element was generated from</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    /// <returns>The metadata of the updated data element.</returns>
    [Authorize]
    [HttpPut("data/{dataGuid}")]
    [DisableFormValueModelBinding]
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
        StatusCodes.Status422UnprocessableEntity,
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
    public async Task<ActionResult<DataElement>> OverwriteData(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataGuid,
        CancellationToken cancellationToken,
        [FromQuery(Name = "refs")] List<Guid> refs = null,
        [FromQuery(Name = "generatedFromTask")] string generatedFromTask = null,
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

        if (instanceOwnerPartyId == 0 || Request.Body == null)
        {
            return Problem(
                detail: "Missing parameter values: instanceId, datafile or attached file content cannot be empty",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        (InstanceInternal instance, ProblemDetails problem) =
            await _authorizationService.GetAuthorizedInstance(
                instanceOwnerPartyId,
                instanceGuid,
                AuthorizationActions.Write,
                includeElements: false,
                cancellationToken,
                syncAdapterBypass: true
            );
        if (problem is not null)
        {
            return Problem(problem);
        }

        (Application application, ActionResult applicationError) = await GetApplicationAsync(
            instance.AppId,
            instance.Org,
            cancellationToken
        );
        if (application == null)
        {
            return applicationError;
        }

        (DataElementInternal dataElement, ActionResult dataElementError) =
            await GetDataElementAsync(instanceGuid, dataGuid, cancellationToken);
        if (dataElement == null)
        {
            return dataElementError;
        }

        (DataType dataTypeDefinition, ActionResult dataTypeError) = GetDataType(
            application,
            dataElement.DataType
        );
        if (dataTypeDefinition == null)
        {
            return dataTypeError;
        }

        if (
            await dataTypeDefinition.AuthorizeWrite(_authorizationService, instance) is
            { } dataTypeProblem
        )
        {
            return Problem(dataTypeProblem);
        }

        if (dataTypeDefinition.GetTaskBindingConflict(instance, isDelete: false) is { } conflict)
        {
            return Problem(conflict);
        }

        bool taskBound = dataTypeDefinition.IsTaskBound();
        if (dataElement.Locked && !taskBound)
        {
            return Problem(InstanceProblems.DataElementLocked(dataGuid));
        }

        if (
            preconditions.ProcessStateVersion is not null
            && preconditions.ProcessStateVersion != instance.Versions.ProcessStateVersion
        )
        {
            return Problem(
                VersionPreconditionHelper.VersionMismatch(
                    Response,
                    new ProcessStateVersionMismatchException(
                        instance.Versions.InstanceVersion,
                        instance.Versions.ProcessStateVersion
                    )
                )
            );
        }

        EnsureExpectedBlobStoragePath(dataElement, instance.AppId, instanceGuid, dataGuid);

        (string expectedCurrentBlobVersion, ActionResult ifMatchError) = TryGetIfMatchBlobVersion();
        if (ifMatchError is not null)
        {
            return ifMatchError;
        }

        (Stream stream, string contentType, string contentFileName, _) =
            await DataElementHelper.GetStream(
                Request,
                _defaultFormOptions.MultipartBoundaryLengthLimit
            );

        if (stream is null)
        {
            return Problem(
                detail: "No data found in request body",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        List<Reference> references = null;
        if (!string.IsNullOrEmpty(generatedFromTask))
        {
            references =
            [
                new()
                {
                    Relation = RelationType.GeneratedFrom,
                    Value = generatedFromTask,
                    ValueType = ReferenceType.Task,
                },
            ];
        }

        DateTime changedTime = DateTime.UtcNow;

        string blobVersionId = await _dataRepository.CreateBlobVersionId(
            instanceGuid,
            dataGuid,
            instance.AppId,
            instance.Org,
            application.StorageAccountNumber,
            cancellationToken
        );
        string versionedBlobStoragePath = DataElementHelper.GetVersionedBlobPath(
            instance.AppId,
            instanceGuid,
            blobVersionId
        );

        long blobSize;
        DateTimeOffset blobTimestamp;
        try
        {
            (blobSize, blobTimestamp) = await _blobRepository.WriteBlob(
                instance.Org,
                stream,
                versionedBlobStoragePath,
                application.StorageAccountNumber
            );

            if (blobSize == 0)
            {
                await DataService.DeleteAllocatedBlobVersion(
                    _blobRepository,
                    _dataRepository,
                    instance.Org,
                    dataGuid,
                    versionedBlobStoragePath,
                    blobVersionId,
                    application.StorageAccountNumber
                );
                return Problem(InstanceProblems.EmptyFile());
            }
        }
        catch
        {
            await DataService.DeleteAllocatedBlobVersion(
                _blobRepository,
                _dataRepository,
                instance.Org,
                dataGuid,
                versionedBlobStoragePath,
                blobVersionId,
                application.StorageAccountNumber
            );
            throw;
        }

        var updatedProperties = new Dictionary<string, object>()
        {
            { "/contentType", contentType },
            { "/filename", HttpUtility.UrlDecode(contentFileName) },
            { "/lastChangedBy", User.GetUserOrOrgNo() },
            { "/lastChanged", changedTime },
            { "/refs", refs },
            { "/references", references },
            { "/size", blobSize },
            { "/blobStoragePath", versionedBlobStoragePath },
            { "/currentBlobVersion", blobVersionId },
        };

        if (User.GetOrg() == instance.Org)
        {
            updatedProperties.Add("/isRead", false);
        }

        FileScanResult scanResult = dataTypeDefinition.EnableFileScan
            ? FileScanResult.Pending
            : FileScanResult.NotApplicable;

        updatedProperties.Add("/fileScanResult", scanResult);

        DataElementWriteResult updatedElementResult;
        try
        {
            updatedElementResult = await _dataRepository.Update(
                instanceGuid,
                dataGuid,
                updatedProperties,
                new DataElementUpdateContext
                {
                    IgnoreLock = taskBound,
                    ExpectedCurrentBlobVersion = expectedCurrentBlobVersion,
                    ExpectedInstanceVersion = preconditions.InstanceVersion,
                    ExpectedProcessStateVersion = taskBound
                        ? instance.Versions.ProcessStateVersion
                        : preconditions.ProcessStateVersion,
                },
                cancellationToken
            );
        }
        catch (StorageVersionMismatchException exception)
        {
            await DataService.DeleteAllocatedBlobVersion(
                _blobRepository,
                _dataRepository,
                instance.Org,
                dataGuid,
                versionedBlobStoragePath,
                blobVersionId,
                application.StorageAccountNumber
            );
            return Problem(VersionPreconditionHelper.VersionMismatch(Response, exception));
        }
        catch (DataElementBlobVersionMismatchException exception)
        {
            await DataService.DeleteAllocatedBlobVersion(
                _blobRepository,
                _dataRepository,
                instance.Org,
                dataGuid,
                versionedBlobStoragePath,
                blobVersionId,
                application.StorageAccountNumber
            );
            return Problem(InstanceProblems.DataElementBlobVersionMismatch(exception));
        }
        catch (RepositoryException exception)
            when (exception.StatusCodeSuggestion == HttpStatusCode.Conflict)
        {
            await DataService.DeleteAllocatedBlobVersion(
                _blobRepository,
                _dataRepository,
                instance.Org,
                dataGuid,
                versionedBlobStoragePath,
                blobVersionId,
                application.StorageAccountNumber
            );
            return Problem(InstanceProblems.Repository(exception));
        }
        catch (RepositoryException exception)
            when (exception.StatusCodeSuggestion == HttpStatusCode.NotFound)
        {
            await DataService.DeleteAllocatedBlobVersion(
                _blobRepository,
                _dataRepository,
                instance.Org,
                dataGuid,
                versionedBlobStoragePath,
                blobVersionId,
                application.StorageAccountNumber
            );
            return Problem(InstanceProblems.Repository(exception));
        }

        DataElementInternal updatedElement = updatedElementResult.DataElement;
        DataElement responseDataElement = updatedElement.ToApiModel();
        responseDataElement.SetPlatformSelfLinks(
            _storageBaseAndHost,
            int.Parse(instance.InstanceOwner.PartyId)
        );

        await _dataService.StartFileScan(
            instance,
            dataTypeDefinition,
            updatedElement,
            blobTimestamp,
            application.StorageAccountNumber,
            CancellationToken.None
        );

        await _instanceEventService.DispatchEvent(
            InstanceEventType.Saved,
            instance,
            updatedElement
        );

        SetBlobVersionETag(blobVersionId);
        VersionPreconditionHelper.WriteVersionResponseHeaders(
            Response,
            updatedElementResult.Versions
        );

        return Ok(responseDataElement);
    }

    /// <summary>
    /// Replaces the existing metadata for a data element with the new data element.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that the data element is associated with.</param>
    /// <param name="dataGuid">The id of the data element to update.</param>
    /// <param name="dataElement">The new metadata for the data element.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    /// <returns>The updated data element.</returns>
    [Authorize]
    [HttpPut("dataelements/{dataGuid}")]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json"
    )]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status409Conflict,
        "application/problem+json"
    )]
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
    public async Task<ActionResult<DataElement>> Update(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataGuid,
        [FromBody] DataElement dataElement,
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

        if (
            !instanceGuid.ToString().Equals(dataElement.InstanceGuid)
            || !dataGuid.ToString().Equals(dataElement.Id)
        )
        {
            return Problem(
                detail: "Mismatch between path and dataElement content",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        (InstanceInternal instance, ProblemDetails problem) =
            await _authorizationService.GetAuthorizedInstance(
                instanceOwnerPartyId,
                instanceGuid,
                AuthorizationActions.Write,
                includeElements: false,
                cancellationToken,
                syncAdapterBypass: true
            );
        if (problem is not null)
        {
            return Problem(problem);
        }

        (DataElementInternal storedDataElement, ActionResult dataElementError) =
            await GetDataElementAsync(instanceGuid, dataGuid, cancellationToken);
        if (storedDataElement == null)
        {
            return dataElementError;
        }

        if (dataElement.DataType != storedDataElement.DataType)
        {
            return Problem(
                detail: "You can't change dataElement.DataType in an update request",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        (Application application, ActionResult applicationError) = await GetApplicationAsync(
            instance.AppId,
            instance.Org,
            cancellationToken
        );
        if (application == null)
        {
            return applicationError;
        }

        (DataType dataTypeDefinition, ActionResult dataTypeError) = GetDataType(
            application,
            storedDataElement.DataType
        );
        if (dataTypeDefinition is null)
        {
            return dataTypeError;
        }

        if (
            await dataTypeDefinition.AuthorizeWrite(_authorizationService, instance) is
            { } dataTypeProblem
        )
        {
            return Problem(dataTypeProblem);
        }

        if (dataTypeDefinition.GetTaskBindingConflict(instance, isDelete: false) is { } conflict)
        {
            return Problem(conflict);
        }

        Dictionary<string, object> propertyList = new()
        {
            { "/locked", dataElement.Locked },
            { "/refs", dataElement.Refs },
            { "/references", dataElement.References },
            { "/tags", dataElement.Tags },
            { "/userDefinedMetadata", dataElement.UserDefinedMetadata },
            { "/metadata", dataElement.Metadata },
            { "/deleteStatus", dataElement.DeleteStatus },
            { "/lastChanged", dataElement.LastChanged },
            { "/lastChangedBy", dataElement.LastChangedBy },
        };

        DataElementWriteResult updatedDataElementResult;
        try
        {
            updatedDataElementResult = await _dataRepository.Update(
                instanceGuid,
                dataGuid,
                propertyList,
                new DataElementUpdateContext
                {
                    IgnoreLock = true,
                    ExpectedInstanceVersion = preconditions.InstanceVersion,
                    ExpectedProcessStateVersion = preconditions.ProcessStateVersion,
                },
                cancellationToken
            );
        }
        catch (StorageVersionMismatchException exception)
        {
            return Problem(VersionPreconditionHelper.VersionMismatch(Response, exception));
        }
        catch (RepositoryException exception) when (exception.StatusCodeSuggestion.HasValue)
        {
            return Problem(InstanceProblems.Repository(exception));
        }

        VersionPreconditionHelper.WriteVersionResponseHeaders(
            Response,
            updatedDataElementResult.Versions
        );
        return Ok(updatedDataElementResult.DataElement.ToApiModel());
    }

    /// <summary>
    /// Sets the file scan result of a data element. Only the file scanner can call this endpoint.
    /// </summary>
    /// <param name="instanceGuid">The id of the instance that the data element is associated with.</param>
    /// <param name="dataGuid">The id of the data element to update.</param>
    /// <param name="fileScanStatus">The file scan result for the data element.</param>
    /// <returns>
    /// The outcome. Storage does not set the result when the data element does not exist, or when
    /// <see cref="FileScanStatus.BlobVersionId"/> is not the current blob version of the data element.
    /// </returns>
    [Authorize(Policy = AuthzConstants.POLICY_PLATFORM_FILE_SCAN)]
    [HttpPut("dataelements/{dataGuid}/filescanstatus")]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json"
    )]
    [Produces("application/json")]
    [ApiExplorerSettings(IgnoreApi = true)]
    public async Task<ActionResult<FileScanStatusResponse>> SetFileScanStatus(
        Guid instanceGuid,
        Guid dataGuid,
        [FromBody] FileScanStatus fileScanStatus
    )
    {
        FileScanStatusUpdateResult result;
        try
        {
            result = await _dataRepository.UpdateFileScanStatus(
                instanceGuid,
                dataGuid,
                fileScanStatus
            );
        }
        catch (RepositoryException exception)
            when (exception.StatusCodeSuggestion == HttpStatusCode.BadRequest)
        {
            return Problem(InstanceProblems.Repository(exception));
        }

        if (result.WriteResult is not null)
        {
            VersionPreconditionHelper.WriteVersionResponseHeaders(
                Response,
                result.WriteResult.Versions
            );
        }

        return Ok(new FileScanStatusResponse(result.Outcome));
    }

    /// <summary>
    /// Checks if the data element exists in the database.
    /// </summary>
    /// <param name="dataGuid">The id of the data element.</param>
    /// <param name="cancellationToken">CancellationToken.</param>
    /// <returns>True if the data element exists, false otherwise</returns>
    /// <remarks>
    /// Obsolete: only file scanners from before Altinn/altinn-file-scan#466 call this; newer ones learn that a data
    /// element is gone from <see cref="GetFileScanTarget"/>. Keep it until that version runs in every environment, so that
    /// Storage can be released before the scanner.
    /// </remarks>
    [Authorize(Policy = AuthzConstants.POLICY_PLATFORM_FILE_SCAN)]
    [HttpGet("dataelementexists/{dataGuid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Produces("application/json")]
    [ApiExplorerSettings(IgnoreApi = true)]
    public async Task<ActionResult<bool>> DataElementExists(
        Guid dataGuid,
        CancellationToken cancellationToken
    )
    {
        bool result = await _dataRepository.Exists(dataGuid, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Gets the scan state of a blob version, with a URL to read the blob when the scan is pending. Only the file
    /// scanner can call this endpoint.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The scan is pending only for the current blob version of the data element, when its file scan result is
    /// <see cref="FileScanResult.Pending"/>. The scanner can set a result only for that version.
    /// </para>
    /// <para>
    /// The URL gives read access to that one blob. It stops working after
    /// <see cref="GeneralSettings.FileScanReadUrlLifetimeSeconds"/>.
    /// </para>
    /// <para>
    /// Each scan state has status code <c>200</c>. The scanner retries when it gets a different status code.
    /// </para>
    /// <para>
    /// A data element with a pending delete (<see cref="DeleteStatus.IsHardDeleted"/>) is still scanned. The
    /// service owner can download it until the delete is done.
    /// </para>
    /// </remarks>
    /// <param name="instanceGuid">The id of the instance that the data element is associated with.</param>
    /// <param name="dataGuid">The id of the data element.</param>
    /// <param name="blobVersionId">The blob version the scan request is for.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>The scan state of the blob version, with the read URL when the scan is pending.</returns>
    [Authorize(Policy = AuthzConstants.POLICY_PLATFORM_FILE_SCAN)]
    [HttpGet("dataelements/{dataGuid:guid}/blobversions/{blobVersionId}/filescan")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(
        StatusCodes.Status404NotFound,
        "application/problem+json"
    )]
    [Produces("application/json")]
    [ApiExplorerSettings(IgnoreApi = true)]
    public async Task<ActionResult<FileScanTarget>> GetFileScanTarget(
        Guid instanceGuid,
        Guid dataGuid,
        string blobVersionId,
        CancellationToken cancellationToken
    )
    {
        DataElementInternal dataElement = await _dataRepository.Read(
            instanceGuid,
            dataGuid,
            cancellationToken
        );
        if (dataElement is null)
        {
            return Ok(new FileScanTarget(FileScanTargetStatus.Deleted));
        }

        if (!string.Equals(dataElement.BlobVersionId, blobVersionId, StringComparison.Ordinal))
        {
            return Ok(new FileScanTarget(FileScanTargetStatus.Superseded));
        }

        if (dataElement.FileScanResult != FileScanResult.Pending)
        {
            return Ok(new FileScanTarget(FileScanTargetStatus.NotPending));
        }

        DataElementBlobVersion blobVersion = await _dataRepository.ReadBlobVersion(
            instanceGuid,
            dataGuid,
            blobVersionId,
            cancellationToken
        );
        if (blobVersion is null)
        {
            return Problem(
                $"Blob version {blobVersionId} is the current version of data element {dataGuid}, but has no version row.",
                statusCode: StatusCodes.Status500InternalServerError
            );
        }

        (Uri url, DateTimeOffset expiresAt) = await _blobRepository.GetReadUrl(
            blobVersion.BlobStorageOrg,
            DataElementHelper.GetVersionedBlobPath(blobVersion.AppId, instanceGuid, blobVersionId),
            blobVersion.StorageAccountNumber,
            TimeSpan.FromSeconds(_generalSettings.FileScanReadUrlLifetimeSeconds),
            cancellationToken
        );

        return Ok(new FileScanTarget(FileScanTargetStatus.Pending, url, expiresAt));
    }

    private async Task<(Application Application, ActionResult ErrorMessage)> GetApplicationAsync(
        string appId,
        string org,
        CancellationToken cancellationToken = default
    )
    {
        Application application = await _applicationRepository.FindOne(
            appId,
            org,
            cancellationToken
        );

        return application is null
            ? (null, Problem(InstanceProblems.ApplicationNotFound(appId)))
            : (application, null);
    }

    private async Task<(InstanceInternal Instance, ActionResult ErrorMessage)> GetInstanceAsync(
        Guid instanceGuid,
        bool includeDataelements,
        CancellationToken cancellationToken
    )
    {
        InstanceInternal instance = await _instanceRepository.GetOne(
            instanceGuid,
            includeDataelements,
            cancellationToken
        );

        return instance is null
            ? (
                null,
                Problem(
                    InstanceProblems.InstanceNotFound(
                        $"Unable to find any instance with id: {instanceGuid}."
                    )
                )
            )
            : (instance, null);
    }

    private async Task<(
        DataElementInternal DataElement,
        ActionResult ErrorMessage
    )> GetDataElementAsync(
        Guid instanceGuid,
        Guid dataGuid,
        CancellationToken cancellationToken = default
    )
    {
        DataElementInternal dataElement = await _dataRepository.Read(
            instanceGuid,
            dataGuid,
            cancellationToken
        );

        return dataElement is null
            ? (null, Problem(InstanceProblems.DataElementNotFound(dataGuid)))
            : (dataElement, null);
    }

    private async Task<ActionResult<DataElement>> InitiateDelayedDelete(
        InstanceInternal instance,
        DataElementInternal dataElement,
        VersionPreconditions preconditions,
        CancellationToken cancellationToken
    )
    {
        DateTime deletedTime = dataElement.LastChanged.Value;
        DeleteStatus deleteStatus = new() { IsHardDeleted = true, HardDeleted = deletedTime };

        InstanceMutationApplyResult applyResult;
        try
        {
            ProcessStatusHelper.EnsureExpectedStatus(instance);

            InstanceEvent deletedEvent = _instanceEventService.BuildInstanceEvent(
                InstanceEventType.Deleted,
                instance,
                dataElement
            );
            InstanceMutationCommit mutation = new(
                [],
                [
                    new InstanceMutationDataElementUpdate(
                        dataElement.Id,
                        new Dictionary<string, object> { ["/deleteStatus"] = deleteStatus },
                        null,
                        IgnoreLock: true
                    ),
                ],
                [],
                instance,
                [],
                preconditions.InstanceVersion,
                preconditions.ProcessStateVersion,
                InstanceEvents: [deletedEvent],
                LastChanged: deletedTime,
                LastChangedBy: dataElement.LastChangedBy
            );

            applyResult = await _instanceMutationRepository.Apply(
                instance.Id,
                instance.InternalId,
                mutation,
                cancellationToken
            );
        }
        catch (StorageVersionMismatchException exception)
        {
            return Problem(VersionPreconditionHelper.VersionMismatch(Response, exception));
        }
        catch (RepositoryException exception) when (exception.StatusCodeSuggestion.HasValue)
        {
            return Problem(InstanceProblems.Repository(exception));
        }

        InstanceInternal updatedInstance = applyResult.Instance;
        DataElementInternal updatedDataElement = updatedInstance.Data?.FirstOrDefault(element =>
            element.Id == dataElement.Id
        )
            ?? throw new InvalidOperationException(
                "Delayed-delete apply result did not include the updated data element."
            );
        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, updatedInstance);
        return Ok(updatedDataElement.ToApiModel());
    }

    private (DataType DataType, ActionResult ErrorMessage) GetDataType(
        Application application,
        string dataTypeId
    )
    {
        DataType dataTypeDefinition = application.DataTypes.FirstOrDefault(e => e.Id == dataTypeId);

        return dataTypeDefinition is null
            ? (null, Problem(InstanceProblems.DataTypeNotDeclared()))
            : (dataTypeDefinition, null);
    }

    private static void EnsureExpectedBlobStoragePath(
        DataElementInternal dataElement,
        string appId,
        Guid instanceGuid,
        Guid dataGuid
    )
    {
        if (!HasExpectedBlobStoragePath(dataElement, appId, instanceGuid, dataGuid))
        {
            throw new InvalidOperationException(
                $"Blob storage path of data element {dataGuid} was unexpected for instance {instanceGuid}."
            );
        }
    }

    private static bool HasExpectedBlobStoragePath(
        DataElementInternal dataElement,
        string appId,
        Guid instanceGuid,
        Guid dataGuid
    )
    {
        string blobStoragePath = dataElement.BlobStoragePath;
        if (string.IsNullOrEmpty(blobStoragePath))
        {
            return false;
        }

        string legacyBlobStoragePath = DataElementHelper.DataFileName(
            appId,
            instanceGuid,
            dataGuid
        );
        if (string.Equals(blobStoragePath, legacyBlobStoragePath, StringComparison.Ordinal))
        {
            return true;
        }

        string blobVersionId = dataElement.BlobVersionId;
        if (string.IsNullOrEmpty(blobVersionId))
        {
            return false;
        }

        string versionedBlobStoragePath = DataElementHelper.GetVersionedBlobPath(
            appId,
            instanceGuid,
            blobVersionId
        );
        return string.Equals(blobStoragePath, versionedBlobStoragePath, StringComparison.Ordinal);
    }

    private (string BlobVersionId, ActionResult Error) TryGetIfMatchBlobVersion()
    {
        if (!Request.Headers.TryGetValue(HeaderNames.IfMatch, out StringValues ifMatchHeader))
        {
            return (null, null);
        }

        if (
            !EntityTagHeaderValue.TryParseList(
                [.. ifMatchHeader],
                out IList<EntityTagHeaderValue> ifMatch
            )
            || ifMatch.Count != 1
            || ifMatch[0].IsWeak
            || ifMatch[0].Equals(EntityTagHeaderValue.Any)
        )
        {
            return (
                null,
                Problem(
                    detail: "If-Match must contain exactly one strong ETag.",
                    statusCode: StatusCodes.Status400BadRequest
                )
            );
        }

        if (!BlobVersionId.TryParseETag(ifMatch[0].Tag.Value, out string blobVersionId))
        {
            return (
                null,
                Problem(
                    detail: "If-Match ETag value must be a blob version id.",
                    statusCode: StatusCodes.Status400BadRequest
                )
            );
        }

        return (blobVersionId, null);
    }

    private void SetBlobVersionETag(string blobVersionId)
    {
        string etag = BlobVersionId.ToETag(blobVersionId);
        if (etag is null)
        {
            return;
        }

        Response.Headers[HeaderNames.ETag] = etag;
    }
}
