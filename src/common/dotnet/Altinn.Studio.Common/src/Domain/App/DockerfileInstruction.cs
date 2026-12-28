using System;
using System.Collections.Generic;
using System.Text;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// One instruction in a <see cref="DockerfileDocument"/>, from its first line to its last: a place to read from and
/// write to. An instruction that ends a line with <c>\</c> goes on on the next.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DockerfileInstruction
{
    private DockerfileInstruction(string text, int firstLine, int lastLine, int contentStart, int contentEnd)
    {
        Text = text;
        int space = text.AsSpan().IndexOf(' ');
        Keyword = (space < 0 ? text : text.Substring(0, space)).ToUpperInvariant();
        Arguments = space < 0 ? string.Empty : text.Substring(space + 1);
        Line = firstLine + 1;
        LastLine = lastLine + 1;
        FirstLineIndex = firstLine;
        LastLineIndex = lastLine;
        ContentStart = contentStart;
        ContentEnd = contentEnd;
    }

    /// <summary>
    /// The instruction as one line: its lines joined, without the <c>\</c> that joins them or the comments between
    /// them, and with each run of spaces and tabs written as one space. Such as <c>RUN apk add --no-cache npm</c>.
    /// </summary>
    public string Text { get; }

    /// <summary>The instruction's name in capitals, such as <c>FROM</c> or <c>RUN</c>.</summary>
    public string Keyword { get; }

    /// <summary>What follows the name in <see cref="Text"/>.</summary>
    public string Arguments { get; }

    /// <summary>The 1-based number of the instruction's first line.</summary>
    public int Line { get; }

    /// <summary>The 1-based number of the instruction's last line.</summary>
    public int LastLine { get; }

    internal int FirstLineIndex { get; }

    internal int LastLineIndex { get; }

    // From the instruction's first character to the end of its last line, before the line break.
    internal int ContentStart { get; }

    internal int ContentEnd { get; }

    internal static List<DockerfileInstruction> Read(string text, IReadOnlyList<DockerfileLine> lines)
    {
        var instructions = new List<DockerfileInstruction>();
        int index = 0;
        while (index < lines.Count)
        {
            DockerfileLine line = lines[index];
            if (line.IsBlank(text) || line.IsComment(text))
            {
                index++;
                continue;
            }

            int first = index;
            int contentStart = line.Start;
            while (char.IsWhiteSpace(text[contentStart]))
            {
                contentStart++;
            }

            var joined = new StringBuilder();
            string part = text.Substring(line.Start, line.ContentEnd - line.Start).Trim();
            while (part.Length > 0 && part[part.Length - 1] == '\\' && index + 1 < lines.Count)
            {
                joined.Append(part, 0, part.Length - 1).Append(' ');
                index++;

                // A comment inside an instruction is not part of it.
                while (index + 1 < lines.Count && lines[index].IsComment(text))
                {
                    index++;
                }

                part = text.Substring(lines[index].Start, lines[index].ContentEnd - lines[index].Start).Trim();
            }

            joined.Append(part);
            instructions.Add(
                new DockerfileInstruction(
                    Collapse(joined.ToString()),
                    first,
                    index,
                    contentStart,
                    lines[index].ContentEnd
                )
            );
            index++;
        }

        return instructions;
    }

    private static string Collapse(string text)
    {
        var collapsed = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (c is ' ' or '\t')
            {
                space = collapsed.Length > 0;
                continue;
            }

            if (space)
            {
                collapsed.Append(' ');
                space = false;
            }

            collapsed.Append(c);
        }

        return collapsed.ToString();
    }
}

/// <summary>
/// A stage of a <see cref="DockerfileDocument"/>: a <c>FROM</c> and the instructions up to the next one, which build
/// on the image it names.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DockerfileStage
{
    private DockerfileStage(
        DockerfileInstruction from,
        DockerfileBaseImageEntry? baseImage,
        ValueList<DockerfileInstruction> instructions
    )
    {
        From = from;
        BaseImage = baseImage;
        Instructions = instructions;

        // FROM [--platform=<platform>] <image> [AS <name>]
        string[] words = from.Arguments.Split(' ');
        int at = 0;
        while (at < words.Length && words[at].StartsWith("--", StringComparison.Ordinal))
        {
            at++;
        }

        Image = at < words.Length ? words[at] : string.Empty;
        Name =
            at + 2 < words.Length && string.Equals(words[at + 1], "AS", StringComparison.OrdinalIgnoreCase)
                ? words[at + 2]
                : null;
    }

    /// <summary>The <c>FROM</c> that starts the stage.</summary>
    public DockerfileInstruction From { get; }

    /// <summary>
    /// The image the stage builds on, as written, such as <c>mcr.microsoft.com/dotnet/sdk:8.0-alpine</c>, with any
    /// tag and digest.
    /// </summary>
    public string Image { get; }

    /// <summary>The name <c>AS</c> gives the stage, or <c>null</c> when it has none.</summary>
    public string? Name { get; }

    /// <summary>
    /// The <c>FROM</c> as a base image, or <c>null</c> when it is not written as one on its first line, or has options.
    /// </summary>
    public DockerfileBaseImageEntry? BaseImage { get; }

    /// <summary>The instructions after the <c>FROM</c>, up to the next stage.</summary>
    public ValueList<DockerfileInstruction> Instructions { get; }

    /// <summary>The repository of <see cref="Image"/>, without its tag or digest.</summary>
    public string Repository
    {
        get
        {
            string image = Image;
            int digest = image.AsSpan().IndexOf('@');
            if (digest >= 0)
            {
                image = image.Substring(0, digest);
            }

            int colon = image.LastIndexOf(':', StringComparison.Ordinal);
            return colon > image.LastIndexOf('/', StringComparison.Ordinal) ? image.Substring(0, colon) : image;
        }
    }

    internal static List<DockerfileStage> Read(
        IReadOnlyList<DockerfileInstruction> instructions,
        IReadOnlyList<DockerfileBaseImageEntry> baseImages
    )
    {
        var stages = new List<DockerfileStage>();
        int index = 0;
        while (index < instructions.Count && instructions[index].Keyword != "FROM")
        {
            index++;
        }

        while (index < instructions.Count)
        {
            DockerfileInstruction from = instructions[index];
            var body = new List<DockerfileInstruction>();
            index++;
            while (index < instructions.Count && instructions[index].Keyword != "FROM")
            {
                body.Add(instructions[index]);
                index++;
            }

            var stage = new DockerfileStage(from, null, [.. body]);
            foreach (DockerfileBaseImageEntry entry in baseImages)
            {
                string written = entry.Tag is null ? entry.Repository : entry.Repository + ":" + entry.Tag;
                if (entry.Line == from.Line && string.Equals(written, stage.Image, StringComparison.Ordinal))
                {
                    stage = new DockerfileStage(from, entry, stage.Instructions);
                }
            }

            stages.Add(stage);
        }

        return stages;
    }
}
