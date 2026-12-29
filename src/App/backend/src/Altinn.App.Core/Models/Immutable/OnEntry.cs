using System.Diagnostics.CodeAnalysis;
using AppModels = Altinn.App.Core.Models;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="AppModels.OnEntry"/>, with the properties it inherits from <see cref="StorageModels.OnEntryConfig"/>,
/// part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class OnEntry
{
    private OnEntry(AppModels.OnEntry legacy)
    {
        Show = legacy.Show;
        InstanceSelection = InstanceSelection.From(legacy.InstanceSelection);
    }

    /// <inheritdoc cref="StorageModels.OnEntryConfig.Show"/>
    public string? Show { get; }

    /// <inheritdoc cref="AppModels.OnEntry.InstanceSelection"/>
    public InstanceSelection? InstanceSelection { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static OnEntry? From(AppModels.OnEntry? legacy) => legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal AppModels.OnEntry ToLegacy() => new() { Show = Show, InstanceSelection = InstanceSelection?.ToLegacy() };
}
