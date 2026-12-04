using System.Collections.Generic;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.AppContract;

/// <summary>
/// Decides the labels the build writes on an app's image: its runtime version, and the Altinn.App version it is built
/// on. The deploy and the runtime read them, and never infer them again.
/// </summary>
internal static class ImageLabels
{
    /// <summary>Reads the app in a directory, and decides its labels.</summary>
    public static ImageLabelsResult Decide(AppContractFile contract, AppDirectory app)
    {
        var reader = new AppDescriptionReader();
        app.ReadInto(reader);
        AppDescription description = reader.Build();

        DeploymentFile? deploymentFile = null;
        if (app.ReadText(DeploymentFile.Path) is { } yaml)
        {
            switch (DeploymentFile.Read(yaml))
            {
                case DeploymentFileResult.Invalid invalid:
                    return new ImageLabelsResult.Stopped(
                        $"{DeploymentFile.Path} is not valid.",
                        description,
                        invalid.Errors
                    );
                case DeploymentFileResult.Valid valid:
                    deploymentFile = valid.File;
                    break;
            }
        }

        RuntimeVersionDecision decision = RuntimeVersionDecision.Decide(
            description,
            deploymentFile is not null,
            deploymentFile?.DeclaredRuntimeVersion,
            contract.RuntimeVersions
        );
        if (decision is RuntimeVersionDecision.Stopped stopped)
        {
            return new ImageLabelsResult.Stopped(stopped.Reason, description, []);
        }

        var labels = new SortedDictionary<string, string>(System.StringComparer.Ordinal);
        if (decision is RuntimeVersionDecision.Decided decided)
        {
            labels[contract.RuntimeVersionLabel] = decided.Version.ToString();
        }

        if (AltinnAppVersion(description) is { } version)
        {
            labels[contract.AltinnAppVersionLabel] = version;
        }

        return new ImageLabelsResult.Decided(labels, decision, description);
    }

    // Only an exact version is recorded, since a floating one says nothing about what the image holds.
    private static string? AltinnAppVersion(AppDescription description) =>
        description switch
        {
            AppDescription.FormApp.V8OrEarlier { AltinnApp.SemanticVersion: { } version } => version.Value,
            AppDescription.FormApp.V9OrLater { AltinnApp.SemanticVersion: { } version } => version.Value,
            AppDescription.FormApp.Inconsistent { AltinnApp.SemanticVersion: { } version } => version.Value,
            _ => null,
        };
}

/// <summary>What deciding an image's labels gives.</summary>
internal abstract record ImageLabelsResult(AppDescription App)
{
    /// <summary>The labels, by name.</summary>
    internal sealed record Decided(
        IReadOnlyDictionary<string, string> Labels,
        RuntimeVersionDecision Decision,
        AppDescription App
    ) : ImageLabelsResult(App);

    /// <summary>The build has to stop.</summary>
    internal sealed record Stopped(string Reason, AppDescription App, IReadOnlyList<string> Details)
        : ImageLabelsResult(App);
}
