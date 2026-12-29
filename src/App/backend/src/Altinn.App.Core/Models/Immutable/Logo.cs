using System.Diagnostics.CodeAnalysis;
using AppModels = Altinn.App.Core.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="AppModels.Logo"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class Logo
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public Logo() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new Logo(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public Logo(Logo original)
    {
        ArgumentNullException.ThrowIfNull(original);
        DisplayAppOwnerNameInHeader = original.DisplayAppOwnerNameInHeader;
        Source = original.Source;
        Size = original.Size;
    }

    /// <inheritdoc cref="AppModels.Logo.DisplayAppOwnerNameInHeader"/>
    public required bool DisplayAppOwnerNameInHeader { get; init; }

    /// <inheritdoc cref="AppModels.Logo.Source"/>
    public required string? Source { get; init; }

    /// <inheritdoc cref="AppModels.Logo.Size"/>
    /// <remarks>Null when the file sets it to null; the legacy type defaults a missing size to small.</remarks>
    public required string? Size { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static Logo? From(AppModels.Logo? legacy) =>
        legacy is null
            ? null
            : new Logo
            {
                DisplayAppOwnerNameInHeader = legacy.DisplayAppOwnerNameInHeader,
                Source = legacy.Source,
                Size = legacy.Size,
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public AppModels.Logo ToLegacy()
    {
        // ! Null only when the file has null, which the legacy type reads the same way
        string size = Size!;
        return new()
        {
            DisplayAppOwnerNameInHeader = DisplayAppOwnerNameInHeader,
            Source = Source,
            Size = size,
        };
    }
}
