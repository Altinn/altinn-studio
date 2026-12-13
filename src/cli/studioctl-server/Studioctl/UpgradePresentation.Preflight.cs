using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    internal static string Problem(UpgradeFinding problem) =>
        problem switch
        {
            { Code: "checkout.missing", Detail: CheckoutLocation detail } =>
                $"projectFolder does not exist: {detail.Path}",
            { Code: "checkout.publicationFailed", Detail: GitDiagnostic detail } => detail.Diagnostic,
            { Code: "git.ignoredDestination" } =>
                $"Git ignores {problem.Subject}. No upgrade changes were staged. Check the ignore rules for this path.",
            { Code: "git.concurrentEdit" } => $"Cannot stage {problem.Subject} because it changed during the upgrade.",
            { Code: "checkout.dirty" } =>
                "The git repository has local changes. Commit or stash them before upgrading or run with --allow-dirty to ignore the check.",
            { Code: "checkout.statusFailed", Detail: GitDiagnostic detail } =>
                $"Could not determine whether the git repository has local changes: {detail.Diagnostic}. Fix the repository before upgrading.",
            { Code: "checkout.missingProject", Detail: CheckoutLocation detail } =>
                $"Project file does not exist: {detail.Path}",
            { Code: "project.packageTargetMismatch", Evidence: [{ PackageTarget: { } target }] } =>
                $"The planned {problem.Subject} does not preserve the app package references at version {target.MinimumVersion} or later within v{target.MajorVersion}. Check Altinn.App.Api and Altinn.App.Core. No changes were applied.",
            { Code: "project.unsupportedSource", Detail: CheckoutLocation detail } =>
                $"Version(s) in project file {detail.Path} are not supported for the 'v8Tov9' upgrade. "
                    + "This upgrade starts with apps on version 8.x.x and can resume apps already moved to 9.x.x. "
                    + "Please ensure Altinn.App.Api and any explicit Altinn.App.Core reference use the same supported major version.",
            { Code: "upgrade.interrupted", Detail: FileFailure detail } => FileError(detail),
            { Detail: SdkSelection sdk } => SdkMessage(problem.Code, sdk),
            _ => Fallback(problem),
        };

    private static string SdkMessage(string code, SdkSelection sdk)
    {
        var folder = sdk.Directory;
        var required = $"Upgrading to v9 requires .NET SDK {sdk.MinimumVersion} or newer.";
        var download = $"https://dotnet.microsoft.com/download/dotnet/{Version.Parse(sdk.MinimumVersion).Major}.0";
        var selected = $".NET SDK {sdk.Selected} is selected for {folder}. {required}";
        var available = $".NET SDK {sdk.Eligible} is available to dotnet in {folder}.";
        var message = code switch
        {
            "sdk.start" =>
                $"dotnet could not be started for {folder}: {sdk.StartError}. {required} SDK download: {download}.",
            "sdk.versionFailed" =>
                $"dotnet --version failed for {folder} (exit code {sdk.Probe?.ExitCode}). {required}",
            "sdk.invalidVersion" => $"Could not read the .NET SDK version dotnet selects for {folder}. {required}",
            "sdk.listStart" => $"{selected} dotnet --list-sdks could not be started: {sdk.StartError}.",
            "sdk.listFailed" => $"{selected} dotnet --list-sdks failed (exit code {sdk.Probe?.ExitCode}).",
            "sdk.notInstalled" =>
                $"{selected} No .NET SDK {sdk.MinimumVersion} or newer is available to dotnet in {folder}. SDK download: {download}."
                    + (sdk.GlobalJson is null ? "" : $" SDK selection is configured by {sdk.GlobalJson}."),
            "sdk.notSelected" when sdk.GlobalJson is null => $"{selected} {available} dotnet does not select it.",
            "sdk.notSelected" => $"{selected} {available} Set sdk.version in {sdk.GlobalJson} to {sdk.Eligible}"
                + (sdk.AllowPrerelease ? " and allowPrerelease to true." : "."),
            _ => throw new InvalidDataException($"Unknown SDK check {code}."),
        };
        if (sdk.Probe is not { } result)
            return message;

        var blocks = new List<string> { message };
        if (!string.IsNullOrWhiteSpace(result.StandardError))
            blocks.Add($"dotnet stderr:{Environment.NewLine}{result.StandardError.Trim()}");
        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
            blocks.Add($"dotnet stdout:{Environment.NewLine}{result.StandardOutput.Trim()}");
        return string.Join(Environment.NewLine + Environment.NewLine, blocks);
    }
}
