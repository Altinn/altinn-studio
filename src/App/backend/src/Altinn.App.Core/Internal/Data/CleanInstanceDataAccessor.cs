using System.Collections.Concurrent;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Models.Layout.Components.Base;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Data;

internal sealed class CleanInstanceDataAccessor : ICleanInstanceDataAccessor
{
    private readonly IInstanceDataAccessor _dataAccessor;
    private readonly Telemetry? _telemetry;

    public CleanInstanceDataAccessor(
        IInstanceDataAccessor dataAccessor,
        IAppResources appResources,
        ITranslationService translationService,
        FrontEndSettings frontEndSettings,
        Telemetry? telemetry
    )
    {
        _dataAccessor = dataAccessor;
        _telemetry = telemetry;

        LayoutModel? layouts = dataAccessor.TaskId is not null
            ? appResources.GetLayoutModelForFolder(dataAccessor.TaskId)
            : null;
        _layouts = layouts;
        _repeatingGroupBindings = new(() =>
            layouts?.Folders.ToDictionary(folder => folder.Name, RepeatingGroupBindingsByComponent) ?? []
        );
        if (layouts is null)
        {
            _hiddenData = new(() => Task.FromResult(HiddenData.None));
        }
        else
        {
            var state = new LayoutEvaluatorState(
                dataAccessor,
                layouts,
                translationService,
                frontEndSettings,
                gatewayAction: null
            );
            _hiddenData = new(async () =>
            {
                using var activity = _telemetry?.StartRemoveHiddenDataForValidation();
                var fields = await LayoutEvaluator
                    .GetHiddenFieldsForRemoval(state, evaluateRemoveWhenHidden: false)
                    .ConfigureAwait(false);
                return new HiddenData(fields, fields.Where(r => RemovedRowsIndexMap.IsRow(r.Field)).ToHashSet());
            });
        }
    }

    private readonly DataElementCache<IFormDataWrapper> _cleanCache = new();

    private readonly Lazy<Task<HiddenData>> _hiddenData;

    /// <summary>
    /// The fields removed from the cleaned data, and the repeating group rows among them, which are deleted
    /// </summary>
    private sealed record HiddenData(List<DataReference> Fields, IReadOnlySet<DataReference> DeletedRows)
    {
        public static HiddenData None { get; } = new([], new HashSet<DataReference>());
    }

    private readonly LayoutModel? _layouts;

    /// <summary>
    /// The rows deleted in each data element, as a map between paths in the cleaned data and in the original data
    /// </summary>
    private readonly ConcurrentDictionary<DataElementIdentifier, RemovedRowsIndexMap> _rowMaps = new();

    /// <summary>
    /// The bindings of the repeating groups each component is in, from the outermost, by folder name and component id
    /// </summary>
    private readonly Lazy<Dictionary<string, Dictionary<string, ModelBinding[]>>> _repeatingGroupBindings;

    public Instance Instance => _dataAccessor.Instance;

    public IReadOnlyCollection<DataType> DataTypes => _dataAccessor.DataTypes;

    public string? TaskId => _dataAccessor.TaskId;
    public string? Language => _dataAccessor.Language;
    public IReadOnlyDictionary<DataType, StorageAuthenticationMethod> AuthenticationMethodOverrides =>
        _dataAccessor.AuthenticationMethodOverrides;

    public async Task<object> GetFormData(DataElementIdentifier dataElementIdentifier)
    {
        return (await GetFormDataWrapper(dataElementIdentifier)).BackingData<object>();
    }

    public async Task<IFormDataWrapper> GetFormDataWrapper(DataElementIdentifier dataElementIdentifier)
    {
        var dataWrapper = await _cleanCache.GetOrCreate(
            dataElementIdentifier,
            async () =>
            {
                var data = await _dataAccessor.GetFormDataWrapper(dataElementIdentifier).ConfigureAwait(false);
                var hiddenData = await _hiddenData.Value.ConfigureAwait(false);
                return CleanModel(data.Copy(), dataElementIdentifier, hiddenData.Fields);
            }
        );

        return dataWrapper.Copy();
    }

    private static IFormDataWrapper CleanModel(
        IFormDataWrapper data,
        DataElementIdentifier dataElementIdentifier,
        List<DataReference> hiddenFields
    )
    {
        // Remove fields with higher row numbers first, so that deleting a row does not move the rows still to remove
        foreach (var dataReference in LayoutEvaluator.OrderByListIndexReverse(hiddenFields))
        {
            if (dataReference.DataElementIdentifier != dataElementIdentifier)
            {
                continue;
            }

            data.RemoveField(dataReference.Field);
        }

        return data;
    }

    /// <summary>
    /// Change the <see cref="ValidationIssueWithSource.Field"/> and <see cref="ValidationIssueWithSource.RowIndexes"/>
    /// of issues found in the cleaned data to the same field and rows in the original data, where hidden rows are not
    /// deleted.
    /// </summary>
    /// <remarks>
    /// <see cref="ValidationIssueWithSource.ComponentId"/> is in the layout of the subform the data element of the
    /// issue belongs to, or else in the layout of the task. <see cref="ValidationIssueWithSource.RowIndexes"/> count
    /// the rows of the repeating groups it is in, in the data element their bindings point to. An issue whose
    /// component isn't in that layout, whose row indexes don't match the groups, or whose rows can't be mapped loses
    /// its component and row indexes, so that it is shown by its field, if it has one.
    /// The validation service makes sure that an issue with a field has a data element, and one with row indexes a
    /// component.
    /// </remarks>
    /// <returns>The issues that lost their component and row indexes, with what was wrong</returns>
    internal async Task<List<(ValidationIssueWithSource Issue, string Problem)>> MapIssuesToOriginalRows(
        List<ValidationIssueWithSource> issues
    )
    {
        List<(ValidationIssueWithSource Issue, string Problem)> problems = [];
        if (!issues.Exists(i => i.Field is not null || i.ComponentId is not null))
        {
            return problems;
        }

        var rowsDeleted = (await GetDeletedRows().ConfigureAwait(false)).Count > 0;
        foreach (var issue in issues)
        {
            if (rowsDeleted && issue is { Field: not null, DataElementId: not null })
            {
                issue.Field = await this.ToOriginalField(new DataElementIdentifier(issue.DataElementId), issue.Field)
                    .ConfigureAwait(false);
            }

            if (issue.ComponentId is not { } componentId || _layouts is null)
            {
                continue;
            }

            var problem = await MapRowIndexes(_layouts, issue, componentId, rowsDeleted).ConfigureAwait(false);
            if (problem is not null)
            {
                problems.Add((issue, problem));
                issue.ComponentId = null;
                issue.RowIndexes = null;
            }
        }

        return problems;
    }

    /// <summary>
    /// Check that the component of the issue is in the layout with as many row indexes as repeating groups around it,
    /// and map the row indexes past the deleted rows, through the path to the row of the innermost group.
    /// </summary>
    /// <returns>What is wrong with the component or row indexes, or null when they are right</returns>
    private async Task<string?> MapRowIndexes(
        LayoutModel layouts,
        ValidationIssueWithSource issue,
        string componentId,
        bool rowsDeleted
    )
    {
        var (folder, defaultDataElement) = FolderOfIssue(layouts, issue);
        if (!_repeatingGroupBindings.Value[folder.Name].TryGetValue(componentId, out var groupBindings))
        {
            return $"component '{componentId}' is not in the layout of {folder.Name}";
        }

        var rowIndexes = issue.RowIndexes ?? [];
        if (groupBindings.Length != rowIndexes.Count)
        {
            return $"component '{componentId}' is in {groupBindings.Length} repeating groups, but the issue has "
                + $"{rowIndexes.Count} row indexes";
        }

        if (!rowsDeleted || rowIndexes.Count == 0)
        {
            return null;
        }

        // The rows are in the data element the binding of the innermost group points to
        var innermostGroup = groupBindings[^1];
        var formData = await _dataAccessor.GetFormDataWrapper(innermostGroup, defaultDataElement).ConfigureAwait(false);
        // group.nested with [0, 1] gives group[0].nested[1]
        var cleanRowPath = formData?.AddIndexToPath(innermostGroup.Field, rowIndexes.ToArray());
        if (formData?.DataElement is not { } dataElement || cleanRowPath is null)
        {
            return $"the rows of component '{componentId}' are not in the data";
        }

        var originalRowIndexes = RemovedRowsIndexMap.Indexes(
            await this.ToOriginalField(dataElement, cleanRowPath).ConfigureAwait(false)
        );
        if (originalRowIndexes.Length != rowIndexes.Count)
        {
            return $"row indexes [{string.Join(", ", rowIndexes)}] of component '{componentId}' could not be "
                + "mapped past the hidden rows";
        }

        issue.RowIndexes = originalRowIndexes;
        return null;
    }

    /// <summary>
    /// The folder with the layout the component of the issue is in, and the data element its bindings without a data
    /// type point to: the layout of the subform the issue's data element belongs to, or else the layout of the task.
    /// </summary>
    private (UiFolderComponent Folder, DataElementIdentifier? DefaultDataElement) FolderOfIssue(
        LayoutModel layouts,
        ValidationIssueWithSource issue
    )
    {
        if (issue.DataElementId is not null)
        {
            var dataElement = new DataElementIdentifier(issue.DataElementId);
            var dataType = GetDataElement(dataElement).DataType;
            var subform = layouts.Folders.FirstOrDefault(folder =>
                folder != layouts.DefaultFolder && folder.DefaultDataType.Id == dataType
            );
            if (subform is not null)
            {
                return (subform, dataElement);
            }
        }

        return (layouts.DefaultFolder, layouts.GetDefaultDataElementId(Instance));
    }

    private static Dictionary<string, ModelBinding[]> RepeatingGroupBindingsByComponent(UiFolderComponent folder)
    {
        Dictionary<string, ModelBinding[]> bindings = new(StringComparer.Ordinal);
        foreach (var page in folder.Pages)
        {
            foreach (var component in page.ChildComponents)
            {
                Add(component, []);
            }
        }

        return bindings;

        void Add(BaseComponent component, ModelBinding[] groupBindings)
        {
            bindings.TryAdd(component.Id, groupBindings);
            if (component is not ReferenceComponent { AllChildren: { } children })
            {
                return;
            }

            foreach (var child in children)
            {
                // Only the repeating children have a row. Children in rowsBefore and rowsAfter are shown once.
                ModelBinding[] childGroupBindings =
                    component is RepeatingGroupComponent repeatingGroup
                    && repeatingGroup.RepeatingChildReferences.Contains(child.Id)
                        ? [.. groupBindings, repeatingGroup.GroupModelBinding]
                        : groupBindings;
                Add(child, childGroupBindings);
            }
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Two accessors that delete the same rows map an issue found in their cleaned data to the same row in the original
    /// data.
    /// </remarks>
    public async Task<IReadOnlySet<DataReference>> GetDeletedRows() =>
        (await _hiddenData.Value.ConfigureAwait(false)).DeletedRows;

    /// <summary>
    /// The map of the rows deleted in the data element, made once for each data element
    /// </summary>
    internal async Task<RemovedRowsIndexMap> GetRowMap(DataElementIdentifier dataElementIdentifier)
    {
        var deletedRows = await GetDeletedRows().ConfigureAwait(false);
        return _rowMaps.GetOrAdd(
            dataElementIdentifier,
            static (id, rows) => RemovedRowsIndexMap.FromRemovedFields(rows, id),
            deletedRows
        );
    }

    public ICleanInstanceDataAccessor GetCleanAccessor()
    {
        return this;
    }

    public IInstanceDataAccessor GetPreviousDataAccessor()
    {
        return _dataAccessor.GetPreviousDataAccessor();
    }

    public async Task<ReadOnlyMemory<byte>> GetBinaryData(DataElementIdentifier dataElementIdentifier)
    {
        return await _dataAccessor.GetBinaryData(dataElementIdentifier);
    }

    public DataElement GetDataElement(DataElementIdentifier dataElementIdentifier)
    {
        return _dataAccessor.GetDataElement(dataElementIdentifier);
    }

    public LayoutEvaluatorState GetLayoutEvaluatorState()
    {
        throw new NotImplementedException(
            "GetLayoutEvaluatorState is not implemented in CleanInstanceDataAccessor, because LayoutEvaluatorState will be deprecated."
        );
    }

    public void OverrideAuthenticationMethod(DataType dataType, StorageAuthenticationMethod method)
    {
        _dataAccessor.OverrideAuthenticationMethod(dataType, method);
    }
}
