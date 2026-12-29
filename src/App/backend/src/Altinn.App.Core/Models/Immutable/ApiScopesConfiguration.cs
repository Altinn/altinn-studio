using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.ApiScopesConfiguration"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class ApiScopesConfiguration
{
    private ApiScopesConfiguration(StorageModels.ApiScopesConfiguration legacy)
    {
        Users = ApiScopes.From(legacy.Users);
        ServiceOwners = ApiScopes.From(legacy.ServiceOwners);
        ErrorMessageTextResourceKey = legacy.ErrorMessageTextResourceKey;
    }

    /// <inheritdoc cref="StorageModels.ApiScopesConfiguration.Users"/>
    public ApiScopes? Users { get; }

    /// <inheritdoc cref="StorageModels.ApiScopesConfiguration.ServiceOwners"/>
    public ApiScopes? ServiceOwners { get; }

    /// <inheritdoc cref="StorageModels.ApiScopesConfiguration.ErrorMessageTextResourceKey"/>
    public string? ErrorMessageTextResourceKey { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static ApiScopesConfiguration? From(StorageModels.ApiScopesConfiguration? legacy) =>
        legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.ApiScopesConfiguration ToLegacy() =>
        new()
        {
            Users = Users?.ToLegacy(),
            ServiceOwners = ServiceOwners?.ToLegacy(),
            ErrorMessageTextResourceKey = ErrorMessageTextResourceKey,
        };
}
