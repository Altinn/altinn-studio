using System.Net;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Data;

namespace Altinn.App.Core.Internal.Storage;

/// <summary>
/// Storage's answer that an instance moved on since the caller read it.
/// </summary>
internal static class StorageInstanceMoved
{
    /// <summary>
    /// Whether Storage refused a write because the instance moved on since the caller read it: a version precondition
    /// failed, which the unit of work reports as <see cref="InstanceDataStaleException"/>, or the process status was not
    /// the one the write expected.
    /// </summary>
    public static bool Is(Exception exception)
    {
        if (exception is InstanceDataStaleException or StorageProcessStatusConflictException)
        {
            return true;
        }

        return exception is PlatformHttpException platformHttpException
            && platformHttpException.Response.StatusCode == HttpStatusCode.PreconditionFailed;
    }
}
