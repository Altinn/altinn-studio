using Altinn.Studio.AppUpgrade.Backend.v7Tov8.BackendUpgrade;
using Altinn.Studio.AppUpgrade.Frontend.Fev3Tov4.FrontendUpgrade;
using Altinn.Studio.AppUpgrade.v8Tov9;

namespace Altinn.Studio.AppUpgrade;

/// <summary>
/// Adapts the version-specific entry points, including their legacy return codes, to the planning API.
/// Only the private workspace is passed to migrations as an editable project.
/// </summary>
internal static class UpgradeMigrations
{
    internal const string ProjectFile = "App/App.csproj";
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
                new V8Tov9UpgradeOptions(
                    ProjectFolder: workspace.Root,
                    ProjectFile: ProjectFile,
                    TargetMajorVersion: DefaultV9TargetMajorVersion,
                    TargetFramework: DefaultV9TargetFramework,
                    SkipCsprojUpgrade: false,
                    ConvertPackageReferences: request.ConvertPackageReferences,
                    StudioRoot: request.StudioRoot,
                    Report: report,
                    Error: error,
                    CancellationToken: cancellationToken,
                    OriginalProjectFolder: request.ProjectFolder,
                    Journal: workspace.Journal,
                    Source: workspace.Description
                )
            );

        var code = request.Target switch
        {
            UpgradeTarget.FrontendV4 => await FrontendUpgrade.RunAsync(
                new FrontendUpgradeOptions(
                    ProjectFolder: workspace.Root,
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
            UpgradeTarget.BackendV8 => await BackendUpgrade.RunAsync(
                new BackendUpgradeOptions(
                    ProjectFolder: workspace.Root,
                    ProjectFile: ProjectFile,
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
