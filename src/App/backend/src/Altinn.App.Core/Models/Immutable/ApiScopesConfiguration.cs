using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.ApiScopesConfiguration"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class ApiScopesConfiguration
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public ApiScopesConfiguration() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new ApiScopesConfiguration(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public ApiScopesConfiguration(ApiScopesConfiguration original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Users = original.Users;
        ServiceOwners = original.ServiceOwners;
        ErrorMessageTextResourceKey = original.ErrorMessageTextResourceKey;
    }

    /// <inheritdoc cref="StorageModels.ApiScopesConfiguration.Users"/>
    public required ApiScopes? Users { get; init; }

    /// <inheritdoc cref="StorageModels.ApiScopesConfiguration.ServiceOwners"/>
    public required ApiScopes? ServiceOwners { get; init; }

    /// <inheritdoc cref="StorageModels.ApiScopesConfiguration.ErrorMessageTextResourceKey"/>
    public required string? ErrorMessageTextResourceKey { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static ApiScopesConfiguration? From(StorageModels.ApiScopesConfiguration? legacy) =>
        legacy is null
            ? null
            : new ApiScopesConfiguration
            {
                Users = ApiScopes.From(legacy.Users),
                ServiceOwners = ApiScopes.From(legacy.ServiceOwners),
                ErrorMessageTextResourceKey = legacy.ErrorMessageTextResourceKey,
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.ApiScopesConfiguration ToLegacy() =>
        new()
        {
            Users = Users?.ToLegacy(),
            ServiceOwners = ServiceOwners?.ToLegacy(),
            ErrorMessageTextResourceKey = ErrorMessageTextResourceKey,
        };
}
