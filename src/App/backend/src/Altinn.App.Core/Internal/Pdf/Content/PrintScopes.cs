using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Opens the tasks and subform entries a PDF shows.</summary>
internal sealed class PrintScopes(
    Instance instance,
    string language,
    StorageAuthenticationMethod? authenticationMethod,
    InstanceDataUnitOfWorkInitializer unitOfWork,
    IAppResources resources,
    PrintLayouts layouts,
    IFormDataReader formData,
    PrintLookups lookups
)
{
    private readonly Dictionary<string, PrintScope?> _scopes = new(StringComparer.Ordinal);

    // Each task has a copy of the form data of its own
    private readonly HashSet<(IInstanceDataAccessor Data, string ElementId)> _processed = [];

    /// <summary>The scope of the task, or null when it has no UI folder.</summary>
    public async Task<PrintScope?> Get(string taskId)
    {
        if (!_scopes.TryGetValue(taskId, out PrintScope? scope))
        {
            scope = await Open(taskId, entry: null, await GetData(taskId));
            _scopes.Add(taskId, scope);
        }

        return scope;
    }

    /// <summary>
    /// The scope of a subform entry, or null when it has no UI folder. Expressions find the components of the entry that
    /// was opened last, so it has to be printed before another one is opened.
    /// </summary>
    /// <param name="uiFolder">The subform's folder.</param>
    /// <param name="entry">The entry.</param>
    /// <param name="task">The task that has the entry in one of its forms, or null for an entry with a PDF of its own.</param>
    public async Task<PrintScope?> GetEntry(string uiFolder, DataElementIdentifier entry, PrintScope? task)
    {
        IInstanceDataAccessor data = task?.Data ?? await GetData(uiFolder);
        PrintScope? scope = await Open(uiFolder, entry, data);
        if (scope is not null)
        {
            data.GetLayoutEvaluatorState().UseComponentContexts([.. task?.Pages ?? [], .. scope.Pages]);
        }

        return scope;
    }

    private async Task<PrintScope?> Open(string uiFolder, DataElementIdentifier? entry, IInstanceDataAccessor data)
    {
        await ProcessData(uiFolder, entry, data);
        PrintScope? scope = await PrintScope.Create(uiFolder, entry, data, resources, layouts);
        if (scope is not null)
        {
            lookups.Add(scope);
        }

        return scope;
    }

    /// <summary>
    /// Has the app process the form data as it does each time a form is opened, since some of what the user sees is only
    /// set then. Nothing is saved.
    /// </summary>
    private async Task ProcessData(string uiFolder, DataElementIdentifier? entry, IInstanceDataAccessor data)
    {
        if (resources.GetLayoutSettingsForFolder(uiFolder)?.DefaultDataType is not { } defaultType)
        {
            return;
        }

        HashSet<string> types = [.. layouts.Get(uiFolder).GetDataTypes(defaultType)];
        // An expression can name a type of attachment by mistake, and has no value then
        types.IntersectWith(data.DataTypes.Where(type => type.AppLogic?.ClassRef is not null).Select(type => type.Id));
        foreach (DataElement element in data.Instance.Data)
        {
            bool isOtherEntry = entry is { } shown && element.DataType == defaultType && element.Id != shown.Id;
            if (types.Contains(element.DataType) && !isOtherEntry && _processed.Add((data, element.Id)))
            {
                object model = await data.GetFormData(element);
                await formData.ProcessLoadedFormData(data.Instance, element, model, language: language);
            }
        }
    }

    private async Task<IInstanceDataAccessor> GetData(string uiFolder)
    {
        IInstanceDataAccessor data = await unitOfWork.Init(
            instance,
            StorageVersionMetadata.Empty,
            uiFolder,
            language,
            authenticationMethod
        );
        LayoutEvaluatorState state = data.GetLayoutEvaluatorState();
        state.UseTimeZone(DisplayFormats.NorwegianTime);
        state.Presentation = lookups;
        return data;
    }
}
