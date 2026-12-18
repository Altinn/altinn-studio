using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Forms;

/// <summary>
/// Updates the .NET SDK and ASP.NET runtime base image tags in the root <c>Dockerfile</c> to match the target
/// framework.
/// </summary>
internal sealed class DockerfileImages(string targetFramework, Func<AppPath?, Finding?> noImage) : IMigration
{
    internal const string SdkRepository = "mcr.microsoft.com/dotnet/sdk";
    internal const string AspNetRepository = "mcr.microsoft.com/dotnet/aspnet";

    private readonly string _imageTag = ImageTagFor(targetFramework);

    public string Id => "project.dockerfile";
    public string Name => "Dockerfile";
    public string CleanMessage => $"Already targets .NET image tag '{_imageTag}'";

    public void Define(MigrationBuilder migration)
    {
        var dockerfile = migration.Edits(FormsAppFiles.Dockerfile);
        migration.Runs(run => Update(run, run.Open(dockerfile), _imageTag, noImage));
    }

    /// <summary>
    /// Sets the tag of the .NET SDK and ASP.NET Core images in a Dockerfile, or reports what <paramref name="noImage"/>
    /// gives for a Dockerfile without them, or for none.
    /// </summary>
    internal static void Update(
        MigrationRun run,
        OpenFile<DockerfileDocument>? file,
        string imageTag,
        Func<AppPath?, Finding?> noImage
    )
    {
        if (file is null)
        {
            if (noImage(null) is { } missingFile)
                run.Report(missingFile);
            return;
        }

        var write = new DockerfileWriter(file.Edit);
        var changed = new List<Evidence>();
        var foundDotnetImage = false;
        foreach (var image in file.Document.BaseImages)
        {
            if (!IsDotnetBaseImage(image.Repository) || image.Tag is null)
                continue;

            foundDotnetImage = true;
            if (string.Equals(image.Tag, imageTag, StringComparison.Ordinal))
                continue;

            write.SetTag(image, imageTag);
            changed.Add(new Evidence(file.Path, image.Line, "FROM"));
        }

        if (changed.Count > 0)
        {
            run.Report(
                Finding.Changed("project.imageTagUpdated", $"Updated to .NET image tag '{imageTag}'.", [.. changed])
            );
            return;
        }

        if (!foundDotnetImage && noImage(file.Path) is { } problem)
            run.Report(problem);
    }

    internal static bool IsDotnetBaseImage(string repository) =>
        string.Equals(repository, SdkRepository, StringComparison.Ordinal)
        || string.Equals(repository, AspNetRepository, StringComparison.Ordinal);

    internal static string ImageTagFor(string targetFramework)
    {
        var version = targetFramework.StartsWith("net", StringComparison.OrdinalIgnoreCase)
            ? targetFramework["net".Length..]
            : targetFramework;
        return $"{version}-alpine";
    }
}
