using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;

namespace Altinn.App.Core.Features;

/// <summary>
/// Access to the data of an instance without hidden data. Fields hidden in the layout are removed, and hidden
/// repeating group rows are deleted, so the rows after a deleted row have a lower index than in the original data.
/// </summary>
/// <remarks>
/// Use <see cref="CleanInstanceDataAccessorExtensions.ToOriginalField"/> and
/// <see cref="CleanInstanceDataAccessorExtensions.ToCleanField"/> to find the same field in the other data, for example
/// to change the original data, or to report a field the user sees, from code that reads the cleaned data.
///
/// <see cref="IInstanceDataAccessor.TranslateTextKey"/> throws <see cref="NotSupportedException"/> when it is given a
/// context, since its rows could be rows of either data. Translate with <see cref="GetOriginalAccessor"/> and the
/// rows of the original data instead.
/// </remarks>
public interface ICleanInstanceDataAccessor : IInstanceDataAccessor
{
    /// <summary>
    /// The repeating group rows deleted from the cleaned data, in every data element of the task, with the indexes of
    /// the original data, such as <c>group[2]</c> or <c>group[0].nested[1]</c>.
    /// </summary>
    Task<IReadOnlySet<DataReference>> GetDeletedRows();

    /// <summary>
    /// The accessor with the original data this accessor cleaned, where hidden rows are not deleted. Use it with
    /// <see cref="CleanInstanceDataAccessorExtensions.ToOriginalField"/> to change the value of a field found in the
    /// cleaned data.
    /// </summary>
    /// <remarks>
    /// The cleaned data, and the rows it deleted, are found once. Adding or removing rows in the original data does not
    /// update them, so paths from <see cref="CleanInstanceDataAccessorExtensions.ToOriginalField"/> can then point to
    /// the wrong row.
    /// </remarks>
    IInstanceDataAccessor GetOriginalAccessor();
}

/// <summary>
/// Extension methods for <see cref="ICleanInstanceDataAccessor"/>
/// </summary>
public static class CleanInstanceDataAccessorExtensions
{
    /// <summary>
    /// The path of a field in the cleaned data, such as <c>group[1].name</c>, changed to the path of the same field in
    /// the original data, such as <c>group[2].name</c> when row 0 or 1 was deleted.
    /// </summary>
    /// <param name="accessor">The accessor that cleaned the data</param>
    /// <param name="dataElementIdentifier">The data element the field is in</param>
    /// <param name="cleanField">The path of the field, with the row indexes of the cleaned data</param>
    public static async Task<string> ToOriginalField(
        this ICleanInstanceDataAccessor accessor,
        DataElementIdentifier dataElementIdentifier,
        string cleanField
    ) => (await GetRowMap(accessor, dataElementIdentifier)).ToOriginalField(cleanField);

    /// <summary>
    /// The path of a field in the original data changed to the path of the same field in the cleaned data.
    /// </summary>
    /// <param name="accessor">The accessor that cleaned the data</param>
    /// <param name="dataElementIdentifier">The data element the field is in</param>
    /// <param name="originalField">The path of the field, with the row indexes of the original data</param>
    /// <returns>The path in the cleaned data, or null when the field is in a deleted row. A hidden field that is not in
    /// a deleted row keeps its path, and has no value in the cleaned data.</returns>
    public static async Task<string?> ToCleanField(
        this ICleanInstanceDataAccessor accessor,
        DataElementIdentifier dataElementIdentifier,
        string originalField
    ) => (await GetRowMap(accessor, dataElementIdentifier)).ToCleanField(originalField);

    private static async Task<RemovedRowsIndexMap> GetRowMap(
        ICleanInstanceDataAccessor accessor,
        DataElementIdentifier dataElementIdentifier
    ) =>
        accessor is CleanInstanceDataAccessor clean
            ? await clean.GetRowMap(dataElementIdentifier)
            : RemovedRowsIndexMap.FromRemovedFields(await accessor.GetDeletedRows(), dataElementIdentifier);
}
