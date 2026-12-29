using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.PartyTypesAllowed"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class PartyTypesAllowed
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public PartyTypesAllowed() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new PartyTypesAllowed(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public PartyTypesAllowed(PartyTypesAllowed original)
    {
        ArgumentNullException.ThrowIfNull(original);
        BankruptcyEstate = original.BankruptcyEstate;
        Organization = original.Organization;
        Person = original.Person;
        SubUnit = original.SubUnit;
    }

    /// <inheritdoc cref="StorageModels.PartyTypesAllowed.BankruptcyEstate"/>
    public required bool BankruptcyEstate { get; init; }

    /// <summary>
    /// Whether organizations can instantiate the app. Storage spells the property with an s.
    /// </summary>
    public required bool Organization { get; init; }

    /// <inheritdoc cref="StorageModels.PartyTypesAllowed.Person"/>
    public required bool Person { get; init; }

    /// <inheritdoc cref="StorageModels.PartyTypesAllowed.SubUnit"/>
    public required bool SubUnit { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static PartyTypesAllowed? From(StorageModels.PartyTypesAllowed? legacy) =>
        legacy is null
            ? null
            : new PartyTypesAllowed
            {
                BankruptcyEstate = legacy.BankruptcyEstate,
                Organization = legacy.Organisation,
                Person = legacy.Person,
                SubUnit = legacy.SubUnit,
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.PartyTypesAllowed ToLegacy() =>
        new()
        {
            BankruptcyEstate = BankruptcyEstate,
            Organisation = Organization,
            Person = Person,
            SubUnit = SubUnit,
        };
}
