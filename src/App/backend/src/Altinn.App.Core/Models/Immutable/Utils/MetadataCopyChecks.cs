using System.Collections.Immutable;
using Altinn.App.Core.Internal.App;

namespace Altinn.App.Core.Models.Immutable.Utils;

/// <summary>
/// The copies from the legacy application metadata that check what they copy, and throw an
/// <see cref="ApplicationConfigException"/> naming the JSON path of what the mirror cannot hold: a missing value, a
/// null entry, or an entry of a keyed list without a unique id.
/// </summary>
internal static class MetadataCopyChecks
{
    /// <summary>
    /// The value of a property the copy cannot be without.
    /// </summary>
    /// <param name="value">The value in the legacy object</param>
    /// <param name="path">The property's JSON path in the file, for the error message</param>
    /// <exception cref="ApplicationConfigException"><paramref name="value"/> is null.</exception>
    public static T Required<T>([System.Diagnostics.CodeAnalysis.NotNull] T? value, string path)
        where T : class => value ?? throw new ApplicationConfigException($"{path} is missing or null.");

    /// <summary>
    /// Copies a list whose entries cannot be null.
    /// </summary>
    /// <param name="source">The entries, or null when the file has none</param>
    /// <param name="listName">The list's name in the file, for the error message</param>
    /// <param name="convert">Copies an entry</param>
    /// <exception cref="ApplicationConfigException">An entry is null.</exception>
    public static ImmutableArray<TOut> ToImmutableWithoutNulls<TIn, TOut>(
        IEnumerable<TIn?>? source,
        string listName,
        Func<TIn, TOut> convert
    )
        where TIn : class
    {
        if (source is null)
        {
            return [];
        }

        var result = ImmutableArray.CreateBuilder<TOut>();
        int index = 0;
        foreach (var item in source)
        {
            result.Add(convert(item ?? throw new ApplicationConfigException($"{listName}[{index}] is null.")));
            index++;
        }

        return result.ToImmutable();
    }

    /// <summary>
    /// Copies a list of entries with ids into a list by id, in the order of the list.
    /// </summary>
    /// <param name="source">The entries, or null when the file has none</param>
    /// <param name="listName">The list's name in the file, for the error message</param>
    /// <param name="getId">Reads an entry's id</param>
    /// <param name="convert">Copies an entry</param>
    /// <param name="key">Reads the id of a copied entry, which the list is keyed by</param>
    /// <exception cref="ApplicationConfigException">An entry is null, has no id, or has the id of an earlier one.
    /// </exception>
    public static ImmutableKeyedList<string, TOut> ToKeyed<TIn, TOut>(
        IEnumerable<TIn?>? source,
        string listName,
        Func<TIn, string?> getId,
        Func<TIn, TOut> convert,
        Func<TOut, string> key
    )
        where TIn : class
    {
        if (source is null)
        {
            return ImmutableKeyedList.Create(key, StringComparer.Ordinal);
        }

        var entries = new List<TOut>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (var item in source)
        {
            if (item is null)
            {
                throw new ApplicationConfigException($"{listName}[{index}] is null.");
            }

            string id = getId(item) ?? throw new ApplicationConfigException($"{listName}[{index}] has no id.");
            if (!ids.Add(id))
            {
                throw new ApplicationConfigException(
                    $"{listName}[{index}] has the id '{id}', which an earlier entry in {listName} has too."
                );
            }

            entries.Add(convert(item));
            index++;
        }

        return ImmutableKeyedList.Create(entries, key, StringComparer.Ordinal);
    }
}
