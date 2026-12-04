using System;
using System.Collections.Generic;
using System.IO;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.AppContract;

/// <summary>An app's files in a directory on disk, such as the build's clone of its repository.</summary>
internal sealed class AppDirectory : AppSource
{
    // The readers want project files, props files, an index page and settings files. Larger files are not those.
    private const long MaxReadSize = 4 << 20;
    private const int MaxFiles = 100_000;

    private static readonly HashSet<string> _skippedDirectories = new(StringComparer.Ordinal)
    {
        ".git",
        "bin",
        "obj",
        "node_modules",
    };

    private readonly string _root;

    public AppDirectory(string root)
    {
        _root = Path.GetFullPath(root);
    }

    /// <summary>Gives the reader every file it accepts. Symbolic links are not followed.</summary>
    /// <exception cref="IOException">The directory cannot be read, or has more files than an app has.</exception>
    public void ReadInto(IAppSourceReader reader)
    {
        int files = 0;
        var pending = new Stack<string>();
        pending.Push(_root);
        while (pending.TryPop(out string? directory))
        {
            foreach (FileSystemInfo entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                if (entry.LinkTarget is not null)
                {
                    continue;
                }

                if (entry is DirectoryInfo)
                {
                    if (!_skippedDirectories.Contains(entry.Name))
                    {
                        pending.Push(entry.FullName);
                    }

                    continue;
                }

                if (++files > MaxFiles)
                {
                    throw new IOException($"The app has more than {MaxFiles} files.");
                }

                string relative = Path.GetRelativePath(_root, entry.FullName).Replace('\\', '/');
                if (
                    TryCreatePath(relative, out AppFilePath? path)
                    && reader.Accepts(path)
                    && ((FileInfo)entry).Length <= MaxReadSize
                )
                {
                    reader.Read(path, File.ReadAllBytes(entry.FullName));
                }
            }
        }
    }

    /// <summary>The text of a file in the app, or <c>null</c> when the app does not have it.</summary>
    public string? ReadText(string relativePath)
    {
        string path = Path.Join(_root, relativePath);
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget is not null)
        {
            return null;
        }

        return file.Length <= MaxReadSize
            ? File.ReadAllText(path)
            : throw new IOException($"{relativePath} is larger than {MaxReadSize >> 20} MiB.");
    }
}
