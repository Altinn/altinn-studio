using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.AppUpgrade.v8Tov9;

/// <summary>File-based rules operate on the same repository root as the app description.</summary>
internal static class AppFiles
{
    // Standalone layout transformations also accept the App directory itself. Select the
    // boundary before looking for UI documents, even if the repository has a sibling ui folder.
    public static string UiDirectory(string folder)
    {
        var directory = new DirectoryInfo(folder);
        var project = directory.Name == AppPaths.App && !Directory.Exists(Path.Combine(folder, AppPaths.App));
        return Path.Combine(folder, project ? AppPaths.ProjectRelative(AppPaths.Ui) : AppPaths.Ui);
    }

    public static string? Find(string repository, string path)
    {
        var file = Path.Combine(repository, path);
        return File.Exists(file) ? file : null;
    }
}
