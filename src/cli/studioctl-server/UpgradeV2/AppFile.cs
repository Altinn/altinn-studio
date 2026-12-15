using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>Opens the bytes of a file as its document, or says why nothing in it can be read.</summary>
internal delegate bool AppFileParser<T>(
    ReadOnlySpan<byte> utf8,
    [NotNullWhen(true)] out T? document,
    [NotNullWhen(false)] out AppFileError? error
)
    where T : class, IAppDocument;

/// <summary>A kind of file in an app, by where it is. Migrations declare the kinds they read and edit.</summary>
internal abstract class AppFile
{
    private protected AppFile(AppPath path)
    {
        Path = path;
    }

    /// <summary>Where the file is in an app.</summary>
    public AppPath Path { get; }

    /// <summary>Whether one file can be of both kinds, so that an edit of one is seen through the other.</summary>
    internal bool Overlaps(AppFile other) => Path.Equals(other.Path, StringComparison.OrdinalIgnoreCase);

    // The document, or the AppFileError that says why there is none.
    internal abstract object Open(ReadOnlySpan<byte> utf8);
}

/// <summary>A kind of file in an app: where it is, and the document it is opened as.</summary>
internal sealed class AppFile<T> : AppFile
    where T : class, IAppDocument
{
    private readonly AppFileParser<T> _parse;

    public AppFile(string path, AppFileParser<T> parse)
        : base(AppPath.Parse(path))
    {
        _parse = parse;
    }

    internal override object Open(ReadOnlySpan<byte> utf8) =>
        _parse(utf8, out var document, out var error) ? document : error;
}
