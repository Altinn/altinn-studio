using System.Text.Json;
using Altinn.App.Api.Helpers;
using Altinn.App.Api.Infrastructure.Filters;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Bootstrap;
using Altinn.App.Core.Features.Bootstrap.Models;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Models;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Helpers;
using Altinn.Common.PEP.Interfaces;
using Altinn.Common.PEP.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.App.Api.Controllers;

/// <summary>
/// Controller for bootstrapping forms by aggregating layouts, data models, options, and validation.
/// </summary>
[AutoValidateAntiforgeryTokenIfAuthCookie]
[ApiController]
public class FormBootstrapController : ControllerBase
{
    private readonly FormBootstrapService _formBootstrapService;
    private readonly IInstanceClientWithStorageMetadata _instanceClientWithStorageMetadata;
    private readonly IAppResources _appResources;
    private readonly IAppMetadata _appMetadata;
    private readonly AppImplementationFactory _appImplementationFactory;
    private readonly IPDP _pdp;
    private readonly IAuthenticationContext _authenticationContext;
    private readonly ILogger<FormBootstrapController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="FormBootstrapController"/> class.
    /// </summary>
    public FormBootstrapController(
        IServiceProvider serviceProvider,
        IInstanceClient instanceClient,
        IAppResources appResources,
        IAppMetadata appMetadata,
        IPDP pdp,
        IAuthenticationContext authenticationContext,
        ILogger<FormBootstrapController> logger
    )
    {
        _formBootstrapService = serviceProvider.GetRequiredService<FormBootstrapService>();
        _appImplementationFactory = serviceProvider.GetRequiredService<AppImplementationFactory>();
        _instanceClientWithStorageMetadata = serviceProvider.GetRequiredService<IInstanceClientWithStorageMetadata>();
        _appResources = appResources;
        _appMetadata = appMetadata;
        _pdp = pdp;
        _authenticationContext = authenticationContext;
        _logger = logger;
    }

    /// <summary>
    /// Gets all data needed to bootstrap a form for an instance.
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="instanceOwnerPartyId">The party id of the instance owner.</param>
    /// <param name="instanceGuid">The unique identifier of the instance.</param>
    /// <param name="uiFolder">The UI folder to use (matches the task ID or subform folder name).</param>
    /// <param name="dataElementId">Optional data element ID override (for subforms).</param>
    /// <param name="pdf">Whether this is for PDF generation (skips validation).</param>
    /// <param name="language">Language code for text resources.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Complete form bootstrap data.</returns>
    [HttpGet]
    [Authorize(Policy = AuthzConstants.POLICY_INSTANCE_READ)]
    [ProducesResponseType(typeof(FormBootstrapResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [Route("{org}/{app}/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}/bootstrap-form/{uiFolder}")]
    public async Task<ActionResult<FormBootstrapResponse>> GetInstanceFormBootstrap(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromRoute] string uiFolder,
        [FromQuery] string? dataElementId = null,
        [FromQuery] bool pdf = false,
        [FromQuery] string language = "nb",
        CancellationToken cancellationToken = default
    ) =>
        await InstanceReadRetry.Run(
            () =>
                ReadInstanceFormBootstrap(
                    org,
                    app,
                    instanceOwnerPartyId,
                    instanceGuid,
                    uiFolder,
                    dataElementId,
                    pdf,
                    language,
                    cancellationToken
                ),
            _logger,
            cancellationToken
        );

    private async Task<ActionResult<FormBootstrapResponse>> ReadInstanceFormBootstrap(
        string org,
        string app,
        int instanceOwnerPartyId,
        Guid instanceGuid,
        string uiFolder,
        string? dataElementId,
        bool pdf,
        string language,
        CancellationToken cancellationToken
    )
    {
        var fetchedInstance = await _instanceClientWithStorageMetadata.GetInstanceWithStorageMetadata(
            app,
            org,
            instanceOwnerPartyId,
            instanceGuid,
            authenticationMethod: null,
            CancellationToken.None
        );
        var instance = fetchedInstance.Instance;

        var layoutSettings = GetLayoutSettings(uiFolder);
        if (layoutSettings is null)
        {
            return CreateUiFolderNotFoundResult(uiFolder);
        }

        var subformValidation = ValidateSubformDataElement(instance, layoutSettings, dataElementId);
        if (subformValidation != null)
        {
            return subformValidation;
        }

        try
        {
            var response = await _formBootstrapService.GetInstanceFormBootstrap(
                instance,
                fetchedInstance.Metadata,
                uiFolder,
                dataElementId,
                pdf,
                language,
                cancellationToken
            );

            return Ok(response);
        }
        catch (ServiceException ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to bootstrap form for instance {InstanceId}",
                $"{instanceOwnerPartyId}/{instanceGuid}"
            );
            return StatusCode(
                (int)ex.StatusCode,
                new ProblemDetails
                {
                    Title = "Failed to load form data",
                    Detail = ex.Message,
                    Status = (int)ex.StatusCode,
                }
            );
        }
        catch (Exception ex) when (ex is not InstanceStateConflictException)
        {
            _logger.LogError(
                ex,
                "Failed to bootstrap form for instance {InstanceId}",
                $"{instanceOwnerPartyId}/{instanceGuid}"
            );
            throw;
        }
    }

    /// <summary>
    /// Gets all data needed to bootstrap a stateless form.
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="uiFolder">The layout set ID to use.</param>
    /// <param name="language">Language code for text resources.</param>
    /// <param name="prefill">Optional JSON object containing query param prefill, either for the default data type or keyed by data type.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Complete form bootstrap data.</returns>
    [HttpGet]
    [ProducesResponseType(typeof(FormBootstrapResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [Route("{org}/{app}/api/bootstrap-form/{uiFolder}")]
    public async Task<ActionResult<FormBootstrapResponse>> GetStatelessFormBootstrap(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromRoute] string uiFolder,
        [FromQuery] string language = "nb",
        [FromQuery] string? prefill = null,
        CancellationToken cancellationToken = default
    )
    {
        var layoutSettings = GetLayoutSettings(uiFolder);
        if (layoutSettings is null)
        {
            return CreateUiFolderNotFoundResult(uiFolder);
        }
        if (layoutSettings.DefaultDataType is null)
        {
            return CreateUiFolderNotFoundResult(uiFolder);
        }

        var layoutsJson = _appResources.GetLayoutsInFolder(uiFolder);
        var referencedDataTypes = LayoutAnalysisService.GetReferencedDataTypes(
            layoutsJson,
            layoutSettings.DefaultDataType
        );

        var isAnonymousAllowed = await IsAnonymousAllowedForFolder(referencedDataTypes);
        if (!isAnonymousAllowed && User.Identity?.IsAuthenticated != true)
        {
            return Forbid();
        }
        else if (!isAnonymousAllowed)
        {
            var enforcementResult = await AuthorizeStatelessRead(org, app, cancellationToken);
            if (!enforcementResult.Authorized)
            {
                return Forbidden(enforcementResult);
            }
        }

        Dictionary<string, Dictionary<string, string>>? prefillFromQueryParams = null;
        if (!string.IsNullOrEmpty(prefill))
        {
            try
            {
                prefillFromQueryParams = DeserializePrefill(prefill, layoutSettings.DefaultDataType);
            }
            catch (JsonException)
            {
                return BadRequest(
                    new ProblemDetails
                    {
                        Title = "Invalid prefill JSON",
                        Detail =
                            "The 'prefill' query parameter must be a valid JSON object with string values, optionally keyed by data type.",
                        Status = StatusCodes.Status400BadRequest,
                    }
                );
            }

            if (prefillFromQueryParams != null)
            {
                var validateQueryParamPrefill = _appImplementationFactory.Get<IValidateQueryParamPrefill>();
                if (validateQueryParamPrefill is not null)
                {
                    foreach (var prefillForDataType in prefillFromQueryParams.Values)
                    {
                        var issue = await validateQueryParamPrefill.PrefillFromQueryParamsIsValid(prefillForDataType);
                        if (issue != null)
                        {
                            return BadRequest(
                                new ProblemDetails
                                {
                                    Title = "Validation error from IValidateQueryParamPrefill",
                                    Detail = issue.Description,
                                    Status = StatusCodes.Status400BadRequest,
                                    Extensions = { ["issue"] = issue },
                                }
                            );
                        }
                    }
                }
            }
        }

        try
        {
            var response = await _formBootstrapService.GetStatelessFormBootstrap(
                uiFolder,
                language,
                referencedDataTypes,
                prefillFromQueryParams,
                cancellationToken
            );

            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to bootstrap stateless form");
            throw;
        }
    }

    private LayoutSettings? GetLayoutSettings(string uiFolder)
    {
        var uiConfig = _appResources.GetUiConfiguration();
        return uiConfig?.Folders.GetValueOrDefault(uiFolder);
    }

    private async Task<EnforcementResult> AuthorizeStatelessRead(
        string org,
        string app,
        CancellationToken cancellationToken
    )
    {
        var partyId = await GetStatelessPartyId();
        if (partyId is null)
        {
            return new EnforcementResult();
        }

        XacmlJsonRequestRoot request = DecisionHelper.CreateDecisionRequest(
            org,
            app,
            HttpContext.User,
            "read",
            partyId.Value,
            null
        );
        XacmlJsonResponse response = await _pdp.GetDecisionForRequest(request, cancellationToken);

        if (response?.Response == null)
        {
            _logger.LogInformation(
                "// Form Bootstrap Controller // Authorization of action {action} failed for party {partyId}.",
                "read",
                partyId.Value
            );
            return new EnforcementResult();
        }

        return DecisionHelper.ValidatePdpDecisionDetailed(response.Response, HttpContext.User);
    }

    private async Task<int?> GetStatelessPartyId()
    {
        return _authenticationContext.Current switch
        {
            Authenticated.User user => user.SelectedPartyId,
            Authenticated.Org auth => (await auth.LoadDetails()).Party.PartyId,
            Authenticated.ServiceOwner auth => (await auth.LoadDetails()).Party.PartyId,
            Authenticated.SystemUser auth => (await auth.LoadDetails()).Party.PartyId,
            _ => null,
        };
    }

    private NotFoundObjectResult CreateUiFolderNotFoundResult(string uiFolder)
    {
        return NotFound(
            new ProblemDetails
            {
                Title = "UI folder not found",
                Status = StatusCodes.Status404NotFound,
                Detail = $"UI folder '{uiFolder}' not found",
            }
        );
    }

    private ActionResult Forbidden(EnforcementResult enforcementResult)
    {
        if (enforcementResult.FailedObligations != null && enforcementResult.FailedObligations.Count > 0)
        {
            return StatusCode(StatusCodes.Status403Forbidden, enforcementResult.FailedObligations);
        }

        return StatusCode(StatusCodes.Status403Forbidden);
    }

    private ActionResult? ValidateSubformDataElement(
        Instance instance,
        LayoutSettings layoutSettings,
        string? dataElementId
    )
    {
        if (dataElementId is not null)
        {
            var dataElement = instance.Data.FirstOrDefault(d => d.Id == dataElementId);
            if (dataElement == null)
            {
                return NotFound(
                    new ProblemDetails
                    {
                        Title = "Data element not found",
                        Status = StatusCodes.Status404NotFound,
                        Detail = $"Data element '{dataElementId}' not found on instance.",
                    }
                );
            }

            if (layoutSettings.DefaultDataType != null && dataElement.DataType != layoutSettings.DefaultDataType)
            {
                return BadRequest(
                    new ProblemDetails
                    {
                        Title = "Data type mismatch",
                        Status = StatusCodes.Status400BadRequest,
                        Detail =
                            $"Data element type '{dataElement.DataType}' does not match expected data type '{layoutSettings.DefaultDataType}'.",
                    }
                );
            }

            return null;
        }

        if (layoutSettings.DefaultDataType is null)
        {
            return null;
        }

        var matchingDataElements = instance
            .Data.Where(d => d.DataType == layoutSettings.DefaultDataType)
            .Take(2)
            .ToList();
        if (matchingDataElements.Count > 1)
        {
            return BadRequest(
                new ProblemDetails
                {
                    Title = "Missing data element ID",
                    Status = StatusCodes.Status400BadRequest,
                    Detail =
                        $"'dataElementId' is a required argument when multiple data elements of type '{layoutSettings.DefaultDataType}' exist on the instance.",
                }
            );
        }

        return null;
    }

    private static Dictionary<string, Dictionary<string, string>>? DeserializePrefill(
        string prefill,
        string? defaultDataType
    )
    {
        using var jsonDocument = JsonDocument.Parse(prefill);
        if (jsonDocument.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException();
        }

        var rootProperties = jsonDocument.RootElement.EnumerateObject().ToList();
        if (rootProperties.Count == 0)
        {
            return [];
        }

        if (rootProperties.All(static property => property.Value.ValueKind == JsonValueKind.String))
        {
            if (string.IsNullOrEmpty(defaultDataType))
            {
                return [];
            }

            return new Dictionary<string, Dictionary<string, string>>
            {
                [defaultDataType] = rootProperties.ToDictionary(
                    property => property.Name,
                    property => GetRequiredStringValue(property.Value)
                ),
            };
        }

        if (rootProperties.Any(static property => property.Value.ValueKind != JsonValueKind.Object))
        {
            throw new JsonException();
        }

        return rootProperties.ToDictionary(
            property => property.Name,
            property =>
                property
                    .Value.EnumerateObject()
                    .ToDictionary(
                        nestedProperty => nestedProperty.Name,
                        nestedProperty => GetRequiredStringValue(nestedProperty.Value)
                    )
        );
    }

    private static string GetRequiredStringValue(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new JsonException();
        }

        return value.GetString() ?? throw new JsonException();
    }

    private async Task<bool> IsAnonymousAllowedForFolder(HashSet<string> referencedDataTypes)
    {
        var appMetadata = _appMetadata.ApplicationMetadata;
        if (referencedDataTypes.Count == 0)
        {
            return false;
        }

        return referencedDataTypes.All(dataType =>
            appMetadata.DataTypes.FirstOrDefault(dt => dt.Id == dataType)?.AppLogic?.AllowAnonymousOnStateless == true
        );
    }
}
