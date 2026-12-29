using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.ApiScopes"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class ApiScopes
{
    private ApiScopes(StorageModels.ApiScopes legacy)
    {
        Read = legacy.Read;
        Write = legacy.Write;
        ErrorMessageTextResourceKey = legacy.ErrorMessageTextResourceKey;
    }

    /// <inheritdoc cref="StorageModels.ApiScopes.Read"/>
    public string? Read { get; }

    /// <inheritdoc cref="StorageModels.ApiScopes.Write"/>
    public string? Write { get; }

    /// <inheritdoc cref="StorageModels.ApiScopes.ErrorMessageTextResourceKey"/>
    public string? ErrorMessageTextResourceKey { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static ApiScopes? From(StorageModels.ApiScopes? legacy) => legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.ApiScopes ToLegacy() =>
        new()
        {
            Read = Read,
            Write = Write,
            ErrorMessageTextResourceKey = ErrorMessageTextResourceKey,
        };
}
