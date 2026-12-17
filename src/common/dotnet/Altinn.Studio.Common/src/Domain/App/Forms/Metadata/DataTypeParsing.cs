using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

// What the parsers of every version do the same way for a data type.
internal static class DataTypeParsing
{
    // The ID, which every version reads as one nonempty string.
    internal static bool TryParseId(
        DataTypeEntry dataType,
        [NotNullWhen(true)] out string? id,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        id = null;
        if (dataType.Node.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, Path(dataType), dataType.Range);
            return false;
        }

        if (!AppFileJson.TryReadString(dataType.Node, "id", out id, out AppFileProblemKind wrong, out NanoJsonValue at))
        {
            problem = Problem(dataType, wrong, "id", at);
        }
        else if (id is null)
        {
            problem = new AppFileProblem(AppFileProblemKind.Missing, Path(dataType) + "/id", dataType.Range);
        }
        else if (id.Length == 0)
        {
            problem = Problem(dataType, AppFileProblemKind.Missing, "id", at);
        }
        else
        {
            problem = null;
            return true;
        }

        id = null;
        return false;
    }

    // A list of strings under a name: null when it has none there, or has null.
    internal static bool TryParseStrings(
        DataTypeEntry dataType,
        string name,
        out ValueList<string>? list,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        list = null;
        string path = Path(dataType) + "/" + name;
        if (
            !JsonObjectFile.TryReadMember(
                dataType.Document.Range,
                dataType.Node,
                name,
                path,
                NanoJsonType.Array,
                exactCase: false,
                out var array,
                out problem
            )
        )
            return false;
        if (array.Type == NanoJsonType.Undefined)
            return true;
        if (!JsonObjectFile.TryReadStrings(array, path, dataType.Document.Range, out var items, out problem))
            return false;
        list = items;
        return true;
    }

    internal static AppFileProblem Problem(
        DataTypeEntry dataType,
        AppFileProblemKind kind,
        string name,
        NanoJsonValue value
    ) => new(kind, Path(dataType) + "/" + name, dataType.Document.Range(value));

    private static string Path(DataTypeEntry dataType) =>
        "/" + FormsApplicationMetadataDocument.DataTypesName + "/" + dataType.Index;
}
