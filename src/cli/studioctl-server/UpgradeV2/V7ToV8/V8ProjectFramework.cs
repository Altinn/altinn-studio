using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V7ToV8;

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
            foreach (
                var package in V7ToV8Upgrade
                    .References(read.References)
                    .Where(p => p.Version is not null && p.Version != V7ToV8Upgrade.TargetVersion)
                    .DistinctBy(p => p.Name)
            )
            {
                write.SetPackageReferenceVersion(package.Name, V7ToV8Upgrade.TargetVersion);
                run.Report(
                    Finding.Changed(
                        "project.packageFloor",
                        $"Set {package.Name} to {V7ToV8Upgrade.TargetVersion} in {file.Path}.",
                        [new Evidence(file.Path, Symbol: package.Name)]
                    )
                );
            }

            if (read.Properties.Any(p => p.Name == "TargetFramework" && p.Value != V7ToV8Upgrade.TargetFramework))
            {
                write.SetProperty("TargetFramework", V7ToV8Upgrade.TargetFramework);
                run.Report(
                    Finding.Changed(
                        "project.frameworkMoved",
                        $"Set TargetFramework to {V7ToV8Upgrade.TargetFramework} in {file.Path}.",
                        [new Evidence(file.Path, Symbol: "TargetFramework")]
                    )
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
