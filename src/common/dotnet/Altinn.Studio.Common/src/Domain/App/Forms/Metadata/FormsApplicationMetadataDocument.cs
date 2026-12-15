using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The application metadata file of a forms app as it is written, whichever version of the app library reads it. It
/// knows where things are written and nothing of what they mean: the parser of a version gives what that version
/// reads, and the writer of a version changes it through <see cref="Edit"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsApplicationMetadataDocument : IAppDocument
{
    internal const string DataTypesName = "dataTypes";

    private readonly JsonObjectFile _file;

    private FormsApplicationMetadataDocument(JsonObjectFile file)
    {
        _file = file;
        var problems = new List<AppFileProblem>();
        var (_, items) = file.List(DataTypesName, problems);
        var entries = new DataTypeEntry[items.Count];
        for (int index = 0; index < entries.Length; index++)
        {
            entries[index] = new DataTypeEntry(this, items[index].Item, index, items[index].Range);
        }

        DataTypes = new ValueList<DataTypeEntry>(entries);
        Problems = [.. problems];
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>
    /// The items of the <c>dataTypes</c> list, each a place to read from and to write to. Empty when the file has no
    /// list, and when <see cref="Problems"/> says why the list could not be found.
    /// </summary>
    public ValueList<DataTypeEntry> DataTypes { get; }

    /// <summary>What kept the document from finding its parts: a list written twice, or not written as a list.</summary>
    public ValueList<AppFileProblem> Problems { get; }

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsApplicationMetadataDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new FormsApplicationMetadataDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsApplicationMetadataDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new FormsApplicationMetadataDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    // The object of the file, for what parsers read of the app as a whole.
    internal NanoJsonValue Root => _file.Root;

    // Where a value is written. Parsers ask when they have a problem to report.
    internal TextRange Range(NanoJsonValue value) => _file.Range(value);
}

/// <summary>
/// One item of the <c>dataTypes</c> list in an application metadata file: a place to read from and to write to. What
/// the item says is for the parser of a version to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DataTypeEntry
{
    internal DataTypeEntry(FormsApplicationMetadataDocument document, NanoJsonValue node, int index, TextRange range)
    {
        Document = document;
        Node = node;
        Index = index;
        Range = range;
    }

    /// <summary>The position in the list, from 0.</summary>
    public int Index { get; }

    /// <summary>Where the item is written.</summary>
    public TextRange Range { get; }

    internal FormsApplicationMetadataDocument Document { get; }

    internal NanoJsonValue Node { get; }
}
