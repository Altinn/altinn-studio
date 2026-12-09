using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Options;
using KeyValueEntry = Altinn.Platform.Storage.Interface.Models.KeyValueEntry;

namespace Altinn.App.Core.Internal.Data;

internal enum WorkflowAggregateSaveOutcome
{
    Saved,
    NothingToSave,
}

/// <summary>
/// Class that caches form data to avoid multiple calls to the data service for a single validation
///
/// Do not add this to the DI container, as it should only be created explicitly because of data leak potential.
/// </summary>
internal sealed class InstanceDataUnitOfWork : IInstanceDataMutator
{
    /// <inheritdoc />
    public IReadOnlyDictionary<DataType, StorageAuthenticationMethod> AuthenticationMethodOverrides
    {
        get => _authenticationMethodOverrides.ToImmutableDictionary(DataTypeComparer.Instance);
    }

    // DataClient needs a few arguments to fetch data
    private readonly Guid _instanceGuid;
    private readonly int _instanceOwnerPartyId;

    // Services from DI
    private readonly IDataClientWithStorageMetadata _dataClient;
    private readonly IInstanceMutationClient _mutationClient;
    private readonly IInstanceClientWithStorageMetadata _instanceClient;
    private readonly Instance _instance;
    private readonly IReadOnlyCollection<DataType> _dataTypes;
    private readonly string? _taskId;
    private readonly string? _language;
    private readonly ApplicationMetadata _appMetadata;
    private readonly ModelSerializationService _modelSerializationService;

    private readonly IAppResources _appResources;
    private readonly IOptions<FrontEndSettings> _frontEndSettings;
    private readonly ITranslationService _translationService;
    private readonly Telemetry? _telemetry;

    // Cache for the most up-to-date form data (can be mutated, or replaced with IFormDataWrapper.ReplaceBackingData)
    private readonly DataElementCache<IFormDataWrapper> _formDataCache = new();

    // Cache for the binary content of the file as currently in storage before changes in this unit of work.
    private readonly DataElementCache<ReadOnlyMemory<byte>> _binaryCache = new();

    // True for the unit of work of a workflow callback. A binary element is then read by the blob version this unit of
    // work lists for it, which Storage serves to the service owner also after it has deleted or replaced the element.
    private readonly bool _readsCapturedBlobVersions;

    // Data elements to delete (eg RemoveDataElement(dataElementId)), but not yet deleted from instance or storage
    private readonly ConcurrentBag<DataElementChange> _changesForDeletion = [];

    // Data elements staged for creation. Staged identifiers are internal and replaced after Storage commit.
    private readonly ConcurrentBag<DataElementChange> _changesForCreation = [];

    // Existing binary data elements with updated content that is not yet saved to storage.
    private readonly ConcurrentDictionary<DataElementIdentifier, BinaryDataChange> _changesForBinaryUpdate = [];

    // Previous binary state retained for the unit-of-work lifetime, independently of pending mutation state.
    private readonly ConcurrentDictionary<DataElementIdentifier, PreviousBinaryState> _previousBinaryUpdates = [];

    private ProcessStateChange? _stagedProcessStateChange;
    private bool _stagedProcessingRelease;
    private bool _stagedInstanceDeletion;
    private bool _stagedCompleteConfirmation;
    private readonly Dictionary<string, string?> _stagedInstanceDataValues = new(StringComparer.Ordinal);

    // In a view of a prepared transition, the content the prepared mutation writes, by data element.
    private readonly Dictionary<Guid, ReadOnlyMemory<byte>> _committedBinaryData = [];

    // The instance as Storage last returned it. A save sends the data values and presentation texts the app has
    // changed on Instance since then.
    private byte[] _instanceSnapshot;

    private readonly ConcurrentDictionary<DataType, StorageAuthenticationMethod> _authenticationMethodOverrides = new(
        DataTypeComparer.Instance
    );
    private static readonly StorageAuthenticationMethod _defaultAuthenticationMethod =
        StorageAuthenticationMethod.CurrentUser();

    public InstanceDataUnitOfWork(
        Instance instance,
        StorageVersionMetadata storageVersionMetadata,
        IDataClientWithStorageMetadata dataClient,
        IInstanceMutationClient mutationClient,
        IInstanceClientWithStorageMetadata instanceClient,
        ApplicationMetadata appMetadata,
        ITranslationService translationService,
        ModelSerializationService modelSerializationService,
        IAppResources appResources,
        IOptions<FrontEndSettings> frontEndSettings,
        string? taskId,
        string? language,
        Telemetry? telemetry = null,
        bool readsCapturedBlobVersions = false
    )
    {
        if (instance.Id is not null)
        {
            var splitId = instance.Id.Split("/");
            _instanceOwnerPartyId = int.Parse(splitId[0], CultureInfo.InvariantCulture);
            _instanceGuid = Guid.Parse(splitId[1]);
        }

        RemoveDeletedDataElements(instance);
        _instance = instance;
        _instanceSnapshot = JsonSerializer.SerializeToUtf8Bytes(instance);
        _storageVersions = storageVersionMetadata;
        _dataTypes = appMetadata.DataTypes;
        _dataClient = dataClient;
        _mutationClient = mutationClient;
        _appMetadata = appMetadata;
        _translationService = translationService;
        _modelSerializationService = modelSerializationService;
        _taskId = taskId;
        _language = language;
        _frontEndSettings = frontEndSettings;
        _appResources = appResources;
        _instanceClient = instanceClient;
        _telemetry = telemetry;
        _readsCapturedBlobVersions = readsCapturedBlobVersions;
    }

    public Instance Instance => _instance;

    public IReadOnlyCollection<DataType> DataTypes => _dataTypes;

    public string? TaskId => _taskId;

    public string? Language => _language;

    private StorageVersionMetadata _storageVersions = StorageVersionMetadata.Empty;

    internal StorageVersionMetadata StorageVersions => _storageVersions;

    /// <inheritdoc />
    public void OverrideAuthenticationMethod(DataType dataType, StorageAuthenticationMethod method)
    {
        _authenticationMethodOverrides[dataType] = method;
    }

    /// <inheritdoc />
    public async Task<object> GetFormData(DataElementIdentifier dataElementIdentifier)
    {
        return (await GetFormDataWrapper(dataElementIdentifier)).BackingData<object>();
    }

    /// <inheritdoc />
    public async Task<IFormDataWrapper> GetFormDataWrapper(DataElementIdentifier dataElementIdentifier)
    {
        // A data element staged for creation is served from its change, so what data processors write to it is
        // what gets saved
        if (GetFormDataChangeForCreation(dataElementIdentifier) is { } formDataChange)
        {
            return formDataChange.CurrentFormDataWrapper;
        }

        return await _formDataCache.GetOrCreate(
            dataElementIdentifier,
            async () =>
            {
                var dataType = this.GetDataType(dataElementIdentifier);
                if (dataType.AppLogic?.ClassRef is null)
                {
                    throw new InvalidOperationException(
                        $"Data element {dataElementIdentifier.Id} is of data type {dataType.Id} which doesn't have app logic in application metadata and cant be used as form data"
                    );
                }
                var binaryData = await GetBinaryData(dataElementIdentifier);
                var dataElement = GetDataElement(dataElementIdentifier);

                return FormDataWrapperFactory.Create(
                    _modelSerializationService.DeserializeFromStorage(binaryData.Span, dataType, dataElement),
                    dataType,
                    dataElement
                );
            }
        );
    }

    /// <inheritdoc />
    public IInstanceDataAccessor GetCleanAccessor(RowRemovalOption rowRemovalOption = RowRemovalOption.SetToNull)
    {
        return new CleanInstanceDataAccessor(
            this,
            _appResources,
            _translationService,
            _frontEndSettings.Value,
            rowRemovalOption,
            _telemetry
        );
    }

    // Non thread safe cache, because the previous data is always the same.
    private PreviousDataAccessor? _previousDataAccessorCache;

    /// <inheritdoc />
    /// <remarks>
    /// For an updated binary data element, previous bytes are available only when the element was read before its
    /// first update. Unchanged elements retain lazy persisted reads.
    /// </remarks>
    public IInstanceDataAccessor GetPreviousDataAccessor()
    {
        if (_previousDataAccessorCache is not null)
        {
            return _previousDataAccessorCache;
        }

        _previousDataAccessorCache = new PreviousDataAccessor(
            this,
            _appResources,
            _translationService,
            _modelSerializationService,
            _frontEndSettings.Value,
            _telemetry
        );
        return _previousDataAccessorCache;
    }

    private LayoutEvaluatorState? _layoutEvaluatorStateCache;

    public LayoutEvaluatorState GetLayoutEvaluatorState()
    {
        if (_layoutEvaluatorStateCache is not null)
        {
            return _layoutEvaluatorStateCache;
        }

        // Could use a double lock here, but a deadlock is more problematic than creating the state twice
        var layouts = TaskId is null ? null : _appResources.GetLayoutModelForFolder(TaskId);

        _layoutEvaluatorStateCache = new LayoutEvaluatorState(
            this,
            layouts,
            _translationService,
            _frontEndSettings.Value,
            gatewayAction: null,
            Language
        );
        return _layoutEvaluatorStateCache;
    }

    /// <inheritdoc />
    public async Task<ReadOnlyMemory<byte>> GetBinaryData(DataElementIdentifier dataElementIdentifier)
    {
        if (GetChangeForCreation(dataElementIdentifier) is { } creationChange)
        {
            switch (creationChange)
            {
                case FormDataChange formDataChange:
                    // Serialized now, as data processors may have changed the form data since it was staged
                    var (serialized, _) = _modelSerializationService.SerializeToStorage(
                        formDataChange.CurrentFormDataWrapper.BackingData<object>(),
                        formDataChange.DataType,
                        null
                    );
                    return serialized;
                case BinaryDataChange binaryDataChange:
                    return binaryDataChange.CurrentBinaryData;
                default:
                    throw new UnreachableException("Created change must be a form or binary data change");
            }
        }

        // Verify that the data element exists on the instance
        GetDataElement(dataElementIdentifier);

        if (_changesForBinaryUpdate.TryGetValue(dataElementIdentifier, out var updatedBinary))
        {
            return updatedBinary.CurrentBinaryData;
        }

        return await GetPersistedBinaryData(dataElementIdentifier);
    }

    /// <inheritdoc />
    public DataElement GetDataElement(DataElementIdentifier dataElementIdentifier)
    {
        // A data element staged for creation has a staged DataElement until the change is saved
        if (GetChangeForCreation(dataElementIdentifier)?.DataElement is { } stagedDataElement)
        {
            return stagedDataElement;
        }

        if (_instanceOwnerPartyId == 0 || _instanceGuid == Guid.Empty)
        {
            throw new InvalidOperationException("Cannot access instance data before it has been created");
        }

        return Instance.Data.Find(d => d.Id == dataElementIdentifier.Id)
            ?? throw new InvalidOperationException(
                $"Data element of id {dataElementIdentifier.Id} not found on instance with id {Instance.Id}"
            );
    }

    /// <inheritdoc />
    public FormDataChange AddFormDataElement(string dataTypeId, object model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var dataType = GetDataTypeByString(dataTypeId);
        if (dataType.AppLogic?.ClassRef is not { } classRef)
        {
            throw new InvalidOperationException(
                $"Data type {dataTypeId} does not have a class reference in app metadata"
            );
        }

        var modelType = model.GetType();
        if (modelType.FullName != classRef)
        {
            throw new InvalidOperationException(
                $"Tried to save {modelType.FullName} as {dataTypeId}, but applicationmetadata.json specifies {classRef}"
            );
        }

        ObjectUtils.InitializeAltinnRowId(model);
        var (bytes, contentType) = _modelSerializationService.SerializeToStorage(model, dataType, null);

        FormDataChange change = new FormDataChange(
            type: ChangeType.Created,
            dataElement: CreateStagedDataElement(dataType, contentType),
            dataType: dataType,
            contentType: contentType,
            currentFormDataWrapper: FormDataWrapperFactory.Create(model, dataType, null),
            previousFormDataWrapper: FormDataWrapperFactory.Create(
                _modelSerializationService.GetEmpty(dataType),
                dataType,
                null
            ),
            currentBinaryData: bytes,
            previousBinaryData: default // empty memory reference
        );
        _changesForCreation.Add(change);
        return change;
    }

    /// <inheritdoc />
    public BinaryDataChange AddBinaryDataElement(
        string dataTypeId,
        string contentType,
        string? filename,
        ReadOnlyMemory<byte> bytes,
        string? generatedFromTask = null,
        List<KeyValueEntry>? metadata = null
    )
    {
        var dataType = GetDataTypeByString(dataTypeId);
        if (dataType.AppLogic?.ClassRef is not null)
        {
            throw new InvalidOperationException(
                $"Data type {dataTypeId} has a AppLogic.ClassRef in app metadata, and is not a binary data element"
            );
        }

        ValidateBinaryData(dataType, contentType, bytes);

        BinaryDataChange change = new BinaryDataChange(
            type: ChangeType.Created,
            dataElement: CreateStagedDataElement(dataType, contentType, filename),
            dataType: dataType,
            fileName: filename,
            contentType: contentType,
            currentBinaryData: bytes,
            generatedFromTask: generatedFromTask,
            metadata: metadata
        );
        _changesForCreation.Add(change);
        return change;
    }

    /// <inheritdoc />
    public BinaryDataChange UpdateBinaryDataElement(
        DataElementIdentifier dataElementIdentifier,
        string contentType,
        ReadOnlyMemory<byte> bytes
    )
    {
        var dataElement = GetDataElement(dataElementIdentifier);
        var dataType = this.GetDataType(dataElementIdentifier);
        if (dataType.AppLogic?.ClassRef is not null)
        {
            throw new InvalidOperationException(
                $"Data element {dataElementIdentifier.Id} of type {dataType.Id} is not a binary data element"
            );
        }
        if (_changesForDeletion.Any(c => c.DataElementIdentifier == dataElementIdentifier))
        {
            throw new InvalidOperationException(
                $"Data element with id {dataElementIdentifier.Id} is marked for deletion and cannot be updated"
            );
        }
        if (dataElement.ContentType != contentType)
        {
            throw new InvalidOperationException(
                $"Data element {dataElementIdentifier.Id} has Content-Type '{dataElement.ContentType}' and cannot be updated with '{contentType}'"
            );
        }

        ValidateBinaryData(dataType, contentType, bytes);

        PreviousBinaryState previousState = _previousBinaryUpdates.GetOrAdd(
            dataElementIdentifier,
            identifier =>
                _binaryCache.TryGetCachedValue(identifier, out var cachedBinaryData)
                    ? new PreviousBinaryState(IsAvailable: true, Data: cachedBinaryData)
                    : new PreviousBinaryState(IsAvailable: false, Data: default)
        );
        ReadOnlyMemory<byte>? previousBinaryData = null;
        if (previousState.IsAvailable)
        {
            previousBinaryData = previousState.Data;
        }

        BinaryDataChange change = new BinaryDataChange(
            type: ChangeType.Updated,
            dataElement: dataElement,
            dataType: dataType,
            fileName: dataElement.Filename,
            contentType: contentType,
            currentBinaryData: bytes,
            previousBinaryData: previousBinaryData
        );
        _changesForBinaryUpdate[dataElementIdentifier] = change;
        return change;
    }

    /// <inheritdoc />
    public void RemoveDataElement(DataElementIdentifier dataElementIdentifier)
    {
        var dataElement = GetDataElement(dataElementIdentifier);
        var dataType = this.GetDataType(dataElement.DataType);

        if (_changesForDeletion.Any(c => c.DataElementIdentifier == dataElementIdentifier))
        {
            throw new InvalidOperationException(
                $"Data element with id {dataElementIdentifier.Id} is already marked for deletion"
            );
        }
        if (dataType.AppLogic?.ClassRef is null)
        {
            _changesForBinaryUpdate.TryRemove(dataElementIdentifier, out _);
            _changesForDeletion.Add(
                new BinaryDataChange(
                    type: ChangeType.Deleted,
                    dataElement: dataElement,
                    dataType: dataType,
                    fileName: dataElement.Filename,
                    contentType: dataElement.ContentType,
                    currentBinaryData: ReadOnlyMemory<byte>.Empty
                )
            );
        }
        else
        {
            _changesForDeletion.Add(
                new FormDataChange(
                    type: ChangeType.Deleted,
                    dataElement: dataElement,
                    dataType: dataType,
                    contentType: dataElement.ContentType,
                    currentFormDataWrapper: _formDataCache.TryGetCachedValue(dataElementIdentifier, out var cfd)
                        ? cfd
                        : FormDataWrapperFactory.Create(
                            _modelSerializationService.GetEmpty(dataType),
                            dataType,
                            dataElement
                        ),
                    previousFormDataWrapper: FormDataWrapperFactory.Create(
                        _modelSerializationService.GetEmpty(dataType),
                        dataType,
                        dataElement
                    ),
                    currentBinaryData: ReadOnlyMemory<byte>.Empty,
                    previousBinaryData: _binaryCache.TryGetCachedValue(dataElementIdentifier, out var value)
                        ? value
                        : null
                )
            );
        }
    }

    private DataElementChange? GetChangeForCreation(DataElementIdentifier dataElementIdentifier) =>
        _changesForCreation.FirstOrDefault(change => change.DataElementIdentifier == dataElementIdentifier);

    IEnumerable<DataElement> IInstanceDataMutator.GetDataElementsStagedForCreation() =>
        _changesForCreation.Select(change => change.DataElement).OfType<DataElement>();

    private FormDataChange? GetFormDataChangeForCreation(DataElementIdentifier dataElementIdentifier) =>
        GetChangeForCreation(dataElementIdentifier) as FormDataChange;

    private DataElement CreateStagedDataElement(DataType dataType, string contentType, string? filename = null) =>
        new()
        {
            Id = Guid.NewGuid().ToString(),
            InstanceGuid = _instanceGuid == Guid.Empty ? null : _instanceGuid.ToString(),
            DataType = dataType.Id,
            ContentType = contentType,
            Filename = filename,
        };

    /// <summary>
    /// Preload form data into the cache so that it doesn't need to be fetched from Storage.
    /// </summary>
    internal void PreloadFormData(DataElementIdentifier id, IFormDataWrapper wrapper)
    {
        _formDataCache.Set(id, wrapper);
    }

    /// <summary>
    /// Preload binary data into the cache so that it doesn't need to be fetched from Storage.
    /// </summary>
    internal void PreloadBinaryData(DataElementIdentifier id, ReadOnlyMemory<byte> data)
    {
        _binaryCache.Set(id, data);
    }

    internal void UpdateProcessState(ProcessStateChange processStateChange)
    {
        ArgumentNullException.ThrowIfNull(processStateChange);
        if (processStateChange.NewProcessState is null)
        {
            throw new InvalidOperationException("Cannot stage a process state change without a new process state.");
        }

        _stagedProcessStateChange = processStateChange;
    }

    /// <summary>
    /// Stages release to idle; workflow-owned saves always require processing ownership.
    /// </summary>
    internal void ReleaseProcessingStatus()
    {
        if (_instance.Process is null)
        {
            throw new InvalidOperationException(
                "Cannot release the processing status before the process state is initialized."
            );
        }

        _stagedProcessingRelease = true;
    }

    internal void HardDeleteInstance()
    {
        _stagedInstanceDeletion = true;
    }

    /// <summary>
    /// Stages a complete confirmation for the service owner. Storage records it for the calling
    /// organization, which for an app is the instance's own org, so a confirmation this instance
    /// already carries is not requested again: the mutation would bump the instance version for a
    /// write that changes nothing, and every fence held elsewhere with it. A confirmation added after
    /// this snapshot was captured is still requested, and Storage keeps that from duplicating.
    /// </summary>
    internal void AddCompleteConfirmation()
    {
        if (
            _instance.CompleteConfirmations?.Exists(confirmation => confirmation.StakeholderId == _instance.Org) is true
        )
        {
            return;
        }

        _stagedCompleteConfirmation = true;
    }

    internal void UpdateInstanceDataValue(string key, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _stagedInstanceDataValues[key] = value;
    }

    internal IReadOnlyDictionary<string, string?> StagedInstanceDataValues => _stagedInstanceDataValues;

    internal bool StagedCompleteConfirmation => _stagedCompleteConfirmation;

    /// <summary>
    /// Captures all form data from the cache for state transport.
    /// Iterates Instance.Data, finds form data elements (via DataTypes where AppLogic.ClassRef is set),
    /// ensures each is loaded, and serializes to JSON.
    /// </summary>
    internal async Task<List<(string Id, string DataType, System.Text.Json.JsonElement Data)>> CaptureFormData(
        ModelSerializationService modelSerializationService
    )
    {
        var result = new List<(string Id, string DataType, System.Text.Json.JsonElement Data)>();

        foreach (var dataElement in Instance.Data)
        {
            var dataType = DataTypes.FirstOrDefault(dt => dt.Id == dataElement.DataType);
            if (dataType?.AppLogic?.ClassRef is null)
                continue;

            DataElementIdentifier identifier = dataElement;
            var wrapper = await GetFormDataWrapper(identifier);
            var jsonBytes = modelSerializationService.SerializeToJson(wrapper.BackingData<object>());
            var jsonElement = System.Text.Json.JsonDocument.Parse(jsonBytes).RootElement.Clone();
            result.Add((dataElement.Id, dataElement.DataType, jsonElement));
        }

        return result;
    }

    private readonly List<ValidationIssue> _abandonIssues = [];

    internal IReadOnlyList<ValidationIssue> AbandonIssues
    {
        get { return _abandonIssues.AsReadOnly(); }
    }

    public bool HasAbandonIssues
    {
        get { return _abandonIssues.Count > 0; }
    }

    public void AbandonAllChanges(IEnumerable<ValidationIssue> validationIssues)
    {
        _abandonIssues.AddRange(validationIssues);
        if (_abandonIssues.Count == 0)
        {
            throw new InvalidOperationException("AbandonAllChanges called without any validation issues");
        }
    }

    public DataElementChanges GetDataElementChanges(bool initializeAltinnRowId)
    {
        if (HasAbandonIssues)
        {
            throw new InvalidOperationException("AbandonAllChanges has been called, and no changes should be saved");
        }
        var changes = new List<DataElementChange>();

        // Add form data where the CurrentFormData serializes to a different binary than the PreviousBinaryData
        foreach (var dataElement in Instance.Data)
        {
            DataElementIdentifier dataElementIdentifier = dataElement;
            if (_changesForDeletion.Any(change => change.DataElementIdentifier == dataElementIdentifier))
            {
                // Deleted (and created) changes gets added bellow
                continue;
            }
            var dataType = this.GetDataType(dataElementIdentifier);

            if (_changesForBinaryUpdate.TryGetValue(dataElementIdentifier, out var binaryChange))
            {
                changes.Add(binaryChange);
                continue;
            }

            if (!_formDataCache.TryGetCachedValue(dataElementIdentifier, out IFormDataWrapper? dataWrapper))
            {
                continue;
            }

            // The object has form data
            if (dataType.AppLogic?.ClassRef is null)
                throw new InvalidOperationException(
                    $"Data element {dataElementIdentifier.Id} of type {dataType.Id} has cached form data, but no app logic"
                );
            var hasCachedBinary = _binaryCache.TryGetCachedValue(
                dataElementIdentifier,
                out ReadOnlyMemory<byte> cachedBinary
            );
            if (!hasCachedBinary)
            {
                throw new InvalidOperationException(
                    $"Data element {dataElementIdentifier.Id} of type {dataType.Id} has app logic and must be fetched before it is edited"
                );
            }

            if (initializeAltinnRowId)
            {
                dataWrapper.InitializeAltinnRowIds();
            }

            var (currentBinary, _) = _modelSerializationService.SerializeToStorage(
                dataWrapper.BackingData<object>(),
                dataType,
                dataElement
            );

            if (!currentBinary.Span.SequenceEqual(cachedBinary.Span))
            {
                changes.Add(
                    new FormDataChange(
                        type: ChangeType.Updated,
                        dataElement: dataElement,
                        contentType: dataElement.ContentType,
                        dataType: dataType,
                        currentFormDataWrapper: dataWrapper,
                        // For patch requests we could get the previous data from the patch, but it's not available here
                        // and deserializing twice is not a big deal
                        previousFormDataWrapper: FormDataWrapperFactory.Create(
                            _modelSerializationService.DeserializeFromStorage(cachedBinary.Span, dataType, dataElement),
                            dataType,
                            dataElement
                        ),
                        currentBinaryData: currentBinary,
                        previousBinaryData: cachedBinary
                    )
                );
            }
        }

        foreach (var creationChange in _changesForCreation)
        {
            if (creationChange is FormDataChange formDataChange)
            {
                if (initializeAltinnRowId)
                {
                    formDataChange.CurrentFormDataWrapper.InitializeAltinnRowIds();
                }
                var (updatedBinary, _) = _modelSerializationService.SerializeToStorage(
                    formDataChange.CurrentFormDataWrapper.BackingData<object>(),
                    formDataChange.DataType,
                    null
                );
                formDataChange.CurrentBinaryData = updatedBinary;
                changes.Add(creationChange);
            }
            else
            {
                changes.Add(creationChange);
            }
        }
        changes.AddRange(_changesForDeletion);

        return new DataElementChanges(changes);
    }

    private static void ValidateBinaryData(DataType dataType, string contentType, ReadOnlyMemory<byte> bytes)
    {
        if (dataType.MaxSize.HasValue && bytes.Length > dataType.MaxSize.Value * 1024 * 1024)
        {
            throw new InvalidOperationException(
                $"Data element of type {dataType.Id} exceeds the size limit of {dataType.MaxSize} MB"
            );
        }

        if (dataType.AllowedContentTypes is { Count: > 0 } && !dataType.AllowedContentTypes.Contains(contentType))
        {
            throw new InvalidOperationException(
                $"Data element of type {dataType.Id} has a Content-Type '{contentType}' which is invalid for element type '{dataType.Id}'"
            );
        }
    }

    internal async Task SaveChanges(DataElementChanges changes)
    {
        using var activity = _telemetry?.StartSaveChanges(changes);
        await SaveAggregate(
            changes,
            workflowOwned: false,
            _defaultAuthenticationMethod,
            GetTaskBoundWritePreconditions(),
            expectedProcessStatus: null,
            CancellationToken.None
        );
    }

    Task<ReadOnlyMemory<byte>> IInstanceDataAccessor.GetCommittedBinaryData(
        DataElementIdentifier dataElementIdentifier
    ) =>
        _committedBinaryData.TryGetValue(dataElementIdentifier.Guid, out ReadOnlyMemory<byte> committed)
            ? Task.FromResult(committed)
            : GetBinaryData(dataElementIdentifier);

    /// <summary>
    /// The content the transition commits for each of <paramref name="dataElements"/> that is form data, by data
    /// element. The request has read the ending task's form data already, so that is served from memory.
    /// </summary>
    internal async Task<Dictionary<Guid, ReadOnlyMemory<byte>>> GetCommittedFormData(
        IEnumerable<DataElementIdentifier> dataElements
    )
    {
        Dictionary<Guid, ReadOnlyMemory<byte>> formData = [];
        foreach (DataElementIdentifier dataElement in dataElements)
        {
            if (this.GetDataType(dataElement).AppLogic?.ClassRef is not null)
            {
                formData[dataElement.Guid] = await ((IInstanceDataAccessor)this).GetCommittedBinaryData(dataElement);
            }
        }

        return formData;
    }

    /// <summary>
    /// The content of the form data elements this unit of work changed, as it is now, by data element.
    /// </summary>
    internal Dictionary<Guid, ReadOnlyMemory<byte>> GetChangedFormData() =>
        GetDataElementChanges(initializeAltinnRowId: false)
            .FormDataChanges.Where(change => change is { Type: ChangeType.Updated, CurrentBinaryData: not null })
            .ToDictionary(
                change => change.DataElementIdentifier.Guid,
                change => change.CurrentBinaryData.GetValueOrDefault()
            );

    /// <summary>
    /// Prepares this unit of work's changes in Storage as a save would, and <paramref name="sign"/> with the user's
    /// token, and then holds the data as the commit leaves it. The view shows the form data as the user has it: as
    /// <paramref name="userFormData"/>, taken before a cleanup.
    /// </summary>
    internal async Task<(PreparedInstanceMutation? Mutation, InstanceDataUnitOfWork UserView)> Prepare(
        IReadOnlyDictionary<Guid, ReadOnlyMemory<byte>> userFormData,
        SignRequest? sign,
        CancellationToken cancellationToken
    )
    {
        DataElementChanges changes = GetDataElementChanges(initializeAltinnRowId: false);
        AggregateMutationPlan? plannedWrite = PlanWrite(changes, workflowOwned: false);
        if (plannedWrite is null && sign is null)
        {
            return (null, this);
        }

        AggregateMutationPlan mutationPlan = plannedWrite ?? BuildAggregateMutationPlan(new DataElementChanges([]));

        if (_storageVersions.InstanceVersion is not { } instanceVersion)
        {
            throw new InvalidOperationException("A prepare requires the instance version the data was read at.");
        }

        StorageAuthenticationMethod authenticationMethod = ResolvePrepareAuthenticationMethod(
            mutationPlan.AuthenticationMethods
        );
        if (sign is not null && authenticationMethod.Request is not AuthenticationMethod.UserToken)
        {
            throw new InvalidOperationException(
                "A task that signs its own form data cannot be submitted together with changes that need "
                    + $"{authenticationMethod.Request.GetType().Name} authentication: Storage takes a sign only with "
                    + "the signer's own token, so the action must not write data as the service owner."
            );
        }

        PreparedInstanceMutation prepared = await SendWrite(
            _mutationClient.PrepareInstanceMutation(
                _instanceOwnerPartyId,
                _instanceGuid,
                StorageInstanceMutationPrepareRequest.From(mutationPlan.Request, sign),
                mutationPlan.ContentParts,
                authenticationMethod,
                new StorageWritePreconditions(
                    ProcessStateVersion: _storageVersions.ProcessStateVersion,
                    InstanceVersion: instanceVersion
                ),
                cancellationToken
            )
        );

        Dictionary<Guid, ReadOnlyMemory<byte>> shownToTheUser = [];
        foreach (FormDataChange change in changes.FormDataChanges.Where(change => change.Type == ChangeType.Updated))
        {
            ReadOnlyMemory<byte> written = change.CurrentBinaryData.GetValueOrDefault();
            ReadOnlyMemory<byte> userHas = userFormData.TryGetValue(
                change.DataElementIdentifier.Guid,
                out ReadOnlyMemory<byte> beforeCleanup
            )
                ? beforeCleanup
                : change.PreviousBinaryData;
            if (!userHas.Span.SequenceEqual(written.Span))
            {
                shownToTheUser[change.DataElementIdentifier.Guid] = userHas;
            }
        }

        // Storage shows the prepared mutation to nobody until the commit, so the unit of work keeps what it wrote. Its
        // versions stay those the mutation was prepared at, which the commit expects.
        AcceptWrites(
            changes,
            mutationPlan,
            new InstanceMutationWithStorageMetadata(prepared.Instance, _storageVersions, prepared.CreatedDataElementIds)
        );
        if (prepared.SignDocument is { } signDocument)
        {
            _binaryCache.Set(
                new DataElementIdentifier(signDocument.Id),
                JsonSerializer.SerializeToUtf8Bytes(signDocument, JsonSerializerOptions.Web)
            );
        }

        InstanceDataUnitOfWork view = CreateUserView(shownToTheUser);
        foreach (DataElementChange change in changes.AllChanges.Where(change => change.Type != ChangeType.Deleted))
        {
            view._committedBinaryData[change.DataElementIdentifier.Guid] = change switch
            {
                BinaryDataChange binaryDataChange => binaryDataChange.CurrentBinaryData,
                FormDataChange formDataChange => formDataChange.CurrentBinaryData.GetValueOrDefault(),
                _ => throw new UnreachableException("A written change must be a form or binary data change"),
            };
        }

        return (prepared, view);
    }

    /// <summary>
    /// Discards a mutation this unit of work prepared.
    /// </summary>
    internal Task DiscardPrepared(Guid preparedMutationId, CancellationToken cancellationToken) =>
        _mutationClient.DiscardPreparedInstanceMutation(
            _instanceOwnerPartyId,
            _instanceGuid,
            preparedMutationId,
            cancellationToken
        );

    /// <summary>
    /// A copy of this unit of work that shows <paramref name="shown"/> as the content of those form data elements.
    /// </summary>
    private InstanceDataUnitOfWork CreateUserView(Dictionary<Guid, ReadOnlyMemory<byte>> shown)
    {
        InstanceDataUnitOfWork view = CopyWith(authenticationMethod: null, _language);
        foreach ((Guid dataElementId, ReadOnlyMemory<byte> content) in shown)
        {
            var identifier = new DataElementIdentifier(dataElementId);
            view._formDataCache.Remove(identifier);
            view._binaryCache.Set(identifier, content);
        }

        return view;
    }

    /// <summary>
    /// A unit of work over the data this one holds, which reads as <paramref name="authenticationMethod"/>, or as this
    /// one does when null, and evaluates in <paramref name="language"/>. It starts from what this one holds in memory,
    /// such as a prepared mutation that Storage shows nobody yet.
    /// </summary>
    internal InstanceDataUnitOfWork CopyWith(StorageAuthenticationMethod? authenticationMethod, string? language)
    {
        if (HasUncommittedChanges())
        {
            throw new InvalidOperationException("A unit of work with unsaved changes cannot be copied.");
        }

        var copy = new InstanceDataUnitOfWork(
            JsonSerializer.Deserialize<Instance>(JsonSerializer.SerializeToUtf8Bytes(_instance))
                ?? throw new InvalidOperationException("The instance could not be copied."),
            _storageVersions,
            _dataClient,
            _mutationClient,
            _instanceClient,
            _appMetadata,
            _translationService,
            _modelSerializationService,
            _appResources,
            _frontEndSettings,
            _taskId,
            language,
            _telemetry,
            _readsCapturedBlobVersions
        );
        if (authenticationMethod is null)
        {
            foreach ((DataType dataType, StorageAuthenticationMethod method) in _authenticationMethodOverrides)
            {
                copy.OverrideAuthenticationMethod(dataType, method);
            }
        }
        else
        {
            copy.UseAuthenticationForAllDataTypes(authenticationMethod);
        }

        _formDataCache.CopyTo(copy._formDataCache);
        _binaryCache.CopyTo(copy._binaryCache);
        return copy;
    }

    /// <summary>
    /// Takes on the instance and versions Storage has now, after something other than this unit of work wrote to it,
    /// as an action can through the Storage clients. The changes the unit of work holds stay, and it reads again what
    /// changed in Storage since it read it.
    /// </summary>
    /// <exception cref="InvalidOperationException">when the unit of work changed an element that also changed in
    /// Storage</exception>
    internal void AdoptStorageState(InstanceWithStorageMetadata current)
    {
        HashSet<Guid> changed = GetDataElementChanges(initializeAltinnRowId: false)
            .AllChanges.Select(change => change.DataElementIdentifier.Guid)
            .ToHashSet();
        (Dictionary<string, string?> dataValues, Dictionary<string, string?> presentationTexts) =
            GetInstanceFieldChanges();
        Dictionary<string, string?> readBlobVersionIds = Instance.Data.ToDictionary<DataElement, string, string?>(
            dataElement => dataElement.Id,
            dataElement => dataElement.BlobVersionId
        );

        ApplyInstanceSnapshot(current.Instance);
        _storageVersions = current.Metadata;
        foreach ((string dataElementId, string? blobVersionId) in readBlobVersionIds)
        {
            DataElement? now = Instance.Data.Find(dataElement => dataElement.Id == dataElementId);
            if (now is not null && StringComparer.Ordinal.Equals(now.BlobVersionId, blobVersionId))
            {
                continue;
            }

            var identifier = new DataElementIdentifier(dataElementId);
            if (changed.Contains(identifier.Guid))
            {
                throw new InvalidOperationException(
                    $"Data element {dataElementId} was changed both through the data mutator and in Storage directly."
                );
            }

            _formDataCache.Remove(identifier);
            _binaryCache.Remove(identifier);
        }

        // The instance's data values and presentation texts are changed on the instance itself.
        foreach ((string key, string? value) in dataValues)
        {
            SetOrRemove(_instance.DataValues ??= [], key, value);
        }

        foreach ((string key, string? value) in presentationTexts)
        {
            SetOrRemove(_instance.PresentationTexts ??= [], key, value);
        }

        static void SetOrRemove(Dictionary<string, string> values, string key, string? value)
        {
            if (value is null)
            {
                values.Remove(key);
            }
            else
            {
                values[key] = value;
            }
        }
    }

    internal async Task<WorkflowAggregateSaveOutcome> SaveWorkflowOwnedAggregate(
        DataElementChanges changes,
        string idempotencyKey,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new InvalidOperationException("Workflow-owned aggregate save requires an idempotency key.");
        }

        return await SaveAggregate(
            changes,
            workflowOwned: true,
            StorageAuthenticationMethod.ServiceOwner(),
            GetWorkflowOwnedWritePreconditions(_storageVersions, idempotencyKey),
            expectedProcessStatus: ProcessStatus.Processing,
            cancellationToken
        );
    }

    private async Task<WorkflowAggregateSaveOutcome> SaveAggregate(
        DataElementChanges changes,
        bool workflowOwned,
        StorageAuthenticationMethod defaultAuthenticationMethod,
        StorageWritePreconditions preconditions,
        ProcessStatus? expectedProcessStatus,
        CancellationToken cancellationToken
    )
    {
        if (PlanWrite(changes, workflowOwned) is not { } mutationPlan)
        {
            return WorkflowAggregateSaveOutcome.NothingToSave;
        }

        mutationPlan.Request.ExpectedProcessStatus = expectedProcessStatus;

        if (preconditions.IdempotencyKey is not null && preconditions.InstanceVersion is null)
        {
            throw new InvalidOperationException("Workflow-owned aggregate save requires a captured instance version.");
        }

        StorageAuthenticationMethod authenticationMethod = ResolveAggregateAuthenticationMethod(
            mutationPlan.AuthenticationMethods,
            defaultAuthenticationMethod
        );

        // Storage records the confirmation for the calling organization, and only a service owner token
        // carries one. A data type demanding another authentication method resolves the whole aggregate
        // to it, which would confirm as the wrong stakeholder or as none at all.
        if (
            mutationPlan.Request.AddCompleteConfirmation
            && authenticationMethod.Request is not AuthenticationMethod.AltinnToken
        )
        {
            throw new InvalidOperationException(
                "A staged complete confirmation requires ServiceOwner authentication for the aggregate mutation, "
                    + $"but it resolved to {authenticationMethod.Request.GetType().Name}."
            );
        }

        InstanceMutationWithStorageMetadata result = await SendWrite(
            _mutationClient.CommitInstanceMutationWithStorageMetadata(
                _instanceOwnerPartyId,
                _instanceGuid,
                mutationPlan.Request,
                mutationPlan.ContentParts,
                authenticationMethod,
                preconditions,
                cancellationToken
            )
        );

        // Replay can only occur for preconditions carrying an idempotency key (workflow-owned saves).
        if (result.Replayed)
        {
            await RebuildFromStorageAfterReplay(cancellationToken);
            throw new InstanceMutationReplayedException(
                "Storage replayed the workflow-owned instance mutation. The unit of work has been rebuilt from Storage state."
            );
        }

        if (workflowOwned)
        {
            // The state captured next carries what was written, and the next callback must not commit it again.
            AcceptWrites(changes, mutationPlan, result);
        }
        else
        {
            // A user save keeps its changes, and an updated binary element's previous content: the validation flow
            // derives them again after the save, to check that validators changed nothing.
            ApplyAggregateMutationResult(changes, mutationPlan, result);
            ClearStagedInstanceMutations();
        }

        return WorkflowAggregateSaveOutcome.Saved;
    }

    /// <summary>
    /// The aggregate mutation that writes <paramref name="changes"/> and the staged instance changes, or null when
    /// there is nothing to write.
    /// </summary>
    private AggregateMutationPlan? PlanWrite(DataElementChanges changes, bool workflowOwned)
    {
        ValidateCanSaveChangesOrThrow(workflowOwned);
        AggregateMutationPlan mutationPlan = BuildAggregateMutationPlan(changes);
        ApplyStagedProcessState(mutationPlan.Request);
        ApplyStagedInstanceDeletion(mutationPlan.Request);
        ApplyStagedCompleteConfirmation(mutationPlan.Request);
        ApplyInstanceFieldChanges(mutationPlan.Request);
        ApplyStagedInstanceDataValues(mutationPlan.Request);
        return mutationPlan.HasMutations ? mutationPlan : null;
    }

    /// <summary>
    /// Sends a write to Storage, which refuses one at versions the instance has moved on from.
    /// </summary>
    /// <exception cref="InstanceDataStaleException">when the instance moved on since the unit of work read it</exception>
    private static async Task<T> SendWrite<T>(Task<T> write)
    {
        try
        {
            return await write;
        }
        catch (PlatformHttpException exception)
            when (exception.Response.StatusCode == System.Net.HttpStatusCode.PreconditionFailed)
        {
            throw new InstanceDataStaleException(exception);
        }
    }

    /// <summary>
    /// Takes on a write Storage accepted: the instance as the write leaves it, and the content written, which the unit
    /// of work then serves. Nothing of the write is pending any more.
    /// </summary>
    private void AcceptWrites(
        DataElementChanges changes,
        AggregateMutationPlan mutationPlan,
        InstanceMutationWithStorageMetadata result
    )
    {
        ApplyAggregateMutationResult(changes, mutationPlan, result);
        foreach (DataElementChange change in changes.AllChanges.Where(change => change.Type == ChangeType.Updated))
        {
            StoreCurrentDataElementContent(change, change.DataElementIdentifier);
        }

        ClearCommittedAggregateState();
    }

    private void ValidateCanSaveChangesOrThrow(bool workflowOwned)
    {
        if (_abandonIssues.Count > 0)
        {
            throw new InvalidOperationException("AbandonAllChanges has been called, and no changes should be saved");
        }
        if (_instanceOwnerPartyId == 0 || _instanceGuid == Guid.Empty)
        {
            throw new InvalidOperationException("Cannot access instance data before it has been created");
        }
        if (workflowOwned)
        {
            return;
        }
        if (!ProcessStatusHelper.IsIdle(_instance))
        {
            throw new InvalidOperationException(
                $"Cannot save user-facing instance changes while process status is '{_instance.Process?.Status?.ToString().ToLowerInvariant()}'."
            );
        }
        if (
            _stagedProcessStateChange is not null
            || _stagedProcessingRelease
            || _stagedInstanceDeletion
            || _stagedCompleteConfirmation
        )
        {
            throw new InvalidOperationException(
                "Staged workflow-owned instance mutations can only be committed through SaveWorkflowOwnedAggregate."
            );
        }
    }

    private AggregateMutationPlan BuildAggregateMutationPlan(DataElementChanges changes)
    {
        var request = new StorageInstanceMutationRequest();
        var contentParts = new Dictionary<string, StorageInstanceMutationContent>(StringComparer.Ordinal);
        var createdChanges = new List<DataElementChange>();
        var authenticationMethods = new List<StorageAuthenticationMethod>();

        foreach (var change in changes.AllChanges)
        {
            switch (change.Type)
            {
                case ChangeType.Created:
                {
                    string contentPartName = $"create-{createdChanges.Count}";
                    createdChanges.Add(change);
                    AddContentPart(contentParts, contentPartName, change);

                    request.CreateDataElements.Add(
                        new StorageInstanceMutationCreateDataElement
                        {
                            DataType = change.DataType.Id,
                            ContentPartName = contentPartName,
                            ContentType = change.ContentType,
                            Filename = (change as BinaryDataChange)?.FileName,
                            GeneratedFromTask = (change as BinaryDataChange)?.GeneratedFromTask,
                            Metadata = (change as BinaryDataChange)?.Metadata,
                        }
                    );
                    authenticationMethods.Add(GetAuthenticationMethod(change.DataType));
                    break;
                }
                case ChangeType.Updated:
                {
                    if (change.DataElement is null)
                    {
                        throw new InvalidOperationException(
                            "ChangeType.Updated sent to SaveChanges must have a DataElement value"
                        );
                    }

                    string contentPartName = $"update-{change.DataElementIdentifier.Guid:N}";
                    AddContentPart(contentParts, contentPartName, change);

                    request.UpdateDataElements.Add(
                        new StorageInstanceMutationUpdateDataElement
                        {
                            DataElementId = change.DataElementIdentifier.Guid,
                            ContentPartName = contentPartName,
                            ExpectedCurrentBlobVersion = GetDataElementBlobVersionId(change.DataElementIdentifier),
                            ContentType = change.ContentType,
                            // A content update replaces the element's refs and task reference, so send the
                            // current ones back or the update would drop them.
                            Refs = change.DataElement.Refs,
                            GeneratedFromTask = change
                                .DataElement.References?.Find(reference =>
                                    reference.Relation == RelationType.GeneratedFrom
                                    && reference.ValueType == ReferenceType.Task
                                )
                                ?.Value,
                            Filename = change switch
                            {
                                BinaryDataChange binaryDataChange => binaryDataChange.FileName,
                                FormDataChange => change.DataElement.Filename,
                                _ => throw new UnreachableException(
                                    "ChangeType.Updated must be a form or binary data change"
                                ),
                            },
                        }
                    );
                    authenticationMethods.Add(GetAuthenticationMethod(change.DataType));
                    break;
                }
                case ChangeType.Deleted:
                    request.DeleteDataElements.Add(
                        new StorageInstanceMutationDeleteDataElement
                        {
                            DataElementId = change.DataElementIdentifier.Guid,
                        }
                    );
                    authenticationMethods.Add(GetAuthenticationMethod(change.DataType));
                    break;
                default:
                    throw new UnreachableException($"Unknown data element change type {change.Type}");
            }
        }

        AddDerivedInstanceFieldUpdates(request, changes, authenticationMethods);

        return new AggregateMutationPlan(request, contentParts, createdChanges, authenticationMethods);
    }

    private void ApplyStagedProcessState(StorageInstanceMutationRequest request)
    {
        // Storage replaces the whole process object, including status; version fences protect this snapshot copy.
        ProcessState? state =
            _stagedProcessStateChange?.NewProcessState?.Copy()
            ?? (_stagedProcessingRelease ? _instance.Process?.Copy() : null);
        if (state is null)
        {
            return;
        }

        state.Status = _stagedProcessingRelease ? ProcessStatus.Idle : ProcessStatus.Processing;
        request.ProcessState = new StorageInstanceMutationProcessStateUpdate
        {
            State = state,
            Events = _stagedProcessStateChange?.Events ?? [],
        };
    }

    private void ApplyStagedInstanceDeletion(StorageInstanceMutationRequest request)
    {
        if (!_stagedInstanceDeletion)
        {
            return;
        }

        request.DeleteInstance = new StorageInstanceMutationDeleteInstance { Hard = true };
    }

    private void ApplyStagedCompleteConfirmation(StorageInstanceMutationRequest request)
    {
        request.AddCompleteConfirmation = _stagedCompleteConfirmation;
    }

    private void ApplyInstanceFieldChanges(StorageInstanceMutationRequest request)
    {
        var (dataValues, presentationTexts) = GetInstanceFieldChanges();
        foreach (var (key, value) in dataValues)
        {
            request.DataValues[key] = value;
        }

        foreach (var (key, value) in presentationTexts)
        {
            request.PresentationTexts[key] = value;
        }
    }

    /// <summary>
    /// Compares <see cref="Instance"/> with the data values and presentation texts Storage last returned, and finds
    /// the keys the app has changed. A null value removes the key.
    /// </summary>
    /// <exception cref="InstanceChangeNotSavableException">
    /// when the app changed a key derived from <c>dataFields</c> or <c>presentationFields</c>, which the save would
    /// overwrite
    /// </exception>
    private (
        Dictionary<string, string?> DataValues,
        Dictionary<string, string?> PresentationTexts
    ) GetInstanceFieldChanges()
    {
        Instance previous = ReadInstanceSnapshot();
        var dataValues = GetChangedEntries(previous.DataValues, _instance.DataValues);
        ThrowIfDerived(dataValues, _appMetadata.DataFields, "Data value", "DataValues", "dataFields");
        var presentationTexts = GetChangedEntries(previous.PresentationTexts, _instance.PresentationTexts);
        ThrowIfDerived(
            presentationTexts,
            _appMetadata.PresentationFields,
            "Presentation text",
            "PresentationTexts",
            "presentationFields"
        );

        return (dataValues, presentationTexts);
    }

    private Instance ReadInstanceSnapshot() =>
        JsonSerializer.Deserialize<Instance>(_instanceSnapshot)
        ?? throw new InvalidOperationException("Failed to read the instance snapshot");

    internal bool HasInstanceFieldChanges()
    {
        var (dataValues, presentationTexts) = GetInstanceFieldChanges();
        return dataValues.Count > 0 || presentationTexts.Count > 0;
    }

    private static Dictionary<string, string?> GetChangedEntries(
        Dictionary<string, string?>? previous,
        Dictionary<string, string?>? current
    )
    {
        // Storage removes a key sent as null or empty, so an empty value is sent as a removal.
        var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in current ?? [])
        {
            string? currentValue = string.IsNullOrEmpty(value) ? null : value;
            string? previousValue = previous?.GetValueOrDefault(key) is { Length: > 0 } stored ? stored : null;
            if (currentValue != previousValue)
            {
                changes[key] = currentValue;
            }
        }

        foreach (string key in previous?.Keys ?? Enumerable.Empty<string>())
        {
            if (current?.ContainsKey(key) is not true)
            {
                changes[key] = null;
            }
        }

        return changes;
    }

    private static void ThrowIfDerived(
        Dictionary<string, string?> changes,
        List<DataField>? derivedFields,
        string description,
        string instanceProperty,
        string metadataProperty
    )
    {
        foreach (var (key, value) in changes)
        {
            if (derivedFields?.Exists(field => field.Id == key) is true)
            {
                string change = value is null ? "removed from" : "set in";
                throw new InstanceChangeNotSavableException(
                    $"{description} '{key}' was {change} Instance.{instanceProperty}, but it is derived from {metadataProperty} in applicationmetadata.json, and the save would overwrite it; remove it from {metadataProperty} or set the model field it is derived from."
                );
            }
        }
    }

    private void ApplyStagedInstanceDataValues(StorageInstanceMutationRequest request)
    {
        foreach (var (key, value) in _stagedInstanceDataValues)
        {
            request.DataValues[key] = value;
        }
    }

    private async Task RebuildFromStorageAfterReplay(CancellationToken cancellationToken)
    {
        var appIdentifier = GetAppIdentifierForStorageLookup();
        InstanceWithStorageMetadata freshInstance = await _instanceClient.GetInstanceWithStorageMetadata(
            appIdentifier.App,
            appIdentifier.Org,
            _instanceOwnerPartyId,
            _instanceGuid,
            StorageAuthenticationMethod.ServiceOwner(),
            cancellationToken
        );

        ApplyInstanceSnapshot(freshInstance.Instance);
        _storageVersions = freshInstance.Metadata;
        ClearAttemptLocalState();
    }

    private AppIdentifier GetAppIdentifierForStorageLookup()
    {
        string appId = !string.IsNullOrWhiteSpace(_instance.AppId) ? _instance.AppId : _appMetadata.Id;
        return new AppIdentifier(appId);
    }

    private void ClearStagedInstanceMutations()
    {
        _stagedProcessStateChange = null;
        _stagedProcessingRelease = false;
        _stagedInstanceDeletion = false;
        _stagedCompleteConfirmation = false;
        _stagedInstanceDataValues.Clear();
    }

    // What a commit leaves nothing of: the tracked creates, updates and deletes, and the staged instance mutations.
    private bool HasUncommittedChanges() =>
        !_changesForCreation.IsEmpty
        || !_changesForDeletion.IsEmpty
        || !_changesForBinaryUpdate.IsEmpty
        || _stagedProcessStateChange is not null
        || _stagedProcessingRelease
        || _stagedInstanceDeletion
        || _stagedCompleteConfirmation
        || _stagedInstanceDataValues.Count > 0;

    private void ClearCommittedAggregateState()
    {
        ClearTrackedChanges();
        ClearStagedInstanceMutations();
    }

    private void ClearAttemptLocalState()
    {
        _formDataCache.Clear();
        _binaryCache.Clear();
        ClearCommittedAggregateState();
    }

    private void ClearTrackedChanges()
    {
        _changesForCreation.Clear();
        _changesForDeletion.Clear();
        _changesForBinaryUpdate.Clear();
    }

    private static void AddContentPart(
        Dictionary<string, StorageInstanceMutationContent> contentParts,
        string contentPartName,
        DataElementChange change
    )
    {
        var bytes = change switch
        {
            BinaryDataChange binaryDataChange => binaryDataChange.CurrentBinaryData,
            FormDataChange { CurrentBinaryData: { } currentBinaryData } => currentBinaryData,
            FormDataChange => throw new InvalidOperationException(
                "Form data changes sent to SaveChanges must have a CurrentBinaryData value"
            ),
            _ => throw new UnreachableException("Change must be of type BinaryDataChange or FormDataChange"),
        };

        contentParts.Add(
            contentPartName,
            new StorageInstanceMutationContent(bytes, change.ContentType, (change as BinaryDataChange)?.FileName)
        );
    }

    private void AddDerivedInstanceFieldUpdates(
        StorageInstanceMutationRequest request,
        DataElementChanges changes,
        ICollection<StorageAuthenticationMethod> authenticationMethods
    )
    {
        var currentPresentationTexts = CopyStringDictionary(Instance.PresentationTexts);
        var currentDataValues = CopyStringDictionary(Instance.DataValues);
        var processedFormDataElements = new HashSet<DataElementIdentifier>();

        foreach (var (dataElementIdentifier, formData) in _formDataCache.GetCachedEntries())
        {
            if (dataElementIdentifier.DataTypeId is null)
            {
                continue;
            }

            var dataType = GetDataTypeByString(dataElementIdentifier.DataTypeId);
            AppendDerivedInstanceFieldUpdates(
                request,
                dataType,
                formData,
                currentPresentationTexts,
                currentDataValues,
                authenticationMethods
            );
            processedFormDataElements.Add(dataElementIdentifier);
        }

        foreach (var formDataChange in changes.FormDataChanges)
        {
            if (
                formDataChange.DataElement is not null
                && processedFormDataElements.Contains(formDataChange.DataElementIdentifier)
            )
            {
                continue;
            }

            AppendDerivedInstanceFieldUpdates(
                request,
                formDataChange.DataType,
                formDataChange.CurrentFormDataWrapper,
                currentPresentationTexts,
                currentDataValues,
                authenticationMethods
            );
        }
    }

    private void AppendDerivedInstanceFieldUpdates(
        StorageInstanceMutationRequest request,
        DataType dataType,
        IFormDataWrapper dataWrapper,
        Dictionary<string, string?> currentPresentationTexts,
        Dictionary<string, string?> currentDataValues,
        ICollection<StorageAuthenticationMethod> authenticationMethods
    )
    {
        var updatedTexts = DataHelper.GetUpdatedDataValues(
            _appMetadata.PresentationFields,
            currentPresentationTexts,
            dataType.Id,
            dataWrapper,
            metadataPropertyName: "presentationFields"
        );
        if (updatedTexts.Count > 0)
        {
            MergeInstanceFieldUpdates(request.PresentationTexts, currentPresentationTexts, updatedTexts);
            authenticationMethods.Add(GetAuthenticationMethod(dataType));
        }

        var updatedValues = DataHelper.GetUpdatedDataValues(
            _appMetadata.DataFields,
            currentDataValues,
            dataType.Id,
            dataWrapper,
            metadataPropertyName: "dataFields"
        );
        if (updatedValues.Count > 0)
        {
            MergeInstanceFieldUpdates(request.DataValues, currentDataValues, updatedValues);
            authenticationMethods.Add(GetAuthenticationMethod(dataType));
        }
    }

    private static void MergeInstanceFieldUpdates(
        Dictionary<string, string?> aggregateUpdates,
        Dictionary<string, string?> currentValues,
        Dictionary<string, string?> updates
    )
    {
        foreach (var (key, value) in updates)
        {
            aggregateUpdates[key] = value;
            if (string.IsNullOrEmpty(value))
            {
                currentValues.Remove(key);
            }
            else
            {
                currentValues[key] = value;
            }
        }
    }

    private static Dictionary<string, string?> CopyStringDictionary(Dictionary<string, string?>? source) =>
        source is null ? [] : new Dictionary<string, string?>(source, StringComparer.Ordinal);

    private string? GetDataElementBlobVersionId(DataElementIdentifier dataElementIdentifier)
    {
        string? blobVersionId = GetDataElement(dataElementIdentifier).BlobVersionId;
        return string.IsNullOrEmpty(blobVersionId) ? null : blobVersionId;
    }

    private void ApplyAggregateMutationResult(
        DataElementChanges changes,
        AggregateMutationPlan mutationPlan,
        InstanceMutationWithStorageMetadata result
    )
    {
        var previousBlobVersionIds = Instance.Data.ToDictionary(
            dataElement => Guid.Parse(dataElement.Id),
            dataElement => dataElement.BlobVersionId
        );
        var contentWrittenDataElementIds = result.CreatedDataElementIds.ToHashSet();
        foreach (StorageInstanceMutationUpdateDataElement update in mutationPlan.Request.UpdateDataElements)
        {
            contentWrittenDataElementIds.Add(update.DataElementId);
        }

        ApplyInstanceSnapshot(result.Instance);

        if (result.CreatedDataElementIds.Count != mutationPlan.CreatedChanges.Count)
        {
            throw new InvalidOperationException(
                $"Storage mutation response contained {result.CreatedDataElementIds.Count} created data element ids, but {mutationPlan.CreatedChanges.Count} creates were requested"
            );
        }

        if (result.CreatedDataElementIds.Distinct().Count() != result.CreatedDataElementIds.Count)
        {
            throw new InvalidOperationException(
                "Storage mutation response contained duplicate created data element ids"
            );
        }

        for (int i = 0; i < mutationPlan.CreatedChanges.Count; i++)
        {
            DataElementChange change = mutationPlan.CreatedChanges[i];
            Guid dataElementId = result.CreatedDataElementIds[i];
            DataElement dataElement =
                Instance.Data.FirstOrDefault(dataElement => dataElement.Id == dataElementId.ToString())
                ?? throw new InvalidOperationException(
                    $"Storage mutation response did not contain created data element {dataElementId}"
                );
            change.DataElement = dataElement;
            StoreCurrentDataElementContent(change, dataElement);
        }

        foreach (var change in changes.AllChanges.Where(change => change.Type == ChangeType.Updated))
        {
            DataElement dataElement =
                Instance.Data.FirstOrDefault(dataElement => dataElement.Id == change.DataElementIdentifier.Id)
                ?? throw new InvalidOperationException(
                    $"Storage mutation response did not contain updated data element {change.DataElementIdentifier.Id}"
                );
            change.DataElement = dataElement;
        }

        foreach (DataElement dataElement in Instance.Data)
        {
            DataElementIdentifier dataElementIdentifier = dataElement;
            if (
                previousBlobVersionIds.Remove(dataElementIdentifier.Guid, out string? previousBlobVersionId)
                && !contentWrittenDataElementIds.Contains(dataElementIdentifier.Guid)
                && !StringComparer.Ordinal.Equals(previousBlobVersionId, dataElement.BlobVersionId)
            )
            {
                _formDataCache.Remove(dataElementIdentifier);
                _binaryCache.Remove(dataElementIdentifier);
            }
        }

        foreach (Guid dataElementId in previousBlobVersionIds.Keys)
        {
            var dataElementIdentifier = new DataElementIdentifier(dataElementId);
            _formDataCache.Remove(dataElementIdentifier);
            _binaryCache.Remove(dataElementIdentifier);
        }

        _storageVersions = result.Metadata;
    }

    private void StoreCurrentDataElementContent(DataElementChange change, DataElementIdentifier dataElementIdentifier)
    {
        var bytes = change switch
        {
            BinaryDataChange binaryDataChange => binaryDataChange.CurrentBinaryData,
            FormDataChange { CurrentBinaryData: { } currentBinaryData } => currentBinaryData,
            _ => throw new UnreachableException("A written change must be a form or binary data change"),
        };

        _binaryCache.Set(dataElementIdentifier, bytes);
        if (change is FormDataChange formDataChange)
        {
            _formDataCache.Set(dataElementIdentifier, formDataChange.CurrentFormDataWrapper);
        }
    }

    private void ApplyInstanceSnapshot(Instance updatedInstance)
    {
        foreach (var property in typeof(Instance).GetProperties())
        {
            if (property.CanRead && property.CanWrite)
            {
                property.SetValue(Instance, property.GetValue(updatedInstance));
            }
        }

        RemoveDeletedDataElements(Instance);
        _instanceSnapshot = JsonSerializer.SerializeToUtf8Bytes(Instance);
    }

    /// <summary>
    /// Storage keeps data elements marked for delayed deletion for some days, and returns them to the service owner
    /// but not to end users. The app must treat them as gone whichever identity read the instance.
    /// </summary>
    private static void RemoveDeletedDataElements(Instance instance) =>
        instance.Data?.RemoveAll(dataElement => dataElement.DeleteStatus?.IsHardDeleted is true);

    /// <summary>
    /// The token a prepare goes with: the service owner's when any change needs it, which writes the others too, as the
    /// workflow wrote the task's cleanup before process/next did, and otherwise the one a save would use.
    /// </summary>
    private static StorageAuthenticationMethod ResolvePrepareAuthenticationMethod(
        IReadOnlyCollection<StorageAuthenticationMethod> methods
    )
    {
        bool anyServiceOwner = methods.Any(method => method.Request is AuthenticationMethod.AltinnToken);
        return ResolveAggregateAuthenticationMethod(
            anyServiceOwner
                ? [.. methods.Where(method => method.Request is not AuthenticationMethod.UserToken)]
                : methods,
            _defaultAuthenticationMethod
        );
    }

    private static StorageAuthenticationMethod ResolveAggregateAuthenticationMethod(
        IReadOnlyCollection<StorageAuthenticationMethod> methods,
        StorageAuthenticationMethod defaultMethod
    )
    {
        StorageAuthenticationMethod? currentUserMethod = null;
        StorageAuthenticationMethod? serviceOwnerMethod = null;
        StorageAuthenticationMethod? customMethod = null;
        string[]? firstServiceOwnerScopes = null;
        Func<Task<JwtToken>>? customTokenProvider = null;
        bool hasServiceOwnerVariants = false;
        bool hasDifferentCustomProviders = false;
        var additionalServiceOwnerScopes = new SortedSet<string>(StringComparer.Ordinal);
        var defaultServiceOwnerScopes = new HashSet<string>(
            ((AuthenticationMethod.AltinnToken)AuthenticationMethod.ServiceOwner()).Scopes,
            StringComparer.Ordinal
        );

        foreach (StorageAuthenticationMethod method in methods)
        {
            switch (method.Request)
            {
                case AuthenticationMethod.UserToken:
                    currentUserMethod ??= method;
                    break;
                case AuthenticationMethod.AltinnToken serviceOwner:
                    serviceOwnerMethod ??= method;
                    if (firstServiceOwnerScopes is null)
                    {
                        firstServiceOwnerScopes = serviceOwner.Scopes;
                    }
                    else if (!firstServiceOwnerScopes.SequenceEqual(serviceOwner.Scopes, StringComparer.Ordinal))
                    {
                        hasServiceOwnerVariants = true;
                    }

                    foreach (string scope in serviceOwner.Scopes)
                    {
                        if (!defaultServiceOwnerScopes.Contains(scope))
                        {
                            additionalServiceOwnerScopes.Add(scope);
                        }
                    }
                    break;
                case AuthenticationMethod.CustomToken custom:
                    customMethod ??= method;
                    if (customTokenProvider is null)
                    {
                        customTokenProvider = custom.TokenProvider;
                    }
                    else if (!customTokenProvider.Equals(custom.TokenProvider))
                    {
                        hasDifferentCustomProviders = true;
                    }
                    break;
                default:
                    throw new InvalidOperationException(
                        $"Unsupported aggregate Storage authentication method {method.Request.GetType().Name}."
                    );
            }
        }

        if (
            customMethod is not null
            && (currentUserMethod is not null || serviceOwnerMethod is not null || hasDifferentCustomProviders)
        )
        {
            throw new InvalidOperationException(
                "Aggregate Storage mutations cannot combine Custom authentication with another authentication method or provider."
            );
        }

        if (currentUserMethod is not null && serviceOwnerMethod is not null)
        {
            throw new InvalidOperationException(
                "Aggregate Storage mutations cannot combine CurrentUser and ServiceOwner authentication methods."
            );
        }

        if (customMethod is not null)
        {
            return customMethod;
        }

        if (serviceOwnerMethod is not null)
        {
            return hasServiceOwnerVariants
                ? StorageAuthenticationMethod.ServiceOwner([.. additionalServiceOwnerScopes])
                : serviceOwnerMethod;
        }

        return currentUserMethod ?? defaultMethod;
    }

    private sealed record AggregateMutationPlan(
        StorageInstanceMutationRequest Request,
        IReadOnlyDictionary<string, StorageInstanceMutationContent> ContentParts,
        IReadOnlyList<DataElementChange> CreatedChanges,
        IReadOnlyList<StorageAuthenticationMethod> AuthenticationMethods
    )
    {
        public bool HasMutations =>
            Request.CreateDataElements.Count > 0
            || Request.UpdateDataElements.Count > 0
            || Request.DeleteDataElements.Count > 0
            || Request.DeleteInstance is not null
            || Request.AddCompleteConfirmation
            || Request.DataValues.Count > 0
            || Request.PresentationTexts.Count > 0
            || Request.ProcessState?.State is not null
            || Request.ProcessState?.Events?.Count > 0;
    }

    internal async Task<ReadOnlyMemory<byte>> GetPersistedBinaryData(DataElementIdentifier dataElementIdentifier)
    {
        // Verify that the data element exists on the instance
        GetDataElement(dataElementIdentifier);

        return await _binaryCache.GetOrCreate(
            dataElementIdentifier,
            async () => await GetDataBytes(dataElementIdentifier)
        );
    }

    internal async Task<ReadOnlyMemory<byte>> GetPreviousBinaryData(DataElementIdentifier dataElementIdentifier)
    {
        GetDataElement(dataElementIdentifier);

        if (_previousBinaryUpdates.TryGetValue(dataElementIdentifier, out PreviousBinaryState previousState))
        {
            if (previousState.IsAvailable)
            {
                return previousState.Data;
            }

            throw new InvalidOperationException(
                $"Previous binary data for data element {dataElementIdentifier.Id} is unavailable because the element was not read before it was updated. Read the element before calling UpdateBinaryDataElement when previous data is required."
            );
        }

        return await GetPersistedBinaryData(dataElementIdentifier);
    }

    private readonly record struct PreviousBinaryState(bool IsAvailable, ReadOnlyMemory<byte> Data);

    private async Task<byte[]> GetDataBytes(DataElementIdentifier dataElementIdentifier)
    {
        string? expectedBlobVersionId = GetDataElementBlobVersionId(dataElementIdentifier);
        StorageAuthenticationMethod authenticationMethod = GetAuthenticationMethod(dataElementIdentifier);
        if (
            _readsCapturedBlobVersions
            && expectedBlobVersionId is not null
            && await TryGetBlobVersionBytes(dataElementIdentifier, expectedBlobVersionId, authenticationMethod)
                is { } capturedBytes
        )
        {
            return capturedBytes;
        }

        try
        {
            return await _dataClient.GetDataBytesWithExpectedBlobVersionId(
                _instanceOwnerPartyId,
                _instanceGuid,
                dataElementIdentifier.Guid,
                authenticationMethod: authenticationMethod,
                expectedBlobVersionId: expectedBlobVersionId
            );
        }
        catch (PlatformHttpException exception)
            when (expectedBlobVersionId is not null
                && exception.Response.StatusCode == System.Net.HttpStatusCode.PreconditionFailed
            )
        {
            throw new DataElementContentConflictException(Instance.Id, dataElementIdentifier.Guid, exception);
        }
    }

    /// <summary>
    /// The captured version is a way to read the element as the state lists it, not the only one. When Storage refuses
    /// to serve it, the element is read as it is now, which works for an element that has not changed and fails as
    /// before for one that has.
    /// </summary>
    private async Task<byte[]?> TryGetBlobVersionBytes(
        DataElementIdentifier dataElementIdentifier,
        string blobVersionId,
        StorageAuthenticationMethod authenticationMethod
    )
    {
        try
        {
            return await _dataClient.GetBlobVersionBytes(
                _instanceOwnerPartyId,
                _instanceGuid,
                dataElementIdentifier.Guid,
                blobVersionId,
                authenticationMethod
            );
        }
        catch (PlatformHttpException)
        {
            return null;
        }
    }

    private StorageWritePreconditions GetTaskBoundWritePreconditions()
    {
        StorageVersionMetadata storageVersions = _storageVersions;
        return new StorageWritePreconditions(ProcessStateVersion: storageVersions.ProcessStateVersion);
    }

    private static StorageWritePreconditions GetWorkflowOwnedWritePreconditions(
        StorageVersionMetadata storageVersions,
        string idempotencyKey
    ) =>
        new(
            ProcessStateVersion: storageVersions.ProcessStateVersion,
            InstanceVersion: storageVersions.InstanceVersion,
            IdempotencyKey: idempotencyKey
        );

    private DataType GetDataTypeByString(string dataTypeString)
    {
        var dataType = _appMetadata.DataTypes.Find(d => d.Id == dataTypeString);
        if (dataType is null)
        {
            throw new InvalidOperationException($"Data type {dataTypeString} not found in app metadata");
        }

        return dataType;
    }

    private StorageAuthenticationMethod GetAuthenticationMethod(DataElementIdentifier dataElementIdentifier)
    {
        DataType dataType = this.GetDataType(dataElementIdentifier);

        return GetAuthenticationMethod(dataType);
    }

    private StorageAuthenticationMethod GetAuthenticationMethod(DataType dataType) =>
        _authenticationMethodOverrides.GetValueOrDefault(dataType, _defaultAuthenticationMethod);

    internal void VerifyDataElementsUnchangedSincePreviousChanges(DataElementChanges previousChanges)
    {
        using var activity = _telemetry?.StartVerifyDataElementsUnchangedSincePreviousChanges();
        var changes = GetDataElementChanges(initializeAltinnRowId: false);
        if (changes.AllChanges.Count != previousChanges.AllChanges.Count)
        {
            throw new InvalidOperationException("Number of data elements have changed by validators");
        }

        foreach (var previousChange in previousChanges.AllChanges)
        {
            var currentChange =
                changes.AllChanges.FirstOrDefault(c => c.DataElement?.Id == previousChange.DataElement?.Id)
                ?? throw new InvalidOperationException("Number of data elements have changed by validators");

            var equal = (currentChange, previousChange) switch
            {
                (
                    FormDataChange { CurrentBinaryData.Span: var currentSpan },
                    FormDataChange { CurrentBinaryData.Span: var previousSpan }
                ) => currentSpan.SequenceEqual(previousSpan),
                (BinaryDataChange current, BinaryDataChange previous) => current.CurrentBinaryData.Span.SequenceEqual(
                    previous.CurrentBinaryData.Span
                ),
                _ => throw new InvalidOperationException("Data element type has changed by validators"),
            };
            if (!equal)
            {
                throw new InvalidOperationException(
                    $"Data element {previousChange.DataType.Id} with id {previousChange.DataElement?.Id} has been changed by validators"
                );
            }
        }

        // The save took a new snapshot of the instance, so a difference now was made by validators.
        Dictionary<string, string?> dataValues;
        Dictionary<string, string?> presentationTexts;
        try
        {
            (dataValues, presentationTexts) = GetInstanceFieldChanges();
        }
        catch (InstanceChangeNotSavableException exception)
        {
            throw new InvalidOperationException("The instance has been changed by validators", exception);
        }

        if (dataValues.Count > 0 || presentationTexts.Count > 0)
        {
            throw new InvalidOperationException(
                "The instance has been changed by validators: "
                    + string.Join(
                        ", ",
                        [
                            .. dataValues.Keys.Select(key => $"data value '{key}'"),
                            .. presentationTexts.Keys.Select(key => $"presentation text '{key}'"),
                        ]
                    )
            );
        }
    }
}

/// <summary>
/// Equality comparer for DataType that compares by <c>Id</c>.
/// </summary>
internal class DataTypeComparer : IEqualityComparer<DataType>
{
    public static DataTypeComparer Instance { get; } = new();

    public bool Equals(DataType? x, DataType? y)
    {
        if (ReferenceEquals(x, y))
            return true;

        if (x is null || y is null)
            return false;

        if (x.GetType() != y.GetType())
            return false;

        return x.Id == y.Id;
    }

    public int GetHashCode(DataType obj) => obj.Id != null ? obj.Id.GetHashCode() : 0;
}
