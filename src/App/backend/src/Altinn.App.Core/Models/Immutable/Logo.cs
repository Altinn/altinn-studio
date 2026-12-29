using System.Diagnostics.CodeAnalysis;
using AppModels = Altinn.App.Core.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="AppModels.Logo"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class Logo
{
    private Logo(AppModels.Logo legacy)
    {
        DisplayAppOwnerNameInHeader = legacy.DisplayAppOwnerNameInHeader;
        Source = legacy.Source;
        Size = legacy.Size;
    }

    /// <inheritdoc cref="AppModels.Logo.DisplayAppOwnerNameInHeader"/>
    public bool DisplayAppOwnerNameInHeader { get; }

    /// <inheritdoc cref="AppModels.Logo.Source"/>
    public string? Source { get; }

    /// <inheritdoc cref="AppModels.Logo.Size"/>
    public string Size { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static Logo? From(AppModels.Logo? legacy) => legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal AppModels.Logo ToLegacy() =>
        new()
        {
            DisplayAppOwnerNameInHeader = DisplayAppOwnerNameInHeader,
            Source = Source,
            Size = Size,
        };
}
