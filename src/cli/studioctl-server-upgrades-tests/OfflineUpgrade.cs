using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests;

/// <summary>Runs the file and syntax rules without loading a project or resolving dependencies.</summary>
internal static class OfflineUpgrade
{
    public static Task<UpgradeOutcome> Run(string folder, UpgradeReport? report = null, TextWriter? error = null) =>
        Run(
            folder,
            report ?? new UpgradeReport(),
            error ?? TextWriter.Null,
            null,
            TestContext.Current.CancellationToken
        );

    public static Task<UpgradeOutcome> Run(
        string folder,
        UpgradeReport report,
        TextWriter error,
        ChangeJournal? journal,
        CancellationToken cancellationToken
    ) =>
        V8Tov9Upgrade.Run(
            new V8Tov9UpgradeOptions(
                folder,
                AppPaths.Project,
                9,
                "net11.0",
                SkipCsprojUpgrade: true,
                ConvertPackageReferences: false,
                StudioRoot: null,
                Report: report,
                Error: error,
                CancellationToken: cancellationToken,
                SkipSemanticAnalysis: true,
                Journal: journal
            )
        );
}
