using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Legacy.Backend.v7Tov8.ProjectChecks;

internal static class ProjectChecks
{
    public static bool SupportedSourceVersion(string projectFile, string targetVersion)
    {
        var target = SemanticVersion.Parse(targetVersion);
        var project = XDocument.Load(projectFile);
        var hasApi = false;
        foreach (var reference in AltinnPackageReferences.Read(project))
        {
            if (
                !FormsAppLibrary.TryParse(reference, out var library)
                || library.SemanticVersion is not { } version
                || version.Major < 7
                || version > target
            )
                return false;

            hasApi |= reference.Name == FormsAppLibrary.ApiPackageName;
        }

        return hasApi;
    }
}
