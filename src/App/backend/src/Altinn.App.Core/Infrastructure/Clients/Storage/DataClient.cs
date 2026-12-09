using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;

namespace Altinn.App.Core.Infrastructure.Clients.Storage;

/// <summary>
/// A client for handling actions on data in Altinn Platform.
/// </summary>
internal sealed class DataClient : IDataClient, IDataClientWithStorageMetadata, IInstanceMutationClient
{
    private readonly PlatformSettings _platformSettings;
    private readonly ILogger _logger;
    private readonly IAuthenticationTokenResolver _authenticationTokenResolver;
    private readonly IAppMetadata _appMetadata;
    private readonly ModelSerializationService _modelSerializationService;
    private readonly Telemetry? _telemetry;
    private readonly HttpClient _client;
    private readonly AuthenticationMethod _defaultAuthenticationMethod = StorageAuthenticationMethod.CurrentUser();

    private static readonly TimeSpan _httpOperationTimeout = TimeSpan.FromSeconds(100);

    /// <summary>
    /// Initializes a new data of the <see cref="DataClient"/> class.
    /// </summary>
    /// <param name="httpClient">A HttpClient from the built-in HttpClient factory.</param>
    /// <param name="serviceProvider">The service provider</param>
    public DataClient(HttpClient httpClient, IServiceProvider serviceProvider)
    {
        _authenticationTokenResolver = serviceProvider.GetRequiredService<IAuthenticationTokenResolver>();
        _appMetadata = serviceProvider.GetRequiredService<IAppMetadata>();
        _modelSerializationService = serviceProvider.GetRequiredService<ModelSerializationService>();
        _platformSettings = serviceProvider.GetRequiredService<IOptions<PlatformSettings>>().Value;
        _logger = serviceProvider.GetRequiredService<ILogger<DataClient>>();
        _telemetry = serviceProvider.GetService<Telemetry>();
        httpClient.BaseAddress = new Uri(_platformSettings.ApiStorageEndpoint);
        httpClient.DefaultRequestHeaders.Add(General.SubscriptionKeyHeaderName, _platformSettings.SubscriptionKey);
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        httpClient.Timeout = Timeout.InfiniteTimeSpan;
        _client = httpClient;
    }

    /// <inheritdoc />
    [Obsolete("Use InsertFormData with Instance parameter instead")]
    public async Task<DataElement> InsertFormData<T>(
        T dataToSerialize,
        Guid instanceGuid,
        Type type,
        string org,
        string app,
        int instanceOwnerPartyId,
        string dataType,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
        where T : notnull
    {
        if (type != dataToSerialize.GetType())
        {
            throw new ArgumentException(
                $"The provided type {type.FullName} does not match the type of dataToSerialize {dataToSerialize.GetType().FullName}"
            );
        }
        Instance instance = new() { Id = $"{instanceOwnerPartyId}/{instanceGuid}" };
        return await InsertFormData(instance, dataType, dataToSerialize, authenticationMethod, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<DataElement> InsertFormData(
        Instance instance,
        string dataTypeId,
        object dataToSerialize,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = _telemetry?.StartInsertFormDataActivity(instance);
        var appMetadata = _appMetadata.ApplicationMetadata;
        var dataType =
            appMetadata.DataTypes.Find(d => d.Id == dataTypeId)
            ?? throw new InvalidOperationException($"Data type {dataTypeId} not found in applicationmetadata.json");

        var (data, contentType) = _modelSerializationService.SerializeToStorage(dataToSerialize, dataType, null);

        return await InsertBinaryData(
            instance.Id,
            dataTypeId,
            contentType,
            null,
            new MemoryAsStream(data),
            null,
            authenticationMethod,
            cancellationToken
        );
    }

    /// <inheritdoc />
    [Obsolete("Use the UpdateFormData method with Instance parameter instead")]
    public async Task<DataElement> UpdateData<T>(
        T dataToSerialize,
        Guid instanceGuid,
        Type type,
        string org,
        string app,
        int instanceOwnerPartyId,
        Guid dataId,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
        where T : notnull
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartUpdateDataActivity(instanceGuid, dataId);
        // Verify that all dataTypes uses XML serialization so that the deprecated method might work as expected without access to dataElement.ContentType
        if (type != dataToSerialize.GetType())
        {
            throw new ArgumentException(
                $"The provided type {type.FullName} does not match the type of dataToSerialize {dataToSerialize.GetType().FullName}"
            );
        }
        var classRef = type.FullName;
        var appMetadata = _appMetadata.ApplicationMetadata;
        if (TypeAllowsJson(classRef, appMetadata))
        {
            throw new InvalidOperationException(
                $"The data type {classRef} is configured to use JSON serialization and must use UpdateFormData method instead"
            );
        }

        string instanceIdentifier = $"{instanceOwnerPartyId}/{instanceGuid}";
        string apiUrl = $"instances/{instanceIdentifier}/data/{dataId}";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        var serializedBytes = _modelSerializationService.SerializeToXml(dataToSerialize);
        var contentType = "application/xml";

        StreamContent streamContent = new(new MemoryAsStream(serializedBytes));
        streamContent.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);

        using HttpResponseMessage response = await _client.PutAsync(
            token,
            apiUrl,
            streamContent,
            cancellationToken: cts.Token
        );

        if (response.IsSuccessStatusCode)
        {
            string instanceData = await response.Content.ReadAsStringAsync(cts.Token);
            // ! TODO: this null-forgiving operator should be fixed/removed for the next major release
            DataElement dataElement = JsonConvert.DeserializeObject<DataElement>(instanceData)!;
            return dataElement;
        }

        throw await PlatformHttpException.Create(response, cts.Token);
    }

    /// <inheritdoc />
    public async Task<DataElement> UpdateFormData(
        Instance instance,
        object dataToSerialize,
        DataElement dataElement,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = _telemetry?.StartUpdateDataActivity(instance, dataElement);

        var appMetadata = _appMetadata.ApplicationMetadata;

        var dataType =
            appMetadata.DataTypes.Find(d => d.Id == dataElement.DataType)
            ?? throw new InvalidOperationException(
                $"Data type {dataElement.DataType} not found in applicationmetadata.json"
            );

        var (data, contentType) = _modelSerializationService.SerializeToStorage(dataToSerialize, dataType, dataElement);

        return await UpdateBinaryData(
            new InstanceIdentifier(instance),
            contentType,
            dataElement.Filename,
            Guid.Parse(dataElement.Id),
            new MemoryAsStream(data),
            authenticationMethod,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async Task<Stream> GetBinaryData(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataId,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        ValidatorStorageReadCheck.NoticeRead(instanceGuid, $"{nameof(IDataClient)}.{nameof(GetBinaryData)}");
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartGetBinaryDataActivity(instanceGuid, dataId);
        string instanceIdentifier = $"{instanceOwnerPartyId}/{instanceGuid}";
        string apiUrl = $"instances/{instanceIdentifier}/data/{dataId}";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        HttpResponseMessage response = await _client.GetAsync(token, apiUrl, cancellationToken: cts.Token);

        if (response.IsSuccessStatusCode)
        {
            // Ownership of the response moves to the returned stream — a `using` here would dispose the
            // content the caller is about to read.
            return await ResponseWrapperStream.Create(response, cts.Token);
        }

        // Nothing takes the response over on the failure path, so this scope owns it.
        using (response)
        {
            throw await PlatformHttpException.Create(response, cts.Token);
        }
    }

    /// <inheritdoc />
    public async Task<Stream> GetBinaryDataStream(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataId,
        StorageAuthenticationMethod? authenticationMethod = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default
    )
    {
        ValidatorStorageReadCheck.NoticeRead(instanceGuid, $"{nameof(IDataClient)}.{nameof(GetBinaryDataStream)}");
        using var cts = cancellationToken.WithTimeout(timeout ?? _httpOperationTimeout);
        using Activity? activity = _telemetry?.StartGetBinaryDataActivity(instanceGuid, dataId);
        var instanceIdentifier = $"{instanceOwnerPartyId}/{instanceGuid}";
        var apiUrl = $"instances/{instanceIdentifier}/data/{dataId}";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        HttpResponseMessage response = await _client.GetStreamingAsync(token, apiUrl, cancellationToken: cts.Token);

        if (response.IsSuccessStatusCode)
        {
            // Ownership of the response moves to the returned stream — a `using` here would dispose the
            // content the caller is about to read.
            return await ResponseWrapperStream.Create(response, cts.Token);
        }

        // Nothing takes the response over on the failure path, so this scope owns it.
        using (response)
        {
            throw await PlatformHttpException.Create(response, cts.Token);
        }
    }

    /// <inheritdoc />
    [Obsolete("Use the overload with Instance parameter instead")]
    public async Task<object> GetFormData(
        Guid instanceGuid,
        Type type,
        string org,
        string app,
        int instanceOwnerPartyId,
        Guid dataId,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        ValidatorStorageReadCheck.NoticeRead(instanceGuid, $"{nameof(IDataClient)}.{nameof(GetFormData)}");
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartGetFormDataActivity(instanceGuid, instanceOwnerPartyId);
        string instanceIdentifier = $"{instanceOwnerPartyId}/{instanceGuid}";
        string apiUrl = $"instances/{instanceIdentifier}/data/{dataId}";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        var classRef = type.FullName;
        var appMetadata = _appMetadata.ApplicationMetadata;
        if (TypeAllowsJson(classRef, appMetadata))
        {
            throw new InvalidOperationException(
                $"The data type {classRef} is configured to use JSON serialization and must use GetFormData with dataElement argument instead"
            );
        }

        using HttpResponseMessage response = await _client.GetAsync(token, apiUrl, cancellationToken: cts.Token);
        if (response.IsSuccessStatusCode)
        {
            var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token);

            try
            {
                return _modelSerializationService.DeserializeXml(bytes, type);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Error deserializing form data");
                throw new ServiceException(HttpStatusCode.Conflict, "Error deserializing form data", e);
            }
        }

        throw await PlatformHttpException.Create(response, cts.Token);
    }

    /// <inheritdoc />
    public async Task<object> GetFormData(
        Instance instance,
        DataElement dataElement,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(dataElement);
        using var activity = _telemetry?.StartGetFormDataActivity(instance);

        var appMetadata = _appMetadata.ApplicationMetadata;
        var dataType =
            appMetadata.DataTypes.Find(d => d.Id == dataElement.DataType)
            ?? throw new InvalidOperationException(
                $"Data type {dataElement.DataType} not found in applicationmetadata.json"
            );

        InstanceIdentifier instanceIdentifier = new(instance);
        ValidatorStorageReadCheck.NoticeRead(
            instanceIdentifier.InstanceGuid,
            $"{nameof(IDataClient)}.{nameof(GetFormData)}"
        );
        var data = await ((IDataClientWithStorageMetadata)this).GetDataBytesWithExpectedBlobVersionId(
            instanceIdentifier.InstanceOwnerPartyId,
            instanceIdentifier.InstanceGuid,
            Guid.Parse(dataElement.Id),
            authenticationMethod,
            expectedBlobVersionId: null,
            cancellationToken
        );

        return _modelSerializationService.DeserializeFromStorage(data, dataType, dataElement);
    }

    /// <inheritdoc />
    public async Task<byte[]> GetDataBytes(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataId,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        ValidatorStorageReadCheck.NoticeRead(instanceGuid, $"{nameof(IDataClient)}.{nameof(GetDataBytes)}");
        return await ((IDataClientWithStorageMetadata)this).GetDataBytesWithExpectedBlobVersionId(
            instanceOwnerPartyId,
            instanceGuid,
            dataId,
            authenticationMethod,
            expectedBlobVersionId: null,
            cancellationToken
        );
    }

    /// <inheritdoc />
    async Task<byte[]> IDataClientWithStorageMetadata.GetDataBytesWithExpectedBlobVersionId(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataId,
        StorageAuthenticationMethod? authenticationMethod,
        string? expectedBlobVersionId,
        CancellationToken cancellationToken
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartGetBinaryDataActivity(instanceGuid, dataId);
        string instanceIdentifier = $"{instanceOwnerPartyId}/{instanceGuid}";
        string apiUrl = $"instances/{instanceIdentifier}/data/{dataId}";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

#pragma warning disable S7044 // URLs are constructed from platform configuration, not user input
        using HttpRequestMessage request = new(HttpMethod.Get, apiUrl);
#pragma warning restore S7044
        request.Headers.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        StoragePreconditionHeaders.Add(
            request.Headers,
            new StorageWritePreconditions(BlobVersionId: expectedBlobVersionId)
        );

        using HttpResponseMessage response = await _client.SendAsync(
            request,
            HttpCompletionOption.ResponseContentRead,
            cts.Token
        );

        if (response.IsSuccessStatusCode)
        {
            return await response.Content.ReadAsByteArrayAsync(cts.Token);
        }

        throw await PlatformHttpException.Create(response, cts.Token);
    }

    /// <inheritdoc />
    async Task<byte[]?> IDataClientWithStorageMetadata.GetBlobVersionBytes(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataId,
        string blobVersionId,
        StorageAuthenticationMethod? authenticationMethod,
        CancellationToken cancellationToken
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartGetBinaryDataActivity(instanceGuid, dataId);
        string apiUrl =
            $"instances/{instanceOwnerPartyId}/{instanceGuid}/data/{dataId}/versions/{Uri.EscapeDataString(blobVersionId)}";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

#pragma warning disable S7044 // URLs are constructed from platform configuration, not user input
        using HttpRequestMessage request = new(HttpMethod.Get, apiUrl);
#pragma warning restore S7044
        request.Headers.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        using HttpResponseMessage response = await _client.SendAsync(
            request,
            HttpCompletionOption.ResponseContentRead,
            cts.Token
        );

        if (response.IsSuccessStatusCode)
        {
            return await response.Content.ReadAsByteArrayAsync(cts.Token);
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        throw await PlatformHttpException.Create(response, cts.Token);
    }

    /// <inheritdoc />
    public async Task<List<AttachmentList>> GetBinaryDataList(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        ValidatorStorageReadCheck.NoticeRead(instanceGuid, $"{nameof(IDataClient)}.{nameof(GetBinaryDataList)}");
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartGetBinaryDataListActivity(instanceGuid, instanceOwnerPartyId);
        string instanceIdentifier = $"{instanceOwnerPartyId}/{instanceGuid}";
        string apiUrl = $"instances/{instanceIdentifier}/dataelements";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        DataElementList dataList;
        List<AttachmentList> attachmentList = [];

        using HttpResponseMessage response = await _client.GetAsync(token, apiUrl, cancellationToken: cts.Token);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            string instanceData = await response.Content.ReadAsStringAsync(cts.Token);
            dataList =
                JsonConvert.DeserializeObject<DataElementList>(instanceData)
                ?? throw new JsonException("Could not deserialize DataElementList");

            ExtractAttachments(dataList.DataElements, attachmentList);

            return attachmentList;
        }

        _logger.Log(LogLevel.Error, "Unable to fetch attachment list {StatusCode}", response.StatusCode);

        throw await PlatformHttpException.Create(response, cts.Token);
    }

    private static void ExtractAttachments(List<DataElement> dataList, List<AttachmentList> attachmentList)
    {
        List<Attachment>? attachments = null;
        IEnumerable<DataElement> attachmentTypes = dataList.GroupBy(m => m.DataType).Select(m => m.First());

        foreach (DataElement attachmentType in attachmentTypes)
        {
            attachments = new List<Attachment>();
            foreach (DataElement data in dataList)
            {
                if (data.DataType != "default" && data.DataType == attachmentType.DataType)
                {
                    attachments.Add(
                        new Attachment
                        {
                            Id = data.Id,
                            Name = data.Filename,
                            Size = data.Size,
                        }
                    );
                }
            }

            if (attachments.Count > 0)
            {
                attachmentList.Add(new AttachmentList { Type = attachmentType.DataType, Attachments = attachments });
            }
        }

        if (attachments != null && attachments.Count > 0)
        {
            attachmentList.Add(new AttachmentList { Type = "attachments", Attachments = attachments });
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteData(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataGuid,
        bool delay,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) =>
        (
            await ((IDataClientWithStorageMetadata)this).DeleteDataWithStorageMetadata(
                instanceOwnerPartyId,
                instanceGuid,
                dataGuid,
                delay,
                authenticationMethod,
                cancellationToken: cancellationToken
            )
        ).Deleted;

    /// <inheritdoc />
    async Task<DeleteDataWithStorageMetadata> IDataClientWithStorageMetadata.DeleteDataWithStorageMetadata(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataGuid,
        bool delay,
        StorageAuthenticationMethod? authenticationMethod,
        StorageWritePreconditions? preconditions,
        CancellationToken cancellationToken
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartDeleteDataActivity(instanceGuid, instanceOwnerPartyId);
        string instanceIdentifier = $"{instanceOwnerPartyId}/{instanceGuid}";
        string apiUrl = $"instances/{instanceIdentifier}/data/{dataGuid}?delay={delay}";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        using HttpResponseMessage response = await SendStorageRequest(
            HttpMethod.Delete,
            token,
            apiUrl,
            content: null,
            preconditions,
            cts.Token
        );

        if (response.IsSuccessStatusCode)
        {
            return new DeleteDataWithStorageMetadata(true, StorageResponseMetadata.ReadVersionMetadata(response));
        }

        _logger.LogError(
            $"Deleting data element {dataGuid} for instance {instanceIdentifier} failed with status code {response.StatusCode}"
        );
        throw await PlatformHttpException.Create(response, cts.Token);
    }

    async Task<InstanceMutationWithStorageMetadata> IInstanceMutationClient.CommitInstanceMutationWithStorageMetadata(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        StorageInstanceMutationRequest mutation,
        IReadOnlyDictionary<string, StorageInstanceMutationContent> contentParts,
        StorageAuthenticationMethod? authenticationMethod,
        StorageWritePreconditions? preconditions,
        CancellationToken cancellationToken
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        string apiUrl =
            $"{_platformSettings.ApiStorageEndpoint}instances/{instanceOwnerPartyId}/{instanceGuid}/mutations";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        using HttpContent content = CreateInstanceMutationContent(mutation, contentParts);
        HttpResponseMessage response = await SendStorageRequest(
            HttpMethod.Post,
            token,
            apiUrl,
            content,
            preconditions,
            cts.Token
        );

        if (response.IsSuccessStatusCode)
        {
            string responseBody = await response.Content.ReadAsStringAsync(cts.Token);
            StorageInstanceMutationResponse? mutationResponse =
                JsonConvert.DeserializeObject<StorageInstanceMutationResponse>(responseBody);
            if (mutationResponse?.Instance is not { } instance)
            {
                throw new JsonException("Could not deserialize instance mutation response from Storage");
            }

            return new InstanceMutationWithStorageMetadata(
                instance,
                StorageResponseMetadata.ReadVersionMetadata(response),
                mutationResponse.CreatedDataElementIds,
                mutationResponse.Replayed
            );
        }

        if (await StorageProcessStatusConflictException.TryCreate(response, cts.Token) is { } processStatusConflict)
        {
            throw processStatusConflict;
        }

        throw await PlatformHttpException.Create(response, cts.Token);
    }

    async Task<PreparedInstanceMutation> IInstanceMutationClient.PrepareInstanceMutation(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        StorageInstanceMutationPrepareRequest prepare,
        IReadOnlyDictionary<string, StorageInstanceMutationContent> contentParts,
        StorageAuthenticationMethod authenticationMethod,
        StorageWritePreconditions preconditions,
        CancellationToken cancellationToken
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod,
            cancellationToken: cts.Token
        );

        using HttpContent content = CreateInstanceMutationContent(prepare, contentParts);
        using HttpResponseMessage response = await SendStorageRequest(
            HttpMethod.Post,
            token,
            $"{GetInstanceMutationsUrl(instanceOwnerPartyId, instanceGuid)}/prepare",
            content,
            preconditions,
            cts.Token
        );

        if (response.IsSuccessStatusCode)
        {
            StorageInstanceMutationPrepareResponse? prepared =
                JsonConvert.DeserializeObject<StorageInstanceMutationPrepareResponse>(
                    await response.Content.ReadAsStringAsync(cts.Token)
                );
            if (prepared is not { Id: { } id, Instance: { } instance })
            {
                throw new JsonException("Could not deserialize the prepared instance mutation from Storage");
            }

            if (prepare.Sign is not null && prepared.SignDocument is null)
            {
                throw new JsonException("Storage prepared a sign without a sign document");
            }

            return new PreparedInstanceMutation(
                id,
                instance,
                prepared.CreatedDataElementIds ?? [],
                prepared.SignDocument
            );
        }

        if (await StorageProcessStatusConflictException.TryCreate(response, cts.Token) is { } processStatusConflict)
        {
            throw processStatusConflict;
        }

        throw await PlatformHttpException.Create(response, cts.Token);
    }

    async Task IInstanceMutationClient.DiscardPreparedInstanceMutation(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid preparedMutationId,
        CancellationToken cancellationToken
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            StorageAuthenticationMethod.ServiceOwner(),
            cancellationToken: cts.Token
        );

        using HttpResponseMessage response = await SendStorageRequest(
            HttpMethod.Delete,
            token,
            $"{GetInstanceMutationsUrl(instanceOwnerPartyId, instanceGuid)}/prepared/{preparedMutationId}",
            content: null,
            preconditions: null,
            cts.Token
        );

        // Storage answers 204 also for a prepared mutation that is already gone.
        if (!response.IsSuccessStatusCode)
        {
            throw await PlatformHttpException.Create(response, cts.Token);
        }
    }

    async Task<InstanceMutationWithStorageMetadata> IInstanceMutationClient.CommitPreparedInstanceMutation(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        StorageInstanceMutationCommitPreparedRequest commit,
        StorageWritePreconditions preconditions,
        CancellationToken cancellationToken
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            StorageAuthenticationMethod.ServiceOwner(),
            cancellationToken: cts.Token
        );

        using HttpContent content = CreateInstanceMutationContent(commit, StorageInstanceMutationContent.None);
        using HttpResponseMessage response = await SendStorageRequest(
            HttpMethod.Post,
            token,
            GetInstanceMutationsUrl(instanceOwnerPartyId, instanceGuid),
            content,
            preconditions,
            cts.Token
        );

        // A Storage without prepared mutations ignores commitPrepared and commits nothing, answering 204 or 400, so
        // only a 200 has committed.
        if (response.StatusCode == HttpStatusCode.OK)
        {
            StorageInstanceMutationResponse? mutationResponse =
                JsonConvert.DeserializeObject<StorageInstanceMutationResponse>(
                    await response.Content.ReadAsStringAsync(cts.Token)
                );
            if (mutationResponse?.Instance is not { } instance)
            {
                throw new JsonException("Could not deserialize instance mutation response from Storage");
            }

            return new InstanceMutationWithStorageMetadata(
                instance,
                StorageResponseMetadata.ReadVersionMetadata(response),
                mutationResponse.CreatedDataElementIds,
                mutationResponse.Replayed
            );
        }

        if (await StorageProcessStatusConflictException.TryCreate(response, cts.Token) is { } processStatusConflict)
        {
            throw processStatusConflict;
        }

        if (await StoragePreparedMutationGoneException.TryCreate(response, cts.Token) is { } gone)
        {
            throw gone;
        }

        throw await PlatformHttpException.Create(response, cts.Token);
    }

    private string GetInstanceMutationsUrl(int instanceOwnerPartyId, Guid instanceGuid) =>
        $"{_platformSettings.ApiStorageEndpoint}instances/{instanceOwnerPartyId}/{instanceGuid}/mutations";

    private static HttpContent CreateInstanceMutationContent(
        IStorageInstanceMutationBody mutation,
        IReadOnlyDictionary<string, StorageInstanceMutationContent> contentParts
    )
    {
        string mutationJson = JsonConvert.SerializeObject(mutation);
        if (contentParts.Count == 0)
        {
            return new StringContent(mutationJson, Encoding.UTF8, "application/json");
        }

        var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(mutationJson, Encoding.UTF8, "application/json"), "mutation");

        foreach (var (partName, contentPart) in contentParts)
        {
            var content = new ByteArrayContent(contentPart.Bytes.ToArray());
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentPart.ContentType);

            if (contentPart.Filename is { Length: > 0 } filename)
            {
                multipart.Add(content, partName, filename);
            }
            else
            {
                multipart.Add(content, partName);
            }
        }

        return multipart;
    }

    /// <inheritdoc />
    [Obsolete("The overload that takes a HttpRequest is deprecated, use the overload that takes a Stream instead")]
    public async Task<DataElement> InsertBinaryData(
        string org,
        string app,
        int instanceOwnerPartyId,
        Guid instanceGuid,
        string dataType,
        HttpRequest request,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartInsertBinaryDataActivity(instanceGuid, instanceOwnerPartyId);
        string instanceIdentifier = $"{instanceOwnerPartyId}/{instanceGuid}";
        string apiUrl =
            $"{_platformSettings.ApiStorageEndpoint}instances/{instanceIdentifier}/data?dataType={dataType}";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        StreamContent content = request.CreateContentStream();
        using HttpResponseMessage response = await _client.PostAsync(
            token,
            apiUrl,
            content,
            cancellationToken: cts.Token
        );

        if (response.IsSuccessStatusCode)
        {
            string instancedata = await response.Content.ReadAsStringAsync(cts.Token);
            // ! TODO: this null-forgiving operator should be fixed/removed for the next major release
            DataElement dataElement = JsonConvert.DeserializeObject<DataElement>(instancedata)!;

            return dataElement;
        }

        _logger.LogError(
            $"Storing attachment for instance {instanceGuid} failed with status code {response.StatusCode}"
        );
        throw await PlatformHttpException.Create(response, cts.Token);
    }

    /// <inheritdoc />
    public async Task<DataElement> InsertBinaryData(
        string instanceId,
        string dataType,
        string contentType,
        string? filename,
        Stream stream,
        string? generatedFromTask = null,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) =>
        (
            await ((IDataClientWithStorageMetadata)this).InsertBinaryDataWithStorageMetadata(
                instanceId,
                dataType,
                contentType,
                filename,
                stream,
                generatedFromTask,
                authenticationMethod,
                cancellationToken: cancellationToken
            )
        ).DataElement;

    /// <inheritdoc />
    async Task<DataElementWithStorageMetadata> IDataClientWithStorageMetadata.InsertBinaryDataWithStorageMetadata(
        string instanceId,
        string dataType,
        string contentType,
        string? filename,
        Stream stream,
        string? generatedFromTask,
        StorageAuthenticationMethod? authenticationMethod,
        StorageWritePreconditions? preconditions,
        CancellationToken cancellationToken
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartInsertBinaryDataActivity(instanceId);
        string apiUrl = $"{_platformSettings.ApiStorageEndpoint}instances/{instanceId}/data?dataType={dataType}";
        if (!string.IsNullOrEmpty(generatedFromTask))
        {
            apiUrl += $"&generatedFromTask={generatedFromTask}";
        }

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        StreamContent content = new(stream);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        if (!string.IsNullOrEmpty(filename))
        {
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue(DispositionTypeNames.Attachment)
            {
                FileName = filename,
                FileNameStar = filename,
            };
        }

        using HttpResponseMessage response = await SendStorageRequest(
            HttpMethod.Post,
            token,
            apiUrl,
            content,
            preconditions,
            cts.Token
        );

        if (response.IsSuccessStatusCode)
        {
            string dataElementString = await response.Content.ReadAsStringAsync(cts.Token);

            var dataElement = JsonConvert.DeserializeObject<DataElement>(dataElementString);
            if (dataElement is not null)
                return new DataElementWithStorageMetadata(
                    dataElement,
                    StorageResponseMetadata.ReadVersionMetadata(response)
                );
        }

        _logger.LogError(
            "Storing attachment for instance {InstanceId} failed with status code {StatusCode} - content {Content}",
            instanceId,
            response.StatusCode,
            await response.Content.ReadAsStringAsync(cts.Token)
        );
        throw await PlatformHttpException.Create(response, cts.Token);
    }

    /// <inheritdoc />
    public async Task<DataElement> UpdateBinaryData(
        InstanceIdentifier instanceIdentifier,
        string? contentType,
        string? filename,
        Guid dataGuid,
        Stream stream,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) =>
        (
            await ((IDataClientWithStorageMetadata)this).UpdateBinaryDataWithStorageMetadata(
                instanceIdentifier,
                contentType,
                filename,
                dataGuid,
                stream,
                authenticationMethod,
                cancellationToken: cancellationToken
            )
        ).DataElement;

    /// <inheritdoc />
    async Task<DataElementWithStorageMetadata> IDataClientWithStorageMetadata.UpdateBinaryDataWithStorageMetadata(
        InstanceIdentifier instanceIdentifier,
        string? contentType,
        string? filename,
        Guid dataGuid,
        Stream stream,
        StorageAuthenticationMethod? authenticationMethod,
        StorageWritePreconditions? preconditions,
        CancellationToken cancellationToken
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartUpdateBinaryDataActivity(instanceIdentifier.GetInstanceId());
        string apiUrl = $"{_platformSettings.ApiStorageEndpoint}instances/{instanceIdentifier}/data/{dataGuid}";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        StreamContent content = new(stream);
        ArgumentNullException.ThrowIfNull(contentType);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        if (!string.IsNullOrEmpty(filename))
        {
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue(DispositionTypeNames.Attachment)
            {
                FileName = filename,
                FileNameStar = filename,
            };
        }

        using HttpResponseMessage response = await SendStorageRequest(
            HttpMethod.Put,
            token,
            apiUrl,
            content,
            preconditions,
            cts.Token
        );
        _logger.LogInformation("Update binary data result: {ResultCode}", response.StatusCode);
        if (response.IsSuccessStatusCode)
        {
            string instancedata = await response.Content.ReadAsStringAsync(cts.Token);
            // ! TODO: this null-forgiving operator should be fixed/removed for the next major release
            DataElement dataElement = JsonConvert.DeserializeObject<DataElement>(instancedata)!;

            return new DataElementWithStorageMetadata(
                dataElement,
                StorageResponseMetadata.ReadVersionMetadata(response)
            );
        }
        throw await PlatformHttpException.Create(response, cts.Token);
    }

    /// <inheritdoc />
    public async Task<DataElement> Update(
        Instance instance,
        DataElement dataElement,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) =>
        (
            await ((IDataClientWithStorageMetadata)this).UpdateDataElementWithStorageMetadata(
                instance,
                dataElement,
                authenticationMethod,
                cancellationToken: cancellationToken
            )
        ).DataElement;

    /// <inheritdoc />
    async Task<DataElementWithStorageMetadata> IDataClientWithStorageMetadata.UpdateDataElementWithStorageMetadata(
        Instance instance,
        DataElement dataElement,
        StorageAuthenticationMethod? authenticationMethod,
        StorageWritePreconditions? preconditions,
        CancellationToken cancellationToken
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartUpdateDataActivity(instance);
        string apiUrl = $"{_platformSettings.ApiStorageEndpoint}instances/{instance.Id}/dataelements/{dataElement.Id}";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        StringContent jsonString = new(JsonConvert.SerializeObject(dataElement), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await SendStorageRequest(
            HttpMethod.Put,
            token,
            apiUrl,
            jsonString,
            preconditions,
            cts.Token
        );

        if (response.IsSuccessStatusCode)
        {
            // ! TODO: this null-forgiving operator should be fixed/removed for the next major release
            DataElement result = JsonConvert.DeserializeObject<DataElement>(
                await response.Content.ReadAsStringAsync(cts.Token)
            )!;

            return new DataElementWithStorageMetadata(result, StorageResponseMetadata.ReadVersionMetadata(response));
        }

        throw await PlatformHttpException.Create(response, cts.Token);
    }

    /// <inheritdoc />
    public async Task<DataElement> LockDataElement(
        InstanceIdentifier instanceIdentifier,
        Guid dataGuid,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartLockDataElementActivity(instanceIdentifier.GetInstanceId(), dataGuid);
        string apiUrl = $"{_platformSettings.ApiStorageEndpoint}instances/{instanceIdentifier}/data/{dataGuid}/lock";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        _logger.LogDebug(
            "Locking data element {DataGuid} for instance {InstanceIdentifier} URL: {Url}",
            dataGuid,
            instanceIdentifier,
            apiUrl
        );
        using HttpResponseMessage response = await _client.PutAsync(
            token,
            apiUrl,
            content: null,
            platformAccessToken: null,
            cts.Token
        );
        if (response.IsSuccessStatusCode)
        {
            // ! TODO: this null-forgiving operator should be fixed/removed for the next major release
            DataElement result = JsonConvert.DeserializeObject<DataElement>(
                await response.Content.ReadAsStringAsync(cts.Token)
            )!;
            return result;
        }
        _logger.LogError(
            "Locking data element {DataGuid} for instance {InstanceIdentifier} failed with status code {StatusCode}",
            dataGuid,
            instanceIdentifier,
            response.StatusCode
        );
        throw await PlatformHttpException.Create(response, cts.Token);
    }

    /// <inheritdoc />
    public async Task<DataElement> UnlockDataElement(
        InstanceIdentifier instanceIdentifier,
        Guid dataGuid,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var cts = cancellationToken.WithTimeout(_httpOperationTimeout);
        using var activity = _telemetry?.StartUnlockDataElementActivity(instanceIdentifier.GetInstanceId(), dataGuid);
        string apiUrl = $"{_platformSettings.ApiStorageEndpoint}instances/{instanceIdentifier}/data/{dataGuid}/lock";

        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken: cts.Token
        );

        _logger.LogDebug(
            "Unlocking data element {DataGuid} for instance {InstanceIdentifier} URL: {Url}",
            dataGuid,
            instanceIdentifier,
            apiUrl
        );
        using HttpResponseMessage response = await _client.DeleteAsync(token, apiUrl, cancellationToken: cts.Token);
        if (response.IsSuccessStatusCode)
        {
            // ! TODO: this null-forgiving operator should be fixed/removed for the next major release
            DataElement result = JsonConvert.DeserializeObject<DataElement>(
                await response.Content.ReadAsStringAsync(cts.Token)
            )!;
            return result;
        }
        _logger.LogError(
            "Unlocking data element {DataGuid} for instance {InstanceIdentifier} failed with status code {StatusCode}",
            dataGuid,
            instanceIdentifier,
            response.StatusCode
        );
        throw await PlatformHttpException.Create(response, cts.Token);
    }

    private async Task<HttpResponseMessage> SendStorageRequest(
        HttpMethod method,
        JwtToken token,
        string apiUrl,
        HttpContent? content,
        StorageWritePreconditions? preconditions,
        CancellationToken cancellationToken
    )
    {
#pragma warning disable S7044 // URLs are constructed from platform configuration, not user input
        using HttpRequestMessage request = new(method, apiUrl) { Content = content };
#pragma warning restore S7044
        request.Headers.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        StoragePreconditionHeaders.Add(request.Headers, preconditions);

        return await _client.SendAsync(request, cancellationToken);
    }

    private static bool TypeAllowsJson(string? classRef, ApplicationMetadata appMetadata)
    {
        return appMetadata.DataTypes.Where(dt => dt?.AppLogic?.ClassRef == classRef).Any(TypeAllowsJson);
    }

    internal static bool TypeAllowsJson(DataType? dataType)
    {
        if (dataType?.AllowedContentTypes is null)
            return false;
        return !dataType.AllowedContentTypes.TrueForAll(cancellationToken =>
            !cancellationToken.Equals("application/json", StringComparison.OrdinalIgnoreCase)
        );
    }
}
