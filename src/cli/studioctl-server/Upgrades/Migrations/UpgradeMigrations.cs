using Altinn.Studio.Cli.Upgrade.Backend.v7Tov8.BackendUpgrade;
using Altinn.Studio.Cli.Upgrade.Frontend.Fev3Tov4.FrontendUpgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Adapts the version-specific entry points, including their legacy return codes, to the planning API.
/// Only the private workspace is passed to migrations as an editable project.
/// </summary>
internal static class UpgradeMigrations
{
    private const string DefaultBackendTargetFramework = "net8.0";
    private const string DefaultFrontendTargetVersion = "4";
    private const string DefaultBackendTargetVersion = "8.7.0";
    private const string DefaultLayoutSetName = "form";
    private const string DefaultReceiptLayoutSetName = "receipt";

    /// <summary>Check the final snapshot against the target that the migration actually selected.</summary>
    internal static UpgradeFinding? VerifyTarget(
        UpgradeTarget target,
        UpgradeLibrary library,
        AppDescription source,
        AppDescription candidate
    )
    {
        if (target != UpgradeTarget.V9 || library.Selected is not { } selected)
            return null;
        if (new ProjectChecks(source).PreservesPackageTarget(candidate, selected))
            return null;

        var declaration = UpgradeEvidence.File(AppPaths.Project) with
        {
            PackageTarget = new PackageTargetLocation(selected.Major, selected.Value, null, null),
        };
        return UpgradeFinding.Failed(
            "project.packageTargetMismatch",
            subject: AppPaths.Project,
            evidence: [declaration]
        );
    }

    internal static async Task<UpgradeOutcome> Run(
        UpgradeRequest request,
        UpgradeWorkspace workspace,
        TextWriter output,
        TextWriter error,
        UpgradeReport report,
        CancellationToken cancellationToken
    )
    {
        if (request.Target == UpgradeTarget.V9)
            return await V8Tov9Upgrade.Run(
                workspace,
                request.ConvertPackageReferences
                    ? new V9UpgradeMode.UseStudioProjects(request.StudioRoot)
                    : new V9UpgradeMode.UpdateProject(),
                report,
                cancellationToken
            );

        if (request.Target == UpgradeTarget.FrontendV4)
            workspace.Journal.TrackLegacyMove(AppPaths.Ui + "/" + AppPaths.LayoutsFolderName);

        var code = request.Target switch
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
                    CancellationToken: cancellationToken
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
                    CancellationToken: cancellationToken
                )
            ),
            _ => throw new InvalidOperationException($"Unsupported upgrade kind: {request.Target}"),
        };
        return code switch
        {
            0 => UpgradeOutcome.Completed,
            2 => UpgradeOutcome.Unsupported,
            3 => UpgradeOutcome.Manual,
            _ => UpgradeOutcome.Failed,
        };
    }
}
