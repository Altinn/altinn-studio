using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Turns on the SDK's implicit usings in the app's project and makes <c>Altinn.App.Core.Features</c> a global using,
/// as the v9 app template does. The code of the v9 template and the code Altinn Studio generates for a v9 app leave
/// out the <c>using</c> directives these give.
/// </summary>
internal sealed class ImplicitUsings : IMigration
{
    private const string Property = "ImplicitUsings";
    private const string Enable = "enable";
    private const string FeaturesNamespace = "Altinn.App.Core.Features";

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
            if (values.Count == 0 || !values.All(property => Enables(property.Value)))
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

            if (!Imports(said, FeaturesNamespace))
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

    // The SDK reads both.
    private static bool Enables(string value) =>
        string.Equals(value, Enable, StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    // An aliased or static using does not bring the types of the namespace into scope by their names. A Remove item
    // takes away what an earlier item included.
    private static bool Imports(ProjectFile file, string @namespace)
    {
        var imports = false;
        foreach (var global in file.Usings)
        {
            if (!string.Equals(global.Name, @namespace, StringComparison.Ordinal))
                continue;

            if (global.Operation == ProjectReferenceItems.Operation.Remove)
                imports = false;
            else if (global.Operation == ProjectReferenceItems.Operation.Include && !global.Aliased && !global.Static)
                imports = true;
        }

        return imports;
    }
}
