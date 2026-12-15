using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

// A file of an app that is a JSON object, read once and kept as it is written. The document of each JSON file of an
// app is made of one: it finds the parts of that file in it, and says where they are written.
internal sealed class JsonObjectFile
{
    // Kept, and never read with again, so that the values it gave stay readable for as long as the file does.
    private readonly NanoJsonReader _reader;

    private JsonObjectFile(TextContent content, NanoJsonReader reader, NanoJsonValue root)
    {
        Content = content;
        _reader = reader;
        Root = root;
    }

    public TextContent Content { get; }

    public NanoJsonValue Root { get; }

    public static bool TryRead(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out JsonObjectFile? file,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        if (TextContent.TryDecode(utf8, out TextContent? content))
        {
            return TryRead(content, out file, out error);
        }

        file = null;
        error = new AppFileError.NotUtf8();
        return false;
    }

    public static bool TryRead(
        TextContent content,
        [NotNullWhen(true)] out JsonObjectFile? file,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        SerializationCompat.ThrowIfNull(content, nameof(content));
        file = null;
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
            file = new JsonObjectFile(content, reader, root);
            error = null;
            return true;
        }

        reader.Dispose();
        return false;
    }

    // Where a value is written. Parsers ask when they have a problem to report, which is rare.
    public TextRange Range(NanoJsonValue value)
    {
        using var lines = new TextLines(Content.Value);
        return lines.Range(value.Start, value.End);
    }

    // The items of a list, each with where it is written.
    public ValueList<(NanoJsonValue Item, TextRange Range)> Items(NanoJsonValue list)
    {
        using var lines = new TextLines(Content.Value);
        var items = new (NanoJsonValue, TextRange)[list.Count];
        int index = 0;
        foreach (NanoJsonValue item in list.EnumerateArray())
        {
            items[index++] = (item, lines.Range(item.Start, item.End));
        }

        return new ValueList<(NanoJsonValue, TextRange)>(items);
    }

    // The items of the list the object has under a name, each with where it is written. There are none when the
    // object has no such list, and when the list is written twice or is not a list, which is then added to the
    // problems.
    public (NanoJsonValue List, ValueList<(NanoJsonValue Item, TextRange Range)> Items) List(
        string name,
        List<AppFileProblem> problems
    )
    {
        using var lines = new TextLines(Content.Value);
        int count = AppFileJson.Find(Root, name, out NanoJsonProperty list);
        if (count == 1 && list.Value.Type == NanoJsonType.Array)
        {
            return (list.Value, Items(list.Value));
        }

        if (count > 1)
        {
            problems.Add(Problem(AppFileProblemKind.Repeated));
        }
        else if (count == 1 && list.Value.Type != NanoJsonType.Null)
        {
            problems.Add(Problem(AppFileProblemKind.WrongType));
        }

        return default;

        AppFileProblem Problem(AppFileProblemKind kind) =>
            new(kind, "/" + name, lines.Range(list.Value.Start, list.Value.End));
    }
}
