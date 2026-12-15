using Altinn.Studio.Cli.Upgrade.Backend.v7Tov8.BackendUpgrade;
using Altinn.Studio.Cli.Upgrade.Frontend.Fev3Tov4.FrontendUpgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Adapts the version-specific entry points, including their legacy return codes, to the planning API.
/// Only the private workspace is passed to migrations as an editable project.
/// </summary>
internal abstract class UpgradeMigrations
{
    internal static UpgradeMigrations For(
        UpgradeRequest request,
        TextWriter output,
        TextWriter error,
        Func<string, string, CancellationToken, Task<UpgradeFinding?>>? findSdkProblem
    ) =>
        request.Target switch
        {
            UpgradeTarget.FrontendV4 or UpgradeTarget.BackendV8 => new LegacyImport(request.Target, output, error),
            UpgradeTarget.V9 => new V8Tov9Upgrade(
                request.ConvertPackageReferences
                    ? new V9UpgradeMode.UseStudioProjects(request.StudioRoot)
                    : new V9UpgradeMode.UpdateProject(),
                findSdkProblem,
                request.SkipBuildCheck
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Target, "Unsupported upgrade target."),
        };

    internal virtual Task<UpgradeOutcome?> Preflight(string source, UpgradeReport report, CancellationToken token) =>
        Task.FromResult<UpgradeOutcome?>(null);

    internal abstract Task<UpgradeOutcome> Run(
        UpgradeWorkspace workspace,
        UpgradeReport report,
        CancellationToken token
    );

    internal virtual UpgradeCandidate InspectCandidate(UpgradeWorkspace workspace, CancellationToken token) =>
        workspace.InspectCandidate(token);

    internal virtual UpgradeFinding? VerifyTarget(AppDescription source, AppDescription candidate) => null;
}

internal sealed class LegacyImport(UpgradeTarget target, TextWriter output, TextWriter error) : UpgradeMigrations
{
    private const string DefaultBackendTargetFramework = "net8.0";
    private const string DefaultFrontendTargetVersion = "4";
    private const string DefaultBackendTargetVersion = "8.7.0";
    private const string DefaultLayoutSetName = "form";
    private const string DefaultReceiptLayoutSetName = "receipt";
    private readonly List<string> _movedDirectories = [];

    internal override UpgradeCandidate InspectCandidate(UpgradeWorkspace workspace, CancellationToken token) =>
        workspace.InspectLegacyCandidate(DeletedDirectories(workspace.Root), token);

    internal IReadOnlyList<string> DeletedDirectories(string root) =>
        [
            .. _movedDirectories
                .Where(path => !Directory.Exists(UpgradeWorkspace.ResolvePath(root, path)))
                .OrderByDescending(path => path.Length)
                .ThenBy(path => path, StringComparer.Ordinal),
        ];

    internal override async Task<UpgradeOutcome> Run(
        UpgradeWorkspace workspace,
        UpgradeReport report,
        CancellationToken token
    )
    {
        if (target == UpgradeTarget.FrontendV4)
            TrackMovedDirectories(workspace.Root, AppPaths.Ui + "/" + AppPaths.LayoutsFolderName);

        var code = target switch
        {
            UpgradeTarget.FrontendV4 => await FrontendUpgrade.RunAsync(
                new FrontendUpgradeOptions(
                    ProjectFolder: workspace.Root,
                    TargetVersion: DefaultFrontendTargetVersion,
                    IndexFile: AppPaths.Index,
                    UiFolder: AppPaths.Ui + "/",
                    TextsFolder: AppPaths.Texts + "/",
                    LayoutSetName: DefaultLayoutSetName,
                    ApplicationMetadataFile: AppPaths.Metadata,
                    ReceiptLayoutSetName: DefaultReceiptLayoutSetName,
                    SkipIndexFileUpgrade: false,
                    SkipLayoutSetUpgrade: false,
                    SkipSettingsUpgrade: false,
                    SkipLayoutUpgrade: false,
                    ConvertGroupTitles: false,
                    SkipSchemaRefUpgrade: false,
                    SkipFooterUpgrade: false,
                    SkipCustomReceiptUpgrade: false,
                    SkipChecks: false,
                    Output: output,
                    Error: error,
                    CancellationToken: token
                )
            ),
            UpgradeTarget.BackendV8 => await BackendUpgrade.RunAsync(
                new BackendUpgradeOptions(
                    ProjectFolder: workspace.Root,
                    ProjectFile: AppPaths.Project,
                    ProcessFile: AppPaths.Process,
                    AppSettingsFolder: AppPaths.App,
                    TargetVersion: DefaultBackendTargetVersion,
                    TargetFramework: DefaultBackendTargetFramework,
                    SkipCodeUpgrade: false,
                    SkipProcessUpgrade: false,
                    SkipCsprojUpgrade: false,
                    SkipDockerfileUpgrade: false,
                    SkipAppSettingsUpgrade: false,
                    Output: output,
                    Error: error,
                    CancellationToken: token
                )
            ),
            _ => throw new InvalidOperationException($"Unsupported upgrade kind: {target}"),
        };
        return code switch
        {
            0 => UpgradeOutcome.Completed,
            2 => UpgradeOutcome.Unsupported,
            3 => UpgradeOutcome.Manual,
            _ => UpgradeOutcome.Failed,
        };
    }

    private void TrackMovedDirectories(string root, string sourceDirectory)
    {
        var sourcePath = UpgradeWorkspace.ResolvePath(root, sourceDirectory);
        if (!Directory.Exists(sourcePath))
            return;

        _movedDirectories.Add(sourceDirectory);
        foreach (var child in Directory.EnumerateDirectories(sourcePath, "*", SearchOption.AllDirectories))
            _movedDirectories.Add(Path.GetRelativePath(root, child).Replace(Path.DirectorySeparatorChar, '/'));
    }
}
