using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.Studio.Preview.AppApi;

/// <summary>
/// The user who uses the app in preview, and the parties they can act for: themself, as the same person Designer's
/// preview used, an organization, its subunit, or a bankruptcy estate. Each session acts for one of them, which Studio
/// chooses.
/// </summary>
internal static class MockUser
{
    /// <summary>The user's own party. Studio's frontend links to instances of it.</summary>
    public const int PartyId = 51001;

    /// <summary>The organization's party.</summary>
    public const int OrganizationPartyId = 51002;

    /// <summary>The party of the organization's subunit.</summary>
    public const int SubunitPartyId = 51003;

    /// <summary>The bankruptcy estate's party.</summary>
    public const int BankruptcyEstatePartyId = 51004;

    public const int UserId = 1024;
    private const string Name = "Test Testesen";
    private const string UserName = "previewUser";
    private const string Email = "testesen@example.com";
    private const string MobileNumber = "87654321";

    /// <summary>
    /// A synthetic national identity number, as the national register's test data has them: the month is 80 higher
    /// than a real one, so no real person has it.
    /// </summary>
    private const string Ssn = "17858940095";

    private static readonly string[] s_partyTypes = ["bankruptcyEstate", "organisation", "person", "subUnit"];

    /// <summary>
    /// The organizations, with synthetic organization numbers, which start with 3, as in the register's test data. The
    /// unit type tells the app library which party type each is: a subunit's is <c>BEDR</c>, a bankruptcy estate's
    /// <c>KBO</c>, and any other is a main unit's.
    /// </summary>
    private static readonly Dictionary<int, TestOrganization> s_organizations = new()
    {
        [OrganizationPartyId] = new("314752007", "Testbedrift AS", "AS", "organisation"),
        [SubunitPartyId] = new("314752015", "Testbedrift AS avd. Oslo", "BEDR", "subUnit"),
        [BankruptcyEstatePartyId] = new(
            "314752023",
            "Konkursbo etter Gammel Testbedrift AS",
            "KBO",
            "bankruptcyEstate"
        ),
    };

    /// <summary>The parties the user may act for, whichever the session acts for.</summary>
    public static IReadOnlyList<int> PartyIds { get; } =
    [PartyId, OrganizationPartyId, SubunitPartyId, BankruptcyEstatePartyId];

    public static string Id => UserId.ToString(CultureInfo.InvariantCulture);

    /// <summary>The party the user acts for, as the app frontend's <c>IParty</c>.</summary>
    public static JsonObject SelectedParty(int partyId)
    {
        JsonObject party = Party(partyId);
        party["onlyHierarchyElementWithNoAccess"] = false;
        return party;
    }

    /// <summary>
    /// The parties the user may act for, as the app lists them, with the subunit under its organization, or only those
    /// <paramref name="include"/> takes. An organization that it doesn't take stays as the parent of a subunit it does.
    /// </summary>
    public static JsonArray Parties(Func<int, bool> include)
    {
        var parties = new JsonArray();
        if (include(PartyId))
        {
            parties.Add(SelectedParty(PartyId));
        }

        if (include(OrganizationPartyId) || include(SubunitPartyId))
        {
            JsonObject organization = SelectedParty(OrganizationPartyId);
            organization["onlyHierarchyElementWithNoAccess"] = !include(OrganizationPartyId);
            organization["childParties"] = include(SubunitPartyId)
                ? new JsonArray(SelectedParty(SubunitPartyId))
                : new JsonArray();
            parties.Add(organization);
        }

        if (include(BankruptcyEstatePartyId))
        {
            parties.Add(SelectedParty(BankruptcyEstatePartyId));
        }

        return parties;
    }

    /// <summary>A party, as an instance's owner names it: one of the organizations, or else the person.</summary>
    public static JsonObject Party(int partyId) =>
        s_organizations.TryGetValue(partyId, out TestOrganization? organization)
            ? new()
            {
                ["partyId"] = partyId,
                ["partyUuid"] = null,
                ["partyTypeName"] = 2, // Organization
                ["ssn"] = null,
                ["orgNumber"] = organization.OrgNumber,
                ["unitType"] = organization.UnitType,
                ["name"] = organization.UnitName,
                ["isDeleted"] = false,
            }
            : new()
            {
                ["partyId"] = partyId,
                ["partyUuid"] = null,
                ["partyTypeName"] = 1, // Person
                ["ssn"] = Ssn,
                ["orgNumber"] = null,
                ["unitType"] = null,
                ["name"] = Name,
                ["isDeleted"] = false,
            };

    public static string? PersonNumber(int partyId) => s_organizations.ContainsKey(partyId) ? null : Ssn;

    public static string? OrganizationNumber(int partyId) => s_organizations.GetValueOrDefault(partyId)?.OrgNumber;

    /// <summary>The party types of an app that names none, which lets any party start it.</summary>
    public static JsonObject PartyTypesThatLetAnyPartyIn() =>
        new()
        {
            ["bankruptcyEstate"] = false,
            ["organisation"] = false,
            ["person"] = false,
            ["subUnit"] = false,
        };

    /// <summary>
    /// Whether an app with the <c>partyTypesAllowed</c> lets the party start it, as the app library decides. An app
    /// that allows no type lets any party start it, and a bankruptcy estate is a main unit too, so an app that allows
    /// organizations lets it start the app.
    /// </summary>
    public static bool MayStart(JsonNode? partyTypesAllowed, int partyId)
    {
        bool Allows(string partyType) => partyTypesAllowed?[partyType]?.GetValueKind() == JsonValueKind.True;
        return !s_partyTypes.Any(Allows)
            || Allows(s_organizations.GetValueOrDefault(partyId)?.PartyType ?? "person")
            || (partyId == BankruptcyEstatePartyId && Allows("organisation"));
    }

    /// <summary>The user, as the app frontend's <c>IProfile</c>.</summary>
    public static JsonObject Profile(string language) =>
        new()
        {
            ["userId"] = UserId,
            ["userName"] = UserName,
            ["phoneNumber"] = MobileNumber,
            ["email"] = Email,
            ["partyId"] = PartyId,
            ["party"] = SelectedParty(PartyId),
            ["userType"] = 1,
            ["profileSettingPreference"] = new JsonObject
            {
                ["language"] = language,
                ["preSelectedPartyId"] = 0,
                ["doNotPromptForParty"] = true,
            },
        };

    /// <summary>
    /// The user's profile, with the names the app library's prefill reads in it, as <c>UserProfile.Party.Name</c>.
    /// </summary>
    public static JsonObject ProfileForPrefill() =>
        new()
        {
            ["UserId"] = UserId,
            ["UserName"] = UserName,
            ["PhoneNumber"] = MobileNumber,
            ["Email"] = Email,
            ["PartyId"] = PartyId,
            ["UserType"] = 1,
            ["Party"] = new JsonObject
            {
                ["PartyId"] = PartyId,
                ["PartyTypeName"] = 1, // Person
                ["OrgNumber"] = null,
                ["SSN"] = Ssn,
                ["UnitType"] = null,
                ["Name"] = Name,
                ["IsDeleted"] = false,
                ["OnlyHierarchyElementWithNoAccess"] = false,
                ["Person"] = Person(),
                ["Organization"] = null,
            },
            ["ProfileSettingPreference"] = new JsonObject
            {
                ["Language"] = "nb",
                ["PreSelectedPartyId"] = 0,
                ["DoNotPromptForParty"] = true,
            },
        };

    /// <summary>
    /// The person a party is, as the national register has them, with the names the app library's prefill reads.
    /// <c>null</c> for an organization.
    /// </summary>
    public static JsonObject? PersonForPrefill(int partyId) => s_organizations.ContainsKey(partyId) ? null : Person();

    /// <summary>
    /// The organization a party is, as the organization register has it, with the names the app library's prefill
    /// reads. <c>null</c> for the person.
    /// </summary>
    public static JsonObject? OrganizationForPrefill(int partyId) =>
        s_organizations.TryGetValue(partyId, out TestOrganization? organization)
            ? new()
            {
                ["OrgNumber"] = organization.OrgNumber,
                ["Name"] = organization.UnitName,
                ["UnitType"] = organization.UnitType,
                ["TelephoneNumber"] = "22222222",
                ["MobileNumber"] = "99999999",
                ["FaxNumber"] = null,
                ["EMailAddress"] = "post@example.com",
                ["InternetAddress"] = "https://example.com",
                ["MailingAddress"] = "Postboks 1 0101 Oslo",
                ["MailingPostalCode"] = "0101",
                ["MailingPostalCity"] = "Oslo",
                ["BusinessAddress"] = "Testgata 2 0150 Oslo",
                ["BusinessPostalCode"] = "0150",
                ["BusinessPostalCity"] = "Oslo",
            }
            : null;

    private static JsonObject Person() =>
        new()
        {
            ["SSN"] = Ssn,
            ["Name"] = Name,
            ["FirstName"] = "Test",
            ["MiddleName"] = null,
            ["LastName"] = "Testesen",
            ["TelephoneNumber"] = "12345678",
            ["MobileNumber"] = MobileNumber,
            ["MailingAddress"] = "Testveien 1 0150 Oslo",
            ["MailingPostalCode"] = "0150",
            ["MailingPostalCity"] = "Oslo",
            ["AddressMunicipalNumber"] = "0301",
            ["AddressMunicipalName"] = "Oslo",
            ["AddressStreetName"] = "Testveien",
            ["AddressHouseNumber"] = "1",
            ["AddressHouseLetter"] = null,
            ["AddressPostalCode"] = "0150",
            ["AddressCity"] = "Oslo",
        };

    /// <summary>An organization the user may act for, with its party type as an app's <c>partyTypesAllowed</c> names it.</summary>
    private sealed record TestOrganization(string OrgNumber, string UnitName, string UnitType, string PartyType);
}
