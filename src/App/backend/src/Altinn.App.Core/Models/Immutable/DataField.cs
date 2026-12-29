using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.DataField"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class DataField
{
    private DataField(StorageModels.DataField legacy)
    {
        Id = legacy.Id;
        Path = legacy.Path;
        DataTypeId = legacy.DataTypeId;
    }

    /// <inheritdoc cref="StorageModels.DataField.Id"/>
    public string? Id { get; }

    /// <inheritdoc cref="StorageModels.DataField.Path"/>
    public string? Path { get; }

    /// <inheritdoc cref="StorageModels.DataField.DataTypeId"/>
    public string? DataTypeId { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static DataField? From(StorageModels.DataField? legacy) => legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.DataField ToLegacy() =>
        new()
        {
            Id = Id,
            Path = Path,
            DataTypeId = DataTypeId,
        };
}
