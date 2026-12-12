using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.Backend.v7Tov8.BackendUpgrade;
using Altinn.Studio.Cli.Upgrade.Frontend.Fev3Tov4.FrontendUpgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>
/// Adapts the version-specific migrations to a single planning operation. Rules see the working
/// copy in both modes. Only the host can publish a candidate to the caller's checkout.
/// </summary>
internal static class UpgradePlanner
{
    internal const string DefaultProjectFile = "App/App.csproj";
    private const string DefaultProcessFile = "App/config/process/process.bpmn";
    private const string DefaultAppSettingsFolder = "App";
    private const string DefaultBackendTargetFramework = "net8.0";
    private const string DefaultV9TargetFramework = "net11.0";
    private const int DefaultV9TargetMajorVersion = 9;
    private const string DefaultFrontendTargetVersion = "4";
    private const string DefaultBackendTargetVersion = "8.7.0";
    private const string DefaultIndexFile = "App/views/Home/Index.cshtml";
    private const string DefaultUiFolder = "App/ui/";
    private const string DefaultTextsFolder = "App/config/texts/";
    private const string DefaultLayoutSetName = "form";
    private const string DefaultApplicationMetadataFile = "App/config/applicationmetadata.json";
    private const string DefaultReceiptLayoutSetName = "receipt";

    public static async Task<(int ExitCode, UpgradeCandidate? Candidate)> PrepareAsync(
        AppUpgradeRequest request,
        UpgradeWorkspace workspace,
        UpgradeRun run,
        CancellationToken cancellationToken
    )
    {
        var code = await RunUpgradeAsync(
            request with
            {
                ProjectFolder = workspace.Root,
            },
            request.ProjectFolder,
            workspace.Journal,
            run.Output,
            run.Error,
            run.Report,
            cancellationToken
        );
        cancellationToken.ThrowIfCancellationRequested();
        if (code == 0 && run.Report.HasManualWork)
            code = 3;
        if (!run.Report.CanApply || V8Tov9Upgrade.IsError(code))
            return (code, null);

        run.Phase("Verify");
        run.Activity("Checking proposed changes");
        return (code, workspace.InspectCandidate(cancellationToken, request.Kind == UpgradeKinds.V9));
    }

    private static Task<int> RunUpgradeAsync(
        AppUpgradeRequest request,
        string originalFolder,
        ChangeJournal journal,
        TextWriter output,
        TextWriter error,
        UpgradeReport report,
        CancellationToken cancellationToken
    )
    {
        return request.Kind switch
        {
            UpgradeKinds.FrontendV4 => FrontendUpgrade.RunAsync(
                new FrontendUpgradeOptions(
                    ProjectFolder: request.ProjectFolder,
                    TargetVersion: DefaultFrontendTargetVersion,
                    IndexFile: DefaultIndexFile,
                    UiFolder: DefaultUiFolder,
                    TextsFolder: DefaultTextsFolder,
                    LayoutSetName: DefaultLayoutSetName,
                    ApplicationMetadataFile: DefaultApplicationMetadataFile,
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
            UpgradeKinds.BackendV8 => BackendUpgrade.RunAsync(
                new BackendUpgradeOptions(
                    ProjectFolder: request.ProjectFolder,
                    ProjectFile: DefaultProjectFile,
                    ProcessFile: DefaultProcessFile,
                    AppSettingsFolder: DefaultAppSettingsFolder,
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
            UpgradeKinds.V9 => V8Tov9Upgrade.RunAsync(
                new V8Tov9UpgradeOptions(
                    ProjectFolder: request.ProjectFolder,
                    ProjectFile: DefaultProjectFile,
                    TargetMajorVersion: DefaultV9TargetMajorVersion,
                    TargetFramework: DefaultV9TargetFramework,
                    SkipCsprojUpgrade: false,
                    ConvertPackageReferences: request.ConvertPackageReferences,
                    StudioRoot: request.StudioRoot,
                    Report: report,
                    Error: error,
                    CancellationToken: cancellationToken,
                    OriginalProjectFolder: originalFolder,
                    Journal: journal
                )
            ),
            _ => throw new InvalidOperationException($"Unsupported upgrade kind: {request.Kind}"),
        };
    }
}
