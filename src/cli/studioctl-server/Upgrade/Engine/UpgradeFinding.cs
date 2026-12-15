using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>What a finding means, independent of how a client renders it.</summary>
internal enum UpgradeFindingKind
{
    Changed,
    Checked,
    Unchanged,
    Info,
    Warning,
    Manual,
    Failed,
}

/// <summary>
/// One decision or outcome with a stable code, co-located message and repository-relative evidence.
/// </summary>
internal sealed record UpgradeFinding(
    string Code,
    UpgradeFindingKind Kind,
    string Message,
    ValueList<UpgradeEvidence> Evidence = default
)
{
    internal bool RequiresManualWork => Kind == UpgradeFindingKind.Manual;
    internal bool IsFailure => Kind == UpgradeFindingKind.Failed;

    /// <summary>The producing rule, shared with progress, steps and changed file owners.</summary>
    public string? RuleId { get; init; }

    internal static UpgradeFinding Manual(
        string code,
        string message,
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeFindingKind.Manual, message, evidence);

    internal static UpgradeFinding Warning(
        string code,
        string message,
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeFindingKind.Warning, message, evidence);

    internal static UpgradeFinding Info(string code, string message, IReadOnlyList<UpgradeEvidence>? evidence = null) =>
        Create(code, UpgradeFindingKind.Info, message, evidence);

    internal static UpgradeFinding Changed(
        string code,
        string message,
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeFindingKind.Changed, message, evidence);

    internal static UpgradeFinding Checked(
        string code,
        string message,
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeFindingKind.Checked, message, evidence);

    internal static UpgradeFinding Skip(string code, string message, IReadOnlyList<UpgradeEvidence>? evidence = null) =>
        Create(code, UpgradeFindingKind.Unchanged, message, evidence);

    internal static UpgradeFinding Failed(
        string code,
        string message,
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeFindingKind.Failed, message, evidence);

    internal static UpgradeFinding Failed(string code, Exception exception) => Failed(code, FormatException(exception));

    internal static string FormatException(Exception exception)
    {
        const string hint =
            "Make sure you have write access to the app folder, and that no other program (for example Visual Studio, "
            + "VS Code or a running app) has the files open. Close it, then run the upgrade again.";
        var accessDenied = exception switch
        {
            UnauthorizedAccessException => true,
            FileNotFoundException
            or DirectoryNotFoundException
            or DriveNotFoundException
            or PathTooLongException
            or EndOfStreamException => false,
            IOException => true,
            _ => false,
        };
        return accessDenied ? $"{exception.Message} {hint}" : exception.Message;
    }

    private static UpgradeFinding Create(
        string code,
        UpgradeFindingKind kind,
        string message,
        IReadOnlyList<UpgradeEvidence>? evidence
    )
    {
        var separator = code.IndexOf('.');
        if (separator <= 0 || separator == code.Length - 1)
            throw new ArgumentException("Expected a topic and action, separated by a dot.", nameof(code));
        return new(code, kind, message, evidence is null ? default : [.. evidence]);
    }
}

/// <summary>A repository-relative location. Line is one-based, or zero for a whole file.</summary>
internal sealed record UpgradeEvidence(string Path, int Line = 0, string Symbol = "")
{
    internal static string Relative(string root, string file) =>
        System.IO.Path.GetRelativePath(root, file).Replace(System.IO.Path.DirectorySeparatorChar, '/');

    internal static UpgradeEvidence File(string path, int line = 0, string symbol = "") =>
        new(path.Replace(System.IO.Path.DirectorySeparatorChar, '/'), line, symbol);

    internal static UpgradeEvidence InApp(string relativePath, int line = 0, string symbol = "") =>
        new(AppPaths.App + "/" + relativePath.Replace(System.IO.Path.DirectorySeparatorChar, '/'), line, symbol);
}
