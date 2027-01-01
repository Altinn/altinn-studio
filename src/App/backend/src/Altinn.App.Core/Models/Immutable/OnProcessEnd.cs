using System.Diagnostics.CodeAnalysis;
using AppModels = Altinn.App.Core.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="AppModels.OnProcessEnd"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class OnProcessEnd
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public OnProcessEnd() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new OnProcessEnd(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public OnProcessEnd(OnProcessEnd original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Confirm = original.Confirm;
    }

    /// <inheritdoc cref="AppModels.OnProcessEnd.Confirm"/>
    public required bool Confirm { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static OnProcessEnd? From(AppModels.OnProcessEnd? legacy) =>
        legacy is null ? null : new OnProcessEnd { Confirm = legacy.Confirm };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public AppModels.OnProcessEnd ToLegacy() => new() { Confirm = Confirm };
}
