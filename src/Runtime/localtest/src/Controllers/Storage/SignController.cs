#nullable disable

using System;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Platform.Storage.Controllers;

/// <summary>
/// Handles operations for signing all or a subset of dataelements for an instance
/// </summary>
[Route("storage/api/v1/instances")]
[ApiController]
public class SignController : StorageControllerBase
{
    private readonly ISigningService _signingService;

    /// <summary>
    /// Initializes a new instance of the <see cref="SignController"/> class
    /// </summary>
    /// <param name="signingService">An instance service with instance related business logic.</param>
    public SignController(ISigningService signingService)
    {
        _signingService = signingService;
    }

    /// <summary>
    /// Create signature document from listed data elements.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The guid of the instance.</param>
    /// <param name="signRequest">Sign request containing data element ids and sign status.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    [Authorize(Policy = AuthzConstants.POLICY_INSTANCE_SIGN)]
    [HttpPost("{instanceOwnerPartyId:int}/{instanceGuid:guid}/sign")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [Produces("application/json")]
    public async Task<ActionResult> Sign(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromBody] SignRequest signRequest,
        CancellationToken cancellationToken
    )
    {
        if (
            string.IsNullOrEmpty(signRequest?.Signee?.UserId)
            && signRequest?.Signee?.SystemUserId is null
        )
        {
            return Problem(
                "The 'UserId' or 'SystemUserId' parameter must be defined for signee.",
                null,
                400
            );
        }

        var performedBy = User.GetUserOrOrgNo();
        if (string.IsNullOrEmpty(performedBy))
        {
            return Unauthorized();
        }

        (VersionPreconditions preconditions, ProblemDetails versionProblem) =
            VersionPreconditionHelper.TryParse(Request);
        if (versionProblem is not null)
        {
            return Problem(versionProblem);
        }

        SignDocumentCreateResult result;
        try
        {
            result = await _signingService.CreateSignDocument(
                instanceGuid,
                signRequest,
                performedBy,
                cancellationToken,
                preconditions.InstanceVersion,
                preconditions.ProcessStateVersion
            );
        }
        catch (StorageVersionMismatchException exception)
        {
            return Problem(VersionPreconditionHelper.VersionMismatch(Response, exception));
        }
        catch (ProcessStatusConflictException exception)
        {
            return Conflict(exception.Message);
        }

        if (result.Created)
        {
            if (result.InstanceVersion is not null && result.ProcessStateVersion is not null)
            {
                VersionPreconditionHelper.WriteVersionResponseHeaders(
                    Response,
                    result.InstanceVersion.Value,
                    result.ProcessStateVersion.Value
                );
            }

            return StatusCode(201, "SignDocument is created");
        }

        return Problem(result.ServiceError.ErrorMessage, null, result.ServiceError.ErrorCode);
    }
}
