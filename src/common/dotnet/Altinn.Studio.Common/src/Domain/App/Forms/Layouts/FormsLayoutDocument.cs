using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A layout page of a forms app as it is written: one page of a form, with its components. It knows where things are
/// written and nothing of what they mean: the parser of a version gives what the app frontend of that version reads,
/// and the writer of a version changes it through <see cref="Edit"/>.
/// </summary>
/// <remarks>
/// The app frontend reads the page, and it takes a name as it is written: <c>Type</c> is not <c>type</c>. The app
/// library ignores case in its own files, so this differs from them.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsLayoutDocument : IAppDocument
{
    internal const string DataName = "data";
    internal const string LayoutName = "layout";

    private readonly JsonObjectFile _file;

    private FormsLayoutDocument(JsonObjectFile file)
    {
        _file = file;
        var problems = new List<AppFileProblem>();
        Data = Member(file.Root, DataName, NanoJsonType.Object, "/" + DataName, problems);
        Layout = Member(Data, LayoutName, NanoJsonType.Array, Path, problems);
        ValueList<(NanoJsonValue Item, TextRange Range)> items =
            Layout.Type == NanoJsonType.Array ? file.Items(Layout) : [];
        var components = new LayoutComponentEntry[items.Count];
        for (int index = 0; index < components.Length; index++)
        {
            components[index] = new LayoutComponentEntry(this, items[index].Item, index, items[index].Range);
        }

        Components = new ValueList<LayoutComponentEntry>(components);
        Problems = [.. problems];
    }

    // Where the components are, as a JSON pointer.
    internal const string Path = "/" + DataName + "/" + LayoutName;

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>
    /// The components of the page, each a place to read from and to write to, in the order they are written. Empty
    /// when the page has none, and when <see cref="Problems"/> says why they could not be found.
    /// </summary>
    public ValueList<LayoutComponentEntry> Components { get; }

    /// <summary>
    /// What kept the document from finding the components: <c>data</c> or its <c>layout</c> written twice, or not
    /// written as an object and a list.
    /// </summary>
    public ValueList<AppFileProblem> Problems { get; }

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsLayoutDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new FormsLayoutDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsLayoutDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new FormsLayoutDocument(file)
            : null;
        return document is not null;
    }

    // What the page has under data, beside its components. Undefined when Problems says why it cannot be read.
    internal NanoJsonValue Data { get; }

    // The list of components under data.layout. Undefined when Problems says why it cannot be read.
    internal NanoJsonValue Layout { get; }

    /// <summary>
    /// Whether the page has nothing beside <c>$schema</c> and <c>data.layout</c>: no extra root properties and no
    /// page-level properties under <c>data</c>.
    /// </summary>
    public bool HasOnlyLayout
    {
        get
        {
            if (Problems.Count > 0 || Data.Type != NanoJsonType.Object || Layout.Type != NanoJsonType.Array)
            {
                return false;
            }

            if (Data.Count != 1)
            {
                return false;
            }

            int schemaCount = 0;
            foreach (NanoJsonProperty property in _file.Root.EnumerateObject())
            {
                if (property.IsPropertyName("$schema".AsSpan()))
                {
                    schemaCount++;
                }
                else if (!property.IsPropertyName(DataName.AsSpan()))
                {
                    return false;
                }
            }

            return schemaCount <= 1;
        }
    }

    /// <summary>
    /// Whether this page's <c>data.layout</c> components equal those of <paramref name="other"/>, ignoring property
    /// order, formatting and comments. Returns <c>false</c> when either page has duplicate property names.
    /// </summary>
    public bool LayoutEquals(FormsLayoutDocument other)
    {
        SerializationCompat.ThrowIfNull(other, nameof(other));
        return Problems.Count == 0
            && other.Problems.Count == 0
            && Layout.Type == NanoJsonType.Array
            && other.Layout.Type == NanoJsonType.Array
            && AppFileJson.SameValue(Layout, other.Layout);
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    // Where a value is written. A parser asks when it has a problem to report.
    internal TextRange Range(NanoJsonValue value) => _file.Range(value);

    // What an object has under a name, when it is written once and as the type it is read as. Otherwise nothing, and
    // a problem unless it is not written at all.
    private NanoJsonValue Member(
        NanoJsonValue container,
        string name,
        NanoJsonType type,
        string path,
        List<AppFileProblem> problems
    )
    {
        int count = AppFileJson.Find(container, name, out NanoJsonProperty member, exactCase: true);
        if (count == 1 && member.Value.Type == type)
        {
            return member.Value;
        }

        if (count > 1)
        {
            problems.Add(new AppFileProblem(AppFileProblemKind.Repeated, path, _file.Range(member.Value)));
        }
        else if (count == 1 && member.Value.Type != NanoJsonType.Null)
        {
            problems.Add(new AppFileProblem(AppFileProblemKind.WrongType, path, _file.Range(member.Value)));
        }

        return default;
    }
}

/// <summary>
/// One component of a layout page: a place to read from and to write to. What the component says is for the parser
/// of a version to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class LayoutComponentEntry
{
    internal LayoutComponentEntry(FormsLayoutDocument document, NanoJsonValue node, int index, TextRange range)
    {
        Document = document;
        Node = node;
        Index = index;
        Range = range;
    }

    /// <summary>The position among the components of the page, from 0.</summary>
    public int Index { get; }

    /// <summary>Where the component is written.</summary>
    public TextRange Range { get; }

    internal FormsLayoutDocument Document { get; }

    internal NanoJsonValue Node { get; }

    // Where the component is, as a JSON pointer.
    internal string Path => FormsLayoutDocument.Path + "/" + Index;
}
