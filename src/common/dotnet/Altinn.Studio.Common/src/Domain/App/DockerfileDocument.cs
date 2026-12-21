using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A container build file (<c>Dockerfile</c>) as it is written: its instructions, the stages they make and the
/// <c>FROM</c> base images. They can be changed through <see cref="Edit"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DockerfileDocument : IAppDocument
{
    private const string FromPrefix = "FROM ";

    private DockerfileDocument(TextContent content)
    {
        Content = content;
        var text = content.Value;
        var entries = new List<DockerfileBaseImageEntry>();
        var lines = new List<DockerfileLine>();
        int lineNumber = 0;
        int position = 0;
        while (position <= text.Length)
        {
            int lineStart = position;
            int lineBreak = text.IndexOf('\n', position, StringComparison.Ordinal);
            int lineEnd = lineBreak < 0 ? text.Length : lineBreak;
            int contentEnd = lineEnd > lineStart && text[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
            lineNumber++;
            lines.Add(new DockerfileLine(lineStart, contentEnd, lineBreak < 0 ? text.Length : lineBreak + 1));

            if (TryReadFrom(text, lineStart, contentEnd, lineNumber, out DockerfileBaseImageEntry? entry))
            {
                entries.Add(entry);
            }

            if (lineBreak < 0)
            {
                break;
            }

            position = lineBreak + 1;
        }

        BaseImages = [.. entries];
        Lines = [.. lines];
        Instructions = [.. DockerfileInstruction.Read(text, Lines)];
        Stages = [.. DockerfileStage.Read(Instructions, BaseImages)];
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content { get; }

    /// <summary>The <c>FROM</c> base images in the file, in the order they are written.</summary>
    public ValueList<DockerfileBaseImageEntry> BaseImages { get; }

    /// <summary>
    /// The instructions in the file, in the order they are written. Blank lines and comments are not instructions.
    /// </summary>
    public ValueList<DockerfileInstruction> Instructions { get; }

    /// <summary>The stages in the file: each <c>FROM</c> and the instructions up to the next one.</summary>
    public ValueList<DockerfileStage> Stages { get; }

    // The lines of the file, where they start and end in the text.
    internal ValueList<DockerfileLine> Lines { get; }

    /// <summary>A Dockerfile is plain UTF-8 text, so nothing keeps the document from its parts.</summary>
    public ValueList<AppFileProblem> Problems { get; } = [];

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out DockerfileDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        if (TextContent.TryDecode(utf8, out TextContent? content))
        {
            return TryParse(content, out document, out error);
        }

        document = null;
        error = new AppFileError.NotUtf8();
        return false;
    }

    /// <summary>Parses the text of the file.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out DockerfileDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        SerializationCompat.ThrowIfNull(content, nameof(content));
        document = new DockerfileDocument(content);
        error = null;
        return true;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content, new TextSourceEdit(Content.Value));

    private bool TryReadFrom(
        string text,
        int lineStart,
        int lineEnd,
        int lineNumber,
        [NotNullWhen(true)] out DockerfileBaseImageEntry? entry
    )
    {
        entry = null;
        int length = lineEnd - lineStart;
        if (
            length <= FromPrefix.Length
            || string.CompareOrdinal(text, lineStart, FromPrefix, 0, FromPrefix.Length) != 0
        )
        {
            return false;
        }

        int imageStart = lineStart + FromPrefix.Length;
        int imageEnd = imageStart;
        while (imageEnd < lineEnd && text[imageEnd] != ' ' && text[imageEnd] != '\t')
        {
            imageEnd++;
        }

        if (imageEnd <= imageStart)
        {
            return false;
        }

        // The tag separator ':' appears after the last '/' (so a registry port like host:5000/repo is not a tag)
        // and before any '@digest' when no tag precedes the digest.
        int lastSlash = text.LastIndexOf('/', imageEnd - 1, imageEnd - imageStart, StringComparison.Ordinal);
        int tagSearchStart = lastSlash >= imageStart ? lastSlash + 1 : imageStart;
        int atIndex = text.IndexOf('@', imageStart, imageEnd - imageStart, StringComparison.Ordinal);
        int tagSearchEnd = atIndex >= imageStart ? atIndex : imageEnd;
        int colonIndex =
            tagSearchEnd > tagSearchStart
                ? text.IndexOf(':', tagSearchStart, tagSearchEnd - tagSearchStart, StringComparison.Ordinal)
                : -1;

        string repository;
        string? tag;
        int tagStart;
        int tagEnd;
        if (colonIndex >= tagSearchStart && colonIndex + 1 < imageEnd)
        {
            repository = text.Substring(imageStart, colonIndex - imageStart);
            tagStart = colonIndex + 1;
            tagEnd = imageEnd;
            tag = text.Substring(tagStart, tagEnd - tagStart);
        }
        else
        {
            repository = text.Substring(imageStart, imageEnd - imageStart);
            tagStart = imageEnd;
            tagEnd = imageEnd;
            tag = null;
        }

        entry = new DockerfileBaseImageEntry(this, lineNumber, repository, tag, tagStart, tagEnd);
        return true;
    }
}

/// <summary>
/// One <c>FROM</c> base image line in a <see cref="DockerfileDocument"/>: a place to read from and write to.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DockerfileBaseImageEntry
{
    internal DockerfileBaseImageEntry(
        DockerfileDocument document,
        int line,
        string repository,
        string? tag,
        int tagStart,
        int tagEnd
    )
    {
        Document = document;
        Line = line;
        Repository = repository;
        Tag = tag;
        TagStart = tagStart;
        TagEnd = tagEnd;
    }

    /// <summary>The 1-based line number of the <c>FROM</c> instruction.</summary>
    public int Line { get; }

    internal DockerfileDocument Document { get; }

    /// <summary>The base image repository.</summary>
    public string Repository { get; }

    /// <summary>The tag, if written.</summary>
    public string? Tag { get; }

    internal int TagStart { get; }

    internal int TagEnd { get; }
}

// A line of the text: where it starts, where its content ends before the line break, and where the next line starts.
internal readonly record struct DockerfileLine(int Start, int ContentEnd, int Next)
{
    public bool IsBlank(string text)
    {
        for (int i = Start; i < ContentEnd; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    public bool IsComment(string text)
    {
        for (int i = Start; i < ContentEnd; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                return text[i] == '#';
            }
        }

        return false;
    }
}
