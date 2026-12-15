using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// One filesystem mutation proposed by a migration rule. File writes, file deletions, and
/// empty-directory removals all flow through this single discriminated union.
/// </summary>
internal abstract record WorkspaceEdit
{
    private WorkspaceEdit(string path) => Path = path;

    public string Path { get; init; }

    /// <summary>Creates a new file (when <see cref="Expected"/> is null) or replaces an existing file.</summary>
    internal sealed record WriteFile : WorkspaceEdit
    {
        public WriteFile(
            string path,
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
        public DeleteFile(string path, byte[] expected)
            : base(path)
        {
            Expected = expected;
        }

        public byte[] Expected { get; init; }
    }

    /// <summary>Removes an obsolete directory only if empty (optionally pruning empty descendants first).</summary>
    internal sealed record DeleteEmptyDirectory : WorkspaceEdit
    {
        public DeleteEmptyDirectory(string path, bool recursive = false)
            : base(path)
        {
            Recursive = recursive;
        }

        public bool Recursive { get; init; }
    }

    internal static WriteFile Create(string path, byte[] content) => new(path, null, content);

    internal static WriteFile CreateText(string path, string text, bool withBom = false) =>
        new(path, null, TextContent.From(text, withBom).Encode());

    internal static WriteFile Replace(
        string path,
        byte[] expected,
        byte[] proposed,
        Func<ReadOnlySpan<byte>, bool>? acceptsLaterRevision = null
    ) => new(path, expected, proposed, acceptsLaterRevision);

    internal static DeleteFile Delete(string path, byte[] expected) => new(path, expected);

    internal static DeleteEmptyDirectory DeleteDirectory(string path, bool recursive = false) => new(path, recursive);
}
