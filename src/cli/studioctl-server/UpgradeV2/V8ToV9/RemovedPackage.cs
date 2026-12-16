using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>Removes the app's own reference to a package that a v9 app must not reference itself.</summary>
/// <param name="id">Names the migration, since an upgrade has one for each package.</param>
/// <param name="name">What a person sees it as.</param>
/// <param name="packageId">The ID of the package.</param>
/// <param name="reason">Why a v9 app must not reference it, for a person who reads the finding.</param>
internal sealed class RemovedPackage(string id, string name, string packageId, string reason) : IMigration
{
    public string Id => id;
    public string Name => name;
    public string CleanMessage => $"No {packageId} package reference";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        migration.Runs(run =>
        {
            if (
                run.Open(project) is not { } file
                || !new ProjectFileWriter(file.Edit).RemovePackageReference(packageId)
            )
                return;

            run.Report(
                Finding.Changed(
                    "project.packageRemoved",
                    $"Removed the {packageId} package reference from {file.Path}. {reason}",
                    [new Evidence(file.Path, Symbol: packageId)]
                )
            );
        });
    }
}
