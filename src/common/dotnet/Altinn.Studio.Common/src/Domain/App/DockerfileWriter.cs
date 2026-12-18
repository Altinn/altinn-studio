using System;
using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes changes to a <see cref="DockerfileDocument"/> into an <see cref="AppFileEdit"/>. Everything it does not
/// change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DockerfileWriter
{
    private readonly AppFileEdit _edit;
    private readonly DockerfileDocument _document;

    /// <summary>A writer into the changes of one document.</summary>
    public DockerfileWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
        _document =
            edit.Document as DockerfileDocument
            ?? throw new ArgumentException("The changes are not to a Dockerfile.", nameof(edit));
    }

    /// <summary>
    /// Sets the tag of a <c>FROM</c> base image, leaving its repository, stage name, line endings and everything else
    /// in the file as written.
    /// </summary>
    public void SetTag(DockerfileBaseImageEntry baseImage, string tag)
    {
        SerializationCompat.ThrowIfNull(baseImage, nameof(baseImage));
        SerializationCompat.ThrowIfNull(tag, nameof(tag));
        if (!ReferenceEquals(baseImage.Document, _document))
        {
            throw new ArgumentException("The base image is not from the document being changed.", nameof(baseImage));
        }

        if (baseImage.Tag is null)
        {
            _edit.Text.Replace(baseImage.TagStart, baseImage.TagEnd, ":" + tag);
        }
        else
        {
            _edit.Text.Replace(baseImage.TagStart, baseImage.TagEnd, tag);
        }
    }

    /// <summary>
    /// Writes <paramref name="text"/> in place of an instruction, on its first line, and leaves the indentation before it
    /// and the line break after it as written.
    /// </summary>
    public void ReplaceInstruction(DockerfileInstruction instruction, string text)
    {
        SerializationCompat.ThrowIfNull(instruction, nameof(instruction));
        SerializationCompat.ThrowIfNull(text, nameof(text));
        _edit.Text.Replace(instruction.ContentStart, instruction.ContentEnd, text);
    }

    /// <summary>
    /// Removes instructions with their lines and the comment lines directly above each, which are about it. Where that
    /// leaves blank lines next to each other, one stays. Give all the instructions to remove in one call.
    /// </summary>
    public void RemoveInstructions(IEnumerable<DockerfileInstruction> instructions)
    {
        SerializationCompat.ThrowIfNull(instructions, nameof(instructions));
        string text = _document.Content.Value;
        ValueList<DockerfileLine> lines = _document.Lines;
        var removed = new bool[lines.Count];
        foreach (DockerfileInstruction instruction in instructions)
        {
            for (int line = instruction.FirstLineIndex; line <= instruction.LastLineIndex; line++)
            {
                removed[line] = true;
            }

            for (int line = instruction.FirstLineIndex - 1; line >= 0 && lines[line].IsComment(text); line--)
            {
                removed[line] = true;
            }
        }

        bool keptBlank = true;
        bool removedSince = false;
        for (int line = 0; line < lines.Count; line++)
        {
            if (removed[line])
            {
                removedSince = true;
                continue;
            }

            bool blank = lines[line].IsBlank(text);
            if (blank && keptBlank && removedSince)
            {
                removed[line] = true;
                continue;
            }

            keptBlank = blank;
            removedSince = false;
        }

        int start = 0;
        while (start < lines.Count)
        {
            if (!removed[start])
            {
                start++;
                continue;
            }

            int end = start;
            while (end + 1 < lines.Count && removed[end + 1])
            {
                end++;
            }

            _edit.Text.Replace(lines[start].Start, lines[end].Next, string.Empty);
            start = end + 1;
        }
    }

    /// <summary>
    /// Replaces references to a file name (such as <c>Altinn.App.dll</c>) when bounded by quotes, path separators,
    /// whitespace or the end of the text, leaving longer names untouched. Returns whether any reference was replaced.
    /// </summary>
    public bool ReplaceFileReference(string currentFileName, string newFileName)
    {
        SerializationCompat.ThrowIfNull(currentFileName, nameof(currentFileName));
        SerializationCompat.ThrowIfNull(newFileName, nameof(newFileName));
        if (currentFileName.Length == 0 || string.Equals(currentFileName, newFileName, StringComparison.Ordinal))
        {
            return false;
        }

        string text = _document.Content.Value;
        bool replaced = false;
        foreach (var (_, index, end) in FileReferences.In(text, currentFileName))
        {
            if (index == 0)
                continue;
            _edit.Text.Replace(index, end, newFileName);
            replaced = true;
        }
        return replaced;
    }
}

internal static class FileReferences
{
    // The start of the search can differ from the end of the last match when a longer name intervenes.
    internal static IEnumerable<(int SearchStart, int Index, int End)> In(string text, string name)
    {
        int at = 0;
        while (at <= text.Length - name.Length)
        {
            int index = text.IndexOf(name, at, StringComparison.Ordinal);
            if (index < 0)
                yield break;
            int end = index + name.Length;
            bool left = index == 0 || text[index - 1] is '"' or '/' or '\\' || char.IsWhiteSpace(text[index - 1]);
            bool right = end == text.Length || text[end] == '"' || char.IsWhiteSpace(text[end]);
            if (left && right)
                yield return (at, index, end);
            at = end;
        }
    }
}
