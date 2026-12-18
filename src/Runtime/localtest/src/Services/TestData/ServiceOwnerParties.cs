using Altinn.Platform.Register.Enums;
using Altinn.Platform.Register.Models;
using LocalTest.Clients.CdnAltinnOrgs;

namespace LocalTest.Services.TestData;

/// <summary>
/// Gives every service owner in the CDN's list a party, so that an app can look up the party of the service owner it
/// acts as, whatever test data is in use.
/// </summary>
public static class ServiceOwnerParties
{
    /// <summary>
    /// Adds an organization for each service owner that the test data has none for, and a party for each one that the
    /// test data has no party for. A service owner's party ID is its organization number, which no test data uses, so
    /// the ID stays the same between runs.
    /// </summary>
    public static void AddTo(TestDataModel model, CdnOrgs orgs)
    {
        var orgNumbersWithParty = model
            .Register.Party.Values.Select(party => party.OrgNumber)
            .Where(orgNumber => !string.IsNullOrEmpty(orgNumber))
            .ToHashSet();

        foreach (var (code, org) in orgs.Orgs ?? [])
        {
            string? orgNumber = org?.Orgnr;
            if (string.IsNullOrEmpty(orgNumber))
            {
                continue;
            }

            string name = org!.Name?.Nb ?? org.Name?.Nn ?? org.Name?.En ?? code;
            model.Register.Org.TryAdd(orgNumber, new Organization { OrgNumber = orgNumber, Name = name });

            if (
                !int.TryParse(orgNumber, out int partyId)
                || orgNumbersWithParty.Contains(orgNumber)
                || model.Register.Party.ContainsKey(partyId.ToString())
            )
            {
                continue;
            }

            model.Register.Party[partyId.ToString()] = new Party
            {
                PartyId = partyId,
                PartyUuid = Guid.Parse($"00000000-0000-0000-0000-{partyId:D12}"),
                PartyTypeName = PartyType.Organisation,
                OrgNumber = orgNumber,
                Name = name,
                IsDeleted = false,
            };
            model.Register.OrgUnits.TryAdd(partyId.ToString(), new TestDataOrgUnit(partyId, orgNumber, null, null));
            orgNumbersWithParty.Add(orgNumber);
        }
    }
}
