using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A declaration in the v8 UI mapping. IDs are case-sensitive. The same task can occur more than once,
/// even in the same set. A declaration alone does not establish that its folder or data type exists.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8LayoutSet(string Id, string? DataType, string? Type, ValueList<string> Tasks);

/// <summary>
/// The v8 frontend selects the first layout set for a task. Keep all declarations in file order so that
/// a caller creating one folder per task can also detect conflicting assignments.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8LayoutSets
{
    private V8LayoutSets(V8LayoutSet[] sets, string? uiSettingsJson)
    {
        Sets = new ValueList<V8LayoutSet>(sets);
        UiSettingsJson = uiSettingsJson;
    }

    /// <summary>Every layout set, including duplicate IDs.</summary>
    public ValueList<V8LayoutSet> Sets { get; }

    /// <summary>The original global UI settings object, if declared.</summary>
    public string? UiSettingsJson { get; }

    /// <summary>The first set with the given ID, for example one referenced by a subform.</summary>
    public V8LayoutSet? FirstWithId(string id) => Sets.FirstOrDefault(set => set.Id == id);

    /// <summary>The first set that names this task, regardless of its type.</summary>
    public V8LayoutSet? FirstForTask(string taskId) => Sets.FirstOrDefault(set => set.Tasks.Contains(taskId));

    /// <summary>
    /// Reads a decoded <c>layout-sets.json</c>. Returns null for malformed JSON, duplicate properties or
    /// an invalid mapping. A document with the wrong shape has no JSON syntax error.
    /// </summary>
    public static V8LayoutSets? Parse(TextContent content, out NanoReadError error)
    {
        SerializationCompat.ThrowIfNull(content, nameof(content));
        return Parse(content.Value, out error);
    }

    /// <summary>
    /// Reads a decoded <c>layout-sets.json</c>. Returns null for malformed JSON, duplicate properties or
    /// an invalid mapping. A document with the wrong shape has no JSON syntax error.
    /// </summary>
    public static V8LayoutSets? Parse(string text, out NanoReadError error)
    {
        using var reader = AppFileJson.CreateReader(allowDuplicateKeys: false);
        if (!reader.TryRead(text, out var root, out error))
        {
            return null;
        }

        var sets = root.GetProperty("sets");
        var settings = root.GetProperty("uiSettings");
        if (
            sets.Type != NanoJsonType.Array
            || settings.Type is not (NanoJsonType.Undefined or NanoJsonType.Null or NanoJsonType.Object)
        )
        {
            return null;
        }

        var declarations = new V8LayoutSet[sets.Count];
        int index = 0;
        foreach (var item in sets.EnumerateArray())
        {
            var tasks = item.GetProperty("tasks");
            if (
                !item.GetProperty("id").TryGetString(out var id)
                || !OptionalString(item.GetProperty("dataType"), out var dataType)
                || !OptionalString(item.GetProperty("type"), out var type)
                || tasks.Type is not (NanoJsonType.Undefined or NanoJsonType.Null or NanoJsonType.Array)
            )
            {
                return null;
            }

            var taskIds = new string[tasks.Count];
            int taskIndex = 0;
            foreach (var task in tasks.EnumerateArray())
            {
                if (!task.TryGetString(out var taskId))
                {
                    return null;
                }
                taskIds[taskIndex++] = taskId;
            }
            declarations[index++] = new V8LayoutSet(id, dataType, type, new ValueList<string>(taskIds));
        }

        return new V8LayoutSets(declarations, settings.Type == NanoJsonType.Object ? settings.ToString() : null);
    }

    private static bool OptionalString(NanoJsonValue token, out string? value)
    {
        value = token.TryGetString(out var text) ? text : null;
        return value is not null || token.Type is NanoJsonType.Undefined or NanoJsonType.Null;
    }
}
