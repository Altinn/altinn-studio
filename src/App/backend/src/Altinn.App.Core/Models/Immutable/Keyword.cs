using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.Keyword"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class Keyword
{
    private Keyword(StorageModels.Keyword legacy)
    {
        Word = legacy.Word;
        Language = legacy.Language;
    }

    /// <inheritdoc cref="StorageModels.Keyword.Word"/>
    public string? Word { get; }

    /// <inheritdoc cref="StorageModels.Keyword.Language"/>
    public string? Language { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static Keyword? From(StorageModels.Keyword? legacy) => legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.Keyword ToLegacy() => new() { Word = Word, Language = Language };
}
