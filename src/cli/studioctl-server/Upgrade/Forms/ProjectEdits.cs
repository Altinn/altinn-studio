using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Forms;

internal sealed class ProjectEdits(MigrationRun run, AppPath path, ProjectFileWriter writer)
{
    public void Package(string name, string version, string message)
    {
        writer.SetPackageReferenceVersion(name, version);
        run.Report(Finding.Changed("project.packageFloor", message, [new Evidence(path, Symbol: name)]));
    }

    public void Framework(string framework, string message)
    {
        writer.SetProperty("TargetFramework", framework);
        run.Report(Finding.Changed("project.frameworkMoved", message, [new Evidence(path, Symbol: "TargetFramework")]));
    }
}
