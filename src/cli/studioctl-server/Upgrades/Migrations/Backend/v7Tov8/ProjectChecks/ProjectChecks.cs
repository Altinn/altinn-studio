using System.Xml.Linq;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.ProjectFile;
using NuGet.Versioning;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.Backend.v7Tov8.ProjectChecks;

internal static class ProjectChecks
{
    public static bool SupportedSourceVersion(string projectFile, string targetVersion)
    {
        var target = NuGetVersion.Parse(targetVersion);
        var project = XDocument.Load(projectFile);
        var hasApi = false;
        // Check the same references ProjectFileRewriter updates, including conditional item groups.
        foreach (var reference in project.Elements().Elements("ItemGroup").Elements("PackageReference"))
        {
            var package = reference.Attribute("Include")?.Value;
            if (package is not ("Altinn.App.Api" or "Altinn.App.Core"))
                continue;

            var version = PinnedPackageVersion.Parse(reference.Attribute("Version")?.Value);
            if (version is null || version.Major < 7 || version > target)
                return false;

            hasApi |= package == "Altinn.App.Api";
        }

        return hasApi;
    }
}
