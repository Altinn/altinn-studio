using System.Diagnostics;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.Expressions;

/// <summary>
/// Utility class for collecting all the services from DI that are needed to initialize <see cref="LayoutEvaluatorState" />
/// </summary>
internal sealed class LayoutEvaluatorStateInitializer : ILayoutEvaluatorStateInitializer
{
    // Dependency injection properties (set in ctor)
    private readonly IAppResources _appResources;
    private readonly ITranslationService _translationService;
    private readonly IAppFiles _appFiles;
    private readonly FrontEndSettings _frontEndSettings;

    /// <summary>
    /// Constructor with services from dependency injection
    /// </summary>
    public LayoutEvaluatorStateInitializer(
        IAppResources appResources,
        ITranslationService translationService,
        IAppFiles appFiles,
        IOptions<FrontEndSettings> frontEndSettings
    )
    {
        _appResources = appResources;
        _translationService = translationService;
        _appFiles = appFiles;
        _frontEndSettings = frontEndSettings.Value;
    }

    /// <summary>
    /// Helper class to keep compatibility with old interface
    /// delete when <see cref="LayoutEvaluatorStateInitializer.Init(Altinn.Platform.Storage.Interface.Models.Instance,object,string?,string?)"/>
    /// is removed
    /// </summary>
    private sealed class SingleDataElementAccessor : IInstanceDataAccessor
    {
        private readonly DataElement _dataElement;
        private readonly ApplicationMetadata _applicationMetadata;
        private readonly LayoutModel _layouts;
        private readonly FrontEndSettings _frontEndSettings;
        private readonly ITranslationService _translationService;
        private readonly string? _gatewayAction;
        private readonly IFormDataWrapper _data;

        public SingleDataElementAccessor(
            Instance instance,
            DataElement dataElement,
            ApplicationMetadata applicationMetadata,
            IFormDataWrapper data,
            LayoutModel layouts,
            FrontEndSettings frontEndSettings,
            ITranslationService translationService,
            string? gatewayAction,
            string? taskId,
            string? language
        )
        {
            Instance = instance;
            _dataElement = dataElement;
            _applicationMetadata = applicationMetadata;
            _layouts = layouts;
            _frontEndSettings = frontEndSettings;
            _translationService = translationService;
            _gatewayAction = gatewayAction;
            TaskId = taskId;
            Language = language;
            _data = data;
        }

        public Instance Instance { get; }

        public string? TaskId { get; }

        LayoutModel? IInstanceDataAccessor.Layout => _layouts;

        public Task<string?> TranslateTextKey(
            string key,
            ComponentContext? context = null,
            Dictionary<string, string>? customTextParameters = null
        ) => _translationService.TranslateTextKey(key, this, context, customTextParameters);

        public string? Language { get; }

        public IReadOnlyCollection<DataType> DataTypes => _applicationMetadata.DataTypes;

        public async Task<object> GetFormData(DataElementIdentifier dataElementIdentifier)
        {
            return (await GetFormDataWrapper(dataElementIdentifier)).BackingData<object>();
        }

        public Task<IFormDataWrapper> GetFormDataWrapper(DataElementIdentifier dataElementIdentifier)
        {
            if (dataElementIdentifier != _dataElement)
            {
                return Task.FromException<IFormDataWrapper>(
                    new InvalidOperationException(
                        "Use the new ILayoutEvaluatorStateInitializer interface to support multiple data models and subforms"
                    )
                );
            }
            return Task.FromResult(_data);
        }

        public ICleanInstanceDataAccessor GetCleanAccessor()
        {
            throw new NotSupportedException("Legacy single data accessor does not implement GetCleanAccessor");
        }

        public IInstanceDataAccessor GetPreviousDataAccessor()
        {
            throw new NotSupportedException("Legacy single data accessor does not implement GetPreviousDataAccessor");
        }

        private LayoutEvaluatorState? _layoutEvaluatorStateCache;

        public LayoutEvaluatorState GetLayoutEvaluatorState()
        {
            // Reuse the state so that expressions evaluated from any component context share the cached component tree
            return _layoutEvaluatorStateCache ??= new LayoutEvaluatorState(
                this,
                _layouts,
                _translationService,
                _frontEndSettings,
                _gatewayAction,
                Language
            );
        }

        public Task<ReadOnlyMemory<byte>> GetBinaryData(DataElementIdentifier dataElementIdentifier)
        {
            return Task.FromException<ReadOnlyMemory<byte>>(
                new NotSupportedException("Legacy single data accessor does not implement GetBinaryData")
            );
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
    }

    /// <summary>
    /// Initialize LayoutEvaluatorState with given Instance, data object and uiFolder
    /// </summary>
    //[Obsolete("Use the overload with ILayoutEvaluatorStateInitializer instead")]
    // We don't yet have a good alternative for this method
    public async Task<LayoutEvaluatorState> Init(
        Instance instance,
        object data,
        string uiFolder,
        string? gatewayAction = null
    )
    {
        var layouts = _appResources.GetLayoutModelForFolder(uiFolder);
        Debug.Assert(layouts is not null);
        var dataElement = instance.Data.Find(d => d.DataType == layouts.DefaultDataType.Id);
        Debug.Assert(dataElement is not null);
        // IInstanceDataAccessor.DataTypes and the form data wrappers take the legacy types
        var appMetadata = _appFiles.ApplicationMetadata.ToLegacy();
        var dataAccessor = new SingleDataElementAccessor(
            instance,
            dataElement,
            appMetadata,
            FormDataWrapperFactory.Create(
                data,
                appMetadata.DataTypes.Single(dt => dt.Id == dataElement.DataType),
                dataElement
            ),
            layouts,
            _frontEndSettings,
            _translationService,
            gatewayAction,
            taskId: null,
            language: null
        );
        return dataAccessor.GetLayoutEvaluatorState();
    }

    /// <inheritdoc />
    public Task<LayoutEvaluatorState> Init(
        IInstanceDataAccessor dataAccessor,
        string? taskId,
        string? gatewayAction = null,
        string? language = null
    )
    {
        LayoutModel? layouts = taskId is not null ? _appResources.GetLayoutModelForFolder(taskId) : null;

        return Task.FromResult(
            new LayoutEvaluatorState(
                dataAccessor,
                layouts,
                _translationService,
                _frontEndSettings,
                gatewayAction,
                language
            )
        );
    }
}
