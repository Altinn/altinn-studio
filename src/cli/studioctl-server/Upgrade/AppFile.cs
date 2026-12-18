using System.Diagnostics.CodeAnalysis;
using System.IO.Enumeration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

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
/// Paths in an app, written as a path in which <c>*</c> stands for any part of one name, <c>?</c> for one character,
/// and <c>**</c> for any number of folders, such as <c>App/config/texts/resource.*.json</c> and
/// <c>App/ui/**/*.json</c>.
/// </summary>
internal readonly record struct FilePattern(string Value)
{
    private const string AnyFolders = "**";

    /// <summary>Whether the pattern names one path with no wildcards.</summary>
    public bool IsLiteral => !Value.AsSpan().ContainsAny('*', '?');

    public bool Matches(AppPath path, bool ignoreCase)
    {
        if (IsLiteral)
            return string.Equals(
                Value,
                path.Value,
                ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
            );
        return MatchesSpan(Value.AsSpan(), 0, path.Value.AsSpan(), 0, ignoreCase);
    }

    /// <summary>Whether one path can match both patterns. It ignores case.</summary>
    public bool Overlaps(FilePattern other) => Overlap(Value.Split('/'), other.Value.Split('/'));

    public override string ToString() => Value;

    private static bool MatchesSpan(
        ReadOnlySpan<char> pattern,
        int patternStart,
        ReadOnlySpan<char> path,
        int pathStart,
        bool ignoreCase
    )
    {
        var patternEmpty = patternStart > pattern.Length;
        var pathEmpty = pathStart > path.Length;
        if (patternEmpty)
            return pathEmpty;

        var patternSegment = NextSegment(pattern, patternStart, out var nextPatternStart);
        if (patternSegment.SequenceEqual(AnyFolders))
        {
            if (MatchesSpan(pattern, nextPatternStart, path, pathStart, ignoreCase))
                return true;
            if (pathEmpty)
                return false;
            NextSegment(path, pathStart, out var nextPathStart);
            return MatchesSpan(pattern, patternStart, path, nextPathStart, ignoreCase);
        }

        if (pathEmpty)
            return false;
        var pathSegment = NextSegment(path, pathStart, out var nextPath);
        return FileSystemName.MatchesSimpleExpression(patternSegment, pathSegment, ignoreCase)
            && MatchesSpan(pattern, nextPatternStart, path, nextPath, ignoreCase);
    }

    private static ReadOnlySpan<char> NextSegment(ReadOnlySpan<char> value, int start, out int nextStart)
    {
        var slash = value[start..].IndexOf('/');
        if (slash < 0)
        {
            nextStart = value.Length + 1;
            return value[start..];
        }
        nextStart = start + slash + 1;
        return value.Slice(start, slash);
    }

    private static bool Overlap(ReadOnlySpan<string> left, ReadOnlySpan<string> right)
    {
        if (left.IsEmpty || right.IsEmpty)
        {
            // What is left of the other one matches no folder at all only when it is nothing but any folders.
            foreach (var name in left.IsEmpty ? right : left)
            {
                if (name != AnyFolders)
                    return false;
            }
            return true;
        }

        // Any folders stand for none, or for the next name of the other pattern and any folders after it.
        if (left[0] == AnyFolders)
            return Overlap(left[1..], right) || Overlap(left, right[1..]);
        if (right[0] == AnyFolders)
            return Overlap(left, right[1..]) || Overlap(left[1..], right);
        return NamesOverlap(left[0], right[0], 0, 0) && Overlap(left[1..], right[1..]);
    }

    // Whether one name can match both, from a place in each. A star stands for any run of characters, a question
    // mark for one.
    private static bool NamesOverlap(string left, string right, int l, int r)
    {
        if (l == left.Length && r == right.Length)
            return true;
        if (l < left.Length && left[l] == '*')
            return NamesOverlap(left, right, l + 1, r) || (r < right.Length && NamesOverlap(left, right, l, r + 1));
        if (r < right.Length && right[r] == '*')
            return NamesOverlap(left, right, l, r + 1) || (l < left.Length && NamesOverlap(left, right, l + 1, r));
        if (l == left.Length || r == right.Length)
            return false;
        return (left[l] == '?' || right[r] == '?' || char.ToUpperInvariant(left[l]) == char.ToUpperInvariant(right[r]))
            && NamesOverlap(left, right, l + 1, r + 1);
    }
}
