using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades;

/// <summary>
/// The files visible to one run, including the changes made by earlier rules. Keep only the
/// latest metadata revision. A fresh read also detects changes made outside the candidate writer.
/// </summary>
internal sealed class AppFiles(string root) : AppSource
{
    private MetadataRevision? _metadata;

    internal string Root => root;

    internal async Task<MetadataRevision?> ReadMetadata(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = Find(root, AppPaths.Metadata);
        return file is null ? null : ObserveMetadata(file, await File.ReadAllBytesAsync(file, token));
    }

    internal TaskBindings ReadBindings()
    {
        var reader = new TaskBindingReader();
        if (Find(root, AppPaths.Metadata) is { } file)
        {
            var revision = ObserveMetadata(file, File.ReadAllBytes(file));
            reader.ReadMetadata(revision.Path, revision.Bindings);
        }
        if (Find(root, AppPaths.Process) is { } process)
            reader.Read(ObservedPath(process), File.ReadAllBytes(process));
        return reader.Build();
    }

    private MetadataRevision ObserveMetadata(string file, byte[] bytes)
    {
        if (_metadata is null || !_metadata.Matches(bytes))
            _metadata = new MetadataRevision(root, ObservedPath(file), bytes);
        return _metadata;
    }

    private AppFilePath ObservedPath(string file)
    {
        var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
        return TryCreatePath(relative, out var path)
            ? path
            : throw new InvalidDataException($"Invalid app document path: {relative}");
    }

    // Standalone layout transformations also accept the App directory itself. Select the
    // boundary before looking for UI documents, even if the repository has a sibling ui folder.
    internal static string UiDirectory(string folder)
    {
        var directory = new DirectoryInfo(folder);
        var project = directory.Name == AppPaths.App && !Directory.Exists(Path.Combine(folder, AppPaths.App));
        return Path.Combine(folder, project ? AppPaths.ProjectRelative(AppPaths.Ui) : AppPaths.Ui);
    }

    internal static string? Find(string repository, string path)
    {
        var file = SafePath.Resolve(repository, path);
        return File.Exists(file) ? file : null;
    }
}
