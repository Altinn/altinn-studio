using System.Security.AccessControl;
using System.Security.Cryptography;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// The folder a person has the app in. It is read into the first snapshot of an upgrade, and it is written to only
/// when a plan is applied.
/// </summary>
internal sealed class Checkout
{
    private readonly string _root;

    public Checkout(string folder)
    {
        _root = Path.GetFullPath(folder);
    }

    /// <summary>
    /// The app as the folder has it. A file is read when something first asks for its content. Version control, build
    /// output and editor state are not part of the app.
    /// </summary>
    public AppSnapshot Read(CancellationToken token)
    {
        var files = new List<KeyValuePair<AppPath, AppFileContent>>();
        foreach (var file in Files(_root, token))
        {
            var relative = Path.GetRelativePath(_root, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!AppPath.TryParse(relative, out var path))
                throw new IOException($"The app has a file at a path that cannot be upgraded: {relative}");
            files.Add(new(path, new AppFileContent(() => File.ReadAllBytes(file))));
        }
        return AppSnapshot.Create(files, IgnoresCase(_root), EnclosingCheckout.Find(_root));
    }

    /// <summary>
    /// Writes the changes of a plan. Every file is checked before the first one is written: it must be as the plan
    /// read it, and it must be possible to write. A file is replaced in one step, so a reader sees the old file or
    /// the new one. Files are written before files are deleted, and a folder that deleting leaves empty is deleted
    /// too. No other folder is, since an empty folder that was there belongs to the person.
    /// <para>
    /// Cancelling stops it before the first file is written and not after: a migration takes what it finds in one
    /// file as the reason to change another, so an app with some of the changes can look finished to the next run.
    /// </para>
    /// </summary>
    public void Apply(IReadOnlyList<FileWrite> writes, Action<AppPath>? applied, CancellationToken token)
    {
        var targets = new List<(FileWrite Write, string File)>();
        foreach (var write in writes)
        {
            token.ThrowIfCancellationRequested();
            var file = Resolve(write.Path);
            EnsureUnchanged(write, file);
            if (write.Before is not null)
                Writable(file, write);
            targets.Add((write, file));
        }

        token.ThrowIfCancellationRequested();
        foreach (var (write, file) in targets.OrderBy(target => target.Write.After is null))
        {
            EnsureUnchanged(write, file);
            if (write.After is null)
            {
                File.Delete(file);
                DeleteEmptied(Path.GetDirectoryName(file));
            }
            else
                Write(file, write.After.Bytes.Span, replaces: write.Before is not null);
            applied?.Invoke(write.Path);
        }
    }

    private static void EnsureUnchanged(FileWrite write, string file)
    {
        if (
            Directory.Exists(file)
            || (write.Before is null ? File.Exists(file) : !File.Exists(file) || Hash(file) != write.Before.Hash)
        )
            throw new IOException($"File changed since the upgrade was planned: {write.Path}");
    }

    private static void Writable(string file, FileWrite write)
    {
        if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0)
            throw new UnauthorizedAccessException($"Cannot change the read-only file {write.Path}.");
        if (OperatingSystem.IsWindows())
        {
            // Windows refuses to replace a file that another program has open, and to delete one that a program has
            // open without sharing that. Find it out before anything is written.
            using var probe = new FileInfo(file).Create(
                FileMode.Open,
                FileSystemRights.Delete,
                write.After is null ? FileShare.ReadWrite | FileShare.Delete : FileShare.None,
                bufferSize: 1,
                FileOptions.None,
                fileSecurity: null
            );
        }
    }

    private static void Write(string file, ReadOnlySpan<byte> content, bool replaces)
    {
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(file) ?? throw new IOException(file));
        var temporary = Path.Combine(folder.FullName, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temporary, content);
            if (replaces && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(file));
            File.Move(temporary, file, overwrite: replaces);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    // Deletes a folder that a deleted file left empty, and the folders that this leaves empty, up to the app's own.
    private void DeleteEmptied(string? folder)
    {
        while (
            folder is not null && folder.Length > _root.Length && !Directory.EnumerateFileSystemEntries(folder).Any()
        )
        {
            Directory.Delete(folder);
            folder = Path.GetDirectoryName(folder);
        }
    }

    // The file a path names, which is never reached through a link, never inside version control, and has no existing
    // ancestor that is not a folder.
    private string Resolve(AppPath path)
    {
        var file = _root;
        var parts = path.Value.Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Equals(".git", StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Cannot write inside version control: {path}");
            file = Path.Combine(file, part);
            if (new FileInfo(file).LinkTarget is not null)
                throw new IOException($"Cannot write through a link: {path}");
            if (i < parts.Length - 1 && Path.Exists(file) && !Directory.Exists(file))
                throw new IOException($"Cannot write {path}: {string.Join('/', parts[..(i + 1)])} is not a folder.");
        }
        return file;
    }

    private static IEnumerable<string> Files(string directory, CancellationToken token)
    {
        bool? hasProject = null;
        foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (
                item.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)
                || item is DirectoryInfo && item.Name == ".vs"
                // Build output sits beside a project file. A folder named bin or obj elsewhere can be a task's UI folder.
                || item is DirectoryInfo
                    && item.Name is "bin" or "obj"
                    && (hasProject ??= Directory.EnumerateFiles(directory, "*.csproj").Any())
            )
                continue;
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"An upgrade does not follow links: {item.FullName}");
            if (item is not DirectoryInfo)
                yield return item.FullName;
            else
            {
                foreach (var file in Files(item.FullName, token))
                    yield return file;
            }
        }
    }

    // Whether the folder is on a file system where names that differ only in case are one file.
    private static bool IgnoresCase(string folder)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(folder);
        var name = Path.GetFileName(trimmed);
        var parent = Path.GetDirectoryName(trimmed);
        var swapped = new string([
            .. name.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)),
        ]);
        return string.IsNullOrEmpty(parent) || swapped == name
            ? OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            : Directory.Exists(Path.Combine(parent, swapped));
    }

    private static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
