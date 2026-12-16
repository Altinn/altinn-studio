using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// The private folder that holds an app as files, for the tools that need one, such as a restore and a build. The
/// folder a person has the app in is never given to a tool.
/// <para>
/// Tools use it one at a time, each with the snapshot it works on written out first. What a tool leaves beside the
/// app's files, such as build output, stays for the next tool.
/// </para>
/// </summary>
internal sealed class ToolFolder : IDisposable
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly Dictionary<AppPath, Written> _written = [];
    private DirectoryInfo? _folder;

    /// <summary>Runs a tool in the folder, with the files of a snapshot in it.</summary>
    public async Task<T> Use<T>(AppSnapshot app, Func<AppFolder, Task<T>> tool, CancellationToken token)
    {
        await _oneAtATime.WaitAsync(token);
        try
        {
            _folder ??= Directory.CreateTempSubdirectory("studioctl-upgrade-");
            var folder = new AppFolder(_folder.FullName, app);
            Write(app, folder, token);
            return await tool(folder);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    public void Dispose()
    {
        _oneAtATime.Dispose();
        try
        {
            _folder?.Delete(recursive: true);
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

            Directory.CreateDirectory(
                file.DirectoryName ?? throw new InvalidOperationException($"No folder for {path}.")
            );
            File.WriteAllBytes(file.FullName, content.Bytes.Span);
            file.Refresh();
            _written[path] = new Written(content, file.Length, file.LastWriteTimeUtc);
        }
    }

    private sealed record Written(AppFileContent Content, long Length, DateTime At);
}

/// <summary>
/// An app as files in a folder, for a tool. It knows which of the files are the app's, since a tool leaves others
/// beside them.
/// </summary>
internal sealed class AppFolder
{
    private readonly AppSnapshot _app;

    internal AppFolder(string path, AppSnapshot app)
    {
        Path = path;
        _app = app;
    }

    /// <summary>The folder, which has the app's files at their paths in the app.</summary>
    public string Path { get; }

    /// <summary>The paths of the app's files.</summary>
    public IEnumerable<AppPath> Files => _app.Paths;

    /// <summary>Where a file of the app is in the folder.</summary>
    public string File(AppPath path) => System.IO.Path.Combine([Path, .. path.Value.Split('/')]);

    /// <summary>What a file of the app has in it in the folder, or <c>null</c> when it is not there.</summary>
    public byte[]? Read(AppPath path) =>
        System.IO.File.Exists(File(path)) ? System.IO.File.ReadAllBytes(File(path)) : null;

    public void Write(AppPath path, TextContent content) => System.IO.File.WriteAllBytes(File(path), content.Encode());

    /// <summary>The file of the app that is at a place in the folder, or <c>null</c> when what is there is not the app's.</summary>
    public AppPath? AppFile(string file)
    {
        var relative = System.IO.Path.GetRelativePath(Path, file).Replace(System.IO.Path.DirectorySeparatorChar, '/');
        return AppPath.TryParse(relative, out var path) ? _app.Find(path)?.Path : null;
    }
}
