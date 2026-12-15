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

        int count = AppFileJson.Find(dataType.Node, "id", out NanoJsonProperty property);
        if (count > 1)
        {
            problem = Problem(dataType, AppFileProblemKind.Repeated, "id", property.Value);
        }
        else if (count == 0 || property.Value.Type == NanoJsonType.Null)
        {
            problem = new AppFileProblem(AppFileProblemKind.Missing, Path(dataType) + "/id", dataType.Range);
        }
        else if (!property.Value.TryGetString(out string text))
        {
            problem = Problem(dataType, AppFileProblemKind.WrongType, "id", property.Value);
        }
        else if (text.Length == 0)
        {
            problem = Problem(dataType, AppFileProblemKind.Missing, "id", property.Value);
        }
        else
        {
            id = text;
            problem = null;
            return true;
        }

        return false;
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
