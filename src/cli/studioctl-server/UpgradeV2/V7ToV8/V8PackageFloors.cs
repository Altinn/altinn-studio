using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.UpgradeV2.V7ToV8;

internal sealed class V8PackageFloors : IMigration
{
    // Direct dependencies of Altinn.App.Api 8.7.0 for net8.0.
    private static readonly Dictionary<string, NuGetVersion> _minimums = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Swashbuckle.AspNetCore"] = NuGetVersion.Parse("9.0.3"),
        ["Azure.Identity"] = NuGetVersion.Parse("1.14.2"),
        ["Azure.Extensions.AspNetCore.Configuration.Secrets"] = NuGetVersion.Parse("1.4.0"),
        ["Azure.Monitor.OpenTelemetry.Exporter"] = NuGetVersion.Parse("1.4.0"),
    };

    public string Id => "project.packageFloors";
    public string Name => "Package dependency floors";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        migration.Runs(run =>
        {
            if (run.Open(project) is { } file)
                PackageMinimums.Raise(
                    run,
                    file,
                    ProjectFile.Read(file.Document),
                    _minimums,
                    major: 8,
                    requireExact: true
                );
        });
    }
}
