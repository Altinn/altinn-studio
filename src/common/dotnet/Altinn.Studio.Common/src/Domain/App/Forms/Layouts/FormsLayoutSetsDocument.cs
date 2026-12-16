using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The layout sets of a forms app as they are written, in <c>App/ui/layout-sets.json</c>: which folder of
/// <c>App/ui</c> has the pages of which tasks, and which data type they fill in. It knows where things are written and
/// nothing of what they mean: the parser of a version gives what that version reads.
/// </summary>
/// <remarks>Only v8 reads the file: v9 has a folder for each task in its place.</remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsLayoutSetsDocument : IAppDocument
{
    internal const string SetsName = "sets";
    internal const string UiSettingsName = "uiSettings";

    private readonly JsonObjectFile _file;

    private FormsLayoutSetsDocument(JsonObjectFile file)
    {
        _file = file;
        var problems = new List<AppFileProblem>();
        int count = AppFileJson.Find(file.Root, SetsName, out NanoJsonProperty sets, exactCase: true);
        var entries = new List<LayoutSetEntry>();
        if (count == 1 && sets.Value.Type == NanoJsonType.Array)
        {
            HasSets = true;
            foreach (var (item, range) in file.Items(sets.Value))
            {
                entries.Add(new LayoutSetEntry(this, item, entries.Count, range));
            }
        }
        else if (count > 1)
        {
            problems.Add(new AppFileProblem(AppFileProblemKind.Repeated, "/" + SetsName, file.Range(sets.Value)));
        }
        else if (count == 1 && sets.Value.Type != NanoJsonType.Null)
        {
            problems.Add(new AppFileProblem(AppFileProblemKind.WrongType, "/" + SetsName, file.Range(sets.Value)));
        }

        Sets = [.. entries];
        Problems = [.. problems];
    }

    /// <summary>An empty v8 layout mapping.</summary>
    public static TextContent Empty { get; } =
        TextContent.From(
            "{\n  \"$schema\": \"https://altinncdn.no/schemas/json/layout/layout-sets.schema.v1.json\",\n  \"sets\": []\n}\n"
        );

    /// <summary>Whether the file declares a sets array, even an empty one.</summary>
    public bool HasSets { get; }

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>
    /// The layout sets, each a place to read from, in the order they are written. Empty when the file has none, and
    /// when <see cref="Problems"/> says why they could not be found.
    /// </summary>
    public ValueList<LayoutSetEntry> Sets { get; }

    /// <summary>What kept the document from finding the layout sets: <c>sets</c> written twice, or not as a list.</summary>
    public ValueList<AppFileProblem> Problems { get; }

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsLayoutSetsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new FormsLayoutSetsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsLayoutSetsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new FormsLayoutSetsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    // The file as an object, for what applies to every layout set.
    internal NanoJsonValue Root => _file.Root;

    // Where a value is written. A parser asks when it has a problem to report.
    internal TextRange Range(NanoJsonValue value) => _file.Range(value);
}

/// <summary>
/// One layout set of a layout sets file: a place to read from. What it says is for the parser of a version to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class LayoutSetEntry
{
    internal LayoutSetEntry(FormsLayoutSetsDocument document, NanoJsonValue node, int index, TextRange range)
    {
        Document = document;
        Node = node;
        Index = index;
        Range = range;
    }

    /// <summary>The position among the layout sets, from 0.</summary>
    public int Index { get; }

    /// <summary>Where the layout set is written.</summary>
    public TextRange Range { get; }

    internal FormsLayoutSetsDocument Document { get; }

    internal NanoJsonValue Node { get; }

    // Where it is in the file, as a JSON pointer.
    internal string Path =>
        "/"
        + FormsLayoutSetsDocument.SetsName
        + "/"
        + Index.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
