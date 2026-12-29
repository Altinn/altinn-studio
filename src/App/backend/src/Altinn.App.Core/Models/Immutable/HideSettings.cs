using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.HideSettings"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class HideSettings
{
    private readonly bool _hideOnTaskMissing;

    private HideSettings(StorageModels.HideSettings legacy)
    {
        HideAlways = legacy.HideAlways;
        HideOnTask = MetadataCopy.ToImmutable(legacy.HideOnTask, out _hideOnTaskMissing);
    }

    /// <inheritdoc cref="StorageModels.HideSettings.HideAlways"/>
    public bool HideAlways { get; }

    /// <inheritdoc cref="StorageModels.HideSettings.HideOnTask"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> HideOnTask { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static HideSettings? From(StorageModels.HideSettings? legacy) => legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.HideSettings ToLegacy() =>
        new() { HideAlways = HideAlways, HideOnTask = MetadataCopy.ToList(HideOnTask, _hideOnTaskMissing) };
}
