using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the <c>using</c> directives of <c>Microsoft.Azure.KeyVault</c> and <c>Microsoft.Rest</c>, and the
/// namespaces in them, from a file that uses nothing of the namespace. v8 brought their packages to the app with
/// <c>JWTCookieAuthentication</c> and the app libraries, and v9 does not, so such a directive, often one an IDE left,
/// keeps the app from compiling. <see cref="RemovedPlatformCredentialApis.AuthenticationPackageDependencies"/> reports
/// the directives that stay.
/// </summary>
/// <remarks>
/// Only the compiler tells that nothing in a file uses a namespace, so without the project nothing is removed, and
/// <see cref="NamespaceUses.MayUse"/> says when the compiler cannot speak for a file. The file is read as it was before
/// the upgrade, as <see cref="UnusedApplicationInsightsUsings"/> does. An alias and a global using stay. Nothing is
/// removed of a namespace whose package the app's project references itself, since the app keeps it.
/// </remarks>
internal sealed class AuthenticationPackageDependencyUsings : IMigration
{
    /// <summary>
    /// The namespaces, each with the start of the names of the packages that provide it. The app keeps a namespace
    /// when its project references such a package.
    /// </summary>
    internal static readonly IReadOnlyList<(string Namespace, string Packages)> Namespaces =
    [
        ("Microsoft.Azure.KeyVault", "Microsoft.Azure.KeyVault"),
        ("Microsoft.Rest", "Microsoft.Rest.ClientRuntime"),
    ];

    public string Id => "csharp.authenticationPackageDependencyUsings";
    public string Name => "Unused Microsoft.Azure.KeyVault and Microsoft.Rest usings";
    public string CleanMessage => "No unused using directives of Microsoft.Azure.KeyVault and Microsoft.Rest";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Reads(FormsAppFiles.Project);
        var code = migration.Edits(V8Code.Files);
        var source = migration.ReadsSource(V8Code.Files);
        migration.Runs(run =>
        {
            var projectRead = run.Read(project);
            var projectFile = projectRead is null ? null : ProjectFile.Read(projectRead.Document);
            var lost = Namespaces
                .Where(item => !Provided(projectFile, item.Namespace))
                .Select(item => item.Namespace)
                .ToList();
            if (lost.Count == 0)
                return;

            var files = run.Open(code);
            if (!files.Any(file => Usings(file.Root, lost).Any()))
                return;

            var before = run.Read(source).ToDictionary(file => file.Path);
            foreach (var file in files)
            {
                if (!before.TryGetValue(file.Path, out var original))
                    continue;

                var used = lost.Where(@namespace => NamespaceUses.MayUse(original, name => Within(name, @namespace)))
                    .ToHashSet(StringComparer.Ordinal);
                var directives = Usings(file.Root, lost)
                    .Where(directive => Imported(directive, lost) is { } @namespace && !used.Contains(@namespace))
                    .ToList();
                if (directives.Count == 0)
                    continue;

                run.Report(
                    Finding.Changed(
                        "v9.csharp.authenticationPackageDependencyUsings",
                        $"Removed the using directive(s) of Microsoft.Azure.KeyVault and Microsoft.Rest in {file.Path}: nothing in the file uses them, and v9 apps do not get their packages from the app libraries.",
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

    /// <summary>
    /// Whether the app's project references a package that provides the namespace. Without the project, it does not.
    /// </summary>
    internal static bool Provided(ProjectFile? project, string @namespace)
    {
        var packages = Namespaces.First(item => item.Namespace == @namespace).Packages;
        return project?.References.Packages.Any(package =>
            package.Operation == ProjectReferenceItems.Operation.Include
            && (
                package.Name.Equals(packages, StringComparison.OrdinalIgnoreCase)
                || package.Name.StartsWith(packages + ".", StringComparison.OrdinalIgnoreCase)
            )
        )
            is true;
    }

    // The plain directives, also with using static, that import one of the namespaces.
    private static IEnumerable<UsingDirectiveSyntax> Usings(CompilationUnitSyntax root, IReadOnlyList<string> lost)
    {
        var index = CSharpFileIndex.Of(root);
        if (!lost.Any(index.HasNamespaceTokens))
            return [];
        return root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Where(directive =>
                directive.Alias is null
                && directive.GlobalKeyword.IsKind(SyntaxKind.None)
                && Imported(directive, lost) is not null
            );
    }

    // The namespace of those a directive imports, or of the type it imports with using static.
    private static string? Imported(UsingDirectiveSyntax directive, IReadOnlyList<string> lost) =>
        directive.Name is { } name && Written(name) is var written
            ? lost.FirstOrDefault(@namespace => Within(written, @namespace))
            : null;

    private static bool Within(string name, string @namespace) =>
        name == @namespace || name.StartsWith(@namespace + ".", StringComparison.Ordinal);

    // The name without spaces, and without global:: in front, which names the same namespace.
    private static string Written(NameSyntax name)
    {
        var written = string.Concat(name.WithoutTrivia().ToString().Where(c => !char.IsWhiteSpace(c)));
        return written.StartsWith("global::", StringComparison.Ordinal) ? written["global::".Length..] : written;
    }
}
