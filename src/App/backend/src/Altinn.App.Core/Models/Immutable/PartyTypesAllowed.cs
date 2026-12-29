using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.PartyTypesAllowed"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class PartyTypesAllowed
{
    private PartyTypesAllowed(StorageModels.PartyTypesAllowed legacy)
    {
        BankruptcyEstate = legacy.BankruptcyEstate;
        Organisation = legacy.Organisation;
        Person = legacy.Person;
        SubUnit = legacy.SubUnit;
    }

    /// <inheritdoc cref="StorageModels.PartyTypesAllowed.BankruptcyEstate"/>
    public bool BankruptcyEstate { get; }

    /// <inheritdoc cref="StorageModels.PartyTypesAllowed.Organisation"/>
    public bool Organisation { get; }

    /// <inheritdoc cref="StorageModels.PartyTypesAllowed.Person"/>
    public bool Person { get; }

    /// <inheritdoc cref="StorageModels.PartyTypesAllowed.SubUnit"/>
    public bool SubUnit { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static PartyTypesAllowed? From(StorageModels.PartyTypesAllowed? legacy) =>
        legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.PartyTypesAllowed ToLegacy() =>
        new()
        {
            BankruptcyEstate = BankruptcyEstate,
            Organisation = Organisation,
            Person = Person,
            SubUnit = SubUnit,
        };
}
