using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Renames the public C# API spellings that v9 corrected to US English: the
/// <c>OrganisationNumber</c>/<c>OrganisationOrPersonIdentifier</c> family, the Maskinporten
/// <c>Organisation</c> properties, the <c>IFileAnalyser</c> family with its <c>Analyse</c> member, the
/// <c>Features.FileAnalyzis</c> namespace segment, <c>InstansiationInstance</c>,
/// <c>AppOptionsServiceExtentions</c>, and <c>AddIndicies</c>. Only compile-time names change; the wire
/// stays as shipped (routes, JSON keys, and telemetry attribute values are pinned in the SDK), so no
/// string literal is ever rewritten.
/// </summary>
/// <remarks>
/// <p>Every rewrite is reported, the same contract as <see cref="CorrespondenceApiMigration"/>.</p>
/// <p>Names fall into two tiers. Distinctive names (<c>IFileAnalyserFactory</c>,
/// <c>InstansiationInstance</c>, …) can only mean the SDK symbol, and renaming even a same-named app
/// symbol along with its references keeps the app compiling, so they are renamed wherever they appear.
/// Ambiguous names (<c>Organisation</c>, <c>OrganisationNumber</c>, <c>Analyse</c>, …) are ones an app
/// plausibly declares itself — often as a serialized form-model property, where a rename would break
/// data binding — so those are renamed only where the token provably binds to an SDK symbol, or where
/// it declares the implementation of an SDK interface member (an app's <c>Analyse</c> on
/// <c>IFileAnalyser</c>). Without a semantic model the ambiguous occurrences are listed for manual
/// review instead of guessed at: a genuine SDK reference that slips through fails to compile against
/// v9, which is loud enough, while renaming an app's own property could corrupt its data contract
/// silently.</p>
/// </remarks>
internal sealed class MisspelledApiMigration
{
    /// <summary>The v8 namespace segment whose using directives the UsingNamespaceMigration step owns.</summary>
    internal const string OldFileAnalysisSegment = "FileAnalyzis";

    /// <summary>
    /// Renames applied wherever the identifier appears: the name is distinctive enough that it can only
    /// refer to the SDK symbol, and none of these shapes carry a serialization contract an app could
    /// break by being renamed alongside.
    /// </summary>
    private static readonly Dictionary<string, string> _distinctiveRenames = new(StringComparer.Ordinal)
    {
        ["AddIndicies"] = "AddIndices",
        ["AppOptionsServiceExtentions"] = "AppOptionsServiceExtensions",
        ["CreateFromOrganisation"] = "CreateFromOrganization",
        ["FileAnalyserFactory"] = "FileAnalyzerFactory",
        [OldFileAnalysisSegment] = "FileAnalysis",
        ["GetFileAnalysers"] = "GetFileAnalyzers",
        ["IFileAnalyser"] = "IFileAnalyzer",
        ["IFileAnalyserFactory"] = "IFileAnalyzerFactory",
        ["InstansiationInstance"] = "InstantiationInstance",
        ["LookUpOrganisation"] = "LookUpOrganization",
        ["LookupOrganisationController"] = "LookupOrganizationController",
        ["LookupOrganisationResponse"] = "LookupOrganizationResponse",
        ["MapFromOrganisation"] = "MapFromOrganization",
        ["OrganisationNumberFormat"] = "OrganizationNumberFormat",
        ["OrganisationOrPersonIdentifier"] = "OrganizationOrPersonIdentifier",
        ["OrganisationOrPersonIdentifierJsonConverter"] = "OrganizationOrPersonIdentifierJsonConverter",
        ["OrganisationSystemUserId"] = "OrganizationSystemUserId",
        ["SetOrganisationName"] = "SetOrganizationName",
        ["SetOrganisationNumber"] = "SetOrganizationNumber",
        ["ToOrganisationNumber"] = "ToOrganizationNumber",
        ["WithOrganisationOrPersonIdentifier"] = "WithOrganizationOrPersonIdentifier",
    };

    /// <summary>
    /// Renames applied only where the token binds to an SDK symbol (or declares the implementation of
    /// an SDK interface member): an app's own <c>OrganisationNumber</c> form-model property is a
    /// serialized name the app owns, and renaming it would break the app's data contract.
    /// </summary>
    private static readonly Dictionary<string, string> _boundRenames = new(StringComparer.Ordinal)
    {
        ["Analyse"] = "Analyze",
        ["AnalyserId"] = "AnalyzerId",
        ["Organisation"] = "Organization",
        ["OrganisationDetails"] = "OrganizationDetails",
        ["OrganisationName"] = "OrganizationName",
        ["OrganisationNumber"] = "OrganizationNumber",
        // Renamed PARAMETERS. Positional arguments need nothing; a named argument
        // (`analyserId: "x"`) binds to the SDK's IParameterSymbol and is renamed here.
        ["analyserId"] = "analyzerId",
        ["analyserIds"] = "analyzerIds",
        ["fileAnalyserFactory"] = "fileAnalyzerFactory",
        ["instansiationInstance"] = "instantiationInstance",
        ["langauge"] = "language",
        ["organisationClient"] = "organizationClient",
        ["organisationName"] = "organizationName",
        ["organisationOrPersonIdentifier"] = "organizationOrPersonIdentifier",
    };

    private readonly CSharpSourceScanner _scanner;

    public MisspelledApiMigration(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Migrate()
    {
        var changes = new List<(CSharpLocation Location, string Symbol, string Message)>();
        var unverified = new List<(CSharpLocation Location, string Symbol, string Message)>();

        // Every file is rewritten against the same compilation before any is written back: an Update
        // re-roots the compilation, after which a reference in a later file to an app member this step
        // has already renamed (a call to the app's own Analyse) would no longer bind, and would be left
        // behind without a word.
        var rewrites = new List<(ScannedCSharpFile File, CompilationUnitSyntax Root)>();
        foreach (var file in _scanner.Files)
        {
            var rewriter = new Rewriter(file);
            var updated = rewriter.Visit(file.Root);
            unverified.AddRange(rewriter.Unverified);
            if (rewriter.Changes.Count == 0)
            {
                continue;
            }

            rewrites.Add((file, (CompilationUnitSyntax)updated));
            changes.AddRange(rewriter.Changes);
        }

        foreach (var (file, root) in rewrites)
        {
            _scanner.Update(file, root);
        }

        var findings = new List<UpgradeFinding>();
        CSharpLocation.AddGroup(
            findings,
            "csharp.rewrite.correctSpelling",
            "Renamed misspelled SDK APIs to their v9 US English spellings. Only C# names changed - "
                + "routes and JSON keys are unaffected. Rewrites:",
            changes
        );
        // Ambiguous names are often the app's own. Unverified SDK names are advisory.
        CSharpLocation.AddGroup(
            findings,
            "csharp.rewrite.checkSpelling",
            "These occurrences of renamed SDK names could not be verified without a compilation - "
                + "if one refers to the SDK, apply the US English spelling by hand (for example "
                + "Organisation -> Organization, Analyse -> Analyze); if it is the app's own symbol, "
                + "leave it alone:",
            unverified
        );
        return new MigrationResult(findings: findings);
    }

    private sealed class Rewriter : CSharpSyntaxRewriter
    {
        private readonly ScannedCSharpFile _file;
        private readonly SemanticModel? _semanticModel;

        public Rewriter(ScannedCSharpFile file)
        {
            _file = file;
            _semanticModel = file.SemanticModel;
        }

        public List<(CSharpLocation Location, string Symbol, string Message)> Changes { get; } = [];

        /// <summary>Ambiguous-name occurrences that could not be classified for lack of a semantic model.</summary>
        public List<(CSharpLocation Location, string Symbol, string Message)> Unverified { get; } = [];

        public override SyntaxToken VisitToken(SyntaxToken token)
        {
            if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Parent is not { } parent)
            {
                return token;
            }

            if (_distinctiveRenames.TryGetValue(token.ValueText, out var replacement))
            {
                // `using Altinn.App.Core.Features.FileAnalyzis;` is left for the UsingNamespaceMigration
                // step: a file often also imports the correctly spelled sibling namespace (v8 split the
                // types across both), and a token rename here would leave a duplicate using behind where
                // that migration merges them.
                if (
                    token.ValueText == OldFileAnalysisSegment
                    && parent.FirstAncestorOrSelf<UsingDirectiveSyntax>() is not null
                )
                {
                    return token;
                }

                return Rename(token, parent, replacement);
            }

            if (!_boundRenames.TryGetValue(token.ValueText, out replacement))
            {
                return token;
            }

            if (_semanticModel is null)
            {
                var site = _file.At(parent);
                Unverified.Add((site, token.ValueText, $"{site.Format()}: {token.ValueText}"));
                return token;
            }

            return CSharpSemanticQueries.NamesSdkMember(_semanticModel, token, parent)
                ? Rename(token, parent, replacement)
                : token;
        }

        private SyntaxToken Rename(SyntaxToken token, SyntaxNode parent, string replacement)
        {
            var site = _file.At(parent);
            Changes.Add((site, token.ValueText, $"{site.Format()}: {token.ValueText} -> {replacement}"));
            return SyntaxFactory.Identifier(replacement).WithTriviaFrom(token);
        }
    }
}
