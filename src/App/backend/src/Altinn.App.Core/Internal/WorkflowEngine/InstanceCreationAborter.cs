using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.WorkflowEngine;

/// <summary>
/// What became of an instance whose creation failed.
/// </summary>
internal enum InstanceCreationAbortOutcome
{
    /// <summary>
    /// The instance is deleted.
    /// </summary>
    Deleted,

    /// <summary>
    /// The instance is kept as it was, and its workflow can be resumed.
    /// </summary>
    NotDeleted,

    /// <summary>
    /// The workflow no longer holds the instance, but the instance is not deleted. It is left <c>idle</c> and
    /// half-created, and a resume of the workflow cannot finish it.
    /// </summary>
    ReleasedButNotDeleted,
}

/// <summary>
/// Deletes an instance whose workflow failed before it created the instance, so that the caller can create the
/// instance again, as in v8. It acts only when nothing but the failed workflow has touched the instance: every write
/// is fenced on the versions it expects, and any write or read that fails leaves the instance as it is, for a resume
/// or for someone to look at. The instance is deleted as the caller, who therefore needs the <c>delete</c> right.
/// </summary>
internal sealed class InstanceCreationAborter
{
    private static readonly IReadOnlyDictionary<string, StorageInstanceMutationContent> _noContentParts =
        new Dictionary<string, StorageInstanceMutationContent>();

    private readonly IWorkflowEngineClient _workflowEngineClient;
    private readonly IInstanceClientWithStorageMetadata _instanceClient;
    private readonly IInstanceMutationClient _mutationClient;
    private readonly IAuthorizationService _authorizationService;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly AppIdentifier _appIdentifier;
    private readonly ILogger<InstanceCreationAborter> _logger;
    private readonly Telemetry? _telemetry;

    public InstanceCreationAborter(
        IWorkflowEngineClient workflowEngineClient,
        IInstanceClientWithStorageMetadata instanceClient,
        IInstanceMutationClient mutationClient,
        IAuthorizationService authorizationService,
        IHttpContextAccessor httpContextAccessor,
        AppIdentifier appIdentifier,
        ILogger<InstanceCreationAborter> logger,
        Telemetry? telemetry = null
    )
    {
        _workflowEngineClient = workflowEngineClient;
        _instanceClient = instanceClient;
        _mutationClient = mutationClient;
        _authorizationService = authorizationService;
        _httpContextAccessor = httpContextAccessor;
        _appIdentifier = appIdentifier;
        _logger = logger;
        _telemetry = telemetry;
    }

    /// <param name="instance">The instance that was being created.</param>
    /// <param name="versionsAtEnqueue">
    /// The versions Storage held for the instance when its workflow was enqueued. An instance that the workflow never
    /// claimed is deleted only while it is still at them.
    /// </param>
    /// <param name="workflowId">The workflow that failed. It must have stopped.</param>
    /// <param name="cancellationToken">Cancels the abort.</param>
    public async Task<InstanceCreationAbortOutcome> Abort(
        Instance instance,
        StorageVersionMetadata versionsAtEnqueue,
        Guid workflowId,
        CancellationToken cancellationToken
    )
    {
        var instanceIdentifier = new InstanceIdentifier(instance);
        StorageVersionMetadata deleteAt;
        bool released = false;
        try
        {
            if (!await CallerMayDelete(instance, cancellationToken))
            {
                return InstanceCreationAbortOutcome.NotDeleted;
            }

            InstanceWithStorageMetadata current = await _instanceClient.GetInstanceWithStorageMetadata(
                instance,
                cancellationToken: cancellationToken
            );
            if (current.Instance.Process?.Status == ProcessStatus.Processing)
            {
                deleteAt = await Release(instanceIdentifier, current, cancellationToken);
                released = true;
            }
            else
            {
                deleteAt = versionsAtEnqueue;
            }

            await Delete(instanceIdentifier, deleteAt, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The message of a PlatformHttpException holds Storage's response body, which does not go in a log
            _logger.LogError(
                exception is PlatformHttpException ? null : exception,
                "Could not delete instance {InstanceId}, whose workflow {WorkflowId} failed before it created the "
                    + "instance. Storage answered {StatusCode}. The instance is left {State}.",
                instance.Id,
                workflowId,
                (exception as PlatformHttpException)?.StatusCode,
                released ? "idle and half-created" : "as it was"
            );
            return released
                ? InstanceCreationAbortOutcome.ReleasedButNotDeleted
                : InstanceCreationAbortOutcome.NotDeleted;
        }

        _telemetry?.InstanceDeleted(instance);
        await TryAbandonWorkflow(instance, workflowId, cancellationToken);
        return InstanceCreationAbortOutcome.Deleted;
    }

    /// <summary>
    /// Whether the caller has the rights Storage asks for on the delete: <c>write</c>, as for every save, and
    /// <c>delete</c>. Checked first, so that the instance is not released for a delete that Storage would refuse.
    /// </summary>
    private async Task<bool> CallerMayDelete(Instance instance, CancellationToken cancellationToken)
    {
        if (_httpContextAccessor.HttpContext?.User is not { } caller)
        {
            return false;
        }

        InstanceIdentifier instanceIdentifier = new(instance);
        string? taskId = instance.Process?.CurrentTask?.ElementId;
        foreach (string action in (string[])["write", "delete"])
        {
            if (
                !await _authorizationService.AuthorizeAction(
                    _appIdentifier,
                    instanceIdentifier,
                    caller,
                    action,
                    taskId,
                    cancellationToken
                )
            )
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Releases an instance that the failed workflow holds, as the workflow's own release step does, and returns the
    /// versions Storage then holds. Only the workflow writes to an instance while it is held, so the versions read
    /// just before are the workflow's last.
    /// </summary>
    private async Task<StorageVersionMetadata> Release(
        InstanceIdentifier instanceIdentifier,
        InstanceWithStorageMetadata held,
        CancellationToken cancellationToken
    )
    {
        ProcessState state = held.Instance.Process.Copy();
        state.Status = ProcessStatus.Idle;
        InstanceMutationWithStorageMetadata released = await _mutationClient.CommitInstanceMutationWithStorageMetadata(
            instanceIdentifier.InstanceOwnerPartyId,
            instanceIdentifier.InstanceGuid,
            new StorageInstanceMutationRequest
            {
                ExpectedProcessStatus = ProcessStatus.Processing,
                ProcessState = new StorageInstanceMutationProcessStateUpdate { State = state, Events = [] },
            },
            _noContentParts,
            StorageAuthenticationMethod.ServiceOwner(),
            new StorageWritePreconditions(
                ProcessStateVersion: held.Metadata.ProcessStateVersion,
                InstanceVersion: held.Metadata.InstanceVersion,
                IdempotencyKey: Guid.NewGuid().ToString()
            ),
            cancellationToken
        );
        return released.Metadata;
    }

    private async Task Delete(
        InstanceIdentifier instanceIdentifier,
        StorageVersionMetadata versions,
        CancellationToken cancellationToken
    )
    {
        await _mutationClient.CommitInstanceMutationWithStorageMetadata(
            instanceIdentifier.InstanceOwnerPartyId,
            instanceIdentifier.InstanceGuid,
            new StorageInstanceMutationRequest
            {
                ExpectedProcessStatus = ProcessStatus.Idle,
                DeleteInstance = new StorageInstanceMutationDeleteInstance { Hard = true },
            },
            _noContentParts,
            authenticationMethod: null,
            new StorageWritePreconditions(
                ProcessStateVersion: versions.ProcessStateVersion,
                InstanceVersion: versions.InstanceVersion,
                IdempotencyKey: Guid.NewGuid().ToString()
            ),
            cancellationToken
        );
    }

    /// <summary>
    /// Writes the failed workflow off, so that it no longer counts as a failure. A workflow that stays failed is
    /// harmless: its instance is gone.
    /// </summary>
    private async Task TryAbandonWorkflow(Instance instance, Guid workflowId, CancellationToken cancellationToken)
    {
        try
        {
            await _workflowEngineClient.AbandonWorkflow(
                $"{_appIdentifier.Org}/{_appIdentifier.App}",
                workflowId,
                cancellationToken
            );
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                exception,
                "Could not abandon workflow {WorkflowId} after its instance {InstanceId} was deleted. It stays as a "
                    + "failed workflow until it is abandoned.",
                workflowId,
                instance.Id
            );
        }
    }
}
