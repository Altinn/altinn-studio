using System.Diagnostics.CodeAnalysis;
using AppModels = Altinn.App.Core.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="AppModels.OnProcessEnd"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class OnProcessEnd
{
    private OnProcessEnd(AppModels.OnProcessEnd legacy)
    {
        Confirm = legacy.Confirm;
    }

    /// <inheritdoc cref="AppModels.OnProcessEnd.Confirm"/>
    public bool Confirm { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static OnProcessEnd? From(AppModels.OnProcessEnd? legacy) => legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal AppModels.OnProcessEnd ToLegacy() => new() { Confirm = Confirm };
}
