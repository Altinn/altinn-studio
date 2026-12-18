using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Options;
using KeyValueEntry = Altinn.Platform.Storage.Interface.Models.KeyValueEntry;

namespace Altinn.App.Core.Internal.Data;

internal sealed record DataElementReadFailure(DataElementIdentifier Element, HttpStatusCode StatusCode);

internal enum WorkflowAggregateSaveKind
{
    Saved,
    NothingToSave,

    // A replay discards all changes staged by this attempt.
    Replayed,
}

internal sealed record WorkflowAggregateSaveOutcome(WorkflowAggregateSaveKind Kind, string? CallerResult);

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
    private readonly Instance _instance;
    private readonly IReadOnlyCollection<DataType> _dataTypes;
    private readonly string? _taskId;
    private readonly string? _language;
    private readonly ApplicationMetadata _appMetadata;
    private readonly ModelSerializationService _modelSerializationService;

    private readonly IOptions<FrontEndSettings> _frontEndSettings;
    private readonly ITranslationService _translationService;
    private readonly Telemetry? _telemetry;

    // Cache for the most up-to-date form data (can be mutated, or replaced with IFormDataWrapper.ReplaceBackingData)
    private readonly DataElementCache<IFormDataWrapper> _formDataCache = new();

    // Cache for the binary content of the file as currently in storage before changes in this unit of work.
    private readonly DataElementCache<ReadOnlyMemory<byte>> _binaryCache = new();

    // True for the unit of work of a workflow callback. A data model read from Storage is then held as the app
    // serializes it; see NormalizeFormDataBytes.
    private readonly bool _isWorkflowCallback;

    // The model each normalized data model's bytes were serialized from, for the first read of the data model. Reading
    // it from the bytes again could give another model, since not every model survives a round trip unchanged.
    private readonly ConcurrentDictionary<DataElementIdentifier, object> _normalizedFormModels = new();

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
        ApplicationMetadata appMetadata,
        ITranslationService translationService,
        ModelSerializationService modelSerializationService,
        IAppResources appResources,
        IOptions<FrontEndSettings> frontEndSettings,
        string? taskId,
        string? language,
        Telemetry? telemetry = null,
        bool isWorkflowCallback = false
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
        _telemetry = telemetry;
        _isWorkflowCallback = isWorkflowCallback;
        _layout = new Lazy<LayoutModel?>(() => taskId is null ? null : appResources.GetLayoutModelForFolder(taskId));
    }

    public Instance Instance => _instance;

    public IReadOnlyCollection<DataType> DataTypes => _dataTypes;

    public string? TaskId => _taskId;

    /// <summary>
    /// The layouts of the app with the task's folder as the default, loaded once
    /// </summary>
    private readonly Lazy<LayoutModel?> _layout;

    /// <inheritdoc />
    public Task<string?> TranslateTextKey(
        string key,
        ComponentContext? context = null,
        Dictionary<string, string>? customTextParameters = null
    ) => _translationService.TranslateTextKey(key, this, context, customTextParameters);

    LayoutModel? IInstanceDataAccessor.Layout => _layout.Value;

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
                object model =
                    !_changesForBinaryUpdate.ContainsKey(dataElementIdentifier)
                    && _normalizedFormModels.TryRemove(dataElementIdentifier, out object? normalizedModel)
                        ? normalizedModel
                        : _modelSerializationService.DeserializeFromStorage(binaryData.Span, dataType, dataElement);
                return FormDataWrapperFactory.Create(model, dataType, dataElement);
            }
        );
    }

    /// <inheritdoc />
    public ICleanInstanceDataAccessor GetCleanAccessor()
    {
        return new CleanInstanceDataAccessor(this, _translationService, _frontEndSettings.Value, _telemetry);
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
        _layoutEvaluatorStateCache = new LayoutEvaluatorState(
            this,
            _layout.Value,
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

    internal async Task<List<(string Id, string DataType, System.Text.Json.JsonElement Data)>> CaptureFormData(
        ModelSerializationService modelSerializationService,
        Func<DataElement, bool>? include = null
    )
    {
        var result = new List<(string Id, string DataType, System.Text.Json.JsonElement Data)>();

        foreach (var dataElement in Instance.Data)
        {
            var dataType = DataTypes.FirstOrDefault(dt => dt.Id == dataElement.DataType);
            if (dataType?.AppLogic?.ClassRef is null)
                continue;
            if (include is not null && !include(dataElement))
                continue;

            DataElementIdentifier identifier = dataElement;
            // Later steps can read versioned forms on demand. After release no step needs form data.
            if (
                _isWorkflowCallback
                && (Instance.Process?.Status == ProcessStatus.Idle || !string.IsNullOrEmpty(dataElement.BlobVersionId))
                && !_formDataCache.TryGetCachedValue(identifier, out _)
            )
                continue;

            var wrapper = await GetFormDataWrapper(identifier);
            var jsonBytes = modelSerializationService.SerializeToJson(wrapper.BackingData<object>());
            var jsonElement = System.Text.Json.JsonDocument.Parse(jsonBytes).RootElement.Clone();
            result.Add((dataElement.Id, dataElement.DataType, jsonElement));
        }

        return result;
    }

    private readonly List<ValidationIssue> _abandonIssues = [];

    private DataElementReadFailure? _readFailure;

    internal DataElementReadFailure? ReadFailure => _readFailure;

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
            callerResult: null,
            CancellationToken.None
        );
    }

    /// <summary>
    /// Builds the save of <paramref name="changes"/> now, for <see cref="SavePrepared"/> to commit later as it is:
    /// what the app does with this unit of work in between, such as validating, changes neither what is written nor
    /// as whom. <see cref="Instance"/> shows the data values and presentation texts the save writes, as it would
    /// after the save.
    /// </summary>
    internal PreparedSave PrepareSave(DataElementChanges changes)
    {
        ValidateCanSaveChangesOrThrow(workflowOwned: false);
        PreparedSave save = PrepareAggregate(
            changes,
            _defaultAuthenticationMethod,
            GetTaskBoundWritePreconditions(),
            expectedProcessStatus: null,
            callerResult: null
        );
        _instance.DataValues = WithUpdates(_instance.DataValues, save.MutationPlan.Request.DataValues);
        _instance.PresentationTexts = WithUpdates(
            _instance.PresentationTexts,
            save.MutationPlan.Request.PresentationTexts
        );
        return save;
    }

    internal async Task SavePrepared(PreparedSave save)
    {
        using var activity = _telemetry?.StartSaveChanges(save.Changes);
        await CommitAggregate(save, CancellationToken.None);
    }

    private static Dictionary<string, string?>? WithUpdates(
        Dictionary<string, string?>? values,
        Dictionary<string, string?> updates
    )
    {
        if (updates.Count == 0)
        {
            return values;
        }

        var updated = CopyStringDictionary(values);
        foreach (var (key, value) in updates)
        {
            if (string.IsNullOrEmpty(value))
            {
                updated.Remove(key);
            }
            else
            {
                updated[key] = value;
            }
        }

        return updated;
    }

    // A verdict alone must reach Storage even when the handler changed no data.
    internal async Task<WorkflowAggregateSaveOutcome> SaveWorkflowOwnedAggregate(
        DataElementChanges changes,
        string idempotencyKey,
        string? callerResult,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new InvalidOperationException("Workflow-owned aggregate save requires an idempotency key.");
        }

        WorkflowAggregateSaveOutcome outcome = await SaveAggregate(
            changes,
            workflowOwned: true,
            StorageAuthenticationMethod.ServiceOwner(),
            GetWorkflowOwnedWritePreconditions(_storageVersions, idempotencyKey),
            expectedProcessStatus: ProcessStatus.Processing,
            callerResult,
            cancellationToken
        );

        if (outcome.Kind == WorkflowAggregateSaveKind.Saved)
        {
            // The cache still holds an updated binary element's previous bytes, kept for post-save validation of
            // user saves. Once the change is committed and cleared, the cache must hold what was written, since
            // the state captured next may carry it.
            foreach (BinaryDataChange change in changes.BinaryDataChanges.Where(c => c.Type == ChangeType.Updated))
            {
                _binaryCache.Set(change.DataElementIdentifier, change.CurrentBinaryData);
            }

            // The updated state blob is captured from this unit of work after the save; committed
            // changes must not linger as pending or the next callback would recommit them. User
            // saves deliberately do NOT clear: the validation flow re-derives the changes after
            // SaveChanges to verify validators did not mutate data.
            ClearTrackedChanges();
        }
        return outcome;
    }

    internal async Task<WorkflowAggregateSaveOutcome?> LookUpCommittedWorkflowOwnedAggregate(
        string idempotencyKey,
        CancellationToken cancellationToken
    )
    {
        InstanceMutationWithStorageMetadata? committed;
        try
        {
            committed = await _mutationClient.LookUpCommittedInstanceMutation(
                _instanceOwnerPartyId,
                _instanceGuid,
                StorageAuthenticationMethod.ServiceOwner(),
                GetWorkflowOwnedWritePreconditions(_storageVersions, idempotencyKey),
                cancellationToken
            );
        }
        // A read-only step can still finish. Storage checks versions again on any write.
        catch (PlatformHttpException exception)
            when (exception.Response.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            return null;
        }

        if (committed is null)
        {
            return null;
        }

        ApplyReplay(committed);
        return new WorkflowAggregateSaveOutcome(WorkflowAggregateSaveKind.Replayed, committed.CallerResult);
    }

    private async Task<WorkflowAggregateSaveOutcome> SaveAggregate(
        DataElementChanges changes,
        bool workflowOwned,
        StorageAuthenticationMethod defaultAuthenticationMethod,
        StorageWritePreconditions preconditions,
        ProcessStatus? expectedProcessStatus,
        string? callerResult,
        CancellationToken cancellationToken
    )
    {
        ValidateCanSaveChangesOrThrow(workflowOwned);
        PreparedSave save = PrepareAggregate(
            changes,
            defaultAuthenticationMethod,
            preconditions,
            expectedProcessStatus,
            callerResult
        );
        return await CommitAggregate(save, cancellationToken);
    }

    private PreparedSave PrepareAggregate(
        DataElementChanges changes,
        StorageAuthenticationMethod defaultAuthenticationMethod,
        StorageWritePreconditions preconditions,
        ProcessStatus? expectedProcessStatus,
        string? callerResult
    )
    {
        var mutationPlan = BuildAggregateMutationPlan(changes);
        mutationPlan.Request.ExpectedProcessStatus = expectedProcessStatus;
        mutationPlan.Request.CallerResult = callerResult;
        ApplyStagedProcessState(mutationPlan.Request);
        ApplyStagedInstanceDeletion(mutationPlan.Request);
        ApplyStagedCompleteConfirmation(mutationPlan.Request);
        ApplyInstanceFieldChanges(mutationPlan.Request);
        ApplyStagedInstanceDataValues(mutationPlan.Request);
        if (!mutationPlan.HasMutations)
        {
            return new PreparedSave(changes, mutationPlan, AuthenticationMethod: null, preconditions);
        }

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

        return new PreparedSave(changes, mutationPlan, authenticationMethod, preconditions);
    }

    private async Task<WorkflowAggregateSaveOutcome> CommitAggregate(
        PreparedSave save,
        CancellationToken cancellationToken
    )
    {
        var (changes, mutationPlan, _, preconditions) = save;
        if (save.AuthenticationMethod is not { } authenticationMethod)
        {
            return new WorkflowAggregateSaveOutcome(WorkflowAggregateSaveKind.NothingToSave, CallerResult: null);
        }

        InstanceMutationWithStorageMetadata result;
        try
        {
            result = await _mutationClient.CommitInstanceMutationWithStorageMetadata(
                _instanceOwnerPartyId,
                _instanceGuid,
                mutationPlan.Request,
                mutationPlan.ContentParts,
                authenticationMethod,
                preconditions,
                cancellationToken
            );
        }
        catch (PlatformHttpException exception)
            when (exception.Response.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            throw new InstanceDataStaleException(exception);
        }
        // AuthenticationTokenResolver uses the service owner for callbacks authenticated as the current user.
        catch (PlatformHttpException exception)
            when (exception.Response.StatusCode == HttpStatusCode.Forbidden
                && mutationPlan.Request.CallerResult is not null
                && authenticationMethod.Request
                    is not (AuthenticationMethod.AltinnToken or AuthenticationMethod.UserToken)
            )
        {
            throw new InstanceMutationCallerResultForbiddenException(authenticationMethod, exception);
        }

        // Replay can only occur for preconditions carrying an idempotency key (workflow-owned saves).
        if (result.Replayed)
        {
            ApplyReplay(result);
            return new WorkflowAggregateSaveOutcome(WorkflowAggregateSaveKind.Replayed, result.CallerResult);
        }

        ApplyAggregateMutationResult(changes, mutationPlan, result);
        RecordCommittedProcessChange(_stagedProcessStateChange);
        ClearStagedInstanceMutations();
        return new WorkflowAggregateSaveOutcome(WorkflowAggregateSaveKind.Saved, result.CallerResult);
    }

    /// <summary>
    /// Counts a process start or end once Storage has committed it. The save is keyed on the workflow step, so a retry
    /// whose first attempt committed gets a replay, which never reaches here: each process is counted once.
    /// </summary>
    private void RecordCommittedProcessChange(ProcessStateChange? change)
    {
        if (_telemetry is null || change?.NewProcessState is not { } newState)
        {
            return;
        }

        if (change.OldProcessState?.Started is null && newState.Started is not null)
        {
            _telemetry.ProcessStarted();
        }

        if (change.OldProcessState?.Ended is null && newState.Ended is not null)
        {
            _telemetry.ProcessEnded(change);
        }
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
                            // current ones back or the update would drop them. A copy, as a prepared save is
                            // committed later.
                            Refs = change.DataElement.Refs is { } refs ? [.. refs] : null,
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

    private void ApplyReplay(InstanceMutationWithStorageMetadata replay)
    {
        ApplyInstanceSnapshot(replay.Instance);
        _storageVersions = replay.Metadata;
        ClearAttemptLocalState();
    }

    private void ClearStagedInstanceMutations()
    {
        _stagedProcessStateChange = null;
        _stagedProcessingRelease = false;
        _stagedInstanceDeletion = false;
        _stagedCompleteConfirmation = false;
        _stagedInstanceDataValues.Clear();
    }

    private void ClearCommittedAggregateState()
    {
        ClearTrackedChanges();
        ClearStagedInstanceMutations();
    }

    private void ClearAttemptLocalState()
    {
        _formDataCache.Clear();
        _binaryCache.Clear();
        _normalizedFormModels.Clear();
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
            // A deleted data model that was never read has only an empty stand-in model, which would clear every
            // field it feeds.
            if (
                formDataChange.Type == ChangeType.Deleted
                || (
                    formDataChange.DataElement is not null
                    && processedFormDataElements.Contains(formDataChange.DataElementIdentifier)
                )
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
                _normalizedFormModels.TryRemove(dataElementIdentifier, out _);
            }
        }

        foreach (Guid dataElementId in previousBlobVersionIds.Keys)
        {
            var dataElementIdentifier = new DataElementIdentifier(dataElementId);
            _formDataCache.Remove(dataElementIdentifier);
            _binaryCache.Remove(dataElementIdentifier);
            _normalizedFormModels.TryRemove(dataElementIdentifier, out _);
        }

        _storageVersions = result.Metadata;
    }

    private void StoreCurrentDataElementContent(DataElementChange change, DataElement dataElement)
    {
        var bytes = change switch
        {
            BinaryDataChange binaryDataChange => binaryDataChange.CurrentBinaryData,
            FormDataChange { CurrentBinaryData: { } currentBinaryData } => currentBinaryData,
            _ => throw new UnreachableException("Created change must be a form or binary data change"),
        };

        _binaryCache.Set(dataElement, bytes);
        if (change is FormDataChange formDataChange)
        {
            _formDataCache.Set(dataElement, formDataChange.CurrentFormDataWrapper);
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

    internal sealed record PreparedSave(
        DataElementChanges Changes,
        AggregateMutationPlan MutationPlan,
        StorageAuthenticationMethod? AuthenticationMethod,
        StorageWritePreconditions Preconditions
    );

    internal sealed record AggregateMutationPlan(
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
            || Request.ProcessState?.Events?.Count > 0
            || Request.CallerResult is not null;
    }

    internal async Task<ReadOnlyMemory<byte>> GetPersistedBinaryData(DataElementIdentifier dataElementIdentifier)
    {
        // Verify that the data element exists on the instance
        GetDataElement(dataElementIdentifier);

        return await _binaryCache.GetOrCreate(
            dataElementIdentifier,
            async () => NormalizeFormDataBytes(dataElementIdentifier, await GetDataBytes(dataElementIdentifier))
        );
    }

    /// <summary>
    /// In a workflow callback, a data model read from Storage is held as the app serializes it, as one restored from
    /// the callback state is. Reading it then does not count as an edit, and its bytes are the same whether the
    /// callback reads them before or after the data model.
    /// </summary>
    private ReadOnlyMemory<byte> NormalizeFormDataBytes(DataElementIdentifier dataElementIdentifier, byte[] bytes)
    {
        DataType dataType = this.GetDataType(dataElementIdentifier);
        if (!_isWorkflowCallback || dataType.AppLogic?.ClassRef is null)
        {
            return bytes;
        }

        DataElement dataElement = GetDataElement(dataElementIdentifier);
        object model = _modelSerializationService.DeserializeFromStorage(bytes, dataType, dataElement);
        (ReadOnlyMemory<byte> normalized, _) = _modelSerializationService.SerializeToStorage(
            model,
            dataType,
            dataElement
        );
        _normalizedFormModels[dataElementIdentifier] = model;
        return normalized;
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
        try
        {
            return await _dataClient.GetDataBytesWithExpectedBlobVersionId(
                _instanceOwnerPartyId,
                _instanceGuid,
                dataElementIdentifier.Guid,
                authenticationMethod: GetAuthenticationMethod(dataElementIdentifier),
                expectedBlobVersionId: expectedBlobVersionId
            );
        }
        // A handler can catch the exception. A missing blob may recover, but a version mismatch cannot.
        catch (PlatformHttpException exception) when (exception.Response.StatusCode == HttpStatusCode.NotFound)
        {
            Interlocked.CompareExchange(ref _readFailure, new(dataElementIdentifier, HttpStatusCode.NotFound), null);
            throw;
        }
        catch (PlatformHttpException exception)
            when (expectedBlobVersionId is not null
                && exception.Response.StatusCode == HttpStatusCode.PreconditionFailed
            )
        {
            _readFailure = new(dataElementIdentifier, HttpStatusCode.PreconditionFailed);
            throw new DataElementContentConflictException(Instance.Id, dataElementIdentifier.Guid, exception);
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
