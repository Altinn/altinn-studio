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

    // Kept, and never read with again, so that the values it gave stay readable for as long as the document does.
    private readonly NanoJsonReader _reader;

    private FormsApplicationMetadataDocument(TextContent content, NanoJsonReader reader, NanoJsonValue root)
    {
        Content = content;
        _reader = reader;
        var problems = new List<AppFileProblem>();
        using var lines = new TextLines(content.Value);
        int count = AppFileJson.Find(root, DataTypesName, out NanoJsonProperty dataTypes);
        if (count > 1)
        {
            problems.Add(Problem(AppFileProblemKind.Repeated, lines, dataTypes.Value));
        }
        else if (count == 1 && dataTypes.Value.Type == NanoJsonType.Array)
        {
            var entries = new DataTypeEntry[dataTypes.Value.Count];
            int index = 0;
            foreach (NanoJsonValue item in dataTypes.Value.EnumerateArray())
            {
                entries[index] = new DataTypeEntry(this, item, index, lines.Range(item.Start, item.End));
                index++;
            }

            DataTypes = new ValueList<DataTypeEntry>(entries);
        }
        else if (count == 1 && dataTypes.Value.Type != NanoJsonType.Null)
        {
            problems.Add(Problem(AppFileProblemKind.WrongType, lines, dataTypes.Value));
        }

        Problems = [.. problems];
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content { get; }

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
        if (TextContent.TryDecode(utf8, out TextContent? content))
        {
            return TryParse(content, out document, out error);
        }

        document = null;
        error = new AppFileError.NotUtf8();
        return false;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsApplicationMetadataDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        SerializationCompat.ThrowIfNull(content, nameof(content));
        document = null;
        NanoJsonReader reader = AppFileJson.CreateReader();
        if (!reader.TryRead(content.Value, out NanoJsonValue root, out NanoReadError problem))
        {
            error = new AppFileError.NotJson(new TextPosition(problem.Line, problem.Column), problem.Message);
        }
        else if (root.Type != NanoJsonType.Object)
        {
            error = new AppFileError.NotAnObject();
        }
        else
        {
            document = new FormsApplicationMetadataDocument(content, reader, root);
            error = null;
            return true;
        }

        reader.Dispose();
        return false;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    // Where a value is written. Parsers ask when they have a problem to report, which is rare.
    internal TextRange Range(NanoJsonValue value)
    {
        using var lines = new TextLines(Content.Value);
        return lines.Range(value.Start, value.End);
    }

    private static AppFileProblem Problem(AppFileProblemKind kind, TextLines lines, NanoJsonValue value) =>
        new(kind, "/" + DataTypesName, lines.Range(value.Start, value.End));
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
