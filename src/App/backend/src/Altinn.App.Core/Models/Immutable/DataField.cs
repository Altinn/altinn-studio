using System.Diagnostics.CodeAnalysis;
using Altinn.App.Core.Models.Immutable.Utils;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.DataField"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class DataField
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public DataField() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new DataField(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public DataField(DataField original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Id = original.Id;
        Path = original.Path;
        DataTypeId = original.DataTypeId;
    }

    /// <inheritdoc cref="StorageModels.DataField.Id"/>
    public required string Id { get; init; }

    /// <inheritdoc cref="StorageModels.DataField.Path"/>
    public required string? Path { get; init; }

    /// <inheritdoc cref="StorageModels.DataField.DataTypeId"/>
    public required string? DataTypeId { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    /// <exception cref="Internal.App.ApplicationConfigException"><paramref name="legacy"/> has no id.</exception>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static DataField? From(StorageModels.DataField? legacy) =>
        legacy is null
            ? null
            : new DataField
            {
                Id = MetadataCopyChecks.Required(legacy.Id, "The id of a data field"),
                Path = legacy.Path,
                DataTypeId = legacy.DataTypeId,
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.DataField ToLegacy() =>
        new()
        {
            Id = Id,
            Path = Path,
            DataTypeId = DataTypeId,
        };
}
