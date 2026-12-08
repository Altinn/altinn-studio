using System.Globalization;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;

namespace Altinn.App.Core.Internal.Storage;

/// <summary>
/// Whom Storage records as the creator and last changer of a write the service owner makes for a workflow's actor.
/// </summary>
internal static class StoragePerformedBy
{
    /// <summary>
    /// The user id or organization number for <paramref name="actor"/>, in the format of <c>lastChangedBy</c>. Null
    /// for a service owner, which the service owner token already names.
    /// </summary>
    public static string? For(Actor actor) =>
        actor switch
        {
            { UserId: int userId } => userId.ToString(CultureInfo.InvariantCulture),
            { SystemUserId: not null, SystemUserOwnerOrgNo: { } orgNo } => orgNo,
            _ => null,
        };
}
