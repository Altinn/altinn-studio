using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.PartyTypesAllowed"/>, part of <see cref="ApplicationMetadata"/>.
/// When the file sets no party type, every party can instantiate the app, so every property is then true. The copy
/// keeps what the file says, which the copy constructor and <see cref="ToLegacy"/> pass on.
/// </summary>
public sealed class PartyTypesAllowed
{
    private readonly bool _bankruptcyEstate;
    private readonly bool _organization;
    private readonly bool _person;
    private readonly bool _subUnit;

    // Whether the file sets no party type, so every party can instantiate. Only From sets it; a copy made in code
    // leaves it null, and the getters then check the four values.
    private readonly bool? _allFalse;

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
        _bankruptcyEstate = original._bankruptcyEstate;
        _organization = original._organization;
        _person = original._person;
        _subUnit = original._subUnit;
    }

    [SetsRequiredMembers]
    private PartyTypesAllowed(StorageModels.PartyTypesAllowed legacy)
    {
        _bankruptcyEstate = legacy.BankruptcyEstate;
        _organization = legacy.Organisation;
        _person = legacy.Person;
        _subUnit = legacy.SubUnit;
        _allFalse = AllFalse();
    }

    /// <summary>
    /// Whether bankruptcy estates can instantiate the app. True when the file sets no party type, since then every
    /// party can; <see cref="ToLegacy"/> keeps what the file says.
    /// </summary>
    public required bool BankruptcyEstate
    {
        get => _bankruptcyEstate || (_allFalse ?? AllFalse());
        init => _bankruptcyEstate = value;
    }

    /// <summary>
    /// Whether organizations can instantiate the app. Storage spells the property with an s. True when the file sets
    /// no party type, since then every party can; <see cref="ToLegacy"/> keeps what the file says.
    /// </summary>
    public required bool Organization
    {
        get => _organization || (_allFalse ?? AllFalse());
        init => _organization = value;
    }

    /// <summary>
    /// Whether persons can instantiate the app. True when the file sets no party type, since then every party can;
    /// <see cref="ToLegacy"/> keeps what the file says.
    /// </summary>
    public required bool Person
    {
        get => _person || (_allFalse ?? AllFalse());
        init => _person = value;
    }

    /// <summary>
    /// Whether sub units can instantiate the app. True when the file sets no party type, since then every party can;
    /// <see cref="ToLegacy"/> keeps what the file says.
    /// </summary>
    public required bool SubUnit
    {
        get => _subUnit || (_allFalse ?? AllFalse());
        init => _subUnit = value;
    }

    private bool AllFalse() => !_bankruptcyEstate && !_organization && !_person && !_subUnit;

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static PartyTypesAllowed? From(StorageModels.PartyTypesAllowed? legacy) =>
        legacy is null ? null : new PartyTypesAllowed(legacy);

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.PartyTypesAllowed ToLegacy() =>
        new()
        {
            BankruptcyEstate = _bankruptcyEstate,
            Organisation = _organization,
            Person = _person,
            SubUnit = _subUnit,
        };
}
