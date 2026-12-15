using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// What becomes of the task a v8 app reads on a data type when the app moves to v9, which reads a list of tasks.
/// Every migration that needs the tasks of a data type asks here, so that they agree.
/// </summary>
internal static class TaskBinding
{
    /// <summary>
    /// Gives the tasks a v9 app should read for the data type: its list as it is, or the v8 task when it has no list.
    /// <c>null</c> means it needs no list. Returns <c>false</c> when it has a list that leaves the v8 task out, since
    /// only a person knows which of the two is meant.
    /// </summary>
    public static bool TryCarry(V8DataType v8, V9DataType v9, out ValueList<string>? tasks)
    {
        tasks = v9.TaskIds;
        if (v8.TaskId is not { } task)
            return true;
        if (v9.TaskIds is not { } listed)
        {
            tasks = [task];
            return true;
        }

        return listed.Contains(task);
    }
}
