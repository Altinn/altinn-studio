using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// One filesystem mutation proposed by a migration rule. File writes, file deletions, and
/// empty-directory removals all flow through this single discriminated union using canonical <see cref="AppPath"/>s.
/// </summary>
internal abstract record WorkspaceEdit
{
    private WorkspaceEdit(AppPath path) => Path = path;

    public AppPath Path { get; init; }

    /// <summary>Creates a new file (when <see cref="Expected"/> is null) or replaces an existing file.</summary>
    internal sealed record WriteFile : WorkspaceEdit
    {
        public WriteFile(
            AppPath path,
            byte[]? expected,
            byte[] proposed,
            Func<ReadOnlySpan<byte>, bool>? acceptsLaterRevision = null
        )
            : base(path)
        {
            Expected = expected;
            Proposed = proposed;
            AcceptsLaterRevision = acceptsLaterRevision;
        }

        public byte[]? Expected { get; init; }
        public byte[] Proposed { get; init; }
        public Func<ReadOnlySpan<byte>, bool>? AcceptsLaterRevision { get; init; }
    }

    /// <summary>Deletes an existing file whose current bytes match <see cref="Expected"/>.</summary>
    internal sealed record DeleteFile : WorkspaceEdit
    {
        public DeleteFile(AppPath path, byte[] expected)
            : base(path)
        {
            Expected = expected;
        }

        public byte[] Expected { get; init; }
    }

    /// <summary>Removes an obsolete directory only if empty (optionally pruning empty descendants first).</summary>
    internal sealed record DeleteEmptyDirectory : WorkspaceEdit
    {
        public DeleteEmptyDirectory(AppPath path, bool recursive = false)
            : base(path)
        {
            Recursive = recursive;
        }

        public bool Recursive { get; init; }
    }

    internal static WriteFile Create(AppPath path, byte[] content) => new(path, null, content);

    internal static WriteFile CreateText(AppPath path, TextContent content) => new(path, null, content.Encode());

    internal static WriteFile CreateText(AppPath path, string text, TextFormat? format = null) =>
        CreateText(path, TextContent.Create(text, format ?? TextFormat.Default));

    internal static WriteFile Replace(
        AppPath path,
        byte[] expected,
        byte[] proposed,
        Func<ReadOnlySpan<byte>, bool>? acceptsLaterRevision = null
    ) => new(path, expected, proposed, acceptsLaterRevision);

    internal static DeleteFile Delete(AppPath path, byte[] expected) => new(path, expected);

    internal static DeleteEmptyDirectory DeleteDirectory(AppPath path, bool recursive = false) => new(path, recursive);
}
