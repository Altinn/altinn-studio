using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.ProjectFile;

/// <summary>
/// Locates attributes for the two library packages that this editor updates. The domain
/// recognizes additional packages, including experimental builds, for its other readers.
/// </summary>
internal static class AltinnPackageReferences
{
    public static string? PackageName(string? id)
    {
        var name = FormsAppLibrary.FindName(id);
        return name is FormsAppLibrary.ApiPackageName or FormsAppLibrary.CorePackageName ? name : null;
    }

    /// <summary>
    /// The released package of <c>Altinn.App.Api</c> or <c>Altinn.App.Core</c>, for its own name or the name its pull
    /// request builds carry (<c>Altinn.App.Api.Experimental</c>), which the upgrade moves to the released package.
    /// </summary>
    public static string? ReleasedName(string? id)
    {
        var name = FormsAppLibrary.FindName(id?.Trim());
        if (name is null || !name.EndsWith(FormsAppLibrary.ExperimentalSuffix, StringComparison.Ordinal))
            return name;
        return name[..^FormsAppLibrary.ExperimentalSuffix.Length];
    }

    // Version is MSBuild item metadata. Retain its actual XML spelling so that a
    // later dependency repair updates the same attribute instead of adding a second one.
    internal static XAttribute? VersionAttribute(XElement reference) =>
        reference
            .Attributes()
            .SingleOrDefault(attribute =>
                attribute.Name.Namespace == XNamespace.None
                && attribute.Name.LocalName.Equals("Version", StringComparison.OrdinalIgnoreCase)
            );

    public static IEnumerable<PackageReference> Read(XDocument? document) =>
        Find(document).Select(item => new PackageReference(item.Name, item.Version?.Value));

    public static IEnumerable<(string Name, XAttribute? Version)> Find(XDocument? document)
    {
        foreach (var element in document?.Root?.Elements("ItemGroup").Elements("PackageReference") ?? [])
        {
            var id = element.Attribute("Include")?.Value.Trim();
            if (PackageName(id) is { } name)
                yield return (name, VersionAttribute(element));
        }
    }
}
