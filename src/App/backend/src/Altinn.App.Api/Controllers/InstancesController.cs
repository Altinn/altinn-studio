using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using Altinn.App.Api.Extensions;
using Altinn.App.Api.Helpers;
using Altinn.App.Api.Helpers.Patch;
using Altinn.App.Api.Helpers.RequestHandling;
using Altinn.App.Api.Infrastructure.Filters;
using Altinn.App.Api.Mappers;
using Altinn.App.Api.Models;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Events;
using Altinn.App.Core.Internal.Files;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Internal.Prefill;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Profile;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Notifications.Future;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.Validation;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Helpers;
using Altinn.Common.PEP.Interfaces;
using Altinn.Common.PEP.Models;
using Altinn.Platform.Profile.Models;
using Altinn.Platform.Register.Models;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Newtonsoft.Json;
using IProcessEngine = Altinn.App.Core.Internal.Process.IProcessEngine;

namespace Altinn.App.Api.Controllers;

/// <summary>
/// Controller for application instances for app-backend.
/// You can create a new instance (POST), update it (PUT) and retrieve a specific instance (GET).
/// </summary>
[Authorize]
[AutoValidateAntiforgeryTokenIfAuthCookie]
[Route("{org}/{app}/instances")]
[ApiController]
public class InstancesController : ControllerBase
{
    private readonly ILogger<InstancesController> _logger;

    private readonly IInstanceClient _instanceClient;
    private readonly IInstanceClientWithStorageMetadata _instanceClientWithStorageMetadata;
    private readonly IInstanceMutationClient _instanceMutationClient;
    private readonly Core.Internal.Auth.IAuthorizationService _authorizationService;
    private readonly IDataClient _dataClient;
    private readonly IAltinnPartyClient _altinnPartyClient;
    private readonly IRegisterClient _registerClient;
    private readonly IEventsClient _eventsClient;
    private readonly IProfileClient _profileClient;

    private readonly IAppMetadata _appMetadata;
    private readonly AppImplementationFactory _appImplementationFactory;
    private readonly IPDP _pdp;
    private readonly IPrefill _prefillService;
    private readonly AppSettings _appSettings;
    private readonly IProcessEngine _processEngine;
    private readonly IOrganizationClient _orgClient;
    private readonly IHostEnvironment _env;
    private readonly ModelSerializationService _serializationService;
    private readonly InternalPatchService _patchService;
    private readonly ITranslationService _translationService;
    private readonly InstanceDataUnitOfWorkInitializer _instanceDataUnitOfWorkInitializer;
    private readonly IAuthenticationContext _authenticationContext;
    private readonly IDataElementAccessChecker _dataElementAccessChecker;
    private readonly ProcessStateEnricher _processStateEnricher;
    private readonly IFileService _fileService;
    private const long RequestSizeLimit = 2000 * 1024 * 1024;

    /// <summary>
    /// Initializes a new instance of the <see cref="InstancesController"/> class
    /// </summary>
    public InstancesController(
        ILogger<InstancesController> logger,
        IAltinnPartyClient altinnPartyClient,
        IInstanceClient instanceClient,
        IDataClient dataClient,
        IAppMetadata appMetadata,
        IAuthenticationContext authenticationContext,
        IPDP pdp,
        IEventsClient eventsClient,
        IOptions<AppSettings> appSettings,
        IPrefill prefillService,
        IProfileClient profileClient,
        IOrganizationClient orgClient,
        IHostEnvironment env,
        ModelSerializationService serializationService,
        ITranslationService translationService,
        Core.Internal.Auth.IAuthorizationService authorizationService,
        IServiceProvider serviceProvider
    )
    {
        _logger = logger;
        _instanceClient = instanceClient;
        _instanceClientWithStorageMetadata = serviceProvider.GetRequiredService<IInstanceClientWithStorageMetadata>();
        _instanceMutationClient = serviceProvider.GetRequiredService<IInstanceMutationClient>();
        _authorizationService = authorizationService;
        _dataClient = dataClient;
        _appMetadata = appMetadata;
        _altinnPartyClient = altinnPartyClient;
        _registerClient = serviceProvider.GetRequiredService<IRegisterClient>();
        _appImplementationFactory = serviceProvider.GetRequiredService<AppImplementationFactory>();
        _pdp = pdp;
        _eventsClient = eventsClient;
        _appSettings = appSettings.Value;
        _prefillService = prefillService;
        _profileClient = profileClient;
        _processEngine = serviceProvider.GetRequiredService<IProcessEngine>();
        _orgClient = orgClient;
        _env = env;
        _serializationService = serializationService;
        _patchService = serviceProvider.GetRequiredService<InternalPatchService>();
        _translationService = translationService;
        _fileService = serviceProvider.GetRequiredService<IFileService>();
        _instanceDataUnitOfWorkInitializer = serviceProvider.GetRequiredService<InstanceDataUnitOfWorkInitializer>();
        _authenticationContext = authenticationContext;
        _dataElementAccessChecker = serviceProvider.GetRequiredService<IDataElementAccessChecker>();
        _processStateEnricher = serviceProvider.GetRequiredService<ProcessStateEnricher>();
    }

    /// <summary>
    ///  Gets an instance object from storage.
    /// </summary>
    /// <param name="org">unique identifier of the organization responsible for the app</param>
    /// <param name="app">application identifier which is unique within an organization</param>
    /// <param name="instanceOwnerPartyId">unique id of the party that is the owner of the instance</param>
    /// <param name="instanceGuid">unique id to identify the instance</param>
    /// <param name="cancellationToken">cancellation token</param>
    /// <returns>the instance</returns>
    [Authorize]
    [HttpGet("{instanceOwnerPartyId:int}/{instanceGuid:guid}")]
    [Produces("application/json")]
    [ProducesResponseType(typeof(InstanceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> Get(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        EnforcementResult enforcementResult = await AuthorizeAction(
            org,
            app,
            instanceOwnerPartyId,
            instanceGuid,
            "read",
            cancellationToken
        );

        if (!enforcementResult.Authorized)
        {
            return Forbidden(enforcementResult);
        }

        try
        {
            Instance instance = await _instanceClient.GetInstance(
                app,
                org,
                instanceOwnerPartyId,
                instanceGuid,
                cancellationToken: cancellationToken
            );
            SelfLinkHelper.SetInstanceAppSelfLinks(instance, Request);

            string? userOrgClaim = User.GetOrg();

            if (userOrgClaim == null || !org.Equals(userOrgClaim, StringComparison.OrdinalIgnoreCase))
            {
                await _instanceClient.UpdateReadStatus(
                    instanceOwnerPartyId,
                    instanceGuid,
                    "read",
                    cancellationToken: cancellationToken
                );
            }

            var instanceOwnerParty = await _registerClient.GetPartyUnchecked(
                instanceOwnerPartyId,
                cancellationToken: cancellationToken
            );

            var dto = InstanceResponse.From(
                await instance.WithOnlyAccessibleDataElements(_dataElementAccessChecker),
                instanceOwnerParty
            );

            return Ok(dto);
        }
        catch (Exception exception)
        {
            return ExceptionResponse(exception, $"Get instance {instanceOwnerPartyId}/{instanceGuid} failed");
        }
    }

    /// <summary>
    /// Gets an instance object from storage with enriched process state including authorized actions,
    /// read/write access, element types, and process task metadata.
    /// </summary>
    /// <param name="org">unique identifier of the organization responsible for the app</param>
    /// <param name="app">application identifier which is unique within an organization</param>
    /// <param name="instanceOwnerPartyId">unique id of the party that is the owner of the instance</param>
    /// <param name="instanceGuid">unique id to identify the instance</param>
    /// <param name="includeWorkflowStatus">
    /// When false, the live <c>workflow</c> annotation is omitted from the enriched process state
    /// and the read does not consult the workflow engine. Opt-out for bulk/machine-to-machine
    /// consumers that don't need liveness.
    /// </param>
    /// <param name="cancellationToken">cancellation token</param>
    /// <returns>the instance with enriched process state</returns>
    [Authorize]
    [HttpGet("{instanceOwnerPartyId:int}/{instanceGuid:guid}/enriched")]
    [Produces("application/json")]
    [ProducesResponseType(typeof(EnrichedInstanceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetEnriched(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromQuery] bool includeWorkflowStatus = true,
        CancellationToken cancellationToken = default
    )
    {
        EnforcementResult enforcementResult = await AuthorizeAction(
            org,
            app,
            instanceOwnerPartyId,
            instanceGuid,
            "read",
            cancellationToken
        );

        if (!enforcementResult.Authorized)
        {
            return Forbidden(enforcementResult);
        }

        try
        {
            Instance instance = await _instanceClient.GetInstance(
                app,
                org,
                instanceOwnerPartyId,
                instanceGuid,
                cancellationToken: cancellationToken
            );
            SelfLinkHelper.SetInstanceAppSelfLinks(instance, Request);

            string? userOrgClaim = User.GetOrg();

            if (userOrgClaim == null || !org.Equals(userOrgClaim, StringComparison.OrdinalIgnoreCase))
            {
                await _instanceClient.UpdateReadStatus(
                    instanceOwnerPartyId,
                    instanceGuid,
                    "read",
                    cancellationToken: cancellationToken
                );
            }

            var instanceOwnerPartyTask = _registerClient.GetPartyUnchecked(
                instanceOwnerPartyId,
                cancellationToken: cancellationToken
            );
            var processStateTask = _processStateEnricher.Enrich(
                instance,
                instance.Process,
                User,
                includeWorkflowStatus,
                cancellationToken
            );

            await Task.WhenAll(instanceOwnerPartyTask, processStateTask);

            var dto = EnrichedInstanceResponse.From(
                await instance.WithOnlyAccessibleDataElements(_dataElementAccessChecker),
                await instanceOwnerPartyTask,
                await processStateTask
            );

            return Ok(dto);
        }
        catch (Exception exception)
        {
            return ExceptionResponse(exception, $"Get enriched instance {instanceOwnerPartyId}/{instanceGuid} failed");
        }
    }

    /// <summary>
    /// Creates a new instance of an application in platform storage. Clients can send an instance as json or send a
    /// multipart form-data with the instance in the first part named "instance" and the prefill data in the next parts, with
    /// names that correspond to the element types defined in the application metadata.
    /// The data elements are stored. Currently calculate and validate is not implemented.
    /// </summary>
    /// <param name="org">unique identifier of the organization responsible for the app</param>
    /// <param name="app">application identifier which is unique within an organization</param>
    /// <param name="instanceOwnerPartyId">unique id of the party that is the owner of the instance</param>
    /// <param name="language">The currently active user language</param>
    /// <param name="cancellationToken">Cancellation token, populated by the framework</param>
    /// <returns>the created instance</returns>
    [HttpPost]
    [DisableFormValueModelBinding]
    [Produces("application/json")]
    [ProducesResponseType(typeof(InstanceResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(WorkflowInitializationProblemDetails), StatusCodes.Status500InternalServerError)]
    [RequestSizeLimit(RequestSizeLimit)]
    public async Task<ActionResult<InstanceResponse>> Post(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromQuery] int? instanceOwnerPartyId,
        [FromQuery] string? language = null,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrEmpty(org))
        {
            return BadRequest("The path parameter 'org' cannot be empty");
        }

        if (string.IsNullOrEmpty(app))
        {
            return BadRequest("The path parameter 'app' cannot be empty");
        }

        ApplicationMetadata application = _appMetadata.ApplicationMetadata;
        if (VerifyInstantiationPermissions(application, org, app) is { } verificationResult)
            return verificationResult;

        var readResult = await MultipartRequestReader.Read(Request);

        if (!readResult.Success)
        {
            return StatusCode(readResult.Error.Status ?? 500, readResult.Error);
        }

        var requestParts = readResult.Ok;

        Instance? instanceTemplate = ExtractInstanceTemplate(requestParts);
        InstantiationNotification? notification = ExtractInstantiationNotification(requestParts);

        if (instanceOwnerPartyId is null && instanceTemplate is null)
        {
            return BadRequest(
                "Cannot create an instance without an instanceOwner.partyId. Either provide instanceOwner party Id as a query parameter or an instanceTemplate object in the body."
            );
        }

        if (instanceOwnerPartyId is not null && instanceTemplate?.InstanceOwner?.PartyId is not null)
        {
            return BadRequest(
                "You cannot provide an instanceOwnerPartyId as a query param as well as an instance template in the body. Choose one or the other."
            );
        }

        if (instanceTemplate is not null)
        {
            InstanceOwner? lookup = instanceTemplate.InstanceOwner;

            if (
                lookup == null
                || (
                    lookup.PersonNumber == null
                    && lookup.OrganisationNumber == null
                    && lookup.PartyId == null
                    && lookup.ExternalIdentifier == null
                    && lookup.Username == null
                )
            )
            {
                return BadRequest(
                    "Error: instanceOwnerPartyId query parameter is empty and InstanceOwner is missing from instance template. You must populate instanceOwnerPartyId or InstanceOwner"
                );
            }
        }
        else
        {
            if (instanceOwnerPartyId is null)
            {
                return StatusCode(500, "Can't create minimal instance when Instance owner Party ID is null");
            }

            // create minimum instance template
            instanceTemplate = new Instance
            {
                InstanceOwner = new InstanceOwner
                {
                    PartyId = instanceOwnerPartyId.Value.ToString(CultureInfo.InvariantCulture),
                },
            };
        }

        RequestPartValidator requestValidator = new(application);
        string? multipartError = requestValidator.ValidateParts(requestParts);

        if (!string.IsNullOrEmpty(multipartError))
        {
            return BadRequest($"Error when comparing content to application metadata: {multipartError}");
        }

        Party party;
        try
        {
            party =
                await LookupParty(instanceTemplate.InstanceOwner, cancellationToken)
                ?? throw new Exception("Unknown party");
            instanceTemplate.InstanceOwner = await InstantiationHelper.PartyToInstanceOwner(
                party,
                _authenticationContext
            );
        }
        catch (Exception partyLookupException)
        {
            if (partyLookupException is ServiceException sexp)
            {
                if (sexp.StatusCode.Equals(HttpStatusCode.Unauthorized))
                {
                    return StatusCode(StatusCodes.Status403Forbidden);
                }
            }

            return NotFound($"Cannot lookup party: {partyLookupException.Message}");
        }

        EnforcementResult enforcementResult = await AuthorizeAction(
            org,
            app,
            party.PartyId,
            null,
            "instantiate",
            cancellationToken
        );
        if (!enforcementResult.Authorized)
        {
            return Forbidden(enforcementResult);
        }

        if (!InstantiationHelper.IsPartyAllowedToInstantiate(party, application.PartyTypesAllowed))
        {
            return StatusCode(
                StatusCodes.Status403Forbidden,
                $"Party {party.PartyId} is not allowed to instantiate this application {org}/{app}"
            );
        }

        // Run custom app logic to validate instantiation
        var instantiationValidator = _appImplementationFactory.GetRequired<IInstantiationValidator>();
        InstantiationValidationResult? validationResult = await instantiationValidator.Validate(instanceTemplate);
        if (validationResult != null && !validationResult.Valid)
        {
            return StatusCode(StatusCodes.Status403Forbidden, await RejectionResponse(validationResult, language));
        }

        instanceTemplate.Org = application.Org;
        ConditionallySetReadStatus(instanceTemplate);

        Instance instance;
        StorageVersionMetadata versions;
        instanceTemplate.Process = null;
        ProcessStateChange? processStateChange;

        try
        {
            // start process and goto next task
            ProcessStartRequest processStartRequest = new()
            {
                Instance = instanceTemplate,
                User = User,
                Language = language,
            };

            ProcessChangeResult result = await _processEngine.CreateInitialProcessState(processStartRequest);
            if (!result.Success)
            {
                return Conflict(result.ErrorMessage);
            }

            processStateChange = result.ProcessStateChange;

            // create the instance
            var createdInstance = await _instanceClientWithStorageMetadata.CreateInstanceWithStorageMetadata(
                org,
                app,
                instanceTemplate,
                authenticationMethod: null,
                CancellationToken.None
            );
            instance = createdInstance.Instance;
            versions = createdInstance.Metadata;
        }
        catch (Exception exception)
        {
            return ExceptionResponse(
                exception,
                $"Instantiation of appId {org}/{app} failed for party {instanceTemplate.InstanceOwner?.PartyId}"
            );
        }

        try
        {
            var prefillProblem = await StoreParts(instance, versions, application, requestParts, language);
            if (prefillProblem is not null)
            {
                await TryDeleteInstance(instance);
                return StatusCode(prefillProblem.Status ?? 500, prefillProblem);
            }

            // Get the updated instance
            var fetchedInstance = await _instanceClientWithStorageMetadata.GetInstanceWithStorageMetadata(
                app,
                org,
                int.Parse(instance.InstanceOwner.PartyId, CultureInfo.InvariantCulture),
                Guid.Parse(instance.Id.Split("/")[1]),
                authenticationMethod: null,
                CancellationToken.None
            );
            instance = fetchedInstance.Instance;
            versions = fetchedInstance.Metadata;

            // An instance must never exist without a process to enqueue in the workflow engine.
            if (processStateChange is null)
            {
                throw new InvalidOperationException(
                    "Instantiated instance has no process state change to enqueue in the workflow engine."
                );
            }

            // Dispatch process state change to async engine
            instance = await _processEngine.SubmitInitialProcessState(
                instance,
                versions,
                processStateChange,
                isInstantiation: true,
                notification: notification,
                language: language,
                cancellationToken: CancellationToken.None
            );
        }
        catch (InstanceStateConflictException)
        {
            await TryDeleteInstance(instance);
            throw;
        }
        catch (WorkflowSubmissionFailedException exception)
        {
            return await HandleInitialWorkflowSubmissionFailure(
                exception,
                instance,
                $"Initial process workflow submission failed for instance {instance.Id} for party {instanceTemplate.InstanceOwner?.PartyId}"
            );
        }
        catch (WorkflowExecutionFailedException exception)
        {
            return await HandleInitialWorkflowExecutionFailure(
                exception,
                $"Initial process workflow execution failed for instance {exception.Instance.Id} for party {instanceTemplate.InstanceOwner?.PartyId}",
                org,
                app
            );
        }
        catch (Exception exception) when (exception is not InstanceStateConflictException)
        {
            await TryDeleteInstance(instance);
            return ExceptionResponse(
                exception,
                $"Instantiation of data elements failed for instance {instance.Id} for party {instanceTemplate.InstanceOwner?.PartyId}"
            );
        }

        SelfLinkHelper.SetInstanceAppSelfLinks(instance, Request);
        string url = instance.SelfLinks.Apps;

        var dto = InstanceResponse.From(
            await instance.WithOnlyAccessibleDataElements(_dataElementAccessChecker),
            party
        );

        return Created(url, dto);
    }

    private ObjectResult? VerifyInstantiationPermissions(
        ApplicationMetadata application,
        string org,
        string app,
        bool isCopy = false
    )
    {
        if (_env.IsProduction() && application.DisallowUserInstantiation)
        {
            var orgClaimIsValid = !string.IsNullOrWhiteSpace(User.GetOrg());

            if (orgClaimIsValid || isCopy)
                return null;

            return StatusCode(
                StatusCodes.Status403Forbidden,
                $"User instantiation is disabled for this application {org}/{app}"
            );
        }

        return null;
    }

    /// <summary>
    /// Simplified instantiation with support for fieldprefill
    /// </summary>
    /// <param name="org">unique identifier of the organization responsible for the app</param>
    /// <param name="app">application identifier which is unique within an organization</param>
    /// <param name="instantiationInstance">instantiation information</param>
    /// <param name="language">The currently active user language</param>
    /// <param name="cancellationToken">Cancellation token, populated by the framework</param>
    /// <returns>The new instance</returns>
    [HttpPost("create")]
    [DisableFormValueModelBinding]
    [Produces("application/json")]
    [ProducesResponseType(typeof(InstanceResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(WorkflowInitializationProblemDetails), StatusCodes.Status500InternalServerError)]
    [RequestSizeLimit(RequestSizeLimit)]
    public async Task<ActionResult<InstanceResponse>> PostSimplified(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromBody] InstantiationInstance instantiationInstance,
        [FromQuery] string? language = null,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrEmpty(org))
        {
            return BadRequest("The path parameter 'org' cannot be empty");
        }

        if (string.IsNullOrEmpty(app))
        {
            return BadRequest("The path parameter 'app' cannot be empty");
        }

        bool isCopyRequest = !string.IsNullOrEmpty(instantiationInstance.SourceInstanceId);

        ApplicationMetadata application = _appMetadata.ApplicationMetadata;
        if (VerifyInstantiationPermissions(application, org, app, isCopy: isCopyRequest) is { } verificationResult)
            return verificationResult;

        var copyInstanceEnabled = application.CopyInstanceSettings?.Enabled is true;

        if (isCopyRequest && !copyInstanceEnabled)
        {
            return BadRequest(
                "Creating instance based on a copy from an archived instance is not enabled for this app."
            );
        }

        InstanceOwner? lookup = instantiationInstance.InstanceOwner;

        if (
            lookup == null
            || (
                lookup.PersonNumber == null
                && lookup.OrganisationNumber == null
                && lookup.PartyId == null
                && lookup.ExternalIdentifier == null
                && lookup.Username == null
            )
        )
        {
            return BadRequest(
                "Error: instanceOwnerPartyId query parameter is empty and InstanceOwner is missing from instance template. You must populate instanceOwnerPartyId or InstanceOwner"
            );
        }

        Party party;
        try
        {
            party =
                await LookupParty(instantiationInstance.InstanceOwner, cancellationToken)
                ?? throw new Exception("Unknown party");

            instantiationInstance.InstanceOwner = await InstantiationHelper.PartyToInstanceOwner(
                party,
                _authenticationContext
            );
        }
        catch (Exception partyLookupException)
        {
            if (partyLookupException is ServiceException sexp)
            {
                if (sexp.StatusCode.Equals(HttpStatusCode.Unauthorized))
                {
                    (string lookupKind, string? lookupIdentifier) = InstanceOwnerLookup(lookup);
                    _logger.LogWarning(
                        "Party lookup by {LookupKind} {LookupIdentifier} returned Unauthorized (401)",
                        lookupKind,
                        lookupIdentifier
                    );
                    return StatusCode(StatusCodes.Status403Forbidden);
                }
            }

            return NotFound($"Cannot lookup party: {partyLookupException.Message}");
        }

        if (
            isCopyRequest
            && party.PartyId.ToString(CultureInfo.InvariantCulture)
                != instantiationInstance.SourceInstanceId?.Split("/")[0]
        )
        {
            return BadRequest("It is not possible to copy instances between instance owners.");
        }

        EnforcementResult enforcementResult = await AuthorizeAction(
            org,
            app,
            party.PartyId,
            null,
            "instantiate",
            cancellationToken
        );

        _logger.LogInformation(
            "Authorization details for party {PartyId}: Authorized={Authorized}, FailedObligations={FailedObligations}",
            party.PartyId,
            enforcementResult.Authorized,
            enforcementResult.FailedObligations == null
                ? "(null)"
                : string.Join(", ", enforcementResult.FailedObligations.Select(kv => $"{kv.Key}={kv.Value}"))
        );

        if (!enforcementResult.Authorized)
        {
            _logger.LogWarning(
                "Party {PartyId} was denied 'instantiate' on {Org}/{App}. EnforcementResult: {@EnforcementResult}",
                party.PartyId,
                org,
                app,
                enforcementResult
            );
            return Forbidden(enforcementResult);
        }

        if (!InstantiationHelper.IsPartyAllowedToInstantiate(party, application.PartyTypesAllowed))
        {
            _logger.LogWarning(
                "Party {PartyId} (PartyTypeName={PartyTypeName}) is not in partyTypesAllowed. PartyTypesAllowed={@PartyTypesAllowed}",
                party.PartyId,
                party.PartyTypeName,
                application.PartyTypesAllowed
            );
            return StatusCode(
                StatusCodes.Status403Forbidden,
                $"Party {party.PartyId} is not allowed to instantiate this application {org}/{app}"
            );
        }

        InstanceWithStorageMetadata? fetchedSource = null;
        Instance? source = null;

        if (isCopyRequest)
        {
            string[] sourceSplit =
                instantiationInstance.SourceInstanceId?.Split("/")
                ?? throw new ArgumentException("SourceInstanceId is null or not in the correct format");
            Guid sourceInstanceGuid = Guid.Parse(sourceSplit[1]);

            try
            {
                fetchedSource = await _instanceClientWithStorageMetadata.GetInstanceWithStorageMetadata(
                    app,
                    org,
                    party.PartyId,
                    sourceInstanceGuid,
                    authenticationMethod: null,
                    CancellationToken.None
                );
                source = fetchedSource.Instance;
            }
            catch (PlatformHttpException exception)
            {
                return StatusCode(
                    500,
                    $"Retrieving source instance failed with status code {exception.Response.StatusCode}"
                );
            }

            if (source.Status?.IsArchived is not true)
            {
                return BadRequest("It is not possible to copy an instance that isn't archived.");
            }
        }

        Instance instanceTemplate = new()
        {
            InstanceOwner = instantiationInstance.InstanceOwner,
            VisibleAfter = instantiationInstance.VisibleAfter,
            DueBefore = instantiationInstance.DueBefore ?? GetDueBeforeFromSource(application, source),
            Org = application.Org,
            DataValues = source is null ? null : SelectCopiedDataValues(application, source),
            PresentationTexts = SelectIncludedValues(
                application.CopyInstanceSettings?.IncludedPresentationTexts,
                source?.PresentationTexts
            ),
        };

        ConditionallySetReadStatus(instanceTemplate);

        // Run custom app logic to validate instantiation
        var instantiationValidator = _appImplementationFactory.GetRequired<IInstantiationValidator>();
        InstantiationValidationResult? validationResult = await instantiationValidator.Validate(instanceTemplate);

        if (validationResult != null && !validationResult.Valid)
        {
            LogRejection("InstantiationValidator", instantiationValidator, party.PartyId, validationResult);
            return StatusCode(StatusCodes.Status403Forbidden, await RejectionResponse(validationResult, language));
        }

        Instance? instance = null;
        ProcessStateChange? processStateChange = null;
        try
        {
            instanceTemplate.Process = null;

            if (fetchedSource is not null)
            {
                var copyInstanceValidator = _appImplementationFactory.Get<ICopyInstanceValidator>();
                if (copyInstanceValidator is not null)
                {
                    var sourceInstanceDataUnitOfWork = await _instanceDataUnitOfWorkInitializer.Init(
                        fetchedSource.Instance,
                        fetchedSource.Metadata,
                        null,
                        language
                    );
                    validationResult = await copyInstanceValidator.Validate(sourceInstanceDataUnitOfWork);
                    if (validationResult != null && !validationResult.Valid)
                    {
                        LogRejection("CopyInstanceValidator", copyInstanceValidator, party.PartyId, validationResult);
                        return StatusCode(
                            StatusCodes.Status403Forbidden,
                            await RejectionResponse(validationResult, language)
                        );
                    }
                }
            }

            // Calculate initial process state in memory before creating the instance with process state
            var startRequest = new ProcessStartRequest()
            {
                Instance = instanceTemplate,
                User = User,
                Prefill = instantiationInstance.Prefill,
                Language = language,
            };

            ProcessChangeResult processResult = await _processEngine.CreateInitialProcessState(startRequest);
            if (!processResult.Success)
            {
                return Conflict(processResult.ErrorMessage);
            }
            processStateChange = processResult.ProcessStateChange;

            // Create instance WITH process state
            instance = await _instanceClient.CreateInstance(
                org,
                app,
                instanceTemplate,
                authenticationMethod: null,
                CancellationToken.None
            );

            if (source is not null)
            {
                await CopyDataFromSourceInstance(application, instance, source);
            }

            var fetchedInstance = await _instanceClientWithStorageMetadata.GetInstanceWithStorageMetadata(
                instance,
                cancellationToken: CancellationToken.None
            );
            instance = fetchedInstance.Instance;

            // An instance must never exist without a process to enqueue in the workflow engine.
            if (processStateChange is null)
            {
                throw new InvalidOperationException(
                    "Instantiated instance has no process state change to enqueue in the workflow engine."
                );
            }

            // Dispatch process state change to async engine
            instance = await _processEngine.SubmitInitialProcessState(
                instance,
                fetchedInstance.Metadata,
                processStateChange,
                isInstantiation: true,
                prefill: instantiationInstance.Prefill,
                notification: instantiationInstance.Notification,
                language: language,
                cancellationToken: CancellationToken.None
            );
        }
        catch (InstanceStateConflictException)
        {
            await TryDeleteInstance(instance);
            throw;
        }
        catch (WorkflowSubmissionFailedException exception)
        {
            return await HandleInitialWorkflowSubmissionFailure(
                exception,
                instance,
                $"Initial process workflow submission failed for appId {org}/{app} for party {instanceTemplate.InstanceOwner?.PartyId}"
            );
        }
        catch (WorkflowExecutionFailedException exception)
        {
            return await HandleInitialWorkflowExecutionFailure(
                exception,
                $"Initial process workflow execution failed for appId {org}/{app} for party {instanceTemplate.InstanceOwner?.PartyId}",
                org,
                app
            );
        }
        catch (Exception exception) when (exception is not InstanceStateConflictException)
        {
            await TryDeleteInstance(instance);

            return ExceptionResponse(
                exception,
                $"Instantiation of appId {org}/{app} failed for party {instanceTemplate.InstanceOwner?.PartyId}"
            );
        }

        ArgumentNullException.ThrowIfNull(instance);
        SelfLinkHelper.SetInstanceAppSelfLinks(instance, Request);
        string url = instance.SelfLinks.Apps;

        var dto = InstanceResponse.From(instance, party);

        return Created(url, dto);
    }

    /// <summary>
    /// This method handles the copy endpoint for when a user wants to create a copy of an existing instance.
    /// The endpoint will primarily be accessed directly by a user clicking the copy button for an archived instance
    /// from the message box in the Altinn 2 portal/Altinn 3 arbeidsflate.
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app</param>
    /// <param name="app">Application identifier which is unique within an organization</param>
    /// <param name="instanceOwnerPartyId">Unique id of the party that is the owner of the instance</param>
    /// <param name="instanceGuid">Unique id to identify the instance</param>
    /// <param name="language">The currently active user language</param>
    /// <param name="cancellationToken">Cancellation token, populated by the framework</param>
    /// <returns>A <see cref="Task{TResult}"/> representing the result of the asynchronous operation.</returns>
    /// <remarks>
    /// The endpoint will return a redirect to the new instance if the copy operation was successful.
    /// </remarks>
    [ApiExplorerSettings(IgnoreApi = true)]
    [Authorize]
    // The URL contains "legacy", but it is not really legacy.
    // Originally it was thought of as tech debt to do mutation like this in a GET endpoint,
    // but after further consideration, it was decided to keep it as is.
    // A related topic is the fact that Altinn tokens are "global" and not scoped to a specific app.
    // Since it now would be a breaking change to rename or remove, it still has "legacy" as part of the name.
    [HttpGet("/{org}/{app}/legacy/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}/copy")]
    [ProducesResponseType(typeof(Instance), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(WorkflowInitializationProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult> CopyInstance(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromQuery] string? language = null,
        CancellationToken cancellationToken = default
    )
    {
        // This endpoint should be used exclusively by end users. Ideally from a browser as a request after clicking
        // a button in the message box.
        var auth = _authenticationContext.Current;
        if (auth is not Authenticated.User)
        {
            return Forbid();
        }

        ApplicationMetadata application = _appMetadata.ApplicationMetadata;

        if (application.CopyInstanceSettings?.Enabled is null or false)
        {
            return BadRequest(
                "Creating instance based on a copy from an archived instance is not enabled for this app."
            );
        }

        EnforcementResult readAccess = await AuthorizeAction(
            org,
            app,
            instanceOwnerPartyId,
            instanceGuid,
            "read",
            cancellationToken
        );

        if (!readAccess.Authorized)
        {
            return Forbidden(readAccess);
        }

        InstanceWithStorageMetadata? fetchedSourceInstance = await GetInstanceWithStorageMetadata(
            org,
            app,
            instanceOwnerPartyId,
            instanceGuid
        );

        if (
            fetchedSourceInstance?.Instance is not { } sourceInstance
            || sourceInstance.Status?.IsArchived is null or false
        )
        {
            return BadRequest("The instance being copied must be archived.");
        }

        EnforcementResult instantiateAccess = await AuthorizeAction(
            org,
            app,
            instanceOwnerPartyId,
            null,
            "instantiate",
            cancellationToken
        );

        if (!instantiateAccess.Authorized)
        {
            return Forbidden(instantiateAccess);
        }

        // Multiple properties like Org and AppId will be set by Storage
        Instance targetInstance = new()
        {
            InstanceOwner = sourceInstance.InstanceOwner,
            VisibleAfter = sourceInstance.VisibleAfter,
            DueBefore = GetDueBeforeFromSource(application, sourceInstance),
            DataValues = SelectCopiedDataValues(application, sourceInstance),
            PresentationTexts = SelectIncludedValues(
                application.CopyInstanceSettings?.IncludedPresentationTexts,
                sourceInstance.PresentationTexts
            ),
            Status = new() { ReadStatus = ReadStatus.Read },
        };

        var instantiationValidator = _appImplementationFactory.GetRequired<IInstantiationValidator>();
        InstantiationValidationResult? validationResult = await instantiationValidator.Validate(targetInstance);
        if (validationResult != null && !validationResult.Valid)
        {
            LogRejection("InstantiationValidator", instantiationValidator, instanceOwnerPartyId, validationResult);
            return ValidationFailedResult(await RejectionResponse(validationResult, language), application, language);
        }

        var copyInstanceValidator = _appImplementationFactory.Get<ICopyInstanceValidator>();
        if (copyInstanceValidator is not null)
        {
            var sourceInstanceDataUnitOfWork = await _instanceDataUnitOfWorkInitializer.Init(
                sourceInstance,
                fetchedSourceInstance.Metadata,
                null,
                language
            );
            validationResult = await copyInstanceValidator.Validate(sourceInstanceDataUnitOfWork);
            if (validationResult != null && !validationResult.Valid)
            {
                LogRejection("CopyInstanceValidator", copyInstanceValidator, instanceOwnerPartyId, validationResult);
                return ValidationFailedResult(
                    await RejectionResponse(validationResult, language),
                    application,
                    language
                );
            }
        }

        // Calculate initial process state in memory before creating the instance with process state
        ProcessStartRequest processStartRequest = new()
        {
            Instance = targetInstance,
            User = User,
            Language = language,
        };
        ProcessChangeResult startResult = await _processEngine.CreateInitialProcessState(processStartRequest);
        if (!startResult.Success)
        {
            return Conflict(startResult.ErrorMessage);
        }

        try
        {
            // Create instance WITH process state
            targetInstance = await _instanceClient.CreateInstance(
                org,
                app,
                targetInstance,
                authenticationMethod: null,
                CancellationToken.None
            );

            await CopyDataFromSourceInstance(application, targetInstance, sourceInstance);

            var fetchedTargetInstance = await _instanceClientWithStorageMetadata.GetInstanceWithStorageMetadata(
                targetInstance,
                authenticationMethod: null,
                CancellationToken.None
            );
            targetInstance = fetchedTargetInstance.Instance;

            // Dispatch process state change to async engine
            if (startResult.ProcessStateChange is not null)
            {
                targetInstance = await _processEngine.SubmitInitialProcessState(
                    targetInstance,
                    fetchedTargetInstance.Metadata,
                    startResult.ProcessStateChange,
                    isInstantiation: true,
                    language: language,
                    cancellationToken: CancellationToken.None
                );
            }

            string url = SelfLinkHelper.BuildFrontendSelfLink(targetInstance, Request);

            return Redirect(url);
        }
        catch (InstanceStateConflictException)
        {
            await TryDeleteInstance(targetInstance);
            throw;
        }
        catch (WorkflowSubmissionFailedException exception)
        {
            // HandleInitialWorkflowSubmissionFailure hard-deletes the instance when the workflow was not accepted.
            return await HandleInitialWorkflowSubmissionFailure(
                exception,
                targetInstance,
                $"Initial process workflow submission failed for appId {org}/{app} for party {targetInstance.InstanceOwner?.PartyId}"
            );
        }
        catch (WorkflowExecutionFailedException exception)
        {
            // HandleInitialWorkflowExecutionFailure hard-deletes the instance when the workflow failed before the
            // instance was ready for use, and otherwise keeps it for a resume.
            return await HandleInitialWorkflowExecutionFailure(
                exception,
                $"Initial process workflow execution failed for appId {org}/{app} for party {targetInstance.InstanceOwner?.PartyId}",
                org,
                app
            );
        }
        catch (Exception exception) when (exception is not InstanceStateConflictException)
        {
            // Any other failure after CreateInstance (e.g. data copy or storage read) leaves an orphaned
            // instance, so clean it up before surfacing the error.
            await TryDeleteInstance(targetInstance);
            return ExceptionResponse(
                exception,
                $"Copying instance {instanceOwnerPartyId}/{instanceGuid} failed for party {targetInstance?.InstanceOwner?.PartyId}"
            );
        }
    }

    private async Task TryDeleteInstance(Instance? targetInstance)
    {
        if (targetInstance?.Id is not null)
        {
            try
            {
                await _instanceClient.DeleteInstance(
                    int.Parse(targetInstance.InstanceOwner.PartyId, CultureInfo.InvariantCulture),
                    Guid.Parse(targetInstance.Id.Split("/")[1]),
                    hard: true,
                    authenticationMethod: null,
                    CancellationToken.None
                );
            }
            catch (Exception deleteException)
            {
                _logger.LogError(
                    deleteException,
                    "Failed to delete instance {InstanceId} during cleanup after an unsuccessful operation. Manual cleanup might be required.",
                    targetInstance.Id
                );
            }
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
    /// <returns>Returns the instance with updated list of confirmations.</returns>
    [Authorize(Policy = AuthzConstants.POLICY_INSTANCE_COMPLETE)]
    [HttpPost("{instanceOwnerPartyId:int}/{instanceGuid:guid}/complete")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(
        typeof(ProblemDetails),
        StatusCodes.Status409Conflict,
        ProcessStatusProblemResult.ContentType,
        "application/json"
    )]
    [Produces("application/json")]
    public async Task<ActionResult<Instance>> AddCompleteConfirmation(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid
    )
    {
        try
        {
            Instance currentInstance = await GetInstanceForMutation(instanceOwnerPartyId, instanceGuid);
            if (ProcessStatusHelper.GetMutationProblem(currentInstance) is { } processStatusProblem)
            {
                return ProcessStatusProblemResult.Create(processStatusProblem);
            }

            Instance instance = await _instanceClient.AddCompleteConfirmation(
                instanceOwnerPartyId,
                instanceGuid,
                authenticationMethod: null,
                CancellationToken.None
            );
            SelfLinkHelper.SetInstanceAppSelfLinks(instance, Request);

            return Ok(instance);
        }
        catch (Exception exception)
        {
            return ExceptionResponse(
                exception,
                $"Adding complete confirmation to instance {instanceOwnerPartyId}/{instanceGuid} failed"
            );
        }
    }

    /// <summary>
    /// Allows an app owner to update the substatus of an instance.
    /// </summary>
    /// <param name="org">unique identifier of the organization responsible for the app</param>
    /// <param name="app">application identifier which is unique within an organization</param>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance to update.</param>
    /// <param name="substatus">The new substatus of the instance.</param>
    /// <returns>Returns the instance with updated substatus.</returns>
    [Authorize]
    [HttpPut("{instanceOwnerPartyId:int}/{instanceGuid:guid}/substatus")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(
        typeof(ProblemDetails),
        StatusCodes.Status409Conflict,
        ProcessStatusProblemResult.ContentType,
        "application/json"
    )]
    [Produces("application/json")]
    public async Task<ActionResult<Instance>> UpdateSubstatus(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromBody] Substatus substatus
    )
    {
        if (substatus == null || string.IsNullOrEmpty(substatus.Label))
        {
            return BadRequest(
                $"Invalid sub status: {JsonConvert.SerializeObject(substatus)}. Substatus must be defined and include a label."
            );
        }

        Instance instance = await _instanceClient.GetInstance(
            app,
            org,
            instanceOwnerPartyId,
            instanceGuid,
            authenticationMethod: null,
            CancellationToken.None
        );

        string? orgClaim = User.GetOrg();
        if (!instance.Org.Equals(orgClaim, StringComparison.OrdinalIgnoreCase))
        {
            return Forbid();
        }

        if (ProcessStatusHelper.GetMutationProblem(instance) is { } processStatusProblem)
        {
            return ProcessStatusProblemResult.Create(processStatusProblem);
        }

        try
        {
            Instance updatedInstance = await _instanceClient.UpdateSubstatus(
                instanceOwnerPartyId,
                instanceGuid,
                substatus,
                authenticationMethod: null,
                CancellationToken.None
            );
            SelfLinkHelper.SetInstanceAppSelfLinks(instance, Request);

            await RegisterEvent("app.instance.substatus.changed", instance);

            return Ok(updatedInstance);
        }
        catch (Exception exception)
        {
            return ExceptionResponse(
                exception,
                $"Updating substatus for instance {instanceOwnerPartyId}/{instanceGuid} failed."
            );
        }
    }

    /// <summary>
    /// Deletes an instance.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The id of the instance to delete.</param>
    /// <param name="hard">A value indicating whether the instance should be unrecoverable.</param>
    /// <returns>Returns the deleted instance.</returns>
    [Authorize(Policy = AuthzConstants.POLICY_INSTANCE_DELETE)]
    [HttpDelete("{instanceOwnerPartyId:int}/{instanceGuid:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(
        typeof(ProblemDetails),
        StatusCodes.Status409Conflict,
        ProcessStatusProblemResult.ContentType,
        "application/json"
    )]
    [Produces("application/json")]
    public async Task<ActionResult<Instance>> DeleteInstance(
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromQuery] bool hard
    )
    {
        try
        {
            Instance currentInstance = await GetInstanceForMutation(instanceOwnerPartyId, instanceGuid);
            if (ProcessStatusHelper.GetMutationProblem(currentInstance) is { } processStatusProblem)
            {
                return ProcessStatusProblemResult.Create(processStatusProblem);
            }

            Instance deletedInstance = await _instanceClient.DeleteInstance(
                instanceOwnerPartyId,
                instanceGuid,
                hard,
                authenticationMethod: null,
                CancellationToken.None
            );
            SelfLinkHelper.SetInstanceAppSelfLinks(deletedInstance, Request);

            return Ok(deletedInstance);
        }
        catch (Exception exception)
        {
            return ExceptionResponse(exception, $"Deleting instance {instanceOwnerPartyId}/{instanceGuid} failed.");
        }
    }

    private Task<Instance> GetInstanceForMutation(int instanceOwnerPartyId, Guid instanceGuid)
    {
        string org =
            RouteData.Values["org"] as string
            ?? throw new InvalidOperationException("The organization route value is required.");
        string app =
            RouteData.Values["app"] as string
            ?? throw new InvalidOperationException("The application route value is required.");

        return _instanceClient.GetInstance(
            app,
            org,
            instanceOwnerPartyId,
            instanceGuid,
            authenticationMethod: null,
            CancellationToken.None
        );
    }

    /// <summary>
    /// Retrieves all active instances that fulfill the org, app, and instanceOwnerParty Id combination.
    /// </summary>
    /// <param name="org">unique identifier of the organization responsible for the app</param>
    /// <param name="app">application identifier which is unique within an organization</param>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="cancellationToken">Cancellation token, populated by the framework</param>
    /// <returns>A list of light weight instance objects that contains instanceId, lastChanged and lastChangedBy (full name).</returns>
    [Authorize]
    [HttpGet("{instanceOwnerPartyId:int}/active")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Produces("application/json")]
    public async Task<ActionResult<List<SimpleInstance>>> GetActiveInstances(
        [FromRoute] string org,
        [FromRoute] string app,
        int instanceOwnerPartyId,
        CancellationToken cancellationToken
    )
    {
        Dictionary<string, StringValues> queryParams = new()
        {
            { "appId", $"{org}/{app}" },
            { "instanceOwner.partyId", instanceOwnerPartyId.ToString(CultureInfo.InvariantCulture) },
            { "status.isArchived", "false" },
            { "status.isSoftDeleted", "false" },
        };

        List<Instance> activeInstances = await _instanceClient.GetInstances(
            queryParams,
            authenticationMethod: null,
            cancellationToken
        );

        if (activeInstances.Count == 0)
        {
            return Ok(new List<SimpleInstance>());
        }

        var lastChangedByValues = activeInstances.Select(i => i.LastChangedBy).Distinct();

        Dictionary<string, string> userAndOrgLookup = new Dictionary<string, string>();

        foreach (string lastChangedBy in lastChangedByValues)
        {
            if (lastChangedBy?.Length == 9)
            {
                Organization? organization = await _orgClient.GetOrganization(
                    lastChangedBy,
                    cancellationToken: cancellationToken
                );
                if (organization is not null && !string.IsNullOrEmpty(organization.Name))
                {
                    userAndOrgLookup.Add(lastChangedBy, organization.Name);
                }
            }
            else if (int.TryParse(lastChangedBy, out int lastChangedByInt))
            {
                UserProfile? user = await _profileClient.GetUserProfile(
                    lastChangedByInt,
                    cancellationToken: cancellationToken
                );
                if (user is not null && user.Party is not null && !string.IsNullOrEmpty(user.Party.Name))
                {
                    userAndOrgLookup.Add(lastChangedBy, user.Party.Name);
                }
            }
        }

        return Ok(SimpleInstanceMapper.MapInstanceListToSimpleInstanceList(activeInstances, userAndOrgLookup));
    }

    private async Task<InstanceWithStorageMetadata?> GetInstanceWithStorageMetadata(
        string org,
        string app,
        int instanceOwnerPartyId,
        Guid instanceGuid
    )
    {
        try
        {
            return await _instanceClientWithStorageMetadata.GetInstanceWithStorageMetadata(
                app,
                org,
                instanceOwnerPartyId,
                instanceGuid,
                authenticationMethod: null,
                CancellationToken.None
            );
        }
        catch (PlatformHttpException platformHttpException)
        {
            switch (platformHttpException.Response.StatusCode)
            {
                case HttpStatusCode.Forbidden: // Storage returns 403 for non-existing instances
                case HttpStatusCode.NotFound:
                    return null;
                default:
                    throw;
            }
        }
    }

    private void ConditionallySetReadStatus(Instance instance)
    {
        var isInstantiatedByOrg = User.GetOrg() is not null;

        if (isInstantiatedByOrg)
        {
            // Default value for ReadStatus is "not read"
            return;
        }

        instance.Status ??= new InstanceStatus();
        instance.Status.ReadStatus = ReadStatus.Read;
    }

    private async Task CopyDataFromSourceInstance(
        ApplicationMetadata application,
        Instance targetInstance,
        Instance sourceInstance
    )
    {
        int instanceOwnerPartyId = int.Parse(targetInstance.InstanceOwner.PartyId, CultureInfo.InvariantCulture);

        // Attachments are copied first, so references to them in the form data can be updated to the new ids
        Dictionary<string, string> copiedAttachmentIds = await CopyAttachmentsFromSourceInstance(
            application,
            targetInstance,
            sourceInstance,
            instanceOwnerPartyId
        );

        List<DataType> dts = application
            .DataTypes.Where(dt => dt.AppLogic?.ClassRef != null)
            .Where(dt => dt.IsBoundToTask(targetInstance.Process.CurrentTask.ElementId))
            .ToList();
        List<string> excludedDataTypes = application.CopyInstanceSettings.ExcludedDataTypes;

        foreach (DataElement de in sourceInstance.Data)
        {
            if (excludedDataTypes != null && excludedDataTypes.Contains(de.DataType))
            {
                continue;
            }

            if (dts.Any(dts => dts.Id.Equals(de.DataType, StringComparison.Ordinal)))
            {
                DataType dt = dts.First(dt => dt.Id.Equals(de.DataType, StringComparison.Ordinal));

                object data = await _dataClient.GetFormData(
                    sourceInstance,
                    de,
                    authenticationMethod: null,
                    CancellationToken.None
                );

                if (application.CopyInstanceSettings.ExcludedDataFields != null)
                {
                    DataHelper.ResetDataFields(application.CopyInstanceSettings.ExcludedDataFields, data);
                }

                // Ensure that any reference to attachments in the data models gets updated on the copy
                if (copiedAttachmentIds.Count > 0)
                {
                    ObjectUtils.ReplaceStringValues(data, copiedAttachmentIds);
                }

                await _prefillService.PrefillDataModel(
                    instanceOwnerPartyId.ToString(CultureInfo.InvariantCulture),
                    dt.Id,
                    data
                );

                var instantiationProcessor = _appImplementationFactory.GetRequired<IInstantiationProcessor>();
                await instantiationProcessor.DataCreation(targetInstance, data, null);

                ObjectUtils.InitializeAltinnRowId(data);

                await _dataClient.InsertFormData(
                    targetInstance,
                    dt.Id,
                    data,
                    authenticationMethod: null,
                    CancellationToken.None
                );

                await UpdatePresentationTextsOnInstance(application.PresentationFields, targetInstance, dt.Id, data);
                await UpdateDataValuesOnInstance(application.DataFields, targetInstance, dt.Id, data);
            }
        }
    }

    /// <summary>
    /// Copies the attachments of <paramref name="sourceInstance"/> when enabled in the copy instance settings.
    /// Returns a map from the id of each copied attachment to the id of its copy.
    /// </summary>
    private async Task<Dictionary<string, string>> CopyAttachmentsFromSourceInstance(
        ApplicationMetadata application,
        Instance targetInstance,
        Instance sourceInstance,
        int instanceOwnerPartyId
    )
    {
        Dictionary<string, string> copiedAttachmentIds = [];
        if (application.CopyInstanceSettings?.IncludeAttachments != true)
        {
            return copiedAttachmentIds;
        }

        string[] sourceSplit = sourceInstance.Id.Split("/");
        Guid sourceInstanceGuid = Guid.Parse(sourceSplit[1]);
        List<string> excludedDataTypes = application.CopyInstanceSettings.ExcludedDataTypes;

        List<DataType> binaryDataTypes = application
            .DataTypes.Where(dt => dt.AppLogic?.ClassRef == null)
            .Where(dt => dt.IsBoundToTask(targetInstance.Process.CurrentTask.ElementId))
            .ToList();

        foreach (DataElement de in sourceInstance.Data)
        {
            if (excludedDataTypes != null && excludedDataTypes.Contains(de.DataType))
            {
                continue;
            }

            if (binaryDataTypes.Any(dt => dt.Id.Equals(de.DataType, StringComparison.Ordinal)))
            {
                using var binaryDataStream = await _dataClient.GetBinaryData(
                    instanceOwnerPartyId,
                    sourceInstanceGuid,
                    Guid.Parse(de.Id),
                    authenticationMethod: null,
                    CancellationToken.None
                );

                DataElement newDataElement = await _dataClient.InsertBinaryData(
                    targetInstance.Id,
                    de.DataType,
                    de.ContentType,
                    de.Filename,
                    binaryDataStream,
                    generatedFromTask: null,
                    authenticationMethod: null,
                    CancellationToken.None
                );

                // Tags (e.g. the file type chosen in FileUploadWithTag) can't be set on insert
                if (de.Tags is { Count: > 0 })
                {
                    newDataElement.Tags = [.. de.Tags];
                    await _dataClient.Update(
                        targetInstance,
                        newDataElement,
                        authenticationMethod: null,
                        CancellationToken.None
                    );
                }

                copiedAttachmentIds[de.Id] = newDataElement.Id;
            }
        }

        return copiedAttachmentIds;
    }

    private static DateTime? GetDueBeforeFromSource(ApplicationMetadata application, Instance? sourceInstance)
    {
        if (sourceInstance is null || application.CopyInstanceSettings?.IncludeDueBefore is not true)
        {
            return null;
        }

        return sourceInstance.DueBefore;
    }

    /// <summary>
    /// Selects the data values to copy from <paramref name="sourceInstance"/> and adds
    /// <see cref="DataValueKeys.CopySourceInstanceId"/>. If that key is included and set on the source, the copied
    /// value is kept so that a copy of a copy references the first instance in the chain.
    /// </summary>
    private static Dictionary<string, string> SelectCopiedDataValues(
        ApplicationMetadata application,
        Instance sourceInstance
    )
    {
        Dictionary<string, string> dataValues =
            SelectIncludedValues(application.CopyInstanceSettings?.IncludedDataValues, sourceInstance.DataValues)
            ?? new Dictionary<string, string>(1);

        // Order matters: the included values are selected first, and TryAdd only sets the key when they do not
        // already contain it. If the app lists the key in IncludedDataValues and the source already has it, the
        // source is itself a copy, and the value copied from it points to the first instance in the chain. Setting
        // the id of the source here would make the value point one step back in the chain instead.
        dataValues.TryAdd(DataValueKeys.CopySourceInstanceId, sourceInstance.Id);
        return dataValues;
    }

    /// <summary>
    /// Picks the entries from <paramref name="sourceValues"/> whose keys are listed in <paramref name="includedKeys"/>.
    /// Returns null when there is nothing to copy.
    /// </summary>
    private static Dictionary<string, string>? SelectIncludedValues(
        List<string>? includedKeys,
        Dictionary<string, string>? sourceValues
    )
    {
        if (includedKeys is null || includedKeys.Count == 0 || sourceValues is null || sourceValues.Count == 0)
        {
            return null;
        }

        Dictionary<string, string>? selected = null;
        foreach (string key in includedKeys)
        {
            if (sourceValues.TryGetValue(key, out string? value) && value is not null)
            {
                selected ??= new Dictionary<string, string>(includedKeys.Count);
                selected[key] = value;
            }
        }

        return selected;
    }

    private ActionResult ExceptionResponse(Exception exception, string message)
    {
        _logger.LogError(exception, message);

        if (exception is PlatformHttpException platformHttpException)
        {
            return platformHttpException.Response.StatusCode switch
            {
                HttpStatusCode.Forbidden => Forbid(),
                HttpStatusCode.NotFound => NotFound(),
                HttpStatusCode.Conflict => Conflict(),
                _ => StatusCode((int)platformHttpException.Response.StatusCode, platformHttpException.Message),
            };
        }

        if (exception is ServiceException se)
        {
            return StatusCode((int)se.StatusCode, se.Message);
        }

        return StatusCode(500, $"{message}");
    }

    private async Task<ObjectResult> HandleInitialWorkflowSubmissionFailure(
        WorkflowSubmissionFailedException exception,
        Instance? instance,
        string message
    )
    {
        bool concurrentTransition = exception.StatusCode == HttpStatusCode.Conflict;
        bool instanceDeleted = false;
        if (
            exception.Kind == WorkflowSubmissionFailureKind.NotAccepted
            && !concurrentTransition
            && instance is not null
        )
        {
            instanceDeleted = await TryHardDeleteCreatedInstance(instance, "initial workflow was not accepted");
        }

        // Derive the (state, action) pair together so they cannot drift apart. When the workflow was not
        // accepted and the orphaned instance was cleaned up, the client can safely retry creation; otherwise
        // (delete failed, or acceptance is unknown and a retry could double-create) the client must inspect first.
        (WorkflowInitializationState state, WorkflowRecommendedAction recommendedAction) = (
            exception.Kind,
            instanceDeleted
        ) switch
        {
            (WorkflowSubmissionFailureKind.NotAccepted, _) when concurrentTransition => (
                WorkflowInitializationState.WorkflowNotAccepted,
                WorkflowRecommendedAction.InspectInstance
            ),
            (WorkflowSubmissionFailureKind.NotAccepted, true) => (
                WorkflowInitializationState.WorkflowNotAccepted,
                WorkflowRecommendedAction.RetryInstanceCreation
            ),
            (WorkflowSubmissionFailureKind.NotAccepted, false) => (
                WorkflowInitializationState.WorkflowNotAccepted,
                WorkflowRecommendedAction.InspectInstance
            ),
            _ => (WorkflowInitializationState.WorkflowAcceptanceUnknown, WorkflowRecommendedAction.InspectInstance),
        };

        return WorkflowInitializationProblem.Create(
            _logger,
            exception,
            message,
            state,
            instance,
            recommendedAction,
            instanceDeleted: instanceDeleted,
            submissionFailureKind: exception.Kind,
            submissionStatusCode: exception.StatusCode,
            collectionKey: exception.CollectionKey,
            statusCode: concurrentTransition ? StatusCodes.Status409Conflict : StatusCodes.Status500InternalServerError
        );
    }

    private async Task<ObjectResult> HandleInitialWorkflowExecutionFailure(
        WorkflowExecutionFailedException exception,
        string message,
        string org,
        string app
    )
    {
        FailedCreationCleanup cleanup = FailedBeforeTheInstanceWasCreated(exception)
            ? await TryDeleteFailedCreation(org, app, exception)
            : FailedCreationCleanup.Kept;
        if (cleanup is not FailedCreationCleanup.Kept)
        {
            bool deleted = cleanup is FailedCreationCleanup.Deleted;
            return WorkflowInitializationProblem.Create(
                _logger,
                exception,
                message,
                state: WorkflowInitializationState.WorkflowFailed,
                instance: exception.Instance,
                recommendedAction: deleted
                    ? WorkflowRecommendedAction.RetryInstanceCreation
                    : WorkflowRecommendedAction.InspectInstance,
                instanceDeleted: deleted ? true : null,
                workflowFailure: exception.WorkflowFailure with
                {
                    RetryAction = null,
                    RetryTargetWorkflowId = null,
                },
                workflowAccepted: true
            );
        }

        return WorkflowInitializationProblem.Create(
            _logger,
            exception,
            message,
            state: WorkflowInitializationState.WorkflowFailed,
            instance: exception.Instance,
            recommendedAction: WorkflowRecommendedAction.ResumeCurrentTask,
            resumeEndpoint: WorkflowInitializationProblem.CreateProcessResumeEndpoint(org, app, exception.Instance),
            workflowFailure: exception.WorkflowFailure,
            workflowAccepted: true,
            processStateChanged: exception.ProcessStateChanged
        );
    }

    /// <summary>
    /// Whether the workflow that creates the instance failed before the instance was created. A wait that ran out
    /// leaves the workflow running. The instance counts as created once its first task is a service task that has
    /// started, once a later workflow carries the process on, and once its events and notification may have gone out.
    /// </summary>
    private static bool FailedBeforeTheInstanceWasCreated(WorkflowExecutionFailedException exception) =>
        exception.WorkflowFailure
            is { Kind: not WorkflowFailureKind.Timeout, StepOperationId: { } step, WorkflowId: { } failedWorkflowId }
        && failedWorkflowId == exception.EnqueuedWorkflowId
        && step != EnqueueAuxiliaryWorkflows.Key
        && step != ReleaseProcessingStatus.Key
        && !step.StartsWith($"{ExecuteServiceTask.Key}:", StringComparison.Ordinal)
        && !step.StartsWith($"{MintMailbox.Key}:", StringComparison.Ordinal);

    private enum FailedCreationCleanup
    {
        Kept,
        Deleted,

        // The release or the delete may or may not have been carried out, so a resume may not be possible.
        Unconfirmed,
    }

    /// <summary>
    /// Deletes an instance whose creation failed, as v8 did, so that the caller can create it again. Storage deletes
    /// only an idle instance, so the instance that the failed workflow holds is first released, as the workflow's own
    /// release step does, at the versions read once the workflow had failed. If anyone has changed the instance since,
    /// Storage rejects the release and the instance is kept. The instance is deleted as the caller, whose
    /// <c>delete</c> right is checked before the release.
    /// </summary>
    private async Task<FailedCreationCleanup> TryDeleteFailedCreation(
        string org,
        string app,
        WorkflowExecutionFailedException exception
    )
    {
        Instance instance = exception.Instance;
        if (instance.Process?.Status != ProcessStatus.Processing || exception.InstanceVersions is not { } versions)
        {
            return FailedCreationCleanup.Kept;
        }

        var instanceIdentifier = new InstanceIdentifier(instance);
        bool releaseSent = false;
        try
        {
            if (
                !await _authorizationService.AuthorizeAction(
                    new AppIdentifier(org, app),
                    instanceIdentifier,
                    User,
                    "delete",
                    instance.Process.CurrentTask?.ElementId,
                    CancellationToken.None
                )
            )
            {
                return FailedCreationCleanup.Kept;
            }

            ProcessState released = instance.Process.Copy();
            released.Status = ProcessStatus.Idle;
            releaseSent = true;
            await _instanceMutationClient.CommitInstanceMutationWithStorageMetadata(
                instanceIdentifier.InstanceOwnerPartyId,
                instanceIdentifier.InstanceGuid,
                new StorageInstanceMutationRequest
                {
                    ExpectedProcessStatus = ProcessStatus.Processing,
                    ProcessState = new StorageInstanceMutationProcessStateUpdate { State = released, Events = [] },
                },
                new Dictionary<string, StorageInstanceMutationContent>(),
                StorageAuthenticationMethod.ServiceOwner(),
                new StorageWritePreconditions(
                    ProcessStateVersion: versions.ProcessStateVersion,
                    InstanceVersion: versions.InstanceVersion,
                    IdempotencyKey: Guid.NewGuid().ToString()
                ),
                CancellationToken.None
            );
        }
        catch (Exception cleanupException)
        {
            _logger.LogError(
                cleanupException is PlatformHttpException ? null : cleanupException,
                "Could not delete instance {InstanceId} after its initial workflow failed: the delete-right check or the release in Storage failed with {StatusCode}.",
                instance.Id,
                (cleanupException as PlatformHttpException)?.StatusCode
            );
            bool rejected =
                cleanupException is PlatformHttpException { StatusCode: var status } && (int)status is >= 400 and < 500;
            return releaseSent && !rejected ? FailedCreationCleanup.Unconfirmed : FailedCreationCleanup.Kept;
        }

        return await TryHardDeleteCreatedInstance(instance, "its initial workflow failed")
            ? FailedCreationCleanup.Deleted
            : FailedCreationCleanup.Unconfirmed;
    }

    private async Task<bool> TryHardDeleteCreatedInstance(Instance instance, string reason)
    {
        try
        {
            var instanceIdentifier = new InstanceIdentifier(instance);
            await _instanceClient.DeleteInstance(
                instanceIdentifier.InstanceOwnerPartyId,
                instanceIdentifier.InstanceGuid,
                hard: true,
                authenticationMethod: null,
                CancellationToken.None
            );
            return true;
        }
        catch (Exception deleteException)
        {
            _logger.LogError(
                deleteException,
                "Failed to delete instance {InstanceId} after {Reason}.",
                instance.Id,
                reason
            );
            return false;
        }
    }

    private async Task<EnforcementResult> AuthorizeAction(
        string org,
        string app,
        int partyId,
        Guid? instanceGuid,
        string action,
        CancellationToken cancellationToken
    )
    {
        EnforcementResult enforcementResult = new EnforcementResult();
        XacmlJsonRequestRoot request = DecisionHelper.CreateDecisionRequest(
            org,
            app,
            HttpContext.User,
            action,
            partyId,
            instanceGuid
        );
        XacmlJsonResponse response = await _pdp.GetDecisionForRequest(request, cancellationToken);

        if (response?.Response == null)
        {
            _logger.LogInformation(
                "Authorization of action {Action} for party {PartyId} and instance {InstanceGuid} got no decision",
                action,
                partyId,
                instanceGuid
            );
            return enforcementResult;
        }

        enforcementResult = DecisionHelper.ValidatePdpDecisionDetailed(response.Response, HttpContext.User);
        return enforcementResult;
    }

    /// <summary>
    /// Resolves the instance owner party before an instance is created. These lookups are tied to the request
    /// through the request's cancellation token; the creation writes that follow deliberately are not,
    /// so a client that disconnects mid-way cannot leave a half-created instance behind.
    /// </summary>
    private async Task<Party?> LookupParty(InstanceOwner instanceOwner, CancellationToken cancellationToken)
    {
        if (instanceOwner.PartyId != null)
        {
            try
            {
                return await _registerClient.GetPartyUnchecked(
                    int.Parse(instanceOwner.PartyId, CultureInfo.InvariantCulture),
                    cancellationToken: cancellationToken
                );
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e) when (e is not ServiceException)
            {
                _logger.LogWarning(e, "Failed to lookup party by partyId: {partyId}", instanceOwner.PartyId);
                throw new ServiceException(
                    HttpStatusCode.BadRequest,
                    $"Failed to lookup party by partyId: {instanceOwner.PartyId}. The exception was: {e.Message}",
                    e
                );
            }
        }
        else
        {
            (string lookupKind, string? lookupIdentifier) = InstanceOwnerLookup(instanceOwner);
            string lookupNumber = "personNumber or organisationNumber";
            string personOrOrganizationNumber = instanceOwner.PersonNumber ?? instanceOwner.OrganisationNumber;
            try
            {
                if (!string.IsNullOrEmpty(instanceOwner.ExternalIdentifier))
                {
                    var partyId = await _altinnPartyClient.GetPartyIdByUrn(
                        instanceOwner.ExternalIdentifier,
                        cancellationToken
                    );
                    if (partyId == null)
                    {
                        throw new ServiceException(
                            HttpStatusCode.BadRequest,
                            $"Failed to lookup party by external identifier: {instanceOwner.ExternalIdentifier}. No partyId found for the provided external identifier."
                        );
                    }
                    return await _registerClient.GetPartyUnchecked(partyId.Value, cancellationToken: cancellationToken);
                }
                if (!string.IsNullOrEmpty(instanceOwner.PersonNumber))
                {
                    lookupNumber = "personNumber";
                    return await _altinnPartyClient.LookupParty(
                        new PartyLookup { Ssn = instanceOwner.PersonNumber },
                        cancellationToken: cancellationToken
                    );
                }
                else if (!string.IsNullOrEmpty(instanceOwner.OrganisationNumber))
                {
                    lookupNumber = "organisationNumber";
                    return await _altinnPartyClient.LookupParty(
                        new PartyLookup { OrgNo = instanceOwner.OrganisationNumber },
                        cancellationToken: cancellationToken
                    );
                }
                else if (!string.IsNullOrEmpty(instanceOwner.Username))
                {
                    var email = instanceOwner.Username.StartsWith("epost:", StringComparison.InvariantCultureIgnoreCase)
                        ? instanceOwner.Username[6..]
                        : instanceOwner.Username;
                    var urn = $"{AltinnUrns.SelfIdentifiedEmail}:{UrlEncoder.Default.Encode(email)}";
                    var partyId = await _altinnPartyClient.GetPartyIdByUrn(urn, cancellationToken);
                    if (partyId == null)
                    {
                        throw new ServiceException(
                            HttpStatusCode.BadRequest,
                            $"Failed to lookup party by username: {instanceOwner.Username}. No partyId found for the provided idporten self identified email address."
                        );
                    }
                    return await _registerClient.GetPartyUnchecked(partyId.Value, cancellationToken: cancellationToken);
                }
                else
                {
                    throw new ServiceException(
                        HttpStatusCode.BadRequest,
                        "Neither personNumber or organisationNumber has value in instanceOwner"
                    );
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                // The exception's message can carry the number, username or URN looked up, so the record has the kind and status.
                _logger.LogWarning(
                    "Failed to lookup party by {LookupKind} {LookupIdentifier}: {LookupStatus}",
                    lookupKind,
                    lookupIdentifier,
                    LookupFailureStatus(e)
                );
                throw new ServiceException(
                    HttpStatusCode.BadRequest,
                    $"Failed to lookup party by {lookupNumber}: {personOrOrganizationNumber}. The exception was: {e.Message}",
                    e
                );
            }
        }
    }

    /// <summary>
    /// The kind of identifier <see cref="LookupParty"/> looks the instance owner up by, and its value when it identifies
    /// no person: a party id, an organization number or an organization URN.
    /// </summary>
    private static (string Kind, string? Identifier) InstanceOwnerLookup(InstanceOwner? instanceOwner) =>
        instanceOwner switch
        {
            { PartyId: { } partyId } => ("partyId", partyId),
            { ExternalIdentifier: { Length: > 0 } urn } => (
                "externalIdentifier",
                urn.StartsWith($"{AltinnUrns.OrganizationNumber}:", StringComparison.Ordinal) ? urn : null
            ),
            { PersonNumber: { Length: > 0 } } => ("personNumber", null),
            { OrganisationNumber: { Length: > 0 } organisationNumber } => ("organisationNumber", organisationNumber),
            { Username: { Length: > 0 } } => ("username", null),
            _ => ("none", null),
        };

    private static string LookupFailureStatus(Exception exception) =>
        exception switch
        {
            PlatformHttpException platformHttpException => platformHttpException.StatusCode.ToString(),
            ServiceException serviceException => serviceException.StatusCode.ToString(),
            _ => exception.GetType().Name,
        };

    private async Task<ProblemDetails?> StoreParts(
        Instance instance,
        StorageVersionMetadata versions,
        ApplicationMetadata appInfo,
        List<RequestPart> parts,
        string? language
    )
    {
        var dataMutator = await _instanceDataUnitOfWorkInitializer.Init(instance, versions, taskId: null, language);

        for (int partIndex = 0; partIndex < parts.Count; partIndex++)
        {
            RequestPart part = parts[partIndex];
            // NOTE: part.Name is nullable on the type here, but `RequestPartValidator.ValidatePart` which is called
            // further up the stack will error out if it actually null, so we just sanity-check here
            // and throw if it is null.
            // TODO: improve the modeling of this type.
            if (part.Name is null)
            {
                throw new InvalidOperationException("Unexpected state - part name is null");
            }

            DataType? dataType = appInfo.DataTypes.Find(d => d.Id == part.Name);

            if (dataType == null)
            {
                return new ProblemDetails
                {
                    Title = "Data type not found",
                    Detail =
                        $"Data type with id {part.Name} from request part {partIndex} not found in application metadata",
                };
            }

            if (
                await _dataElementAccessChecker.GetCreateProblem(
                    instance,
                    dataType,
                    _authenticationContext.Current,
                    part.FileSize
                ) is
                { } accessProblem
            )
            {
                return accessProblem;
            }

            _logger.LogInformation("Storing part {partName}", part.Name);

            if (dataType.AppLogic?.ClassRef != null)
            {
                var deserializationResult = await _serializationService.DeserializeSingleFromStream(
                    new MemoryAsStream(part.Bytes),
                    part.ContentType,
                    dataType
                );
                if (!deserializationResult.Success)
                {
                    return deserializationResult.Error;
                }

                var data = deserializationResult.Ok;

                await _prefillService.PrefillDataModel(instance.InstanceOwner.PartyId, part.Name, data);

                var instantiationProcessor = _appImplementationFactory.GetRequired<IInstantiationProcessor>();
                await instantiationProcessor.DataCreation(dataMutator, data, null);

                dataMutator.AddFormDataElement(dataType.Id, data);
            }
            else
            {
                var fileValidationIssues = await _fileService.RunFileAnalysisAndValidation(
                    dataType,
                    part.Bytes,
                    part.FileName,
                    language
                );

                if (fileValidationIssues is not null)
                {
                    return new DataPostErrorResponse("File validation failed", fileValidationIssues);
                }
                dataMutator.AddBinaryDataElement(dataType.Id, part.ContentType, part.FileName, part.Bytes);
            }
        }

        string? taskId = instance.Process?.CurrentTask?.ElementId;

        if (taskId is null)
            throw new InvalidOperationException("There should be a task while initializing data");

        var changes = dataMutator.GetDataElementChanges(initializeAltinnRowId: true);
        await _patchService.RunDataProcessors(dataMutator, changes, taskId, language);

        if (dataMutator.GetAbandonResponse() is { } abandonResponse)
        {
            _logger.LogWarning(
                "Data processing failed for one or more data elements, the instance was created, but we try to delete the instance"
            );
            return abandonResponse;
        }

        // Update the changes list if it changed in data processors
        changes = dataMutator.GetDataElementChanges(initializeAltinnRowId: true);
        await dataMutator.SaveChanges(changes);

        return null;
    }

    /// <summary>
    /// Extracts the instance template from a multipart reader, which contains a number of parts. If the reader contains
    /// only one part and it has no name and contentType application/json it is assumed to be an instance template.
    ///
    /// If found the method removes the part corresponding to the instance template form the parts list.
    /// </summary>
    /// <param name="parts">the parts of the multipart request</param>
    /// <returns>the instance template or null if none is found</returns>
    private static Instance? ExtractInstanceTemplate(List<RequestPart> parts)
    {
        RequestPart? instancePart = parts.Find(part => part.Name == "instance");

        // If the request has a single part with no name, assume it is the instance template
        if (instancePart == null && parts.Count == 1 && parts[0].Name == null)
        {
            instancePart = parts[0];
        }

        if (instancePart != null)
        {
            parts.Remove(instancePart);

            // Some clients might set contentType to application/json even if the body is empty
            if (
                instancePart is { Bytes.Length: > 0 }
                && instancePart.ContentType.Contains("application/json", StringComparison.Ordinal)
            )
            {
                return JsonConvert.DeserializeObject<Instance>(Encoding.UTF8.GetString(instancePart.Bytes));
            }
        }

        return null;
    }

    private static InstantiationNotification? ExtractInstantiationNotification(List<RequestPart> parts)
    {
        RequestPart? notificationPart = parts.Find(part => part.Name == "notification");

        if (notificationPart is not null)
        {
            parts.Remove(notificationPart);

            // Some clients might set contentType to application/json even if the body is empty
            if (
                notificationPart is { Bytes.Length: > 0 }
                && notificationPart.ContentType.Contains("application/json", StringComparison.Ordinal)
            )
            {
                return JsonConvert.DeserializeObject<InstantiationNotification>(
                    Encoding.UTF8.GetString(notificationPart.Bytes)
                );
            }
        }

        return null;
    }

    private async Task RegisterEvent(string eventType, Instance instance)
    {
        if (_appSettings.RegisterEventsWithEventsComponent)
        {
            try
            {
                // Deliberately not tied to the request: the instance change is already committed, so a client
                // that disconnects afterwards must not make us drop its event.
                await _eventsClient.AddEvent(eventType, instance, cancellationToken: CancellationToken.None);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Exception when sending event with the Events component.");
            }
        }
    }

    private ActionResult Forbidden(EnforcementResult enforcementResult)
    {
        if (enforcementResult.FailedObligations != null && enforcementResult.FailedObligations.Count > 0)
        {
            return StatusCode(StatusCodes.Status403Forbidden, enforcementResult.FailedObligations);
        }

        return StatusCode(StatusCodes.Status403Forbidden);
    }

    private async Task UpdatePresentationTextsOnInstance(
        List<DataField> presentationFields,
        Instance instance,
        string dataType,
        object data
    )
    {
        var updatedValues = DataHelper.GetUpdatedDataValues(
            presentationFields,
            instance.PresentationTexts,
            dataType,
            data,
            metadataPropertyName: "presentationFields"
        );

        if (updatedValues.Count > 0)
        {
            await _instanceClient.UpdatePresentationTexts(
                int.Parse(instance.Id.Split("/")[0], CultureInfo.InvariantCulture),
                Guid.Parse(instance.Id.Split("/")[1]),
                new PresentationTexts { Texts = updatedValues },
                authenticationMethod: null,
                CancellationToken.None
            );
        }
    }

    private async Task UpdateDataValuesOnInstance(
        List<DataField> dataFields,
        Instance instance,
        string dataType,
        object data
    )
    {
        var updatedValues = DataHelper.GetUpdatedDataValues(
            dataFields,
            instance.DataValues,
            dataType,
            data,
            metadataPropertyName: "dataFields"
        );

        if (updatedValues.Count > 0)
        {
            await _instanceClient.UpdateDataValues(
                int.Parse(instance.Id.Split("/")[0], CultureInfo.InvariantCulture),
                Guid.Parse(instance.Id.Split("/")[1]),
                new DataValues { Values = updatedValues },
                authenticationMethod: null,
                CancellationToken.None
            );
        }
    }

    /// <summary>
    /// The copy endpoint is navigated to directly from the browser, so a JSON body is not useful for end users.
    /// Returns a minimal HTML page when the client prefers html over json, otherwise the usual JSON response.
    /// </summary>
    private ActionResult ValidationFailedResult(
        InstantiationValidationResult validationResult,
        ApplicationMetadata application,
        string? language
    )
    {
        if (!RequestPrefersHtml())
        {
            return StatusCode(StatusCodes.Status403Forbidden, validationResult);
        }

        language ??= LanguageConst.Nb;
        string title =
            application.Title?.GetValueOrDefault(language)
            ?? application.Title?.GetValueOrDefault(LanguageConst.Nb)
            ?? application.Id;
        string encodedTitle = HtmlEncoder.Default.Encode(title);
        string encodedMessage = HtmlEncoder.Default.Encode(validationResult.Message ?? string.Empty);

        string html = $$"""
            <!DOCTYPE html>
            <html lang="{{HtmlEncoder.Default.Encode(language)}}">
            <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>{{encodedTitle}}</title>
                <style>
                    body { font-family: system-ui, sans-serif; margin: 0; padding: 2rem 1rem; background: #f4f5f6; color: #1e2b3c; }
                    main { max-width: 40rem; margin: 0 auto; background: #fff; padding: 2rem; border-radius: 0.5rem; }
                    h1 { font-size: 1.5rem; margin-top: 0; }
                </style>
            </head>
            <body>
                <main>
                    <h1>{{encodedTitle}}</h1>
                    <p>{{encodedMessage}}</p>
                </main>
            </body>
            </html>
            """;

        return new ContentResult
        {
            StatusCode = StatusCodes.Status403Forbidden,
            ContentType = "text/html; charset=utf-8",
            Content = html,
        };
    }

    private static readonly MediaTypeHeaderValue _htmlMediaType = MediaTypeHeaderValue.Parse("text/html");
    private static readonly MediaTypeHeaderValue _jsonMediaType = MediaTypeHeaderValue.Parse("application/json");

    private bool RequestPrefersHtml()
    {
        if (!MediaTypeHeaderValue.TryParseList(Request.Headers.Accept, out var accept))
        {
            return false;
        }

        return AcceptQuality(accept, _htmlMediaType) > AcceptQuality(accept, _jsonMediaType);
    }

    /// <summary>
    /// Finds the quality the Accept header assigns to <paramref name="mediaType"/>, using the most specific
    /// matching media range (exact type, then type wildcard, then */*) as described in RFC 7231 section 5.3.2.
    /// </summary>
    private static double AcceptQuality(IList<MediaTypeHeaderValue> accept, MediaTypeHeaderValue mediaType)
    {
        double quality = 0;
        int bestSpecificity = -1;
        foreach (var range in accept)
        {
            if (!mediaType.IsSubsetOf(range))
            {
                continue;
            }

            int specificity =
                range.MatchesAllTypes ? 0
                : range.MatchesAllSubTypes ? 1
                : 2;
            if (specificity > bestSpecificity)
            {
                bestSpecificity = specificity;
                quality = range.Quality ?? 1;
            }
        }

        return quality;
    }

    /// <summary>
    /// Logs a validator's rejection with the validator's class and the result's text key, so the log points at the code
    /// that rejected. The message, its parameters and the valid parties stay out: they can carry names and national
    /// identity numbers (docs/observability.md).
    /// </summary>
    private void LogRejection(
        string validatorKind,
        object validator,
        int partyId,
        InstantiationValidationResult validationResult
    ) =>
        _logger.LogWarning(
            "{ValidatorKind} {Validator} rejected instantiation for party {PartyId}: text key {CustomTextKey}, {ValidPartyCount} valid parties",
            validatorKind,
            validator.GetType().FullName,
            partyId,
            validationResult.CustomTextKey,
            validationResult.ValidParties?.Count ?? 0
        );

    /// <summary>
    /// Builds the body of the 403 for a validator's rejection: a copy, so the validator's object stays as it was, with
    /// the valid parties' national identity numbers masked as in party selection, and the message translated.
    /// </summary>
    private async Task<InstantiationValidationResult> RejectionResponse(
        InstantiationValidationResult validationResult,
        string? language
    )
    {
        var response = new InstantiationValidationResult
        {
            Valid = validationResult.Valid,
            Message = validationResult.Message,
            CustomTextKey = validationResult.CustomTextKey,
            CustomTextParameters = validationResult.CustomTextParameters,
            ValidParties = validationResult.ValidParties is null
                ? null
                : NationalIdentityNumberMasking.Mask(validationResult.ValidParties),
        };
        await TranslateValidationResult(response, language);
        return response;
    }

    private async Task TranslateValidationResult(InstantiationValidationResult validationResult, string? language)
    {
        if (String.IsNullOrEmpty(validationResult.Message) && !String.IsNullOrEmpty(validationResult.CustomTextKey))
        {
            if (
                await _translationService.TranslateTextKey(
                    validationResult.CustomTextKey,
                    language,
                    validationResult.CustomTextParameters
                )
                is string translated
            )
            {
                validationResult.Message = translated;
            }
        }
    }
}
