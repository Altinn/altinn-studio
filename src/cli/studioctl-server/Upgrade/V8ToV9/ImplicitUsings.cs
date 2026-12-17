using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Turns on the SDK's implicit usings in the app's project and makes <c>Altinn.App.Core.Features</c> a global using,
/// as the v9 app template does. The code of the v9 template and the code Altinn Studio generates for a v9 app leave
/// out the <c>using</c> directives these give.
/// </summary>
internal sealed class ImplicitUsings : IMigration
{
    private const string Property = "ImplicitUsings";
    private const string Enable = "enable";
    internal const string FeaturesNamespace = "Altinn.App.Core.Features";

    public string Id => "project.implicitUsings";
    public string Name => "Implicit usings";
    public string CleanMessage => $"Implicit usings already enabled with {FeaturesNamespace} as a global using";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        migration.Runs(run =>
        {
            if (run.Open(project) is not { } file)
                return;

            var said = ProjectFile.Read(file.Document);
            var write = new ProjectFileWriter(file.Edit);
            var values = said
                .Properties.Where(property =>
                    string.Equals(property.Name, Property, StringComparison.OrdinalIgnoreCase)
                )
                .ToList();
            if (values.Count == 0 || !values.All(property => ProjectGlobalUsings.Enables(property.Value)))
            {
                write.SetProperty(Property, Enable);
                run.Report(
                    Finding.Changed(
                        "project.implicitUsingsEnabled",
                        $"Enabled ImplicitUsings in {file.Path}.",
                        [new Evidence(file.Path, Symbol: Property)]
                    )
                );
            }

            if (!ProjectGlobalUsings.Of(said).Contains(FeaturesNamespace))
            {
                write.AddGlobalUsing(FeaturesNamespace);
                run.Report(
                    Finding.Changed(
                        "project.globalUsingAdded",
                        $"Added {FeaturesNamespace} as a global using in {file.Path}.",
                        [new Evidence(file.Path, Symbol: FeaturesNamespace)]
                    )
                );
            }
        });
    }
}
