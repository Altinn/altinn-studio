using System.Diagnostics.CodeAnalysis;
using System.IO.Enumeration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>Opens the bytes of a file as its document, or says why nothing in it can be read.</summary>
internal delegate bool AppFileParser<T>(
    ReadOnlySpan<byte> utf8,
    [NotNullWhen(true)] out T? document,
    [NotNullWhen(false)] out AppFileError? error
)
    where T : class, IAppDocument;

/// <summary>
/// A kind of file in an app: where such files are, and the document one is opened as. Migrations declare the kinds
/// they read and edit.
/// </summary>
internal abstract class AppFileKind
{
    private protected AppFileKind(FilePattern pattern)
    {
        Pattern = pattern;
    }

    /// <summary>The paths files of this kind have.</summary>
    public FilePattern Pattern { get; }

    // The kind whose document a file of this kind is opened as. Kinds that give the same share the document of a file.
    internal virtual AppFileKind OpenedAs => this;

    // The document, or the AppFileError that says why there is none.
    internal abstract object Open(ReadOnlySpan<byte> utf8);
}

/// <summary>A kind of file that an app has one of, at one path.</summary>
internal sealed class AppFile<T>(string path, AppFileParser<T> parse)
    : AppFileKind(new FilePattern(AppPath.Parse(path).Value))
    where T : class, IAppDocument
{
    internal override object Open(ReadOnlySpan<byte> utf8) =>
        parse(utf8, out var document, out var error) ? document : error;
}

/// <summary>A kind of file that an app has any number of, such as one text resource file for each language.</summary>
internal sealed class AppFileSet<T>(string pattern, AppFileParser<T> parse) : AppFileKind(new FilePattern(pattern))
    where T : class, IAppDocument
{
    internal override object Open(ReadOnlySpan<byte> utf8) =>
        parse(utf8, out var document, out var error) ? document : error;
}

/// <summary>
/// Paths in an app, written as a path in which <c>*</c> stands for any part of one name and <c>**</c> for any number
/// of folders, such as <c>App/config/texts/resource.*.json</c> and <c>App/ui/**/*.json</c>.
/// </summary>
internal readonly record struct FilePattern(string Value)
{
    private const string AnyFolders = "**";

    public bool Matches(AppPath path, bool ignoreCase) => Matches(Value.Split('/'), path.Value.Split('/'), ignoreCase);

    /// <summary>
    /// Whether one path can match both patterns. It ignores case, and says yes when it cannot tell, so that two
    /// migrations are never taken to be apart when they share a file.
    /// </summary>
    public bool Overlaps(FilePattern other) => Overlap(Value.Split('/'), other.Value.Split('/'));

    public override string ToString() => Value;

    private static bool Matches(ReadOnlySpan<string> pattern, ReadOnlySpan<string> path, bool ignoreCase)
    {
        if (pattern.IsEmpty)
            return path.IsEmpty;
        if (pattern[0] == AnyFolders)
            return Matches(pattern[1..], path, ignoreCase)
                || (!path.IsEmpty && Matches(pattern, path[1..], ignoreCase));
        return !path.IsEmpty
            && FileSystemName.MatchesSimpleExpression(pattern[0], path[0], ignoreCase)
            && Matches(pattern[1..], path[1..], ignoreCase);
    }

    private static bool Overlap(ReadOnlySpan<string> left, ReadOnlySpan<string> right)
    {
        if (left.IsEmpty || right.IsEmpty)
            return left.IsEmpty && right.IsEmpty;
        if (left[0] == AnyFolders || right[0] == AnyFolders)
            return true;
        return NamesOverlap(left[0], right[0]) && Overlap(left[1..], right[1..]);
    }

    private static bool NamesOverlap(string left, string right) =>
        (left.Contains('*'), right.Contains('*')) switch
        {
            (true, true) => true,
            (true, false) => FileSystemName.MatchesSimpleExpression(left, right, ignoreCase: true),
            (false, true) => FileSystemName.MatchesSimpleExpression(right, left, ignoreCase: true),
            _ => left.Equals(right, StringComparison.OrdinalIgnoreCase),
        };
}
