using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// The files visible to one run, including the changes made by earlier rules. Keep only the
/// latest revision of each document. A fresh read also detects changes made outside the candidate writer.
/// </summary>
internal sealed class AppFiles(string root) : AppSource
{
    private MetadataRevision? _metadata;
    private LayoutSetRevision? _layoutSets;

    internal string Root => root;

    internal async Task<MetadataRevision?> ReadMetadata(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = Find(root, AppPaths.Metadata);
        return file is null ? null : ObserveMetadata(file, await File.ReadAllBytesAsync(file, token));
    }

    internal MetadataRevision? ReadMetadata() =>
        Find(root, AppPaths.Metadata) is { } file ? ObserveMetadata(file, File.ReadAllBytes(file)) : null;

    internal LayoutSetRevision? ReadLayoutSets()
    {
        var file = Path.Combine(UiDirectory(root), AppPaths.LayoutSetsFileName);
        if (!File.Exists(file))
            return null;

        var bytes = File.ReadAllBytes(file);
        if (_layoutSets is null || !_layoutSets.Matches(bytes))
            _layoutSets = new LayoutSetRevision(bytes);
        return _layoutSets;
    }

    internal V9UiBindings ReadBindings()
    {
        var reader = new V9UiBindingReader();
        if (ReadMetadata() is { } revision)
            reader.ReadMetadata(revision.Path, revision.Document);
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

    // Use the same BOM detection as File.ReadAllText while retaining the exact input for an edit.
    internal static string DecodeText(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content, writable: false));
        return reader.ReadToEnd();
    }

    internal static string? Find(string repository, string path)
    {
        var file = SafePath.Resolve(repository, path);
        return File.Exists(file) ? file : null;
    }
}

/// <summary>The mapping used to select a model and the exact bytes a folder conversion may retire.</summary>
internal sealed class LayoutSetRevision
{
    private readonly byte[] _content;

    internal LayoutSetRevision(byte[] content)
    {
        _content = content;
        try
        {
            Document = V8LayoutSets.Parse(Utf8TextFile.Decode(content).Text, out var error);
            if (Document is null && error != default)
                Diagnostic = error.ToString();
        }
        catch (DecoderFallbackException)
        {
            InvalidEncoding = true;
        }
    }

    internal V8LayoutSets? Document { get; }
    internal string? Diagnostic { get; }
    internal bool InvalidEncoding { get; }

    internal bool Matches(ReadOnlySpan<byte> content) => content.SequenceEqual(_content);

    internal DocumentEdit Retire() => new(AppPaths.LayoutSetsFileName, [.. _content], null);
}
