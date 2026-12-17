using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Moves the app's code off the packages that v8 brought to it and v9 does not: <c>JWTCookieAuthentication</c> and
/// <c>Altinn.Common.AccessTokenClient</c>. A claim type of <c>AltinnCoreClaimTypes</c> becomes the one of
/// <c>AltinnClaimTypes</c>, in <c>Altinn.App.Core.Constants</c>, which has the same value. A using directive of one of
/// the packages' namespaces goes when nothing in the file uses a name of it.
/// </summary>
/// <remarks>
/// <para>
/// <c>AltinnCoreClaimTypes</c> is the package's where the code imports <c>AltinnCore.Authentication.Constants</c> or
/// writes it in front, and the app declares no type of that name, as <see cref="CSharpNames.Refers"/> says. A claim type
/// v9 has no constant for, such as <c>Developer</c>, and any other use of the type, such as <c>using static</c>, is left
/// for <see cref="RemovedApis"/> to report.
/// </para>
/// <para>
/// <c>AltinnClaimTypes</c> is written by its short name, with a using directive for its namespace, unless the file
/// names a type of that namespace that it may have from another, such as <c>General</c>. Then a using directive could
/// make that name ambiguous, so it is written with its namespace in front.
/// </para>
/// <para>
/// A namespace's names are its types, and for <c>AltinnCore.Authentication.JwtCookie</c> the extension method
/// <c>AddJwtCookie</c>. A file that has none of them outside its using directives, also in code a preprocessor
/// condition leaves out, uses nothing of the namespace. A global using and an alias are left for code elsewhere.
/// </para>
/// </remarks>
internal sealed class AuthenticationPackageApis : IMigration
{
    private const string ConstantsNamespace = "AltinnCore.Authentication.Constants";
    private const string ClaimTypes = "AltinnCoreClaimTypes";
    private const string ClaimTypesFullName = ConstantsNamespace + "." + ClaimTypes;
    private const string V9Namespace = "Altinn.App.Core.Constants";
    private const string V9ClaimTypes = "AltinnClaimTypes";

    /// <summary>The claim types of <c>AltinnCoreClaimTypes</c> and their names in <c>AltinnClaimTypes</c>.</summary>
    internal static readonly IReadOnlyDictionary<string, string> ClaimTypeNames = new Dictionary<string, string>(
        StringComparer.Ordinal
    )
    {
        ["AuthenticationLevel"] = "AuthenticationLevel",
        ["UserId"] = "UserId",
        ["PartyID"] = "PartyId",
        ["RepresentingPartyId"] = "RepresentingPartyId",
        ["UserName"] = "UserName",
        ["AuthenticateMethod"] = "AuthenticationMethod",
        ["Org"] = "Org",
        ["OrgNumber"] = "OrgNumber",
    };

    /// <summary>The namespaces of the two packages, with the names a file can use of each.</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> PackageNamespaces = new Dictionary<
        string,
        IReadOnlySet<string>
    >(StringComparer.Ordinal)
    {
        [ConstantsNamespace] = ApiUses.Names(ClaimTypes, "KeyVaultSettings", "CertificateSettings"),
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

    // The types of Altinn.App.Core.Constants, whose short names a using directive for it brings into a file.
    private static readonly IReadOnlySet<string> _v9NamespaceTypes = ApiUses.Names(
        V9ClaimTypes,
        "AuthzConstants",
        "DataValueKeys",
        "General",
        "HostingEnvironment"
    );

    public string Id => "csharp.authenticationPackageApis";
    public string Name => "JWTCookieAuthentication and AccessTokenClient";
    public string CleanMessage =>
        "No AltinnCoreClaimTypes or using directives of JWTCookieAuthentication and AccessTokenClient";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Reads(FormsAppFiles.Project);
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var touched = files.Where(file => Mentions(file.Root)).ToList();
            if (touched.Count == 0)
                return;

            var global = run.Read(project) is { } projectFile
                ? ProjectGlobalUsings.Of(ProjectFile.Read(projectFile.Document))
                : new HashSet<string>(StringComparer.Ordinal);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            foreach (var file in touched)
            {
                var root = file.Root;
                var claims = ClaimTypeReads(root, names).ToList();
                if (claims.Count > 0)
                {
                    root = RewriteClaimTypes(root, claims, global, names, out var qualified);
                    run.Report(
                        Finding.Changed(
                            "v9.csharp.altinnClaimTypes",
                            $"Replaced AltinnCoreClaimTypes with AltinnClaimTypes{(qualified ? $" of {V9Namespace}" : "")} in {file.Path}: v9 apps do not have the JWTCookieAuthentication package, and AltinnClaimTypes has the same claim types.",
                            [
                                .. claims.Select(read =>
                                    CSharpFile.At(file.Path, read.Access, $"{ClaimTypes}.{read.Member}")
                                ),
                            ]
                        )
                    );
                }

                var unused = UnusedUsings(root).ToList();
                if (unused.Count > 0)
                {
                    // Where the file had them before the rewrite, which moves no using directive.
                    var removed = unused.Select(directive => Imported(directive)).ToHashSet(StringComparer.Ordinal);
                    run.Report(
                        Finding.Changed(
                            "v9.csharp.authenticationPackageUsings",
                            $"Removed the using directive(s) of JWTCookieAuthentication and Altinn.Common.AccessTokenClient in {file.Path}: nothing in the file uses them, and v9 apps do not have these packages.",
                            [
                                .. PackageUsings(file.Root)
                                    .Where(directive => removed.Contains(Imported(directive)))
                                    .Select(directive =>
                                        CSharpFile.At(file.Path, directive, $"using {directive.NamespaceOrType}")
                                    ),
                            ]
                        )
                    );
                    root = RedundantUsings.WithoutBlankLinesAtTheTop(
                        UsingDirectives.RemoveTracked(root.TrackNodes(unused), unused)
                    );
                }

                if (root != file.Root)
                    file.Replace(root);
            }
        });
    }

    private static bool Mentions(CompilationUnitSyntax root)
    {
        var index = CSharpFileIndex.Of(root);
        return index.HasIdentifier(ClaimTypes)
            || index.HasIdentifier("AltinnCore")
            || index.HasNamespaceTokens("Altinn.Common.AccessTokenClient")
            || index.HasNamespaceTokens("Altinn.Common.Authentication");
    }

    private sealed record ClaimTypeRead(MemberAccessExpressionSyntax Access, string Member);

    // Reads of a claim type that v9 has, through the package's type.
    private static IEnumerable<ClaimTypeRead> ClaimTypeReads(CompilationUnitSyntax root, CSharpNames names) =>
        from access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
        where
            access.IsKind(SyntaxKind.SimpleMemberAccessExpression)
            && ClaimTypeNames.ContainsKey(access.Name.Identifier.ValueText)
            && access.Name is IdentifierNameSyntax
            && ApiUses.Trailing(access.Expression) == ClaimTypes
            && names.Refers(access.Expression, ClaimTypesFullName)
        select new ClaimTypeRead(access, access.Name.Identifier.ValueText);

    private static CompilationUnitSyntax RewriteClaimTypes(
        CompilationUnitSyntax root,
        List<ClaimTypeRead> reads,
        IReadOnlySet<string> global,
        CSharpNames names,
        out bool qualified
    )
    {
        var imported = global.Contains(V9Namespace) || names.Imports(reads[0].Access, V9Namespace);
        // A name of the namespace the file has from elsewhere would be ambiguous with a using directive for it.
        var shortName =
            imported
            || !OutsideUsings(root)
                .Where(token => token.IsKind(SyntaxKind.IdentifierToken))
                .Any(token => _v9NamespaceTypes.Contains(token.ValueText) && token.ValueText != ClaimTypes);
        qualified = !shortName;
        var type = shortName ? V9ClaimTypes : $"{V9Namespace}.{V9ClaimTypes}";
        var members = reads.ToDictionary(read => read.Access, read => ClaimTypeNames[read.Member]);
        var rewritten = root.ReplaceNodes(
            members.Keys,
            (original, _) => SyntaxFactory.ParseExpression($"{type}.{members[original]}").WithTriviaFrom(original)
        );
        return shortName && !imported ? UsingDirectives.Add(rewritten, V9Namespace) : rewritten;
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
