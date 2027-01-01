using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.AppMetadataContactPoint"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class AppMetadataContactPoint
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public AppMetadataContactPoint() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new AppMetadataContactPoint(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public AppMetadataContactPoint(AppMetadataContactPoint original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Category = original.Category;
        Email = original.Email;
        Telephone = original.Telephone;
        ContactPage = original.ContactPage;
    }

    /// <inheritdoc cref="StorageModels.AppMetadataContactPoint.Category"/>
    public required string? Category { get; init; }

    /// <inheritdoc cref="StorageModels.AppMetadataContactPoint.Email"/>
    public required string? Email { get; init; }

    /// <inheritdoc cref="StorageModels.AppMetadataContactPoint.Telephone"/>
    public required string? Telephone { get; init; }

    /// <inheritdoc cref="StorageModels.AppMetadataContactPoint.ContactPage"/>
    public required string? ContactPage { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static AppMetadataContactPoint? From(StorageModels.AppMetadataContactPoint? legacy) =>
        legacy is null
            ? null
            : new AppMetadataContactPoint
            {
                Category = legacy.Category,
                Email = legacy.Email,
                Telephone = legacy.Telephone,
                ContactPage = legacy.ContactPage,
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.AppMetadataContactPoint ToLegacy() =>
        new()
        {
            Category = Category,
            Email = Email,
            Telephone = Telephone,
            ContactPage = ContactPage,
        };
}
