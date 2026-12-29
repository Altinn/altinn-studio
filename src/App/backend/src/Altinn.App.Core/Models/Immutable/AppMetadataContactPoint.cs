using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.AppMetadataContactPoint"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class AppMetadataContactPoint
{
    private AppMetadataContactPoint(StorageModels.AppMetadataContactPoint legacy)
    {
        Category = legacy.Category;
        Email = legacy.Email;
        Telephone = legacy.Telephone;
        ContactPage = legacy.ContactPage;
    }

    /// <inheritdoc cref="StorageModels.AppMetadataContactPoint.Category"/>
    public string? Category { get; }

    /// <inheritdoc cref="StorageModels.AppMetadataContactPoint.Email"/>
    public string? Email { get; }

    /// <inheritdoc cref="StorageModels.AppMetadataContactPoint.Telephone"/>
    public string? Telephone { get; }

    /// <inheritdoc cref="StorageModels.AppMetadataContactPoint.ContactPage"/>
    public string? ContactPage { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static AppMetadataContactPoint? From(StorageModels.AppMetadataContactPoint? legacy) =>
        legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.AppMetadataContactPoint ToLegacy() =>
        new()
        {
            Category = Category,
            Email = Email,
            Telephone = Telephone,
            ContactPage = ContactPage,
        };
}
