using System;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.ModelBinding.Constants;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.TypedHttpClients.AltinnStorage;
using Altinn.Studio.Designer.TypedHttpClients.AltinnStorage.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Rest.TransientFaultHandling;

namespace Altinn.Studio.Designer.Controllers.Admin;

[ApiController]
[AutoValidateAntiforgeryToken]
[Authorize]
[Route("designer/api/v1/admin/[controller]/{org}/{env}")]
public class InstancesController : ControllerBase
{
    private readonly ILogger<InstancesController> _logger;
    private readonly IAltinnStorageInstancesClient _instancesClient;
    private readonly IAdminAuditLogger _auditLogger;

    public InstancesController(
        IAltinnStorageInstancesClient instancesClient,
        IAdminAuditLogger auditLogger,
        ILogger<InstancesController> logger
    )
    {
        _instancesClient = instancesClient;
        _auditLogger = auditLogger;
        _logger = logger;
    }

    [HttpGet("{app}")]
    [Authorize(Policy = AltinnPolicy.MustHaveAdminPermission)]
    public async Task<ActionResult<InstancesResponse>> GetInstances(
        string org,
        string env,
        string app,
        [FromQuery] string? continuationToken,
        [FromQuery] string? currentTask,
        [FromQuery] bool? isArchived,
        [FromQuery] string? archiveReference,
        [FromQuery] bool? confirmed,
        [FromQuery] bool? isProcessComplete,
        [FromQuery] bool? isSoftDeleted,
        [FromQuery] bool? isHardDeleted,
        [FromQuery] DateOnly? createdBefore,
        [FromQuery] int? size,
        CancellationToken ct
    )
    {
        // The query in storage can be quite slow, so we should limit to reasonable searches only
        if (
            !string.IsNullOrEmpty(archiveReference)
            && !AltinnRegexes.AltinnInstanceIdRegex().IsMatch(archiveReference)
            && !AltinnRegexes.AltinnArchiveReferenceRegex().IsMatch(archiveReference)
        )
        {
            return StatusCode(StatusCodes.Status400BadRequest);
        }

        try
        {
            var queryResponse = await _instancesClient.GetInstances(
                org,
                env,
                app,
                continuationToken,
                currentTask,
                isArchived,
                archiveReference,
                confirmed,
                isProcessComplete,
                isSoftDeleted,
                isHardDeleted,
                createdBefore,
                size,
                ct
            );
            return new InstancesResponse()
            {
                Instances = queryResponse.Instances,
                ContinuationToken = queryResponse.Next,
            };
        }
        catch (HttpRequestWithStatusException ex)
        {
            return StatusCode((int)ex.StatusCode);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
    }

    [HttpGet("{app}/{instanceId}")]
    [Authorize(Policy = AltinnPolicy.MustHaveAdminPermission)]
    public async Task<ActionResult<SimpleInstanceDetails>> GetInstanceDetails(
        string org,
        string env,
        string app,
        string instanceId,
        CancellationToken ct
    )
    {
        try
        {
            return await _instancesClient.GetInstanceDetails(org, env, app, instanceId, ct);
        }
        catch (HttpRequestWithStatusException ex)
        {
            return StatusCode((int)ex.StatusCode);
        }
        catch (OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
    }

    [HttpDelete("{app}/{instanceId}")]
    [Authorize(Policy = AltinnPolicy.MustBeOrgOwner)]
    public async Task<IActionResult> DeleteInstance(
        string org,
        string env,
        string app,
        string instanceId,
        CancellationToken ct
    )
    {
        // The audit log entry is durably committed before the deletion is sent to storage,
        // so a deletion can never happen without an audit trace.
        long auditEntryId = await _auditLogger.LogInstanceDeletionRequestedAsync(org, env, app, instanceId, ct);

        try
        {
            await _instancesClient.DeleteInstance(org, env, app, instanceId, ct);
        }
        catch
        {
            await TryLogDeletionFailedAsync(auditEntryId);
            throw;
        }

        // Once storage has deleted the instance, a client disconnect must not prevent
        // the completion from being recorded.
        await _auditLogger.LogInstanceDeletionCompletedAsync(auditEntryId, CancellationToken.None);
        return NoContent();
    }

    private async Task TryLogDeletionFailedAsync(long auditEntryId)
    {
        try
        {
            await _auditLogger.LogInstanceDeletionFailedAsync(auditEntryId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to mark admin audit log entry {AuditEntryId} as failed", auditEntryId);
        }
    }
}
