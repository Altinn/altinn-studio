using System.Collections.Concurrent;
using System.Collections.Frozen;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Data;

internal sealed class CleanInstanceDataAccessor : ICleanInstanceDataAccessor
{
    private readonly IInstanceDataAccessor _dataAccessor;
    private readonly Telemetry? _telemetry;

    public CleanInstanceDataAccessor(
        IInstanceDataAccessor dataAccessor,
        ITranslationService translationService,
        FrontEndSettings frontEndSettings,
        Telemetry? telemetry
    )
    {
        _dataAccessor = dataAccessor;
        _telemetry = telemetry;
        _layoutEvaluatorState = new(() => dataAccessor.GetLayoutEvaluatorState().WithDataAccessor(this));

        var layouts = dataAccessor.Layout;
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
                // Like the end of the task, keep the data of components with removeWhenHidden: false, so validators
                // check the data as it will be stored
                var fields = await LayoutEvaluator
                    .GetHiddenFieldsForRemoval(state, evaluateRemoveWhenHidden: true)
                    .ConfigureAwait(false);
                var deletedRows = fields.Where(r => RemovedRowsIndexMap.IsRow(r.Field)).ToFrozenSet();
                var rowsBeforeKeptRows = await GetRowsBeforeKeptRows(dataAccessor, deletedRows).ConfigureAwait(false);
                return new HiddenData(fields, deletedRows, rowsBeforeKeptRows);
            });
        }
    }

    private readonly DataElementCache<IFormDataWrapper> _cleanCache = new();

    private readonly Lazy<Task<HiddenData>> _hiddenData;

    private readonly Lazy<LayoutEvaluatorState> _layoutEvaluatorState;

    /// <summary>
    /// The fields removed from the cleaned data, and the repeating group rows among them, which are deleted
    /// </summary>
    private sealed record HiddenData(
        List<DataReference> Fields,
        IReadOnlySet<DataReference> DeletedRows,
        IReadOnlySet<DataReference> RowsBeforeKeptRows
    )
    {
        public static HiddenData None { get; } =
            new([], FrozenSet<DataReference>.Empty, FrozenSet<DataReference>.Empty);
    }

    /// <summary>
    /// The deleted rows that a kept row of the same list comes after, so that deleting them moves that row. When every
    /// row from a deleted row to the end of its list is deleted, such as for a hidden group or map, no kept row moves.
    /// Rows in a deleted row are left out, since the deleted row moves the rows after it.
    /// </summary>
    private static async Task<IReadOnlySet<DataReference>> GetRowsBeforeKeptRows(
        IInstanceDataAccessor dataAccessor,
        IReadOnlySet<DataReference> deletedRows
    )
    {
        var rowsBeforeKeptRows = new HashSet<DataReference>();
        var rows = new List<(DataReference Row, string ListPath, int Index)>();
        foreach (var row in deletedRows)
        {
            if (
                !IsInDeletedRow(row, deletedRows) && RemovedRowsIndexMap.TryParseRow(row.Field, out var path, out var i)
            )
            {
                rows.Add((row, path, i));
            }
        }

        var deletedRowsByList = rows.GroupBy(row => (row.Row.DataElementIdentifier, row.ListPath));
        foreach (var list in deletedRowsByList)
        {
            var data = await dataAccessor.GetFormDataWrapper(list.Key.DataElementIdentifier).ConfigureAwait(false);
            var rowCount = data.GetRowCount(list.Key.ListPath, []) ?? 0;
            var deletedIndexes = list.Select(row => row.Index).ToHashSet();
            var lastKeptRow = rowCount - 1;
            while (lastKeptRow >= 0 && deletedIndexes.Contains(lastKeptRow))
            {
                lastKeptRow--;
            }

            rowsBeforeKeptRows.UnionWith(list.Where(row => row.Index < lastKeptRow).Select(row => row.Row));
        }

        return rowsBeforeKeptRows.ToFrozenSet();
    }

    /// <summary>
    /// Whether the row is inside another deleted row, such as <c>group[1].nested[0]</c> when <c>group[1]</c> is deleted
    /// </summary>
    private static bool IsInDeletedRow(DataReference row, IReadOnlySet<DataReference> deletedRows)
    {
        var field = row.Field;
        for (var end = field.IndexOf(']'); end >= 0 && end < field.Length - 1; end = field.IndexOf(']', end + 1))
        {
            if (deletedRows.Contains(row with { Field = field[..(end + 1)] }))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The rows deleted in each data element, as a map between paths in the cleaned data and in the original data
    /// </summary>
    private readonly ConcurrentDictionary<DataElementIdentifier, RemovedRowsIndexMap> _rowMaps = new();

    public Instance Instance => _dataAccessor.Instance;

    public IReadOnlyCollection<DataType> DataTypes => _dataAccessor.DataTypes;

    public string? TaskId => _dataAccessor.TaskId;

    LayoutModel? IInstanceDataAccessor.Layout => _dataAccessor.Layout;

    /// <inheritdoc />
    /// <remarks>
    /// The variables are read from the original data, where hidden values and rows are not removed, since the text is
    /// shown to the user, who sees the original data.
    /// </remarks>
    /// <inheritdoc />
    /// <exception cref="NotSupportedException">A context is given. Its rows could be rows of the cleaned or of the
    /// original data, so translate with the original accessor and the rows the user sees instead.</exception>
    public Task<string?> TranslateTextKey(
        string key,
        ComponentContext? context = null,
        Dictionary<string, string>? customTextParameters = null
    )
    {
        if (context is not null)
        {
            throw new NotSupportedException(
                "TranslateTextKey with a context is not supported on the clean data accessor, since the row indexes of "
                    + "the context could be rows of the cleaned data or of the original data. Use GetOriginalAccessor() "
                    + "and a context with the rows of the original data, which ToOriginalField finds."
            );
        }

        return _dataAccessor.TranslateTextKey(key, null, customTextParameters);
    }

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

    /// <inheritdoc />
    /// <remarks>
    /// Two accessors that delete the same rows map an issue found in their cleaned data to the same row in the original
    /// data.
    /// </remarks>
    public async Task<IReadOnlySet<DataReference>> GetDeletedRows() =>
        (await _hiddenData.Value.ConfigureAwait(false)).DeletedRows;

    /// <summary>
    /// The deleted rows that move a kept row after them to a lower index. Issues only need new rows when these change.
    /// </summary>
    internal async Task<IReadOnlySet<DataReference>> GetRowsBeforeKeptRows() =>
        (await _hiddenData.Value.ConfigureAwait(false)).RowsBeforeKeptRows;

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

    /// <inheritdoc />
    public IInstanceDataAccessor GetOriginalAccessor() => _dataAccessor;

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

    /// <summary>
    /// The state of the original accessor over the cleaned data, so that expressions read the data without hidden data,
    /// with the rows of the cleaned data
    /// </summary>
    public LayoutEvaluatorState GetLayoutEvaluatorState() => _layoutEvaluatorState.Value;

    public void OverrideAuthenticationMethod(DataType dataType, StorageAuthenticationMethod method)
    {
        _dataAccessor.OverrideAuthenticationMethod(dataType, method);
    }
}
