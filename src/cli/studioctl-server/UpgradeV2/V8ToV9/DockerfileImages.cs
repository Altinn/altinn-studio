using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Updates the .NET SDK and ASP.NET runtime base image tags in the root <c>Dockerfile</c> to match the target
/// framework of v9.
/// </summary>
internal sealed class DockerfileImages : IMigration
{
    private const string SdkRepository = "mcr.microsoft.com/dotnet/sdk";
    private const string AspNetRepository = "mcr.microsoft.com/dotnet/aspnet";

    private static readonly string _imageTag = ImageTagFor(ProjectFramework.TargetFramework);

    public string Id => "project.dockerfile";
    public string Name => "Dockerfile";
    public string CleanMessage => $"Already targets .NET image tag '{_imageTag}'";

    public void Define(MigrationBuilder migration)
    {
        var dockerfile = migration.Edits(FormsAppFiles.Dockerfile);
        migration.Runs(run =>
        {
            if (run.Open(dockerfile) is not { } file)
                return;

            var said = Dockerfile.Read(file.Document);
            var write = new DockerfileWriter(file.Edit);
            var changed = new List<Evidence>();
            var foundDotnetImage = false;
            foreach (var image in said.BaseImages)
            {
                if (!IsDotnetBaseImage(image.Repository) || image.Tag is null)
                    continue;

                foundDotnetImage = true;
                if (string.Equals(image.Tag, _imageTag, StringComparison.Ordinal))
                    continue;

                write.SetTag(image.Entry, _imageTag);
                changed.Add(new Evidence(file.Path, image.Entry.Line, "FROM"));
            }

            if (changed.Count > 0)
            {
                run.Report(
                    Finding.Changed(
                        "project.imageTagUpdated",
                        $"Updated to .NET image tag '{_imageTag}'.",
                        [.. changed]
                    )
                );
                return;
            }

            if (!foundDotnetImage)
            {
                run.Report(
                    Finding.Manual(
                        "project.noDotnetImage",
                        "No .NET base image found in the Dockerfile. Update the .NET version by hand to match the app.",
                        [new Evidence(file.Path)]
                    )
                );
            }
        });
    }

    private static bool IsDotnetBaseImage(string repository) =>
        string.Equals(repository, SdkRepository, StringComparison.Ordinal)
        || string.Equals(repository, AspNetRepository, StringComparison.Ordinal);

    private static string ImageTagFor(string targetFramework)
    {
        var version = targetFramework.StartsWith("net", StringComparison.OrdinalIgnoreCase)
            ? targetFramework["net".Length..]
            : targetFramework;
        return $"{version}-alpine";
    }
}
