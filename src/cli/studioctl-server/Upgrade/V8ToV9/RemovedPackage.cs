using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>Removes the app's own reference to a package that a v9 app must not reference itself.</summary>
internal sealed class RemovedPackage(PackageRemoval removal) : IMigration
{
    public string Id => removal.Id;
    public string Name => removal.Name;
    public string CleanMessage => $"No {removal.PackageId} package reference";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        migration.Runs(run =>
        {
            if (run.Open(project) is not { } file || !removal.Write(new ProjectFileWriter(file.Edit)))
                return;

            run.Report(
                Finding.Changed(
                    "project.packageRemoved",
                    $"Removed the {removal.PackageId} package reference from {file.Path}. {removal.Reason}",
                    [new Evidence(file.Path, Symbol: removal.PackageId)]
                )
            );
        });
    }
}
