#nullable disable

using System.Globalization;
using System.Net;
using System.Text;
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
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Newtonsoft.Json;

namespace Altinn.Platform.Storage.Controllers;

[Route("storage/api/v1/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}/mutations")]
[ApiController]
public class InstanceMutationsController(
    IDataRepository dataRepository,
    IBlobRepository blobRepository,
    IInstanceRepository instanceRepository,
    IInstanceMutationRepository instanceMutationRepository,
    IApplicationRepository applicationRepository,
    IDataService dataService,
    IInstanceEventService instanceEventService,
    IOptions<GeneralSettings> generalSettings,
    IAuthorization authorizationService,
    IAuthorizationService policyAuthorizationService,
    IProcessAuthorizer processAuthorizer,
    ISigningService signingService
) : ControllerBase
{
    private const long RequestSizeLimit = 2000 * 1024 * 1024;
    private const long MaxMutationJsonSize = 1024 * 1024 * 4;
    private static readonly TimeSpan _preparedMutationLifetime = TimeSpan.FromMinutes(2);

    private static readonly FormOptions _defaultFormOptions = new();

    private readonly IDataRepository _dataRepository = dataRepository;
    private readonly IBlobRepository _blobRepository = blobRepository;
    private readonly IInstanceRepository _instanceRepository = instanceRepository;
    private readonly IInstanceMutationRepository _instanceMutationRepository =
        instanceMutationRepository;
    private readonly IApplicationRepository _applicationRepository = applicationRepository;
    private readonly IDataService _dataService = dataService;
    private readonly IInstanceEventService _instanceEventService = instanceEventService;
    private readonly IAuthorization _authorizationService = authorizationService;
    private readonly IAuthorizationService _policyAuthorizationService = policyAuthorizationService;
    private readonly IProcessAuthorizer _processAuthorizer = processAuthorizer;
    private readonly ISigningService _signingService = signingService;
    private readonly string _storageBaseAndHost =
        $"{generalSettings.Value.Hostname}/storage/api/v1/";

    /// <summary>
    /// Commits a batch of mutations for a single instance.
    /// </summary>
    /// <remarks>
    /// Idempotent replay is admitted after the request body is parsed and the current instance is
    /// read, but before delete authorization and current-state data element validation. Replayed
    /// responses use the instance snapshot returned by LocalTest's mutation repository. A version
    /// precondition that differs from the instance's versions is answered with 412 next, before
    /// delete, confirmation, sign, process and data-type authorization.
    /// Delete-instance mutations check instance existence before delete authorization, so a missing
    /// instance returns 404 before a possible delete-policy 403. A complete confirmation is subject
    /// to the <c>InstanceComplete</c> policy and is recorded for the calling organization only; an
    /// organization that already has a confirmation keeps the one it has, and the remaining
    /// operations commit either way. A mutation that sets the process state cannot also create,
    /// update, or delete data elements (400), so every data element write is made in the current task.
    /// A sign can only come from the app that owns the instance (403). It needs
    /// <c>If-Instance-Version-Match</c> and a <c>signedBy</c> user, and cannot be combined with
    /// <c>processState.state</c> or <c>deleteInstance</c> (400). Every element it lists must exist once
    /// the mutation is applied (400), and is hashed as the mutation leaves it. The sign document is
    /// stored as the sign endpoint stores it, in place of the signee's earlier one, and its data type
    /// is checked as a create's. <c>createdDataElementIds</c> does not list the sign document.
    /// </remarks>
    [Authorize(Policy = AuthzConstants.POLICY_INSTANCE_WRITE)]
    [HttpPost]
    [DisableFormValueModelBinding]
    [RequestSizeLimit(RequestSizeLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = RequestSizeLimit)]
    [Produces("application/json")]
    public async Task<ActionResult<InstanceMutationResponse>> CommitMutation(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        (VersionPreconditions preconditions, ActionResult preconditionError) =
            VersionPreconditionHelper.TryParse(Request);
        if (preconditionError is not null)
        {
            return preconditionError;
        }

        (string idempotencyKey, ActionResult idempotencyKeyError) = TryReadMutationIdempotencyKey(
            preconditions
        );
        if (idempotencyKeyError is not null)
        {
            return idempotencyKeyError;
        }

        if (User.GetUserOrOrgNo() is null)
        {
            return Forbid();
        }

        (
            InstanceMutationRequestWithCommitPrepared mutationRequest,
            Dictionary<string, MutationContentPart> contentParts,
            ActionResult requestError
        ) = await ReadMutationRequest<InstanceMutationRequestWithCommitPrepared>(
            MissingMemberHandling.Ignore,
            cancellationToken
        );
        if (requestError is not null)
        {
            return requestError;
        }

        if (!HasMutationOperations(mutationRequest))
        {
            return BadRequest("The mutation request must contain at least one operation.");
        }

        ActionResult deleteInstanceRequestError = ValidateDeleteInstanceRequest(
            mutationRequest,
            preconditions,
            idempotencyKey
        );
        if (deleteInstanceRequestError is not null)
        {
            return deleteInstanceRequestError;
        }

        ActionResult processStateRequestError = ValidateProcessStateRequest(mutationRequest);
        if (processStateRequestError is not null)
        {
            return processStateRequestError;
        }

        ActionResult commitPreparedRequestError = ValidateCommitPreparedRequest(mutationRequest);
        if (commitPreparedRequestError is not null)
        {
            return commitPreparedRequestError;
        }

        ActionResult instanceEventError = ValidateMutationInstanceEvents(
            mutationRequest,
            instanceOwnerPartyId,
            instanceGuid
        );
        if (instanceEventError is not null)
        {
            return instanceEventError;
        }

        // Storage reads the versions with the instance. Here they are two reads, and the versions come
        // first so that they are never newer than the instance the checks use: a transition after this
        // read stops the write.
        InstanceVersionResult snapshotVersions = await _instanceRepository.ReadVersions(
            instanceGuid,
            cancellationToken
        );

        (Instance instance, long instanceInternalId) = await _instanceRepository.GetOne(
            instanceGuid,
            true,
            cancellationToken
        );
        if (instance is null)
        {
            return NotFound(
                $"Unable to find any instance with id: {instanceOwnerPartyId}/{instanceGuid}."
            );
        }

        if (
            !string.IsNullOrWhiteSpace(idempotencyKey)
            && preconditions.InstanceVersion is { } expectedInstanceVersion
            && expectedInstanceVersion != snapshotVersions.InstanceVersion
        )
        {
            try
            {
                InstanceMutationApplyResult replayAdmission =
                    await _instanceMutationRepository.TryReplayAdmission(
                        instanceGuid,
                        expectedInstanceVersion,
                        snapshotVersions.InstanceVersion,
                        snapshotVersions.ProcessStateVersion,
                        idempotencyKey,
                        cancellationToken
                    );
                return BuildMutationResponse(replayAdmission);
            }
            catch (StorageVersionMismatchException exception)
            {
                return VersionPreconditionHelper.VersionMismatch(Response, exception);
            }
            catch (RepositoryException exception) when (exception.StatusCodeSuggestion.HasValue)
            {
                return StatusCode((int)exception.StatusCodeSuggestion.Value, exception.Message);
            }
        }

        if (
            preconditions.InstanceVersion is not null
            && preconditions.InstanceVersion != snapshotVersions.InstanceVersion
        )
        {
            return VersionPreconditionHelper.VersionMismatch(
                Response,
                new InstanceVersionMismatchException(
                    snapshotVersions.InstanceVersion,
                    snapshotVersions.ProcessStateVersion
                )
            );
        }

        if (
            preconditions.ProcessStateVersion is not null
            && preconditions.ProcessStateVersion != snapshotVersions.ProcessStateVersion
        )
        {
            return VersionPreconditionHelper.VersionMismatch(
                Response,
                new ProcessStateVersionMismatchException(
                    snapshotVersions.InstanceVersion,
                    snapshotVersions.ProcessStateVersion
                )
            );
        }

        ActionResult deleteInstanceAuthorizationError = await AuthorizeDeleteInstanceMutation(
            mutationRequest
        );
        if (deleteInstanceAuthorizationError is not null)
        {
            return deleteInstanceAuthorizationError;
        }

        ActionResult completeConfirmationAuthorizationError =
            await AuthorizeCompleteConfirmationMutation(mutationRequest);
        if (completeConfirmationAuthorizationError is not null)
        {
            return completeConfirmationAuthorizationError;
        }

        // The caller prepared the mutation; only the app that owns the instance commits it, with its
        // processing claim.
        if (mutationRequest.CommitPrepared is not null && !_processAuthorizer.IsCalledByApp(instance))
        {
            return Forbid();
        }

        if (
            mutationRequest.ProcessState?.State is { } nextProcessState
            && !await _processAuthorizer.AuthorizeProcessNext(instance, nextProcessState, cancellationToken)
        )
        {
            return Forbid();
        }

        Application application = await _applicationRepository.FindOne(
            instance.AppId,
            instance.Org,
            cancellationToken
        );
        if (application is null)
        {
            return NotFound($"Cannot find application {instance.AppId} in storage");
        }

        Dictionary<Guid, DataElement> existingDataElements = (instance.Data ?? []).ToDictionary(
            e => new Guid(e.Id),
            e => e
        );
        ActionResult dataTypeAuthorizationError = await AuthorizeDataTypeWrites(
            mutationRequest,
            sign: null,
            instance,
            existingDataElements,
            application,
            cancellationToken
        );
        if (dataTypeAuthorizationError is not null)
        {
            return dataTypeAuthorizationError;
        }

        if (mutationRequest.DeleteInstance is not null)
        {
            instance.Status ??= new InstanceStatus();
            if (InstanceHelper.IsPreventedFromDeletion(instance.Status, application))
            {
                return StatusCode(
                    403,
                    "Instance cannot be deleted yet due to application restrictions."
                );
            }
        }

        if (mutationRequest.CommitPrepared is { } commitPrepared)
        {
            return await CommitPreparedMutation(
                mutationRequest,
                commitPrepared,
                instance,
                instanceInternalId,
                existingDataElements,
                application,
                preconditions,
                idempotencyKey,
                cancellationToken
            );
        }

        (StagedMutation staged, ActionResult stageError) = await StageMutation(
            mutationRequest,
            sign: null,
            contentParts,
            instance,
            instanceGuid,
            existingDataElements,
            application,
            preconditions,
            snapshotVersions,
            idempotencyKey,
            cancellationToken
        );
        if (stageError is not null)
        {
            return stageError;
        }

        InstanceMutationApplyResult applyResult;
        try
        {
            applyResult = await _instanceMutationRepository.Apply(
                instanceGuid,
                instanceInternalId,
                staged.Commit,
                cancellationToken
            );
        }
        catch (StorageVersionMismatchException exception)
        {
            await CleanupStagedBlobs(staged.StagedBlobs);
            return VersionPreconditionHelper.VersionMismatch(Response, exception);
        }
        catch (DataElementBlobVersionMismatchException exception)
        {
            await CleanupStagedBlobs(staged.StagedBlobs);
            await WriteVersionResponseHeaders(instanceGuid, cancellationToken);
            return StatusCode(StatusCodes.Status412PreconditionFailed, exception.Message);
        }
        catch (ProcessStatusConflictException exception)
        {
            await CleanupStagedBlobs(staged.StagedBlobs);
            return ProcessStatusConflict(exception);
        }
        catch (RepositoryException exception) when (exception.StatusCodeSuggestion.HasValue)
        {
            await CleanupStagedBlobs(staged.StagedBlobs);
            return StatusCode((int)exception.StatusCodeSuggestion.Value, exception.Message);
        }

        if (applyResult.Replayed)
        {
            await CleanupStagedBlobs(staged.StagedBlobs);
        }
        else
        {
            await RunCommittedMutationSideEffects(
                staged.FileScanCandidates,
                staged.PostCommitBlobCleanupDataElements,
                applyResult.Instance,
                application
            );
        }

        return BuildMutationResponse(applyResult);
    }

    /// <summary>
    /// Prepares data writes, a sign, or both by the caller, for the app that owns the instance to commit later with
    /// <c>commitPrepared</c> in an aggregate mutation. The request has the aggregate mutation's form, with an
    /// <see cref="InstanceMutationPrepareRequest"/> as its JSON.
    /// </summary>
    /// <remarks>
    /// The caller needs <c>write</c> on the instance, as for the aggregate mutation, and for a sign <c>sign</c> on
    /// its current task, as for the sign endpoint. A sign's signee must be the caller's own user or system user. The
    /// instance must be idle and at <c>If-Instance-Version-Match</c>. The writes are checked as the aggregate mutation
    /// checks them, and a sign document as one more create. Each signed element is hashed as the prepared writes
    /// leave it, and must exist once they are applied; the signer's earlier sign document, which the sign replaces,
    /// cannot be signed. The sign document and every event are attributed to the caller, at the prepare's time.
    /// Nothing becomes visible: the prepared mutation is kept for two minutes. LocalTest keeps the staged blobs of a
    /// prepared mutation that is not committed, as it keeps other unreferenced blob versions.
    /// </remarks>
    [Authorize(Policy = AuthzConstants.POLICY_INSTANCE_WRITE)]
    [HttpPost("prepare")]
    [DisableFormValueModelBinding]
    [RequestSizeLimit(RequestSizeLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = RequestSizeLimit)]
    [Produces("application/json")]
    public async Task<ActionResult<InstanceMutationPrepareResponse>> PrepareMutation(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        (VersionPreconditions preconditions, ActionResult preconditionError) =
            VersionPreconditionHelper.TryParse(Request);
        if (preconditionError is not null)
        {
            return preconditionError;
        }

        // The writes and hashes are made at the version the caller read.
        if (preconditions.InstanceVersion is null)
        {
            return InvalidMutationRequest(
                $"A prepare requires {StorageHeaders.IfInstanceVersionMatch}."
            );
        }

        string preparedBy = User.GetCallerKey();
        if (preparedBy is null || User.GetUserOrOrgNo() is null)
        {
            return Forbid();
        }

        (
            InstanceMutationPrepareRequest prepareRequest,
            Dictionary<string, MutationContentPart> contentParts,
            ActionResult requestError
        ) = await ReadMutationRequest<InstanceMutationPrepareRequest>(
            MissingMemberHandling.Error,
            cancellationToken
        );
        if (requestError is not null)
        {
            return requestError;
        }

        if (ValidatePrepareRequest(prepareRequest) is { } prepareRequestError)
        {
            return prepareRequestError;
        }

        // Storage reads the versions with the instance. Here they are two reads, and the versions come
        // first so that they are never newer than the instance the checks use.
        InstanceVersionResult snapshotVersions = await _instanceRepository.ReadVersions(
            instanceGuid,
            cancellationToken
        );
        (Instance instance, long instanceInternalId) = await _instanceRepository.GetOne(
            instanceGuid,
            true,
            cancellationToken
        );
        if (instance is null)
        {
            return NotFound(
                $"Unable to find any instance with id: {instanceOwnerPartyId}/{instanceGuid}."
            );
        }

        // Nobody signs on anyone's behalf. The organisation the signee signs for is authorized as the
        // sign endpoint does it, through sign on the instance.
        if (prepareRequest.Sign is not null && !User.IsSignee(prepareRequest.Sign.Signee))
        {
            return ProblemResult(
                new ProblemDetails
                {
                    Status = StatusCodes.Status403Forbidden,
                    Type = "signee_not_caller",
                    Title = "Signee is not the caller",
                    Detail = "sign.signee must name the caller's own user id or system user id.",
                }
            );
        }

        if (
            prepareRequest.Sign is not null
            && !(
                await _policyAuthorizationService.AuthorizeAsync(
                    User,
                    resource: null,
                    policyName: AuthzConstants.POLICY_INSTANCE_SIGN
                )
            ).Succeeded
        )
        {
            return Forbid();
        }

        if (preconditions.InstanceVersion != snapshotVersions.InstanceVersion)
        {
            return VersionPreconditionHelper.VersionMismatch(
                Response,
                new InstanceVersionMismatchException(
                    snapshotVersions.InstanceVersion,
                    snapshotVersions.ProcessStateVersion
                )
            );
        }

        if (
            preconditions.ProcessStateVersion is not null
            && preconditions.ProcessStateVersion != snapshotVersions.ProcessStateVersion
        )
        {
            return VersionPreconditionHelper.VersionMismatch(
                Response,
                new ProcessStateVersionMismatchException(
                    snapshotVersions.InstanceVersion,
                    snapshotVersions.ProcessStateVersion
                )
            );
        }

        Application application = await _applicationRepository.FindOne(
            instance.AppId,
            instance.Org,
            cancellationToken
        );
        if (application is null)
        {
            return NotFound($"Cannot find application {instance.AppId} in storage");
        }

        Dictionary<Guid, DataElement> existingDataElements = (instance.Data ?? []).ToDictionary(
            e => new Guid(e.Id),
            e => e
        );
        InstanceMutationRequest writes = new()
        {
            ExpectedProcessStatus = ProcessStatus.Idle,
            CreateDataElements = prepareRequest.CreateDataElements,
            UpdateDataElements = prepareRequest.UpdateDataElements,
            DeleteDataElements = prepareRequest.DeleteDataElements,
            DataValues = prepareRequest.DataValues,
            PresentationTexts = prepareRequest.PresentationTexts,
        };
        ActionResult dataTypeAuthorizationError = await AuthorizeDataTypeWrites(
            writes,
            prepareRequest.Sign,
            instance,
            existingDataElements,
            application,
            cancellationToken
        );
        if (dataTypeAuthorizationError is not null)
        {
            return dataTypeAuthorizationError;
        }

        DateTime expires = DateTime.UtcNow.Add(_preparedMutationLifetime);
        (StagedMutation staged, ActionResult stageError) = await StageMutation(
            writes,
            prepareRequest.Sign,
            contentParts,
            instance,
            instanceGuid,
            existingDataElements,
            application,
            preconditions,
            snapshotVersions,
            idempotencyKey: null,
            cancellationToken
        );
        if (stageError is not null)
        {
            return stageError;
        }

        Guid preparedMutationId = Guid.NewGuid();
        InstanceMutationApplyResult preview;
        try
        {
            preview = await _instanceMutationRepository.Prepare(
                instanceGuid,
                instanceInternalId,
                preparedMutationId,
                preparedBy,
                expires,
                staged.Commit,
                [
                    .. staged.FileScanCandidates.Select(candidate => new PreparedFileScan(
                        Guid.Parse(candidate.DataElement.Id),
                        candidate.DataType.Id,
                        candidate.BlobTimestamp
                    )),
                ],
                cancellationToken
            );
        }
        catch (StorageVersionMismatchException exception)
        {
            await CleanupStagedBlobs(staged.StagedBlobs);
            return VersionPreconditionHelper.VersionMismatch(Response, exception);
        }
        catch (DataElementBlobVersionMismatchException exception)
        {
            await CleanupStagedBlobs(staged.StagedBlobs);
            await WriteVersionResponseHeaders(instanceGuid, cancellationToken);
            return StatusCode(StatusCodes.Status412PreconditionFailed, exception.Message);
        }
        catch (ProcessStatusConflictException exception)
        {
            await CleanupStagedBlobs(staged.StagedBlobs);
            return ProcessStatusConflict(exception);
        }
        catch (RepositoryException exception) when (exception.StatusCodeSuggestion.HasValue)
        {
            await CleanupStagedBlobs(staged.StagedBlobs);
            return StatusCode((int)exception.StatusCodeSuggestion.Value, exception.Message);
        }

        Instance previewInstance = preview.Instance;
        previewInstance.SetPlatformSelfLinks(_storageBaseAndHost);
        return Created(
            $"{_storageBaseAndHost}instances/{instanceOwnerPartyId}/{instanceGuid}/mutations/prepared/{preparedMutationId}",
            new InstanceMutationPrepareResponse
            {
                Id = preparedMutationId,
                Expires = expires,
                Instance = previewInstance,
                CreatedDataElementIds = [.. preview.CreatedDataElementIds],
                SignDocument = staged.SignDocument?.Content,
            }
        );
    }

    /// <summary>
    /// Discards a prepared mutation, so that it can no longer be committed. Only the caller who prepared it and the
    /// app that owns the instance can discard it, and discarding one that is gone succeeds.
    /// </summary>
    [Authorize(Policy = AuthzConstants.POLICY_INSTANCE_WRITE)]
    [HttpDelete("prepared/{preparedMutationId:guid}")]
    public async Task<ActionResult> DiscardPreparedMutation(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromRoute] Guid preparedMutationId,
        CancellationToken cancellationToken
    )
    {
        string caller = User.GetCallerKey();
        if (caller is null)
        {
            return Forbid();
        }

        (Instance instance, _) = await _instanceRepository.GetOne(
            instanceGuid,
            false,
            cancellationToken
        );
        if (instance is null)
        {
            return NotFound(
                $"Unable to find any instance with id: {instanceOwnerPartyId}/{instanceGuid}."
            );
        }

        PreparedInstanceMutation prepared = await _instanceMutationRepository.ReadPrepared(
            instanceGuid,
            preparedMutationId,
            cancellationToken
        );
        if (prepared is null)
        {
            return NoContent();
        }

        if (prepared.PreparedBy != caller && !_processAuthorizer.IsCalledByApp(instance))
        {
            return Forbid();
        }

        await _instanceMutationRepository.DeletePrepared(
            instanceGuid,
            preparedMutationId,
            cancellationToken
        );
        return NoContent();
    }

    private async Task<ActionResult<InstanceMutationResponse>> CommitPreparedMutation(
        InstanceMutationRequest mutationRequest,
        InstanceMutationCommitPrepared commitPrepared,
        Instance instance,
        long instanceInternalId,
        Dictionary<Guid, DataElement> existingDataElements,
        Application application,
        VersionPreconditions preconditions,
        string idempotencyKey,
        CancellationToken cancellationToken
    )
    {
        Guid instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
        try
        {
            ProcessStatusHelper.EnsureExpectedStatus(
                instance,
                mutationRequest.ExpectedProcessStatus
            );

            PreparedInstanceMutation prepared = await _instanceMutationRepository.ReadPrepared(
                instanceGuid,
                commitPrepared.Id,
                cancellationToken
            );
            if (prepared is null)
            {
                return await PreparedMutationNotFound(
                    instanceGuid,
                    preconditions,
                    idempotencyKey,
                    cancellationToken
                );
            }

            if (commitPrepared.ProcessStatus is not null && instance.Process is null)
            {
                return InvalidMutationRequest(
                    "commitPrepared.processStatus needs an instance with a process."
                );
            }

            InstanceMutationApplyResult applyResult =
                await _instanceMutationRepository.CommitPrepared(
                    instance,
                    instanceInternalId,
                    prepared,
                    commitPrepared.ProcessStatus is { } processStatus
                        ? WithProcessStatus(instance.Process, processStatus)
                        : null,
                    idempotencyKey,
                    cancellationToken
                );

            if (!applyResult.Replayed)
            {
                Instance committed = applyResult.Instance;
                await RunCommittedMutationSideEffects(
                    prepared.Plan.FileScans.Select(fileScan => new FileScanCandidate(
                        committed.Data.First(element => element.Id == fileScan.DataElementId.ToString()),
                        application.DataTypes.First(dataType => dataType.Id == fileScan.DataType),
                        fileScan.BlobTimestamp
                    )),
                    prepared.Plan.DeletedDataElementIds.Select(id => existingDataElements[id]),
                    committed,
                    application
                );
            }

            return BuildMutationResponse(applyResult);
        }
        catch (StorageVersionMismatchException exception)
        {
            return VersionPreconditionHelper.VersionMismatch(Response, exception);
        }
        catch (ProcessStatusConflictException exception)
        {
            return ProcessStatusConflict(exception);
        }
        catch (PreparedInstanceMutationNotFoundException)
        {
            return await PreparedMutationNotFound(
                instanceGuid,
                preconditions,
                idempotencyKey,
                cancellationToken
            );
        }
        catch (PreparedInstanceMutationExpiredException)
        {
            return ProblemResult(
                new ProblemDetails
                {
                    Status = StatusCodes.Status410Gone,
                    Type = "prepared_mutation_expired",
                    Title = "Prepared mutation expired",
                    Detail = "The prepared mutation expired before it was committed.",
                }
            );
        }
        catch (RepositoryException exception) when (exception.StatusCodeSuggestion.HasValue)
        {
            return StatusCode((int)exception.StatusCodeSuggestion.Value, exception.Message);
        }
    }

    // A commit that a concurrent commit under the same key won finds the prepared mutation gone.
    private async Task<ActionResult<InstanceMutationResponse>> PreparedMutationNotFound(
        Guid instanceGuid,
        VersionPreconditions preconditions,
        string idempotencyKey,
        CancellationToken cancellationToken
    )
    {
        if (!string.IsNullOrWhiteSpace(idempotencyKey) && preconditions.InstanceVersion is { } expectedInstanceVersion)
        {
            try
            {
                if (
                    await _instanceMutationRepository.FindCommittedMutation(
                        instanceGuid,
                        expectedInstanceVersion,
                        idempotencyKey,
                        cancellationToken
                    ) is { } committedMutation
                )
                {
                    return BuildMutationResponse(committedMutation);
                }
            }
            catch (StorageVersionMismatchException exception)
            {
                return VersionPreconditionHelper.VersionMismatch(Response, exception);
            }
            catch (RepositoryException exception) when (exception.StatusCodeSuggestion.HasValue)
            {
                return StatusCode((int)exception.StatusCodeSuggestion.Value, exception.Message);
            }
        }

        return ProblemResult(
            new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Type = "prepared_mutation_not_found",
                Title = "Prepared mutation not found",
                Detail = "The instance has no such prepared mutation.",
            }
        );
    }

    private static ProcessState WithProcessStatus(ProcessState process, ProcessStatus status)
    {
        ProcessState processWithStatus = JsonConvert.DeserializeObject<ProcessState>(
            JsonConvert.SerializeObject(process)
        );
        processWithStatus.Status = status;
        return processWithStatus;
    }

    private async Task RunCommittedMutationSideEffects(
        IEnumerable<FileScanCandidate> fileScanCandidates,
        IEnumerable<DataElement> deletedDataElements,
        Instance updatedInstance,
        Application application
    )
    {
        foreach (FileScanCandidate fileScanCandidate in fileScanCandidates)
        {
            await _dataService.StartFileScan(
                updatedInstance,
                fileScanCandidate.DataType,
                fileScanCandidate.DataElement,
                fileScanCandidate.BlobTimestamp,
                application.StorageAccountNumber,
                CancellationToken.None
            );
        }

        // Preserve versioned blobs for workflow retries. LocalTest has no orphan cleanup to reclaim them.
        foreach (DataElement dataElement in deletedDataElements)
        {
            await _dataService.DeleteLegacyDataElementBlob(
                updatedInstance,
                dataElement,
                application.StorageAccountNumber
            );
        }
    }

    private async Task CleanupStagedBlobs(IEnumerable<StagedBlob> stagedBlobs)
    {
        foreach (StagedBlob stagedBlob in stagedBlobs)
        {
            await DeleteAllocatedBlobVersion(
                stagedBlob.Org,
                stagedBlob.InstanceGuid,
                stagedBlob.DataElementId,
                stagedBlob.BlobStoragePath,
                stagedBlob.BlobVersionId,
                stagedBlob.StorageAccountNumber
            );
        }
    }

    /// <summary>
    /// Validates and stages the writes of <paramref name="mutationRequest"/> and, with <paramref name="sign"/>, the
    /// sign document, and builds the mutation that a commit applies or a prepare stores. Staged blobs are cleaned up
    /// when the work is refused or fails.
    /// </summary>
    private async Task<(StagedMutation Staged, ActionResult Error)> StageMutation(
        InstanceMutationRequest mutationRequest,
        SignRequest sign,
        Dictionary<string, MutationContentPart> contentParts,
        Instance instance,
        Guid instanceGuid,
        Dictionary<Guid, DataElement> existingDataElements,
        Application application,
        VersionPreconditions preconditions,
        InstanceVersionResult snapshotVersions,
        string idempotencyKey,
        CancellationToken cancellationToken
    )
    {
        try
        {
            ProcessStatusHelper.EnsureExpectedStatus(
                instance,
                mutationRequest.ExpectedProcessStatus
            );
        }
        catch (ProcessStatusConflictException exception)
        {
            return (null, ProcessStatusConflict(exception));
        }

        ActionResult taskBindingError = ValidateTaskBindings(
            mutationRequest,
            sign,
            existingDataElements,
            instance,
            application
        );
        if (taskBindingError is not null)
        {
            return (null, taskBindingError);
        }

        ActionResult duplicateDataElementIdError = ValidateDuplicateDataElementMutationIds(
            mutationRequest
        );
        if (duplicateDataElementIdError is not null)
        {
            return (null, duplicateDataElementIdError);
        }

        List<DataElement> createDataElements = [];
        List<InstanceMutationDataElementUpdate> updateDataElements = [];
        List<InstanceMutationDataElementDelete> deleteDataElements = [];
        List<StagedBlob> stagedBlobs = [];
        List<FileScanCandidate> fileScanCandidates = [];
        List<(InstanceEventType EventType, DataElement DataElement)> transactionalElementEvents =
        [];
        List<InstanceEvent> mutationInstanceEvents = [];
        List<DataElement> postCommitBlobCleanupDataElements = [];
        DateTime mutationLastChanged = DateTime.UtcNow;
        string mutationLastChangedBy = User.GetUserOrOrgNo();

        try
        {
            foreach (
                InstanceMutationCreateDataElement create in mutationRequest.CreateDataElements ?? []
            )
            {
                if (string.IsNullOrWhiteSpace(create.DataType))
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, BadRequest("createDataElements[].dataType is required."));
                }

                if (string.IsNullOrWhiteSpace(create.ContentPartName))
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, BadRequest("createDataElements[].contentPartName is required."));
                }

                if (
                    !contentParts.TryGetValue(
                        create.ContentPartName,
                        out MutationContentPart contentPart
                    )
                )
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, BadRequest(
                        $"No multipart file part named '{create.ContentPartName}' was supplied."
                    ));
                }

                (DataType dataType, ActionResult dataTypeError) = await GetDataTypeAsync(
                    instance,
                    create.DataType,
                    application,
                    cancellationToken
                );
                if (dataType is null)
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, dataTypeError);
                }

                Guid dataElementId = Guid.NewGuid();
                (
                    string blobVersionId,
                    string blobStoragePath,
                    long size,
                    DateTimeOffset blobTimestamp,
                    ActionResult stageError
                ) = await StageBlob(
                    instance,
                    application,
                    instanceGuid,
                    dataElementId,
                    contentPart,
                    stagedBlobs,
                    cancellationToken
                );
                if (stageError is not null)
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, stageError);
                }

                DataElement dataElement = new()
                {
                    Id = dataElementId.ToString(),
                    InstanceGuid = instanceGuid.ToString(),
                    DataType = create.DataType,
                    ContentType = FirstNonEmpty(create.ContentType, contentPart.ContentType),
                    CreatedBy = mutationLastChangedBy,
                    Created = mutationLastChanged,
                    Filename = FirstNonEmpty(
                        create.Filename,
                        HttpUtility.UrlDecode(contentPart.FileName)
                    ),
                    Size = size,
                    Refs = create.Refs,
                    BlobStoragePath = blobStoragePath,
                    FileScanResult = dataType.EnableFileScan
                        ? FileScanResult.Clean
                        : FileScanResult.NotApplicable,
                    Locked = create.Locked ?? false,
                    IsRead = User.GetOrg() != instance.Org,
                    References = CreateGeneratedFromTaskReferences(create.GeneratedFromTask),
                    Metadata = create.Metadata,
                    UserDefinedMetadata = create.UserDefinedMetadata,
                    Tags = create.Tags,
                };

                createDataElements.Add(dataElement);
                fileScanCandidates.Add(new FileScanCandidate(dataElement, dataType, blobTimestamp));
                transactionalElementEvents.Add((InstanceEventType.Created, dataElement));
            }

            foreach (
                InstanceMutationUpdateDataElement update in mutationRequest.UpdateDataElements ?? []
            )
            {
                if (update.DataElementId == Guid.Empty)
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, BadRequest("updateDataElements[].dataElementId is required."));
                }

                if (
                    !existingDataElements.TryGetValue(
                        update.DataElementId,
                        out DataElement dataElement
                    )
                )
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, NotFound(
                        $"Unable to find any data element with id: {update.DataElementId}."
                    ));
                }

                (string expectedCurrentBlobVersion, ActionResult blobVersionError) =
                    TryNormalizeExpectedCurrentBlobVersion(update.ExpectedCurrentBlobVersion);
                if (blobVersionError is not null)
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, blobVersionError);
                }

                (DataType dataType, ActionResult dataTypeError) = await GetDataTypeAsync(
                    instance,
                    dataElement.DataType,
                    application,
                    cancellationToken
                );
                if (dataType is null)
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, dataTypeError);
                }

                Dictionary<string, object> propertyList = BuildMetadataPropertyList(update);
                bool hasContentUpdate = !string.IsNullOrWhiteSpace(update.ContentPartName);
                if (hasContentUpdate)
                {
                    if (dataElement.Locked && !dataType.IsTaskBound())
                    {
                        await CleanupStagedBlobs(stagedBlobs);
                        return (null, Conflict(
                            $"Data element {update.DataElementId} is locked and cannot be updated"
                        ));
                    }

                    if (dataElement.DeleteStatus?.IsHardDeleted == true)
                    {
                        await CleanupStagedBlobs(stagedBlobs);
                        return (null, Conflict(
                            $"Data element {update.DataElementId} is deleted and cannot be updated"
                        ));
                    }

                    if (
                        !contentParts.TryGetValue(
                            update.ContentPartName,
                            out MutationContentPart contentPart
                        )
                    )
                    {
                        await CleanupStagedBlobs(stagedBlobs);
                        return (null, BadRequest(
                            $"No multipart file part named '{update.ContentPartName}' was supplied."
                        ));
                    }

                    (
                        string blobVersionId,
                        string blobStoragePath,
                        long size,
                        DateTimeOffset blobTimestamp,
                        ActionResult stageError
                    ) = await StageBlob(
                        instance,
                        application,
                        instanceGuid,
                        update.DataElementId,
                        contentPart,
                        stagedBlobs,
                        cancellationToken
                    );
                    if (stageError is not null)
                    {
                        await CleanupStagedBlobs(stagedBlobs);
                        return (null, stageError);
                    }

                    propertyList["/contentType"] = FirstNonEmpty(
                        update.ContentType,
                        contentPart.ContentType
                    );
                    propertyList["/filename"] = FirstNonEmpty(
                        update.Filename,
                        HttpUtility.UrlDecode(contentPart.FileName)
                    );
                    propertyList["/refs"] = update.Refs;
                    propertyList["/references"] = CreateGeneratedFromTaskReferences(
                        update.GeneratedFromTask
                    );
                    propertyList["/size"] = size;
                    propertyList["/blobStoragePath"] = blobStoragePath;
                    propertyList["/currentBlobVersion"] = blobVersionId;
                    propertyList["/fileScanResult"] = dataType.EnableFileScan
                        ? FileScanResult.Clean
                        : FileScanResult.NotApplicable;

                    if (User.GetOrg() == instance.Org)
                    {
                        propertyList["/isRead"] = false;
                    }

                    DataElement scanElement = CloneDataElementForScan(
                        dataElement,
                        propertyList,
                        blobStoragePath
                    );
                    scanElement.LastChanged = mutationLastChanged;
                    scanElement.LastChangedBy = mutationLastChangedBy;
                    fileScanCandidates.Add(
                        new FileScanCandidate(scanElement, dataType, blobTimestamp)
                    );
                    transactionalElementEvents.Add((InstanceEventType.Saved, scanElement));
                }

                if (propertyList.Count == 0)
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, BadRequest(
                        $"No metadata or content changes were supplied for data element {update.DataElementId}."
                    ));
                }

                updateDataElements.Add(
                    new InstanceMutationDataElementUpdate(
                        update.DataElementId,
                        propertyList,
                        expectedCurrentBlobVersion,
                        IgnoreLock: dataType.IsTaskBound()
                            || (!hasContentUpdate && update.Locked == false)
                    )
                );
            }

            foreach (
                InstanceMutationDeleteDataElement delete in mutationRequest.DeleteDataElements ?? []
            )
            {
                if (delete.DataElementId == Guid.Empty)
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, BadRequest("deleteDataElements[].dataElementId is required."));
                }

                if (
                    !existingDataElements.TryGetValue(
                        delete.DataElementId,
                        out DataElement dataElement
                    )
                )
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, NotFound(
                        $"Unable to find any data element with id: {delete.DataElementId}."
                    ));
                }

                (DataType dataType, ActionResult dataTypeError) = await GetDataTypeAsync(
                    instance,
                    dataElement.DataType,
                    application,
                    cancellationToken
                );
                if (dataType is null)
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, dataTypeError);
                }

                dataElement.LastChanged = mutationLastChanged;
                dataElement.LastChangedBy = mutationLastChangedBy;
                deleteDataElements.Add(
                    new InstanceMutationDataElementDelete(dataElement, IgnoreLock: true)
                );
                postCommitBlobCleanupDataElements.Add(dataElement);
            }

            if (mutationRequest.PresentationTexts?.Count > 0)
            {
                if (!await _processAuthorizer.AuthorizePresentationTextsUpdate(instance, cancellationToken))
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, Forbid());
                }
            }

            if (mutationRequest.DataValues?.Count > 0)
            {
                if (!await _processAuthorizer.AuthorizeDataValuesUpdate(instance, cancellationToken))
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, Forbid());
                }
            }

            PreparedSignDocument signDocument = null;
            if (sign is not null)
            {
                (List<DataElement> signedDataElements, ActionResult signPlanProblem) =
                    ValidateSignPlan(sign, existingDataElements, application, deleteDataElements);
                if (signPlanProblem is not null)
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, signPlanProblem);
                }

                ServiceError signError;
                (signDocument, signError) = await _signingService.PrepareSignDocument(
                    instanceGuid,
                    instance,
                    application,
                    sign,
                    GetSignedBlobStoragePaths(signedDataElements, updateDataElements),
                    mutationLastChanged,
                    mutationLastChangedBy,
                    cancellationToken
                );
                if (signDocument is null)
                {
                    await CleanupStagedBlobs(stagedBlobs);
                    return (null, signError.ErrorCode == StatusCodes.Status400BadRequest
                        ? InvalidMutationRequest(signError.ErrorMessage)
                        : Problem(signError.ErrorMessage, null, signError.ErrorCode));
                }

                DataElement signDocumentElement = signDocument.Staged;
                stagedBlobs.Add(
                    new StagedBlob(
                        instance.Org,
                        instanceGuid,
                        Guid.Parse(signDocumentElement.Id),
                        signDocument.StagedBlobVersionId,
                        signDocumentElement.BlobStoragePath,
                        application.StorageAccountNumber
                    )
                );

                foreach (
                    DataElement replacedSignDocument in signDocument.ReplacedSignDocuments.Where(
                        replaced => !deleteDataElements.Exists(delete => delete.DataElement.Id == replaced.Id)
                    )
                )
                {
                    replacedSignDocument.LastChanged = mutationLastChanged;
                    replacedSignDocument.LastChangedBy = mutationLastChangedBy;
                    deleteDataElements.Add(
                        new InstanceMutationDataElementDelete(replacedSignDocument, IgnoreLock: true)
                    );
                    postCommitBlobCleanupDataElements.Add(replacedSignDocument);
                }
            }

            List<string> instanceUpdateProperties = [];
            if (mutationRequest.PresentationTexts?.Count > 0)
            {
                instanceUpdateProperties.Add(nameof(Instance.PresentationTexts));
            }

            if (mutationRequest.DataValues?.Count > 0)
            {
                instanceUpdateProperties.Add(nameof(Instance.DataValues));
            }

            ProcessState processState = mutationRequest.ProcessState?.State;
            mutationInstanceEvents.AddRange(mutationRequest.ProcessState?.Events ?? []);
            if (processState is not null)
            {
                instanceUpdateProperties.Add(nameof(Instance.Process));
            }

            InstanceStatus instanceStatus = null;
            if (mutationRequest.DeleteInstance is not null)
            {
                instanceStatus = BuildHardDeleteStatus(instance.Status, mutationLastChanged);
                instanceUpdateProperties.Add(nameof(Instance.Status));
                instanceUpdateProperties.Add(nameof(InstanceStatus.IsSoftDeleted));
                instanceUpdateProperties.Add(nameof(InstanceStatus.SoftDeleted));
                instanceUpdateProperties.Add(nameof(InstanceStatus.IsHardDeleted));
                instanceUpdateProperties.Add(nameof(InstanceStatus.HardDeleted));
            }

            // Archiving instance if process was ended
            if (instance.Process?.Ended is null && processState?.Ended is not null)
            {
                instanceStatus ??= instance.Status ?? new InstanceStatus();
                instanceStatus.IsArchived = true;
                instanceStatus.Archived = processState.Ended;
                if (!instanceUpdateProperties.Contains(nameof(Instance.Status)))
                {
                    instanceUpdateProperties.Add(nameof(Instance.Status));
                }

                instanceUpdateProperties.Add(nameof(InstanceStatus.IsArchived));
                instanceUpdateProperties.Add(nameof(InstanceStatus.Archived));
            }

            // Confirmations are appended, so only the added one may be carried. Whether the
            // stakeholder already has one is settled by the repository under the instance lock, not
            // here against a snapshot read before it.
            List<CompleteConfirmation> addedCompleteConfirmations = null;
            if (mutationRequest.AddCompleteConfirmation)
            {
                addedCompleteConfirmations =
                [
                    new CompleteConfirmation
                    {
                        StakeholderId = User.GetOrg(),
                        ConfirmedOn = mutationLastChanged,
                    },
                ];
                instanceUpdateProperties.Add(nameof(Instance.CompleteConfirmations));
            }

            Instance instanceUpdates = new()
            {
                Id = instance.Id,
                InstanceOwner = instance.InstanceOwner,
                Org = instance.Org,
                AppId = instance.AppId,
                Created = instance.Created,
                Process = processState ?? instance.Process,
                Status = instanceStatus,
                CompleteConfirmations = addedCompleteConfirmations,
                LastChanged = mutationLastChanged,
                LastChangedBy = mutationLastChangedBy,
                PresentationTexts = mutationRequest.PresentationTexts,
                DataValues = mutationRequest.DataValues,
            };

            if (mutationRequest.DeleteInstance is not null)
            {
                mutationInstanceEvents.Add(
                    _instanceEventService.BuildInstanceEvent(
                        InstanceEventType.Deleted,
                        instanceUpdates
                    )
                );
            }

            if (addedCompleteConfirmations is not null)
            {
                mutationInstanceEvents.Add(
                    _instanceEventService.BuildInstanceEvent(
                        InstanceEventType.ConfirmedComplete,
                        instanceUpdates
                    )
                );
            }

            foreach (
                (
                    InstanceEventType eventType,
                    DataElement dataElement
                ) in transactionalElementEvents
            )
            {
                mutationInstanceEvents.Add(
                    _instanceEventService.BuildInstanceEvent(eventType, instanceUpdates, dataElement)
                );
            }

            foreach (InstanceMutationDataElementDelete delete in deleteDataElements)
            {
                mutationInstanceEvents.Add(
                    _instanceEventService.BuildInstanceEvent(
                        InstanceEventType.Deleted,
                        instanceUpdates,
                        delete.DataElement
                    )
                );
            }

            // As with the sign endpoint, a sign document gets a Signed event, which names the caller,
            // and no Created event.
            if (signDocument is not null)
            {
                mutationInstanceEvents.Add(
                    _instanceEventService.BuildInstanceEvent(InstanceEventType.Signed, instanceUpdates)
                );
            }

            InstanceMutationCommit mutation = new(
                createDataElements,
                updateDataElements,
                deleteDataElements,
                instanceUpdates,
                instanceUpdateProperties,
                preconditions.InstanceVersion,
                // As in Storage, the process state the request was authorized against must still be
                // current when it commits.
                snapshotVersions.ProcessStateVersion,
                processState,
                mutationInstanceEvents,
                idempotencyKey,
                mutationLastChanged,
                mutationLastChangedBy,
                signDocument is null ? null : [signDocument.Staged]
            );


            return (
                new StagedMutation(
                    mutation,
                    stagedBlobs,
                    fileScanCandidates,
                    postCommitBlobCleanupDataElements,
                    signDocument
                ),
                null
            );
        }
        catch
        {
            await CleanupStagedBlobs(stagedBlobs);
            throw;
        }
    }

    private ActionResult<InstanceMutationResponse> BuildMutationResponse(
        InstanceMutationApplyResult applyResult
    )
    {
        Instance updatedInstance = applyResult.Instance;
        if (updatedInstance is null)
        {
            throw new InvalidOperationException(
                "Instance mutation response requires an instance snapshot."
            );
        }

        updatedInstance.SetPlatformSelfLinks(_storageBaseAndHost);
        WriteVersionResponseHeaders(applyResult.Versions);

        return Ok(
            new InstanceMutationResponse
            {
                Instance = updatedInstance,
                CreatedDataElementIds = [.. applyResult.CreatedDataElementIds],
                Replayed = applyResult.Replayed,
            }
        );
    }

    private async Task<(
        TRequest Request,
        Dictionary<string, MutationContentPart> ContentParts,
        ActionResult Error
    )> ReadMutationRequest<TRequest>(
        MissingMemberHandling missingMemberHandling,
        CancellationToken cancellationToken
    )
        where TRequest : class
    {
        string mutationJson;
        Dictionary<string, MutationContentPart> contentParts = new(StringComparer.Ordinal);

        if (MultipartRequestHelper.IsMultipartContentType(Request.ContentType))
        {
            string boundary;
            try
            {
                boundary = MultipartRequestHelper.GetBoundary(
                    MediaTypeHeaderValue.Parse(Request.ContentType),
                    _defaultFormOptions.MultipartBoundaryLengthLimit
                );
            }
            catch (InvalidDataException exception)
            {
                return (null, null, BadRequest(exception.Message));
            }

            mutationJson = null;
            if (Request.Body.CanSeek)
            {
                Request.Body.Position = 0;
            }

            var multipartReader = new MultipartReader(boundary, Request.Body);
            try
            {
                MultipartSection section;
                while (
                    (section = await multipartReader.ReadNextSectionAsync(cancellationToken))
                        is not null
                )
                {
                    if (
                        !ContentDispositionHeaderValue.TryParse(
                            section.ContentDisposition,
                            out ContentDispositionHeaderValue contentDisposition
                        )
                    )
                    {
                        return (
                            null,
                            null,
                            BadRequest("Multipart section is missing a Content-Disposition header.")
                        );
                    }

                    string name = HeaderUtilities.RemoveQuotes(contentDisposition.Name).Value;
                    if (string.IsNullOrEmpty(name))
                    {
                        return (
                            null,
                            null,
                            BadRequest("Multipart section Content-Disposition is missing a name.")
                        );
                    }

                    if (name == "mutation")
                    {
                        if (mutationJson is not null)
                        {
                            return (
                                null,
                                null,
                                BadRequest(
                                    "Multipart aggregate mutation requests must contain only one 'mutation' field."
                                )
                            );
                        }

                        using var mutationStream = new MemoryStream();
                        await section.Body.CopyToAsync(mutationStream, cancellationToken);
                        if (mutationStream.Length > MaxMutationJsonSize)
                        {
                            return (
                                null,
                                null,
                                BadRequest("Mutation JSON exceeds maximum allowed size.")
                            );
                        }

                        mutationJson = Encoding.UTF8.GetString(mutationStream.ToArray());
                        continue;
                    }

                    if (mutationJson is null)
                    {
                        return (
                            null,
                            null,
                            BadRequest(
                                "Multipart aggregate mutation requests must start with a 'mutation' JSON field."
                            )
                        );
                    }

                    using var stream = new MemoryStream();
                    await section.Body.CopyToAsync(stream, cancellationToken);
                    var contentPart = new MutationContentPart(
                        stream.ToArray(),
                        section.ContentType,
                        GetMultipartFileName(contentDisposition)
                    );

                    if (!contentParts.TryAdd(name, contentPart))
                    {
                        return (
                            null,
                            null,
                            BadRequest(
                                $"Multipart file part name '{name}' was supplied more than once."
                            )
                        );
                    }
                }
            }
            catch (InvalidDataException exception)
            {
                return (null, null, BadRequest($"Malformed multipart body: {exception.Message}"));
            }
            catch (IOException exception)
            {
                return (
                    null,
                    null,
                    BadRequest($"Error reading multipart body: {exception.Message}")
                );
            }

            if (mutationJson is null)
            {
                return (
                    null,
                    null,
                    BadRequest(
                        "Multipart aggregate mutation requests must start with a 'mutation' JSON field."
                    )
                );
            }
        }
        else if (
            Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)
            == true
        )
        {
            using var bodyStream = new MemoryStream();
            await Request.Body.CopyToAsync(bodyStream, cancellationToken);
            if (bodyStream.Length > MaxMutationJsonSize)
            {
                return (null, null, BadRequest("Mutation JSON exceeds maximum allowed size."));
            }

            mutationJson = Encoding.UTF8.GetString(bodyStream.ToArray());
        }
        else
        {
            return (
                null,
                null,
                BadRequest(
                    "Aggregate mutation requests must be application/json or multipart/form-data."
                )
            );
        }

        try
        {
            // Storage refuses a prepare's unknown members with MissingMemberHandling.Error. The Storage.Interface
            // package LocalTest uses is older than Storage's models, so nested members Storage knows, such as an
            // update's deleteStatus, would be refused too. LocalTest refuses the request's own unknown members, the
            // ones the rule is for, and reads the rest as the aggregate mutation does.
            if (
                missingMemberHandling == MissingMemberHandling.Error
                && Newtonsoft.Json.Linq.JToken.Parse(mutationJson) is Newtonsoft.Json.Linq.JObject members
                && members.Properties().FirstOrDefault(member => !IsMemberOf<TRequest>(member.Name)) is { } unknown
            )
            {
                return (
                    null,
                    null,
                    BadRequest(
                        $"Unable to parse mutation request JSON: Could not find member '{unknown.Name}' on object of type '{typeof(TRequest).Name}'."
                    )
                );
            }

            TRequest request = JsonConvert.DeserializeObject<TRequest>(mutationJson);
            return request is null
                ? (null, null, BadRequest("The mutation request body is required."))
                : (request, contentParts, null);
        }
        catch (JsonException exception)
        {
            return (
                null,
                null,
                BadRequest($"Unable to parse mutation request JSON: {exception.Message}")
            );
        }
    }

    private static bool IsMemberOf<T>(string jsonName) =>
        typeof(T)
            .GetProperties()
            .Any(property =>
                string.Equals(
                    property.GetCustomAttributes(typeof(JsonPropertyAttribute), true).OfType<JsonPropertyAttribute>().FirstOrDefault()?.PropertyName
                        ?? property.Name,
                    jsonName,
                    StringComparison.OrdinalIgnoreCase
                )
            );

    private static string GetMultipartFileName(ContentDispositionHeaderValue contentDisposition)
    {
        string fileName = HeaderUtilities.RemoveQuotes(contentDisposition.FileNameStar).Value;
        if (string.IsNullOrEmpty(fileName))
        {
            fileName = HeaderUtilities.RemoveQuotes(contentDisposition.FileName).Value;
        }

        return string.IsNullOrEmpty(fileName) ? null : fileName;
    }

    private static bool HasMutationOperations(InstanceMutationRequestWithCommitPrepared request) =>
        request.CreateDataElements?.Count > 0
        || request.UpdateDataElements?.Count > 0
        || request.DeleteDataElements?.Count > 0
        || request.DeleteInstance is not null
        || request.DataValues?.Count > 0
        || request.PresentationTexts?.Count > 0
        || request.AddCompleteConfirmation
        || request.ProcessState?.State is not null
        || request.ProcessState?.Events?.Count > 0
        || request.CommitPrepared is not null;

    private static JsonResult ProcessStatusConflict(ProcessStatusConflictException exception) =>
        new(
            new ProblemDetails
            {
                Detail = exception.Message,
                Status = StatusCodes.Status409Conflict,
                Title = "Process status conflict",
                Type = "process_status_conflict",
            }
        )
        {
            ContentType = "application/problem+json",
            StatusCode = StatusCodes.Status409Conflict,
        };

    private ActionResult ValidateMutationInstanceEvents(
        InstanceMutationRequest mutationRequest,
        int instanceOwnerPartyId,
        Guid instanceGuid
    )
    {
        foreach (InstanceEvent instanceEvent in mutationRequest.ProcessState?.Events ?? [])
        {
            if (
                instanceEvent.InstanceId is not null
                && instanceEvent.InstanceId != $"{instanceOwnerPartyId}/{instanceGuid}"
            )
            {
                return BadRequest("Instance ID in InstanceEvent does not match the Instance ID");
            }

            instanceEvent.Created ??= DateTime.UtcNow;
        }

        return null;
    }

    private ActionResult ValidateDeleteInstanceRequest(
        InstanceMutationRequestWithCommitPrepared request,
        VersionPreconditions preconditions,
        string idempotencyKey
    )
    {
        if (request.DeleteInstance is null)
        {
            return null;
        }

        if (!request.DeleteInstance.Hard)
        {
            return BadRequest("deleteInstance.hard must be true.");
        }

        bool hasUnrelatedMutationOperations =
            request.CreateDataElements?.Count > 0
            || request.UpdateDataElements?.Count > 0
            || request.DataValues?.Count > 0
            || request.PresentationTexts?.Count > 0
            || request.AddCompleteConfirmation;
        bool isStandaloneDelete =
            !hasUnrelatedMutationOperations
            && request.DeleteDataElements?.Count is not > 0
            && request.ProcessState?.State is null
            && request.ProcessState?.Events?.Count is not > 0
            && request.ExpectedProcessStatus is null or ProcessStatus.Idle;
        bool isTerminalWorkflowDelete =
            !hasUnrelatedMutationOperations
            && IsTerminalWorkflowDeleteInstanceRequest(request, preconditions, idempotencyKey);
        if (!isStandaloneDelete && !isTerminalWorkflowDelete)
        {
            return BadRequest(
                "deleteInstance cannot be combined with other aggregate mutation operations."
            );
        }

        return null;
    }

    private static bool IsTerminalWorkflowDeleteInstanceRequest(
        InstanceMutationRequest request,
        VersionPreconditions preconditions,
        string idempotencyKey
    )
    {
        ProcessState processState = request.ProcessState?.State;
        return processState?.Ended is not null
            && processState.CurrentTask is null
            && !string.IsNullOrWhiteSpace(processState.EndEvent)
            && processState.Status == ProcessStatus.Idle
            && request.ExpectedProcessStatus == ProcessStatus.Processing
            && preconditions.InstanceVersion is not null
            && preconditions.ProcessStateVersion is not null
            && !string.IsNullOrWhiteSpace(idempotencyKey);
    }

    private ActionResult ValidateDuplicateDataElementMutationIds(
        InstanceMutationRequest mutationRequest
    )
    {
        IEnumerable<Guid> dataElementIds = (
            mutationRequest.UpdateDataElements?.Select(update => update.DataElementId)
            ?? Enumerable.Empty<Guid>()
        ).Concat(
            mutationRequest.DeleteDataElements?.Select(delete => delete.DataElementId)
                ?? Enumerable.Empty<Guid>()
        );

        if (TryFindDuplicateDataElementId(dataElementIds, out Guid duplicateDataElementId))
        {
            return BadRequest(
                $"dataElementId '{duplicateDataElementId}' is referenced by more than one operation."
            );
        }

        return null;
    }

    private static bool TryFindDuplicateDataElementId(
        IEnumerable<Guid> dataElementIds,
        out Guid duplicateDataElementId
    )
    {
        HashSet<Guid> seen = [];
        foreach (Guid dataElementId in dataElementIds ?? [])
        {
            if (dataElementId == Guid.Empty)
            {
                continue;
            }

            if (!seen.Add(dataElementId))
            {
                duplicateDataElementId = dataElementId;
                return true;
            }
        }

        duplicateDataElementId = Guid.Empty;
        return false;
    }

    private async Task<ActionResult> AuthorizeDeleteInstanceMutation(
        InstanceMutationRequest request
    )
    {
        if (request.DeleteInstance is null)
        {
            return null;
        }

        AuthorizationResult authorizationResult = await _policyAuthorizationService.AuthorizeAsync(
            User,
            resource: null,
            policyName: AuthzConstants.POLICY_INSTANCE_DELETE
        );

        return authorizationResult.Succeeded ? null : Forbid();
    }

    private async Task<ActionResult> AuthorizeCompleteConfirmationMutation(
        InstanceMutationRequest request
    )
    {
        if (!request.AddCompleteConfirmation)
        {
            return null;
        }

        if (User.GetOrg() is null)
        {
            return Forbid();
        }

        AuthorizationResult authorizationResult = await _policyAuthorizationService.AuthorizeAsync(
            User,
            resource: null,
            policyName: AuthzConstants.POLICY_INSTANCE_COMPLETE
        );

        return authorizationResult.Succeeded ? null : Forbid();
    }

    // As Storage does, a caller who may not write one of the data types gets 403 before the deletion-period, process
    // status and task-binding checks. Data types and data elements that don't resolve are refused per element later.
    private async Task<ActionResult> AuthorizeDataTypeWrites(
        InstanceMutationRequest request,
        SignRequest sign,
        Instance instance,
        Dictionary<Guid, DataElement> existingDataElements,
        Application application,
        CancellationToken cancellationToken
    )
    {
        IEnumerable<string> dataTypeIds = EnumerateRequestedDataTypeWrites(request, sign, existingDataElements)
            .Select(write => write.DataTypeId)
            .Distinct(StringComparer.Ordinal);

        foreach (string dataTypeId in dataTypeIds)
        {
            DataType dataType = application.DataTypes.FirstOrDefault(e => e.Id == dataTypeId);
            if (
                dataType is not null
                && await dataType.CanWrite(_authorizationService, instance, cancellationToken) is not true
            )
            {
                return Forbid();
            }
        }

        return null;
    }

    private static ActionResult ValidateTaskBindings(
        InstanceMutationRequest mutationRequest,
        SignRequest sign,
        Dictionary<Guid, DataElement> existingDataElements,
        Instance instance,
        Application application
    )
    {
        foreach (
            (string dataTypeId, bool isDelete) in EnumerateRequestedDataTypeWrites(
                mutationRequest,
                sign,
                existingDataElements
            )
        )
        {
            // The per-write validation after this rejects undeclared data types.
            DataType dataType = application.DataTypes.FirstOrDefault(e => e.Id == dataTypeId);
            if (dataType?.GetTaskBindingConflict(instance, isDelete) is { } conflict)
            {
                return conflict;
            }
        }

        return null;
    }

    private static IEnumerable<(string DataTypeId, bool IsDelete)> EnumerateRequestedDataTypeWrites(
        InstanceMutationRequest mutationRequest,
        SignRequest sign,
        Dictionary<Guid, DataElement> existingDataElements
    )
    {
        foreach (
            InstanceMutationCreateDataElement create in (mutationRequest.CreateDataElements ?? []).Where(
                create => !string.IsNullOrWhiteSpace(create.DataType)
            )
        )
        {
            yield return (create.DataType, false);
        }

        // The sign document is one more create.
        if (!string.IsNullOrWhiteSpace(sign?.SignatureDocumentDataType))
        {
            yield return (sign.SignatureDocumentDataType, false);
        }

        // Updates and deletes take the data type from the existing element; the per-write validation
        // answers 404 for an element that does not exist.
        foreach (InstanceMutationUpdateDataElement update in mutationRequest.UpdateDataElements ?? [])
        {
            if (
                existingDataElements.TryGetValue(update.DataElementId, out DataElement existingDataElement)
                && !string.IsNullOrWhiteSpace(existingDataElement.DataType)
            )
            {
                yield return (existingDataElement.DataType, false);
            }
        }

        foreach (InstanceMutationDeleteDataElement delete in mutationRequest.DeleteDataElements ?? [])
        {
            if (
                existingDataElements.TryGetValue(delete.DataElementId, out DataElement existingDataElement)
                && !string.IsNullOrWhiteSpace(existingDataElement.DataType)
            )
            {
                yield return (existingDataElement.DataType, true);
            }
        }
    }

    private ActionResult ValidateProcessStateRequest(InstanceMutationRequest request)
    {
        if (
            request.ProcessState?.State is not null
            && (
                request.CreateDataElements?.Count > 0
                || request.UpdateDataElements?.Count > 0
                || request.DeleteDataElements?.Count > 0
            )
        )
        {
            return Problem(
                detail: "processState.state cannot be combined with data element creates, updates or deletes.",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        return null;
    }

    private static ActionResult ValidateCommitPreparedRequest(
        InstanceMutationRequestWithCommitPrepared request
    )
    {
        if (request.CommitPrepared is null)
        {
            return null;
        }

        if (request.CommitPrepared.Id == Guid.Empty)
        {
            return InvalidMutationRequest("commitPrepared.id is required.");
        }

        // The prepared writes are made in the task that prepared them, so the processing claim in
        // commitPrepared is the only process change a commit can make.
        if (
            request.CreateDataElements?.Count > 0
            || request.UpdateDataElements?.Count > 0
            || request.DeleteDataElements?.Count > 0
            || request.DeleteInstance is not null
            || request.DataValues?.Count > 0
            || request.PresentationTexts?.Count > 0
            || request.AddCompleteConfirmation
            || request.ProcessState is not null
        )
        {
            return InvalidMutationRequest(
                "commitPrepared cannot be combined with other aggregate mutation operations."
            );
        }

        return null;
    }

    private static ActionResult ValidatePrepareRequest(InstanceMutationPrepareRequest request)
    {
        SignRequest sign = request.Sign;
        if (sign is null)
        {
            bool hasDataWrites =
                request.CreateDataElements?.Count > 0
                || request.UpdateDataElements?.Count > 0
                || request.DeleteDataElements?.Count > 0
                || request.DataValues?.Count > 0
                || request.PresentationTexts?.Count > 0;
            return hasDataWrites
                ? null
                : InvalidMutationRequest("A prepare needs data writes, a sign, or both.");
        }

        if (SigningService.ValidateSignRequest(sign) is { } signRequestError)
        {
            return InvalidMutationRequest(signRequestError.ErrorMessage);
        }

        if (string.IsNullOrWhiteSpace(sign.SignatureDocumentDataType))
        {
            return InvalidMutationRequest("sign.signatureDocumentDataType is required.");
        }

        if (sign.DataElementSignatures is null)
        {
            return InvalidMutationRequest("sign.dataElementSignatures is required.");
        }

        if (
            sign.DataElementSignatures.Exists(signature =>
                !Guid.TryParse(signature?.DataElementId, out _)
            )
        )
        {
            return InvalidMutationRequest(
                "sign.dataElementSignatures[].dataElementId must be a data element id."
            );
        }

        return null;
    }

    // Storage validates the sign with the rest of its mutation plan. LocalTest has no plan, so it takes the request's
    // deletes and returns the signed elements.
    private static (List<DataElement> SignedDataElements, ActionResult Problem) ValidateSignPlan(
        SignRequest sign,
        Dictionary<Guid, DataElement> existingDataElements,
        Application application,
        List<InstanceMutationDataElementDelete> deleteDataElements
    )
    {
        (DataType signatureDataType, ActionResult dataTypeProblem) = GetDataType(
            application,
            sign.SignatureDocumentDataType
        );
        if (signatureDataType is null)
        {
            return (null, dataTypeProblem);
        }

        List<DataElement> signedDataElements = [];
        foreach (SignRequest.DataElementSignature signature in sign.DataElementSignatures)
        {
            Guid dataElementId = Guid.Parse(signature.DataElementId);
            if (
                !existingDataElements.TryGetValue(dataElementId, out DataElement dataElement)
                || dataElement.DeleteStatus?.IsHardDeleted == true
                || deleteDataElements.Exists(delete => new Guid(delete.DataElement.Id) == dataElementId)
            )
            {
                return (
                    null,
                    InvalidMutationRequest(
                        $"Data element {dataElementId} cannot be signed: the instance has no such data element once the mutation is applied."
                    )
                );
            }

            signedDataElements.Add(dataElement);
        }

        return (signedDataElements, null);
    }

    // Each signed data element is hashed as the mutation leaves it: with the content an update
    // stages for it, or else as stored.
    private static Dictionary<Guid, string> GetSignedBlobStoragePaths(
        List<DataElement> signedDataElements,
        List<InstanceMutationDataElementUpdate> updateDataElements
    )
    {
        Dictionary<Guid, string> blobStoragePaths = [];
        foreach (DataElement dataElement in signedDataElements)
        {
            Guid dataElementId = Guid.Parse(dataElement.Id);
            // LocalTest's update carries the blob it staged in its property list.
            InstanceMutationDataElementUpdate contentUpdate = updateDataElements.Find(update =>
                update.Properties.ContainsKey("/blobStoragePath")
                && update.DataElementId == dataElementId
            );
            blobStoragePaths[dataElementId] = contentUpdate is null
                ? dataElement.BlobStoragePath
                : (string)contentUpdate.Properties["/blobStoragePath"];
        }

        return blobStoragePaths;
    }

    private static InstanceStatus BuildHardDeleteStatus(InstanceStatus currentStatus, DateTime now)
    {
        InstanceStatus status = currentStatus ?? new InstanceStatus();
        status.IsHardDeleted = true;
        status.IsSoftDeleted = true;
        status.HardDeleted = now;
        status.SoftDeleted ??= now;
        return status;
    }

    private (string IdempotencyKey, ActionResult Error) TryReadMutationIdempotencyKey(
        VersionPreconditions preconditions
    )
    {
        if (!Request.Headers.TryGetValue(StorageHeaders.IdempotencyKey, out StringValues values))
        {
            return (null, null);
        }

        if (values.Count != 1 || string.IsNullOrWhiteSpace(values[0]))
        {
            return (
                null,
                BadRequest($"{StorageHeaders.IdempotencyKey} must contain one non-empty value.")
            );
        }

        string idempotencyKey = values[0];
        if (idempotencyKey.Length > 200)
        {
            return (
                null,
                BadRequest($"{StorageHeaders.IdempotencyKey} must be at most 200 characters.")
            );
        }

        if (!Guid.TryParse(idempotencyKey, out Guid parsedIdempotencyKey))
        {
            return (null, BadRequest($"{StorageHeaders.IdempotencyKey} must be a valid GUID."));
        }

        if (preconditions.InstanceVersion is null)
        {
            return (
                null,
                BadRequest(
                    $"{StorageHeaders.IdempotencyKey} requires {StorageHeaders.IfInstanceVersionMatch}."
                )
            );
        }

        return (parsedIdempotencyKey.ToString(), null);
    }

    private async Task<(
        string BlobVersionId,
        string BlobStoragePath,
        long Size,
        DateTimeOffset BlobTimestamp,
        ActionResult Error
    )> StageBlob(
        Instance instance,
        Application application,
        Guid instanceGuid,
        Guid dataElementId,
        MutationContentPart contentPart,
        List<StagedBlob> stagedBlobs,
        CancellationToken cancellationToken
    )
    {
        if (contentPart.Length == 0)
        {
            return (null, null, 0, default, UnprocessableEntity("Could not process attached file"));
        }

        string blobVersionId = await _dataRepository.CreateBlobVersionId(
            instanceGuid,
            dataElementId,
            instance.AppId,
            instance.Org,
            application.StorageAccountNumber,
            cancellationToken
        );
        string versionedBlobStoragePath = BlobRepository.GetVersionedBlobPath(
            instance.AppId,
            instanceGuid.ToString(),
            blobVersionId
        );

        try
        {
            await using Stream stream = contentPart.OpenReadStream();
            (long blobSize, DateTimeOffset blobTimestamp) = await _blobRepository.WriteBlob(
                instance.Org,
                stream,
                versionedBlobStoragePath,
                application.StorageAccountNumber
            );

            if (blobSize == 0)
            {
                await DeleteAllocatedBlobVersion(
                    instance.Org,
                    instanceGuid,
                    dataElementId,
                    versionedBlobStoragePath,
                    blobVersionId,
                    application.StorageAccountNumber
                );
                return (
                    null,
                    null,
                    0,
                    default,
                    UnprocessableEntity("Could not process attached file")
                );
            }

            stagedBlobs.Add(
                new StagedBlob(
                    instance.Org,
                    instanceGuid,
                    dataElementId,
                    blobVersionId,
                    versionedBlobStoragePath,
                    application.StorageAccountNumber
                )
            );
            return (blobVersionId, versionedBlobStoragePath, blobSize, blobTimestamp, null);
        }
        catch
        {
            await DeleteAllocatedBlobVersion(
                instance.Org,
                instanceGuid,
                dataElementId,
                versionedBlobStoragePath,
                blobVersionId,
                application.StorageAccountNumber
            );
            throw;
        }
    }

    private Task<(DataType DataType, ActionResult Error)> GetDataTypeAsync(
        Instance instance,
        string dataTypeId,
        Application application,
        CancellationToken cancellationToken
    )
    {
        DataType dataType = application.DataTypes.FirstOrDefault(e => e.Id == dataTypeId);

        (DataType DataType, ActionResult Error) result = dataType is null
            ? (
                null,
                NotFound(
                    $"Cannot find data type {dataTypeId} for application {instance.AppId} in storage"
                )
            )
            : (dataType, null);
        return Task.FromResult(result);
    }

    // Storage's lookup, which LocalTest's creates, updates and deletes do not use yet: they answer 404 for an
    // undeclared data type.
    private static (DataType DataType, ActionResult Problem) GetDataType(
        Application application,
        string dataTypeId
    )
    {
        DataType dataTypeDefinition = application.DataTypes.FirstOrDefault(e => e.Id == dataTypeId);

        return dataTypeDefinition is null
            ? (null, DataTypeNotDeclared())
            : (dataTypeDefinition, null);
    }

    private static JsonResult DataTypeNotDeclared() =>
        ProblemResult(
            new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Type = "data_type_not_declared",
                Title = "Data type not declared",
                Detail = "Requested element type is not declared in application metadata",
            }
        );

    private static JsonResult InvalidMutationRequest(string detail) =>
        ProblemResult(
            new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Type = "invalid_mutation_request",
                Title = "Invalid mutation request",
                Detail = detail,
            }
        );

    private static JsonResult ProblemResult(ProblemDetails problem) =>
        new(problem) { ContentType = "application/problem+json", StatusCode = problem.Status };

    private static Dictionary<string, object> BuildMetadataPropertyList(
        InstanceMutationUpdateDataElement update
    )
    {
        Dictionary<string, object> propertyList = [];

        if (update.ContentType is not null)
        {
            propertyList["/contentType"] = update.ContentType;
        }

        if (update.Filename is not null)
        {
            propertyList["/filename"] = update.Filename;
        }

        if (update.Refs is not null)
        {
            propertyList["/refs"] = update.Refs;
        }

        if (update.GeneratedFromTask is not null)
        {
            propertyList["/references"] = CreateGeneratedFromTaskReferences(
                update.GeneratedFromTask
            );
        }

        if (update.Metadata is not null)
        {
            propertyList["/metadata"] = update.Metadata;
        }

        if (update.UserDefinedMetadata is not null)
        {
            propertyList["/userDefinedMetadata"] = update.UserDefinedMetadata;
        }

        if (update.Tags is not null)
        {
            propertyList["/tags"] = update.Tags;
        }

        if (update.Locked.HasValue)
        {
            propertyList["/locked"] = update.Locked.Value;
        }

        return propertyList;
    }

    private (string BlobVersionId, ActionResult Error) TryNormalizeExpectedCurrentBlobVersion(
        string expectedCurrentBlobVersion
    )
    {
        if (string.IsNullOrWhiteSpace(expectedCurrentBlobVersion))
        {
            return (null, null);
        }

        string blobVersionId = expectedCurrentBlobVersion.Trim();
        if (!BlobVersionId.TryDecode(blobVersionId, out _))
        {
            return (
                null,
                BadRequest("expectedCurrentBlobVersion must identify a blob version id.")
            );
        }

        return (blobVersionId, null);
    }

    private static DataElement CloneDataElementForScan(
        DataElement dataElement,
        Dictionary<string, object> propertyList,
        string blobStoragePath
    )
    {
        DataElement clone = JsonConvert.DeserializeObject<DataElement>(
            JsonConvert.SerializeObject(dataElement)
        );
        clone.BlobStoragePath = blobStoragePath;

        if (propertyList.TryGetValue("/contentType", out object contentType))
        {
            clone.ContentType = (string)contentType;
        }

        if (propertyList.TryGetValue("/filename", out object filename))
        {
            clone.Filename = (string)filename;
        }

        if (propertyList.TryGetValue("/size", out object size))
        {
            clone.Size = (long)size;
        }

        if (propertyList.TryGetValue("/fileScanResult", out object fileScanResult))
        {
            clone.FileScanResult = (FileScanResult)fileScanResult;
        }

        if (propertyList.TryGetValue("/lastChanged", out object lastChanged))
        {
            clone.LastChanged = (DateTime)lastChanged;
        }

        if (propertyList.TryGetValue("/lastChangedBy", out object lastChangedBy))
        {
            clone.LastChangedBy = (string)lastChangedBy;
        }

        return clone;
    }

    private async Task WriteVersionResponseHeaders(
        Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        VersionPreconditionHelper.WriteVersionResponseHeaders(
            Response,
            await _instanceRepository.ReadVersions(instanceGuid, cancellationToken)
        );
    }

    private void WriteVersionResponseHeaders(InstanceVersionResult versions)
    {
        VersionPreconditionHelper.WriteVersionResponseHeaders(Response, versions);
    }

    private static string FirstNonEmpty(string primary, string fallback) =>
        string.IsNullOrEmpty(primary) ? fallback : primary;

    private static List<Reference> CreateGeneratedFromTaskReferences(string generatedFromTask)
    {
        if (string.IsNullOrEmpty(generatedFromTask))
        {
            return null;
        }

        return
        [
            new Reference
            {
                Relation = RelationType.GeneratedFrom,
                Value = generatedFromTask,
                ValueType = ReferenceType.Task,
            },
        ];
    }

    private async Task DeleteAllocatedBlobVersion(
        string org,
        Guid instanceGuid,
        Guid dataElementId,
        string blobStoragePath,
        string blobVersionId,
        int? storageAccountNumber
    )
    {
        if (string.IsNullOrEmpty(blobVersionId))
        {
            return;
        }

        if (!string.IsNullOrEmpty(blobStoragePath))
        {
            try
            {
                await _blobRepository.DeleteBlob(org, blobStoragePath, storageAccountNumber);
            }
            catch
            {
                return;
            }
        }

        try
        {
            await _dataRepository.DeleteBlobVersion(
                instanceGuid,
                dataElementId,
                blobVersionId,
                CancellationToken.None
            );
        }
        catch
        {
            // Best-effort compensation must not hide the original metadata failure.
        }
    }

    private sealed record StagedMutation(
        InstanceMutationCommit Commit,
        List<StagedBlob> StagedBlobs,
        List<FileScanCandidate> FileScanCandidates,
        List<DataElement> PostCommitBlobCleanupDataElements,
        PreparedSignDocument SignDocument
    );

    private sealed record StagedBlob(
        string Org,
        Guid InstanceGuid,
        Guid DataElementId,
        string BlobVersionId,
        string BlobStoragePath,
        int? StorageAccountNumber
    );

    private sealed record FileScanCandidate(
        DataElement DataElement,
        DataType DataType,
        DateTimeOffset BlobTimestamp
    );

    private sealed record MutationContentPart(byte[] Bytes, string ContentType, string FileName)
    {
        public long Length => Bytes.LongLength;

        public Stream OpenReadStream() => new MemoryStream(Bytes);
    }
}
