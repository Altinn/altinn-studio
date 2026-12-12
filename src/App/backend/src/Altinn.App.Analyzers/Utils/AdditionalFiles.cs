namespace Altinn.App.Analyzers.Utils;

/// <summary>Finds the app's own files among the analysis's additional files.</summary>
internal static class AdditionalFiles
{
    internal static readonly string UiPrefix = AppPaths.ProjectRelative(AppPaths.Ui) + "/";

    internal static string NormalizedPath(AdditionalText file) => file.Path.Replace('\\', '/');

    internal static string LayoutPath(string folder, string page) =>
        $"{UiPrefix}{folder}/{AppPaths.LayoutsFolderName}/{page}.json";

    /// <summary>
    /// Only the settings of a direct child of the project's UI directory identify a task or subform.
    /// The global settings and files from other projects may be in the same compilation.
    /// </summary>
    internal static Dictionary<string, AdditionalText> FindUiFolders(
        ImmutableArray<AdditionalText> additionalFiles,
        string appRoot
    )
    {
        var uiRoot = appRoot + UiPrefix;
        var folders = new Dictionary<string, AdditionalText>(StringComparer.Ordinal);
        foreach (var file in additionalFiles)
        {
            if (AppPaths.TaskFolder(NormalizedPath(file), uiRoot, StringComparison.Ordinal) is { } folder)
            {
                folders[folder] = file;
            }
        }

        return folders;
    }

    /// <summary>
    /// The one file that matches <paramref name="predicate"/>, or null when none or more than one does. A single app
    /// project has exactly one of each of its files; more than one means a project layout an analysis cannot reason
    /// about, so it stays quiet rather than guessing.
    /// </summary>
    internal static AdditionalText? Single(
        ImmutableArray<AdditionalText> additionalFiles,
        Func<AdditionalText, bool> predicate
    )
    {
        AdditionalText? found = null;
        foreach (var file in additionalFiles)
        {
            if (!predicate(file))
                continue;

            if (found is not null)
                return null;

            found = file;
        }

        return found;
    }
}
