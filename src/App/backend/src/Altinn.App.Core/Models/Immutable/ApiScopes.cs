using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.ApiScopes"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class ApiScopes
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public ApiScopes() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new ApiScopes(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public ApiScopes(ApiScopes original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Read = original.Read;
        Write = original.Write;
        ErrorMessageTextResourceKey = original.ErrorMessageTextResourceKey;
    }

    /// <inheritdoc cref="StorageModels.ApiScopes.Read"/>
    public required string? Read { get; init; }

    /// <inheritdoc cref="StorageModels.ApiScopes.Write"/>
    public required string? Write { get; init; }

    /// <inheritdoc cref="StorageModels.ApiScopes.ErrorMessageTextResourceKey"/>
    public required string? ErrorMessageTextResourceKey { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static ApiScopes? From(StorageModels.ApiScopes? legacy) =>
        legacy is null
            ? null
            : new ApiScopes
            {
                Read = legacy.Read,
                Write = legacy.Write,
                ErrorMessageTextResourceKey = legacy.ErrorMessageTextResourceKey,
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.ApiScopes ToLegacy() =>
        new()
        {
            Read = Read,
            Write = Write,
            ErrorMessageTextResourceKey = ErrorMessageTextResourceKey,
        };
}
