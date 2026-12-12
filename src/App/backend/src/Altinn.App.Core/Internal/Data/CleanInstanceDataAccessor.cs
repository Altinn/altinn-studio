using System.Collections.Concurrent;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;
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

    /// <summary>
    /// The rows deleted in each data element, as a map between paths in the cleaned data and in the original data
    /// </summary>
    private readonly ConcurrentDictionary<DataElementIdentifier, RemovedRowsIndexMap> _rowMaps = new();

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
    /// Change the <see cref="ValidationIssueWithSource.Field"/> of issues found in the cleaned data to the same field in
    /// the original data, where hidden rows are not deleted.
    /// </summary>
    /// <remarks>
    /// <see cref="ValidationIssueWithSource.RowIndexes"/> count the rows of the repeating groups the component is in,
    /// which can be in any data element of the task, and can't be mapped here. They are removed when any row was
    /// deleted, and an issue with a field then loses its component too, so that it is shown by its field.
    /// The validation service makes sure that an issue with a field has a data element.
    /// </remarks>
    internal async Task MapIssuesToOriginalRows(List<ValidationIssueWithSource> issues)
    {
        if (!issues.Exists(i => i.Field is not null || i.RowIndexes is not null))
        {
            return;
        }

        if ((await GetDeletedRows().ConfigureAwait(false)).Count == 0)
        {
            return;
        }

        foreach (var issue in issues)
        {
            if (issue is { Field: not null, DataElementId: not null })
            {
                issue.Field = await this.ToOriginalField(new DataElementIdentifier(issue.DataElementId), issue.Field)
                    .ConfigureAwait(false);
            }

            if (issue.RowIndexes is { Count: > 0 })
            {
                // Rows may have moved, so the indexes can be wrong. Without them, the frontend shows an issue with a
                // component on no row, so let it show the issue by its field instead.
                issue.RowIndexes = null;
                if (issue.Field is not null)
                {
                    issue.ComponentId = null;
                }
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
