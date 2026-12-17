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
/// <see cref="AuthenticationPackageApis"/> and <see cref="SubscriptionKeyHeaders"/> change what they can, and these
/// find what is left in the code as those leave it.
/// </summary>
internal static class RemovedPlatformCredentialApis
{
    private const string AccessTokenClient = "Altinn.Common.AccessTokenClient";
    private const string AccessTokenHeader = "PlatformAccessToken";
    private const string AuthenticationNamespace = "AltinnCore.Authentication";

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
        "AltinnCoreClaimTypes",
        "JwtTokenUtil",
        "KeyVaultSettings",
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
    /// What the app uses of <c>JWTCookieAuthentication</c> beyond the claim types v9 has and using directives that
    /// nothing reads.
    /// </summary>
    public static readonly RemovedApi AuthenticationPackage = new(
        "v9.api.replaceJwtCookieAuthentication",
        "v9 apps do not have the JWTCookieAuthentication package (namespaces AltinnCore.Authentication.*), which v8 "
            + "brought with the app libraries. The libraries authenticate the runtime cookie and bearer tokens "
            + "themselves, under the JwtCookie scheme, so remove an authentication setup of the app's own, such as "
            + "AddJwtCookie. Read the caller from IAuthenticationContext.Current, and its token from "
            + "Current.Token, instead of JwtTokenUtil. For a claim type, use AltinnClaimTypes in "
            + "Altinn.App.Core.Constants, or the claim's URN, such as \"urn:altinn:developer\", for one it does not "
            + "have. KeyVaultSettings goes with the app's Key Vault code: v9 apps read their secrets as "
            + "configuration. Found at:",
        file =>
        {
            var qualified = Qualified(file.Root, AuthenticationNamespace).ToList();
            var named = Types(file.Root, _authenticationTypes)
                .Concat(Calls(file.Root, _authenticationCalls))
                .Where(use => !qualified.Any(whole => whole.At.Span.Contains(use.At.Span)));
            return Usings(file.Root, AuthenticationNamespace).Concat(qualified).Concat(named);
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
