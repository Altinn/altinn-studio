using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V7ToV8;

internal sealed class V8ProjectFramework : IMigration
{
    public string Id => "project.framework";
    public string Name => "Project file";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        migration.Runs(run =>
        {
            if (run.Open(project) is not { } file)
            {
                run.Report(
                    Finding.Failed("checkout.missingProject", $"The app has no project file at {AppPaths.Project}.")
                );
                return;
            }

            var read = ProjectFile.Read(file.Document);
            var write = new ProjectFileWriter(file.Edit);
            var edits = new ProjectEdits(run, file.Path, write);
            foreach (
                var package in V7ToV8Upgrade
                    .References(read.References)
                    .Where(p => p.Version is not null)
                    .DistinctBy(p => p.Name)
            )
            {
                var target = FormsAppLibrary.FindBaseName(package.Name) ?? package.Name;
                if (target != package.Name || package.Version != V7ToV8Upgrade.TargetVersion)
                    edits.Package(package.Name, V7ToV8Upgrade.TargetVersion, target);
            }

            if (read.Properties.Any(p => p.Name == "TargetFramework" && p.Value != V7ToV8Upgrade.TargetFramework))
            {
                edits.Framework(
                    V7ToV8Upgrade.TargetFramework,
                    $"Set TargetFramework to {V7ToV8Upgrade.TargetFramework} in {file.Path}."
                );
            }

            if (write.IgnoreWarnings("1591", "1998"))
                run.Report(
                    Finding.Changed(
                        "project.ignoredWarnings",
                        $"Added missing warning codes to ignore CS1591 and CS1998 in {file.Path}.",
                        [new Evidence(file.Path, Symbol: "NoWarn")]
                    )
                );
        });
    }
}
