using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.AppMetadataAccess"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class AppMetadataAccess
{
    private readonly bool _rightDescriptionMissing;

    private AppMetadataAccess(StorageModels.AppMetadataAccess legacy)
    {
        RightDescription = MetadataCopy.ToImmutable(legacy.RightDescription, out _rightDescriptionMissing);
        Delegable = legacy.Delegable;
        Visible = legacy.Visible;
    }

    /// <inheritdoc cref="StorageModels.AppMetadataAccess.RightDescription"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableOrderedDictionary<string, string> RightDescription { get; }

    /// <inheritdoc cref="StorageModels.AppMetadataAccess.Delegable"/>
    public bool Delegable { get; }

    /// <inheritdoc cref="StorageModels.AppMetadataAccess.Visible"/>
    public bool Visible { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static AppMetadataAccess? From(StorageModels.AppMetadataAccess? legacy) =>
        legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.AppMetadataAccess ToLegacy() =>
        new()
        {
            RightDescription = MetadataCopy.ToDictionary(RightDescription, _rightDescriptionMissing),
            Delegable = Delegable,
            Visible = Visible,
        };
}
