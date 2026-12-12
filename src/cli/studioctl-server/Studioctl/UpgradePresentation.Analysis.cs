using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string AnalysisText(UpgradeFinding finding) =>
        finding.Code switch
        {
            "analysis.semantic" =>
                $"Compiled the app against its current packages in {finding.RequireDetail<SourceAnalysis>().Elapsed.TotalSeconds:0.0}s - detection uses exact symbol information.",
            "analysis.syntax" when finding.Detail is SourceAnalysis { Problem: { } issue } source =>
                $"Semantic analysis unavailable after {source.Elapsed.TotalSeconds:0.0}s - falling back to "
                    + $"syntax-based detection ({CompilationText(issue)}). The upgrade still runs; detection may over-report.",
            "analysis.namesDisabled" => "Kept generated type names qualified because semantic analysis is disabled.",
            "analysis.targetUnavailable" =>
                $"Kept generated type names qualified: target analysis is unavailable ({CompilationText(finding.RequireDetail<CompilationIssue>())}).",
            "analysis.noTargetCompilation" =>
                "Kept generated type names qualified because the target project did not provide a compilation.",
            "analysis.conditionalCompilation" =>
                "Kept generated type names qualified because the app uses conditional compilation, so names cannot be verified for every set of preprocessor symbols.",
            "analysis.namesUnverified" =>
                "Kept generated type names qualified where simplification could not be verified.",
            "analysis.namesSimplified" =>
                $"Simplified generated type names in {finding.Evidence.Count} file(s) against the upgraded project's Debug and Release configurations.",
            "analysis.namesFailed" =>
                $"Could not finish simplifying generated type names ({finding.RequireDetail<CompilationIssue.Load>().Diagnostic}). Remaining names were kept qualified.",
            _ => Fallback(finding),
        };

    private static string CompilationText(CompilationIssue issue) =>
        issue switch
        {
            CompilationIssue.Load load => load.Diagnostic,
            CompilationIssue.Restore restore =>
                $"dotnet restore exited with {restore.ExitCode}{(restore.Diagnostic is null ? "" : $": {restore.Diagnostic}")}",
            CompilationIssue.NoSourceCompilation => "the project produced no compilation",
            CompilationIssue.MissingSourceApi source => "the compilation does not resolve the Altinn.App v8 API ("
                + (
                    source.Cause is null
                        ? "is the app on v8 packages, and is the SDK the app targets installed?"
                        : CompilationText(source.Cause)
                )
                + ")",
            CompilationIssue.SourceErrors errors =>
                $"the app does not compile before the upgrade ({errors.Count} error(s), first: {errors.Code} {errors.Diagnostic}); "
                    + "fix the build or proceed with syntax-based detection",
            CompilationIssue.NoTargetCompilation => "the target project produced no compilation",
            CompilationIssue.MissingFramework => "the target framework references are unavailable",
            CompilationIssue.MissingTargetApi => "the compilation does not resolve the Altinn.App v9 API",
            CompilationIssue.MissingReference reference =>
                $"the target references are incomplete ({reference.Code}: {reference.Diagnostic})",
            CompilationIssue.Configuration configuration =>
                $"{configuration.Name}: {CompilationText(configuration.Issue)}",
            _ => throw new ArgumentOutOfRangeException(nameof(issue)),
        };
}
