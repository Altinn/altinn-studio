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
        var list = Member(Root, name, NanoJsonType.Array, "/" + name, problems, exactCase: false);
        return list.Type == NanoJsonType.Array ? (list, Items(list)) : default;
    }

    internal NanoJsonValue Member(
        NanoJsonValue container,
        string name,
        NanoJsonType type,
        string path,
        List<AppFileProblem> problems,
        bool exactCase
    )
    {
        if (!TryReadMember(Range, container, name, path, type, exactCase, out var value, out var problem))
            problems.Add(problem);
        return value;
    }

    // Missing and null members are both absent. Repeated members point to the last value.
    internal static bool TryReadMember(
        Func<NanoJsonValue, TextRange> rangeOf,
        NanoJsonValue container,
        string name,
        string path,
        NanoJsonType? type,
        bool exactCase,
        out NanoJsonValue value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = default;
        problem = null;
        int count = AppFileJson.Find(container, name, out NanoJsonProperty written, exactCase);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, path, rangeOf(written.Value));
            return false;
        }

        if (count == 0 || written.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (type is not null && written.Value.Type != type)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, rangeOf(written.Value));
            return false;
        }

        value = written.Value;
        return true;
    }

    internal static bool TryReadStrings(
        NanoJsonValue list,
        string path,
        Func<NanoJsonValue, TextRange> rangeOf,
        out ValueList<string> values,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        var items = new string[list.Count];
        int index = 0;
        foreach (var item in list.EnumerateArray())
        {
            if (!item.TryGetString(out var text))
            {
                values = [];
                problem = new AppFileProblem(AppFileProblemKind.WrongType, path + "/" + index, rangeOf(item));
                return false;
            }
            items[index++] = text;
        }
        values = new ValueList<string>(items);
        problem = null;
        return true;
    }
}
