using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Configuration;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Altinn.Platform.Storage.Controllers;

/// <summary>
/// API for managing the instance event element
/// </summary>
[Route("storage/api/v1/instances/{instanceOwnerPartyId}/{instanceGuid}/events")]
[ApiController]
public class InstanceEventsController : StorageControllerBase
{
    private readonly IAuthorization _authorizationService;
    private readonly IInstanceEventRepository _repository;
    private readonly WolverineSettings _wolverineSettings;

    /// <summary>
    /// Initializes a new instance of the <see cref="InstanceEventsController"/> class
    /// </summary>
    /// <param name="authorizationService">the authorization service</param>
    /// <param name="instanceEventRepository">the instance event repository handler</param>
    /// <param name="wolverineSettings">Wolverine settings</param>
    public InstanceEventsController(
        IAuthorization authorizationService,
        IInstanceEventRepository instanceEventRepository,
        IOptions<WolverineSettings> wolverineSettings
    )
    {
        _authorizationService = authorizationService;
        _repository = instanceEventRepository;
        _wolverineSettings = wolverineSettings.Value;
    }

    /// <summary>
    /// Inserts new instance event into the instanceEvent collection.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that the event is associated with.</param>
    /// <param name="instanceEvent">The instance event object to be inserted</param>
    /// <returns>The stored instance event.</returns>
    [Authorize]
    [HttpPost]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status201Created)]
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
    public async Task<ActionResult<string>> Post(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        [FromBody] InstanceEvent instanceEvent
    )
    {
        if (instanceEvent?.InstanceId == null)
        {
            return Problem(
                detail: "Missing parameter values: instance event must exist and instanceId must be set",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        if (!IsRouteInstance(instanceEvent.InstanceId, instanceOwnerPartyId, instanceGuid))
        {
            return Problem(
                new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Type = "instance_event_instance_mismatch",
                    Title = "Instance event for another instance",
                    Detail =
                        "The instanceId of the instance event must be the instance in the route.",
                }
            );
        }

        instanceEvent.Created = instanceEvent.Created?.ToUniversalTime() ?? DateTime.UtcNow;

        (InstanceInternal? instance, ProblemDetails? problem) =
            await _authorizationService.GetAuthorizedInstance(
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

        InstanceEvent result = await _repository.InsertInstanceEvent(
            instanceEvent,
            _wolverineSettings.EnableSending ? instance : null
        );
        if (result == null)
        {
            return Problem(
                detail: "Unable to write new instance event to database",
                statusCode: StatusCodes.Status400BadRequest
            );
        }

        return Created(result.Id.ToString(), result);
    }

    /// <summary>
    /// Get information about one specific event.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that the event is associated with.</param>
    /// <param name="eventGuid">The unique id of the specific event to retrieve.</param>
    /// <returns>Information about the specified event.</returns>
    [Authorize]
    [HttpGet("{eventGuid:guid}")]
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
    public async Task<ActionResult<InstanceEvent>> GetOne(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid eventGuid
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

        InstanceEvent theEvent = await _repository.GetOneEvent(instanceGuid, eventGuid);
        if (theEvent != null)
        {
            return Ok(theEvent);
        }
        else
        {
            return NotFound();
        }
    }

    /// <summary>
    /// Retrieves all instance events related to given instance id, listed event types, and given time frame from instanceEvent collection.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance that the event(s) is associated with.</param>
    /// <param name="eventTypes">Array of event types to filter the events by.</param>
    /// <param name="from">Lower bound for DateTime span to filter events by.</param>
    /// <param name="to">Upper bound for DateTime span to filter events by.</param>
    /// <returns>List of instance events.</returns>
    /// <!--
    /// GET  storage/api/v1/instances/{instanceId}/events
    /// GET  storage/api/v1/instances/{instanceId}/events?eventTypes=deleted,submited
    /// GET  storage/api/v1/instances/{instanceId}/events?from=2019-05-03T11:55:23&to=2019-05-03T12:55:23
    /// GET  storage/api/v1/instances/{instanceId}/events?from=2019-05-03T11:55:23&to=2019-05-03T12:55:23&eventTypes=deleted,submited
    /// -->
    [Authorize]
    [HttpGet]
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
    public async Task<ActionResult<InstanceEventList>> Get(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromQuery] string[] eventTypes,
        [FromQuery] string? from,
        [FromQuery] string? to
    )
    {
        DateTime? fromDateTime = null,
            toDateTime = null;

        if (!(string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)))
        {
            try
            {
                fromDateTime = DateTimeHelper.ParseAndConvertToUniversalTime(from);
                toDateTime = DateTimeHelper.ParseAndConvertToUniversalTime(to);
            }
            catch
            {
                return Problem(
                    detail: "Unable to perform query. Invalid format for time span. Use string format of UTC.",
                    statusCode: StatusCodes.Status400BadRequest
                );
            }
        }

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

        List<InstanceEvent> instanceEvents = await _repository.ListInstanceEvents(
            instanceGuid,
            eventTypes,
            fromDateTime,
            toDateTime
        );

        InstanceEventList instanceEventList = new InstanceEventList
        {
            InstanceEvents = instanceEvents,
        };

        return Ok(instanceEventList);
    }

    /// <summary>
    /// Whether the instance id of an event, <c>{instanceOwnerPartyId}/{instanceGuid}</c> or the instance guid
    /// alone, names the instance in the route. The event is stored for the instance the id names, while the
    /// caller is authorized for the instance in the route.
    /// </summary>
    private static bool IsRouteInstance(
        string instanceId,
        int instanceOwnerPartyId,
        Guid instanceGuid
    ) =>
        instanceId.Split('/') switch
        {
            [var guid] => Guid.TryParse(guid, out Guid eventGuid) && eventGuid == instanceGuid,
            [var partyId, var guid] => partyId
                == instanceOwnerPartyId.ToString(CultureInfo.InvariantCulture)
                && Guid.TryParse(guid, out Guid eventGuid)
                && eventGuid == instanceGuid,
            _ => false,
        };
}
