using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The files a container build leaves out of what it copies (<c>.dockerignore</c>), as it is written: one pattern on
/// each line, and comments that start with <c>#</c>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DockerignoreDocument : IAppDocument
{
    private readonly HashSet<string> _patterns = new(StringComparer.Ordinal);

    private DockerignoreDocument(TextContent content)
    {
        Content = content;
        foreach (string line in content.Value.Split('\n'))
        {
            string pattern = line.Trim();
            if (pattern.Length > 0 && pattern[0] != '#')
            {
                _patterns.Add(pattern);
            }
        }
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content { get; }

    /// <summary>
    /// The patterns, without the spaces around them. The build leaves out a file that any of them matches, unless a
    /// later one that starts with <c>!</c> keeps it, so only those depend on their order.
    /// </summary>
    public IReadOnlyCollection<string> Patterns => _patterns;

    /// <summary>A .dockerignore is plain UTF-8 text, so nothing keeps the document from its parts.</summary>
    public ValueList<AppFileProblem> Problems { get; } = [];

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out DockerignoreDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        if (TextContent.TryDecode(utf8, out TextContent? content))
        {
            document = new DockerignoreDocument(content);
            error = null;
            return true;
        }

        document = null;
        error = new AppFileError.NotUtf8();
        return false;
    }

    /// <summary>
    /// Whether the file leaves out the same files as <paramref name="other"/>: the same patterns, however they are
    /// ordered, commented and spaced, and none that starts with <c>!</c>.
    /// </summary>
    public bool LeavesOutTheSameAs(DockerignoreDocument other)
    {
        SerializationCompat.ThrowIfNull(other, nameof(other));
        if (_patterns.Count != other._patterns.Count)
        {
            return false;
        }

        foreach (string pattern in _patterns)
        {
            if (pattern[0] == '!' || !other._patterns.Contains(pattern))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Starts a set of changes to the file.</summary>
    public AppFileEdit Edit() => new(this, Content, new TextSourceEdit(Content.Value));
}
