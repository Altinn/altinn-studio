namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Why a particular analysis cannot be trusted. Compiler and MSBuild diagnostics are local
/// details. Neither a Roslyn object nor a formatted error is needed to choose the fallback.
/// </summary>
internal abstract record CompilationIssue : UpgradeDetail
{
    internal sealed record Load(string Diagnostic) : CompilationIssue;

    internal sealed record Restore(int ExitCode, string? Diagnostic) : CompilationIssue;

    internal sealed record NoSourceCompilation : CompilationIssue;

    internal sealed record MissingSourceApi(CompilationIssue? Cause) : CompilationIssue;

    internal sealed record SourceErrors(int Count, string Code, string Diagnostic) : CompilationIssue;

    internal sealed record NoTargetCompilation : CompilationIssue;

    internal sealed record MissingTargetApi : CompilationIssue;

    internal sealed record MissingFramework : CompilationIssue;

    internal sealed record MissingReference(string Code, string Diagnostic) : CompilationIssue;

    internal sealed record Configuration(string Name, CompilationIssue Issue) : CompilationIssue;
}

internal sealed record SourceAnalysis(TimeSpan Elapsed, CompilationIssue? Problem) : UpgradeDetail
{
    internal UpgradeFinding Finding() =>
        Problem is null
            ? UpgradeFinding.Checked("analysis.semantic", this)
            : UpgradeFinding.Review("analysis.syntax", this);
}
