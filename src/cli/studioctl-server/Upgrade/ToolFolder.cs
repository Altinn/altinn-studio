using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// The private folder that holds an app as files, for the tools that need one, such as a restore and a build. The
/// folder a person has the app in is never given to a tool.
/// <para>
/// Only derived values and the final check run tools here, one at a time. They may replace an app file for a tool
/// through <see cref="AppFolder.Replace"/>. Before the next use the folder puts back the bytes of the requested
/// snapshot. What a tool leaves beside the app's files, such as build output, stays for the next tool.
/// </para>
/// </summary>
internal sealed class ToolFolder(string appFolder = ".") : IDisposable
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly Lock _foldersLock = new();
    private readonly List<DirectoryInfo> _isolated = [];
    private readonly Dictionary<AppPath, Written> _written = [];
    private DirectoryInfo? _folder;

    /// <summary>Runs a tool in the folder, with the files of a snapshot in it.</summary>
    public async Task<T> Use<T>(AppSnapshot app, Func<AppFolder, Task<T>> tool, CancellationToken token)
    {
        await _oneAtATime.WaitAsync(token);
        try
        {
            _folder ??= Directory.CreateTempSubdirectory("studioctl-upgrade-");
            var folder = new AppFolder(_folder.FullName, app, WriteFile);
            Write(app, folder, token);
            return await tool(folder);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    /// <summary>
    /// Runs a tool in an isolated temporary folder without waiting for <see cref="Use{T}"/>, so independent tools
    /// such as package discovery and semantic analysis can overlap.
    /// </summary>
    public async Task<T> UseIsolated<T>(
        AppSnapshot app,
        Func<AppFolder, Task<T>> tool,
        CancellationToken token,
        Func<AppPath, bool>? filter = null
    )
    {
        var isolated = Directory.CreateTempSubdirectory("studioctl-upgrade-");
        lock (_foldersLock)
            _isolated.Add(isolated);

        var written = new Dictionary<AppPath, Written>();
        var folder = new AppFolder(
            isolated.FullName,
            app,
            (path, file, content) => WriteTo(written, path, file, content)
        );
        foreach (var path in app.Paths)
        {
            token.ThrowIfCancellationRequested();
            if (filter is not null && !filter(path))
                continue;
            var content = app.Find(path)?.Content ?? throw new InvalidOperationException($"No {path}.");
            WriteTo(written, path, new FileInfo(folder.File(path)), content);
        }
        return await tool(folder);
    }

    public Finding InApp(Finding finding)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var replacement = Path.TrimEndingDirectorySeparator(appFolder);
        var message = finding.Message;
        if (_folder is { } shared)
            message = message.Replace(shared.FullName, replacement, comparison);

        List<DirectoryInfo>? extras;
        lock (_foldersLock)
            extras = _isolated.Count == 0 ? null : [.. _isolated];
        if (extras is not null)
        {
            foreach (var extra in extras)
                message = message.Replace(extra.FullName, replacement, comparison);
        }
        return message == finding.Message ? finding : finding with { Message = message };
    }

    public void Dispose()
    {
        _oneAtATime.Dispose();
        DeleteQuietly(_folder);
        List<DirectoryInfo> extras;
        lock (_foldersLock)
        {
            extras = [.. _isolated];
            _isolated.Clear();
        }
        foreach (var extra in extras)
            DeleteQuietly(extra);
    }

    private static void DeleteQuietly(DirectoryInfo? folder)
    {
        try
        {
            folder?.Delete(recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A tool can still hold a file for a moment after it ended. The folder is in the temporary files of the
            // machine, which are cleaned without us.
        }
    }

    // Makes the app's files in the folder those of the snapshot. A file is written when the folder does not have that
    // content, or when a tool has touched it since it was written.
    private void Write(AppSnapshot app, AppFolder folder, CancellationToken token)
    {
        var files = app.Paths.ToHashSet();
        foreach (var gone in _written.Keys.Where(path => !files.Contains(path)).ToList())
        {
            File.Delete(folder.File(gone));
            _written.Remove(gone);
        }

        foreach (var path in files)
        {
            token.ThrowIfCancellationRequested();
            var content = app.Find(path)?.Content ?? throw new InvalidOperationException($"No {path}.");
            var file = new FileInfo(folder.File(path));
            if (
                _written.TryGetValue(path, out var written)
                && ReferenceEquals(written.Content, content)
                && file.Exists
                && file.Length == written.Length
                && file.LastWriteTimeUtc == written.At
            )
                continue;

            WriteFile(path, file, content);
        }
    }

    private void WriteFile(AppPath path, FileInfo file, AppFileContent content) =>
        WriteTo(_written, path, file, content);

    private static void WriteTo(
        Dictionary<AppPath, Written> target,
        AppPath path,
        FileInfo file,
        AppFileContent content
    )
    {
        Directory.CreateDirectory(file.DirectoryName ?? throw new InvalidOperationException($"No folder for {path}."));
        File.WriteAllBytes(file.FullName, content.Bytes.Span);
        file.Refresh();
        target[path] = new Written(content, file.Length, file.LastWriteTimeUtc);
    }

    private sealed record Written(AppFileContent Content, long Length, DateTime At);
}

/// <summary>
/// An app as files in a folder, for a tool. It knows which of the files are the app's, since a tool leaves others
/// beside them.
/// </summary>
internal sealed class AppFolder(string root, AppSnapshot app, Action<AppPath, FileInfo, AppFileContent> write)
{
    /// <summary>The folder, which has the app's files at their paths in the app.</summary>
    public string Path { get; } = root;

    /// <summary>The snapshot the folder was populated from.</summary>
    internal AppSnapshot Snapshot => app;

    /// <summary>The paths of the app's files.</summary>
    public IEnumerable<AppPath> Files => app.Paths;

    /// <summary>Where a file of the app is in the folder.</summary>
    public string File(AppPath path) => System.IO.Path.Combine([Path, .. path.Value.Split('/')]);

    /// <summary>What a file of the app has in it in the folder, or <c>null</c> when it is not there.</summary>
    public byte[]? Read(AppPath path) =>
        System.IO.File.Exists(File(path)) ? System.IO.File.ReadAllBytes(File(path)) : null;

    /// <summary>Replaces the private copy for this use only, even if the size and timestamp stay the same.</summary>
    public void Replace(AppPath path, TextContent content)
    {
        var file = app.Find(path) ?? throw new InvalidOperationException($"No {path}.");
        write(file.Path, new FileInfo(File(file.Path)), new AppFileContent(content));
    }

    /// <summary>The file of the app that is at a place in the folder, or <c>null</c> when what is there is not the app's.</summary>
    public AppPath? AppFile(string file)
    {
        var relative = System.IO.Path.GetRelativePath(Path, file).Replace(System.IO.Path.DirectorySeparatorChar, '/');
        return AppPath.TryParse(relative, out var path) ? app.Find(path)?.Path : null;
    }
}
