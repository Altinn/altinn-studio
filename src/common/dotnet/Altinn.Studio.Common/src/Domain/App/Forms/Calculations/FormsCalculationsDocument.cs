using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The calculations of a data model of a forms app as they are written, in <c>App/models/{dataType}.calculation.json</c>.
/// It knows where things are written and nothing of what they mean: the parser of a version gives what that version
/// reads, and the writer of a version changes it through <see cref="Edit"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsCalculationsDocument : IAppDocument
{
    internal const string CalculationsName = "calculations";

    private readonly JsonObjectFile _file;

    private FormsCalculationsDocument(JsonObjectFile file)
    {
        _file = file;
        var problems = new List<AppFileProblem>();
        int count = AppFileJson.Find(file.Root, CalculationsName, out NanoJsonProperty written);
        CalculationsValue = written.Value;
        var entries = new List<CalculationEntry>();
        if (count > 1)
        {
            problems.Add(Problem(AppFileProblemKind.Repeated));
        }
        else if (count == 1 && written.Value.Type == NanoJsonType.Object)
        {
            foreach (NanoJsonProperty property in written.Value.EnumerateObject())
            {
                entries.Add(new CalculationEntry(this, property.Value, entries.Count, property.Name));
            }
        }
        else if (count == 1 && written.Value.Type == NanoJsonType.Array)
        {
            foreach (NanoJsonValue item in written.Value.EnumerateArray())
            {
                entries.Add(new CalculationEntry(this, item, entries.Count, name: null));
            }
        }
        else if (count == 1)
        {
            // No version reads calculations that are not written as an object or a list, null included.
            problems.Add(Problem(AppFileProblemKind.WrongType));
        }

        Calculations = [.. entries];
        Problems = [.. problems];

        AppFileProblem Problem(AppFileProblemKind kind) => new(kind, "/" + CalculationsName, file.Range(written.Value));
    }

    /// <summary>The text of an empty v9 calculation file, to create one from.</summary>
    public static TextContent Empty { get; } = TextContent.From("{\n  \"calculations\": []\n}\n");

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>
    /// The calculations written under <c>calculations</c>, each a place to read from and to write to: the properties
    /// when it is an object, the items when it is a list. Empty when the file has none, and when
    /// <see cref="Problems"/> says why they could not be found.
    /// </summary>
    public ValueList<CalculationEntry> Calculations { get; }

    /// <summary>
    /// What kept the document from finding its parts: <c>calculations</c> written twice, or written as neither an
    /// object nor a list.
    /// </summary>
    public ValueList<AppFileProblem> Problems { get; }

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsCalculationsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new FormsCalculationsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsCalculationsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new FormsCalculationsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    // The object of the file, for a writer that adds what it does not have.
    internal NanoJsonValue Root => _file.Root;

    // The value of calculations: Undefined when the file has none.
    internal NanoJsonValue CalculationsValue { get; }

    // Where a value is written. Parsers ask when they have a problem to report.
    internal TextRange Range(NanoJsonValue value) => _file.Range(value);
}

/// <summary>
/// One calculation in a calculation file: a place to read from and to write to. What it says is for the parser of a
/// version to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class CalculationEntry
{
    internal CalculationEntry(FormsCalculationsDocument document, NanoJsonValue node, int index, string? name)
    {
        Document = document;
        Node = node;
        Index = index;
        Name = name;
    }

    /// <summary>The position under <c>calculations</c>, from 0.</summary>
    public int Index { get; }

    /// <summary>Where the calculation is written.</summary>
    public TextRange Range => Document.Range(Node);

    internal FormsCalculationsDocument Document { get; }

    // The calculation's own value.
    internal NanoJsonValue Node { get; }

    // The name it is written under when calculations is an object, and null when it is an item of a list.
    internal string? Name { get; }

    // Where it is in the file, as a JSON pointer.
    internal string Path =>
        "/"
        + FormsCalculationsDocument.CalculationsName
        + "/"
        + (Name is null ? Index.ToString(System.Globalization.CultureInfo.InvariantCulture) : Escape(Name));

    // A name in a JSON pointer has ~ written as ~0 and / as ~1.
    private static string Escape(string name)
    {
        var escaped = new System.Text.StringBuilder(name.Length);
        foreach (char c in name)
        {
            _ = c switch
            {
                '~' => escaped.Append("~0"),
                '/' => escaped.Append("~1"),
                _ => escaped.Append(c),
            };
        }

        return escaped.ToString();
    }
}
