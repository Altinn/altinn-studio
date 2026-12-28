namespace Altinn.App.Core.Constants;

/// <summary>
/// The types of the claims Altinn Authentication puts in the tokens an app receives, such as the user's id. The
/// libraries read them to make <see cref="Features.Auth.Authenticated"/>, through which apps read the caller.
/// </summary>
internal static class AltinnClaimTypes
{
    /// <summary>The user's id.</summary>
    public const string UserId = "urn:altinn:userid";

    /// <summary>The user's username, for a user who has one.</summary>
    public const string UserName = "urn:altinn:username";

    /// <summary>The party id of the user or organization the token is for.</summary>
    public const string PartyId = "urn:altinn:partyid";

    /// <summary>The authentication level, from 0 to 4.</summary>
    public const string AuthenticationLevel = "urn:altinn:authlevel";

    /// <summary>How the user or system authenticated, such as <c>BankID</c> or <c>maskinporten</c>.</summary>
    public const string AuthenticationMethod = "urn:altinn:authenticatemethod";

    /// <summary>The short name of a service owner, such as <c>ttd</c>.</summary>
    public const string Org = "urn:altinn:org";

    /// <summary>The organization number of an organization.</summary>
    public const string OrgNumber = "urn:altinn:orgNumber";
}
