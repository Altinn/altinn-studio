using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Altinn.Studio.Cli.Upgrade.Forms.ApiUses;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// The code of the packages v8 brought to the app for its credentials, which v9 does not: the subscription key and the
/// platform access token, which the platform proxy adds to each call to the platform, and
/// <c>JWTCookieAuthentication</c>, whose authentication the libraries do themselves.
/// <see cref="AuthenticationPackageUsings"/> and <see cref="SubscriptionKeyHeaders"/> change what they can, and these
/// find what is left in the code as those leave it.
/// </summary>
internal static class RemovedPlatformCredentialApis
{
    private const string AccessTokenClient = "Altinn.Common.AccessTokenClient";
    private const string AccessTokenHeader = "PlatformAccessToken";
    private const string AuthenticationNamespace = "AltinnCore.Authentication";
    private const string ClaimTypesName = "AltinnCoreClaimTypes";
    private const string ClaimTypesFullName = "AltinnCore.Authentication.Constants." + ClaimTypesName;

    private static readonly IReadOnlySet<string> _subscriptionKeyMembers = Names(
        "SubscriptionKey",
        "SubscriptionKeyHeaderName",
        "EFormidlingAccessTokenHeaderName"
    );

    private static readonly IReadOnlySet<string> _accessTokenTypes = Names(
        "IAccessTokenGenerator",
        "AccessTokenGenerator",
        "ISigningCredentialsResolver",
        "SigningCredentialsResolver",
        "AccessTokenSettings"
    );

    private static readonly IReadOnlySet<string> _authenticationTypes = Names(
        "JwtTokenUtil",
        "CertificateSettings",
        "JwtCookieDefaults",
        "JwtCookieEvents",
        "JwtCookieOptions",
        "JwtCookieHandler",
        "JwtCookiePostConfigureOptions",
        "JwtCookieFailedContext",
        "JwtCookieValidatedContext"
    );

    private static readonly IReadOnlySet<string> _authenticationCalls = Names("AddJwtCookie", "GetTokenFromContext");

    /// <summary>
    /// The app's subscription key, which v9 apps do not have. The compiler says which uses are the app library's.
    /// Without it, every member of the names is found, also an app's own key for an API of another owner.
    /// </summary>
    public static readonly RemovedApi SubscriptionKey = new(
        "v9.api.removeSubscriptionKey",
        "v9 apps send no subscription key to the platform: the platform proxy adds the app's own to each call to an "
            + "address in PlatformSettings. PlatformSettings.SubscriptionKey, General.SubscriptionKeyHeaderName and "
            + "General.EFormidlingAccessTokenHeaderName are removed. Remove the header and the key from calls to the "
            + "platform, and call the platform at the addresses in PlatformSettings. A key of the app's own, for an API "
            + "of another owner, stays in the app's settings or secrets. Found at:",
        file =>
            file.Semantics is { } semantics
                ? LibraryMemberReferences(file.Root, semantics, _subscriptionKeyMembers)
                : MemberReferences(file.Root, _subscriptionKeyMembers)
    );

    /// <summary>
    /// The platform access token, which v9 apps do not make: the generator, its settings and the header.
    /// </summary>
    public static readonly RemovedApi AccessToken = new(
        "v9.api.removePlatformAccessToken",
        "v9 apps send no platform access token: the platform proxy adds the app's own to each call to an address in "
            + "PlatformSettings. The app libraries no longer register IAccessTokenGenerator, and no longer bring the "
            + "Altinn.Common.AccessTokenClient package. Remove the PlatformAccessToken header from calls to the "
            + "platform, with the code that makes the token, and call the platform at the addresses in "
            + "PlatformSettings. Found at:",
        file =>
            Usings(file.Root, AccessTokenClient)
                .Concat(Qualified(file.Root, AccessTokenClient))
                .Concat(Types(file.Root, _accessTokenTypes))
                .Concat(HeaderNames(file.Root))
    )
    {
        InProject = project =>
            project
                .References.Packages.Where(package =>
                    package.Operation == ProjectReferenceItems.Operation.Include
                    && package.Name.Equals(AccessTokenClient, StringComparison.OrdinalIgnoreCase)
                )
                .Select(package => $"PackageReference {package.Name}"),
    };

    /// <summary>
    /// What the app uses of <c>JWTCookieAuthentication</c> beyond its claim types, which <see cref="ClaimTypes"/>
    /// finds, and using directives that nothing reads.
    /// </summary>
    public static readonly RemovedApi AuthenticationPackage = new(
        "v9.api.replaceJwtCookieAuthentication",
        "v9 apps do not have the JWTCookieAuthentication package (namespaces AltinnCore.Authentication.*), which v8 "
            + "brought with the app libraries. The libraries authenticate the runtime cookie and bearer tokens "
            + "themselves, under the JwtCookie scheme, so remove an authentication setup of the app's own, such as "
            + "AddJwtCookie. Read the caller from IAuthenticationContext.Current, and its token from "
            + "Current.Token, instead of JwtTokenUtil. Found at:",
        file =>
        {
            var qualified = Qualified(file.Root, AuthenticationNamespace)
                .Where(use => !use.Symbol.Contains(ClaimTypesName, StringComparison.Ordinal))
                .ToList();
            var named = Types(file.Root, _authenticationTypes)
                .Concat(Calls(file.Root, _authenticationCalls))
                .Where(use => !qualified.Any(whole => whole.At.Span.Contains(use.At.Span)));
            return Usings(file.Root, AuthenticationNamespace).Concat(qualified).Concat(named);
        }
    );

    /// <summary>
    /// What the app uses of <c>Microsoft.Azure.KeyVault</c> and <c>Microsoft.Rest</c>, whose packages v8 brought to
    /// the app with <c>JWTCookieAuthentication</c> and the app libraries, and v9 does not, unless the app's project
    /// references them itself. <see cref="AuthenticationPackageDependencyUsings"/> removes the using directives that
    /// nothing uses, and this finds the rest.
    /// </summary>
    public static readonly RemovedApi AuthenticationPackageDependencies = new(
        "v9.api.authenticationPackageDependencies",
        "v9 app libraries do not bring the packages of the namespaces Microsoft.Azure.KeyVault (Microsoft.Azure.KeyVault) "
            + "and Microsoft.Rest (Microsoft.Rest.ClientRuntime), which v8 brought with JWTCookieAuthentication. Where "
            + "the code uses them, add a package reference to the package to the app's project. Otherwise remove the "
            + "using directive or the code. Found at:",
        file =>
            AuthenticationPackageDependencyUsings
                .Namespaces.Where(item => !AuthenticationPackageDependencyUsings.Provided(file.Project, item.Namespace))
                .SelectMany(item => Usings(file.Root, item.Namespace).Concat(Qualified(file.Root, item.Namespace)))
    );

    /// <summary>
    /// The claim types of <c>JWTCookieAuthentication</c>, which v9 apps do not have: the libraries have no claim type
    /// constants, and an app reads the caller from <c>IAuthenticationContext</c> instead of its claims. A use of the
    /// app's own type of that name is not found, and a using directive is left to <see cref="AuthenticationPackage"/>.
    /// </summary>
    /// <remarks>
    /// The user id in code v9 runs only in a workflow engine callback is rewritten by
    /// <see cref="UserIdFromHttpContextInCallbackCode"/>, so what it leaves is found here. Elsewhere a read of a
    /// claim becomes a read of <c>Current</c> only with the case of the caller, which the claim does not say: an
    /// enterprise user has a user id claim and is an <c>Authenticated.Org</c> in v9.
    /// </remarks>
    public static readonly RemovedApi ClaimTypes = new(
        "v9.api.altinnCoreClaimTypes",
        "v9 apps do not read the caller's claims: AltinnCoreClaimTypes goes with the JWTCookieAuthentication package, "
            + "and the app libraries have no claim type constants. Read the caller from IAuthenticationContext.Current "
            + "instead, by its case. For UserId: the UserId of Authenticated.User. For PartyID: the UserPartyId of "
            + "Authenticated.User, the user's own party (its SelectedPartyId is the party the user acts for). For Org: "
            + "the Name of Authenticated.ServiceOwner. For OrgNumber: the OrgNo of Authenticated.Org or "
            + "Authenticated.ServiceOwner. For UserName: the Username of Authenticated.User. For AuthenticationLevel "
            + "and AuthenticateMethod: the AuthenticationLevel and AuthenticationMethod of each case. A test project "
            + "that builds principals with these claims references the JWTCookieAuthentication package 4.x, where "
            + "AltinnCoreClaimTypes keeps its namespace. Found at:",
        file =>
        {
            if (!CSharpFileIndex.Of(file.Root).HasIdentifier(ClaimTypesName))
                return [];
            var members = (
                from access in file.Root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                where
                    access.IsKind(SyntaxKind.SimpleMemberAccessExpression)
                    && Trailing(access.Expression) == ClaimTypesName
                    && file.Names.Refers(access.Expression, ClaimTypesFullName)
                select new ApiUse(access, $"{ClaimTypesName}.{access.Name.Identifier.ValueText}")
            ).ToList();
            var others = TypeReferences(file.Root, Names(ClaimTypesName))
                .Where(use =>
                    use.At.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                    && file.Names.Refers(use.At, ClaimTypesFullName)
                )
                .Where(use => !members.Any(member => member.At.Span.Contains(use.At.Span)));
            return members.Concat(others);
        }
    );

    // The header name PlatformAccessToken, as a string, where the code adds or removes a header.
    private static IEnumerable<ApiUse> HeaderNames(CompilationUnitSyntax root) =>
        !root.DescendantTokens().Any(IsHeaderName)
            ? []
            : from literal in root.DescendantNodes().OfType<LiteralExpressionSyntax>()
            where IsHeaderName(literal.Token)
            select new ApiUse(literal, AccessTokenHeader);

    private static bool IsHeaderName(SyntaxToken token) =>
        token.IsKind(SyntaxKind.StringLiteralToken)
        && string.Equals(token.ValueText, AccessTokenHeader, StringComparison.OrdinalIgnoreCase);
}
