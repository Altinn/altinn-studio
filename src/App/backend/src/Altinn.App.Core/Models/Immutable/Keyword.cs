using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.Keyword"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class Keyword
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public Keyword() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new Keyword(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public Keyword(Keyword original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Word = original.Word;
        Language = original.Language;
    }

    /// <inheritdoc cref="StorageModels.Keyword.Word"/>
    public required string? Word { get; init; }

    /// <inheritdoc cref="StorageModels.Keyword.Language"/>
    public required string? Language { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static Keyword? From(StorageModels.Keyword? legacy) =>
        legacy is null ? null : new Keyword { Word = legacy.Word, Language = legacy.Language };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.Keyword ToLegacy() => new() { Word = Word, Language = Language };
}
