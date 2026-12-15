using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;

/// <summary>
/// The files planned for a UI folder, by path relative to it (with forward slashes). Writing never
/// overwrites: a folder left behind by an interrupted run, holding nothing but files identical to planned
/// ones, is completed rather than treated as a collision, so the migration can be re-run.
/// </summary>
internal sealed class UiFolderFiles
{
    private readonly SortedDictionary<string, byte[]> _files;

    public UiFolderFiles(IEnumerable<KeyValuePair<string, byte[]>> files)
    {
        _files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (path, content) in files)
            _files.Add(path, content);
    }

    /// <summary>A byte-for-byte copy of every file in <paramref name="folder"/>.</summary>
    public static UiFolderFiles CopyOf(UpgradeApp app, AppPath folder) =>
        new(
            app.EnumerateFiles(folder, "*", recursive: true, skipBuildOutput: false)
                .Select(file =>
                    KeyValuePair.Create(
                        (
                            file.RelativeTo(folder) ?? throw new InvalidDataException($"Unexpected path {file.Value}")
                        ).Value,
                        app.Read(file)?.Bytes.ToArray() ?? throw new IOException($"App file disappeared: {file.Value}")
                    )
                )
        );

    /// <summary>These files, with <paramref name="path"/> holding <paramref name="content"/> instead.</summary>
    public UiFolderFiles With(string path, byte[] content) =>
        new(_files.Where(file => file.Key != path).Append(KeyValuePair.Create(path, content)));

    /// <summary>
    /// Whether the files can be written to <paramref name="folder"/> without overwriting anything: it does
    /// not exist, or holds only files identical to planned ones.
    /// </summary>
    public bool CanWriteTo(UpgradeApp app, AppPath folder) =>
        !app.Exists(folder)
        && (
            !app.DirectoryExists(folder)
            || app.EnumerateFiles(folder, "*", recursive: true, skipBuildOutput: false)
                .All(file =>
                    file.RelativeTo(folder) is { } relative
                    && _files.TryGetValue(relative.Value, out var content)
                    && app.Read(file) is { } existing
                    && TextFile.IsEquivalentContent(existing.Bytes.Span, content)
                )
        );

    /// <summary>
    /// Proposes every file <paramref name="folder"/> does not have yet. Throws if a file there differs
    /// from its plan, which <see cref="CanWriteTo"/> rules out.
    /// </summary>
    public IReadOnlyList<WorkspaceEdit> PlanCopies(UpgradeApp app, AppPath folder)
    {
        var edits = new List<WorkspaceEdit>(_files.Count);
        foreach (var (relativePath, content) in _files)
        {
            var path = folder.Combine(relativePath);

            if (app.Read(path) is { } existing)
            {
                if (!TextFile.IsEquivalentContent(existing.Bytes.Span, content))
                    throw new InvalidOperationException(
                        $"Cannot write {path.Value}, because it exists with other content."
                    );
            }
            else
            {
                edits.Add(WorkspaceEdit.Create(path, content));
            }
        }
        return edits;
    }
}
