using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the <c>using</c> directives of the Application Insights SDK, <c>Microsoft.ApplicationInsights</c> and the
/// namespaces in it, from a file that uses nothing of the SDK. v8 brought the SDK to the app through
/// <c>Altinn.App.Api</c> and v9 does not, so such a directive, often one an IDE left, keeps the app from compiling.
/// </summary>
/// <remarks>
/// Only the compiler tells that nothing in a file uses the SDK, so without the project nothing is removed. Nor is
/// anything in a file that does not compile in v8, or that has code a preprocessor condition leaves out, which the
/// compiler does not see. The file is read as it was before the upgrade, since the migrations before this one have
/// moved names in it to v9, where v8 does not find them, and none of them adds a use of the SDK. An alias and a global
/// using stay too: they name the SDK for code elsewhere. <see cref="RemovedApis"/> reports the directives that stay.
/// </remarks>
internal sealed class UnusedApplicationInsightsUsings : IMigration
{
    private const string Sdk = "Microsoft.ApplicationInsights";

    public string Id => "csharp.unusedApplicationInsightsUsings";
    public string Name => "Unused Application Insights usings";
    public string CleanMessage => "No unused using directives of the Application Insights SDK";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        var source = migration.ReadsSource(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            if (!files.Any(file => SdkUsings(file.Root).Any()))
                return;

            var before = run.Read(source).ToDictionary(file => file.Path);
            foreach (var file in files)
            {
                var directives = SdkUsings(file.Root).ToList();
                if (directives.Count == 0 || !before.TryGetValue(file.Path, out var original) || UsesSdk(original))
                    continue;

                run.Report(
                    Finding.Changed(
                        "v9.csharp.unusedApplicationInsightsUsings",
                        $"Removed the using directive(s) of the Application Insights SDK in {file.Path}: nothing in the file uses the SDK, which v9 no longer brings in.",
                        [
                            .. directives.Select(directive =>
                                CSharpFile.At(file.Path, directive, $"using {directive.NamespaceOrType}")
                            ),
                        ]
                    )
                );
                file.Replace(
                    RedundantUsings.WithoutBlankLinesAtTheTop(
                        UsingDirectives.RemoveTracked(file.Root.TrackNodes(directives), directives)
                    )
                );
            }
        });
    }

    // The directives that import the SDK, or a type of it with using static, and that only this file reads.
    private static IEnumerable<UsingDirectiveSyntax> SdkUsings(CompilationUnitSyntax root) =>
        !CSharpFileIndex.Of(root).HasNamespaceTokens(Sdk)
            ? []
            : root.DescendantNodes()
                .OfType<UsingDirectiveSyntax>()
                .Where(directive =>
                    directive.Alias is null
                    && directive.GlobalKeyword.IsKind(SyntaxKind.None)
                    && directive.Name is { } name
                    && IsSdk(Written(name))
                );

    // Whether anything in the file but its using directives may use the SDK.
    private static bool UsesSdk(CSharpSource file) => NamespaceUses.MayUse(file, IsSdk);

    private static bool IsSdk(string name) => name == Sdk || name.StartsWith(Sdk + ".", StringComparison.Ordinal);

    // The name without spaces, and without global:: in front, which names the same namespace.
    private static string Written(NameSyntax name)
    {
        var written = string.Concat(name.WithoutTrivia().ToString().Where(c => !char.IsWhiteSpace(c)));
        return written.StartsWith("global::", StringComparison.Ordinal) ? written["global::".Length..] : written;
    }
}
