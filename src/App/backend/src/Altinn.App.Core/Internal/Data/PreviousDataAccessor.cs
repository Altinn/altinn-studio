using System.Collections.Concurrent;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Data;

/// <summary>
/// Provides the data persisted before the unit of work's in-memory changes.
/// </summary>
/// <remarks>
/// Unchanged elements are loaded lazily. For an updated binary element, the previous bytes are available only when
/// that element was read before its first update; otherwise <see cref="GetBinaryData"/> throws
/// <see cref="InvalidOperationException"/> instead of reading the updated content from storage.
/// </remarks>
internal class PreviousDataAccessor : IInstanceDataAccessor
{
    private readonly IInstanceDataAccessor _dataAccessor;
    private readonly ModelSerializationService _modelSerializationService;
    private readonly FrontEndSettings _frontEndSettings;
    private readonly ITranslationService _translationService;
    private readonly Telemetry? _telemetry;
    private readonly Lazy<LayoutEvaluatorState> _layoutEvaluatorState;

    private readonly ConcurrentDictionary<DataElementIdentifier, Task<IFormDataWrapper>> _previousDataCache = new();

    public PreviousDataAccessor(
        IInstanceDataAccessor dataAccessor,
        ITranslationService translationService,
        ModelSerializationService modelSerializationService,
        FrontEndSettings frontEndSettings,
        Telemetry? telemetry
    )
    {
        _dataAccessor = dataAccessor;
        _translationService = translationService;
        _modelSerializationService = modelSerializationService;
        _frontEndSettings = frontEndSettings;
        _telemetry = telemetry;
        _layoutEvaluatorState = new(() =>
        {
            var originalState = _dataAccessor.GetLayoutEvaluatorState();
            return originalState.WithDataAccessor(this);
        });
    }

    public Instance Instance => _dataAccessor.Instance;

    public IReadOnlyCollection<DataType> DataTypes => _dataAccessor.DataTypes;

    public string? TaskId => _dataAccessor.TaskId;

    LayoutModel? IInstanceDataAccessor.Layout => _dataAccessor.Layout;

    /// <inheritdoc />
    public Task<string?> TranslateTextKey(
        string key,
        ComponentContext? context = null,
        Dictionary<string, string>? customTextParameters = null
    ) => _translationService.TranslateTextKey(key, this, context, customTextParameters);

    public string? Language => _dataAccessor.Language;

    public IReadOnlyDictionary<DataType, StorageAuthenticationMethod> AuthenticationMethodOverrides =>
        throw new NotImplementedException();

    public async Task<object> GetFormData(DataElementIdentifier dataElementIdentifier)
    {
        return (await GetFormDataWrapper(dataElementIdentifier).ConfigureAwait(false)).BackingData<object>();
    }

    public async Task<IFormDataWrapper> GetFormDataWrapper(DataElementIdentifier dataElementIdentifier)
    {
        var data = await _previousDataCache
            .GetOrAdd(
                dataElementIdentifier,
                async id =>
                {
                    var dataType = this.GetDataType(id);
                    if (dataType.AppLogic?.ClassRef is null)
                    {
                        throw new InvalidOperationException(
                            $"Data element {id.Id} is of data type {dataType.Id} which doesn't have app logic in application metadata and cant be used as form data"
                        );
                    }
                    var dataElement = GetDataElement(id);
                    var binaryData = await GetBinaryData(id).ConfigureAwait(false);

                    return FormDataWrapperFactory.Create(
                        _modelSerializationService.DeserializeFromStorage(binaryData.Span, dataType, dataElement),
                        dataType,
                        dataElement
                    );
                }
            )
            .ConfigureAwait(false);

        return data.Copy();
    }

    public ICleanInstanceDataAccessor GetCleanAccessor()
    {
        return new CleanInstanceDataAccessor(this, _translationService, _frontEndSettings, _telemetry);
    }

    public IInstanceDataAccessor GetPreviousDataAccessor()
    {
        return this;
    }

    public LayoutEvaluatorState GetLayoutEvaluatorState()
    {
        return _layoutEvaluatorState.Value;
    }

    public async Task<ReadOnlyMemory<byte>> GetBinaryData(DataElementIdentifier dataElementIdentifier)
    {
        if (_dataAccessor is InstanceDataUnitOfWork dataUnitOfWork)
        {
            return await dataUnitOfWork.GetPreviousBinaryData(dataElementIdentifier).ConfigureAwait(false);
        }

        return await _dataAccessor.GetBinaryData(dataElementIdentifier).ConfigureAwait(false);
    }

    public DataElement GetDataElement(DataElementIdentifier dataElementIdentifier)
    {
        return _dataAccessor.GetDataElement(dataElementIdentifier);
    }

    public void OverrideAuthenticationMethod(DataType dataType, StorageAuthenticationMethod method)
    {
        _dataAccessor.OverrideAuthenticationMethod(dataType, method);
    }
}
