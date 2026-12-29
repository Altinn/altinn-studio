using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.HideSettings"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class HideSettings
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public HideSettings() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new HideSettings(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public HideSettings(HideSettings original)
    {
        ArgumentNullException.ThrowIfNull(original);
        HideAlways = original.HideAlways;
        HideOnTask = original.HideOnTask;
    }

    /// <inheritdoc cref="StorageModels.HideSettings.HideAlways"/>
    public required bool HideAlways { get; init; }

    /// <inheritdoc cref="StorageModels.HideSettings.HideOnTask"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> HideOnTask
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static HideSettings? From(StorageModels.HideSettings? legacy) =>
        legacy is null
            ? null
            : new HideSettings
            {
                HideAlways = legacy.HideAlways,
                HideOnTask = MetadataCopy.ToImmutable(legacy.HideOnTask),
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.HideSettings ToLegacy() =>
        new() { HideAlways = HideAlways, HideOnTask = MetadataCopy.ToList(HideOnTask) };
}
