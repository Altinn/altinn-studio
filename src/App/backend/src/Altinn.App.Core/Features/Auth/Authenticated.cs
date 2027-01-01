using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Altinn.Platform.Profile.Models;
using Altinn.Platform.Register.Models;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Features.Auth;

/// <summary>
/// Contains information about the current logged in client/user.
/// Represented as a union/type hierarchy to express which information is available.
/// </summary>
public abstract class Authenticated
{
    /// <summary>
    /// Token issuer
    /// </summary>
    public TokenIssuer TokenIssuer { get; }

    /// <summary>
    /// True if the token is exchanged through Altinn Authentication exchange endpoint
    /// </summary>
    public bool TokenIsExchanged { get; }

    /// <summary>
    /// The scopes of the JWT token
    /// </summary>
    public Scopes Scopes { get; }

    /// <summary>
    /// The client ID from the token (from the client in ID-porten and Maskinporten)
    /// </summary>
    public string? ClientId { get; }

    /// <summary>
    /// The JWT token
    /// </summary>
    public string Token { get; }

    private Authenticated(ref ParseContext context)
    {
        TokenIssuer = context.TokenIssuer;
        TokenIsExchanged = context.IsExchanged;
        Scopes = context.Scopes;
        ClientId = context.ClientIdClaim.IsValidString(out var clientId) ? clientId : null;
        Token = context.TokenStr;
    }

    /// <summary>
    /// Resolves the language for the current authenticated client.
    /// If the client is a user, we will look up the language from the user profile.
    /// In all other cases we default to "nb".
    /// </summary>
    /// <returns></returns>
    public async Task<string> GetLanguage()
    {
        string language = LanguageConst.Nb;

        if (this is not User)
            return language;

        var profile = this switch
        {
            User user => await user.LookupProfile(),
            _ => throw new InvalidOperationException($"Unexpected case: {this.GetType().Name}"),
        };

        if (!string.IsNullOrEmpty(profile.ProfileSettingPreference?.Language))
            language = profile.ProfileSettingPreference.Language;

        return language;
    }

    /// <summary>
    /// The language a request runs in: <paramref name="requestedLanguage"/>, the one the client chose in the app, or
    /// <see cref="GetLanguage()"/> when it chose none. A blank value counts as none.
    /// </summary>
    internal async Task<string> GetLanguage(string? requestedLanguage) =>
        string.IsNullOrWhiteSpace(requestedLanguage) ? await GetLanguage() : requestedLanguage;

    /// <summary>
    /// Type to indicate that the current request is not authenticated.
    /// </summary>
    public sealed class None : Authenticated
    {
        internal None(ref ParseContext context)
            : base(ref context) { }
    }

    /// <summary>
    /// Type to indicate that the current request is authenticated, but we don't know the type of the authentication.
    /// It may be custom for the app.
    /// </summary>
    public sealed class Unknown : Authenticated
    {
        internal Unknown(ref ParseContext context)
            : base(ref context) { }
    }

    /// <summary>
    /// The caller is the app itself — its own machinery (the workflow engine invoking a process callback via
    /// the <c>WorkflowEngineCallback</c> scheme) authenticated by an app-minted token. Carries the app
    /// identity, the client the callback acts for and, when the callback targets a specific instance, the
    /// identifier for that instance.
    /// </summary>
    public sealed class App : Authenticated
    {
        /// <summary>
        /// The app this callback is running as.
        /// </summary>
        public AppIdentifier AppId { get; }

        /// <summary>
        /// The instance the callback targets when it is instance-scoped; otherwise <c>null</c>.
        /// </summary>
        public InstanceIdentifier? InstanceId { get; }

        /// <summary>
        /// The client whose request started the work this callback runs.
        /// </summary>
        public InitiatingClient OnBehalfOf { get; }

        internal App(
            AppIdentifier appId,
            InstanceIdentifier? instanceId,
            InitiatingClient onBehalfOf,
            ref ParseContext context
        )
            : base(ref context)
        {
            AppId = appId;
            InstanceId = instanceId;
            OnBehalfOf = onBehalfOf;
        }
    }

    /// <summary>
    /// The logged in client is a user (e.g. Altinn portal/ID-porten)
    /// </summary>
    public sealed class User : Authenticated
    {
        /// <summary>
        /// User ID
        /// </summary>
        public int UserId { get; }

        /// <summary>
        /// Username of the registered user, only relevant for self-identified/self-registered users.
        /// E.g. BankID doesn't operate based on usernames, so this property would be null in that case.
        /// </summary>
        public string? Username { get; }

        /// <summary>
        /// Party ID
        /// </summary>
        public int UserPartyId { get; }

        /// <summary>
        /// The party the user has selected through party selection
        /// If the current request is related to an active instance, this value is not relevant.
        /// The selected party ID is always whatever the user has selected in the party selection screen.
        /// Party selection is used for instantiating new instances. The selected party ID becomes the instance owner party ID
        /// when instantiating.
        /// </summary>
        public int SelectedPartyId { get; }

        /// <summary>
        /// Authentication level
        /// </summary>
        public int AuthenticationLevel { get; }

        /// <summary>
        /// Method of authentication, e.g. "idporten" or "maskinporten"
        /// </summary>
        public string AuthenticationMethod { get; }

        /// <summary>
        /// True if the user was authenticated through the Altinn portal
        /// </summary>
        public bool InAltinnPortal { get; }

        /// <summary>
        /// True if the user is self-identified/self-registered.
        /// </summary>
        public bool IsSelfIdentified => AuthenticationLevel == 0;

        private Details? _extra;
        private readonly bool _selectionWasUnusable;
        private readonly Func<int, Task<UserProfile?>> _getUserProfile;
        private readonly Func<int, Task<Party?>> _lookupParty;
        private readonly Func<Task<List<Party>?>> _getPartyList;
        private readonly Immutable.ApplicationMetadata _appMetadata;

        internal User(
            int userId,
            string? username,
            int userPartyId,
            int authenticationLevel,
            string authenticationMethod,
            int selectedPartyId,
            bool selectionWasUnusable,
            ref ParseContext context
        )
            : base(ref context)
        {
            UserId = userId;
            Username = username;
            UserPartyId = userPartyId;
            SelectedPartyId = selectedPartyId;
            _selectionWasUnusable = selectionWasUnusable;
            AuthenticationLevel = authenticationLevel;
            AuthenticationMethod = authenticationMethod;
            InAltinnPortal = context.IsInAltinnPortal;
            _getUserProfile = context.GetUserProfile;
            _lookupParty = context.LookupUserParty;
            _getPartyList = context.GetPartyList;
            _appMetadata = context.AppMetadata;
        }

        /// <summary>
        /// Detailed information about a logged in user
        /// </summary>
        /// <param name="UserParty">Party object for the user. This means that the user is currently representing themselves as a person</param>
        /// <param name="SelectedParty">
        ///     Party object for the selected party.
        ///     Selected party and user party will differ when the user has chosen to represent a different entity during party selection (e.g. an organization)
        /// </param>
        /// <param name="Profile">Users profile</param>
        /// <param name="RepresentsSelf">True if the user selected their own party (or made no selection). False when a different party was selected, or when the selection could not be used.</param>
        /// <param name="Parties">List of parties the user can represent</param>
        /// <param name="PartiesAllowedToInstantiate">List of parties the user can instantiate as</param>
        /// <param name="CanRepresent">
        ///     True if the user can represent the selected party. False if the selection could not be used, in which case
        ///     <paramref name="SelectedParty"/> holds the user's own party as a stand-in. Otherwise only set if details were
        ///     loaded with validateSelectedParty set to true.
        /// </param>
        public sealed record Details(
            Party UserParty,
            Party SelectedParty,
            UserProfile Profile,
            bool RepresentsSelf,
            IReadOnlyList<Party> Parties,
            IReadOnlyList<Party> PartiesAllowedToInstantiate,
            bool? CanRepresent = null
        )
        {
            /// <summary>
            /// Check if the user can represent a party.
            /// </summary>
            /// <param name="partyId">Party ID</param>
            /// <returns></returns>
            public bool CanRepresentParty(int partyId)
            {
                if (partyId == UserParty.PartyId || partyId == SelectedParty.PartyId)
                    return true;

                var partiesToCheck = new Queue<Party>(Parties);
                while (partiesToCheck.Count > 0)
                {
                    var party = partiesToCheck.Dequeue();
                    if (party.PartyId == partyId && !party.OnlyHierarchyElementWithNoAccess)
                        return true;

                    if (party.ChildParties is not null)
                    {
                        foreach (var childParty in party.ChildParties)
                            partiesToCheck.Enqueue(childParty);
                    }
                }

                return false;
            }

            /// <summary>
            /// Checks if the current user can instantiate a specific party by ID.
            /// </summary>
            /// <param name="partyId">Party ID</param>
            /// <returns></returns>
            public bool CanInstantiateAsParty(int partyId) =>
                PartyListHelper.ContainsPartyWithAccess(PartiesAllowedToInstantiate, partyId);
        }

        /// <summary>
        /// Lookup the party for the selected party ID.
        /// </summary>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException">If the party couldn't be resolved</exception>
        public async Task<Party> LookupSelectedParty() =>
            // LoadDetails may have cached the user's own party as a stand-in for an unusable selection
            (_extra?.SelectedParty is { } party && party.PartyId == SelectedPartyId ? party : null)
            ?? await _lookupParty(SelectedPartyId)
            ?? throw new InvalidOperationException($"Could not load party for selected party ID: {SelectedPartyId}");

        /// <summary>
        /// Lookup the user profile for the current user.
        /// </summary>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException"></exception>
        public async Task<UserProfile> LookupProfile() =>
            _extra?.Profile
            ?? await _getUserProfile(UserId)
            ?? throw new InvalidOperationException("Could not get user profile while getting user context");

        /// <summary>
        /// Load the details for the current user.
        /// </summary>
        /// <param name="validateSelectedParty">If true, will verify that the logged in user has access to the selected party</param>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException">Thrown if the user doesn't have access to the selected party</exception>
        public async Task<Details> LoadDetails(bool validateSelectedParty = false)
        {
            if (_extra is not null)
                return _extra;

            var userProfile =
                await _getUserProfile(UserId)
                ?? throw new AuthenticationContextException($"Could not get user profile for logged in user: {UserId}");
            if (userProfile.Party is null)
                throw new AuthenticationContextException($"Could not get user party from profile for user: {UserId}");

            var lookupPartyTask =
                SelectedPartyId == userProfile.PartyId
                    ? Task.FromResult((Party?)userProfile.Party)
                    : _lookupParty(SelectedPartyId);
            var partiesTask = _getPartyList();
            await Task.WhenAll(lookupPartyTask, partiesTask);

            var partyList = await partiesTask;
            var parties = partyList ?? [];
            if (parties.Count == 0)
                parties.Add(userProfile.Party);

            var selectedParty = await lookupPartyTask;
            var selectionUnusable = _selectionWasUnusable || selectedParty is null;
            selectedParty ??= userProfile.Party;

            var representsSelf = !selectionUnusable && SelectedPartyId == userProfile.PartyId;
            bool? canRepresent = null;
            if (selectionUnusable)
                canRepresent = false;
            else if (representsSelf)
                canRepresent = true;
            // The selected party must either be the profile/default party or a party in the user's party list.
            // If the list could not be loaded, it stays unvalidated.
            else if (validateSelectedParty && partyList is not null)
                canRepresent = PartyListHelper.ContainsPartyWithAccess(partyList, SelectedPartyId);

            // The public InstantiationHelper takes the Storage type
            var partiesAllowedToInstantiate = InstantiationHelper.FilterPartiesByAllowedPartyTypes(
                parties,
                _appMetadata.PartyTypesAllowed?.ToLegacy()
            );

            _extra = new Details(
                userProfile.Party,
                selectedParty,
                userProfile,
                representsSelf,
                parties,
                partiesAllowedToInstantiate,
                canRepresent
            );
            return _extra;
        }
    }

    /// <summary>
    /// The logged in client is an organization (but they have not authenticated as an Altinn service owner).
    /// Authentication has been done through Maskinporten.
    /// </summary>
    public sealed class Org : Authenticated
    {
        /// <summary>
        /// Organization number
        /// </summary>
        public string OrgNo { get; }

        /// <summary>
        /// Authentication level
        /// </summary>
        public int AuthenticationLevel { get; }

        /// <summary>
        /// Method of authentication, e.g. "idporten" or "maskinporten"
        /// </summary>
        public string AuthenticationMethod { get; }

        private readonly Func<string, Task<Party>> _lookupParty;
        private readonly Immutable.ApplicationMetadata _appMetadata;

        internal Org(string orgNo, int authenticationLevel, string authenticationMethod, ref ParseContext context)
            : base(ref context)
        {
            OrgNo = orgNo;
            AuthenticationLevel = authenticationLevel;
            AuthenticationMethod = authenticationMethod;
            _lookupParty = context.LookupOrgParty;
            _appMetadata = context.AppMetadata;
        }

        /// <summary>
        /// Detailed information about an organization
        /// </summary>
        /// <param name="Party">Party of the org</param>
        /// <param name="CanInstantiate">True if the org can instantiate applications</param>
        public sealed record Details(Party Party, bool CanInstantiate);

        /// <summary>
        /// Load the details for the current organization.
        /// </summary>
        /// <returns>Details</returns>
        public async Task<Details> LoadDetails()
        {
            var party = await _lookupParty(OrgNo);

            var canInstantiate = InstantiationHelper.IsPartyAllowedToInstantiate(
                party,
                _appMetadata.PartyTypesAllowed?.ToLegacy()
            );

            return new Details(party, canInstantiate);
        }
    }

    /// <summary>
    /// The logged in client is an Altinn service owner (i.e. they have the "urn:altinn:org" claim).
    /// The service owner may or may not own the current app.
    /// </summary>
    public sealed class ServiceOwner : Authenticated
    {
        /// <summary>
        /// Organization/service owner name
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Organization number
        /// </summary>
        public string OrgNo { get; }

        /// <summary>
        /// Authentication level
        /// </summary>
        public int AuthenticationLevel { get; }

        /// <summary>
        /// Method of authentication, e.g. "idporten" or "maskinporten"
        /// </summary>
        public string AuthenticationMethod { get; }

        private readonly Func<string, Task<Party>> _lookupParty;

        internal ServiceOwner(
            string name,
            string orgNo,
            int authenticationLevel,
            string authenticationMethod,
            ref ParseContext context
        )
            : base(ref context)
        {
            Name = name;
            OrgNo = orgNo;
            AuthenticationLevel = authenticationLevel;
            AuthenticationMethod = authenticationMethod;
            _lookupParty = context.LookupOrgParty;
        }

        /// <summary>
        /// Detailed information about a service owner
        /// </summary>
        /// <param name="Party">Party of the service owner</param>
        public sealed record Details(Party Party);

        /// <summary>
        /// Load the details for the current service owner.
        /// </summary>
        /// <returns>Details</returns>
        public async Task<Details> LoadDetails()
        {
            var party = await _lookupParty(OrgNo);
            return new Details(party);
        }
    }

    /// <summary>
    /// The logged in client is a system user.
    /// System users authenticate through Maskinporten.
    /// The caller is the system, which impersonates the system user (which represents the organization/owner of the user).
    /// </summary>
    public sealed class SystemUser : Authenticated
    {
        /// <summary>
        /// System user ID
        /// </summary>
        public IReadOnlyList<Guid> SystemUserId { get; }

        /// <summary>
        /// Organization number of the system user
        /// </summary>
        public OrganizationNumber SystemUserOrgNr { get; }

        /// <summary>
        /// Organization number of the supplier system
        /// </summary>
        public OrganizationNumber SupplierOrgNr { get; }

        /// <summary>
        /// System ID
        /// </summary>
        public string SystemId { get; }

        /// <summary>
        /// Authentication level
        /// </summary>
        public int AuthenticationLevel { get; }

        /// <summary>
        /// Method of authentication
        /// </summary>
        public string AuthenticationMethod { get; }

        private readonly Func<string, Task<Party>> _lookupParty;
        private readonly Immutable.ApplicationMetadata _appMetadata;

        internal SystemUser(
            IReadOnlyList<Guid> systemUserId,
            OrganizationNumber systemUserOrgNr,
            OrganizationNumber supplierOrgNr,
            string systemId,
            int? authenticationLevel,
            string? authenticationMethod,
            ref ParseContext context
        )
            : base(ref context)
        {
            SystemUserId = systemUserId;
            SystemUserOrgNr = systemUserOrgNr;
            SupplierOrgNr = supplierOrgNr;
            SystemId = systemId;
            // System user tokens can either be raw Maskinporten or exchanged atm.
            // If the token is not exchanged, we don't have these claims and so we default to what altinn-authentication currently does.
            AuthenticationLevel = authenticationLevel ?? 3;
            AuthenticationMethod = authenticationMethod ?? "maskinporten";
            _lookupParty = context.LookupOrgParty;
            _appMetadata = context.AppMetadata;
        }

        /// <summary>
        /// Detailed information about a system user
        /// </summary>
        /// <param name="Party">Party of the system user</param>
        /// <param name="CanInstantiate">True if the system user can instantiate applications</param>
        public sealed record Details(Party Party, bool CanInstantiate);

        /// <summary>
        /// Load the details for the current system user.
        /// </summary>
        /// <returns>Details</returns>
        public async Task<Details> LoadDetails()
        {
            var party = await _lookupParty(SystemUserOrgNr.Get(OrganizationNumberFormat.Local));

            var canInstantiate = InstantiationHelper.IsPartyAllowedToInstantiate(
                party,
                _appMetadata.PartyTypesAllowed?.ToLegacy()
            );

            return new Details(party, canInstantiate);
        }
    }

    internal delegate Authenticated Parser(
        string tokenStr,
        JwtSecurityToken? parsedToken,
        bool isAuthenticated,
        Immutable.ApplicationMetadata appMetadata,
        Func<IReadOnlyList<string>> getSelectedPartyCookieValues,
        Func<int, Task<UserProfile?>> getUserProfile,
        Func<int, Task<Party?>> lookupUserParty,
        Func<string, Task<Party>> lookupOrgParty,
        Func<Task<List<Party>?>> getPartyList
    );

    internal static Authenticated FromOldLocalTest(
        string tokenStr,
        JwtSecurityToken? parsedToken,
        bool isAuthenticated,
        Immutable.ApplicationMetadata appMetadata,
        Func<IReadOnlyList<string>> getSelectedPartyCookieValues,
        Func<int, Task<UserProfile?>> getUserProfile,
        Func<int, Task<Party?>> lookupUserParty,
        Func<string, Task<Party>> lookupOrgParty,
        Func<Task<List<Party>?>> getPartyList
    )
    {
        var context = new ParseContext(
            tokenStr,
            isAuthenticated,
            appMetadata,
            getSelectedPartyCookieValues,
            getUserProfile,
            lookupUserParty,
            lookupOrgParty,
            getPartyList
        );
        if (!context.IsAuthenticated)
            return new None(ref context);

        JwtSecurityToken token;
        if (parsedToken is null)
        {
            var handler = new JwtSecurityTokenHandler();
            token = handler.ReadJwtToken(tokenStr);
        }
        else
            token = parsedToken;

        context.ReadClaims(token);

        context.TokenIssuer = context.OrgNoClaim.Exists ? TokenIssuer.Maskinporten : TokenIssuer.Altinn;
        context.IsExchanged =
            context.TokenIssuer == TokenIssuer.Maskinporten || context.TokenIssuer == TokenIssuer.IDporten;
        context.Scopes = context.ScopeClaim.IsValidString(out var scopeClaimValue)
            ? new Scopes(scopeClaimValue)
            : new Scopes(null);
        context.IsInAltinnPortal = context.UserIdClaim.Exists;

        int? partyId = null;
        if (context.PartyIdClaim.Exists)
        {
            if (!context.PartyIdClaim.IsValidInt(out var partyIdClaimValue))
                throw new AuthenticationContextException(
                    $"Invalid party ID claim value for token: {context.PartyIdClaim.Value}"
                );
            partyId = partyIdClaimValue;
        }

        int authLevel;
        if (context.AuthorizationDetailsClaim.Exists)
        {
            return NewSystemUser(ref context);
        }
        else if (context.OrgClaim.Exists)
        {
            if (!context.OrgClaim.IsValidString(out var orgClaimValue))
                throw new AuthenticationContextException(
                    $"Invalid org claim for service owner token: {context.OrgClaim.Value}"
                );

            // In this case the token should have a serviceowner scope,
            // due to the `urn:altinn:org` claim
            if (!context.OrgNoClaim.IsValidString(out var orgNoClaimValue))
                throw new AuthenticationContextException("Missing or invalid org number claim for service owner token");

            ParseAuthLevel(context.AuthLevelClaim, out authLevel);

            return new ServiceOwner(orgClaimValue, orgNoClaimValue, authLevel, "localtest", ref context);
        }

        if (!context.UserIdClaim.Exists)
            throw new AuthenticationContextException("Missing user ID claim for user token");
        if (!context.UserIdClaim.IsValidString(out var userIdStr))
            throw new AuthenticationContextException(
                $"Invalid user ID claim value for user token: {context.UserIdClaim.Value}"
            );
        if (!int.TryParse(userIdStr, CultureInfo.InvariantCulture, out var userId))
            throw new AuthenticationContextException($"Invalid user ID claim value for user token: {userIdStr}");

        if (partyId is null)
            throw new AuthenticationContextException("Missing party ID for user token");

        ParseAuthLevel(context.AuthLevelClaim, out authLevel);

        int selectedPartyId = ResolveSelectedPartyId(
            getSelectedPartyCookieValues(),
            tokenPartyId: partyId.Value,
            out bool selectionWasUnusable
        );
        context.UsernameClaim.IsValidString(out var usernameClaimValue);

        return new User(
            userId,
            usernameClaimValue,
            partyId.Value,
            authLevel,
            "localtest",
            selectedPartyId,
            selectionWasUnusable,
            ref context
        );
    }

    internal record struct ParseContext(
        string TokenStr,
        bool IsAuthenticated,
        Immutable.ApplicationMetadata AppMetadata,
        Func<IReadOnlyList<string>> GetSelectedPartyCookieValues,
        Func<int, Task<UserProfile?>> GetUserProfile,
        Func<int, Task<Party?>> LookupUserParty,
        Func<string, Task<Party>> LookupOrgParty,
        Func<Task<List<Party>?>> GetPartyList
    )
    {
        public TokenClaim IssuerClaim = default;
        public TokenClaim ActualIssuerClaim = default;
        public TokenClaim AuthLevelClaim = default;
        public TokenClaim AuthMethodClaim = default;
        public TokenClaim ScopeClaim = default;
        public TokenClaim AcrClaim = default;
        public TokenClaim OrgClaim = default;
        public TokenClaim OrgNoClaim = default;
        public TokenClaim PartyIdClaim = default;
        public TokenClaim AuthorizationDetailsClaim = default;
        public TokenClaim UserIdClaim = default;
        public TokenClaim UsernameClaim = default;
        public TokenClaim ConsumerClaim = default;
        public TokenClaim ClientIdClaim = default;
        public bool IsInAltinnPortal = false;
        public Scopes Scopes = default;
        public TokenIssuer TokenIssuer = TokenIssuer.None;
        public bool IsExchanged = false;

        public void ResolveIssuer()
        {
            if (!IssuerClaim.IsValidString(out var iss) & !AuthMethodClaim.IsValidString(out var authMethod))
                return;

            // A token is exchanged if
            // * issuer is altinn.no (either by verifying iss or that the urn:altinn:authenticatemethod claim is set)
            // * scope does not contain altinn:portal/enduser (this is a special scope used only by altinn-authentication).
            //   This should hold true as long as we know we only get tokens from Altinn Authentication or ID porten/Maskinporten directly (otherwise the scope ownership is unclear)
            IsExchanged =
                (iss?.Contains("altinn.no", StringComparison.OrdinalIgnoreCase) is true || authMethod is not null)
                && !IsInAltinnPortal;

            // If we have the special scope, we know the login was done through Altinn portal directly
            // In any other case we want the underlying authentication method (ID-porten, Maskinporten)
            if (IsInAltinnPortal)
            {
                TokenIssuer = TokenIssuer.Altinn;
                return;
            }

            if (iss is not null)
            {
                // If the issuer is not altinn.no, we know it is not exchanged and we can directly determine the issuer
                if (iss.Contains("studio", StringComparison.OrdinalIgnoreCase))
                {
                    TokenIssuer = TokenIssuer.AltinnStudio;
                    return;
                }
                if (iss.Contains("idporten.no", StringComparison.OrdinalIgnoreCase))
                {
                    TokenIssuer = TokenIssuer.IDporten;
                    return;
                }
                if (iss.Contains("maskinporten.no", StringComparison.OrdinalIgnoreCase))
                {
                    TokenIssuer = TokenIssuer.Maskinporten;
                    return;
                }
            }
            if (authMethod is not null)
            {
                // IdportenTestId is the authmetod when logging into altinn portal with test users, e.g. in a tt02 app
                // though this case should already be handled by the portal/enduser scope check
                if (authMethod.Equals("IdportenTestId", StringComparison.OrdinalIgnoreCase))
                {
                    TokenIssuer = TokenIssuer.Altinn;
                    return;
                }

                if (
                    authMethod.Equals("maskinporten", StringComparison.OrdinalIgnoreCase) // From altinn-authentication
                    || authMethod.Equals("systemuser", StringComparison.OrdinalIgnoreCase) // From AltinnTestTools
                    || authMethod.Equals("virksomhetsbruker", StringComparison.OrdinalIgnoreCase) // From altinn-authentication when using virksomhetsbruker
                )
                {
                    Debug.Assert(IsExchanged, "When we have authMethod, the token should always be exchanged");
                    TokenIssuer = TokenIssuer.Maskinporten;
                    return;
                }
            }

            // IDportens authenticationlevel equivalent will only be present if the token originates from ID-porten
            // We should already be handling the ID-porten through Altinn portal case (with the scope)
            if (AcrClaim.IsValidString(out var acr) && acr.StartsWith("idporten", StringComparison.OrdinalIgnoreCase))
            {
                TokenIssuer = TokenIssuer.IDporten;
                return;
            }

            TokenIssuer = TokenIssuer.Unknown;
        }

        public void ReadClaims(JwtSecurityToken token)
        {
            foreach (var claim in token.Payload)
            {
                TryAssign(claim, JwtClaimTypes.Issuer, ref IssuerClaim);
                TryAssign(claim, "actual_iss", ref ActualIssuerClaim);
                TryAssign(claim, AltinnClaimTypes.AuthenticationLevel, ref AuthLevelClaim);
                TryAssign(claim, AltinnClaimTypes.AuthenticationMethod, ref AuthMethodClaim);
                TryAssign(claim, JwtClaimTypes.Scope, ref ScopeClaim);
                TryAssign(claim, "acr", ref AcrClaim);
                TryAssign(claim, AltinnClaimTypes.Org, ref OrgClaim);
                TryAssign(claim, AltinnClaimTypes.OrgNumber, ref OrgNoClaim);
                TryAssign(claim, AltinnClaimTypes.PartyId, ref PartyIdClaim);
                TryAssign(claim, "authorization_details", ref AuthorizationDetailsClaim);
                TryAssign(claim, AltinnClaimTypes.UserId, ref UserIdClaim);
                TryAssign(claim, AltinnClaimTypes.UserName, ref UsernameClaim);
                TryAssign(claim, "consumer", ref ConsumerClaim);
                TryAssign(claim, "client_id", ref ClientIdClaim);
            }
        }

        private static bool TryAssign(KeyValuePair<string, object> claim, string name, ref TokenClaim dest)
        {
            if (claim.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                dest = new TokenClaim(claim.Key, claim.Value);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Builds the authentication info for an app process callback (the workflow engine invoking the
    /// <c>WorkflowEngineCallback</c> scheme). The principal carries no Altinn user/org identity, only the
    /// <paramref name="actor"/> its token was minted for, so it maps directly to <see cref="App"/> instead of being run
    /// through the standard token classification. <paramref name="appId"/> identifies the targeted app (resolved from
    /// the request route), and <paramref name="instanceId"/> is the instance the callback targets, when instance-scoped.
    /// </summary>
    internal static Authenticated FromApp(
        string tokenStr,
        JwtSecurityToken? parsedToken,
        AppIdentifier appId,
        InstanceIdentifier? instanceId,
        Actor actor,
        Func<int, Task<UserProfile?>> getUserProfile,
        Immutable.ApplicationMetadata appMetadata
    )
    {
        // Nothing looks up a user, party or profile through the callback principal itself. The profile of the user it
        // acts for is looked up through OnBehalfOf.
        var context = new ParseContext(
            tokenStr,
            true,
            appMetadata,
            static () => [],
            static _ => Task.FromResult<UserProfile?>(null),
            static _ => Task.FromResult<Party?>(null),
            static _ =>
                throw new InvalidOperationException(
                    "Org party lookup is not applicable for an app callback principal."
                ),
            static () => Task.FromResult<List<Party>?>(null)
        );

        if (!string.IsNullOrWhiteSpace(tokenStr))
        {
            JwtSecurityToken token = parsedToken ?? new JwtSecurityTokenHandler().ReadJwtToken(tokenStr);
            context.ReadClaims(token);
            context.Scopes = context.ScopeClaim.IsValidString(out var scopeClaimValue)
                ? new Scopes(scopeClaimValue)
                : new Scopes(null);
            context.ResolveIssuer();
        }

        return new App(appId, instanceId, InitiatingClient.From(actor, getUserProfile), ref context);
    }

    internal static Authenticated From(
        string tokenStr,
        JwtSecurityToken? parsedToken,
        bool isAuthenticated,
        Immutable.ApplicationMetadata appMetadata,
        Func<IReadOnlyList<string>> getSelectedPartyCookieValues,
        Func<int, Task<UserProfile?>> getUserProfile,
        Func<int, Task<Party?>> lookupUserParty,
        Func<string, Task<Party>> lookupOrgParty,
        Func<Task<List<Party>?>> getPartyList
    )
    {
        var context = new ParseContext(
            tokenStr,
            isAuthenticated,
            appMetadata,
            getSelectedPartyCookieValues,
            getUserProfile,
            lookupUserParty,
            lookupOrgParty,
            getPartyList
        );
        if (string.IsNullOrWhiteSpace(tokenStr))
            return new None(ref context);

        JwtSecurityToken token;
        if (parsedToken is null)
        {
            var handler = new JwtSecurityTokenHandler();
            token = handler.ReadJwtToken(tokenStr);
        }
        else
        {
            token = parsedToken;
        }

        context.ReadClaims(token);

        context.Scopes = context.ScopeClaim.IsValidString(out var scopeClaimValue)
            ? new Scopes(scopeClaimValue)
            : new Scopes(null);
        context.IsInAltinnPortal =
            context.Scopes.HasScope("altinn:portal/enduser")
            || (
                context.ActualIssuerClaim.IsValidString(out var actualIssuer)
                && actualIssuer == "altinn-test-tools"
                && context.UserIdClaim.Exists
            );

        context.ResolveIssuer();

        if (!isAuthenticated)
            return new None(ref context);

        int authLevel;
        if (context.AuthorizationDetailsClaim.Exists)
        {
            return NewSystemUser(ref context);
        }
        else if (context.OrgClaim.Exists)
        {
            if (!context.OrgClaim.IsValidString(out var orgClaimValue))
                throw new AuthenticationContextException(
                    $"Invalid org claim for service owner token: {context.OrgClaim.Value}"
                );

            // In this case the token should have a serviceowner scope,
            // due to the `urn:altinn:org` claim
            if (!context.OrgNoClaim.IsValidString(out var orgNoClaimValue))
                throw new AuthenticationContextException("Missing org number claim for service owner token");
            if (!context.AuthMethodClaim.IsValidString(out var authMethodClaimValue))
                throw new AuthenticationContextException(
                    "Missing or invalid authentication method claim for service owner token"
                );

            ParseAuthLevel(context.AuthLevelClaim, out authLevel);

            return new ServiceOwner(orgClaimValue, orgNoClaimValue, authLevel, authMethodClaimValue, ref context);
        }
        else if (context.OrgNoClaim.Exists)
        {
            return NewOrg(ref context);
        }

        if (!context.UserIdClaim.Exists)
        {
            // No user claims, no org claims, no system user claims.
            // If token issuer is known (ID-porten/Maskinporten) and has Altinn Studio instance scopes but we couldn't parse it,
            // it's likely a raw token that needs to be exchanged - throw an exception.
            // Otherwise it could be custom app authentication - return Unknown.
            if (context.TokenIssuer != TokenIssuer.Unknown && context.Scopes.HasAltinnInstanceScope())
            {
                throw new AuthenticationContextException(
                    $"Unrecognized token from {context.TokenIssuer}. Raw tokens from ID-porten and Maskinporten must be exchanged through Altinn Authentication before use."
                );
            }

            return new Unknown(ref context);
        }

        return NewUser(ref context);
    }

    static Authenticated.User NewUser(ref ParseContext context)
    {
        if (!context.UserIdClaim.Exists)
            throw new AuthenticationContextException("Missing user ID claim for user token");

        if (!context.UserIdClaim.IsValidInt(out var userId))
        {
            throw new AuthenticationContextException(
                $"Invalid user ID claim value for user token: {context.UserIdClaim.Value}"
            );
        }

        if (!context.PartyIdClaim.Exists)
            throw new AuthenticationContextException("Missing party ID for user token");
        if (!context.PartyIdClaim.IsValidInt(out var partyId))
            throw new AuthenticationContextException(
                $"Invalid party ID claim value for user token: {context.PartyIdClaim.Value}"
            );

        if (!context.AuthMethodClaim.IsValidString(out var authMethodClaimValue))
            throw new AuthenticationContextException("Missing or invalid authentication method claim for user token");

        ParseAuthLevel(context.AuthLevelClaim, out var authLevel);

        int selectedPartyId = ResolveSelectedPartyId(
            context.GetSelectedPartyCookieValues(),
            tokenPartyId: partyId.Value,
            out bool selectionWasUnusable
        );

        context.UsernameClaim.IsValidString(out var usernameClaimValue);

        return new User(
            userId.Value,
            usernameClaimValue,
            partyId.Value,
            authLevel,
            authMethodClaimValue,
            selectedPartyId,
            selectionWasUnusable,
            ref context
        );
    }

    /// <summary>
    /// Copies of the party cookie that agree are one selection. Copies that disagree, or a value that isn't a
    /// party ID, make the selection unusable and fall back to the party from the token.
    /// </summary>
    static int ResolveSelectedPartyId(
        IReadOnlyList<string> cookieValues,
        int tokenPartyId,
        out bool selectionWasUnusable
    )
    {
        selectionWasUnusable = false;
        if (cookieValues.Count == 0)
            return tokenPartyId;

        var value = cookieValues[0];
        for (var i = 1; i < cookieValues.Count; i++)
        {
            if (!string.Equals(cookieValues[i], value, StringComparison.Ordinal))
            {
                selectionWasUnusable = true;
                return tokenPartyId;
            }
        }

        if (int.TryParse(value, CultureInfo.InvariantCulture, out var selectedPartyId))
            return selectedPartyId;

        selectionWasUnusable = true;
        return tokenPartyId;
    }

    static Org NewOrg(ref ParseContext context)
    {
        if (!context.OrgNoClaim.IsValidString(out var orgNoClaimValue))
            throw new AuthenticationContextException("Invalid org number claim for org token");
        ParseAuthLevel(context.AuthLevelClaim, out var authLevel);
        if (!context.AuthMethodClaim.IsValidString(out var authMethodClaimValue))
            throw new AuthenticationContextException("Missing or invalid authentication method claim for org token");

        return new Org(orgNoClaimValue, authLevel, authMethodClaimValue, ref context);
    }

    static SystemUser NewSystemUser(ref ParseContext context)
    {
        if (!context.AuthorizationDetailsClaim.IsJson(out var json))
            throw new AuthenticationContextException($"Invalid authorization details claim value for token: {json}");
        var systemUser = SystemUserAuthorizationDetailsClaim.Parse(json.Value);
        if (systemUser.SystemUserId is null || systemUser.SystemUserId.Count == 0)
            throw new AuthenticationContextException("Missing system user ID claim for systemuser token");
        if (string.IsNullOrWhiteSpace(systemUser.SystemId))
            throw new AuthenticationContextException("Missing system ID claim for systemuser token");
        if (systemUser.SystemUserOrg is null)
            throw new AuthenticationContextException("Missing system user organization claim for systemuser token");
        if (systemUser.SystemUserOrg.Authority != "iso6523-actorid-upis")
            throw new AuthenticationContextException(
                $"Unsupported organization authority in systemuser token: {systemUser.SystemUserOrg.Authority}"
            );
        if (!OrganizationNumber.TryParse(systemUser.SystemUserOrg.Id, out var orgNr))
            throw new AuthenticationContextException(
                $"Invalid system user organization number in system user token: {systemUser.SystemUserOrg.Id}"
            );
        var consumer = OrgClaim.Parse(context.ConsumerClaim);
        if (!OrganizationNumber.TryParse(consumer?.Id, out var supplierOrgNr))
            throw new AuthenticationContextException(
                $"Invalid organization number in supplier organization number claim for system user token: {consumer?.Id}"
            );

        return new SystemUser(
            systemUser.SystemUserId,
            orgNr,
            supplierOrgNr,
            systemUser.SystemId,
            context.AuthLevelClaim.IsValidInt(out var authLevelInt) ? authLevelInt : null,
            context.AuthMethodClaim.IsValidString(out var authMethodClaimValue) ? authMethodClaimValue : null,
            ref context
        );
    }

    private static void ParseAuthLevel(TokenClaim claim, out int authLevel)
    {
        if (!claim.Exists)
            throw new AuthenticationContextException($"Missing authentication level claim value for token");
        if (!claim.IsValidInt(out var claimValue))
            throw new AuthenticationContextException(
                $"Invalid authentication level claim value for token: {claim.Value}"
            );

        if (claimValue is < 0 or > 4)
            throw new AuthenticationContextException(
                $"Invalid authentication level claim value for token: {claimValue}"
            );

        authLevel = claimValue.Value;
    }

    internal readonly record struct TokenClaim(string? Type, object? Value)
    {
        [MemberNotNullWhen(true, nameof(Type))]
        public bool Exists => Type is not null;

        [MemberNotNullWhen(true, nameof(Value))]
        public bool IsValidString([NotNullWhen(true)] out string? str)
        {
            str = null;

            if (Type is not null && Value is string stringValue && !string.IsNullOrWhiteSpace(stringValue))
            {
                str = stringValue;
                return true;
            }
            return false;
        }

        [MemberNotNullWhen(true, nameof(Value))]
        public bool IsValidInt([NotNullWhen(true)] out int? integer)
        {
            integer = null;

            if (Type is not null)
            {
                if (Value is int intValue)
                {
                    integer = intValue;
                    return true;
                }
                // We parse tokens from various different sources:
                // * altinn-authentication
                // * localtest
                // * AltinnTesTools
                // * TestAuthentication (this repo)
                // All of them have slight differences in how values encoded in the JWT payload,
                // so that's why we are flexible here...
                if (Value is string strValue && int.TryParse(strValue, CultureInfo.InvariantCulture, out intValue))
                {
                    integer = intValue;
                    return true;
                }
            }

            return false;
        }

        [MemberNotNullWhen(true, nameof(Value))]
        public bool IsJson([NotNullWhen(true)] out JsonElement? json)
        {
            json = null;

            if (Type is not null && Value is JsonElement jsonElement)
            {
                json = jsonElement;
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The system user in the authorization_details claim of a system user token.
    /// </summary>
    /// <remarks>
    /// The claims are parsed by hand rather than relying on JSON deserialization errors: they are only parsed for a
    /// token the authentication middleware has already validated, so they come from a trusted issuer (Altinn
    /// Authentication or Maskinporten via the token exchange, or localtest). A claim that does not fit is an issuer
    /// change, not something a caller can send, and is reported as an <see cref="AuthenticationContextException"/>.
    /// </remarks>
    internal sealed record SystemUserAuthorizationDetailsClaim(
        [property: JsonPropertyName("systemuser_id")] IReadOnlyList<Guid> SystemUserId,
        [property: JsonPropertyName("system_id")] string SystemId,
        [property: JsonPropertyName("systemuser_org")] OrgClaim SystemUserOrg
    )
    {
        public const string SystemUserType = "urn:altinn:systemuser";

        /// <summary>
        /// The type that marks the claim as a system user. Written first, as Altinn Authentication and Maskinporten do.
        /// </summary>
        [JsonPropertyName("type")]
        [JsonPropertyOrder(-1)]
        [SuppressMessage(
            "Performance",
            "CA1822:Mark members as static",
            Justification = "System.Text.Json does not serialize static members"
        )]
        public string Type => SystemUserType;

        /// <summary>
        /// Parses an authorization_details claim value: a JSON object, or an array holding exactly one, with type
        /// urn:altinn:systemuser anywhere in the object, as Altinn.Common.PEP accepts it.
        /// </summary>
        /// <exception cref="AuthenticationContextException">The value is not a system user claim.</exception>
        public static SystemUserAuthorizationDetailsClaim Parse(JsonElement json)
        {
            JsonElement details = json.ValueKind switch
            {
                JsonValueKind.Object => json,
                JsonValueKind.Array when json.GetArrayLength() == 1 => json[0],
                _ => throw new AuthenticationContextException(
                    $"Invalid authorization details claim value for systemuser token: expected an object or an array with one object, got {json.ValueKind}"
                ),
            };

            if (details.ValueKind != JsonValueKind.Object)
                throw new AuthenticationContextException(
                    $"Invalid authorization details claim value for systemuser token: expected an object, got {details.ValueKind}"
                );
            if (
                !details.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String
                || type.GetString() is not SystemUserType
            )
                throw new AuthenticationContextException(
                    $"Unsupported authorization details claim for systemuser token: type must be {SystemUserType}"
                );

            try
            {
                // Only an issuer change can make this throw, see the remarks on this type
                return details.Deserialize<SystemUserAuthorizationDetailsClaim>()
                    ?? throw new AuthenticationContextException(
                        "Invalid authorization details claim value for systemuser token"
                    );
            }
            catch (JsonException e)
            {
                throw new AuthenticationContextException(
                    $"Invalid authorization details claim value for systemuser token: {e.Message}"
                );
            }
        }
    }

    internal sealed record OrgClaim(
        [property: JsonPropertyName("authority")] string Authority,
        [property: JsonPropertyName("ID")] string Id
    )
    {
        /// <summary>
        /// Parses the consumer claim of a system user token. Called only after the token is validated, like
        /// <see cref="SystemUserAuthorizationDetailsClaim.Parse"/>, so a forged token with a malformed consumer claim
        /// is rejected by the authentication middleware without reaching this.
        /// </summary>
        /// <returns>The organization, or null when the claim is missing or not a JSON object.</returns>
        /// <exception cref="AuthenticationContextException">The object does not fit, which only an issuer change can cause.</exception>
        public static OrgClaim? Parse(TokenClaim claim)
        {
            if (!claim.IsJson(out var json) || json.Value.ValueKind != JsonValueKind.Object)
                return null;

            try
            {
                return json.Value.Deserialize<OrgClaim>();
            }
            catch (JsonException e)
            {
                throw new AuthenticationContextException(
                    $"Invalid consumer claim value for system user token: {e.Message}"
                );
            }
        }
    }
}
