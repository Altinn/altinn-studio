using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Project declarations and their locations, independent of how an upgrade is displayed.</summary>
internal static class ProjectEvidence
{
    public static string Relative(string root, string file) =>
        Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');

    public static UpgradeEvidence File(string path, int line = 0, string symbol = "") =>
        new(path.Replace(Path.DirectorySeparatorChar, '/'), line, symbol);
}

internal enum FrameworkDeclarationIssue
{
    Missing,
    Multiple,
    UnsupportedLocation,
    Conditional,
    CustomImport,
    ImportedFramework,
}

internal sealed record FrameworkDeclaration(FrameworkDeclarationIssue Issue, string Target) : UpgradeDetail;

internal sealed record FrameworkTarget(string Current, string Target) : UpgradeDetail;

internal sealed record FrameworkReadFailure(string Target, FileFailure Error) : UpgradeDetail;

internal sealed record AppPackageTarget(string MinimumVersion, string Framework, ValueList<PackageVersionEdit> Changes)
    : UpgradeDetail;

internal sealed record AssemblyRename(string Previous, string Replacement) : UpgradeDetail;

internal sealed record DockerImageTarget(string Tag) : UpgradeDetail;

/// <summary>Other projects sharing a framework definition may move with a dependent project.</summary>
internal sealed record SharedFramework(string Path, ValueList<string> OtherProjects);

internal sealed record DependentFramework(string Current, string Target, SharedFramework? Shared = null)
    : UpgradeDetail;

internal sealed record DependentEditFailure(
    string Current,
    string Target,
    string Definition,
    bool LeftChanged,
    FileFailure? WriteFailure
) : UpgradeDetail;

// Tool diagnostics and absolute paths belong to the local response only.
internal sealed record ProjectLoadFailure(string Diagnostic, string? Framework = null) : UpgradeDetail;

internal sealed record StudioSourcePath(string Path) : UpgradeDetail;

internal sealed record PackageSearchDiagnostic(string Diagnostic) : UpgradeDetail;
