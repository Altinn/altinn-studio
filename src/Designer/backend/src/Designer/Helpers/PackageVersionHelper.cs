#nullable disable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Xml.XPath;
using NuGet.Versioning;

namespace Altinn.Studio.Designer.Helpers;

public static class PackageVersionHelper
{
    /// <param name="csprojFilePath">The project file, or an MSBuild file it imports.</param>
    /// <param name="packageNames">The names of the package, in order of preference.</param>
    /// <param name="version">The version found.</param>
    /// <param name="ignoreConditionalReferences">
    /// Whether to skip a reference that has a condition, on itself or on an element around it. Designer cannot
    /// evaluate the condition, so such a reference may not apply.
    /// </param>
    public static bool TryGetPackageVersionFromCsprojFile(
        string csprojFilePath,
        IReadOnlyList<string> packageNames,
        out SemanticVersion version,
        bool ignoreConditionalReferences = false
    )
    {
        return TryGetPackageVersionFromCsprojXml(
            XDocument.Load(csprojFilePath),
            packageNames,
            out version,
            ignoreConditionalReferences
        );
    }

    public static bool TryGetPackageVersionFromCsprojContent(
        byte[] csprojContent,
        IReadOnlyList<string> packageNames,
        out SemanticVersion version
    )
    {
        using var stream = new MemoryStream(csprojContent, writable: false);
        return TryGetPackageVersionFromCsprojXml(
            XDocument.Load(stream),
            packageNames,
            out version,
            ignoreConditionalReferences: false
        );
    }

    private static bool TryGetPackageVersionFromCsprojXml(
        XDocument doc,
        IReadOnlyList<string> packageNames,
        out SemanticVersion version,
        bool ignoreConditionalReferences
    )
    {
        version = null;
        var packageReferences = doc.XPathSelectElements("//PackageReference")
            .Where(element => packageNames.Contains(element.Attribute("Include")?.Value))
            .Where(element =>
                !ignoreConditionalReferences
                || !element.AncestorsAndSelf().Any(ancestor => ancestor.Attribute("Condition") is not null)
            );

        foreach (var packageReference in packageReferences)
        {
            string versionString = packageReference.Attribute("Version")?.Value;
            if (string.IsNullOrEmpty(versionString))
            {
                continue;
            }

            // Ensure that we also handle pinned versions like [1.2.3]
            // TODO: Consider other version range formats if needed
            versionString = versionString.Replace("[", string.Empty).Replace("]", string.Empty);

            if (SemanticVersion.TryParse(versionString, out version))
            {
                return true;
            }
        }

        version = default;
        return false;
    }
}
