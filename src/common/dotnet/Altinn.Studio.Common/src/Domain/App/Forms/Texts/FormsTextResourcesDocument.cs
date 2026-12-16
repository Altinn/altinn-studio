using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A text resource file of a forms app as it is written: the texts of one language. It knows where things are written
/// and nothing of what they mean: <see cref="FormsTextResourcesParser"/> gives what the app library reads, and
/// <see cref="FormsTextResourcesWriter"/> changes it through <see cref="Edit"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsTextResourcesDocument : IAppDocument
{
    internal const string ResourcesName = "resources";

    private readonly JsonObjectFile _file;

    private FormsTextResourcesDocument(JsonObjectFile file)
    {
        _file = file;
        var problems = new List<AppFileProblem>();
        var (list, items) = file.List(ResourcesName, problems);
        var entries = new TextResourceEntry[items.Count];
        for (int index = 0; index < entries.Length; index++)
        {
            entries[index] = new TextResourceEntry(this, list, items[index].Item, index, items[index].Range);
        }

        Resources = new ValueList<TextResourceEntry>(entries);
        Problems = [.. problems];
    }

    internal NanoJsonValue Root => _file.Root;

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>
    /// The items of the <c>resources</c> list, each a place to read from and to write to. Empty when the file has no
    /// list, and when <see cref="Problems"/> says why the list could not be found.
    /// </summary>
    public ValueList<TextResourceEntry> Resources { get; }

    /// <summary>What kept the document from finding its parts: a list written twice, or not written as a list.</summary>
    public ValueList<AppFileProblem> Problems { get; }

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsTextResourcesDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new FormsTextResourcesDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsTextResourcesDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new FormsTextResourcesDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    // Where a value is written. The parser asks when it has a problem to report.
    internal TextRange Range(NanoJsonValue value) => _file.Range(value);
}

/// <summary>
/// One item of the <c>resources</c> list in a text resource file: a place to read from and to write to. What the item
/// says is for <see cref="FormsTextResourcesParser"/> to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class TextResourceEntry
{
    internal TextResourceEntry(
        FormsTextResourcesDocument document,
        NanoJsonValue list,
        NanoJsonValue node,
        int index,
        TextRange range
    )
    {
        Document = document;
        List = list;
        Node = node;
        Index = index;
        Range = range;
    }

    /// <summary>The position in the list, from 0.</summary>
    public int Index { get; }

    /// <summary>Where the item is written.</summary>
    public TextRange Range { get; }

    internal FormsTextResourcesDocument Document { get; }

    internal NanoJsonValue List { get; }

    internal NanoJsonValue Node { get; }
}
