using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The task types shipped by the v9 app libraries. The runtime compares each type exactly as written.
/// The app backend tests check these names and categories against the task classes in the shipped assemblies.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class BuiltInTaskTypes
{
    /// <summary>The runtime fallback for a task without a type.</summary>
    public const string NullType = "NullType";

    /// <summary>Service tasks that always complete without an action.</summary>
    public static ValueList<string> ServiceTasksWithoutAction { get; } = ["pdf", "subformPdf", "eFormidling"];

    /// <summary>Types that require a BPMN service task. A fiksArkiv task can end with a configured action.</summary>
    public static ValueList<string> ServiceTasks { get; } = [.. ServiceTasksWithoutAction, "fiksArkiv"];

    private static ValueList<string> TasksWithDefaultDataType { get; } = ["data", "signing", "payment"];

    /// <summary>Types that require an ordinary BPMN task.</summary>
    public static ValueList<string> ProcessTasks { get; } = [.. TasksWithDefaultDataType, "confirmation", "feedback"];

    /// <summary>
    /// Whether the task's UI needs a default data type. Returns <c>null</c> for an unknown type, whose behavior
    /// cannot be inferred from the built-in tasks.
    /// </summary>
    public static bool? RequiresDefaultDataType(string taskType)
    {
        if (TasksWithDefaultDataType.Contains(taskType))
        {
            return true;
        }

        return ProcessTasks.Contains(taskType) || ServiceTasks.Contains(taskType) ? false : null;
    }
}
