using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.ShadowFields"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class ShadowFields
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public ShadowFields() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new ShadowFields(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public ShadowFields(ShadowFields original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Prefix = original.Prefix;
        SaveToDataType = original.SaveToDataType;
    }

    /// <inheritdoc cref="StorageModels.ShadowFields.Prefix"/>
    public required string? Prefix { get; init; }

    /// <inheritdoc cref="StorageModels.ShadowFields.SaveToDataType"/>
    public required string? SaveToDataType { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static ShadowFields? From(StorageModels.ShadowFields? legacy) =>
        legacy is null ? null : new ShadowFields { Prefix = legacy.Prefix, SaveToDataType = legacy.SaveToDataType };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.ShadowFields ToLegacy() => new() { Prefix = Prefix, SaveToDataType = SaveToDataType };
}
