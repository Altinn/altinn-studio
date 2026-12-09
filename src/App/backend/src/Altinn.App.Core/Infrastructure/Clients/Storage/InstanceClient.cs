using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Newtonsoft.Json;

namespace Altinn.App.Core.Infrastructure.Clients.Storage;

/// <summary>
/// A client for handling actions on instances in Altinn Platform.
/// </summary>
internal sealed class InstanceClient : IInstanceClient, IInstanceClientWithStorageMetadata
{
    private readonly ILogger _logger;
    private readonly IAuthenticationTokenResolver _tokenResolver;
    private readonly HttpClient _client;
    private readonly Telemetry? _telemetry;
    private readonly AuthenticationMethod _defaultAuthenticationMethod = StorageAuthenticationMethod.CurrentUser();

    /// <summary>
    /// Initializes a new instance of the <see cref="InstanceClient"/> class.
    /// </summary>
    /// <param name="platformSettings">the platform settings</param>
    /// <param name="logger">the logger</param>
    /// <param name="tokenResolver">Get user token from httpContext</param>
    /// <param name="httpClient">A HttpClient that can be used to perform HTTP requests against the platform.</param>
    /// <param name="telemetry">Telemetry for traces and metrics.</param>
    public InstanceClient(
        IOptions<PlatformSettings> platformSettings,
        ILogger<InstanceClient> logger,
        IAuthenticationTokenResolver tokenResolver,
        HttpClient httpClient,
        Telemetry? telemetry = null
    )
    {
        _logger = logger;
        _tokenResolver = tokenResolver;
        httpClient.BaseAddress = new Uri(platformSettings.Value.ApiStorageEndpoint);
        httpClient.DefaultRequestHeaders.Add(General.SubscriptionKeyHeaderName, platformSettings.Value.SubscriptionKey);
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        _client = httpClient;
        _telemetry = telemetry;
    }

    /// <inheritdoc />
    public async Task<Instance> GetInstance(
        string app,
        string org,
        int instanceOwnerPartyId,
        Guid instanceId,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        ValidatorStorageReadCheck.NoticeRead(instanceId, CallName(nameof(GetInstance)));
        return (
            await ((IInstanceClientWithStorageMetadata)this).GetInstanceWithStorageMetadata(
                app,
                org,
                instanceOwnerPartyId,
                instanceId,
                authenticationMethod,
                cancellationToken
            )
        ).Instance;
    }

    /// <inheritdoc />
    async Task<InstanceWithStorageMetadata> IInstanceClientWithStorageMetadata.GetInstanceWithStorageMetadata(
        string app,
        string org,
        int instanceOwnerPartyId,
        Guid instanceId,
        StorageAuthenticationMethod? authenticationMethod,
        CancellationToken cancellationToken
    )
    {
        using var activity = _telemetry?.StartGetInstanceByGuidActivity(instanceId);
        string instanceIdentifier = $"{instanceOwnerPartyId}/{instanceId}";

        string apiUrl = $"instances/{instanceIdentifier}";
        string token = await _tokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );

        using HttpResponseMessage response = await _client.GetAsync(
            token,
            apiUrl,
            cancellationToken: cancellationToken
        );
        if (response.StatusCode == HttpStatusCode.OK)
        {
            Instance instance = await JsonSerializerPermissive.Deserialize<Instance>(
                response.Content,
                cancellationToken
            );
            return CreateInstanceResult(instance, response);
        }
        else
        {
            _logger.LogError($"Unable to fetch instance with instance id {instanceId}");
            throw await PlatformHttpException.Create(response, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task<Instance> GetInstance(
        Instance instance,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        ValidatorStorageReadCheck.NoticeRead(
            new InstanceIdentifier(instance).InstanceGuid,
            CallName(nameof(GetInstance))
        );
        return (
            await ((IInstanceClientWithStorageMetadata)this).GetInstanceWithStorageMetadata(
                instance,
                authenticationMethod,
                cancellationToken
            )
        ).Instance;
    }

    /// <inheritdoc />
    async Task<InstanceWithStorageMetadata> IInstanceClientWithStorageMetadata.GetInstanceWithStorageMetadata(
        Instance instance,
        StorageAuthenticationMethod? authenticationMethod,
        CancellationToken cancellationToken
    )
    {
        Guid instanceGuid = Guid.Parse(instance.Id.Split("/")[1]);
        using var activity = _telemetry?.StartGetInstanceByInstanceActivity(instanceGuid);
        string app = instance.AppId.Split("/")[1];
        string org = instance.Org;
        int instanceOwnerPartyId = int.Parse(instance.InstanceOwner.PartyId, CultureInfo.InvariantCulture);

        return await ((IInstanceClientWithStorageMetadata)this).GetInstanceWithStorageMetadata(
            app,
            org,
            instanceOwnerPartyId,
            instanceGuid,
            authenticationMethod,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async Task<List<Instance>> GetInstances(
        Dictionary<string, StringValues> queryParams,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = _telemetry?.StartGetInstancesActivity();
        var apiUrl = QueryHelpers.AddQueryString("instances", queryParams);

        QueryResponse<Instance> queryResponse = await QueryInstances(apiUrl, authenticationMethod, cancellationToken);

        if (queryResponse.Count == 0)
        {
            return [];
        }
        List<Instance> instances = [.. queryResponse.Instances];

        while (!string.IsNullOrEmpty(queryResponse.Next))
        {
            queryResponse = await QueryInstances(queryResponse.Next, authenticationMethod, cancellationToken);
            instances.AddRange(queryResponse.Instances);
        }
        return instances;
    }

    private async Task<QueryResponse<Instance>> QueryInstances(
        string url,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        string token = await _tokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );
        using var activity = _telemetry?.StartQueryInstancesActivity();
        using HttpResponseMessage response = await _client.GetAsync(token, url, cancellationToken: cancellationToken);

        if (response.StatusCode == HttpStatusCode.OK)
        {
            QueryResponse<Instance> queryResponse = await JsonSerializerPermissive.Deserialize<QueryResponse<Instance>>(
                response.Content,
                cancellationToken
            );
            return queryResponse;
        }
        else
        {
            _logger.LogError("Unable to query instances from Platform Storage");
            throw await PlatformHttpException.Create(response, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task<Instance> UpdateProcess(
        Instance instance,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = _telemetry?.StartUpdateProcessActivity(instance);
        ProcessState processState = instance.Process;

        string apiUrl = $"instances/{instance.Id}/process";
        string token = await _tokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );

        string processStateString = JsonConvert.SerializeObject(processState);
        _logger.LogInformation($"update process state: {processStateString}");

        StringContent httpContent = new(processStateString, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _client.PutAsync(
            token,
            apiUrl,
            httpContent,
            // This app runs its own task-generated data cleanup at task start, so Storage must not
            // also prune elements generated from the entered task (which would race our own writes).
            skipTaskDataCleanup: true,
            cancellationToken: cancellationToken
        );
        if (response.StatusCode == HttpStatusCode.OK)
        {
            Instance updatedInstance = await JsonSerializerPermissive.Deserialize<Instance>(
                response.Content,
                cancellationToken
            );
            return CreateInstanceResult(updatedInstance, response).Instance;
        }
        else
        {
            _logger.LogError($"Unable to update instance process with instance id {instance.Id}");
            throw await PlatformHttpException.Create(response, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task<Instance> UpdateProcessAndEvents(
        Instance instance,
        List<InstanceEvent> events,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) =>
        (
            await ((IInstanceClientWithStorageMetadata)this).UpdateProcessAndEventsWithStorageMetadata(
                instance,
                events,
                authenticationMethod,
                cancellationToken: cancellationToken
            )
        ).Instance;

    /// <inheritdoc />
    async Task<InstanceWithStorageMetadata> IInstanceClientWithStorageMetadata.UpdateProcessAndEventsWithStorageMetadata(
        Instance instance,
        List<InstanceEvent> events,
        StorageAuthenticationMethod? authenticationMethod,
        StorageWritePreconditions? preconditions,
        CancellationToken cancellationToken
    )
    {
        using var activity = _telemetry?.StartUpdateProcessActivity(instance, events.Count);
        ProcessState processState = instance.Process;

        foreach (var instanceEvent in events)
            instanceEvent.InstanceId = instance.Id;

        string apiUrl = $"instances/{instance.Id}/process/instanceandevents";
        string token = await _tokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );

        var update = new ProcessStateUpdate { State = processState, Events = events };
        string updateString = JsonConvert.SerializeObject(update);
        _logger.LogInformation($"update process state: {updateString}");

        StringContent httpContent = new(updateString, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await SendStorageRequest(
            HttpMethod.Put,
            token,
            apiUrl,
            httpContent,
            preconditions,
            cancellationToken,
            // This app runs its own task-generated data cleanup at task start, so Storage must not
            // also prune elements generated from the entered task (which would race our own writes).
            skipTaskDataCleanup: true
        );
        if (response.StatusCode == HttpStatusCode.OK)
        {
            Instance updatedInstance = await JsonSerializerPermissive.Deserialize<Instance>(
                response.Content,
                cancellationToken
            );
            return CreateInstanceResult(updatedInstance, response);
        }
        else
        {
            _logger.LogError($"Unable to update instance process with instance id {instance.Id}");
            throw await PlatformHttpException.Create(response, cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task<Instance> CreateInstance(
        string org,
        string app,
        Instance instanceTemplate,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) =>
        (
            await ((IInstanceClientWithStorageMetadata)this).CreateInstanceWithStorageMetadata(
                org,
                app,
                instanceTemplate,
                authenticationMethod,
                cancellationToken
            )
        ).Instance;

    /// <inheritdoc/>
    async Task<InstanceWithStorageMetadata> IInstanceClientWithStorageMetadata.CreateInstanceWithStorageMetadata(
        string org,
        string app,
        Instance instanceTemplate,
        StorageAuthenticationMethod? authenticationMethod,
        CancellationToken cancellationToken
    )
    {
        using var activity = _telemetry?.StartCreateInstanceActivity();
        string apiUrl = $"instances?appId={org}/{app}";
        string token = await _tokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );

        StringContent content = new(JsonConvert.SerializeObject(instanceTemplate), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _client.PostAsync(
            token,
            apiUrl,
            content,
            cancellationToken: cancellationToken
        );

        if (response.IsSuccessStatusCode)
        {
            Instance createdInstance = await JsonSerializerPermissive.Deserialize<Instance>(
                response.Content,
                cancellationToken
            );
            _telemetry?.InstanceCreated(createdInstance);
            return CreateInstanceResult(createdInstance, response);
        }

        _logger.LogError(
            $"Unable to create instance {response.StatusCode} - {await response.Content.ReadAsStringAsync(CancellationToken.None)}"
        );
        throw await PlatformHttpException.Create(response, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Instance> AddCompleteConfirmation(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = _telemetry?.StartCompleteConfirmationActivity(instanceGuid, instanceOwnerPartyId);
        string apiUrl = $"instances/{instanceOwnerPartyId}/{instanceGuid}/complete";
        string token = await _tokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );

        using HttpResponseMessage response = await _client.PostAsync(
            token,
            apiUrl,
            new StringContent(string.Empty),
            cancellationToken: cancellationToken
        );

        if (response.StatusCode == HttpStatusCode.OK)
        {
            Instance instance = await JsonSerializerPermissive.Deserialize<Instance>(
                response.Content,
                cancellationToken
            );
            _telemetry?.InstanceCompleted(instance);
            return CreateInstanceResult(instance, response).Instance;
        }

        throw await PlatformHttpException.Create(response, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Instance> UpdateReadStatus(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        string readStatus,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = _telemetry?.StartUpdateReadStatusActivity(instanceGuid, instanceOwnerPartyId);
        string apiUrl = $"instances/{instanceOwnerPartyId}/{instanceGuid}/readstatus?status={readStatus}";
        string token = await _tokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );

        using HttpResponseMessage response = await _client.PutAsync(
            token,
            apiUrl,
            new StringContent(string.Empty),
            cancellationToken: cancellationToken
        );

        if (response.StatusCode == HttpStatusCode.OK)
        {
            Instance instance = await JsonSerializerPermissive.Deserialize<Instance>(
                response.Content,
                cancellationToken
            );
            return CreateInstanceResult(instance, response).Instance;
        }

        _logger.LogError(
            $"Could not update read status for instance {instanceOwnerPartyId}/{instanceGuid}. Request failed with status code {response.StatusCode}"
        );
#nullable disable
        return null;
#nullable restore
    }

    /// <inheritdoc/>
    public async Task<Instance> UpdateSubstatus(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Substatus substatus,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = _telemetry?.StartUpdateSubStatusActivity(instanceGuid, instanceOwnerPartyId);
        string apiUrl = $"instances/{instanceOwnerPartyId}/{instanceGuid}/substatus";
        string token = await _tokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );

        using HttpResponseMessage response = await _client.PutAsync(
            token,
            apiUrl,
            new StringContent(JsonConvert.SerializeObject(substatus), Encoding.UTF8, "application/json"),
            cancellationToken: cancellationToken
        );

        if (response.StatusCode == HttpStatusCode.OK)
        {
            Instance instance = await JsonSerializerPermissive.Deserialize<Instance>(
                response.Content,
                cancellationToken
            );
            return CreateInstanceResult(instance, response).Instance;
        }

        throw await PlatformHttpException.Create(response, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Instance> UpdatePresentationTexts(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        PresentationTexts presentationTexts,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) =>
        (
            await ((IInstanceClientWithStorageMetadata)this).UpdatePresentationTextsWithStorageMetadata(
                instanceOwnerPartyId,
                instanceGuid,
                presentationTexts,
                authenticationMethod,
                cancellationToken: cancellationToken
            )
        ).Instance;

    /// <inheritdoc />
    async Task<InstanceWithStorageMetadata> IInstanceClientWithStorageMetadata.UpdatePresentationTextsWithStorageMetadata(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        PresentationTexts presentationTexts,
        StorageAuthenticationMethod? authenticationMethod,
        StorageWritePreconditions? preconditions,
        CancellationToken cancellationToken
    )
    {
        using var activity = _telemetry?.StartUpdatePresentationTextActivity(instanceGuid, instanceOwnerPartyId);
        string apiUrl = $"instances/{instanceOwnerPartyId}/{instanceGuid}/presentationtexts";
        string token = await _tokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );

        using HttpResponseMessage response = await SendStorageRequest(
            HttpMethod.Put,
            token,
            apiUrl,
            new StringContent(JsonConvert.SerializeObject(presentationTexts), Encoding.UTF8, "application/json"),
            preconditions,
            cancellationToken
        );

        if (response.StatusCode == HttpStatusCode.OK)
        {
            Instance instance = await JsonSerializerPermissive.Deserialize<Instance>(
                response.Content,
                cancellationToken
            );
            return CreateInstanceResult(instance, response);
        }

        throw await PlatformHttpException.Create(response, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Instance> UpdateDataValues(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        DataValues dataValues,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) =>
        (
            await ((IInstanceClientWithStorageMetadata)this).UpdateDataValuesWithStorageMetadata(
                instanceOwnerPartyId,
                instanceGuid,
                dataValues,
                authenticationMethod,
                cancellationToken: cancellationToken
            )
        ).Instance;

    /// <inheritdoc />
    async Task<InstanceWithStorageMetadata> IInstanceClientWithStorageMetadata.UpdateDataValuesWithStorageMetadata(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        DataValues dataValues,
        StorageAuthenticationMethod? authenticationMethod,
        StorageWritePreconditions? preconditions,
        CancellationToken cancellationToken
    )
    {
        using var activity = _telemetry?.StartUpdateDataValuesActivity(instanceGuid, instanceOwnerPartyId);
        string apiUrl = $"instances/{instanceOwnerPartyId}/{instanceGuid}/datavalues";
        string token = await _tokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );

        using HttpResponseMessage response = await SendStorageRequest(
            HttpMethod.Put,
            token,
            apiUrl,
            new StringContent(JsonConvert.SerializeObject(dataValues), Encoding.UTF8, "application/json"),
            preconditions,
            cancellationToken
        );

        if (response.StatusCode == HttpStatusCode.OK)
        {
            Instance instance = await JsonSerializerPermissive.Deserialize<Instance>(
                response.Content,
                cancellationToken
            );
            return CreateInstanceResult(instance, response);
        }

        throw await PlatformHttpException.Create(response, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Instance> DeleteInstance(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        bool hard,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = _telemetry?.StartDeleteInstanceActivity(instanceGuid, instanceOwnerPartyId);
        string apiUrl = $"instances/{instanceOwnerPartyId}/{instanceGuid}?hard={hard}";
        string token = await _tokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );
        using HttpResponseMessage response = await _client.DeleteAsync(
            token,
            apiUrl,
            cancellationToken: cancellationToken
        );

        if (response.StatusCode == HttpStatusCode.OK)
        {
            Instance instance = await JsonSerializerPermissive.Deserialize<Instance>(
                response.Content,
                cancellationToken
            );
            _telemetry?.InstanceDeleted(instance);
            return CreateInstanceResult(instance, response).Instance;
        }

        throw await PlatformHttpException.Create(response, cancellationToken);
    }

    private static string CallName(string method) => $"{nameof(IInstanceClient)}.{method}";

    private async Task<HttpResponseMessage> SendStorageRequest(
        HttpMethod method,
        string token,
        string apiUrl,
        HttpContent? content,
        StorageWritePreconditions? preconditions,
        CancellationToken cancellationToken,
        bool skipTaskDataCleanup = false
    )
    {
        if (skipTaskDataCleanup)
        {
            char separator = apiUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?';
            apiUrl = $"{apiUrl}{separator}deleteGeneratedElements=false";
        }

        using HttpRequestMessage request = new(method, apiUrl) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        StoragePreconditionHeaders.Add(request.Headers, preconditions);

        return await _client.SendAsync(request, cancellationToken);
    }

    private static InstanceWithStorageMetadata CreateInstanceResult(Instance instance, HttpResponseMessage response)
    {
        StorageVersionMetadata metadata = StorageResponseMetadata.ReadVersionMetadata(response);
        return new InstanceWithStorageMetadata(instance, metadata);
    }
}
