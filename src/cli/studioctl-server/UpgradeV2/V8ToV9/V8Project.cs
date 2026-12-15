using System.Globalization;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// The project of the app as it was before the upgrade, which compiles against v8 of the app library. It has a value
/// only when the app compiles without errors: a migration that asks what a name means must be able to trust the
/// answer.
/// </summary>
internal static class V8Project
{
    public const string Id = "csharp.analysis";

    // A type that v8 of the app library has, by which a compilation shows that it found the library.
    private const string V8Type = "Altinn.App.Core.Features.IProcessTaskEnd";

    public static readonly Derived<CSharpProject> Value = Derived.ByTools<CSharpProject>(Id, "Semantic analysis", Load);

    private static async Task<CSharpProject?> Load(DerivedRun run, AppFolder folder)
    {
        CSharpProject? project = null;
        string? problem;
        try
        {
            var loaded = await CSharpProjectLoader.Load(
                folder,
                AppPath.Parse(AppPaths.Project),
                FormsAppFiles.Code.Pattern,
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

    /// <summary>Why a loaded project cannot say what the names in a v8 app mean, or <c>null</c> when it can.</summary>
    internal static string? Problem(LoadedCSharpProject loaded, CancellationToken token)
    {
        if (loaded.Compilation is not { } compilation)
            return "the project gave no compilation";
        if (compilation.GetTypeByMetadataName(V8Type) is null)
        {
            var cause = loaded.Failures is [var first, ..]
                ? first
                : "is the app on v8 packages, and is the SDK it targets installed?";
            return $"the compilation does not find v8 of the app library ({cause})";
        }

        var errors = compilation.GetDiagnostics(token).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        return errors is [var error, ..]
            ? $"the app does not compile before the upgrade ({errors.Count} errors, the first is {error.Id} {error.GetMessage(CultureInfo.InvariantCulture)})"
            : null;
    }
}
