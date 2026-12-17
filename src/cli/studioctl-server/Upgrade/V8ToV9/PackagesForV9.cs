using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Moves referenced packages that depend on <c>Altinn.App.Core</c> or <c>Altinn.App.Api</c> from a version built for
/// an older app library to the lowest listed version built for v9 and compatible with the chosen target.
/// </summary>
/// <remarks>
/// A package built for v8 often asks NuGet only for <c>Altinn.App.Core</c> 8.0.0 or later, so the app builds on v9
/// and then fails at startup with a <c>TypeLoadException</c> when ASP.NET loads types that implement v8 interfaces.
/// </remarks>
internal sealed class PackagesForV9 : IMigration
{
    public string Id => "project.packagesForV9";
    public string Name => "Packages built for v9";
    public string CleanMessage => "No referenced packages built for an older Altinn.App";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        var packages = migration.Needs(V9Packages.Value);
        migration.Runs(run =>
        {
            if (run.Open(project) is not { } file)
                return;

            var references = ProjectFile.Read(file.Document).References.Packages;
            if (run.Get(packages) is not { } plan)
            {
                foreach (var (id, _) in PackageVersions.GroupOtherPackages(references))
                    run.Report(PackageChoice.Unknown(file.Path, id).Finding);
                return;
            }

            var write = new ProjectFileWriter(file.Edit);
            foreach (var choice in plan.OtherPackages)
            {
                if (choice.Move is { } move)
                {
                    // The dependency floor may already have raised this package above the replacement.
                    if (!references.Any(item => item.Name == move.Id && item.Version == move.From))
                        continue;
                    move.Write(write);
                }

                run.Report(choice.Finding);
            }
        });
    }
}
