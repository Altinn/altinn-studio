using System.Diagnostics.CodeAnalysis;
using AppModels = Altinn.App.Core.Models;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="AppModels.OnEntry"/>, with the property it inherits from <see cref="StorageModels.OnEntryConfig"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class OnEntry
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public OnEntry() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new OnEntry(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public OnEntry(OnEntry original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Show = original.Show;
        InstanceSelection = original.InstanceSelection;
    }

    /// <inheritdoc cref="StorageModels.OnEntryConfig.Show"/>
    public required string? Show { get; init; }

    /// <inheritdoc cref="AppModels.OnEntry.InstanceSelection"/>
    public required InstanceSelection? InstanceSelection { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static OnEntry? From(AppModels.OnEntry? legacy) =>
        legacy is null
            ? null
            : new OnEntry { Show = legacy.Show, InstanceSelection = InstanceSelection.From(legacy.InstanceSelection) };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public AppModels.OnEntry ToLegacy() => new() { Show = Show, InstanceSelection = InstanceSelection?.ToLegacy() };
}
