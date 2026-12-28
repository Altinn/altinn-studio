using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Configuration;
using Altinn.Common.PEP.Constants;
using Altinn.Common.PEP.Helpers;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Configuration;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.Platform.Storage.Authorization;

/// <summary>
/// Implementation of the Storage Authorization service
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="AuthorizationService"/> class.
/// </remarks>
/// <param name="pdp">Policy decision point</param>
/// <param name="claimsPrincipalProvider">A service providing access to the current <see cref="ClaimsPrincipal"/>.</param>
/// <param name="logger">The logger</param>
/// <param name="settings">General configuration settings</param>
/// <param name="memoryCache">The memory cache</param>
/// <param name="pepSettings">The settings for pep</param>
/// <param name="instanceRepository">Repository used to load the instance an authorization decision concerns.</param>
public class AuthorizationService(
    IPDP pdp,
    IClaimsPrincipalProvider claimsPrincipalProvider,
    ILogger<AuthorizationService> logger,
    IOptions<GeneralSettings> settings,
    IMemoryCache memoryCache,
    IOptions<PepSettings> pepSettings,
    IInstanceRepository instanceRepository
) : IAuthorization
{
    private readonly IPDP _pdp = pdp;
    private readonly IInstanceRepository _instanceRepository = instanceRepository;
    private readonly IClaimsPrincipalProvider _claimsPrincipalProvider = claimsPrincipalProvider;
    private readonly ILogger<AuthorizationService> _logger = logger;
    private readonly GeneralSettings _settings = settings.Value;
    private readonly IMemoryCache _memoryCache = memoryCache;
    private readonly PepSettings _pepSettings = pepSettings.Value;

    private const string XacmlResourceTaskId = "urn:altinn:task";
    private const string XacmlResourceEndId = "urn:altinn:end-event";
    private const string XacmlResourceActionId = "urn:oasis:names:tc:xacml:1.0:action:action-id";
    private const string DefaultIssuer = "Altinn";
    private const string DefaultType = "string";
    private const string SubjectId = "s";
    private const string ActionId = "a";
    private const string ResourceId = "r";

    /// <inheritdoc />
    public async Task<(
        List<MessageBoxInstance>? Instances,
        ProblemDetails? Problem
    )> AuthorizeMessageBoxInstances(
        List<InstanceInternal> instances,
        bool keyAccessMode,
        bool unavailableWhenUndecided = false
    )
    {
        if (instances.Count == 0)
        {
            return ([], null);
        }

        SortedList<Guid, MessageBoxInstance> authorizedInstanceList = [];
        List<string> actionTypes = [AuthorizationActions.Read];
        if (_settings.AuthorizeA2ListInstancesWrite || keyAccessMode)
        {
            actionTypes.Add(AuthorizationActions.Write);
        }

        if (_settings.AuthorizeA2ListInstancesDelete || keyAccessMode)
        {
            actionTypes.Add(AuthorizationActions.Delete);
        }

        if (keyAccessMode)
        {
            actionTypes.Add(AuthorizationActions.Instantiate);
        }

        if (
            (_settings.AuthorizeA2ListInstancesSign || keyAccessMode)
            && instances.Exists(i =>
                "Signing".Equals(
                    i.Process?.CurrentTask?.AltinnTaskType?.ToString(),
                    StringComparison.InvariantCultureIgnoreCase
                )
            )
        )
        {
            actionTypes.Add(AuthorizationActions.Sign);
        }

        ClaimsPrincipal user = _claimsPrincipalProvider.GetUser();
        XacmlJsonRequestRoot xacmlJsonRequest = CreateMultiDecisionRequest(
            user,
            instances,
            actionTypes
        );

        XacmlJsonResponse? response = await AskPdp(xacmlJsonRequest);
        if (response?.Response is not { Count: > 0 })
        {
            LogNoDecision(nameof(AuthorizeMessageBoxInstances), xacmlJsonRequest);
            return (null, AuthorizationProblems.AuthorizationUnavailable());
        }

        // An instance is listed when any of its actions is permitted. An instance that Altinn
        // Authorization could not decide on is left out, as a refused one is: it may stay undecided, for
        // example when its app has no policy, and must not make the whole list fail.
        int undecidedResults = 0;
        HashSet<Guid?> undecidedInstances = [];
        foreach (XacmlJsonResult result in response.Response)
        {
            if (!AuthorizationProblems.IsDecided(result))
            {
                undecidedResults++;
                undecidedInstances.Add(GetInstanceAndAction(result).InstanceGuid);
                continue;
            }

            (Guid? instanceGuid, string? actiontype) = GetInstanceAndAction(result);
            if (instanceGuid is null || !DecisionHelper.ValidateDecisionResult(result, user))
            {
                continue;
            }

            InstanceInternal authorizedInstance = instances.First(i => i.Id == instanceGuid);

            if (
                !authorizedInstanceList.TryGetValue(
                    authorizedInstance.Id,
                    out MessageBoxInstance? authorizedMessageBoxInstance
                )
            )
            {
                authorizedMessageBoxInstance = InstanceHelper.ConvertToMessageBoxInstance(
                    authorizedInstance
                );
                authorizedInstanceList[authorizedInstance.Id] = authorizedMessageBoxInstance;
            }

            switch (actiontype)
            {
                case AuthorizationActions.Write:
                    authorizedMessageBoxInstance.AuthorizedForWrite = true;
                    break;
                case AuthorizationActions.Delete:
                    authorizedMessageBoxInstance.AllowDelete = true;
                    break;
                case AuthorizationActions.Instantiate:
                    authorizedMessageBoxInstance.AllowNewCopy = true;
                    break;
                case AuthorizationActions.Sign:
                    authorizedMessageBoxInstance.AuthorizedForSign = true;
                    break;
                case AuthorizationActions.Read:
                    break;
            }
        }

        // A result that names no instance may be about any of them.
        if (
            unavailableWhenUndecided
            && instances.Exists(i =>
                !authorizedInstanceList.ContainsKey(i.Id)
                && (undecidedInstances.Contains(null) || undecidedInstances.Contains(i.Id))
            )
        )
        {
            LogNoDecision(nameof(AuthorizeMessageBoxInstances), xacmlJsonRequest);
            return (null, AuthorizationProblems.AuthorizationUnavailable());
        }

        LogUndecidedResults(
            nameof(AuthorizeMessageBoxInstances),
            undecidedResults,
            xacmlJsonRequest
        );

        return (authorizedInstanceList.Values.ToList(), null);
    }

    /// <summary>
    /// The instance and the action that a result of a multi-decision request is about, from the
    /// attributes the PDP returns with it.
    /// </summary>
    private static (Guid? InstanceGuid, string? Action) GetInstanceAndAction(XacmlJsonResult result)
    {
        string? instanceId = null;
        string? action = null;
        foreach (
            XacmlJsonAttribute attribute in result.Category?.SelectMany(c => c.Attribute ?? [])
                ?? []
        )
        {
            if (attribute.AttributeId == XacmlResourceActionId)
            {
                action = attribute.Value;
            }
            else if (attribute.AttributeId == AltinnXacmlUrns.InstanceId)
            {
                instanceId = attribute.Value;
            }
        }

        string[]? parts = instanceId?.Split('/');
        return (
            parts is [_, var guid] && Guid.TryParse(guid, out Guid instanceGuid)
                ? instanceGuid
                : null,
            action
        );
    }

    /// <inheritdoc />
    public async Task<ProblemDetails?> AuthorizeInstanceAction(
        InstanceInternal instance,
        string action,
        string? task = null
    )
    {
        string org = instance.Org;
        string app = instance.AppId.Split('/')[1];
        int instanceOwnerPartyId = int.Parse(instance.InstanceOwner.PartyId);
        XacmlJsonRequestRoot request;

        ClaimsPrincipal user = _claimsPrincipalProvider.GetUser();
        if (instance.Id == Guid.Empty)
        {
            request = DecisionHelper.CreateDecisionRequest(
                org,
                app,
                user,
                action,
                instanceOwnerPartyId,
                null
            );
        }
        else
        {
            request = DecisionHelper.CreateDecisionRequest(
                org,
                app,
                user,
                action,
                instanceOwnerPartyId,
                instance.Id,
                task
            );
        }

        XacmlJsonResponse? response = await AskPdp(request);
        return ToProblem(response, user, nameof(AuthorizeInstanceAction), request);
    }

    /// <inheritdoc />
    public async Task<(InstanceInternal? Instance, ProblemDetails? Problem)> GetAuthorizedInstance(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        string action,
        bool includeElements,
        CancellationToken cancellationToken,
        bool syncAdapterBypass = false
    )
    {
        InstanceInternal? instance = await _instanceRepository.GetOne(
            instanceGuid,
            includeElements,
            cancellationToken
        );

        // Altinn Authorization looks a missing instance up in Storage and cannot decide, so it is not asked.
        if (instance is null)
        {
            return (null, AuthorizationProblems.NotFound(instanceOwnerPartyId, instanceGuid));
        }

        ProblemDetails? problem = await AuthorizeInstanceRequest(
            instance,
            action,
            syncAdapterBypass,
            cancellationToken
        );
        return problem is null ? (instance, null) : (null, problem);
    }

    /// <inheritdoc />
    public async Task<ProblemDetails?> AuthorizeInstanceRequest(
        InstanceInternal? instance,
        string action,
        bool syncAdapterBypass = false,
        CancellationToken cancellationToken = default
    )
    {
        if (syncAdapterBypass && HasSyncAdapterScope())
        {
            return null;
        }

        // Altinn Authorization looks a missing instance up in Storage and answers Indeterminate, so it
        // is not asked. Every caller gets the same answer whether or not the instance exists.
        if (instance is null)
        {
            return AuthorizationProblems.Forbidden();
        }

        ClaimsPrincipal user = _claimsPrincipalProvider.GetUser();

        XacmlJsonRequestRoot request = DecisionHelper.CreateDecisionRequest(
            null,
            null,
            user,
            action
        );
        SetResourceFromInstance(request, instance);
        XacmlJsonResponse? response = await GetDecisionForRequestWithCache(
            request,
            cancellationToken
        );

        return ToProblem(response, user, nameof(AuthorizeInstanceRequest), request);
    }

    /// <summary>
    /// Turns a single PDP decision into the problem to answer with: null when the user is authorized,
    /// 503 when Altinn Authorization gave no decision, and 403 otherwise.
    /// </summary>
    private ProblemDetails? ToProblem(
        XacmlJsonResponse? response,
        ClaimsPrincipal user,
        string operation,
        XacmlJsonRequestRoot request
    )
    {
        if (!AuthorizationProblems.HasDecision(response))
        {
            LogNoDecision(operation, request);
            return AuthorizationProblems.AuthorizationUnavailable();
        }

        return DecisionHelper.ValidatePdpDecision(response.Response, user)
            ? null
            : AuthorizationProblems.Forbidden();
    }

    /// <summary>
    /// Logs that Altinn Authorization gave no decision. The subject is left out, because it holds the
    /// caller's identifiers.
    /// </summary>
    private void LogNoDecision(string operation, XacmlJsonRequestRoot request) =>
        _logger.LogWarning(
            "// Authorization Helper // {Operation} got no decision from Altinn Authorization for actions {Actions} on {ResourceCount} resources of apps {Apps}.",
            operation,
            string.Join(',', GetAttributeValues(request.Request.Action, XacmlResourceActionId)),
            request.Request.Resource?.Count ?? 0,
            GetApps(request)
        );

    /// <summary>
    /// Logs that a list left out instances because Altinn Authorization gave no decision on some of
    /// their actions. The subject is left out, because it holds the caller's identifiers.
    /// </summary>
    private void LogUndecidedResults(
        string operation,
        int undecidedResults,
        XacmlJsonRequestRoot request
    )
    {
        if (undecidedResults == 0)
        {
            return;
        }

        _logger.LogWarning(
            "// Authorization Helper // {Operation} got no decision on {UndecidedResults} of the results for actions {Actions} on {ResourceCount} resources of apps {Apps}, and left those out.",
            operation,
            undecidedResults,
            string.Join(',', GetAttributeValues(request.Request.Action, XacmlResourceActionId)),
            request.Request.Resource?.Count ?? 0,
            GetApps(request)
        );
    }

    private static string GetApps(XacmlJsonRequestRoot request) =>
        string.Join(
            ',',
            GetAttributeValues(request.Request.Resource, AltinnXacmlUrns.OrgId)
                .Zip(
                    GetAttributeValues(request.Request.Resource, AltinnXacmlUrns.AppId),
                    (org, app) => $"{org}/{app}"
                )
                .Distinct()
        );

    private static IEnumerable<string> GetAttributeValues(
        List<XacmlJsonCategory> categories,
        string attributeId
    ) =>
        (categories ?? [])
            .SelectMany(category => category.Attribute ?? [])
            .Where(attribute => attribute.AttributeId == attributeId)
            .Select(attribute => attribute.Value);

    /// <summary>
    /// Asks Altinn Authorization for a decision. A request that times out gives no decision, like an
    /// unanswered one, so that the caller can retry. Cancellation by the caller is passed on.
    /// </summary>
    private async Task<XacmlJsonResponse?> AskPdp(
        XacmlJsonRequestRoot request,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            return await _pdp.GetDecisionForRequest(request, cancellationToken);
        }
        catch (TaskCanceledException e)
            when (e.InnerException is TimeoutException && !cancellationToken.IsCancellationRequested
            )
        {
            _logger.LogWarning(
                e,
                "// Authorization Helper // The request to Altinn Authorization timed out."
            );
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<ProblemDetails?> AuthorizeAnyOfInstanceActions(
        InstanceInternal instance,
        List<string> actions
    )
    {
        if (actions.Count == 0)
        {
            return AuthorizationProblems.Forbidden();
        }

        ClaimsPrincipal user = _claimsPrincipalProvider.GetUser();
        XacmlJsonRequestRoot request = CreateMultiDecisionRequest(user, [instance], actions);

        _logger.LogDebug(
            "// Authorization Helper // AuthorizeAnyOfInstanceActions // request: {Request}",
            JsonSerializer.Serialize(request)
        );
        XacmlJsonResponse? response = await AskPdp(request);

        _logger.LogDebug(
            "// Authorization Helper // AuthorizeAnyOfInstanceActions // response: {Response}",
            JsonSerializer.Serialize(response)
        );

        // One permitted action is enough, even when Altinn Authorization could not decide on another.
        if (
            response?.Response is not null
            && response.Response.Exists(result =>
                AuthorizationProblems.IsDecided(result)
                && DecisionHelper.ValidateDecisionResult(result, user)
            )
        )
        {
            return null;
        }

        if (!AuthorizationProblems.HasDecision(response))
        {
            LogNoDecision(nameof(AuthorizeAnyOfInstanceActions), request);
            return AuthorizationProblems.AuthorizationUnavailable();
        }

        return AuthorizationProblems.Forbidden();
    }

    /// <inheritdoc />
    public async Task<(
        List<InstanceInternal>? Instances,
        ProblemDetails? Problem
    )> AuthorizeInstances(List<InstanceInternal> instances)
    {
        if (instances.Count == 0)
        {
            return ([], null);
        }

        List<InstanceInternal> authorizedInstanceList = [];
        List<string> actionTypes = new() { AuthorizationActions.Read };

        ClaimsPrincipal user = _claimsPrincipalProvider.GetUser();
        XacmlJsonRequestRoot xacmlJsonRequest = CreateMultiDecisionRequest(
            user,
            instances,
            actionTypes
        );
        XacmlJsonResponse? response = await AskPdp(xacmlJsonRequest);
        if (response?.Response is not { Count: > 0 })
        {
            LogNoDecision(nameof(AuthorizeInstances), xacmlJsonRequest);
            return (null, AuthorizationProblems.AuthorizationUnavailable());
        }

        // An instance that Altinn Authorization could not decide on is left out, as a refused one is.
        LogUndecidedResults(
            nameof(AuthorizeInstances),
            response.Response.Count(result => !AuthorizationProblems.IsDecided(result)),
            xacmlJsonRequest
        );
        foreach (
            XacmlJsonResult result in response.Response.Where(result =>
                AuthorizationProblems.IsDecided(result)
                && DecisionHelper.ValidateDecisionResult(result, user)
            )
        )
        {
            string instanceId = string.Empty;

            // Loop through all attributes in Category from the response
            foreach (var attributes in result.Category.Select(category => category.Attribute))
            {
                foreach (
                    var attribute in attributes.Where(a =>
                        a.AttributeId.Equals(AltinnXacmlUrns.InstanceId)
                    )
                )
                {
                    instanceId = attribute.Value;
                }
            }

            Guid instanceGuid = Guid.Parse(instanceId.Split('/')[1]);
            if (instances.Find(i => i.Id == instanceGuid) is { } instance)
            {
                authorizedInstanceList.Add(instance);
            }
        }

        return (authorizedInstanceList, null);
    }

    /// <inheritdoc />
    public bool UserHasRequiredScope(List<string> requiredScope)
    {
        var contextScope = GetContextScope();

        if (!string.IsNullOrWhiteSpace(contextScope))
        {
            // A null or empty required scope must never match: null would throw in Contains and
            // empty would match any scope, silently granting access on a misconfiguration.
            return requiredScope.Exists(scope =>
                !string.IsNullOrEmpty(scope)
                && contextScope.Contains(scope, StringComparison.InvariantCultureIgnoreCase)
            );
        }

        return false;
    }

    /// <inheritdoc />
    public bool UserHasRequiredScope(string requiredScope)
    {
        // A null or empty required scope must never match: null would throw in Contains and
        // empty would match any scope, silently granting access on a misconfiguration.
        if (string.IsNullOrEmpty(requiredScope))
        {
            return false;
        }

        var contextScope = GetContextScope();

        if (!string.IsNullOrWhiteSpace(contextScope))
        {
            return contextScope.Contains(
                requiredScope,
                StringComparison.InvariantCultureIgnoreCase
            );
        }

        return false;
    }

    /// <inheritdoc />
    public async Task<XacmlJsonResponse?> GetDecisionForRequest(
        XacmlJsonRequestRoot xacmlJsonRequest
    )
    {
        return await AskPdp(xacmlJsonRequest);
    }

    /// <summary>
    /// Gets the decision from the cache when present, otherwise asks the PDP and caches a non-null response.
    /// </summary>
    private async Task<XacmlJsonResponse?> GetDecisionForRequestWithCache(
        XacmlJsonRequestRoot request,
        CancellationToken cancellationToken
    )
    {
        string cacheKey = GetCacheKeyForDecisionRequest(request);

        if (!_memoryCache.TryGetValue(cacheKey, out XacmlJsonResponse? response))
        {
            // Key not in cache, so get decision from PDP.
            response = await AskPdp(request, cancellationToken);

            // Set the cache options
            MemoryCacheEntryOptions cacheEntryOptions = new MemoryCacheEntryOptions()
                .SetPriority(CacheItemPriority.High)
                .SetAbsoluteExpiration(new TimeSpan(0, _pepSettings.PdpDecisionCachingTimeout, 0));
            if (AuthorizationProblems.HasDecision(response))
            {
                _memoryCache.Set(cacheKey, response, cacheEntryOptions);
            }
        }

        return response;
    }

    /// <summary>
    /// Creates multi decision request.
    /// </summary>
    public static XacmlJsonRequestRoot CreateMultiDecisionRequest(
        ClaimsPrincipal user,
        List<InstanceInternal> instances,
        List<string> actionTypes
    )
    {
        ArgumentNullException.ThrowIfNull(user);

        XacmlJsonRequest request = new() { AccessSubject = new List<XacmlJsonCategory>() };

        request.AccessSubject.Add(CreateMultipleSubjectCategory(user.Claims));
        request.Action = CreateMultipleActionCategory(actionTypes);
        request.Resource = CreateMultipleResourceCategory(instances);
        request.MultiRequests = CreateMultiRequestsCategory(
            request.AccessSubject,
            request.Action,
            request.Resource
        );

        XacmlJsonRequestRoot jsonRequest = new() { Request = request };

        return jsonRequest;
    }

    /// <summary>
    /// Replaces the resource attributes with the instance's identity and process context so the PDP has it all.
    /// </summary>
    private static void SetResourceFromInstance(
        XacmlJsonRequestRoot request,
        InstanceInternal instance
    )
    {
        var instanceProps = GetInstanceProperties(instance);

        XacmlJsonCategory resource = new() { Attribute = [] };
        if (instanceProps.Task != null)
        {
            AddResourceAttribute(resource, XacmlResourceTaskId, instanceProps.Task);
        }
        else
        {
            AddResourceAttribute(resource, XacmlResourceEndId, instance.Process?.EndEvent);
        }

        AddResourceAttribute(
            resource,
            AltinnXacmlUrns.InstanceId,
            instanceProps.InstanceId,
            includeResult: true
        );
        AddResourceAttribute(resource, AltinnXacmlUrns.PartyId, instanceProps.InstanceOwnerPartyId);
        AddResourceAttribute(resource, AltinnXacmlUrns.OrgId, instanceProps.Org);
        AddResourceAttribute(resource, AltinnXacmlUrns.AppId, instanceProps.App);

        request.Request.Resource = [resource];
    }

    /// <summary>
    /// Adds a resource attribute unless the value is empty.
    /// </summary>
    private static void AddResourceAttribute(
        XacmlJsonCategory resource,
        string attributeId,
        string? value,
        bool includeResult = false
    )
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        resource.Attribute.Add(
            DecisionHelper.CreateXacmlJsonAttribute(
                attributeId,
                value,
                DefaultType,
                DefaultIssuer,
                includeResult
            )
        );
    }

    private string? GetContextScope()
    {
        ClaimsPrincipal user = _claimsPrincipalProvider.GetUser();
        string? contextScope = user
            .Identities?.FirstOrDefault(i =>
                i.AuthenticationType != null
                && i.AuthenticationType.Equals("AuthenticationTypes.Federation")
            )
            ?.Claims.Where(c => c.Type.Equals("urn:altinn:scope"))
            ?.Select(c => c.Value)
            .FirstOrDefault();

        contextScope ??= user
            .Claims.Where(c => c.Type.Equals("scope"))
            .Select(c => c.Value)
            .FirstOrDefault();

        return contextScope;
    }

    private static (
        string? InstanceId,
        Guid InstanceGuid,
        string? Task,
        string InstanceOwnerPartyId,
        string Org,
        string App
    ) GetInstanceProperties(InstanceInternal instance)
    {
        string? instanceId =
            instance.Id == Guid.Empty ? null : $"{instance.InstanceOwner.PartyId}/{instance.Id}";
        Guid instanceGuid = instance.Id;
        string? task = instance.Process?.CurrentTask?.ElementId;
        string instanceOwnerPartyId = instance.InstanceOwner.PartyId;
        string org = instance.Org;
        string app = instance.AppId.Split("/")[1];

        return (instanceId, instanceGuid, task, instanceOwnerPartyId, org, app);
    }

    private static XacmlJsonCategory CreateMultipleSubjectCategory(IEnumerable<Claim> claims)
    {
        XacmlJsonCategory subjectAttributes = DecisionHelper.CreateSubjectCategory(claims);
        subjectAttributes.Id = SubjectId + "1";

        return subjectAttributes;
    }

    private static List<XacmlJsonCategory> CreateMultipleActionCategory(List<string> actionTypes)
    {
        List<XacmlJsonCategory> actionCategories = new();
        int counter = 1;

        foreach (string actionType in actionTypes)
        {
            XacmlJsonCategory actionCategory;
            actionCategory = DecisionHelper.CreateActionCategory(actionType, true);
            actionCategory.Id = ActionId + counter.ToString();
            actionCategories.Add(actionCategory);
            counter++;
        }

        return actionCategories;
    }

    private static List<XacmlJsonCategory> CreateMultipleResourceCategory(
        List<InstanceInternal> instances
    )
    {
        List<XacmlJsonCategory> resourcesCategories = new();
        int counter = 1;

        foreach (InstanceInternal instance in instances)
        {
            XacmlJsonCategory resourceCategory = new()
            {
                Attribute = new List<XacmlJsonAttribute>(),
            };

            var instanceProps = GetInstanceProperties(instance);

            if (instanceProps.Task != null)
            {
                resourceCategory.Attribute.Add(
                    DecisionHelper.CreateXacmlJsonAttribute(
                        XacmlResourceTaskId,
                        instanceProps.Task,
                        DefaultType,
                        DefaultIssuer
                    )
                );
            }
            else if (instance.Process?.EndEvent != null)
            {
                resourceCategory.Attribute.Add(
                    DecisionHelper.CreateXacmlJsonAttribute(
                        XacmlResourceEndId,
                        instance.Process.EndEvent,
                        DefaultType,
                        DefaultIssuer
                    )
                );
            }
            else if (
                instance.DataValues != null
                && (
                    instance.DataValues.ContainsKey("A1ArchRef")
                    || instance.DataValues.ContainsKey("A2ArchRef")
                )
            )
            {
                // Add a dummy end event for migrated a1/a2 instances
                resourceCategory.Attribute.Add(
                    DecisionHelper.CreateXacmlJsonAttribute(
                        XacmlResourceEndId,
                        "MigratedA1A2",
                        DefaultType,
                        DefaultIssuer
                    )
                );
            }

            if (!string.IsNullOrWhiteSpace(instanceProps.InstanceId))
            {
                resourceCategory.Attribute.Add(
                    DecisionHelper.CreateXacmlJsonAttribute(
                        AltinnXacmlUrns.InstanceId,
                        instanceProps.InstanceId,
                        DefaultType,
                        DefaultIssuer,
                        true
                    )
                );
            }
            else if (instanceProps.InstanceGuid != Guid.Empty)
            {
                resourceCategory.Attribute.Add(
                    DecisionHelper.CreateXacmlJsonAttribute(
                        AltinnXacmlUrns.InstanceId,
                        instanceProps.InstanceOwnerPartyId + "/" + instanceProps.InstanceGuid,
                        DefaultType,
                        DefaultIssuer,
                        true
                    )
                );
            }

            resourceCategory.Attribute.Add(
                DecisionHelper.CreateXacmlJsonAttribute(
                    AltinnXacmlUrns.PartyId,
                    instanceProps.InstanceOwnerPartyId,
                    DefaultType,
                    DefaultIssuer
                )
            );
            resourceCategory.Attribute.Add(
                DecisionHelper.CreateXacmlJsonAttribute(
                    AltinnXacmlUrns.OrgId,
                    instanceProps.Org,
                    DefaultType,
                    DefaultIssuer
                )
            );
            resourceCategory.Attribute.Add(
                DecisionHelper.CreateXacmlJsonAttribute(
                    AltinnXacmlUrns.AppId,
                    instanceProps.App,
                    DefaultType,
                    DefaultIssuer
                )
            );
            resourceCategory.Id = ResourceId + counter.ToString();
            resourcesCategories.Add(resourceCategory);
            counter++;
        }

        return resourcesCategories;
    }

    private static XacmlJsonMultiRequests CreateMultiRequestsCategory(
        List<XacmlJsonCategory> subjects,
        List<XacmlJsonCategory> actions,
        List<XacmlJsonCategory> resources
    )
    {
        List<string> subjectIds = subjects.Select(s => s.Id).ToList();
        List<string> actionIds = actions.Select(a => a.Id).ToList();
        List<string> resourceIds = resources.Select(r => r.Id).ToList();

        XacmlJsonMultiRequests multiRequests = new()
        {
            RequestReference = CreateRequestReference(subjectIds, actionIds, resourceIds),
        };

        return multiRequests;
    }

    private static List<XacmlJsonRequestReference> CreateRequestReference(
        List<string> subjectIds,
        List<string> actionIds,
        List<string> resourceIds
    )
    {
        List<XacmlJsonRequestReference> references = new();

        foreach (string resourceId in resourceIds)
        {
            foreach (string actionId in actionIds)
            {
                foreach (string subjectId in subjectIds)
                {
                    XacmlJsonRequestReference reference = new();
                    List<string> referenceId = new() { subjectId, actionId, resourceId };
                    reference.ReferenceId = referenceId;
                    references.Add(reference);
                }
            }
        }

        return references;
    }

    /// <summary>
    /// This method creates a unique cache key based on all relevant attributes in a decision request
    /// </summary>
    /// <param name="request">The decision request</param>
    /// <returns>The cache key</returns>
    private static string GetCacheKeyForDecisionRequest(XacmlJsonRequestRoot request)
    {
        StringBuilder resourceKey = new();
        foreach (XacmlJsonCategory category in request.Request.Resource)
        {
            foreach (XacmlJsonAttribute atr in category.Attribute)
            {
                resourceKey.Append(atr.AttributeId + ":" + atr.Value + ";");
            }
        }

        StringBuilder subjectKey = new();
        foreach (XacmlJsonCategory category in request.Request.AccessSubject)
        {
            foreach (XacmlJsonAttribute atr in category.Attribute)
            {
                subjectKey.Append(atr.AttributeId + ":" + atr.Value + ";");
            }
        }

        StringBuilder actionKey = new();
        foreach (XacmlJsonCategory category in request.Request.Action)
        {
            foreach (XacmlJsonAttribute atr in category.Attribute)
            {
                actionKey.Append(atr.AttributeId + ":" + atr.Value + ";");
            }
        }

        return MemoryCachePrefixes.PdpDecision
            + subjectKey.ToString()
            + actionKey.ToString()
            + resourceKey.ToString();
    }

    /// <inheritdoc />
    public bool HasSyncAdapterScope()
    {
        string? scope = _settings.InstanceSyncAdapterScope;
        string? contextScope = GetContextScope();
        if (string.IsNullOrEmpty(scope) || string.IsNullOrWhiteSpace(contextScope))
        {
            return false;
        }

        return contextScope
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Contains(scope, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public bool IsCalledByApp(InstanceInternal instance) =>
        _claimsPrincipalProvider.GetUser().GetOrg() is { } org && org == instance.Org;
}
