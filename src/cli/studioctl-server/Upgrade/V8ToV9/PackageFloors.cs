using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>Raises pins below what the packages NuGet resolved for v9 ask for.</summary>
internal sealed class PackageFloors : IMigration
{
    public string Id => "project.packageFloors";
    public string Name => "Package dependency floors";
    public string CleanMessage => $"No package references below the v{V9Packages.First.Major} dependency floors";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        var packages = migration.Needs(V9Packages.Value);
        migration.Runs(run =>
        {
            if (run.Open(project) is { } file && run.Get(packages) is { } resolved)
                PackageMinimums.Raise(
                    run,
                    file,
                    ProjectFile.Read(file.Document),
                    resolved.Minimums,
                    V9Packages.First.Major
                );
        });
    }
}
