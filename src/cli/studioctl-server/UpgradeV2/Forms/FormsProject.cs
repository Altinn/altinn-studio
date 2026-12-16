using System.Globalization;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;

namespace Altinn.Studio.Cli.UpgradeV2.Forms;

/// <summary>The project before the upgrade. Only a compilation without errors can tell migrations what names mean.</summary>
internal sealed class FormsProject(string version, string libraryType)
{
    public const string Pattern = AppPaths.App + "/**/*.cs";

    public Derived<CSharpProject> Analysis() =>
        Derived.ByTools<CSharpProject>("csharp.analysis", "Semantic analysis", Load);

    private async Task<CSharpProject?> Load(DerivedRun run, AppFolder folder)
    {
        CSharpProject? project = null;
        string? problem;
        try
        {
            var loaded = await CSharpProjectLoader.Load(
                folder,
                AppPath.Parse(AppPaths.Project),
                new FilePattern(Pattern),
                run.Token
            );
            project = loaded.Project;
            problem = Problem(loaded, run.Token);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            problem = error.Message;
        }

        if (problem is null)
        {
            run.Report(
                Finding.Checked(
                    "analysis.semantic",
                    "Compiled the app against its current packages. The C# migrations know what every name in the code means."
                )
            );
            return project;
        }

        run.Report(
            Finding.Warning(
                "analysis.syntax",
                $"Could not compile the app against its current packages: {problem}. The upgrade still runs. The C# migrations work from what each file says, and may leave more for you to check."
            )
        );
        return null;
    }

    /// <summary>Why a loaded project cannot say what the names in the app mean, or <c>null</c> when it can.</summary>
    internal string? Problem(LoadedCSharpProject loaded, CancellationToken token)
    {
        if (loaded.Compilation is not { } compilation)
            return "the project gave no compilation";
        // PlatformServices v6 also declares the type used to recognise v7.
        if (
            !compilation
                .GetTypesByMetadataName(libraryType)
                .Any(type => type.ContainingAssembly.Name == FormsAppLibrary.CorePackageName)
        )
        {
            var cause = loaded.Failures is [var first, ..]
                ? first
                : $"is the app on {version} packages, and is the SDK it targets installed?";
            return $"the compilation does not find {version} of the app library ({cause})";
        }

        var errors = compilation.GetDiagnostics(token).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        return errors is [var error, ..]
            ? $"the app does not compile before the upgrade ({errors.Count} errors, the first is {error.Id} {error.GetMessage(CultureInfo.InvariantCulture)})"
            : null;
    }
}
