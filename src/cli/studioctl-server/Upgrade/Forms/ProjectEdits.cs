using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Forms;

internal sealed class ProjectEdits(MigrationRun run, AppPath path, ProjectFileWriter writer)
{
    public void Package(string name, string version, string target)
    {
        writer.SetPackageReferenceVersion(name, version, target == name ? null : target);
        var message =
            target == name
                ? $"Set {name} to {version} in {path}."
                : $"Replaced {name} with {target} {version} in {path}.";
        run.Report(Finding.Changed("project.packageFloor", message, [new Evidence(path, Symbol: name)]));
    }

    public void Framework(string framework, string message)
    {
        writer.SetProperty("TargetFramework", framework);
        run.Report(Finding.Changed("project.frameworkMoved", message, [new Evidence(path, Symbol: "TargetFramework")]));
    }
}
