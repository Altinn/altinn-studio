using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Frontend 3 has one implicit form, bound to the first data type with an appLogic.classRef declaration.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class Frontend3ApplicationMetadataParser
{
    /// <summary>Reads the first declared model and reports malformed entries encountered before it.</summary>
    public static (string DataType, string Task)? FormBinding(
        FormsApplicationMetadataDocument document,
        out ValueList<AppFileProblem> problems
    )
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        var issues = new List<AppFileProblem>();
        (string DataType, string Task)? binding = null;
        var types = document.Root.GetProperty("dataTypes");
        if (types.Type != NanoJsonType.Array)
        {
            bool missing = types.Type == NanoJsonType.Undefined;
            problems =
            [
                new AppFileProblem(
                    missing ? AppFileProblemKind.Missing : AppFileProblemKind.WrongType,
                    "/dataTypes",
                    document.Range(missing ? document.Root : types)
                ),
            ];
            return null;
        }
        foreach (var entry in document.DataTypes)
        {
            string path = "/dataTypes/" + entry.Index;
            if (entry.Node.Type != NanoJsonType.Object)
            {
                issues.Add(new AppFileProblem(AppFileProblemKind.WrongType, path, entry.Range));
                continue;
            }
            var logic = entry.Node.GetProperty("appLogic");
            if (logic.Type == NanoJsonType.Undefined)
                continue;
            if (logic.Type != NanoJsonType.Object)
            {
                issues.Add(new AppFileProblem(AppFileProblemKind.WrongType, path + "/appLogic", document.Range(logic)));
                continue;
            }
            if (logic.GetProperty("classRef").Type == NanoJsonType.Undefined)
                continue;

            // A later model cannot supply a missing id or task on the selected model.
            if (Required("id", out var id) && Required("taskId", out var task))
                binding = (id, task);
            break;

            bool Required(string name, [NotNullWhen(true)] out string? text)
            {
                if (!AppFileJson.TryReadString(entry.Node, name, out text, out var wrong, out var at, exactCase: true))
                {
                    issues.Add(new AppFileProblem(wrong, path + "/" + name, document.Range(at)));
                    return false;
                }
                if (text is not null)
                    return true;
                issues.Add(new AppFileProblem(AppFileProblemKind.Missing, path + "/" + name, entry.Range));
                return false;
            }
        }
        problems = [.. issues];
        return binding;
    }
}
