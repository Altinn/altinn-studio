using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.ShadowFields"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class ShadowFields
{
    private ShadowFields(StorageModels.ShadowFields legacy)
    {
        Prefix = legacy.Prefix;
        SaveToDataType = legacy.SaveToDataType;
    }

    /// <inheritdoc cref="StorageModels.ShadowFields.Prefix"/>
    public string? Prefix { get; }

    /// <inheritdoc cref="StorageModels.ShadowFields.SaveToDataType"/>
    public string? SaveToDataType { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static ShadowFields? From(StorageModels.ShadowFields? legacy) => legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.ShadowFields ToLegacy() => new() { Prefix = Prefix, SaveToDataType = SaveToDataType };
}
