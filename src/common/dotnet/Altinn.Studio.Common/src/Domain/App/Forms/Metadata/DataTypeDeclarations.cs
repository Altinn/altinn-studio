using System;
using System.Collections.Generic;
using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>A data type ID declared by multiple entries, with their zero-based positions in the dataTypes array.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record DuplicateDataType(string Id, ValueList<int> Indices);

/// <summary>
/// An index of the data types declared in application metadata. An ambiguous declaration can be reported even
/// when another malformed entry prevents a complete check of all the bindings.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DataTypeDeclarations
{
    private readonly Dictionary<string, int> _first = new(StringComparer.Ordinal);
    private readonly HashSet<string>? _repeated;

    /// <summary>Indexes the effective data type array. IDs are case-sensitive.</summary>
    public DataTypeDeclarations(FormsApplicationMetadata metadata)
    {
        IsComplete = metadata.HasDataTypes && !metadata.HasDuplicateDataTypes;
        Dictionary<string, List<int>>? duplicates = null;
        for (int i = 0; i < metadata.DataTypes.Count; i++)
        {
            var declaration = metadata.DataTypes[i];
            if (declaration.HasDuplicateId)
            {
                IsComplete = false;
            }

            if (declaration.Id is not { Length: > 0 } id)
            {
                IsComplete = false;
                continue;
            }

            if (!_first.TryGetValue(id, out var first))
            {
                _first.Add(id, i);
                continue;
            }

            duplicates ??= new(StringComparer.Ordinal);
            if (!duplicates.TryGetValue(id, out var positions))
            {
                positions = [first];
                duplicates.Add(id, positions);
            }
            positions.Add(i);
        }

        if (duplicates is not null)
        {
            _repeated = new HashSet<string>(duplicates.Keys, StringComparer.Ordinal);
            Duplicates =
            [
                .. duplicates
                    .OrderBy(pair => pair.Value[0])
                    .Select(pair => new DuplicateDataType(pair.Key, new ValueList<int>(pair.Value.ToArray()))),
            ];
        }
    }

    /// <summary>Whether one array was declared and each entry supplies a single nonempty ID.</summary>
    public bool IsComplete { get; }

    /// <summary>Repeated IDs ordered by first occurrence.</summary>
    public ValueList<DuplicateDataType> Duplicates { get; }

    /// <summary>Whether an entry declares this ID.</summary>
    public bool Contains(string id) => _first.ContainsKey(id);

    /// <summary>Gets the index the app uses when several data types have the same ID.</summary>
    public bool TryFindFirstIndex(string id, out int index) => _first.TryGetValue(id, out index);

    /// <summary>Whether more than one entry declares this ID.</summary>
    public bool IsDuplicate(string id) => _repeated?.Contains(id) == true;
}
