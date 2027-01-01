using System.Collections;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Tests.LayoutExpressions.TestUtilities;

public class InstanceDataAccessorFake : IInstanceDataAccessor, IEnumerable<KeyValuePair<DataElement?, object>>
{
    private readonly ApplicationMetadata _applicationMetadata;
    private readonly ITranslationService? _translationService;
    private readonly LayoutModel? _layout;
    private readonly FrontEndSettings? _frontEndSettings;
    private readonly string? _gatewayAction;
    private readonly string _defaultDataType;

    public InstanceDataAccessorFake(
        Instance instance,
        ApplicationMetadata? applicationMetadata,
        ITranslationService? translationService,
        LayoutModel? layout,
        FrontEndSettings? frontEndSettings,
        string? gatewayAction,
        string? language,
        string defaultTaskId = "Task_1",
        string defaultDataType = "default"
    )
    {
        _applicationMetadata = applicationMetadata ?? new ApplicationMetadata("app/org") { DataTypes = [] };
        TaskId = defaultTaskId;
        _translationService = translationService;
        _layout = layout;
        _frontEndSettings = frontEndSettings;
        _gatewayAction = gatewayAction;
        _defaultDataType = defaultDataType;
        Instance = instance;
        Instance.Data ??= new();
        Language = language;
    }

    private readonly Dictionary<DataElementIdentifier, object> _dataById = new();
    private readonly List<KeyValuePair<DataElement, object>> _data = new();

    public void Add(DataElement? dataElement, object data, int maxCount = 1)
    {
        dataElement ??= new DataElement();
        dataElement.DataType ??= _defaultDataType;
        dataElement.Id ??= Guid.NewGuid().ToString();
        if (!Instance.Data.Contains(dataElement))
        {
            Instance.Data.Add(dataElement);
        }

        _dataById.Add(dataElement, data);
        var dataType = _applicationMetadata.DataTypes.Find(d => d.Id == dataElement.DataType);
        if (dataType is null)
        {
            // Create a new dataType if it doesn't exist in the application metadata yet
            dataType = new DataType()
            {
                Id = dataElement.DataType,
                TaskIds = [TaskId],
                AppLogic = new() { ClassRef = data.GetType().FullName },
                MaxCount = maxCount,
            };
            _applicationMetadata.DataTypes.Add(dataType);
        }

        if (dataType.AppLogic is not null)
        {
            if (dataType.AppLogic.ClassRef != data.GetType().FullName)
                throw new InvalidOperationException(
                    $"Data object registered for {dataElement.DataType} is not of type {dataType.AppLogic.ClassRef ?? "NULL"} as specified in applicationmetadata, but was {data.GetType().FullName}"
                );
        }

        _data.Add(KeyValuePair.Create(dataElement, data));
    }

    public Instance Instance { get; }

    public string? TaskId { get; }

    public string? Language { get; }

    public IReadOnlyCollection<DataType> DataTypes => _applicationMetadata.DataTypes;

    public Task<object> GetFormData(DataElementIdentifier dataElementIdentifier)
    {
        return Task.FromResult(_dataById[dataElementIdentifier]);
    }

    public Task<IFormDataWrapper> GetFormDataWrapper(DataElementIdentifier dataElementIdentifier)
    {
        var dataElement = GetDataElement(dataElementIdentifier);
        var dataType = this.GetDataType(dataElementIdentifier);
        return Task.FromResult(FormDataWrapperFactory.Create(_dataById[dataElementIdentifier], dataType, dataElement));
    }

    private CleanInstanceDataAccessor? _cleanAccessor;

    public ICleanInstanceDataAccessor GetCleanAccessor() =>
        _cleanAccessor ??= new CleanInstanceDataAccessor(
            this,
            _translationService
                ?? throw new InvalidOperationException("InstanceDataAccessorFake needs a translation service"),
            _frontEndSettings ?? new FrontEndSettings(),
            telemetry: null
        );

    public IInstanceDataAccessor GetPreviousDataAccessor()
    {
        throw new NotImplementedException(
            "GetPreviousDataAccessor is not yet implemented for InstanceDataAccessorFake"
        );
    }

    LayoutModel? IInstanceDataAccessor.Layout => _layout;

    /// <summary>
    /// Without a translation service, no text is translated
    /// </summary>
    public Task<string?> TranslateTextKey(
        string key,
        ComponentContext? context = null,
        Dictionary<string, string>? customTextParameters = null
    ) =>
        _translationService?.TranslateTextKey(key, this, context, customTextParameters)
        ?? Task.FromResult<string?>(null);

    private LayoutEvaluatorState? _layoutEvaluatorState;

    public LayoutEvaluatorState GetLayoutEvaluatorState()
    {
        ArgumentNullException.ThrowIfNull(_translationService);
        ArgumentNullException.ThrowIfNull(_frontEndSettings);
        _layoutEvaluatorState ??= new LayoutEvaluatorState(
            this,
            _layout,
            _translationService,
            _frontEndSettings,
            _gatewayAction,
            Language,
            TimeZoneInfo.Utc
        );
        _layoutEvaluatorState.Presentation = Presentation;
        return _layoutEvaluatorState;
    }

    /// <summary>What expressions can look up when the app is shown to someone, or null when it is not.</summary>
    internal IPresentationDataSources? Presentation { get; set; }

    public Task<ReadOnlyMemory<byte>> GetBinaryData(DataElementIdentifier dataElementIdentifier)
    {
        throw new NotImplementedException();
    }

    public DataElement GetDataElement(DataElementIdentifier dataElementIdentifier)
    {
        return Instance.Data.Find(d => d.Id == dataElementIdentifier.Id)
            ?? throw new InvalidOperationException(
                $"Data element of id {dataElementIdentifier.Id} not found on instance"
            );
    }

    public void OverrideAuthenticationMethod(DataType dataType, StorageAuthenticationMethod method) =>
        throw new NotImplementedException();

    public IReadOnlyDictionary<DataType, StorageAuthenticationMethod> AuthenticationMethodOverrides =>
        throw new NotImplementedException();

    public void AddFormDataElement(string dataType, object model)
    {
        throw new NotImplementedException();
    }

    public void AddAttachmentDataElement(
        string dataType,
        string contentType,
        string? filename,
        ReadOnlyMemory<byte> data
    )
    {
        throw new NotImplementedException();
    }

    public void RemoveDataElement(DataElementIdentifier dataElementIdentifier)
    {
        throw new NotImplementedException();
    }

    public IEnumerator<KeyValuePair<DataElement?, object>> GetEnumerator()
    {
        // We implement IEnumerable so that we can use the collection initializer syntax, but we also store the elements for debugger visualization
        return _data.GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        // We implement IEnumerable so that we can use the collection initializer syntax
        return GetEnumerator();
    }
}
