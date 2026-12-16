using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// v9 spells the names of its C# API in US English: <c>Organization</c>, <c>IFileAnalyzer</c>, <c>Analyze</c>, the
/// namespace <c>Features.FileAnalysis</c>, <c>InstantiationInstance</c> and a few more. The code of the app is renamed
/// to match. Only names in the code change. Routes, JSON properties and telemetry keep the spelling they had, so no
/// string is changed.
/// </summary>
/// <remarks>
/// <para>
/// A name that only the app library would choose, such as <c>IFileAnalyserFactory</c>, is renamed wherever it is
/// written. If the app has a type or method of that name, it is renamed with all that refers to it and still compiles.
/// A property or field of the app is left, unless the compiler says the name is the library's: the app may read or
/// write it as JSON or XML by that name.
/// </para>
/// <para>
/// A name an app could well have itself, such as <c>OrganisationNumber</c> on a data model, is renamed only where the
/// compiler says it is the library's, or is the app's implementation of a member of the library. Without the project a
/// person is told where it is. A call of the library's that is missed does not compile against v9, while a property of
/// the app renamed by mistake would change what the app sends and stores without a word.
/// </para>
/// </remarks>
internal sealed class MisspelledApis : IMigration
{
    // The namespace in a using directive is moved by the migration for that namespace, which also merges it with a
    // directive for the namespace as v9 spells it.
    private const string FileAnalysisNamespace = "FileAnalyzis";

    private static readonly Dictionary<string, string> _onlyInTheLibrary = new(StringComparer.Ordinal)
    {
        ["AddIndicies"] = "AddIndices",
        ["AppOptionsServiceExtentions"] = "AppOptionsServiceExtensions",
        ["CreateFromOrganisation"] = "CreateFromOrganization",
        ["FileAnalyserFactory"] = "FileAnalyzerFactory",
        [FileAnalysisNamespace] = "FileAnalysis",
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

    private static readonly Dictionary<string, string> _common = new(StringComparer.Ordinal)
    {
        ["Analyse"] = "Analyze",
        ["AnalyserId"] = "AnalyzerId",
        ["Organisation"] = "Organization",
        ["OrganisationDetails"] = "OrganizationDetails",
        ["OrganisationName"] = "OrganizationName",
        ["OrganisationNumber"] = "OrganizationNumber",
    };

    // Parameters of the library, whose names the app writes only where it passes an argument by name.
    private static readonly Dictionary<string, string> _parameters = new(StringComparer.Ordinal)
    {
        ["analyserId"] = "analyzerId",
        ["analyserIds"] = "analyzerIds",
        ["fileAnalyserFactory"] = "fileAnalyzerFactory",
        ["instansiationInstance"] = "instantiationInstance",
        ["langauge"] = "language",
        ["organisationClient"] = "organizationClient",
        ["organisationName"] = "organizationName",
        ["organisationOrPersonIdentifier"] = "organizationOrPersonIdentifier",
    };

    public string Id => "csharp.misspelledApis";
    public string Name => "Misspelled APIs";
    public string CleanMessage => "No renamed SDK API spellings in use";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var data = DataMembers(files.Select(file => file.Root));
            foreach (var file in files)
            {
                var renamed = new List<SyntaxToken>();
                var unknown = new List<SyntaxToken>();
                foreach (var token in file.Root.DescendantTokens())
                {
                    if (!token.IsKind(SyntaxKind.IdentifierToken))
                        continue;
                    if (_onlyInTheLibrary.ContainsKey(token.ValueText))
                    {
                        if (token.ValueText == FileAnalysisNamespace && InUsingDirective(token))
                            continue;
                        if (!data.Contains(token.ValueText))
                            renamed.Add(token);
                        else if (file.Semantics is null)
                            unknown.Add(token);
                        else if (LibraryMembers.Named(file.Semantics, token))
                            renamed.Add(token);
                    }
                    else if (CouldBelongToTheLibrary(token))
                    {
                        if (file.Semantics is null)
                            unknown.Add(token);
                        else if (LibraryMembers.Named(file.Semantics, token))
                            renamed.Add(token);
                    }
                }

                foreach (var group in renamed.GroupBy(token => token.ValueText))
                    run.Report(Renamed(file.Path, group.Key, group));
                foreach (var group in unknown.GroupBy(token => token.ValueText))
                    run.Report(NotKnown(file.Path, group.Key, group));
                if (renamed.Count > 0)
                {
                    file.Replace(
                        file.Root.ReplaceTokens(
                            renamed,
                            (original, _) => SyntaxFactory.Identifier(V9(original.ValueText)).WithTriviaFrom(original)
                        )
                    );
                }
            }
        });
    }

    private static string V9(string v8) =>
        _onlyInTheLibrary.GetValueOrDefault(v8) ?? _common.GetValueOrDefault(v8) ?? _parameters[v8];

    // The names of the properties and fields of the app, which the app may read and write as data by that name.
    private static HashSet<string> DataMembers(IEnumerable<CompilationUnitSyntax> roots) =>
        [
            .. roots.SelectMany(root =>
                root.DescendantNodes()
                    .SelectMany(node =>
                        node switch
                        {
                            PropertyDeclarationSyntax property => [property.Identifier.ValueText],
                            BaseFieldDeclarationSyntax field => field.Declaration.Variables.Select(variable =>
                                variable.Identifier.ValueText
                            ),
                            _ => [],
                        }
                    )
            ),
        ];

    // A name the compiler could say is the library's: a name written in the code, or a method or property that could
    // implement one, or for a parameter the name an argument is passed by.
    private static bool CouldBelongToTheLibrary(SyntaxToken token) =>
        _common.ContainsKey(token.ValueText)
            ? token.Parent is SimpleNameSyntax or MethodDeclarationSyntax or PropertyDeclarationSyntax
            : _parameters.ContainsKey(token.ValueText) && token.Parent?.Parent is NameColonSyntax;

    private static bool InUsingDirective(SyntaxToken token) =>
        token.Parent?.FirstAncestorOrSelf<UsingDirectiveSyntax>() is not null;

    private static Finding Renamed(AppPath path, string v8, IEnumerable<SyntaxToken> tokens) =>
        Finding.Changed(
            "csharp.rewrite.correctSpelling",
            $"Renamed {v8} to {V9(v8)} in {path}, which is how v9 spells it.",
            [.. tokens.Select(token => new Evidence(path, Line(token), v8))]
        );

    private static Finding NotKnown(AppPath path, string v8, IEnumerable<SyntaxToken> tokens) =>
        Finding.Warning(
            "csharp.rewrite.checkSpelling",
            $"{path} has {v8}, which v9 spells {V9(v8)} where the app library has it. Without the app's project the "
                + "upgrade cannot tell whether it is the library's. Rename it where it is, and leave it where it is "
                + "the app's own.",
            [.. tokens.Select(token => new Evidence(path, Line(token), v8))]
        );

    private static int Line(SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
