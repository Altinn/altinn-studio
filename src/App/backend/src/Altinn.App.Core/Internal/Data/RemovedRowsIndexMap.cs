using System.Globalization;
using System.Text;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;

namespace Altinn.App.Core.Internal.Data;

/// <summary>
/// Maps a field path in a data model where hidden repeating group rows were deleted back to the path of the same field
/// in the original data model, where the rows are still present.
/// </summary>
/// <remarks>
/// Deleting row 1 of <c>group</c> moves the original row 2 to index 1. A validator that runs on the cleaned data then
/// reports <c>group[1].field</c>, which must be returned to the user as <c>group[2].field</c>.
/// </remarks>
internal sealed class RemovedRowsIndexMap
{
    /// <summary>
    /// The original indexes of the deleted rows, by the original path of their list, such as <c>group[2].nested</c>
    /// </summary>
    private readonly Dictionary<string, SortedSet<int>> _removedRows;

    private RemovedRowsIndexMap(Dictionary<string, SortedSet<int>> removedRows)
    {
        _removedRows = removedRows;
    }

    /// <summary>
    /// A map that keeps every field path unchanged.
    /// </summary>
    public static RemovedRowsIndexMap Empty { get; } = new([]);

    /// <summary>
    /// Whether no rows were deleted, so that every field path is unchanged.
    /// </summary>
    public bool IsEmpty => _removedRows.Count == 0;

    /// <summary>
    /// Create a map from the removed data references of one data element. A reference that ends with an index, such as
    /// <c>group[2]</c>, is a deleted row. Other references only clear a value and do not move rows.
    /// </summary>
    public static RemovedRowsIndexMap FromRemovedFields(IEnumerable<string> removedFields)
    {
        Dictionary<string, SortedSet<int>> removedRows = [];
        foreach (var field in removedFields)
        {
            if (!TryParseRow(field, out var listPath, out var index))
            {
                continue;
            }

            if (!removedRows.TryGetValue(listPath, out var indexes))
            {
                indexes = [];
                removedRows.Add(listPath, indexes);
            }
            indexes.Add(index);
        }

        return removedRows.Count == 0 ? Empty : new RemovedRowsIndexMap(removedRows);
    }

    /// <summary>
    /// Create a map for the rows of one data element among the references that were removed from the data.
    /// </summary>
    public static RemovedRowsIndexMap FromRemovedFields(
        IEnumerable<DataReference> removedFields,
        DataElementIdentifier dataElementIdentifier
    ) =>
        FromRemovedFields(
            removedFields.Where(r => r.DataElementIdentifier == dataElementIdentifier).Select(r => r.Field)
        );

    /// <summary>
    /// Map a field path in the cleaned data to the path of the same field in the original data.
    /// </summary>
    /// <param name="cleanField">A path such as <c>group[1].nested[0].value</c>, with indexes in the cleaned data</param>
    /// <returns>The path with each index changed to the index of the same row in the original data</returns>
    public string ToOriginalField(string cleanField)
    {
        if (_removedRows.Count == 0 || !cleanField.Contains('[', StringComparison.Ordinal))
        {
            return cleanField;
        }

        var originalField = new StringBuilder(cleanField.Length + 4);
        var position = 0;
        while (position < cleanField.Length)
        {
            var open = cleanField.IndexOf('[', position);
            var close = open < 0 ? -1 : cleanField.IndexOf(']', open);
            if (
                close < 0
                || !int.TryParse(
                    cleanField.AsSpan(open + 1, close - open - 1),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var cleanIndex
                )
            )
            {
                // No more indexes, or something we can't map
                originalField.Append(cleanField, position, cleanField.Length - position);
                break;
            }

            originalField.Append(cleanField, position, open - position);
            // The list path is built from already mapped indexes, so nested lists are looked up in the original data
            var index = _removedRows.TryGetValue(originalField.ToString(), out var removedIndexes)
                ? ToOriginalIndex(cleanIndex, removedIndexes)
                : cleanIndex;
            originalField.Append('[').Append(index.ToString(CultureInfo.InvariantCulture)).Append(']');
            position = close + 1;
        }

        return originalField.ToString();
    }

    /// <summary>
    /// Map a field path in the original data to the path of the same field in the cleaned data.
    /// </summary>
    /// <param name="originalField">A path such as <c>group[2].nested[0].value</c>, with indexes in the original data</param>
    /// <returns>The path with each index changed to the index of the same row in the cleaned data, or null when the
    /// field is in a deleted row</returns>
    public string? ToCleanField(string originalField)
    {
        if (_removedRows.Count == 0 || !originalField.Contains('[', StringComparison.Ordinal))
        {
            return originalField;
        }

        var cleanField = new StringBuilder(originalField.Length);
        var position = 0;
        while (position < originalField.Length)
        {
            var open = originalField.IndexOf('[', position);
            var close = open < 0 ? -1 : originalField.IndexOf(']', open);
            if (
                close < 0
                || !int.TryParse(
                    originalField.AsSpan(open + 1, close - open - 1),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var originalIndex
                )
            )
            {
                // No more indexes, or something we can't map
                cleanField.Append(originalField, position, originalField.Length - position);
                break;
            }

            cleanField.Append(originalField, position, open - position);
            var index = originalIndex;
            // The deleted rows are keyed by the original path of their list, which is the input up to this index
            if (_removedRows.TryGetValue(originalField[..open], out var removedIndexes))
            {
                if (removedIndexes.Contains(originalIndex))
                {
                    return null;
                }

                index -= removedIndexes.GetViewBetween(int.MinValue, originalIndex).Count;
            }
            cleanField.Append('[').Append(index.ToString(CultureInfo.InvariantCulture)).Append(']');
            position = close + 1;
        }

        return cleanField.ToString();
    }

    /// <summary>
    /// The indexes in a field path, such as <c>[1, 2]</c> for <c>group[1].nested[2].value</c>
    /// </summary>
    public static int[] Indexes(string field)
    {
        List<int> indexes = [];
        var position = 0;
        while (field.IndexOf('[', position) is var open and >= 0 && field.IndexOf(']', open) is var close and >= 0)
        {
            if (
                int.TryParse(
                    field.AsSpan(open + 1, close - open - 1),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var index
                )
            )
            {
                indexes.Add(index);
            }
            position = close + 1;
        }

        return [.. indexes];
    }

    private static int ToOriginalIndex(int cleanIndex, SortedSet<int> removedIndexes)
    {
        // Each deleted row at or before the current position moved the following rows one step down
        var index = cleanIndex;
        foreach (var removedIndex in removedIndexes)
        {
            if (removedIndex > index)
            {
                break;
            }
            index++;
        }

        return index;
    }

    /// <summary>
    /// Whether removing the field deletes a repeating group row, which is a reference that ends with an index, such as
    /// <c>group[2]</c>.
    /// </summary>
    public static bool IsRow(string field) => TryParseRow(field, out _, out _);

    internal static bool TryParseRow(string field, out string listPath, out int index)
    {
        listPath = string.Empty;
        index = -1;
        if (!field.EndsWith(']'))
        {
            return false;
        }

        var open = field.LastIndexOf('[');
        if (
            open <= 0
            || !int.TryParse(
                field.AsSpan(open + 1, field.Length - open - 2),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out index
            )
        )
        {
            return false;
        }

        listPath = field[..open];
        return true;
    }
}
