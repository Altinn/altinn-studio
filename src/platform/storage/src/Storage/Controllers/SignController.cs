#nullable disable

using System;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Authorization;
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
    private readonly IAuthorization _authorizationService;

    /// <summary>
    /// Initializes a new instance of the <see cref="SignController"/> class
    /// </summary>
    /// <param name="signingService">An instance service with instance related business logic.</param>
    /// <param name="authorizationService">the authorization service</param>
    public SignController(ISigningService signingService, IAuthorization authorizationService)
    {
        _signingService = signingService;
        _authorizationService = authorizationService;
    }

    /// <summary>
    /// Create signature document from listed data elements.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The guid of the instance.</param>
    /// <param name="signRequest">Sign request containing data element ids and sign status.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <param name="ifInstanceVersionMatch">Optional expected aggregate instance version.</param>
    /// <param name="ifProcessStateVersionMatch">Optional expected process-state version.</param>
    [Authorize]
    [HttpPost("{instanceOwnerPartyId:int}/{instanceGuid:guid}/sign")]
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
    public async Task<ActionResult> Sign(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromBody] SignRequest signRequest,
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

        (InstanceInternal instance, ProblemDetails problem) =
            await _authorizationService.GetAuthorizedInstance(
                instanceOwnerPartyId,
                instanceGuid,
                AuthorizationActions.Sign,
                includeElements: true,
                cancellationToken
            );
        if (problem is not null)
        {
            return Problem(problem);
        }

        SignDocumentCreateResult result;
        try
        {
            result = await _signingService.CreateSignDocument(
                instance,
                signRequest,
                performedBy,
                preconditions.InstanceVersion,
                preconditions.ProcessStateVersion,
                cancellationToken
            );
        }
        catch (StorageVersionMismatchException exception)
        {
            return Problem(VersionPreconditionHelper.VersionMismatch(Response, exception));
        }
        catch (ProcessStatusConflictException exception)
        {
            return Problem(InstanceProblems.ProcessStatusConflict(exception));
        }
        catch (RepositoryException exception) when (exception.StatusCodeSuggestion.HasValue)
        {
            return Problem(InstanceProblems.Repository(exception));
        }

        if (result.Created)
        {
            VersionPreconditionHelper.WriteVersionResponseHeaders(Response, result.Versions);
            return StatusCode(201, "SignDocument is created");
        }

        ServiceError serviceError = result.ServiceError;
        return Problem(serviceError.ErrorMessage, null, serviceError.ErrorCode);
    }
}
