using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the using directives of the packages that v8 brought to the app and v9 does not,
/// <c>JWTCookieAuthentication</c> and <c>Altinn.Common.AccessTokenClient</c>, where nothing in the file uses a name of
/// the namespace. <see cref="RemovedPlatformCredentialApis"/> reports the code that uses them.
/// </summary>
/// <remarks>
/// A namespace's names are its types, and for <c>AltinnCore.Authentication.JwtCookie</c> the extension method
/// <c>AddJwtCookie</c>. A file that has none of them outside its using directives, also in code a preprocessor
/// condition leaves out, uses nothing of the namespace. A global using and an alias are left for code elsewhere.
/// </remarks>
internal sealed class AuthenticationPackageUsings : IMigration
{
    /// <summary>The namespaces of the two packages, with the names a file can use of each.</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> PackageNamespaces = new Dictionary<
        string,
        IReadOnlySet<string>
    >(StringComparer.Ordinal)
    {
        ["AltinnCore.Authentication.Constants"] = ApiUses.Names(
            "AltinnCoreClaimTypes",
            "KeyVaultSettings",
            "CertificateSettings"
        ),
        ["AltinnCore.Authentication.Utils"] = ApiUses.Names("JwtTokenUtil"),
        ["AltinnCore.Authentication.JwtCookie"] = ApiUses.Names(
            "JwtCookieDefaults",
            "JwtCookieEvents",
            "JwtCookieExtensions",
            "JwtCookieFailedContext",
            "JwtCookieHandler",
            "JwtCookieOptions",
            "JwtCookiePostConfigureOptions",
            "JwtCookieValidatedContext",
            "AddJwtCookie"
        ),
        ["Altinn.Common.Authentication.Configuration"] = ApiUses.Names("OidcProviderSettings"),
        ["Altinn.Common.Authentication.Models"] = ApiUses.Names("OidcProvider"),
        ["Altinn.Common.Authentication.Utils"] = ApiUses.Names("ConfigurationMangerUtil"),
        ["Altinn.Common.AccessTokenClient.Services"] = ApiUses.Names(
            "IAccessTokenGenerator",
            "AccessTokenGenerator",
            "ISigningCredentialsResolver",
            "SigningCredentialsResolver"
        ),
        ["Altinn.Common.AccessTokenClient.Configuration"] = ApiUses.Names("AccessTokenSettings"),
        ["Altinn.Common.AccessTokenClient.Constants"] = ApiUses.Names("AccessTokenClaimTypes"),
    };

    public string Id => "csharp.authenticationPackageUsings";
    public string Name => "Using directives of JWTCookieAuthentication and AccessTokenClient";
    public string CleanMessage => "No unused using directives of JWTCookieAuthentication and AccessTokenClient";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(code).Where(file => Mentions(file.Root)))
            {
                var unused = UnusedUsings(file.Root).ToList();
                if (unused.Count == 0)
                    continue;

                run.Report(
                    Finding.Changed(
                        "v9.csharp.authenticationPackageUsings",
                        $"Removed the using directive(s) of JWTCookieAuthentication and Altinn.Common.AccessTokenClient in {file.Path}: nothing in the file uses them, and v9 apps do not have these packages.",
                        [
                            .. unused.Select(directive =>
                                CSharpFile.At(file.Path, directive, $"using {directive.NamespaceOrType}")
                            ),
                        ]
                    )
                );
                file.Replace(
                    RedundantUsings.WithoutBlankLinesAtTheTop(
                        UsingDirectives.RemoveTracked(file.Root.TrackNodes(unused), unused)
                    )
                );
            }
        });
    }

    private static bool Mentions(CompilationUnitSyntax root)
    {
        var index = CSharpFileIndex.Of(root);
        return index.HasIdentifier("AltinnCore")
            || index.HasNamespaceTokens("Altinn.Common.AccessTokenClient")
            || index.HasNamespaceTokens("Altinn.Common.Authentication");
    }

    // The plain using directives of the packages' namespaces whose names nothing else in the file has.
    private static IEnumerable<UsingDirectiveSyntax> UnusedUsings(CompilationUnitSyntax root)
    {
        var directives = PackageUsings(root).ToList();
        if (directives.Count == 0)
            return [];

        var used = OutsideUsings(root)
            .Where(token => token.IsKind(SyntaxKind.IdentifierToken))
            .Select(token => token.ValueText)
            .ToHashSet(StringComparer.Ordinal);
        var disabled = CSharpFileIndex.Of(root).UnescapedDisabledTexts;
        return directives.Where(directive =>
            !PackageNamespaces[Imported(directive)]
                .Any(name => used.Contains(name) || disabled.Any(text => text.Contains(name, StringComparison.Ordinal)))
        );
    }

    private static IEnumerable<UsingDirectiveSyntax> PackageUsings(CompilationUnitSyntax root) =>
        root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Where(directive =>
                directive.Alias is null
                && directive.StaticKeyword.IsKind(SyntaxKind.None)
                && directive.GlobalKeyword.IsKind(SyntaxKind.None)
                && directive.Name is { } name
                && PackageNamespaces.ContainsKey(Written(name))
            );

    private static IEnumerable<SyntaxToken> OutsideUsings(CompilationUnitSyntax root) =>
        root.DescendantTokens(node => node is not UsingDirectiveSyntax);

    private static string Imported(UsingDirectiveSyntax directive) => directive.Name is { } name ? Written(name) : "";

    private static string Written(NameSyntax name)
    {
        var written = string.Concat(name.WithoutTrivia().ToString().Where(c => !char.IsWhiteSpace(c)));
        return written.StartsWith("global::", StringComparison.Ordinal) ? written["global::".Length..] : written;
    }
}
