namespace Altinn.App.Core.Constants;

/// <summary>
/// The types of the claims Altinn Authentication puts in the tokens an app receives, such as the user's id. Read the
/// caller through <see cref="Features.Auth.IAuthenticationContext"/> where you can. These are for code that reads or
/// writes the claims themselves, such as a test that makes a principal.
/// </summary>
public static class AltinnClaimTypes
{
    /// <summary>The user's id.</summary>
    public const string UserId = "urn:altinn:userid";

    /// <summary>The user's username, for a user who has one.</summary>
    public const string UserName = "urn:altinn:username";

    /// <summary>The party id of the user or organisation the token is for.</summary>
    public const string PartyId = "urn:altinn:partyid";

    /// <summary>The party id of the party the user represents.</summary>
    public const string RepresentingPartyId = "urn:altinn:representingpartyid";

    /// <summary>The authentication level, from 0 to 4.</summary>
    public const string AuthenticationLevel = "urn:altinn:authlevel";

    /// <summary>How the user or system authenticated, such as <c>BankID</c> or <c>maskinporten</c>.</summary>
    public const string AuthenticationMethod = "urn:altinn:authenticatemethod";

    /// <summary>The short name of a service owner, such as <c>ttd</c>.</summary>
    public const string Org = "urn:altinn:org";

    /// <summary>The organisation number of an organisation.</summary>
    public const string OrgNumber = "urn:altinn:orgNumber";
}
