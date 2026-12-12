using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.Backend.v7Tov8.ProjectChecks;

internal static class ProjectChecks
{
    public static bool SupportedSourceVersion(string projectFile, string targetVersion)
    {
        var target = NuGetVersion.Parse(targetVersion);
        var project = XDocument.Load(projectFile);
        var hasApi = false;
        foreach (var reference in AltinnPackageReferences.Read(project))
        {
            var version = PinnedPackageVersion.Parse(reference.Version);
            if (version is null || version.Major < 7 || version > target)
                return false;

            hasApi |= reference.Name == FormsAppLibrary.ApiPackageName;
        }

        return hasApi;
    }
}
