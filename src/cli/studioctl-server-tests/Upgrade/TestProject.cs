using Altinn.Studio.Cli.Upgrade;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// A project for an app that exists only in memory. It references the runtime, and libraries compiled from code
/// given here under the names the real ones have, since a migration asks which assembly declares a type.
/// </summary>
internal static class TestProject
{
    private static readonly Lazy<MetadataReference[]> _runtime = new(() =>
        [
            .. (
                AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string
                ?? throw new InvalidOperationException("The runtime does not say where its assemblies are.")
            )
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(path => MetadataReference.CreateFromFile(path)),
        ]
    );

    public static IEnumerable<MetadataReference> Runtime => _runtime.Value;

    public static AppSnapshot WithAnalysis(
        this AppSnapshot app,
        Derived<ProjectAnalysis> analysis,
        CSharpProject? project
    ) => app.Given(analysis, new ProjectAnalysis(project, null));

    public static CSharpProject WithLinkedSource(this CSharpProject project, string source)
    {
        var linked = CSharpSyntaxTree.ParseText(
            source,
            project.ParseOptions,
            "Shared/Shared.cs",
            cancellationToken: TestContext.Current.CancellationToken
        );
        return new(project.ParseOptions, project.WithoutCode.AddSyntaxTrees(linked));
    }

    public static CSharpProject Referencing(params (string Assembly, string Code)[] libraries) =>
        Referencing(CSharpDocument.WithoutProject, libraries);

    public static CSharpProject Referencing(
        CSharpParseOptions options,
        params (string Assembly, string Code)[] libraries
    )
    {
        var references = new List<MetadataReference>(Runtime);
        foreach (var (assembly, code) in libraries)
            references.Add(Library(assembly, code, references));
        return new(
            options,
            CSharpCompilation.Create(
                "App",
                references: references,
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            )
        );
    }

    internal static MetadataReference Library(
        string assembly,
        string code,
        IEnumerable<MetadataReference> references,
        string? filePath = null
    )
    {
        var compilation = CSharpCompilation.Create(
            assembly,
            [CSharpSyntaxTree.ParseText(code, cancellationToken: TestContext.Current.CancellationToken)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray(), filePath: filePath);
    }
}
