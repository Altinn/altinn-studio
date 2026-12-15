using System;
using System.Collections.Generic;

namespace Altinn.Studio.Common.Domain.App;

// Reads a V9Description, whether or not the app turns out to be on v9.
internal sealed class V9DescriptionReader : IAppSourceReader
{
    private readonly SortedSet<string> _uiFolders = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public bool Needs(AppPath path) => UiFolder(path) is not null;

    /// <inheritdoc />
    public void Read(AppPath path, ReadOnlyMemory<byte> content) => Add(path);

    /// <inheritdoc />
    public void Read(AppPath path, string content) => Add(path);

    /// <summary>Describes the app from the files read so far.</summary>
    public V9Description Build() => new([.. _uiFolders]);

    private void Add(AppPath path)
    {
        if (UiFolder(path) is { } folder)
        {
            _uiFolders.Add(folder);
        }
    }

    private static string? UiFolder(AppPath path) =>
        AppPaths.TaskFolder(path.Value, AppPaths.Ui + "/", StringComparison.OrdinalIgnoreCase);
}
