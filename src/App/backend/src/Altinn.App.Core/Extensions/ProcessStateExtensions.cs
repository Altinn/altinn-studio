using Altinn.App.Core.Helpers;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Extensions;

/// <summary>
/// Extension methods for <see cref="ProcessState"/>
/// </summary>
public static class ProcessStateExtensions
{
    /// <summary>
    /// Copies the values of the original <see cref="ProcessState"/> to a new instance.
    /// </summary>
    /// <param name="original">The original <see cref="ProcessState"/>.</param>
    /// <returns>New object with copies of values form original</returns>
    public static ProcessState Copy(this ProcessState original)
    {
        ProcessState copyOfState = ShallowCopy.Of(original);

        if (original.CurrentTask != null)
        {
            copyOfState.CurrentTask = ShallowCopy.Of(original.CurrentTask);
        }

        return copyOfState;
    }
}
