using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.ProjectFile;

/// <summary>
/// The direct references both project checks and edits must see. Compare IDs as NuGet does and preserve their
/// spelling in the project, including conditional item groups. An absent version still counts as a reference.
/// </summary>
internal static class AltinnPackageReferences
{
    public static IEnumerable<PackageReference> Read(XDocument? document) =>
        Find(document).Select(item => new PackageReference(item.Name, item.Version?.Value));

    public static IEnumerable<(string Name, XAttribute? Version)> Find(XDocument? document)
    {
        foreach (var element in document?.Root?.Elements("ItemGroup").Elements("PackageReference") ?? [])
        {
            var id = element.Attribute("Include")?.Value;
            if (string.Equals(id, FormsAppLibrary.ApiPackageName, StringComparison.OrdinalIgnoreCase))
                yield return (FormsAppLibrary.ApiPackageName, element.Attribute("Version"));
            else if (string.Equals(id, FormsAppLibrary.CorePackageName, StringComparison.OrdinalIgnoreCase))
                yield return (FormsAppLibrary.CorePackageName, element.Attribute("Version"));
        }
    }
}
